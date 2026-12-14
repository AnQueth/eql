# EQ Legends Client Data — Findings Memo

Investigation notes from December 2026 on where EverQuest Legends stores a
character's macros, spell sets, hotkey bars, and loadouts for **Quethrosar**
(Qeynos), verified locally against the installed client and live log files.

## Loadouts and file suffixes

Each character has **multiple loadouts**, keyed by an `LO<n>` suffix:
`Quethrosar_qeynos_LO1.ini`, `..._LO3.ini`, `..._LO12.ini`. `LO1` is the
**active** loadout: it is the only one holding content
(`[Socials]`, `[SpellLoadouts]`, `[HotButtons]`, last written at end of the
session). `LO3`/`LO12` hold only small per-loadout snapshots
(`[Defaults]` audio, `[StanceWnd]`, `[Combat]` auto-skills — note each file's
auto-skills key matches its own number, e.g. `AutoSkillsLO2` inside LO3).
The matching `UI_..._LO<n>.ini` files are **per-loadout UI window
positions**; no UI file contains `[Socials]`/`[SpellLoadouts]`.
`trolaine_characters.ini` lists the account's characters.

## Game root

`C:\Users\Public\Daybreak Game Company\Installed Games\EverQuest Legends\`

| File/folder | What it is |
|---|---|
| `Quethrosar_qeynos_LO1.ini` | Active loadout ini: macros, spell sets, hotkey-bar loadout map, combat/friends settings |
| `Quethrosar_qeynos_LO3.ini`, `..._LO12.ini` | Inactive loadout snapshots (audio/stance/auto-skills only) |
| `UI_Quethrosar_qeynos_LO1.ini` | Per-loadout UI window positions/sizes (`[HotButtonWndN]`, window Show/Locked/etc.) for the active loadout |
| `userdata\HB_<0..13>_Quethrosar_qeynos.ini` | Hotkey **bar** layouts (12 slots per page), `[Hotbuttons]` section |
| `userdata\` (other) | `LF_*.ini` local loot filters (item id^filter^icon^name), `AddressBook.txt`, `IgnoreList.txt` |
| `spells_us.txt` (~40 MB) | **Full client spell table**: 74,028 rows, format `id^name^field3^...^|class|...`, caret-delimited |
| `spells_us_str.txt` | Spell string table |
| `eqstr_us.txt` | UI string table only (header `EQST0004`, `index string`) — **not** spell names |
| `Logs\eqlog_<char>_<server>.txt` | The game log this app reads; no macro data lives here |
| `%APPDATA%\EqLogOverlay` | App data: `npc-compendium`, `tracking-backups`, `wiki-icons` (no wiki/spell cache yet at time of writing) |

## Macros — `[Socials]` in the character ini

Classic-EQ-style multi-line command macros, keyed like hotkey buttons:

```ini
Page3Button1Name=Forage Macro
Page3Button1Color=0
Page3Button1Line1=/autoinventory
Page3Button1Line2=/pause 10
Page3Button1Line3=/doability forage
Page3Button1Line4=/timer 700
Page3Button1Line5=/autoinventory
```

- Pages 2–5 are populated (12 slots per page, ~47 macros); page 1 is unused.
- Command lines run in order; commands seen: `/memspellset`, `/melody`,
  `/pet`, `/target`, `/cast`, `/pause`, `/doability`, `/alt activate`,
  `/bandolier`, `/shield %t`, `/out`, `/who`, `/say`, `/sleep`,
  `/destroyitem`, `/timer`.
- Quirks found: `dru wiz brd` display name runs `/memspellset dru brd wiz`
  (word order reversed); macro `bard wiz enc` duplicates spell set `bard aoe`.

## Spell sets — `[SpellLoadouts]` in the character ini

`/memspellset <name>` resolves against these; 39 sets defined (`inuse` 0–39):

```ini
SpellLoadout30.name=wiz rng enc
SpellLoadout30.slot1=237   ; spell ID, not name; -1 = empty slot
...
SpellLoadout30.slot14=26164
SpellLoadout30.inuse=1
```

- Always 14 gem slots (`slot1`..`slot14`); values are spell IDs from `spells_us.txt`.
- Example resolved set `aoe`: Superior Healing (9), Efflorescing Heal (74081),
  Conflagration (659), Rend (755), Upheaval (1542), Frost Storm (660),
  Shiftless Deeds (186), Lightning Blast (420), Mesmerization (307),
  Supernova (733), Swift Like the Wind (172), Lesser Evacuate (2184),
  Color Skew (178), Tashania (678).
- `wiz rng nec` set: Drain Soul (447), Bond of Death (456), Conflagration (659),
  Rend (755), Frost Storm (660), Markar's Clash (612), Ignite Blood (6),
  Cascading Darkness (453), Envenomed Bolt (436), Cessation of Life (74013),
  Feign Death (366), Greater Healing (15), Bonds of Force (636), Paralyzing Earth (133).
- Spell IDs are global; high EQL-era IDs (74081, 74013, 26xxx) resolve fine.

## Hotkey bars — `userdata\HB_<fileNum>_<char>.ini`

```ini
[Hotbuttons]
Page1.Slot1=H1,@-1,0000000000000000,0,,
Page1.Slot2=U-1,A601,i0W000i0003c1m00,6342,,Staff of Temperate Flux
Page1.Slot6=E15,@-1,0000000000000000,0,ddd,
```

Slot types observed: `E<n>` gem spell, `U<n>` item, `V<n>` pet,
`J<n>` ability (Tracking/Hide/Sneak/etc.), `H<n>` macro invocation, plus AA entries.

## Loadouts — `[HBLoadouts]` in the character ini

A "loadout" is a **character build** (class combination), not merely a bar,
and each build has its own `LO<n>` file set (see "Loadouts and file suffixes").
The section maps build name → bar file; there is **no on-disk container proving
a build owns specific spell sets/macros** — ownership is by naming convention
and bar routing:

| Loadout | Bar | | Loadout | Bar |
|---|---|---|---|---|
| bard ddd | HB_0 | | wiz enc nec | HB_7 |
| dru bard enc | HB_1 | | wiz rng enc | HB_8 |
| dru brd wiz | HB_2 | | wiz rng nec | HB_11 (shared) |
| shm clr brd | HB_3 (shared) | | wiz rng shd | HB_11 |
| sk brd shm | HB_3 | | wiz sk bard | HB_13 (shared) |
| sk | HB_4 | | sk rng brd | HB_13 |
| wiz dru enc | HB_5 | | | |
| wiz dru enc aoe | HB_6 | | | |

The chain:

```
Loadout (build name, [HBLoadouts]) → bar (HB_<fileNum>.ini) → H-slots
  → macro ([Socials]) → /memspellset <name> → spell set ([SpellLoadouts]) → 14 spell IDs
```

## What is NOT in the files

- **Active spell set / active bar / current loadout** — runtime state only.
  Best local evidence is log lines: `Spell set <name> loaded/saved.` and
  `/who` class lines (the app already parses these as class loadouts).
- **Authoritative per-character loadout/gem data** — appears server-side
  (player chat asks about copying UI loadouts between characters).
- Per-loadout macro/spellset ownership records.
- Anything in `Logs\` besides log data (`dbg.txt`, `MemoryStrategy.txt`,
  `Sky.txt`, `archive\` — no macros there).

## Editing notes

- **Close the game before editing** any of these files; the client rewrites
  the character ini, UI ini, and HB files on exit and would overwrite edits.
- `[Socials]` and `[SpellLoadouts]` are shared/global pools; the per-build
  seam is the H-slot references in that build's `HB_<fileNum>.ini`.
- Backup before editing (`UI_Quethrosar_qeynos_LO1.ini` and
  `Quethrosar_qeynos_LO1_Backup_1.ini` show the client keeps its own backups).
- The overlay app (this repo) only reads logs; it does not touch these files.