using System.ComponentModel;
using System.Media;
using System.Windows;
using System.Windows.Threading;
using EqLog.Application.Inventory;
using EqLog.Application.Motes;
using EqLog.Application.Sessions;
using EqLog.Application.Wiki;
using EqLog.Core;
using EqLog.Core.Parsing;
using EqLog.Overlay.Messaging;
using EqLog.Overlay.ViewModels;

namespace EqLog.Overlay;

/// <summary>Overlay view model construction and the central message pump that feeds them.</summary>
public partial class MainWindow
{
    private static readonly string[] LootGroupingOptions =
        ["Recent drops", "Grouped: most recent", "Grouped: item name (A-Z)"];

    private static readonly string[] ForageGroupingOptions =
        ["Recent finds", "Grouped: most recent", "Grouped: item name (A-Z)"];

    private readonly Dictionary<string, OverlayViewModel> _overlayViewModels = [];
    private OverlayShellServices _overlayServices = null!;
    private OverlayMessagePump _pump = null!;

    /// <summary>Creates the view model for one overlay; frames reach it through the pump.</summary>
    private OverlayViewModel CreateOverlayViewModel(OverlayDefinition def)
    {
        var actions = _overlayServices;
        var source = _overlayServices;
        OverlayViewModel vm = def.Key switch
        {
            "dps" => new DpsOverlayViewModel(def, actions, source, _settings.DpsExpandedView, expanded =>
            {
                _settings.DpsExpandedView = expanded;
                SaveSettingsInBackground();
            }),
            "spellhistory" => new SpellDamageHistoryOverlayViewModel(def, actions,
                LogSessionComposition.CreateDamageHistory(),
                () => _currentFile is { } path && _characterName is { } character ? (path, character) : null,
                Dispatcher, _settings.SpellDamageEffects, preferences =>
                {
                    _settings.SpellDamageEffects = new(preferences, StringComparer.OrdinalIgnoreCase);
                    SaveSettingsInBackground();
                }),
            "spawns" => new SpawnsOverlayViewModel(def, actions, source, change =>
            {
                _session.SetSpawnTracked(change.Zone, change.Mob, change.Tracked);
                CheckSpawnWiki();
                _ = SaveQuietlyAsync(_session.SaveSpawnsAsync(_tracking));
            }),
            "timers" => new SpellTimersOverlayViewModel(def, actions, source, _settings.SpellTimersShowKnownSpells,
                show =>
                {
                    _settings.SpellTimersShowKnownSpells = show;
                    SaveSettingsInBackground();
                },
                change =>
                {
                    _session.SetSpellTracked(change.Spell, change.Tracked);
                    _ = SaveQuietlyAsync(_session.SaveSpellDurationsAsync(_tracking));
                }),
            "loot" => new ItemListOverlayViewModel(def, actions, source, LootGroupingOptions, _settings.LootGrouping,
                "Grouped views count all loot observed this session, separately per looter. Upgrade variants are combined.",
                grouping => _settings.LootGrouping = grouping),
            "forage" => new ItemListOverlayViewModel(def, actions, source, ForageGroupingOptions, _settings.ForageGrouping,
                "Grouped views total all forage finds this session per item, with the zones they came from.",
                grouping => _settings.ForageGrouping = grouping),
            "itemupgrades" => new ItemListOverlayViewModel(def, actions, source),
            "chat" => new ChatOverlayViewModel(def, actions, source),
            "wiki" => new WikiOverlayViewModel(def, actions, source),
            "motes" => new MotesOverlayViewModel(def, actions, source),
            "alerts" => new AlertsOverlayViewModel(def, actions, source, SystemSounds.Exclamation.Play,
                message => TriggerStatusText.Text = message),
            "quests" => new QuestsOverlayViewModel(def, actions, Dispatcher, GetQuestsOverlayState,
                _settings.QuestFilter, _settings.QuestRecentFirst,
                filter => _settings.QuestFilter = filter,
                recentFirst => _settings.QuestRecentFirst = recentFirst,
                error => QuestLookupStatus.Text = $"Quest filtering failed: {error.Message}"),
            "sky" => new SkyOverlayViewModel(def, actions, Dispatcher, GetSkyOverlayState,
                async (refresh, background) => await LoadSkyQuestsAsync(refresh,
                    background ? WikiPriority.Background : WikiPriority.Interactive),
                TryStartInitialSkyLoad, _settings.SkyFilter, _settings.SkyClass, _settings.SkyView,
                _settings.SkyWatched, filter => _settings.SkyFilter = filter,
                selectedClass => _settings.SkyClass = selectedClass,
                view => _settings.SkyView = view, SaveSkyWatched,
                status => _skyStatus = status,
                () => UsageTelemetry.TrackFeature(UsageFeature.SkyQuestWatchChanged)),
            "tradeskills" => new TradeskillsOverlayViewModel(def, actions, _overlayServices, _settings.Tradeskill,
                _settings.TradeskillSearch, _settings.TradeskillRecipe, _settings.TradeskillSortByTrivial,
                _settings.TradeskillCurrentZoneOnly, skill => _settings.Tradeskill = skill,
                search => _settings.TradeskillSearch = search, recipe => _settings.TradeskillRecipe = recipe,
                sort => _settings.TradeskillSortByTrivial = sort, zoneOnly => _settings.TradeskillCurrentZoneOnly = zoneOnly),
            "mobinfo" => new MobInfoOverlayViewModel(def, actions, _overlayServices,
                _settings.MobInfoTimeoutSeconds, _mobStartupStatus,
                error => UsageTelemetry.TrackError(error, UsageErrorSource.ResistanceReset)),
            "npcs" => new NpcBrowserOverlayViewModel(def, actions, _overlayServices,
                _settings.NpcSearch, _settings.NpcSelectedMob, _settings.NpcSelectedZone,
                _settings.NpcView, _npcStartupError),
            "inventory" => new InventoryOverlayViewModel(def, actions, _inventoryView,
                LookupInventoryQuestReferencesAsync, ToggleInventoryQuestCompletionAsync, RetryInventoryQuestLookups),
            "merge" => new MergeOverlayViewModel(def, actions, () => _inventoryService.Snapshot(), () => _characterName),
            "moteplan" => new MotePlanOverlayViewModel(def, actions, () => _inventoryService.Snapshot()),
            "leveling" => new LevelingOverlayViewModel(def, actions, source, new LevelingOverlayServices(this), Dispatcher),
            "exaltations" => new ExaltationsOverlayViewModel(def, actions, _overlayServices),
            _ => new PresenterOverlayViewModel(def, actions, source),
        };
        _overlayViewModels[def.Key] = vm;
        return vm;
    }

