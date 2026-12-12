using System.Globalization;
using EqLog.Application.Sessions;
using EqLog.Application.Settings;

namespace EqLog.Overlay.ViewModels;

public sealed record SpellDamageEffectRow(string Mob, IReadOnlyDictionary<string, SpellEffectState> Effects,
    double? Mean, double? Median, long? P95, int Count, int ExcludedCriticalHits, string SampleWarning);

public sealed record SpellDamageMatchedEffectRow(string Mob, string Effect, string OtherEffects,
    double? WithoutMean, double? WithMean, double? MeanDifference, double? MeanPercent,
    int WithoutCount, int WithCount, int WithoutCrits, int WithCrits, string SampleWarning);

public sealed partial class SpellDamageHistoryOverlayViewModel
{
    private AsyncTextFilter<SpellDamageEffectReport> _effectFilter;
    private IReadOnlyList<SpellDamageEffectChoice> _effectChoices = [];
    private IReadOnlyList<string> _selectedEffects = [];
    private IReadOnlyList<SpellDamageEffectRow> _effectRows = [];
    private IReadOnlyList<SpellDamageHistoryHit> _effectHits = [];
    private string _effectStatus = "Select effects found in the log (up to five).";
    private int _effectVersion;
    private string _effectSearch = "";
    private readonly Dictionary<string, SpellDamageEffectPreference> _effectSettings;
    private readonly Action<IReadOnlyDictionary<string, SpellDamageEffectPreference>>? _saveEffects;
    private bool _restoringEffects;
    private IReadOnlyList<SpellDamageMatchedEffectRow> _matchedEffectRows = [];

    public IReadOnlyList<SpellDamageMatchedEffectRow> MatchedEffectRows
    {
        get
        {
            return _matchedEffectRows;
        }
    }

    public IReadOnlyList<SpellDamageEffectChoice> EffectChoices
    {
        get
        {
            return _effectChoices;
        }
    }

