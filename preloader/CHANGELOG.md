# Changelog

## 1.6.0

- No change in the preloader; it has the version of Runeskald.

## 1.5.0

- No change in the preloader; it has the version of Runeskald.

## 1.4.0

- No change in the preloader; it has the version of Runeskald.

## 1.3.0

- No change in the preloader; it has the version of Runeskald.

## 1.2.3

- The window program is not shipped any more; its source and tests stay in `src/Console`. The patcher starts no program, and
  the settings `[Window] ShowWindow` and `[Checks] ScanMods` are gone (a value left in the .cfg does nothing).
- The guard plugin writes the report: one file per session, brought up to date at the main menu, after entering a world and
  when the game closes; the newest ten are kept; setting `[Checks] SaveReport`.

## 1.2.2

Same Preloader code as 1.2.1, with Runeskald's version number.

## 1.2.1

- When a mod's patch keeps failing and several mods carry the same patch code, the Preloader names them all and switches
  nothing off, because the error does not say whose copy failed.
- Values of settings named like a password, token, secret or webhook are never written to `runeskald.log`.
- One mod file that cannot be read to its end no longer stops the check of the others; the Preloader names that file.
- A respawn that takes a while to load is no longer taken for leaving and entering the world.

## 1.2.0

Now part of Runeskald (see Runeskald's CHANGELOG); this file keeps the Preloader's own history.

Runeskald Preloader is now part of Runeskald: it ships in the Runeskald package and has Runeskald's version number. A separate older copy left in BepInEx/patchers does nothing when Runeskald's own copy runs first; remove it.

- Pages in the window: the status screen stays as it was (key `1`); keys `2` to `6` (or `Tab`) switch to more pages in the same window, and `Esc` goes back. Arrow keys, `PgUp`/`PgDn`, `Home`/`End` scroll.
  - **2 Live**: what mods do while you play, newest first: mod objects you build or remove, mod objects changing owner (in multiplayer), mod items coming into or leaving your inventory, values mods set on your character, patches a mod adds during play and a **CLASH** line when that game method is already changed by another mod, plus warnings, errors and messages mods write to the BepInEx log and runeskald.log's stages and alerts. The same line again becomes one row with a count. `F` filters: everything, what mods did in the world, or problems only. The tab shows how many new lines came in.
  - **3 Mods**: one row per mod with status, start-up time (slowest marked), Harmony patches, settings, console commands, this session's warnings and errors, and what it adds to the game; below it the keys mods use, synced settings and mod content in use.
  - **4 Clashes**: duplicates, game methods several mods change (one line per method: run order and which mods can skip the game's code), patch order requests that do nothing, content problems, objects of removed mods and errors by mod. The tab shows the count.
  - **5 Logs**: the BepInEx log's and the game's own (Player.log) warnings and errors, grouped by mod and message (numbers and item names aside) with a count.
  - **6 Details**: all of activity.txt.
- The live feed is read in the game every 2 s while you are in a world, with the same read-only lists as activity.txt (no game patches), and written to `BepInEx/RuneskaldPreloader/live.txt`, never to runeskald.log. New setting `[Checks] LiveFeed` (on).
- The window closes by itself 2 minutes after the game ends, with a countdown on its last line; any key keeps it open.

## 0.4.2

- Game methods several mods change (`activity.txt`): the prefixes are listed in the order they really run, worked out the way HarmonyX orders them (priority, then the order they were added, then the mods' own before/after requests). When two mods have the same priority, the line says their order follows load order.
- Corrected: a mod's prefix that can stop the game's own code does not stop the other mods' prefixes or postfixes in BepInEx's HarmonyX (it did in plain Harmony). The line now says only the game's code (and other mods' changes inside it) is stopped.
- New list **Patch order requests that do nothing**: a mod asking to run before or after another mod that has no patch on that game method, usually because that mod is not installed.

## 0.4.1

- Start-up time per mod: the time BepInEx spends loading each mod (its file and its Awake, including the Harmony patches it applies there), taken from BepInEx's own Loading lines. The **Mods loaded** line adds the total and the slowest mod; `activity.txt` lists every mod in BepInEx's load order. Nothing new is written to runeskald.log, and BepInEx is not changed.

## 0.4.0

- Error firewall: when another mod's Harmony patch throws an error, the game method it patches still runs (before, that call of the game method stopped). The error is still counted and named for the mod. At the main menu the mods' prefixes, postfixes and finalizers are marked with HarmonyX's own try/catch, a few game methods per frame; patches added later are marked once you are in the world. Runeskald's own patches are never touched.
- Breaker: when one mod's patches on one game method keep failing (5 errors within 10 s, or 20 in all), they are removed from that game method until the game restarts, and one **BREAKER** line in runeskald.log says so. That part of the game then runs as if the mod were not installed. Patches are never removed while a world is loading.
- `activity.txt` has a Firewall section: how many patches are wrapped, and each mod and game method with caught errors and whether it was switched off.
- New setting `[Firewall] Contain` (on). Off: errors are only reported, as in 0.3.
- Not covered yet: transpilers, a mod's own Update or event code, its threads, and code that already ran before the main menu.

## 0.3.1

- A setting written in a section where the mod does not read it is explained in full: the line does nothing, which section the mod reads it from and the value it uses there, that it is probably left over from an older version of the mod or put in the wrong section, and the two fixes (delete it, or move the value).
- Content added through Runeskald (items, build pieces, recipes, effects) is named to the mod that added it, from Runeskald's own public list of registered content (Runeskald 1.1.4 or newer); the ASSETS line lists each mod with what it added.

## 0.3.0

- Mod content: after you enter a world, the content mods added (items, build pieces, other objects, recipes, effects) is counted in one **ASSETS** line and listed per mod in `activity.txt`, with how many of each mod's things you carry and how many are loaded around you. It is compared with a list of the game's own content for your game version, read once, not every frame.
- Content problems: a recipe with a missing ingredient (it costs less or nothing) or that makes nothing is an alert; items or pieces without an icon or with an untranslated name are listed. Two mods (or a mod and the game) adding the same name, and a mod item that has the same item name as another item, are alerts.
- Removed mods: when an item or an object in your world comes from a mod that is no longer installed, one alert names it (and the mod, when this PC saw it before) and says to close the game and reinstall the mod to keep it. The game's own repeated lines about it are read once each.
- Asset bundles mods have open, with the mod that ships each and its size, are counted at the main menu and listed in `activity.txt`. `activity.txt` also lists the network messages mods add and the values mods keep on your character.
- What is not in this version: telling which mod added content made in code without an asset bundle (it is listed as "owner unknown"), the Jotunn, ServerSync and other library views, and memory per mod.
- New setting `[Checks] ModContent`.
- The window stays open after the game closes, until you press `Q` or `Esc` or close it; it no longer closes on any key or after 30 minutes. New key `S` saves this session's logs (runeskald.log, the BepInEx log, activity.txt and the game's Player.log) to `BepInEx/RuneskaldPreloader/saved-logs/<date>` and opens that folder. The key line is shorter so it fits a narrow window.
- Starting the game again while the window from the last game is still open reuses that window: it clears and shows the new session instead of a second window opening.

## 0.2.1

- The window looks like a plain command window: black background and gray text, with colour only on problems (red for failed mods and errors, yellow for warnings and duplicates).

## 0.2.0

- What mods do: a new `activity.txt` (key `A` in the window) lists each mod's Harmony patches, the game methods several mods change, each mod's settings file and keys, the console commands mods add, the game events mods listen to, and the errors of each mod. It is read once at the main menu and once after you enter a world, not every frame.
- Duplicate alerts in the window and in `runeskald.log`: the same patch applied twice by one mod, the same event handler added twice, one mod installed twice under different IDs, two mods on the same key, two mods sharing one settings file, and a network message name that is already taken.
- Synced settings: one line saying whether this PC's settings or the server's settings are used for each mod that syncs its settings through Runeskald, and which ones the server locks.
- Errors are found for the right mod when one DLL holds several mods, and a mod that wraps the game's log no longer gets the blame for errors it only passes on. An error inside a game method that only one mod patches is counted for that mod; when several mods patch it, the BepInEx log names them all.
- Errors from the game's own log now point to `Player.log` when BepInEx does not write them to its log (the Valheim pack's default).
- New setting `[Checks] ModActivity`.

## 0.1.0

- First version: the status window, `BepInEx/runeskald.log`, mod statuses with the first error of each mod, load failures with their reason, odd `.cfg` settings, a mod check against the game version (cached), game stages, clean and unclean exits, and an on-demand report.