    /// <summary>Creates the pump and routes its messages to the overlays and shell, in overlay order.</summary>
    private void CreateMessagePump()
    {
        _pump = new OverlayMessagePump(new SessionLogFeed(_logSessions, _session));
        _pump.CycleFailed += error =>
        {
            UsageTelemetry.TrackError(error, UsageErrorSource.StartupData);
            StatusText.Text = $"Overlay refresh failed: {error.Message}";
        };
        _pump.SubscribeBackground<LogBatchMessage>(message => RememberRawLines(message.Batch.Lines));
        _pump.SubscribeBackground<SpellObservedMessage>(message => _wikiRepository.ObserveSpell(message.Spell));
        if (_overlayViewModels["mobinfo"] is MobInfoOverlayViewModel mobInfo)
        {
            _pump.Subscribe<MobConsideredMessage>(mobInfo);
            _pump.Subscribe<ConsiderAssessmentMessage>(mobInfo);
        }
        _pump.Subscribe<OverlayTickMessage>(OnOverlayTick);
        foreach (var def in OverlayPresenters.All)
        {
            var vm = _overlayViewModels[def.Key];
            _pump.Subscribe<OverlayFrameMessage>(vm);
            if (vm is IMessageReceiver<TriggerAlertsMessage> alerts)
            {
                _pump.Subscribe(alerts);
            }
        }
        _pump.Subscribe<OverlayFrameCompletedMessage>(OnOverlayFrameCompleted);
    }

