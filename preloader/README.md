# Runeskald Preloader

Part of Runeskald since 1.2.0: it ships in the Runeskald package and has Runeskald's version. Runeskald's `build.ps1`
builds it; this folder's `build.ps1` builds it alone.

It keeps an eye on your Valheim mods and writes what it finds to a few short files, without the wall of text in the BepInEx
log. Since 1.2.3 it has no window and starts no program; the window's source and tests are kept in `src/Console`.

- One line per mod: **OK**, **ERRORS** (with the first error), **FAILED** (with the reason: a missing mod, a load error, a mod it cannot run with), **DOUBLE** (a second copy was skipped).
- Odd settings: values in `.cfg` files that BepInEx ignores or changes without telling you, such as text where a number belongs, a value outside the allowed range, a choice that does not exist, `NaN`, a setting name with the wrong upper or lower case, a small typo, a setting in the wrong section, a line that is not a setting, the same setting twice, or a file BepInEx cannot read at all (its mod then does not load).
- The game stage (loading, main menu, joining, in world) and a clean or unclean exit.
- Start-up time: how long each mod takes to load (its file and its Awake), in BepInEx's load order in activity.txt, with the total and the slowest mod on the Mods loaded line.
- What mods do (`BepInEx/RuneskaldPreloader/activity.txt`): each mod's Harmony patches, game methods several mods change (with the order their patches run in), settings files and keys, console commands, game events mods listen to, and the errors of each mod.
- **DOUBLE** alerts: the same patch applied twice, the same event handler added twice, one mod installed twice under different IDs, two mods on the same key, two mods sharing one settings file, a network message name that is already taken.
- **SYNC**: whether this PC's settings or the server's are used for mods that sync their settings through Runeskald.
- **BREAKER**: when another mod's Harmony patch throws, the game method still runs (the error is caught and counted); a mod's patch that keeps failing on one game method (5 errors within 10 s, or 20 in all) is switched off there until the game restarts. When several mods carry the same patch code (a shared helper built into each of them), the error does not say whose copy failed: the line names them all and nothing is switched off.
- **Live feed** (`BepInEx/RuneskaldPreloader/live.txt`): what mods do while you play: objects built, removed or changing owner, mod items, values on your character, patches added during play and new clashes.
- **Report** (`BepInEx/RuneskaldPreloader/report-<date>.txt`): one file per game session to share when you ask for help: runeskald.log, activity.txt, the installed mod files and the last warnings and errors of the BepInEx log, with your user folder name removed. It is brought up to date at the main menu, after you enter a world and when the game closes; the newest ten are kept. After a crash it holds what was known at the last of these moments; `LogOutput.log` has the rest until the next start.
- **ASSETS**: the asset bundles mods have open and the content mods added (listed per mod in activity.txt), with alerts for recipes with a missing ingredient, duplicate names and items that share an item name, and a named alert when items or objects of a removed mod are being lost.

Statuses and alerts are written to `BepInEx/runeskald.log`, next to `LogOutput.log`. It only holds statuses and problems, each once. Where a line about an odd setting would show a value, the value of a setting named like a password, token, secret or webhook is written as `(hidden)`. Details stay in the BepInEx log. The last session is kept as `runeskald.prev.log`.

## What it does not do

It changes no game code and adds no Harmony patch of its own. The one thing it changes in other mods: their Harmony prefixes, postfixes and finalizers are wrapped in HarmonyX's own try/catch (from the main menu on), and a mod's patches on a game method that keep failing are removed there until restart (`[Firewall] Contain` = false turns this off). Runeskald is never touched. BepInEx itself is not changed. It starts no other program. The report only reads files, on a background thread while the game runs. In the game it does one small check per second. The activity and content views only read what Harmony, the game and the mods already hold, once at the main menu and once after you enter a world. The live feed compares the same lists every 2 s while you are in a world and writes only to `live.txt`.

When an error names no mod in its own stack, it is counted for a mod only when one mod alone patches the game method it came from. Otherwise it is listed as "from the game or no single mod", and the BepInEx log names the mods that patch that method.

## Settings

`BepInEx/config/r4v9n1.runeskaldpreloader.cfg`:

| Setting | Default | |
|---|---|---|
| `[Checks] CheckConfigFiles` | true | Report odd settings. |
| `[Checks] WatchErrors` | true | Count errors per mod. |
| `[Checks] ModActivity` | true | Write activity.txt and the DOUBLE and SYNC alerts. |
| `[Checks] LiveFeed` | true | Write the live feed (`live.txt`). |
| `[Checks] SaveReport` | true | Keep one report per game session. |
| `[Checks] ModContent` | true | Read mod bundles and content, content problems and removed-mod items. |
| `[Firewall] Contain` | true | Catch errors in other mods' Harmony patches and switch off a patch that keeps failing. |

## Install

It comes with Runeskald. The package has two parts, and both are needed:
- `BepInEx/patchers/RuneskaldPreloader/RuneskaldPreloader.Patcher.dll` runs before any mod loads.
- `BepInEx/plugins/RuneskaldPreloader/RuneskaldPreloader.Guard.dll` is the plugin.

## Building

`build.ps1 -ManagedDir <valheim_Data\Managed> -BepInExDir <BepInEx\core>` builds the two parts into `%LOCALAPPDATA%\RuneskaldPreloader-build\dist`, and the window next to it for its tests, and runs the offline tests.
