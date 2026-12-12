using System.Globalization;
using System.IO;
using System.Windows.Threading;
using EqLog.Application.Sessions;
using EqLog.Application.Settings;
using EqLog.Overlay.Messaging;
using EqLog.Overlay.Mvvm;

namespace EqLog.Overlay.ViewModels;

public sealed record SpellDamageHistoryRange(DateTime Start, DateTime End);

public sealed record SpellDamageComparisonRow(string Metric, string Baseline, string Current, string Change);

public sealed record SpellDamageSongRow(string Metric, string Without, string With, string Change, string Unknown,
    string Mob = "");

public sealed partial class SpellDamageHistoryOverlayViewModel : OverlayViewModel, IDisposable
{
    private sealed record PinnedRange(string Ability, DateTime Start, DateTime End, SpellDamageStatistics Statistics);

    private readonly SpellDamageHistory _history;
    private readonly Func<(string Path, string Character)?> _selectedLog;
    private readonly Dispatcher _dispatcher;
    private AsyncTextFilter<SpellDamageHistoryReport> _filter;
    private AsyncTextFilter<SpellDamageHistoryReport> _graphFilter;
    private CancellationTokenSource? _load;
    private (string Path, string Character)? _log;
    private SpellDamageHistoryData? _data;
    private string _search = "";
    private string? _selectedAbility;
    private string _fromText = "";
    private string _toText = "";
    private string _status = "Select a log file to load spell damage history.";
    private bool _loading;
    private bool _disposed;
    private SpellDamageHistoryReport? _report;
    private IReadOnlyList<string> _abilities = [];
    private PinnedRange? _baseline;
    private IReadOnlyList<SpellDamageComparisonRow> _comparisonRows = [];
    private SpellDamageHistoryReport? _graphReport;
    private SpellDamageHistoryReport? _rangeB;
    private string _hoursText = "";
    private string _windowStatus = "View: full log. Past hours ends at the latest timestamp in the log.";
    private string _displayedRange = "Overview";
    private bool _selectingA = true;
    private DateTime? _pendingFrom;
    private bool _selectionCompleted;
    private bool _selectionBusy;
    private string _selectionNotice = "";
    private int _selectionVersion;
    private int _selectedTabIndex;
    private bool _useSelectedRangeForSong;
    private IReadOnlyList<SpellDamageSongRow> _songRows = [];
    private IReadOnlyList<SpellDamageSongRow> _songMobRows = [];