    private void OnOverlayTick(OverlayTickMessage tick)
    {
        if (_housekeepingTask.IsFaulted && !_housekeepingFailureReported)
        {
            _housekeepingFailureReported = true;
            var error = _housekeepingTask.Exception!.GetBaseException();
            UsageTelemetry.TrackError(error, UsageErrorSource.StartupData);
            ResetTrackingDataStatus.Text = $"Application maintenance stopped: {error.Message}. Restart to resume automatic checks.";
        }
        PumpMobInfo(tick.Now);
        var p = tick.Progress;
        double progress = p.TotalBytes > 0 ? (double)p.BytesRead / p.TotalBytes : 0;
        if (HistoryProgress.Value != progress)
        {
            HistoryProgress.Value = progress;
        }
        bool loading = !_dataReady || (_currentFile is not null && !p.CaughtUp);
        HistoryProgress.IsIndeterminate = !_dataReady;
        if (_dataReady)
        {
            HistoryProgress.Tag = $"Loading log history {progress:P0}";
        }
        _dock.SetLoadingNotice(loading ? HistoryProgress : null);
        var progressVisibility = loading ? Visibility.Visible : Visibility.Hidden;
        if (HistoryProgress.Visibility != progressVisibility)
        {
            HistoryProgress.Visibility = progressVisibility;
        }

        PumpQuestLoot();
        if (LogLinesTab.IsSelected)
        {
            RefreshRawLines();
        }
        foreach (var (key, vm) in _overlayViewModels)
        {
            vm.IsShowing = IsShowing(key);
        }
    }

    private void OnOverlayFrameCompleted(OverlayFrameCompletedMessage message)
    {
        var frame = message.Frame;
        var snap = frame.Snapshot;
        string title = $"EverQuest Log Overlay - v{AppVersion}";
        if (!string.IsNullOrWhiteSpace(snap.CharacterName))
        {
            title += $" - {snap.CharacterName}";
            title += snap.CurrentLoadout is { } current
                ? $" [{current.Level} {current.Classes}]" : " [classes unknown - use /who]";
        }
        if (_dock.Title != title)
        {
            _dock.Title = title;
        }

        if (message.ReaderCompletion is { IsFaulted: true } t)
        {
            string error = $"Log reader error: {t.Exception?.GetBaseException().Message}";
            if (StatusText.Text != error)
            {
                StatusText.Text = error;
            }
            return;
        }

        if (_currentFile is null)
        {
            return;
        }

        string phase = frame.Progress.CaughtUp ? "Live" : $"Loading history {HistoryProgress.Value:P0}";
        string zone = snap.Session.Zone is { } z ? $" in {z}" : "";
        string when = snap.LastLogTime is DateTime lt ? $"last line {lt:g}" : "no lines yet";
        string replayNote = frame.Replay ? "  (log is not being written; showing it as of the last line)" : "";
        string loadout = snap.CurrentLoadout is { } profile
            ? $" [{profile.Level} {profile.Classes}]" : " [classes unknown - use /who]";
        string status = $"{phase}: {snap.CharacterName}{loadout}{zone} - {snap.LinesProcessed:N0} lines, {when}{replayNote}";
        if (StatusText.Text != status)
        {
            StatusText.Text = status;
        }
    }

    /// <summary>Keeps a placement's saved background in step with the overlay (its header slider changes it too).</summary>
    private static void TrackBackgroundOpacity(OverlayViewModel vm, OverlayPlacement placement, Action<double> changed)
    {
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OverlayViewModel.BackgroundOpacity) &&
                placement.BackgroundOpacity != vm.BackgroundOpacity)
            {
                placement.BackgroundOpacity = vm.BackgroundOpacity;
                changed(vm.BackgroundOpacity);
            }
        };
    }

}
