using System.Text.Json;
using System.Text.Json.Serialization;
using EqLog.Core.Parsing;
using EqLog.Core.Triggers;

namespace EqLog.Application.Settings;

public sealed record SpellDamageEffectPreference(bool Selected, string Seconds);

public sealed class OverlayPlacement
{
    public double Left
    {
        get; set;
    }

    public double Top
    {
        get; set;
    }

    public double Width
    {
        get; set;
    }

    public double Height
    {
        get; set;
    }

    public bool Visible { get; set; } = true;

    /// <summary>Shown as a tile in the docked-panels window instead of as a floating overlay.</summary>
    public bool Docked
    {
        get; set;
    }

    /// <summary>Individual text size; null inherits the previous global setting when first loaded.</summary>
    public double? FontSize
    {
        get; set;
    }

    /// <summary>Individual background opacity; null inherits the previous global setting when first loaded.</summary>
    public double? BackgroundOpacity
    {
        get; set;
    }

    /// <summary>Individual mouse-over background opacity; null uses the normal background opacity.</summary>
    public double? HoverBackgroundOpacity
    {
        get; set;
    }

    /// <summary>Individual floating-window click-through lock; null inherits the previous global lock.</summary>
    public bool? Locked
    {
        get; set;
    }

    /// <summary>Tile size in the docked-panels window (0 = use the overlay size).</summary>
    public double DockWidth
    {
        get; set;
    }

    public double DockHeight
    {
        get; set;
    }

    /// <summary>Freeform canvas position, separate from the floating-window position.</summary>
    public double? DockLeft
    {
        get; set;
    }

    public double? DockTop
    {
        get; set;
    }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData
    {
        get; set;
    }

    public OverlayPlacement Clone()
    {
        var copy = (OverlayPlacement)MemberwiseClone();
        copy.ExtensionData = SettingsExtensionData.Copy(ExtensionData);
        return copy;
    }
}

/// <summary>
/// Keeps settings this version does not recognize (for example, ones added by a newer build) so saving
/// does not delete them when an older version runs or installs an update.
/// </summary>
internal static class SettingsExtensionData
{
    public static Dictionary<string, JsonElement>? Copy(Dictionary<string, JsonElement>? source)
    {
        return source is null ? null : new Dictionary<string, JsonElement>(source, source.Comparer);
    }
}

public sealed class DockWindowSettings : IJsonOnDeserialized
{
    public double? Left
    {
        get; set;
    }

    public double? Top
    {
        get; set;
    }

    public double Width
    {
        get; set;
    }

    public double Height
    {
        get; set;
    }

    public bool Maximized
    {
        get; set;
    }

    /// <summary>Show the settings side panel.</summary>
    public bool SidePanelOpen { get; set; } = true;

    /// <summary>Width of the settings side panel; 0 until first saved.</summary>
    public double SidePanelWidth
    {
        get; set;
    }

    /// <summary>
    /// Automatically rearrange docked panels (reflow to fill empty space). When false, panels move only when
    /// the user drags or resizes them.
    /// </summary>
    public bool AutoArrange
    {
        get; set;
    }

    /// <summary>Tile order by overlay key.</summary>
    public List<string> Order { get; set; } = [];

    public List<DockWorkspaceSettings> Workspaces { get; set; } = [];

    public string? ActiveWorkspaceId
    {
        get; set;
    }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData
    {
        get; set;
    }

    void IJsonOnDeserialized.OnDeserialized()
    {
        // 1.0.23 also wrote the computed ActiveWorkspace; it is derived from Workspaces, so don't carry it forward.
        ExtensionData?.Remove(nameof(ActiveWorkspace));
    }

    public DockWorkspaceSettings EnsureActiveWorkspace(IReadOnlyDictionary<string, OverlayPlacement> overlays)
    {
        Workspaces ??= [];
        if (Workspaces.Count == 0)
        {
            var dashboard = new DockWorkspaceSettings { Name = "Dashboard" };
            foreach (var (key, placement) in overlays)
            {
                if (placement.Docked)
                {
                    dashboard.Panels[key] = DockPanelSettings.From(placement);
                }
            }

            Workspaces.Add(dashboard);
        }

        var active = Workspaces.FirstOrDefault(workspace =>
            !workspace.Deleted && workspace.Id == ActiveWorkspaceId);
        if (active is null)
        {
            active = Workspaces.FirstOrDefault(workspace => !workspace.Deleted);
        }

        if (active is null)
        {
            active = new DockWorkspaceSettings { Name = "Dashboard" };
            Workspaces.Add(active);
        }

        ActiveWorkspaceId = active.Id;
        return active;
    }

    [JsonIgnore]
    public DockWorkspaceSettings ActiveWorkspace
    {
        get
        {
            return EnsureActiveWorkspace(new Dictionary<string, OverlayPlacement>());
        }
    }

