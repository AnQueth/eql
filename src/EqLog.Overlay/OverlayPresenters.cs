using System.Windows.Media;
using EqLog.Core;
using EqLog.Core.Parsing;
using EqLog.Core.Tracking;
using EqLog.Core.Triggers;
using EqLog.Application.Sessions;
using EqLog.Application.Inventory;
using EqLog.Application.Motes;
using EqLog.Application.Presentation;

namespace EqLog.Overlay;

/// <summary>An overlay's header and rows. <paramref name="TitleMob"/> shows that mob's portrait beside the title.</summary>
public sealed record OverlayContent(string Title, string? Subtitle, IReadOnlyList<OverlayRow> Rows, string? TitleLink = null,
    string? TitleMob = null);

public sealed record OverlayDefinition(string Key, string Caption, double Width, double Height, bool AutoScroll, Func<EngineSnapshot, EngineQuerySnapshot, OverlayView, OverlayContent> Render);

/// <summary>An alert currently on screen. A non-null <paramref name="Countdown"/> marks a delayed alert that is still waiting;
/// <paramref name="Progress"/> is how much of its wait has passed (0-1).
/// <paramref name="UntilEndKey"/> identifies an alert retained until its end match;
/// <paramref name="Id"/> identifies the individual alert or countdown for dismissal.</summary>
public sealed record ActiveAlert(string Text, Brush Color, DateTime Expires, AlertEffect Effect = AlertEffect.None,
    string? Countdown = null, double Progress = 0, string? UntilEndKey = null, Guid? Id = null);

/// <summary>Per-render options the presenters need from the app.</summary>
public sealed record OverlayView(ISet<ChatChannel> ChatChannels, IReadOnlyList<ActiveAlert> Alerts, int LootGrouping = 0,
    InventoryReadModel? Inventory = null, WikiActivitySnapshot? WikiActivity = null, QuestWikiActivity? QuestWiki = null,
    IReadOnlyList<ChatEvent>? RecentChat = null, string? CharacterName = null,
    string ItemFilter = "", MoteInventoryReadModel? MoteInventory = null, bool ShowKnownSpells = true, int ForageGrouping = 0);

/// <summary>Quest enrichment work waiting outside the shared HTTP scheduler.</summary>
public sealed record QuestWikiActivity(string Summary, string Status, string? ActiveItem, IReadOnlyList<string> Queued, bool HasError);

/// <summary>Turns engine snapshots into overlay rows.</summary>
public static class OverlayPresenters
{
    private static readonly Brush YouBar = Frozen(Color.FromArgb(150, 40, 120, 220));
    private static readonly Brush OtherBar = Frozen(Color.FromArgb(110, 110, 110, 130));
    private static readonly Brush TakenBar = Frozen(Color.FromArgb(140, 190, 50, 50));
    private static readonly Brush HealBar = Frozen(Color.FromArgb(140, 40, 160, 70));
    private static readonly Brush TimerBar = Frozen(Color.FromArgb(150, 30, 150, 160));
    private static readonly Brush CharmBar = Frozen(Color.FromArgb(160, 150, 60, 200));
    private static readonly Brush WarnBar = Frozen(Color.FromArgb(180, 220, 120, 20));
    private static readonly Brush WornBar = Frozen(Color.FromArgb(170, 200, 40, 40));
    private static readonly IReadOnlyDictionary<string, Brush> DefaultThemeBrushes =
        ThemePalette.OptionalColorDefaults.ToDictionary(pair => pair.Key,
            pair => Frozen((Color)ColorConverter.ConvertFromString(pair.Value)), StringComparer.Ordinal);
    private static Brush Dim
    {
        get
        {
            return ThemeBrush("OverlayDim");
        }
    }

    private static Brush Header
    {
        get
        {
            return ThemeBrush("OverlayHeader");
        }
    }

    private static Brush Bad
    {
        get
        {
            return ThemeBrush("OverlayBad");
        }
    }

    private static Brush Warn
    {
        get
        {
            return ThemeBrush("OverlayWarn");
        }
    }

    private static Brush Good
    {
        get
        {
            return ThemeBrush("OverlayGood");
        }
    }

    /// <summary>The active theme's overlay text brush, falling back to the built-in default color.</summary>
    private static Brush ThemeBrush(string key)
    {
        if (System.Windows.Application.Current?.TryFindResource(key) is Brush brush)
        {
            return brush;
        }

        return DefaultThemeBrushes[key];
    }

    private static readonly Dictionary<ChatChannel, Brush> ChatColors = new()
    {
        [ChatChannel.Tell] = Frozen(Color.FromRgb(230, 120, 255)),
        [ChatChannel.Group] = Frozen(Color.FromRgb(120, 200, 255)),
        [ChatChannel.Guild] = Frozen(Color.FromRgb(120, 255, 140)),
        [ChatChannel.Raid] = Frozen(Color.FromRgb(255, 160, 80)),
        [ChatChannel.Fellowship] = Frozen(Color.FromRgb(160, 255, 220)),
        [ChatChannel.Say] = Brushes.White,
        [ChatChannel.Shout] = Frozen(Color.FromRgb(255, 100, 100)),
        [ChatChannel.Auction] = Frozen(Color.FromRgb(120, 230, 120)),
        [ChatChannel.OutOfCharacter] = Frozen(Color.FromRgb(140, 220, 140)),
        [ChatChannel.Channel] = Frozen(Color.FromRgb(200, 200, 160)),
    };

