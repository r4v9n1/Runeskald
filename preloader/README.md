# Runeskald Preloader

Part of Runeskald since 1.2.0: it ships in the Runeskald package and has Runeskald's version. Runeskald's `build.ps1`
builds it; this folder's `build.ps1` builds it alone.

A small window that shows how your Valheim mods are doing, without the wall of text in the BepInEx console.

- One line per mod: **OK**, **ERRORS** (with the first error), **FAILED** (with the reason: a missing mod, a load error, a mod it cannot run with), **DOUBLE** (a second copy was skipped).
- Odd settings: values in `.cfg` files that BepInEx ignores or changes without telling you, such as text where a number belongs, a value outside the allowed range, a choice that does not exist, `NaN`, a setting name with the wrong upper or lower case, a small typo, a setting in the wrong section, a line that is not a setting, the same setting twice, or a file BepInEx cannot read at all (its mod then does not load).
- Mod check: before you reach the menu, each mod file is checked against your game version. Game parts a mod uses or patches that this game version does not have are named.
- The game stage (loading, main menu, joining, in world) and a clean or unclean exit.
- Start-up time: how long each mod takes to load (its file and its Awake), in BepInEx's load order in activity.txt, with the total and the slowest mod on the Mods loaded line.
- What mods do (`BepInEx/RuneskaldPreloader/activity.txt`): each mod's Harmony patches, game methods several mods change (with the order their patches run in), settings files and keys, console commands, game events mods listen to, and the errors of each mod.
- **DOUBLE** alerts: the same patch applied twice, the same event handler added twice, one mod installed twice under different IDs, two mods on the same key, two mods sharing one settings file, a network message name that is already taken.
- **SYNC**: whether this PC's settings or the server's are used for mods that sync their settings through Runeskald.
- **BREAKER**: when another mod's Harmony patch throws, the game method still runs (the error is caught and counted); a mod's patch that keeps failing on one game method (5 errors within 10 s, or 20 in all) is switched off there until the game restarts. When several mods carry the same patch code (a shared helper built into each of them), the error does not say whose copy failed: the line names them all and nothing is switched off.
- **Pages** (keys `2` to `6`): a live feed of what mods do while you play (objects built, removed or changing owner, mod items, values on your character, patches added during play and new clashes, and the mods' own log lines), a table of every mod, the places where mods meet, the log warnings grouped, and all of activity.txt.
- **ASSETS**: the asset bundles mods have open and the content mods added (listed per mod in activity.txt), with alerts for recipes with a missing ingredient, duplicate names and items that share an item name, and a named alert when items or objects of a removed mod are being lost.

Everything shown is also written to `BepInEx/runeskald.log`, next to `LogOutput.log`. It only holds statuses and problems, each once. Where a line about an odd setting would show a value, the value of a setting named like a password, token, secret or webhook is written as `(hidden)`. Details stay in the BepInEx log. The last session is kept as `runeskald.prev.log`.

## Keys in the window

`1` to `6` or `Tab` switch pages (`1` is the status screen, `2` Live, `3` Mods, `4` Clashes, `5` Logs, `6` Details); the arrow keys, `PgUp`/`PgDn`, `Home` and `End` scroll; `F` on the Live page filters it; `Esc` goes back to the status screen. `A` opens activity.txt. `R` saves a report to share when you ask for help (`BepInEx/RuneskaldPreloader/report-*.txt`, with your user folder name removed). `L` opens runeskald.log, `B` opens the BepInEx log, `C` opens the settings folder, `S` saves this session's logs (runeskald.log, the BepInEx log, activity.txt and the game's Player.log) to `BepInEx/RuneskaldPreloader/saved-logs/<date>`, and `Q` (or `Esc` on the status screen) closes the window. The game keeps running.

When the game closes, the window closes by itself after 2 minutes (a countdown shows on its last line); press any key to keep it open to read it or save the logs. Starting the game again while it is open reuses it: it clears and shows the new session.

## What it does not do

It changes no game code and adds no Harmony patch of its own. The one thing it changes in other mods: their Harmony prefixes, postfixes and finalizers are wrapped in HarmonyX's own try/catch (from the main menu on), and a mod's patches on a game method that keep failing are removed there until restart (`[Firewall] Contain` = false turns this off). Runeskald is never touched. BepInEx itself is not changed. The window runs as a separate program at low priority, and the mod check runs there, outside the game. The result is cached until a mod file or the game changes. In the game it does one small check per second. The activity and content views only read what Harmony, the game and the mods already hold, once at the main menu and once after you enter a world. The live feed compares the same lists every 2 s while you are in a world and writes only to `live.txt`.

When an error names no mod in its own stack, it is counted for a mod only when one mod alone patches the game method it came from. Otherwise it is listed as "from the game or no single mod", and the BepInEx log names the mods that patch that method.

## Settings

`BepInEx/config/r4v9n1.runeskaldpreloader.cfg`:

| Setting | Default | |
|---|---|---|
| `[Window] ShowWindow` | true | Open the window when the game starts. |
| `[Checks] ScanMods` | true | Check mod files against the game version. |
| `[Checks] CheckConfigFiles` | true | Report odd settings. |
| `[Checks] WatchErrors` | true | Count errors per mod. |
| `[Checks] ModActivity` | true | Write activity.txt and the DOUBLE and SYNC alerts. |
| `[Checks] LiveFeed` | true | Write the live feed (`live.txt`, the window's Live page). |
| `[Checks] ModContent` | true | Read mod bundles and content, content problems and removed-mod items. |
| `[Firewall] Contain` | true | Catch errors in other mods' Harmony patches and switch off a patch that keeps failing. |

## Install

It comes with Runeskald. The package has two parts, and both are needed:
- `BepInEx/patchers/RuneskaldPreloader/RuneskaldPreloader.Patcher.dll` runs before any mod loads.
- `BepInEx/plugins/RuneskaldPreloader/RuneskaldPreloader.Guard.dll` and `RuneskaldConsole.exe` are the plugin and the window.

Windows only for now. The dedicated server gets no window.

## Building

`build.ps1 -ManagedDir <valheim_Data\Managed> -BepInExDir <BepInEx\core>` builds the three parts into `%LOCALAPPDATA%\RuneskaldPreloader-build\dist` and runs the offline tests.