    public DockWorkspaceSettings CreateWorkspace(string name)
    {
        var workspace = new DockWorkspaceSettings { Name = name };
        Workspaces.Add(workspace);
        ActiveWorkspaceId = workspace.Id;
        return workspace;
    }

    public bool DeleteWorkspace(string id)
    {
        var workspace = Workspaces.FirstOrDefault(candidate =>
            !candidate.Deleted && candidate.Id == id);
        if (workspace is null || Workspaces.Count(candidate => !candidate.Deleted) <= 1)
        {
            return false;
        }

        workspace.Deleted = true;
        if (ActiveWorkspaceId == id)
        {
            ActiveWorkspaceId = Workspaces.First(candidate => !candidate.Deleted).Id;
        }

        return true;
    }

    public bool RestoreWorkspace(string id)
    {
        var workspace = Workspaces.FirstOrDefault(candidate =>
            candidate.Deleted && candidate.Id == id);
        if (workspace is null)
        {
            return false;
        }

        workspace.Deleted = false;
        ActiveWorkspaceId = workspace.Id;
        return true;
    }

    public bool IsPanelInAnyWorkspace(string key)
    {
        return Workspaces.Any(workspace => !workspace.Deleted && workspace.Panels.ContainsKey(key));
    }

    public void MovePanelToWorkspace(string key, string? targetWorkspaceId, DockPanelSettings fallback)
    {
        var activeWorkspaces = Workspaces.Where(workspace => !workspace.Deleted).ToArray();
        var sourcePlacement = activeWorkspaces
            .Select(workspace => workspace.Panels.TryGetValue(key, out var panel) ? panel : null)
            .FirstOrDefault(panel => panel is not null);
        var target = targetWorkspaceId is null
            ? null
            : activeWorkspaces.FirstOrDefault(workspace => workspace.Id == targetWorkspaceId);
        if (targetWorkspaceId is not null && target is null)
        {
            return;
        }

        DockPanelSettings? targetPlacement = null;
        if (target is not null)
        {
            target.Panels.TryGetValue(key, out targetPlacement);
        }

        foreach (var workspace in activeWorkspaces)
        {
            if (workspace != target)
            {
                workspace.UndockPanel(key);
            }
        }

        if (target is null)
        {
            return;
        }

        target.Panels[key] = targetPlacement?.Clone() ?? sourcePlacement?.Clone() ?? fallback.Clone();
        ActiveWorkspaceId = target.Id;
    }

    public DockWindowSettings Clone()
    {
        var copy = (DockWindowSettings)MemberwiseClone();
        copy.Order = Order is null ? null! : [.. Order];
        copy.Workspaces = Workspaces is null
            ? null!
            : Workspaces.Select(workspace => workspace.Clone()).ToList();
        copy.ExtensionData = SettingsExtensionData.Copy(ExtensionData);
        return copy;
    }
}

public sealed class DockWorkspaceSettings
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = "Workspace";

    public bool Deleted
    {
        get; set;
    }

    public Dictionary<string, DockPanelSettings> Panels { get; set; } = [];

    public Dictionary<string, DockPanelSettings> UndockedPanels { get; set; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData
    {
        get; set;
    }

    public void UndockPanel(string key)
    {
        if (Panels.Remove(key, out var placement))
        {
            UndockedPanels[key] = placement.Clone();
        }
    }

    public void DockPanel(string key, DockPanelSettings fallback)
    {
        if (!Panels.ContainsKey(key))
        {
            Panels[key] = UndockedPanels.Remove(key, out var saved) ? saved.Clone() : fallback.Clone();
        }
    }

    public DockWorkspaceSettings Clone()
    {
        var copy = (DockWorkspaceSettings)MemberwiseClone();
        copy.Panels = Panels is null
            ? null!
            : Panels.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), Panels.Comparer);
        copy.UndockedPanels = UndockedPanels.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), UndockedPanels.Comparer);
        copy.ExtensionData = SettingsExtensionData.Copy(ExtensionData);
        return copy;
    }
}

public sealed class DockPanelSettings
{
    public double DockWidth
    {
        get; set;
    }

    public double DockHeight
    {
        get; set;
    }

    public double? DockLeft
    {
        get; set;
    }

    public double? DockTop
    {
        get; set;
    }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData
    {
        get; set;
    }

    public static DockPanelSettings From(OverlayPlacement placement)
    {
        return new DockPanelSettings
        {
            DockWidth = placement.DockWidth,
            DockHeight = placement.DockHeight,
            DockLeft = placement.DockLeft,
            DockTop = placement.DockTop,
        };
    }

    public DockPanelSettings Clone()
    {
        var copy = (DockPanelSettings)MemberwiseClone();
        copy.ExtensionData = SettingsExtensionData.Copy(ExtensionData);
        return copy;
    }
}