    public static readonly IReadOnlyList<OverlayDefinition> All =
    [
        new("dps", "DPS", 300, 220, false, Dps),
        new("spellhistory", "Spell Damage History", 680, 520, false, (_, _, _) => new("Spell Damage History", null, [])),
        new("taken", "Damage Taken", 280, 180, false, Taken),
        new("heals", "Healing", 280, 220, false, Heals),
        new("timers", "Spell Timers", 300, 200, false, Timers),
        new("session", "Session", 260, 230, false, Session),
        new("loot", "Loot", 320, 220, false, Loot),
        new("forage", "Forage", 300, 260, false, Forage),
        new("chat", "Chat", 420, 200, true, Chat),
        new("spells", "Spell Casting", 300, 220, false, Spells),
        new("alerts", "Alerts", 420, 140, false, Alerts),
        new("spawns", "Spawn Timers", 300, 200, false, Spawns),
        new("motes", "Motes", 300, 320, false, Motes),
        new("quests", "Quest Opportunities", 420, 320, false, (_, _, _) => new("Quest Opportunities", null, [])),
        new("sky", "Sky Quest Tracker", 380, 420, false, (_, _, _) => new("Sky Quest Tracker", null, [])),
        new("tradeskills", "Tradeskills", 520, 580, false, (_, _, _) => new("Tradeskills", null, [])),
        new("mobinfo", "Mob Info", 540, 620, false, (_, _, _) => new("Mob Info", null, [])),
        new("npcs", "NPC Compendium", 620, 720, false, (_, _, _) => new("NPC Compendium", null, [])),
        new("wiki", "Wiki Activity", 480, 360, false, WikiActivity),
        new("inventory", "Inventory & Loot Quests", 680, 620, false, (_, _, _) => new("Inventory & Loot Quests", null, [])),
        new("itemupgrades", "Item Upgrades", 460, 320, false, ItemUpgrades),
        new("moteplan", "Mote Upgrade Planner", 520, 560, false, (_, _, _) => new("Mote Upgrade Planner", null, [])),
        new("exaltations", "Exaltations", 620, 560, false, (_, _, _) => new("Exaltations", null, [])),
        new("merge", "Ready to Merge", 680, 620, false, (_, _, _) => new("Ready to Merge", null, [])),
        new("leveling", "Leveling Analyzer", 680, 620, false, (_, _, _) => new("Leveling Analyzer", null, [])),
    ];

    private const int MaxRequestRows = 15;
    private const int MaxQueuedTooltipItems = 40;