    public SpellDamageHistoryOverlayViewModel(OverlayDefinition definition, IOverlayActions actions,
        SpellDamageHistory history, Func<(string Path, string Character)?> selectedLog, Dispatcher dispatcher,
        IReadOnlyDictionary<string, SpellDamageEffectPreference>? effectSettings = null,
        Action<IReadOnlyDictionary<string, SpellDamageEffectPreference>>? saveEffects = null)
        : base(definition, actions)
    {
        _history = history;
        _selectedLog = selectedLog;
        _dispatcher = dispatcher;
        _effectSettings = new(effectSettings ?? new Dictionary<string, SpellDamageEffectPreference>(), StringComparer.OrdinalIgnoreCase);
        _saveEffects = saveEffects;
        _filter = CreateFilter();
        _graphFilter = CreateFilter(graph: true);
        _effectFilter = CreateEffectFilter();
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !_disposed && !_loading && _selectedLog() is not null);
        SelectRangeCommand = new RelayCommand<SpellDamageHistoryRange>(range => SetRange(range.Start, range.End), _ => CanSelect());
        AllTimeCommand = new RelayCommand(() =>
        {
            SetProperty(ref _hoursText, "", nameof(HoursText));
            QueryGraph(force: true);
        });
        SelectACommand = new RelayCommand(() => BeginSelection(selectA: true), CanSelect);
        SelectBCommand = new RelayCommand(() => BeginSelection(selectA: false), CanSelect);
        SelectionStartedCommand = new RelayCommand<DateTime>(SelectionStarted, _ => CanSelect());
        ApplyRangeCommand = new RelayCommand(QueryRange, () => !_disposed && GraphReport is not null && _selectedLog() == _log);
        CancelSelectionCommand = new RelayCommand(CancelSelection, () => _pendingFrom.HasValue || _selectionBusy);
        ClearBaselineCommand = new RelayCommand(ClearBaseline, () => !_disposed && _baseline is not null);
    }

    public AsyncRelayCommand RefreshCommand { get; }
    public RelayCommand<SpellDamageHistoryRange> SelectRangeCommand { get; }
    public RelayCommand AllTimeCommand { get; }
    public RelayCommand SelectACommand { get; }
    public RelayCommand SelectBCommand { get; }
    public RelayCommand<DateTime> SelectionStartedCommand { get; }
    public RelayCommand ApplyRangeCommand { get; }
    public RelayCommand CancelSelectionCommand { get; }
    public RelayCommand ClearBaselineCommand { get; }

    public bool UseSelectedRangeForSong
    {
        get
        {
            return _useSelectedRangeForSong;
        }
        set
        {
            if (SetProperty(ref _useSelectedRangeForSong, value))
            {
                UpdateSongComparison();
            }
        }
    }

    public IReadOnlyList<SpellDamageSongRow> SongRows
    {
        get
        {
            return _songRows;
        }
        private set
        {
            SetProperty(ref _songRows, value);
        }
    }

    public SpellDamageHistoryReport? SongReport
    {
        get
        {
            return UseSelectedRangeForSong ? Report : GraphReport;
        }
    }

    public IReadOnlyList<SpellDamageSongRow> SongMobRows
    {
        get
        {
            return _songMobRows;
        }
        private set
        {
            SetProperty(ref _songMobRows, value);
        }
    }

    public string SongScope
    {
        get
        {
            string scope = UseSelectedRangeForSong ? $"Last selection ({_displayedRange})" : "Graph window";
            return SongReport is { Start: { } start, End: { } end }
                ? $"{scope}: {SelectedAbility} | {start:yyyy-MM-dd HH:mm:ss} - {end:yyyy-MM-dd HH:mm:ss}"
                : $"{scope}: choose an ability and a valid time window.";
        }
    }

    public string SongNote
    {
        get
        {
            bool small = SongReport?.RizlonaByMob.Any(mob =>
                mob.Comparison.Active.Count is > 0 and < 20 || mob.Comparison.Inactive.Count is > 0 and < 20) == true;
            return (small ? "Small sample: fewer than 20 non-critical hits in at least one per-mob comparison group; nearest-rank P95 then equals its highest non-critical hit. " : "") +
                "Per-mob percentages compare only hits against the same mob name (case-insensitive), not individual spawns. " +
                "With vs without = (with - without) / without. Unknown hits are excluded from that comparison. " +
                "With song means a received pulse was logged within 6 seconds before the damage event (inclusive). " +
                "No qualifying pulse means without song, even if no fade was logged. Fades, zoning, login, death, and logging restarts clear the pulse. " +
                "Unknown is reserved for reports without song annotations. " +
                "Same-second events follow log order. Comparison statistics use non-critical hits/ticks only; excluded crits remain visible in the graph and hit grids. Target/build differences can affect damage. This is not a controlled test or proof of causation.";
        }
    }

    public bool IsSelectingA
    {
        get
        {
            return _selectingA;
        }
    }

    public bool IsSelectingB
    {
        get
        {
            return !_selectingA;
        }
    }

    public string ActiveRangeLabel
    {
        get
        {
            return _selectingA ? "A" : "B";
        }
    }

    public string FromLabel
    {
        get
        {
            return ActiveRangeLabel + " From";
        }
    }

    public string ToLabel
    {
        get
        {
            return ActiveRangeLabel + " To";
        }
    }

    public string ApplyRangeLabel
    {
        get
        {
            return "Apply " + ActiveRangeLabel;
        }
    }

    public int SelectionVersion
    {
        get
        {
            return _selectionVersion;
        }
    }

    public string SelectionPrompt
    {
        get
        {
            if (GraphReport is null || GraphReport.Events.Count == 0)
            {
                return WindowStatus;
            }
            if (_selectionBusy)
            {
                return $"Saving range {ActiveRangeLabel}...";
            }
            if (_pendingFrom is { } from)
            {
                return $"Selecting {ActiveRangeLabel} | Click TO (FROM set: {from:yyyy-MM-dd HH:mm:ss}).";
            }
            if (_selectionCompleted)
            {
                return $"Range {ActiveRangeLabel} saved | Click FROM to replace it, or choose Select A / Select B.";
            }
            return _selectionNotice + $"Selecting {ActiveRangeLabel} | Click FROM, then TO on the graph (either direction).";
        }
    }

    public string HoursText
    {
        get
        {
            return _hoursText;
        }
        set
        {
            if (SetProperty(ref _hoursText, value))
            {
                QueryGraph();
            }
        }
    }

    public string WindowStatus
    {
        get
        {
            return _windowStatus;
        }
        private set
        {
            if (SetProperty(ref _windowStatus, value))
            {
                OnPropertyChanged(nameof(SelectionPrompt));
            }
        }
    }

    public int SelectedTabIndex
    {
        get
        {
            return _selectedTabIndex;
        }
        set
        {
            SetProperty(ref _selectedTabIndex, value);
        }
    }

    public SpellDamageHistoryRange? RangeA
    {
        get
        {
            return _baseline is { } a ? new(a.Start, a.End) : null;
        }
    }

    public SpellDamageHistoryRange? RangeB
    {
        get
        {
            return _rangeB is { Start: { } start, End: { } end } ? new(start, end) : null;
        }
    }

    public SpellDamageHistoryReport? GraphReport
    {
        get
        {
            return _graphReport;
        }
        private set
        {
            if (SetProperty(ref _graphReport, value))
            {
                NotifySelection();
                UpdateSongComparison();
            }
        }
    }

    public IReadOnlyList<SpellDamageComparisonRow> ComparisonRows
    {
        get
        {
            return _comparisonRows;
        }
        private set
        {
            SetProperty(ref _comparisonRows, value);
        }
    }

    public string BaselineSummary
    {
        get
        {
            return _baseline is { } baseline
                ? $"A: {baseline.Ability} | {baseline.Start:yyyy-MM-dd HH:mm:ss} - {baseline.End:yyyy-MM-dd HH:mm:ss}"
                : "A: Not selected. Choose Select A, then click FROM and TO.";
        }
    }

    public string CurrentRangeSummary
    {
        get
        {
            return _rangeB is { Start: { } start, End: { } end }
                ? $"B: {SelectedAbility} | {start:yyyy-MM-dd HH:mm:ss} - {end:yyyy-MM-dd HH:mm:ss}"
                : "B: Not selected. Choose Select B, then click FROM and TO.";
        }
    }

    public string ComparisonNote
    {
        get
        {
            bool smallSample = _rangeB?.Statistics.Count is > 0 and < 20 || _baseline?.Statistics.Count is > 0 and < 20;
            return smallSample
                ? "Small sample: fewer than 20 non-critical hits in A or B. Nearest-rank P95 then equals the highest non-critical hit. Compare mean and median too; this is not evidence of a statistically significant difference."
                : "Compare damage per non-critical hit or DoT tick, not total damage or DPS. Critical hits are excluded from statistics but stay visible in the graph and grids. Percentage change is (B - A) / A. n/a means no non-critical hits, an unselected range, or a zero A with a nonzero B.";
        }
    }
    internal Task LoadCompletion { get; private set; } = Task.CompletedTask;
    internal Task FilterCompletion
    {
        get
        {
            return CompleteFiltersAsync();
        }
    }

    public IReadOnlyList<string> Abilities
    {
        get
        {
            return _abilities;
        }
        private set
        {
            SetProperty(ref _abilities, value);
        }
    }

    public string Search
    {
        get
        {
            return _search;
        }
        set
        {
            if (SetProperty(ref _search, value))
            {
                UpdateAbilities();
            }
        }
    }

    public string? SelectedAbility
    {
        get
        {
            return _selectedAbility;
        }
        set
        {
            if (SetProperty(ref _selectedAbility, value))
            {
                ResetRanges();
                QueryGraph();
            }
        }
    }

    public string FromText
    {
        get
        {
            return _fromText;
        }
        set
        {
            if (SetProperty(ref _fromText, value))
            {
                CancelPendingQuery();
                ResetSelectionProgress(clearPendingText: false);
            }
        }
    }

    public string ToText
    {
        get
        {
            return _toText;
        }
        set
        {
            if (SetProperty(ref _toText, value))
            {
                CancelPendingQuery();
                ResetSelectionProgress(clearPendingText: false);
            }
        }
    }

    public string Status
    {
        get
        {
            return _status;
        }
        private set
        {
            SetProperty(ref _status, value);
        }
    }

    public SpellDamageHistoryReport? Report
    {
        get
        {
            return _report;
        }
        private set
        {
            if (SetProperty(ref _report, value))
            {
                UpdateComparison();
                UpdateSongComparison();
            }
        }
    }

    protected override void OnFrame(OverlayFrameMessage frame)
    {
        if (!_disposed && _log != _selectedLog())
        {
            LoadCompletion = LoadAsync();
        }
    }

    private AsyncTextFilter<SpellDamageHistoryReport> CreateFilter(bool graph = false)
    {
        return new(_dispatcher, error =>
        {
            UsageTelemetry.TrackError(error, UsageErrorSource.StartupData);
            if (graph)
            {
                GraphReport = null;
                WindowStatus = $"Graph query failed: {error.Message}";
            }
            else
            {
                _selectionBusy = false;
                Report = null;
                Status = $"Damage history query failed: {error.Message}";
                NotifySelection();
            }
        });
    }

    private async Task LoadAsync()
    {
        _load?.Cancel();
        var pending = new CancellationTokenSource();
        _load = pending;
        var token = pending.Token;
        var log = _selectedLog();
        bool changed = _log != log;
        string? selected = changed ? null : SelectedAbility;
        _log = log;
        _loading = true;
        RefreshCommand.RaiseCanExecuteChanged();
        _data = null;
        SetEffectChoices(null);
        ResetRanges();
        _graphFilter.Dispose();
        _graphFilter = CreateFilter(graph: true);
        GraphReport = null;
        ResetFilter();
        if (changed)
        {
            SelectedAbility = null;
            FromText = "";
            ToText = "";
            Search = "";
        }
        Abilities = [];
        Status = log is null ? "Select a log file to load spell damage history." : "Reading full log history...";
        WindowStatus = Status;
        try
        {
            if (log is not { } identity)
            {
                return;
            }
            IProgress<TailProgress> progress = new Progress<TailProgress>(value =>
            {
                if (!_disposed && ReferenceEquals(_load, pending) && !token.IsCancellationRequested && _selectedLog() == log)
                {
                    Status = $"Reading full log: {value.BytesRead:N0} / {value.TotalBytes:N0} bytes, {value.LinesRead:N0} lines...";
                }
            });
            var data = await Task.Run(() => _history.ReadAsync(identity.Path, identity.Character, progress.Report, token), token);
            if (_disposed || token.IsCancellationRequested || _selectedLog() != log)
            {
                return;
            }
            _data = data;
            if (data.EffectError is { } effectError)
            {
                UsageTelemetry.TrackError(effectError, UsageErrorSource.StartupData);
            }
            SetEffectChoices(data);
            UpdateAbilities();
            SelectedAbility = Abilities.FirstOrDefault(name => string.Equals(name, selected, StringComparison.OrdinalIgnoreCase));
            QueryGraph();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            if (!_disposed && ReferenceEquals(_load, pending) && _selectedLog() == log)
            {
                UsageTelemetry.TrackError(error, UsageErrorSource.StartupData);
                Status = $"Cannot read damage history: {error.Message}. Use Refresh log to retry.";
                WindowStatus = Status;
            }
        }
        finally
        {
            if (ReferenceEquals(_load, pending))
            {
                _load = null;
                _loading = false;
                RefreshCommand.RaiseCanExecuteChanged();
            }
            pending.Dispose();
        }
    }

    private void UpdateAbilities()
    {
        string? selected = SelectedAbility;
        Abilities = _data?.Abilities.Where(name => name.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray() ?? [];
        SelectedAbility = Abilities.FirstOrDefault(name => string.Equals(name, selected, StringComparison.OrdinalIgnoreCase));
    }

    private void QueryGraph(bool force = false)
    {
        if (_disposed)
        {
            return;
        }
        CancelPendingQuery();
        ResetSelectionProgress();
        if (_data is not { } data)
        {
            return;
        }
        double? hours = null;
        if (!string.IsNullOrWhiteSpace(HoursText))
        {
            if (!double.TryParse(HoursText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ||
                !double.IsFinite(parsed) || parsed <= 0)
            {
                _graphFilter.Dispose();
                _graphFilter = CreateFilter(graph: true);
                GraphReport = null;
                WindowStatus = "Past hours must be a positive number (for example 0.5, 6, or 24), or blank for all history.";
                if (_baseline is null && _rangeB is null)
                {
                    Report = null;
                    Status = WindowStatus;
                }
                return;
            }
            hours = parsed;
        }
        if (force)
        {
            _graphFilter.Dispose();
            _graphFilter = CreateFilter(graph: true);
        }
        if (SelectedAbility is not { } ability)
        {
            _graphFilter.Dispose();
            _graphFilter = CreateFilter(graph: true);
            GraphReport = null;
            WindowStatus = data.Abilities.Count == 0 ? "No personal outgoing damage found in this log."
                : Abilities.Count == 0 ? "No spell or ability matches the name filter."
                : "Select a spell or ability, then choose a viewing window and select A / B.";
            Status = WindowStatus;
            return;
        }
        var (from, to) = SpellDamageHistory.ViewingWindow(data, hours);
        var key = (data, ability, hours);
        if (_graphFilter.Matches(key))
        {
            return;
        }
        GraphReport = null;
        WindowStatus = "Filtering graph viewing window...";
        if (_baseline is null && _rangeB is null)
        {
            Report = null;
            Status = WindowStatus;
        }
        _graphFilter.Request(key,
            token => SpellDamageHistory.Query(data, ability, from, to, token),
            report =>
            {
                if (_selectedLog() != _log)
                {
                    return;
                }
                GraphReport = report;
                WindowStatus = hours is { } h
                    ? $"View: past {h:g} hours ending {to:yyyy-MM-dd HH:mm:ss} (latest log timestamp). Saved A/B are unchanged."
                    : "View: full log. Saved A/B are unchanged. Past hours ends at the latest log timestamp.";
                if (_baseline is null && _rangeB is null)
                {
                    _displayedRange = "Overview";
                    Report = report;
                }
                if (report.Events.Count == 0)
                {
                    WindowStatus = "No damage events in this viewing window. Widen Past hours or use Show all.";
                }
            });
    }

    private void QueryRange()
    {
        if (_disposed || _data is not { } data || SelectedAbility is not { } ability || GraphReport is not { } graph)
        {
            return;
        }
        CancelPendingQuery();
        _pendingFrom = null;
        _selectionVersion++;
        if (!TryTime(FromText, out var from) || !TryTime(ToText, out var to))
        {
            Status = "Enter times as yyyy-MM-dd HH:mm:ss, or leave blank to use the graph viewing limits.";
            _selectionNotice = Status + " ";
            NotifySelection();
            return;
        }
        from ??= graph.Start;
        to ??= graph.End;
        if (from > to)
        {
            Status = "From must be on or before To.";
            _selectionNotice = Status + " ";
            NotifySelection();
            return;
        }
        bool selectA = _selectingA;
        _selectionBusy = true;
        NotifySelection();
        _filter.Request((data, ability, from, to, selectA, _selectionVersion),
            token => SpellDamageHistory.Query(data, ability, from, to, token),
            report =>
            {
                if (_selectedLog() != _log)
                {
                    return;
                }
                _selectionBusy = false;
                _selectionVersion++;
                _displayedRange = selectA ? "A" : "B";
                if (selectA && report is { Statistics.Count: > 0, Start: { } start, End: { } end })
                {
                    _baseline = new(ability, start, end, report.Statistics);
                    _selectingA = false;
                    _selectionCompleted = false;
                    _selectionNotice = "A saved. ";
                    SetRangeText(null, null);
                }
                else if (selectA)
                {
                    _selectionCompleted = false;
                    _selectionNotice = report.Events.Count > 0
                        ? "Only critical hits in that range; A was not changed. "
                        : "No hits in that range; A was not changed. ";
                }
                else
                {
                    _rangeB = report;
                    _selectionCompleted = true;
                    _selectionNotice = "";
                }
                Report = report;
                UpdateComparison();
                NotifySelection();
            });
    }

    private void ClearBaseline()
    {
        _baseline = null;
        UpdateComparison();
        BeginSelection(selectA: true);
    }

    private void UpdateComparison()
    {
        var current = _rangeB?.Statistics;
        var baseline = _baseline?.Statistics;
        var change = baseline is not null && current is not null ? SpellDamageHistory.Compare(baseline, current) : null;
        ComparisonRows =
        [
            new("Mean damage / hit", Number(baseline?.Mean, "N1"), Number(current?.Mean, "N1"), Percent(change?.MeanPercent)),
            new("Median damage / hit", Number(baseline?.Median, "N1"), Number(current?.Median, "N1"), Percent(change?.MedianPercent)),
            new("P95 damage / hit", Number(baseline?.P95, "N0"), Number(current?.P95, "N0"), Percent(change?.P95Percent)),
            new("Non-critical hit count", Number(baseline?.Count, "N0"), Number(current?.Count, "N0"), Percent(change?.CountPercent)),
            new("Critical hits excluded", Number(baseline?.ExcludedCriticalHits, "N0"), Number(current?.ExcludedCriticalHits, "N0"), "n/a")
        ];
        OnPropertyChanged(nameof(BaselineSummary));
        OnPropertyChanged(nameof(CurrentRangeSummary));
        OnPropertyChanged(nameof(ComparisonNote));
        OnPropertyChanged(nameof(RangeA));
        OnPropertyChanged(nameof(RangeB));
        ClearBaselineCommand.RaiseCanExecuteChanged();
        if (Report is { } report)
        {
            if (report.Events.Count == 0)
            {
                Status = "No damage events in the selected time range.";
            }
            else if (report.Statistics.Count == 0)
            {
                Status = $"{_displayedRange}: {report.Statistics.ExcludedCriticalHits:N0} critical hits excluded; no non-critical hits to compare.";
            }
            else
            {
                Status = $"{_displayedRange}: {report.Statistics.Count:N0} non-critical hits | Mean {report.Statistics.Mean:N1} | Median {report.Statistics.Median:N1} | P95 {report.Statistics.P95:N0} | {report.Statistics.ExcludedCriticalHits:N0} crits excluded | {report.Total:N0} total (all hits)";
            }
            if (_displayedRange == "B" && _baseline is not null && _rangeB is not null)
            {
                Status += $" | Mean vs A {Percent(change?.MeanPercent)}";
            }
        }
    }

    private void UpdateSongComparison()
    {
        SongRows = CreateSongRows(SongReport?.Rizlona);
        SongMobRows = SongReport?.RizlonaByMob.SelectMany(mob => CreateSongRows(mob.Comparison, mob.Mob)).ToArray() ?? [];
        OnPropertyChanged(nameof(SongReport));
        OnPropertyChanged(nameof(SongScope));
        OnPropertyChanged(nameof(SongNote));
        UpdateEffectComparison();
    }

    private static IReadOnlyList<SpellDamageSongRow> CreateSongRows(SpellDamageSongComparison? song, string mob = "")
    {
        return
        [
            new("Mean damage / hit", Number(song?.Inactive.Mean, "N1"), Number(song?.Active.Mean, "N1"),
                Percent(song?.ActiveVsInactive.MeanPercent), Number(song?.Unknown.Mean, "N1"), mob),
            new("Median damage / hit", Number(song?.Inactive.Median, "N1"), Number(song?.Active.Median, "N1"),
                Percent(song?.ActiveVsInactive.MedianPercent), Number(song?.Unknown.Median, "N1"), mob),
            new("P95 damage / hit", Number(song?.Inactive.P95, "N0"), Number(song?.Active.P95, "N0"),
                Percent(song?.ActiveVsInactive.P95Percent), Number(song?.Unknown.P95, "N0"), mob),
            new("Non-critical hit count", Number(song?.Inactive.Count, "N0"), Number(song?.Active.Count, "N0"),
                Percent(song?.ActiveVsInactive.CountPercent), Number(song?.Unknown.Count, "N0"), mob),
            new("Critical hits excluded", Number(song?.Inactive.ExcludedCriticalHits, "N0"), Number(song?.Active.ExcludedCriticalHits, "N0"),
                "n/a", Number(song?.Unknown.ExcludedCriticalHits, "N0"), mob)
        ];
    }

    private static string Number(double? value, string format)
    {
        return value?.ToString(format, CultureInfo.CurrentCulture) ?? "n/a";
    }

    private static string Percent(double? value)
    {
        return value is { } percent ? percent.ToString("+0.0;-0.0;0.0", CultureInfo.CurrentCulture) + "%" : "n/a";
    }

    private static bool TryTime(string text, out DateTime? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }
        if (DateTime.TryParseExact(text.Trim(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces, out var time))
        {
            value = time;
            return true;
        }
        return false;
    }

    private void SetRange(DateTime? start, DateTime? end)
    {
        SetRangeText(start, end);
        QueryRange();
    }

    private void SetRangeText(DateTime? start, DateTime? end)
    {
        SetProperty(ref _fromText, start?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "", nameof(FromText));
        SetProperty(ref _toText, end?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "", nameof(ToText));
    }

    private bool CanSelect()
    {
        return !_disposed && GraphReport is { Events.Count: > 0 } && _selectedLog() == _log;
    }

    private void BeginSelection(bool selectA)
    {
        CancelPendingQuery();
        _selectingA = selectA;
        ResetSelectionProgress();
        var saved = selectA ? RangeA : RangeB;
        SetRangeText(saved?.Start, saved?.End);
        SelectedTabIndex = 0;
        NotifySelection();
    }

    private void SelectionStarted(DateTime from)
    {
        CancelPendingQuery();
        _pendingFrom = from;
        _selectionCompleted = false;
        _selectionNotice = "";
        SetRangeText(from, null);
        NotifySelection();
    }

    private void CancelSelection()
    {
        BeginSelection(_selectingA);
    }

    private void CancelPendingQuery()
    {
        _filter.Dispose();
        _filter = CreateFilter();
        _selectionBusy = false;
    }

    private void ResetSelectionProgress(bool clearPendingText = true)
    {
        if (clearPendingText && _pendingFrom.HasValue)
        {
            SetRangeText(null, null);
        }
        _pendingFrom = null;
        _selectionCompleted = false;
        _selectionNotice = "";
        _selectionVersion++;
        NotifySelection();
    }

    private void ResetRanges()
    {
        CancelPendingQuery();
        _baseline = null;
        _rangeB = null;
        _selectingA = true;
        Report = null;
        SetRangeText(null, null);
        ResetSelectionProgress();
        UpdateComparison();
    }

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(IsSelectingA));
        OnPropertyChanged(nameof(IsSelectingB));
        OnPropertyChanged(nameof(ActiveRangeLabel));
        OnPropertyChanged(nameof(FromLabel));
        OnPropertyChanged(nameof(ToLabel));
        OnPropertyChanged(nameof(ApplyRangeLabel));
        OnPropertyChanged(nameof(SelectionPrompt));
        OnPropertyChanged(nameof(SelectionVersion));
        SelectACommand.RaiseCanExecuteChanged();
        SelectBCommand.RaiseCanExecuteChanged();
        ApplyRangeCommand.RaiseCanExecuteChanged();
        CancelSelectionCommand.RaiseCanExecuteChanged();
    }

    private void ResetFilter()
    {
        _filter.Dispose();
        _filter = CreateFilter();
        Report = null;
    }

    public void Dispose()
    {
        _disposed = true;
        _load?.Cancel();
        _filter.Dispose();
        _graphFilter.Dispose();
        _effectFilter.Dispose();
        _data = null;
        _baseline = null;
        _rangeB = null;
        GraphReport = null;
        Report = null;
    }
}