public sealed class AppSettings
{
    /// <summary>Explicit log file. When null the newest eqlog file in <see cref="LogDirectory"/> is used.</summary>
    public string? LogPath
    {
        get; set;
    }

    public string? LogDirectory
    {
        get; set;
    }

    /// <summary>Switch automatically when a newer eqlog file appears (e.g. you log in another character).</summary>
    public bool FollowNewest { get; set; } = true;

    public bool Locked
    {
        get; set;
    }

    /// <summary>Hide floating overlays while EverQuest is inactive without changing their dock placement.</summary>
    public bool OnlyWhenGameVisible { get; set; } = true;

    public bool HoverOnlyOverlayChrome
    {
        get; set;
    }

    public double BackgroundOpacity { get; set; } = 0.55;

    public double FontSize { get; set; } = 13;

    /// <summary>Scale applied to application text, images, and controls; individual panel font sizes remain separate.</summary>
    public double DisplayScale { get; set; } = 1;

    public bool ResetOnLogin { get; set; } = true;
    public bool CheckForUpdatesOnStartup { get; set; } = true;
    public bool AutomaticallyDownloadUpdates { get; set; } = true;
    public bool ShareUsageTelemetry
    {
        get; set;
    }

    /// <summary>Player-chosen name that identifies signed live EQLWiki lookups; empty falls back to the character or install name.</summary>
    public string WikiLookupName { get; set; } = "";

    /// <summary>Random per-install lookup name, generated once and used when no name is entered and no character is known.</summary>
    public string WikiInstallName { get; set; } = "";
    public double MobInfoTimeoutSeconds { get; set; } = 5;
    public string NpcSearch { get; set; } = "";
    public int NpcView
    {
        get; set;
    }
    public string? NpcSelectedMob
    {
        get; set;
    }
    public string? NpcSelectedZone
    {
        get; set;
    }
    public string SkyClass { get; set; } = "All classes";
    public int SkyView
    {
        get; set;
    }
    public string SkyFilter { get; set; } = "";
    public string Tradeskill { get; set; } = "Alchemy";
    public string TradeskillSearch { get; set; } = "";
    public string TradeskillRecipe { get; set; } = "";
    public bool TradeskillSortByTrivial { get; set; }
    public bool TradeskillCurrentZoneOnly { get; set; }

    /// <summary>Watched Plane of Sky quests as "Class|Quest name" keys; may span classes.</summary>
    public List<string> SkyWatched { get; set; } = [];
    public bool QuestRecentFirst { get; set; } = true;
    public string QuestFilter { get; set; } = "";
    public int LootGrouping
    {
        get; set;
    }

    /// <summary>0 = recent finds, 1 = grouped by most recent, 2 = grouped by item name.</summary>
    public int ForageGrouping
    {
        get; set;
    }

    public bool DpsExpandedView
    {
        get; set;
    }

    /// <summary>Show the known-spells list beneath active spell timers.</summary>
    public bool SpellTimersShowKnownSpells { get; set; } = true;

    public Dictionary<string, SpellDamageEffectPreference> SpellDamageEffects { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Null follows Windows app appearance; a palette fixes the user's selected theme.</summary>
    public EqLog.Core.ThemePalette? Theme
    {
        get; set;
    }

    public Dictionary<string, OverlayPlacement> Overlays { get; set; } = [];

    public DockWindowSettings DockWindow { get; set; } = new();

    public List<ChatChannel> ChatChannels
    {
        get; set;
    } =
        [ChatChannel.Tell, ChatChannel.Group, ChatChannel.Guild, ChatChannel.Raid, ChatChannel.Fellowship, ChatChannel.Say, ChatChannel.Shout];

    /// <summary>Custom alerts. They fire only for lines written while the app is following the log, never for history.</summary>
    public List<AlertTrigger> Triggers { get; set; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData
    {
        get; set;
    }

    /// <summary>
    /// Copy of the persisted object graph (collections and mutable children; strings are shared),
    /// so serialization can stream on a worker thread while the UI keeps editing the live settings.
    /// </summary>
    public AppSettings Snapshot()
    {
        var copy = (AppSettings)MemberwiseClone();
        copy.SpellDamageEffects = new(SpellDamageEffects ?? [], StringComparer.OrdinalIgnoreCase);
        copy.SkyWatched = SkyWatched is null ? null! : [.. SkyWatched];
        copy.Theme = Theme?.Clone();
        copy.Overlays = Overlays is null
            ? null!
            : Overlays.ToDictionary(pair => pair.Key, pair => pair.Value?.Clone()!, Overlays.Comparer);
        copy.DockWindow = DockWindow?.Clone()!;
        copy.ChatChannels = ChatChannels is null ? null! : [.. ChatChannels];
        copy.Triggers = Triggers is null ? null! : Triggers.Select(trigger => trigger?.Clone()!).ToList();
        copy.ExtensionData = SettingsExtensionData.Copy(ExtensionData);
        return copy;
    }
}