    /// <summary>Matches a typed item-name fragment without case sensitivity or surrounding whitespace.</summary>
    internal static bool MatchesItemName(string item, string filter)
    {
        return item.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static OverlayContent ItemUpgrades(EngineSnapshot _, EngineQuerySnapshot __, OverlayView view)
    {
        string? character = view.CharacterName;
        var upgrades = view.Inventory?.RecentUpgrades
            .Where(entry => character is not null &&
                entry.Character.Equals(character, StringComparison.OrdinalIgnoreCase) &&
                MatchesItemName(entry.Item, view.ItemFilter))
            .OrderByDescending(entry => entry.TimeUtc)
            .Take(100)
            .ToArray() ?? [];
        var rows = new List<OverlayRow>();
        if (character is null)
        {
            rows.Add(new("Waiting for a character inventory export.", Wrap: true, Foreground: Dim));
        }
        else if (upgrades.Length == 0)
        {
            rows.Add(new(string.IsNullOrWhiteSpace(view.ItemFilter)
                ? "No item rank-ups recorded. A new export showing a higher +rank will appear here."
                : "No item rank-ups match the item filter.",
                Wrap: true, Foreground: Dim));
        }
        else
        {
            foreach (var upgrade in upgrades)
            {
                string previous = upgrade.PreviousRank == 0 ? "+0" : $"+{upgrade.PreviousRank}";
                string current = upgrade.NewRank == 0 ? "+0" : $"+{upgrade.NewRank}";
                rows.Add(new(upgrade.Item, $"{previous} to {current}",
                    Details: upgrade.TimeUtc.ToLocalTime().ToString("g"), Bold: true, IconItem: upgrade.Item));
            }
        }

        return new("Item Upgrades", character, rows);
    }

    private static OverlayContent WikiActivity(EngineSnapshot _, EngineQuerySnapshot __, OverlayView view)
    {
        var activity = view.WikiActivity;
        var rows = new List<OverlayRow>();
        if (activity is null)
        {
            rows.Add(new("Wiki monitor unavailable", Foreground: Warn));
            return new("Wiki Activity", null, rows);
        }
        if (view.QuestWiki is { } quest)
        {
            rows.Add(new("Item quest scan", Foreground: Header, Bold: true,
                ToolTip: "Checks the wiki for quests that use each item your character carries. " +
                    "Runs in the background one item at a time; results are saved so each item is only checked again after a week."));
            rows.Add(new(quest.Summary, Wrap: true, Foreground: Dim));
            if (quest.ActiveItem is not null && !quest.HasError)
            {
                rows.Add(new($"Now checking: {quest.ActiveItem}", "Finding quests", LootItem: quest.ActiveItem));
            }
            else
            {
                rows.Add(new(quest.Status, Wrap: true, Foreground: quest.HasError ? Bad : Dim));
            }
        }
        int sending = activity.Requests.Count(r => r.State == "Sending");
        int waiting = activity.Requests.Count - sending;
        rows.Add(new("Wiki downloads", activity.Requests.Count == 0 ? "None" : $"{sending:N0} downloading · {waiting:N0} waiting",
            Foreground: Header, Bold: true,
            ToolTip: "Requests to the wiki website. To stay within the wiki's limits, at most 2 run at once and " +
                "a new one starts at most once per second. If the wiki says it is busy, all downloads pause."));
        // Plain text rows (URL in the tooltip) keep the per-second elapsed refresh cheap; a table per request
        // meant rebuilding a grid for every request every second.
        foreach (var request in activity.Requests.Take(MaxRequestRows))
        {
            var (label, kind) = DescribeWikiWork(request.Name);
            double elapsed = (DateTime.UtcNow - request.StartedUtc).TotalSeconds;
            string attempt = request.Attempt > 1 ? $" · try {request.Attempt} of 4" : "";
            rows.Add(new(label, $"{kind} · {DescribeRequestState(request.State)}{attempt} · {elapsed:0}s",
                ToolTip: $"{DescribePriority(request.Priority)}\n{request.Url}"));
        }
        if (activity.Requests.Count > MaxRequestRows)
        {
            rows.Add(new($"{activity.Requests.Count - MaxRequestRows:N0} more downloads waiting", Foreground: Dim));
        }
        if (activity.Requests.Count == 0)
        {
            rows.Add(new(activity.Operations.Count > 0 ? "Reading saved wiki data" :
                view.QuestWiki is { ActiveItem: not null } or { Queued.Count: > 0 }
                    ? "Nothing downloading right now - checking saved results" : "Idle - nothing to do",
                Wrap: true, Foreground: Dim));
        }
        var requestNames = activity.Requests.Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Background work (such as icon lookups for every spawn and item row) can queue hundreds of operations;
        // listing them all rebuilt a huge, non-virtualized row list every second and froze the UI.
        var operations = activity.Operations.Where(o => !requestNames.Contains(o)).ToList();
        foreach (string operation in operations.Take(MaxRequestRows))
        {
            var (label, kind) = DescribeWikiWork(operation);
            rows.Add(new(label, $"{kind} · reading saved data", Foreground: Dim));
        }
        if (operations.Count > MaxRequestRows)
        {
            rows.Add(new($"{operations.Count - MaxRequestRows:N0} more lookups waiting", Foreground: Dim));
        }
        if (view.QuestWiki is { Queued.Count: > 0 } backlog)
        {
            rows.Add(new("Items still to scan", $"{backlog.Queued.Count:N0}", Foreground: Header,
                Bold: true, QuestHeading: true,
                ToolTip: "Items that have not been checked for quests yet. They are checked automatically in this order."));
            foreach (string item in backlog.Queued.Take(10))
            {
                rows.Add(new(item, "Not checked yet", Foreground: Dim, LootItem: item));
            }
            if (backlog.Queued.Count > 10)
            {
                int hidden = backlog.Queued.Count - 10;
                string tooltip = string.Join("\n", backlog.Queued.Skip(10).Take(MaxQueuedTooltipItems));
                if (hidden > MaxQueuedTooltipItems)
                {
                    tooltip += $"\n… and {hidden - MaxQueuedTooltipItems:N0} more";
                }
                rows.Add(new($"{hidden:N0} more waiting (hover to view)", Foreground: Dim, ToolTip: tooltip));
            }
        }
        rows.Add(new("Recent results", Foreground: Header, Bold: true, QuestHeading: true,
            ToolTip: "The last 30 finished lookups. \"Saved\" means the answer was already stored and no download was needed."));
        foreach (var entry in activity.Recent)
        {
            var (label, kind) = DescribeWikiWork(entry.Name);
            string outcome = entry.IsError ? "Failed" :
                entry.Message.StartsWith("Cache hit", StringComparison.Ordinal) ? $"{kind} · saved" : $"{kind} · done";
            rows.Add(new($"{entry.TimeUtc.ToLocalTime():HH:mm:ss} {label}", outcome,
                Foreground: entry.IsError ? Bad : Dim, Details: entry.IsError ? entry.Message : null,
                ToolTip: entry.IsError ? null : entry.Message));
        }
        return new("Wiki Activity", "What the overlay is looking up on the wiki", rows);
    }

    /// <summary>Turns an internal lookup key such as <c>quest:Item</c> into a readable name and lookup kind.</summary>
    private static (string Label, string Kind) DescribeWikiWork(string name)
    {
        int colon = name.IndexOf(':');
        if (colon <= 0)
        {
            return (name, "Lookup");
        }
        string prefix = name[..colon];
        string rest = name[(colon + 1)..];
        if (prefix is "icon" or "tradeskill")
        {
            int second = rest.IndexOf(':');
            if (second >= 0)
            {
                rest = rest[(second + 1)..];
            }
        }
        string kind = prefix switch
        {
            "quest" => "Quests",
            "mob" => "Mob info",
            "spell" => "Spell info",
            "item-effects" => "Item effects",
            "icon" => "Icon",
            "tradeskill" => "Recipe",
            _ => "Lookup",
        };
        if (kind is "Mob info" or "Spell info" && !rest.Any(char.IsLower))
        {
            // Mob and spell lookup keys are upper-cased for matching; show them readably.
            rest = System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(rest.ToLowerInvariant());
        }
        return kind == "Lookup" ? (name, kind) : (rest, kind);
    }

    private static string DescribeRequestState(string state)
    {
        if (state == "Sending")
        {
            return "downloading";
        }
        if (state == "Queued / pacing")
        {
            return "waiting its turn";
        }
        if (state.StartsWith("Retry backoff: HTTP 429", StringComparison.Ordinal))
        {
            return "wiki busy, will retry";
        }
        if (state.StartsWith("Retry backoff: HTTP", StringComparison.Ordinal))
        {
            return "wiki error, will retry";
        }
        if (state.StartsWith("Retry backoff", StringComparison.Ordinal))
        {
            return "connection problem, will retry";
        }
        return state;
    }

    private static string DescribePriority(WikiPriority priority)
    {
        return priority switch
        {
            WikiPriority.RealTime => "Urgent: needed for what is on screen now",
            WikiPriority.Interactive => "Requested by you",
            _ => "Background: runs when nothing more important is waiting",
        };
    }

    private static OverlayContent Motes(EngineSnapshot s, EngineQuerySnapshot _, OverlayView view)
    {
        var rows = new List<OverlayRow>();
        var model = (view.MoteInventory ?? MoteInventoryReadModel.Empty).Prepare(s.Motes, s.Now);
        string inventoryTip = (model.ExportTime is DateTime exported
            ? $"Export {exported.ToLocalTime():g}; owned counts are confirmed by this export."
            : "No inventory export: export inventory to confirm owned counts.") +
            "\nOwned excludes collection, installed items and historical drops." +
            "\nLoot logs do not change Owned. Run /outputfile inventory after looting, spending, or moving motes or fragments to refresh.";
        string valuesTip =
            "Fragments add twice the points of their named mote, with the same gear rank limit. " +
            "In the Gear/Spell column, the first number is for gear; the second is for spells.\n" +
            "The ≤+N part means this resource works on gear at +N or lower. Motes and fragments work on spells at any rank.\n" +
            "Example: 5/16 ≤+4 means 5 gear points at +4 or lower, or 16 spell points at any rank. " +
            "Values are from the EQLWiki Mote Guide.";
        rows.Add(new("Tier", "Session (all)", Foreground: Header, Bold: true,
            ExtraColumn: "Owned", ToolTip: valuesTip + "\n\n" + inventoryTip, ValueColumn: "Gear/Spell",
            Tone: OverlayRowTone.TableHeader));
        int group = -1;
        foreach (var tier in model.Tiers)
        {
            bool fragment = tier.IsFragment;
            if (!fragment || group < 0)
            {
                group++;
            }

            var tone = OverlayRowTone.TableRow;
            if (group % 2 == 1)
            {
                tone = OverlayRowTone.TableRowBanded;
            }

            Brush? foreground = null;
            if (tier.SessionCount > 0)
            {
                foreground = Good;
            }

            string value = tier.Rank.HasValue
                ? $"{tier.EquipmentPoints}/{tier.SpellPoints} ≤+{tier.MaximumEquipmentRank}" : "?";
            string tip = tier.Rank.HasValue
                ? $"{tier.ItemName} (rank {tier.Rank})\n" +
                    $"Adds {tier.EquipmentPoints} points to gear at +{tier.MaximumEquipmentRank} or lower.\n" +
                    $"Adds {tier.SpellPoints} points to spells at any rank.\n\n" + inventoryTip
                : $"No upgrade value is known for {tier.Tier}.\n\n{inventoryTip}";
            rows.Add(new(tier.Tier, $"{tier.SessionCount}  ({tier.AllTimeCount})",
                Foreground: foreground,
                LootItem: tier.ItemName, ExtraColumn: tier.Owned?.ToString("N0") ?? "?",
                ToolTip: tip, ValueColumn: value, Tone: tone, Nested: fragment));
        }

        rows.Add(new("Total", $"{model.SessionTotal}  ({model.AllTimeTotal})", Bold: true,
            ExtraColumn: model.OwnedTotal?.ToString("N0") ?? "?", ToolTip: inventoryTip, ValueColumn: "",
            Tone: OverlayRowTone.TableTotal));

        if (model.Recent.Count > 0)
        {
            rows.Add(new("Recent", "", Foreground: Header, Bold: true, QuestHeading: true));
            foreach (var recent in model.Recent)
            {
                bool isYou = recent.Looter == Names.You;
                string who = isYou ? "" : $"[{recent.Looter}] ";
                string quantity = recent.Quantity > 1 ? $" x{recent.Quantity}" : "";
                rows.Add(new($"{who}{recent.Tier}{quantity}  {recent.Source}", recent.Time.ToString("HH:mm"),
                    Foreground: isYou ? null : Dim, LootItem: recent.ItemName));
            }
        }

        if (model.ZoneRates.Count > 0)
        {
            rows.Add(new("Drops here", "drops / kills", Foreground: Header, Bold: true, QuestHeading: true));
            foreach (var r in model.ZoneRates)
            {
                string rate = r.DropRate is double value ? $"  {value:P0}" : "";
                rows.Add(new(r.Mob, $"{r.Drops}/{r.Kills}{rate}", Link: WikiLinks.SearchUrl(r.Mob), Mob: r.Mob));
            }
        }

        return new("Motes", $"{model.SessionTotal} this session  {model.PerHour:0.#}/hr", rows);
    }

    private static OverlayContent Spawns(EngineSnapshot s, EngineQuerySnapshot queries, OverlayView __)
    {
        var sp = s.Spawns;
        var rows = new List<OverlayRow>();
        var ordered = sp.Timers
            .OrderBy(t => t.State switch { SpawnState.Due => 0, SpawnState.Dead => 1, SpawnState.Up => 2, _ => 3 })
            .ThenBy(t => t.RemainingSeconds ?? double.MaxValue)
            .ThenBy(t => t.Mob, StringComparer.OrdinalIgnoreCase);
        foreach (var t in ordered)
        {
            string source = t.UsesWiki ? " (wiki)" : "";
            string link = WikiLinks.SearchUrl(t.Mob);
            var tracking = sp.Zone is { } trackedZone
                ? new SpawnTrackChange(trackedZone, t.Mob, true)
                : null;
            switch (t.State)
            {
                case SpawnState.Due:
                    rows.Add(new(t.Mob, $"DUE +{Clock(-(t.RemainingSeconds ?? 0))}{source}", 1, WarnBar, Foreground: Warn, Bold: true, Link: link, SpawnTrack: tracking, Mob: t.Mob));
                    break;
                case SpawnState.Dead when t.RemainingSeconds is double rem && t.RespawnSeconds is double r:
                    rows.Add(new(t.Mob, Clock(rem) + source, 1 - (rem / r), rem <= 60 ? WarnBar : TimerBar, Link: link, SpawnTrack: tracking, Mob: t.Mob));
                    break;
                case SpawnState.Dead:
                    double ago = t.KilledAt is DateTime k ? (s.Now - k).TotalSeconds : 0;
                    rows.Add(new(t.Mob, $"dead {Clock(ago)} (learning)", Foreground: Dim, Link: link, SpawnTrack: tracking, Mob: t.Mob));
                    break;
                case SpawnState.Up:
                    rows.Add(new(t.Mob, $"up  seen {t.SeenAt:HH:mm}", Foreground: Good, Link: link, SpawnTrack: tracking, Mob: t.Mob));
                    break;
                default:
                    rows.Add(new(t.Mob, t.RespawnSeconds is double rs ? $"~{Clock(rs)}{source}" : "-", Foreground: Dim, Link: link, SpawnTrack: tracking, Mob: t.Mob));
                    break;
            }
        }

        if (sp.Zone is { } zone && string.Equals(queries.SpawnZone, zone, StringComparison.OrdinalIgnoreCase))
        {
            var candidates = queries.SpawnCandidates
                .Where(c => c.LikelyNamed && c.Info?.Tracked != true)
                .OrderBy(c => c.Mob, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (candidates.Count > 0)
            {
                rows.Add(new("Track mobs", Foreground: Header, Bold: true, QuestHeading: true));
                foreach (var candidate in candidates)
                {
                    rows.Add(new(candidate.Mob, "Track",
                        Foreground: Dim,
                        SpawnTrack: new SpawnTrackChange(zone, candidate.Mob, false)));
                }
            }
        }

        if (rows.Count == 0)
        {
            rows.Add(new(sp.Zone is null ? "No zone yet" : "No mobs available to track yet.", Foreground: Dim, Wrap: true));
        }

        return new("Spawn Timers", sp.Zone, rows);
    }

    private static OverlayContent Alerts(EngineSnapshot _, EngineQuerySnapshot __, OverlayView view)
    {
        var rows = view.Alerts.Reverse()
            .Select(a => a.Countdown is null
                ? new OverlayRow(a.Text, Foreground: a.Color, Wrap: true, Bold: true, Scale: 1.6, Effect: a.Effect,
                    DismissAlertId: a.Id)
                : new OverlayRow(a.Text, a.Countdown, a.Progress, TimerBar, Foreground: a.Color, DismissAlertId: a.Id))
            .ToList();
        return new("Alerts", null, rows);
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static string Short(double n)
    {
        return n switch
        {
            >= 1_000_000_000 => $"{n / 1_000_000_000:0.##}B",
            >= 1_000_000 => $"{n / 1_000_000:0.##}M",
            >= 10_000 => $"{n / 1_000:0.#}K",
            _ => $"{n:N0}",
        };
    }

    public static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    private static string Who(string name)
    {
        return name == Names.You ? "You" : name;
    }

    private static OverlayContent Dps(EngineSnapshot s, EngineQuerySnapshot _, OverlayView __)
    {
        var f = s.CurrentFight;
        string title = f is null ? "DPS" : $"{f.Target}";
        string? sub = f is null
            ? null
            : $"{Short(f.Total)} in {Clock(f.DurationSeconds)}  {Short(f.Dps)} dps  {(f.Killed ? "killed" : f.IsActive ? "active" : "ended")}";
        return new(title, sub, [], f is null ? null : WikiLinks.SearchUrl(f.Target));
    }

    internal static IReadOnlyList<OverlayRow> DpsAttackerRows(FightSnapshot fight)
    {
        return fight.Attackers.Take(10).Select(attacker =>
        {
            bool you = attacker.Name == Names.You;
            return new OverlayRow(
                Who(attacker.Name),
                $"{Short(attacker.Dps)} dps  {Short(attacker.Total)}  {attacker.Percent:0}%",
                attacker.Percent / 100,
                you ? YouBar : OtherBar,
                Bold: you, Breakdown: new(Who(attacker.Name), $"{fight.Target} · {Clock(fight.DurationSeconds)} fight · snapshot at click",
                    "DPS", attacker.Abilities, attacker.Timeline, fight.DurationSeconds, fight.Start, attacker.AbilityTimelines,
                    fight.DamageEvents.Where(e => string.Equals(e.Attacker, attacker.Name, StringComparison.OrdinalIgnoreCase)).ToArray(),
                    fight.IncomingDamageEvents));
        }).ToArray();
    }

    public static AbilityBreakdown FightBreakdown(FightSnapshot fight)
    {
        var details = CombatQueries.Fight(fight);
        return new(fight.Target, $"All attackers · {Clock(fight.DurationSeconds)} fight · snapshot at click", "DPS", details.Abilities,
            fight.Timeline, fight.DurationSeconds, fight.Start, details.Timelines, fight.DamageEvents, fight.IncomingDamageEvents);
    }

    private static OverlayContent Taken(EngineSnapshot s, EngineQuerySnapshot _, OverlayView __)
    {
        var d = s.DamageTaken;
        var rows = new List<OverlayRow>();
        foreach (var a in d.EncounterByAttacker.Take(6))
        {
            rows.Add(new(a.Name, $"{Short(a.Total)}  {a.Percent:0}%", a.Percent / 100, TakenBar, Link: WikiLinks.SearchUrl(a.Name), Mob: a.Name));
        }

        rows.Add(new("Session", $"{Short(d.SessionTotal)}", Foreground: Header, Bold: true));
        if (d.SessionMaxHit > 0)
        {
            rows.Add(new($"Max hit: {d.SessionMaxHitFrom}", Short(d.SessionMaxHit), Foreground: Dim));
        }

        foreach (var a in d.SessionByAttacker.Take(4))
        {
            rows.Add(new(a.Name, $"{Short(a.Total)}  {a.Percent:0}%", Foreground: Dim, Link: WikiLinks.SearchUrl(a.Name), Mob: a.Name));
        }

        string? sub = d.EncounterStart is null ? null : $"{Short(d.EncounterTotal)} in {Clock(d.EncounterSeconds)}  {Short(d.EncounterDtps)} dtps";
        return new("Damage Taken", sub, rows);
    }

    private static OverlayContent Heals(EngineSnapshot s, EngineQuerySnapshot _, OverlayView __)
    {
        var h = s.Heals;
        var details = CombatQueries.Healing(h);
        var rows = new List<OverlayRow>();
        if (h.OutgoingTotal > 0)
        {
            double over = details.OverhealPercent;
            rows.Add(new("Outgoing", $"{Short(h.OutgoingTotal)}  {over:0}% over", Foreground: Header, Bold: true));
            foreach (var x in h.OutgoingBySpell.Take(4))
            {
                rows.Add(new(x.Name, $"{Short(x.Total)}  {x.Percent:0}%", x.Percent / 100, HealBar));
            }

            foreach (var x in h.OutgoingByTarget.Take(4))
            {
                rows.Add(new($"\u2192 {Who(x.Name)}", $"{Short(x.Total)}", Foreground: Dim,
                    Breakdown: new(Who(x.Name), $"Your healing to this target · session {Clock(h.DurationSeconds)} · snapshot at click",
                        "HPS", h.OutgoingTargetAbilities.GetValueOrDefault(x.Name) ?? [])));
            }
        }

        rows.Add(new("Incoming", $"{Short(h.IncomingTotal)}", Foreground: Header, Bold: true));
        foreach (var x in h.IncomingByHealer.Take(5))
        {
            rows.Add(new(Who(x.Name), $"{Short(x.Total)}  {x.Percent:0}%", x.Percent / 100, HealBar,
                Breakdown: new(Who(x.Name), $"Healing received by you · session {Clock(h.DurationSeconds)} · snapshot at click",
                    "HPS", h.IncomingHealerAbilities.GetValueOrDefault(x.Name) ?? [])));
        }

        if (h.Healers.Count > 0)
        {
            rows.Add(new("Observed healers", "click for abilities", Foreground: Header, Bold: true));
            foreach (var healer in h.Healers)
            {
                rows.Add(new(Who(healer.Name), Short(details.HealerTotals[healer.Name]),
                    Breakdown: new(Who(healer.Name), $"All observed healing · session {Clock(h.DurationSeconds)} · snapshot at click",
                        "HPS", healer.Abilities)));
            }
        }
        return new("Healing", $"out {Short(h.OutgoingRecentHps)} hps  in {Short(h.IncomingRecentHps)} hps", rows);
    }

    private static OverlayContent Timers(EngineSnapshot s, EngineQuerySnapshot queries, OverlayView view)
    {
        var rows = new List<OverlayRow>();
        foreach (var t in s.Timers)
        {
            string target = t.TargetConfirmed ? t.Target : $"{t.Target}?";
            string left = string.IsNullOrWhiteSpace(t.Target) || t.Target == "(target)"
                ? t.Spell
                : $"{t.Spell} \u2192 {target}";
            var tracking = new SpellTrackChange(t.Spell, true);
            switch (t.State)
            {
                case TimerState.WornOff:
                    rows.Add(new(left, "WORE OFF", 1, WornBar, Bold: true, SpellTrack: tracking));
                    break;
                case TimerState.Broken:
                    rows.Add(new(left, "BROKE", 1, WarnBar, Bold: true, SpellTrack: tracking));
                    break;
                default:
                    if (t.RemainingSeconds is double rem && t.DurationSeconds is double dur)
                    {
                        bool expired = rem <= 0;
                        bool soon = rem <= Math.Min(10, dur * 0.2);
                        rows.Add(new(
                            left,
                            expired ? $"due +{Clock(-rem)}" : Clock(rem),
                            expired ? 0 : rem / dur,
                            soon ? WarnBar : t.IsCharm ? CharmBar : TimerBar,
                            Foreground: expired ? Warn : null,
                            Bold: t.IsCharm,
                            SpellTrack: tracking));
                    }
                    else
                    {
                        rows.Add(new(left, $"{Clock(t.ElapsedSeconds)} (learning)", Foreground: Dim, Bold: t.IsCharm, SpellTrack: tracking));
                    }

                    break;
            }
        }

        if (s.Timers.Count == 0)
        {
            rows.Add(new("No active timers", Foreground: Dim));
        }

        if (view.ShowKnownSpells)
        {
            var activeSpells = s.Timers
                .Select(timer => timer.Spell)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var known = queries.SpellDurations
                .Where(duration =>
                    !activeSpells.Contains(duration.Spell) &&
                    (duration.LearnedSeconds is not null || duration.OverrideSeconds is not null || duration.WikiSeconds is not null))
                .OrderBy(duration => duration.Spell, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var shown = known
                .Where(duration => MatchesItemName(duration.Spell, view.ItemFilter))
                .ToList();
            if (known.Count > 0)
            {
                rows.Add(new("Known spells", Foreground: Header, Bold: true, QuestHeading: true));
            }

            if (known.Count > 0 && shown.Count == 0)
            {
                rows.Add(new($"No known spells match \"{view.ItemFilter.Trim()}\"", Foreground: Dim));
            }

            foreach (var duration in shown)
            {
                rows.Add(new(duration.Spell, duration.Tracked ? "Tracked" : "Not tracked",
                    Foreground: duration.Tracked ? null : Dim,
                    ToolTip: duration.Tracked
                        ? "Stop tracking this spell"
                        : "Track this spell in the Spell Timers overlay",
                    SpellTrack: new SpellTrackChange(duration.Spell, duration.Tracked)));
            }
        }

        return new("Spell Timers", null, rows);
    }

    private static OverlayContent Session(EngineSnapshot s, EngineQuerySnapshot _, OverlayView __)
    {
        var x = s.Session;
        var now = s.Now;
        var rows = new List<OverlayRow>();
        rows.Add(s.CurrentLoadout is { } loadout
            ? new("Classes (/who)", $"{loadout.Classes}  (level {loadout.Level})", Bold: true)
            : new("Classes", "Unknown - use /who", Foreground: Dim));
        if (x.ZoneEnteredAt is DateTime z)
        {
            rows.Add(new("In zone", Clock((now - z).TotalSeconds)));
        }

        if (x.SessionStart is DateTime start)
        {
            double hours = Math.Max((now - start).TotalHours, 1 / 60.0);
            rows.Add(new("Session", Clock((now - start).TotalSeconds)));
            rows.Add(new("Kills", $"{x.YourKills}  ({x.YourKills / hours:0}/hr)"));
        }

        rows.Add(new("Deaths", x.Deaths == 0 ? "0" : $"{x.Deaths}  (last: {x.LastKilledBy})", Foreground: x.Deaths > 0 ? Warn : null,
            Link: x.Deaths > 0 && !string.IsNullOrWhiteSpace(x.LastKilledBy) ? WikiLinks.SearchUrl(x.LastKilledBy) : null,
            ToolTip: x.Deaths > 0 ? $"Open {x.LastKilledBy} on EQLWiki" : null));
        if (x.AaCapped)
        {
            rows.Add(new("AA POINTS CAPPED - spend AAs!", Foreground: Bad, Bold: true, Wrap: true));
        }

        return new(x.Zone ?? "Session", s.CharacterName.Length > 0 ? s.CharacterName : null, rows);
    }

    private static OverlayContent Loot(EngineSnapshot s, EngineQuerySnapshot _, OverlayView view)
    {
        var l = s.Loot;
        var rows = new List<OverlayRow>
        {
            new("Coin looted", l.CoinFromCorpses.ToString(), Foreground: Good),
        };
        if (l.CoinFromAutoSell.Copper > 0)
        {
            rows.Add(new("Auto-sold", l.CoinFromAutoSell.ToString(), Foreground: Good));
        }

        if (view.LootGrouping is 1 or 2)
        {
            foreach (var group in SessionQueries.LootGroups(l, view.LootGrouping == 1)
                .Where(group => MatchesItemName(group.Item, view.ItemFilter)))
            {
                string who = group.Looter == Names.You ? "" : $"[{group.Looter}] ";
                rows.Add(new($"{who}{ItemPresentation.Normalize(group.Item)}", $"x{group.Quantity:N0}  {group.LastLoot:HH:mm}",
                    Foreground: group.Looter == Names.You ? null : Dim, LootItem: group.Item));
            }
        }
        else
        {
            foreach (var r in l.Recent.Where(drop => MatchesItemName(drop.Item, view.ItemFilter)).Take(12))
            {
                string qty = r.Quantity > 1 ? $"{r.Quantity} x " : "";
                string who = r.Looter == Names.You ? "" : $"[{r.Looter}] ";
                string note = r.SoldFor is { } c ? $"sold {c}" : r.Stored ? "depot" : r.Time.ToString("HH:mm");
                rows.Add(new($"{who}{qty}{r.Item}", note, Foreground: r.Looter == Names.You ? null : Dim, LootItem: r.Item));
            }
        }

        if (!string.IsNullOrWhiteSpace(view.ItemFilter) && rows.All(row => row.LootItem is null))
        {
            rows.Add(new("No loot matches the item filter.", Wrap: true, Foreground: Dim));
        }

        return new("Loot", $"{l.ItemsLooted} items this session", rows);
    }

    private static OverlayContent Forage(EngineSnapshot s, EngineQuerySnapshot _, OverlayView view)
    {
        var f = s.Forage;
        int finds = f.Attempts - f.Failures;
        var rows = new List<OverlayRow>();
        if (f.Skill is int skill)
        {
            rows.Add(new("Forage skill", f.SkillGains > 0 ? $"{skill}  (+{f.SkillGains})" : $"{skill}"));
        }

        if (f.Attempts == 0)
        {
            rows.Add(new("No forages yet this session.", Wrap: true, Foreground: Dim));
            return new("Forage", null, rows);
        }

        rows.Add(new("Found", $"{finds:N0} / {f.Attempts:N0}  ({(double)finds / f.Attempts:P0})",
            Foreground: Good, ToolTip: "Successful forages / all forage attempts this session"));
        if (f.FirstAttempt is DateTime first)
        {
            double hours = Math.Max((s.Now - first).TotalHours, 1 / 60.0);
            rows.Add(new("Finds/hr", $"{finds / hours:0.#}"));
        }

        bool filtered = !string.IsNullOrWhiteSpace(view.ItemFilter);
        bool anyItem = false;
        if (view.ForageGrouping is 1 or 2)
        {
            int max = f.Items.Count == 0 ? 1 : f.Items.Max(item => item.Quantity);
            var groups = f.Items.Where(item => MatchesItemName(item.Item, view.ItemFilter));
            groups = view.ForageGrouping == 1
                ? groups.OrderByDescending(item => item.LastFound).ThenBy(item => item.Item, StringComparer.OrdinalIgnoreCase)
                : groups.OrderBy(item => item.Item, StringComparer.OrdinalIgnoreCase);
            foreach (var item in groups)
            {
                anyItem = true;
                rows.Add(new(item.Item, $"x{item.Quantity:N0}  {item.LastFound:HH:mm}",
                    (double)item.Quantity / max, TimerBar, LootItem: item.Item));
                foreach (var zone in item.Zones)
                {
                    rows.Add(new($"    {zone.Zone}", $"x{zone.Quantity:N0}", Foreground: Dim));
                }
            }
        }
        else
        {
            foreach (var find in f.Recent.Where(find => MatchesItemName(find.Item, view.ItemFilter)).Take(15))
            {
                anyItem = true;
                string qty = find.Quantity > 1 ? $"{find.Quantity} x " : "";
                rows.Add(new($"{qty}{find.Item}", $"{find.Zone}  {find.Time:HH:mm}", LootItem: find.Item));
            }
        }

        if (filtered && !anyItem && f.Items.Count > 0)
        {
            rows.Add(new("No forage finds match the item filter.", Wrap: true, Foreground: Dim));
        }

        return new("Forage", $"{f.Items.Count} distinct items this session", rows);
    }

    private static OverlayContent Chat(EngineSnapshot s, EngineQuerySnapshot queries, OverlayView view)
    {
        var rows = new List<OverlayRow>();
        foreach (var c in view.RecentChat ?? queries.Chat)
        {
            string where = c.Channel switch
            {
                ChatChannel.Tell => c.From == Names.You ? $"-> {c.To}" : $"{c.From} tells you",
                ChatChannel.Channel => $"{Who(c.From)} [{c.ChannelName}]",
                _ => $"{Who(c.From)} [{c.Channel}]",
            };
            rows.Add(new($"{c.Time:HH:mm} {where}: {c.Text}", Foreground: ChatColors.GetValueOrDefault(c.Channel, Brushes.White), Wrap: true));
        }

        return new("Chat", null, rows);
    }

    private static OverlayContent Spells(EngineSnapshot s, EngineQuerySnapshot _, OverlayView __)
    {
        var sp = s.Spells;
        var rows = new List<OverlayRow>();
        int max = sp.Spells.Count == 0 ? 1 : sp.Spells.Max(x => x.Casts);
        foreach (var x in sp.Spells.Take(12))
        {
            string extra = (x.Interrupts, x.Resists) switch
            {
                (0, 0) => "",
                (var i, 0) => $"  {i} int",
                (0, var r) => $"  {r} res",
                var (i, r) => $"  {i} int {r} res",
            };
            rows.Add(new(x.Spell, $"{x.Casts}{extra}", (double)x.Casts / max, TimerBar));
        }

        string sub = $"{sp.TotalCasts} casts  {sp.TotalInterrupts} interrupted  {sp.TotalResists} resisted  {sp.Fizzles} fizzled";
        return new("Spell Casting", sub, rows);
    }
}