    public IEnumerable<SpellDamageEffectChoice> FilteredEffectChoices
    {
        get
        {
            return _effectChoices.Where(choice => choice.Name.Contains(EffectSearch.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }

    public string EffectSearch
    {
        get
        {
            return _effectSearch;
        }
        set
        {
            if (SetProperty(ref _effectSearch, value))
            {
                OnPropertyChanged(nameof(FilteredEffectChoices));
            }
        }
    }

    public IReadOnlyList<string> SelectedEffects
    {
        get
        {
            return _selectedEffects;
        }
    }

    public IReadOnlyList<SpellDamageEffectRow> EffectRows
    {
        get
        {
            return _effectRows;
        }
    }

    public IReadOnlyList<SpellDamageHistoryHit> EffectHits
    {
        get
        {
            return _effectHits;
        }
    }

    public string EffectStatus
    {
        get
        {
            return _effectStatus;
        }
        private set
        {
            SetProperty(ref _effectStatus, value);
        }
    }

    private AsyncTextFilter<SpellDamageEffectReport> CreateEffectFilter()
    {
        return new(_dispatcher, error =>
        {
            UsageTelemetry.TrackError(error, UsageErrorSource.StartupData);
            EffectStatus = $"Effect comparison failed: {error.Message}";
        });
    }

    private void SetEffectChoices(SpellDamageHistoryData? data)
    {
        var saved = new Dictionary<string, SpellDamageEffectPreference>(_effectSettings, StringComparer.OrdinalIgnoreCase);
        _effectChoices = data?.Effects?.Select(definition => new SpellDamageEffectChoice(definition,
            () => _effectChoices.Count(choice => choice.IsSelected) < SpellDamageHistory.MaximumSelectedEffects,
            EffectsChanged, () => EffectStatus = "Five effects are already selected. Deselect one before adding another."))
            .ToArray() ?? [];
        OnPropertyChanged(nameof(EffectChoices));
        OnPropertyChanged(nameof(FilteredEffectChoices));
        _restoringEffects = true;
        foreach (var choice in _effectChoices)
        {
            if (saved.TryGetValue(choice.Name, out var previous))
            {
                choice.SecondsText = previous.Seconds;
                choice.IsSelected = previous.Selected;
            }
            else if (choice.IsFixedWindow)
            {
                choice.IsSelected = true;
            }
        }
        _restoringEffects = false;
        EffectsChanged();
    }

    private void EffectsChanged()
    {
        if (_restoringEffects)
        {
            return;
        }
        _effectVersion++;
        _selectedEffects = _effectChoices.Where(choice => choice.IsSelected).Select(choice => choice.Name).ToArray();
        OnPropertyChanged(nameof(SelectedEffects));
        foreach (var choice in _effectChoices)
        {
            _effectSettings[choice.Name] = new(choice.IsSelected, choice.SecondsText);
            choice.NotifyLimit();
        }
        if (_effectChoices.Count > 0)
        {
            _saveEffects?.Invoke(new Dictionary<string, SpellDamageEffectPreference>(_effectSettings, StringComparer.OrdinalIgnoreCase));
        }
        UpdateEffectComparison();
    }

    private void UpdateEffectComparison()
    {
        if (_disposed)
        {
            return;
        }
        var windows = new List<SpellEffectWindow>();
        foreach (var choice in _effectChoices.Where(choice => choice.IsSelected))
        {
            double? seconds = null;
            if (!string.IsNullOrWhiteSpace(choice.SecondsText))
            {
                if (!double.TryParse(choice.SecondsText, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ||
                    !double.IsFinite(parsed) || parsed <= 0)
                {
                    ClearEffectResults();
                    EffectStatus = $"Enter positive finite seconds for {choice.Name}, or leave blank for Unknown.";
                    return;
                }
                seconds = parsed;
            }
            windows.Add(new(choice.Name, seconds));
        }
        if (SongReport is not { } report)
        {
            ClearEffectResults();
            EffectStatus = _data?.EffectNotice ?? "Select a damage ability and a valid time window.";
            return;
        }
        var key = (report, _effectVersion);
        if (_effectFilter.Matches(key))
        {
            return;
        }
        ClearEffectRows();
        EffectStatus = "Comparing mob and selected-effect combinations...";
        _effectFilter.Request(key, token => SpellDamageHistory.CompareEffects(report, windows, token), result =>
        {
            if (_selectedLog() != _log)
            {
                return;
            }
            _effectHits = result.Hits;
            _effectRows = result.Groups.Select(group => new SpellDamageEffectRow(group.Mob, group.Effects,
                group.Statistics.Mean, group.Statistics.Median, group.Statistics.P95,
                group.Statistics.Count, group.Statistics.ExcludedCriticalHits,
                SampleWarning(group.Statistics.Count))).ToArray();
            _matchedEffectRows = result.Matches.Select(match => new SpellDamageMatchedEffectRow(match.Mob, match.Effect,
                match.OtherEffects.Count == 0 ? "(none selected)" :
                    string.Join("; ", match.OtherEffects.Select(pair => pair.Key + ": " + pair.Value)),
                match.Without.Mean, match.With.Mean, match.MeanDifference, match.Change.MeanPercent,
                match.Without.Count, match.With.Count, match.Without.ExcludedCriticalHits, match.With.ExcludedCriticalHits,
                SampleWarning(Math.Min(match.Without.Count, match.With.Count)))).ToArray();
            OnPropertyChanged(nameof(EffectHits));
            OnPropertyChanged(nameof(EffectRows));
            OnPropertyChanged(nameof(MatchedEffectRows));
            EffectStatus = $"{windows.Count}/5 effects selected | {result.Groups.Count:N0} mob/effect combinations. " +
                "Unconfigured activations or ambiguous messages = Unknown. Statistics exclude crits; raw hits retain them." +
                (_data?.EffectNotice is { } notice ? " " + notice : "");
        });
    }

    private void ClearEffectRows()
    {
        _effectHits = [];
        _effectRows = [];
        _matchedEffectRows = [];
        OnPropertyChanged(nameof(EffectHits));
        OnPropertyChanged(nameof(EffectRows));
        OnPropertyChanged(nameof(MatchedEffectRows));
    }

    private static string SampleWarning(int count)
    {
        return count == 0 ? "No comparable normal hits" : count < 20 ? "Small sample (<20 normal hits)" : "";
    }

    private void ClearEffectResults()
    {
        _effectFilter.Dispose();
        _effectFilter = CreateEffectFilter();
        ClearEffectRows();
    }

    private async Task CompleteFiltersAsync()
    {
        await Task.WhenAll(_filter.Completion, _graphFilter.Completion);
        await _effectFilter.Completion;
    }
}
