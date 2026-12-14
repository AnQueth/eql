using EqLog.Application.Inventory;
using EqLog.Application.Motes;
using EqLog.Application.Sessions;
using EqLog.Core;
using EqLog.Core.Parsing;
using EqLog.Overlay.ViewModels;

namespace EqLog.Overlay;

public partial class MainWindow
{
    /// <summary>The shell's side of the leveling overlay view model.</summary>
    private sealed class LevelingOverlayServices(MainWindow shell) : ILevelingOverlayServices
    {
        public string? CharacterName
        {
            get
            {
                return shell._characterName;
            }
        }

        public long Revision
        {
            get
            {
                return shell._session.Revision;
            }
        }

        public string? StorageError
        {
            get
            {
                return shell._levelingStorageError;
            }
        }

        public LevelingReport LevelingReport(LevelingRequest request)
        {
            return shell._session.LevelingReport(request);
        }
    }

    /// <summary>The shell's side of the overlay view models: application actions and shared state.</summary>
    private sealed class OverlayShellServices(MainWindow shell, StartupState state) : IOverlayActions, IOverlayViewSource,
        ITradeskillsOverlayServices, IExaltationsOverlayServices, IMobInfoOverlayServices, INpcBrowserOverlayServices
    {
        IReadOnlyList<TradeskillWikiPage> ITradeskillsOverlayServices.InitialPages
        {
            get
            {
                return state.Tradeskills;
            }
        }

        Exception? ITradeskillsOverlayServices.InitialError
        {
            get
            {
                return state.TradeskillError;
            }
        }

        IReadOnlyList<ItemEffectInfo> IExaltationsOverlayServices.InitialEffects
        {
            get
            {
                return state.ItemEffects;
            }
        }

        Exception? IExaltationsOverlayServices.InitialError
        {
            get
            {
                return state.ItemEffectsError;
            }
        }

        public bool WikiLookupPaused
        {
            get
            {
                return shell.WikiLookupPaused;
            }
        }

        public WikiIconViewModel? GetWikiIcon(WikiIconKey key)
        {
            return shell._wikiIcons?.Get(key);
        }

        public IOverlayWikiLookupLease BeginLookup()
        {
            return shell.BeginWikiLookup();
        }

        public Task<TradeskillWikiPage> GetTradeskillAsync(TradeskillPageKind kind, string title, bool force,
            CancellationToken token)
        {
            return shell._wikiRepository.GetTradeskillAsync(kind, title, WikiPriority.Interactive, force, token);
        }

        public Task<ItemEffectInfo> GetItemEffectsAsync(string item, WikiPriority priority, bool force,
            CancellationToken token)
        {
            return shell._wikiRepository.GetItemEffectsAsync(item, priority, force, token);
        }

        public string? GetCacheError(string operation)
        {
            return shell._wikiRepository.GetCacheError(operation);
        }

        public IReadOnlyList<ExaltationLocation> ExaltationLocations
        {
            get
            {
                return shell._exaltationLocations;
            }
        }

        public bool HasCurrentInventory
        {
            get
            {
                return shell._inventoryRowsCharacter is not null &&
                    shell._inventoryRowsCharacter.Equals(shell._characterName, StringComparison.OrdinalIgnoreCase) &&
                    shell._inventoryRows.Count > 0;
            }
        }

        public DateTime? InventoryWritten
        {
            get
            {
                return shell._inventoryLoaded?.Written;
            }
        }

        public long InventoryRevision
        {
            get
            {
                return shell._session.Revision;
            }
        }

        public void TrackWikiError(Exception error)
        {
            UsageTelemetry.TrackError(error, UsageErrorSource.Wiki);
        }

        public ISet<ChatChannel> ChatChannels
        {
            get
            {
                return shell._chatChannels;
            }
        }

        public string? CharacterName
        {
            get
            {
                return shell._characterName;
            }
        }

        public InventoryReadModel? Inventory
        {
            get
            {
                return shell._questInventory;
            }
        }

        public MoteInventoryReadModel? Motes()
        {
            return shell._questInventory.Motes(shell._characterName);
        }

        public WikiActivitySnapshot? WikiActivity()
        {
            return shell._wikiRepository.GetActivity();
        }

        public QuestWikiActivity? QuestWikiActivity()
        {
            return shell.GetQuestWikiActivity();
        }

        public bool CanSaveMobData
        {
            get
            {
                return shell._mobSaveEnabled;
            }
        }

        public bool IsMobInfoEnabled
        {
            get
            {
                return shell._settings.Overlays["mobinfo"].Visible;
            }
        }

        public MobDetails GetMob(string zone, string mob)
        {
            return shell._session.GetMob(zone, mob);
        }

        public Task LookupMobAsync(string mob, string zone, bool force, CancellationToken token,
            Action<string> report, WikiPriority priority)
        {
            return shell.LookupMobInfoAsync(mob, zone, force, token, priority, report);
        }

        public void OpenMobWiki(string mob, string zone, Action<string> report)
        {
            shell.OpenMobWiki(mob, zone, report);
        }

        public Task ResetResistancesAsync(string zone, string mob)
        {
            return shell.ResetMobResistancesAsync(zone, mob);
        }

        public void PersistTimeout(double seconds)
        {
            shell._settings.MobInfoTimeoutSeconds = seconds;
            shell.SaveSettingsInBackground();
        }

        public long Revision
        {
            get
            {
                return shell._session.Revision;
            }
        }

        public bool CanSaveNpcData
        {
            get
            {
                return shell._npcSaveEnabled;
            }
        }

        public IReadOnlyList<NpcCatalogEntry> SearchNpcs(string filter)
        {
            return shell._session.SearchNpcs(filter);
        }

        public Task<NpcReadModel?> GetNpcAsync(string mob, string zone)
        {
            return shell._session.GetNpcAsync(shell._tracking, mob, zone);
        }

        public IReadOnlyList<NpcSpellDetails> NpcSpellDetails(string zone, string mob)
        {
            return shell._session.NpcSpellDetails(zone, mob);
        }

        public void PersistSearch(string search)
        {
            shell._settings.NpcSearch = search;
        }

        public void PersistSelection(string? mob, string? zone)
        {
            shell._settings.NpcSelectedMob = mob;
            shell._settings.NpcSelectedZone = zone;
            shell.SaveSettingsInBackground();
        }

        public void PersistView(int view)
        {
            shell._settings.NpcView = view;
            shell.SaveSettingsInBackground();
        }

        public void TrackNpcLookup()
        {
            UsageTelemetry.TrackFeature(UsageFeature.NpcLookup);
        }

        public void TrackNpcWikiRefresh()
        {
            UsageTelemetry.TrackFeature(UsageFeature.NpcWikiRefresh);
        }

        public void ShowDpsHistory(NpcReadModel npc)
        {
            new NpcDpsHistoryWindow(npc) { Owner = shell._dock }.Show();
        }

        public void OpenLink(string url)
        {
            shell.OpenWiki(url);
        }

        public void OpenItemWiki(string item)
        {
            shell.OpenWiki(WikiLinks.PageUrl(WikiLinks.ItemTitle(item)));
        }

        public async void LookupQuestReferences(string item)
        {
            await shell.LookupLootItemAsync(item);
        }

        public bool HasQuestReferences(string item)
        {
            return shell.HasQuestReferences(item);
        }

        public void ShowBreakdown(AbilityBreakdown breakdown)
        {
            UsageTelemetry.TrackFeature(UsageFeature.AbilityBreakdown);
            new AbilityBreakdownWindow(breakdown) { Owner = shell._dock }.Show();
        }

        public void ToggleDock(OverlayViewModel overlay)
        {
            string key = overlay.Key;
            shell.Dispatcher.BeginInvoke(() =>
            {
                if (shell._dock.IsPanelInActiveWorkspace(key))
                {
                    shell.FloatPanel(key);
                }
                else
                {
                    shell.SetDocked(key, true);
                }
            });
        }

        public void MoveToWorkspace(OverlayViewModel overlay, string workspaceId)
        {
            shell._dock.MovePanelToWorkspace(overlay.Key, workspaceId);
        }
    }
}
