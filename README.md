# EqLog Overlay

A Windows companion for EverQuest Legends: combat meters, spell and spawn timers,
inventory tools, quest references, and custom alerts. Use floating panels over the
game or a docked dashboard on another monitor.

![Example dashboard](docs/images/docked-dashboard.png)

## Installation

Download **EqLogOverlay-win-Setup.exe** from the
[latest release](https://github.com/AnQueth/eql/releases/latest), close any running
copy, and install. Windows x64 is required; the .NET runtime is included.
The installer is unsigned, so Windows may show a warning.

For portable use, extract **EqLogOverlay-win-Portable.zip** in full and run
**EverQuest Log Overlay.exe**. Keep the launcher, `Update.exe`, and `current`
directory together.

## First-time setup

1. In EverQuest, enter `/log on` and use windowed or borderless mode.
2. Select your Logs folder if automatic discovery does not find it.
   Change it later under **General > Log file**.
3. Under **Overlays**, enable the panels you want.
4. Open a panel's **⋮** header menu to dock or pop it out. For a docked panel,
   choose **Move to workspace** in that menu to change its workspace.
5. Press **Ctrl+Shift+L** to unlock floating panels for moving, resizing, and
   interaction. Lock them again to pass clicks through to the game.
6. Enter `/outputfile inventory` to populate inventory tools. Repeat after
   looting, moving, spending, merging, or turning in items.

The app reads the selected log's history, then follows new entries.
**Follow newest log** switches files when another character's log is written.

## Layout and appearance

- Floating panels show only while EverQuest is active by default. Switching apps
  hides them without docking them. Disable **Only show floating overlays while
  EverQuest is active** to arrange them without the game.
- Drag a panel's header grip to move it and its resize grip to change its size.
  **Auto-arrange** controls whether neighboring docked panels move.
- In an overlay's **⋮** header menu, adjust the background opacity of an unlocked
  floating panel or choose where a docked panel lives. The menu captures the mouse
  while open, including when adjusting opacity or choosing a workspace. Close it to
  restore click-through outside buttons, links, input controls, and resize edges.
  Plain text and empty panel space pass mouse clicks to the game, even when unlocked.
  Locking a floating panel makes the entire panel click-through.
- Use **+** to add workspaces; right-click a tab to rename or delete it.
- **Appearance** controls themes and custom palettes. Per-panel font and lock
  settings are under **Overlays**; background opacity is also available
  from an unlocked floating panel's **⋮** menu.
- **General > Display size** scales app text, images, and controls from 50% to
  200%. It combines with each panel's text size without changing saved panel
  positions; resize panels or widen the settings pane if contents need more room.
  Use the scrollbars when controls do not fit. Windows-provided dialogs and
  window borders use Windows' own display scaling.

## Choose your panels

| Purpose | Panels |
|---|---|
| Combat | DPS and ability graphs, Spell Damage History, Damage Taken, Healing, Spell Casting |
| Timers | Spell Timers, Spawn Timers |
| Session | Session statistics, Loot, Forage, Chat |
| NPCs | Mob Info from live `/consider`, searchable NPC Compendium and encounters |
| Inventory | Inventory & Loot Quests, Ready to Merge, Item Upgrades, Exaltations |
| Planning | Motes, Mote Upgrade Planner, Leveling Analyzer |
| Reference | Quest Opportunities, Sky Quest Tracker, Tradeskills, Wiki Activity |
| Notifications | Alerts from custom text or regex triggers |

**Inventory:** counts and locations come from the last inventory export, not loot
messages. The export belongs beside the Logs folder. Click item names for EQLWiki
pages. Quest references are mentions, not verified turn-in requirements.
Exaltations in Equipment storage can be missing from the export; no search match
does not prove you do not own one.

**Timers:** configure tracked spells and mobs in **Spell durations** and
**Spawn timers**. Duration priority is **Override > Learned > Wiki**.
Countdowns are estimates; unlogged events cannot update them. Active charm timers
in **Spell Timers** survive killing a different mob with the same name as your pet,
and still end when the charmed mob dies.

**Spell Damage History:** enable this panel under **Overlays**. It reads
your character's outgoing damage from the full currently selected log, not just
recent fights. Filter the ability names, then select an exact spell or ability.
Before selecting ranges, use **Past [X] hours** to narrow the graph (for example
`0.5`, `6`, or `24`). This window ends at the latest timestamp in the log, not
the current clock time, so it also works with old logs. Leave hours blank or
click **Show all** to view the full history. Changing this window does not change
saved A/B ranges, even when they are outside the visible graph.
**Line graph** plots each hit or DoT tick
separately, including multiple events at the same timestamp; it does not bucket,
sum, or average them. Normal and critical hits have separate lines; the horizontal
mean and P95 lines summarize non-critical hits in the visible graph window, not
the selected A/B range. The X axis shows date/time ticks. Click the graph once to
mark **FROM**, then again to mark **TO** and save the active range
(either direction works). **Select A** / **Select B** highlight which range you
are editing; the prompt changes from **click FROM** to **click TO** after the
first click. Completing A saves it automatically and prompts you to select B.
Saved A/B ranges are labeled on the graph. **Cancel** abandons an unfinished
selection; changing the viewing window or target also resets the pending click.
You can instead type **A/B From** and **A/B To** as `yyyy-MM-dd HH:mm:ss`
(inclusive, game-log local time), then use **Apply A/B** to save them.
Blank time fields use the graph viewing limits. Filters stay on one
horizontal row; scroll it sideways in a narrow panel. Hover a point for details.
**Data (last selection)** shows the selected range's individual events with their
time and damage (or the overview before a range is selected); selecting a range
does not zoom the graph away from the viewing window.
Use **Refresh log** to include newly appended entries.
The summary shows **mean**, **median**, and **P95 damage per hit/tick**, plus hit
count and total damage, rather than using a maximum hit to compare ranges.
**Compare ranges** shows saved A/B statistics side by side
with percentage changes `(B - A) / A`. **Clear A** removes the baseline.
Changing abilities, changing logs, or refreshing the log clears both ranges.
P95 uses nearest rank and is not a confidence interval; with fewer than 20 hits
it equals the highest observed hit. Empty ranges have no per-hit statistics.
A percentage change from zero to a nonzero value is shown as `n/a`.
All comparison statistics (mean, median, P95, sample counts, and percentage
changes) **exclude critical hits**, including A/B and per-mob Rizlona comparisons.
The **Critical hits excluded** rows show the excluded counts for each group.
Critical hits remain visible in the graph and hit grids, with their modifiers;
the raw total damage still includes them. A critical-only group has no per-hit
statistics (`n/a`), not a misleading zero. Comparisons include non-critical DoT ticks; they do not
normalize by time, target, or combat conditions or establish statistical significance.
Pets' and other players' damage are excluded. History is read-only and is not
limited by session resets or the DPS panel's recent-fight limit.

**Rizlona comparison:** select **Sunstrike X** (or another ability), then open
**Rizlona comparison**. It automatically compares hit count, mean, median, and
P95 **with** and **without Rizlona's Embers**, showing `(with - without) / without`.
**Per-mob comparisons** splits these statistics by the target's mob name, so
each percentage compares with-song and without-song hits against the **same mob**.
Names match case-insensitively; different spawns with the same name are combined.
Mobs with hits in only one condition still appear, with `n/a` for unavailable
per-hit comparisons. The separate **All mobs combined** summary is pooled and is
not mob-matched.
By default it analyzes the graph's **Past hours** window; check **Use last selected
range instead of graph window** to analyze only your last completed A/B selection.
The table below lists every hit and its **Active**, **Inactive**, or **Unknown**
song state; sort the **Rizlona** column to group them. The ordinary data grid and
graph tooltips also show the per-hit state.
Each damage event is **Active / with song** only when
`"Rizlona's embers pulse through your body."` was logged in the preceding
**6 seconds, inclusive**. No qualifying pulse means **Inactive / without song**,
including before the first pulse and after a gap, even if no fade was logged.
`"The embers fade away."`, zoning, login, death, and logging restarts clear the
last pulse. Casting, memorizing, forgetting, and generic song-ending messages
are not pulses. Same-second changes follow log-line order.
**Unknown** is reserved for reports without song annotations; these hits remain
separate and excluded from the with/without comparison.
This six-second rule is a log-based classification, not a controlled measurement
of the song's bonus; targets, builds, and other buffs can still change non-critical damage.

**Effect combinations:** select up to **five received effects** found in the log,
then enter a separate **active window in seconds** for each. These are effects on
your character, not additional damage spells. Names and exact received/fade messages
come from the local client's `spells_us.txt` and `spells_us_str.txt` above the `Logs`
folder; effects without a duration are not offered. Missing client files are
reported in the tab. Only uniquely identifiable received effects are offered;
shared messages alone do not prove which ability or rank occurred. Filter the list
by name without deselecting effects; hover a name to see its activation message.
Rizlona retains its fixed six-second rule. For other effects, a uniquely identified
activation within your configured lookback means **Active** (inclusive); an expired
window or unique fade means **Inactive**. Blank seconds, missing activation evidence,
and shared/ambiguous messages mean **Unknown**, not confirmed absence. Zoning, login,
death, and logging restarts clear prior evidence. Same-second events follow log order.
The comparison and individual-hit tables each add one column per selected effect.
Comparison rows group by **mob name plus the complete combination of effect states**,
showing non-critical mean, median, P95, sample count, and excluded crit count.
Unknown combinations remain separate. Raw hits retain critical hits. Use **Past hours**
or **Use last selected range** to set the analysis scope without changing saved A/B.
**Matched effect on/off** automatically pairs rows for the same mob with all other
selected effect states held constant. It shows mean damage with/without the varied
effect, the absolute and percentage differences, sample sizes, and excluded crits.
Unknown states are excluded from matched comparisons, but remain in the full
combination grid. One-sided or critical-only conditions show `n/a` for unavailable
means/differences; a zero-to-nonzero percentage is also `n/a`. Only selected logged
effects are controlled, not every combat condition. Each row flags missing or small
non-critical samples (under 20 hits). Numeric columns sort numerically.
Hover an effect cell in the hit grid for the activation/fade/reset message, timestamp,
age at the hit, configured window, and classification reason.
Choices and windows are saved across refreshes and application restarts. If client
spell metadata is corrupt or unreadable, a warning is shown and logged; ordinary
damage history and the built-in Rizlona classification remain available.
These windows are user-configured classifications, not
automatic measurements of buff duration or proof that an effect caused more damage.

**NPCs:** `/consider` opens Mob Info; use NPC Compendium for saved history.
Observed resistance rates are not exact resistance stats or proof of immunity.
Reduced-damage estimates are separate from explicit resists.
Use `/who` after changing class loadouts to record your build and level.

**Planning:** export inventory before using Mote plans or HAVE/NEED counts.
Sky quests and tradeskill recipes are wiki references, not guarantees of in-game
eligibility. Leveling history measures logged XP gains, not guaranteed net XP.

**Alerts:** add simple text or regex rules in **Alert triggers**. Use `{C}` for
your character and `$1` for captured text. **Test** previews an alert.
New settings start without alert triggers. Choose **Feign Death failed**,
**Feign Death broken**, **Charm blocked**, **Charm level limit**, **DDD**, or
**Stunned** from the dropdown, then click **Add preset**. The charm presets show
the reason and play a sound by default when the game says the NPC cannot be
charmed or its level is too high. They do not fire on generic resists or casts
without a logged result. DDD is a 15-second recast reminder after your Denon's
Desperate Dirge hits a mob (including critical hits) and ignores repeated hits
during its countdown. Existing saved alert lists are not changed. **Add preset**
selects an existing rule with the same match conditions rather than adding a
duplicate.
Set **Delay** to alert some seconds after the match, such as a recast timer; the
Alerts overlay counts down until then. **Restart on repeat** restarts the countdown
when the line appears again. **Cooldown** (2 seconds by default) ignores repeat
matches right after a trigger fires, so a burst of lines shows one alert.
For start/stop alerts, fill in **End text** or **End regex**. The existing Simple
text/Regex fields start the alert; either end field removes it, including a pending
delay. **Secs** is ignored until the end matches. Repeated starts do not duplicate
the alert or replay its sound, and an end allows the next start immediately.
Start/stop alerts are retained even when newer timed alerts fill the overlay.
Choose **Stunned** and click **Add preset** to show `STUNNED!` on `You are stunned!`
and remove it on `You are no longer stunned.`. It uses exact regex matches to avoid
casting failures, resisted stuns, and chat. With **Sound** enabled, sound plays
once when the alert appears. **Test** accepts both start and end lines.
Disabling/deleting a rule or switching log sources clears its start/stop alert.
Click an alert or its delay countdown in the Alerts panel to dismiss it. For a
floating panel, unlock overlays with **Ctrl+Shift+L** first; locked overlays pass
clicks through to the game.
Startup history never fires triggers. In **Log lines**, select a line and use
**Copy message** to paste its text (without the timestamp) into an existing trigger.
Edit variable details such as damage numbers or mob names as needed.

## Updates, privacy, and saved data

- **Updates & data > Application updates** checks and downloads updates. Restart requires
  confirmation; a failed save blocks it. **What's New** contains release highlights.
- Game files are read-only. Wiki lookups send relevant item, NPC, and spell names,
  not log files or inventory exports. Cached results remain usable offline.
  Hourly, the app checks GitHub for a newer daily EQLWiki dataset and downloads it
  when changed; item icons and basic NPC info are read from it locally.
- EQLWiki requires apps to identify live lookups from December 31, 2026. Each
  lookup is signed with a key stored only on this PC and a lookup name: the name
  under **Wiki > Wiki lookups**, otherwise your character name from the log,
  otherwise a random name for this install. No wiki account is needed. EQLWiki
  administrators can see signed lookups by app, lookup name and IP address for 24
  hours.
- Usage/error telemetry is **off by default**. The opt-in setting is under
  **Updates & data > Application updates**. Events contain fixed action labels,
  app/theme/panel state, an anonymous per-run session ID, and exception type/source;
  not game contents, personal names, paths, exception messages, or stack traces.
  The service may process standard network metadata.
- Data lives in `%AppData%\EqLogOverlay`. **Close the app and copy the entire
  folder to back up**, including journals and checkpoints. Close it before
  restoring, and do not share the folder with older app versions.
- **Updates & data > Tracking data > Reset tracking data...** backs up tracking and
  closes the app. Choose whether, after you reopen, existing log lines are
  ignored (start fresh from the reset) or reloaded (rebuild from the start of
  the log). Settings and original game files are preserved.
- **Wiki > Wiki caches > Reset all wiki caches** refreshes reference data
  without clearing learned tracking.

## For developers

[Build, test, and architecture](docs/DEVELOPMENT.md) |
[Release checklist](docs/RELEASING.md)
