# Changelog

## 1.6.0

Server cards: a server can tell players about itself before they join.

- The owner of a server writes a card in `r4v9n1.runeskald.cfg`, section `[ServerCard]`: a message, a longer text (rules), a
  colour and an item whose icon stands for the server. Mods on the server can add lines of their own.
- `Show = Visitors` (the default): players who joined get the card, and their start menu remembers it.
  `Show = Everyone`: the start menu reads it without joining and without the password. `Show = Off`: nobody gets it.
- Shown to everyone, the card also has the day and the defeated bosses (`ShowProgress`), and the list of mods the join check
  needs when the owner turns that on (`ShowMods`, off by default).
- With the mod list, a player sees before joining whether their game and mods fit, and what to install, update or remove:
  the same check and the same lines a refused player gets.
- Runeskald itself shows nothing new on the screen. A menu mod asks for a card and draws it.

BepInEx:

- Runeskald now asks for BepInExPack_Valheim 5.4.2360, the newest one. Mod managers install it along with Runeskald.

Good to know:

- Reading without joining works for dedicated Steam servers on the public list. Crossplay servers, servers with `-public 0`
  and games of other players cannot answer; for those there is the card of the last visit.
- What a server sends is cut to length and cleaned of text tags and invisible characters, and is never run or opened.
- The remembered cards (at most 200) are in `BepInEx/Runeskald/visited-servers.txt` on the player's own PC.

For mod makers: `ServerCards.Request`, `Remembered`, `Forget`, `SetLine` and `KnownBosses`; `ServerCardAnswer`, `ServerCard`,
`CardLine`, `CardVerdict`, `CardSource`. No existing API changed.

Tested and passed on this version (automated runs, in the real game where it says so):

- 239 Runeskald tests and 66 Preloader tests; no public API removed or changed since 1.2.3.
- With a dedicated server and the game on one PC, both on BepInExPack_Valheim 5.4.2360, 14 of 14 checks: joining and the
  remembered card, a server that cannot answer, reading without joining (about 0.1 seconds), asking by name, the mod list
  with one missing mod, switching the card off, an address where nobody answers, and 40 servers asked at once.
- A player with 1.5.0 on a server with 1.6.0, and the other way round: both join, no errors.
- The 66 menu and key checks of 1.5.0 pass again, with CheckMyStuff, BrennivinProtection, LightMyFire, HereComesTheVein,
  InventoryLink, Equipment Sheet and Jotunn 2.30.3 installed.

Not tested: a server across the internet, a server on the public list, and a crossplay server.

## 1.5.0

Menus, keys and key hints for mods:

- A mod can put its own entries in the start menu. They look like the game's, work with mouse, arrows and gamepad, and the
  menu is drawn closer together when many mods add one, so Quit stays on the screen.
- Mod windows can be opened in the start menu too, not only in a world. Escape closes them there as well.
- New controls that look like those of the game's settings: sliders and dropdowns.
- Key fields: the player clicks the field and presses the new key, with Ctrl, Shift or Alt, or a gamepad button with a
  second one held. Escape keeps the old key, Delete removes it. The game does not react to the key while a field waits.
- Mods can show their keys in the game's key hints at the bottom of the screen, for an item, a build piece or their own
  condition. The hint follows when the player changes the key, and shows gamepad buttons while a gamepad is used.
- Gamepad buttons can be changed in a mod's config file: `JoyLBumper + JoyButtonY`. A wrong name is logged with the closest
  right one.
- Two mods on the same key are named in the log. `runeskald keys` in the console (F5) lists every mod key and what it shares,
  with the game's own keys too.

Fixed:

- A button made by a mod directly in a window in a world could grow over the whole window. It now has the size asked for.

For mod makers: `MainMenu`, `ModKeyHints`, `KeyField` and `GamepadChord` are new; `GameUI.CreateSlider`, `CreateDropdown`,
`CreateKeyField`, `CreateGamepadField`, `ControlsReady`; `HotkeyOptions.Gamepad` and `ExactModifiers`; `Hotkeys.SharedKeys`.
No existing API changed.

Tested and passed on this version (automated runs, in the real game where it says so):

- 234 Runeskald tests and 66 Preloader tests; no public API removed or changed since 1.2.3.
- In the game, 66 of 66 checks in one session through the start menu, a world and back to the start menu, with a simulated
  keyboard and gamepad: menu entries and their order, every control in both places, their size in the window, binding and
  removing keys, key hints for an item, a build piece and a condition, hints with a gamepad, and shared keys.
- The same 66 checks pass with CheckMyStuff, BrennivinProtection, LightMyFire, HereComesTheVein, InventoryLink,
  Equipment Sheet and Jotunn 2.30.3 installed.

Not tested: a real gamepad in a player's hands, other languages and other screen sizes.

## 1.4.0

Game assets in mods:

- A mod's Unity bundle can use the game's own meshes, materials, shaders, textures, icons, sounds and effects without
  shipping copies. Name an asset or a child object `rs~Name` in Unity (a stand-in), and Runeskald puts the game's own there
  when the prefab is added. `rs~SwordIron~attach` is a child of a prefab, `rs~SwordIron#1` its second material or icon.
- It works in prefabs, materials, data assets and every script field, effect lists and nested values included. Only a field
  that holds a stand-in is changed.
- A name that cannot be found is logged with the mod, the place in the prefab and the closest name.
- `runeskald assets <prefab>` in the console (F5) lists the meshes, materials, icons and sounds of a prefab with the name to
  use for each.
- Two mods that ship different bundles under the same name no longer get each other's models: the second is refused and the
  log names both mods. Two mods that ship the same bundle still share one copy.

For mod makers: `GameAssets` is new (`Find`, `TryFind`, `Fill`, `FillBundle`, `IncludeAll`). `ModAssets.LoadVanilla` picks
the file that fits the type asked for when a name is used by several kinds. No existing API changed.

Tested and passed on this version (automated runs, in the real game where it says so):

- 229 Runeskald tests and 66 Preloader tests; no public API removed or changed since 1.2.3.
- In the game with a player on a dedicated server, 99 of 99 checks: a real Unity bundle filled with the game's mesh, materials,
  shader, texture, icon, sound and effect; child objects; a misspelled name; two different bundles with one name and two
  equal ones; every name that `runeskald assets` prints for four prefabs leads back to the same asset; synced settings and
  translations as in 1.3.0.
- Single player, a new world and loading it again, 2 of 2 without a warning or error in the log: together with CheckMyStuff,
  BrennivinProtection, LightMyFire, HereComesTheVein, InventoryLink, Equipment Sheet and Jotunn 2.30.3.

## 1.3.0

Joining a server:

- A player whose mods or game version do not fit is told so before the game asks for the password, not after it. Both sides
  need Runeskald 1.3.0 for this; with an older one the check runs where it did before.
- New reason in the refusal: the server and the player run Valheim versions that cannot play together. It says which side
  has to update.
- The server's config values are in force before the client builds the world, so mods that read them while the world loads
  see the server's values from the start.
- The server sends its own mod list and content report only after the password was accepted.
- A refusal names only the mods that are the problem, not the server's other mods.
- New server setting `[Join] RefusalReasons`: `Full` (default) lists every mod to install, change or remove. `Short` tells
  the player only how many mods do not match; the server's log keeps the full list.
- When the server's config of a mod cannot be used on a client (another mod version allows other values), the player now
  sees it on the screen and in the console (F5). The join itself is still allowed.

Translations:

- Translation files can be JSON, YAML, CSV or TSV. A CSV or TSV sheet holds all languages, one per column. No extra DLL is
  needed. A line that cannot be read is logged with its file and number, and the rest of the file is used.
- A mod, or a file alone, can add a language the game does not have. It appears in the language setting with its own name,
  and everything not translated yet is shown in a base language of your choice, the game's own texts included.
- Players can correct any text, of the game or of a mod, with files in `BepInEx/config/Runeskald/Translations`. They always
  win. `runeskald translations reload` in the console (F5) reads them again without a restart.
- When two mods set the same text differently, the log names both. `runeskald translations` lists all of them, and
  misspelled language names with the name that was probably meant.

For mod makers: `ProblemAction.GameVersion`, `Translations.AddLanguage`, `Languages`, `Remove`, `GetOwner` and `Problems` are
new. No existing API changed.

Tested and passed on this version (automated runs, in the real game where it says so):

- 226 Runeskald tests and 66 Preloader tests; no public API removed or changed since 1.2.3.
- Multiplayer on a dedicated server, 130 of 130 checks in 6 setups: joining with synced settings, a missing mod and a wrong
  mod version (both refused before the password), a wrong password, and Runeskald 1.1.4 on either side.
- Translations in the game: CSV, YAML and JSON files, a broken line in a file, an added language with the game's own texts
  from its base language, two mods with the same word, taking a mod's words out, a player's correction and reading it again.

## 1.2.3

Fixed package: the Runeskald Preloader's console program (`RuneskaldConsole.exe`) should not have been packaged with the
mod. It is removed and the mod is packaged again, with DLLs and the developer help files only.

New and improved:

- The Preloader writes everything itself, without the console: `BepInEx/runeskald.log` (how each mod is doing), and in
  `BepInEx/RuneskaldPreloader` `activity.txt` (what each mod patches, adds and listens to) and `live.txt` (what mods do
  while you play).
- New: the report is saved by itself, one file per game session (`BepInEx/RuneskaldPreloader/report-<date>.txt`, the newest
  ten are kept). It holds the log, the mod activity, the installed mod files and the last warnings and errors, ready to
  share when you ask for help. `[Checks] SaveReport = false` in `BepInEx/config/r4v9n1.runeskaldpreloader.cfg` turns it off.
- The Preloader starts no other program.
- The settings check, the alerts and the protection against patches that keep failing work as before.
- Not in this version: the console window with its pages, and the check of mod files against your game version.
- `Runeskald.xml` (API help in the code editor) and the `.pdb` files stay in the package for mod makers.
- When you update by hand, delete `RuneskaldConsole.exe` and `RuneskaldConsole.pdb` from
  `BepInEx/plugins/RuneskaldPreloader`. Left there, they do nothing: the game no longer starts them.
- Nothing changed in Runeskald itself or for mods that use it. Everything new since 1.1.4 is listed under 1.2.2 to 1.2.0.

Tested and passed on this version (automated runs, in the real game where it says so):

- 219 Runeskald tests and 66 Preloader tests; no public API removed or changed since 1.2.2.
- Single player in the game, 6 of 6 runs: new world, loading it again, with Jotunn, with other mods, updated over 1.2.2 with
  the old console file left behind, and Runeskald without the Preloader. The player's saves were unchanged.
- Fault test in the game: a patch that keeps failing was switched off; when two mods carry the same failing code, both were
  named and nothing was switched off, as intended.
- CheckMyStuff, BrennivinProtection, LightMyFire, HereComesTheVein and InventoryLink on a dedicated server, 3 of 3 setups,
  also against Runeskald 1.1.4 on either side.
- Jotunn with Runeskald on client and server: 83 of 83 checks.
- Multiplayer on a dedicated server: 244 of 244 checks in 14 setups (joining, refused joins, missing and older mods, synced
  settings, admin rights, server restart).
- Saving a report took 16 to 77 ms in normal sessions.

## 1.2.2

The first public release of everything listed under 1.2.1 and 1.2.0 below; both were test builds.

- The API help file (`Runeskald.xml`) carries no internal notes.

## 1.2.1

Test build, never published. Changed since the 1.2.0 test build, all in the Runeskald Preloader:

- When a mod's patch keeps failing and several mods carry the same patch code, the Preloader names them all and switches
  nothing off, because the error does not say whose copy failed.
- Values of settings named like a password, token, secret or webhook are never written to `runeskald.log`.
- One mod file that cannot be read to its end no longer stops the check of the others; the Preloader names that file.
- A respawn that takes a while to load is no longer taken for leaving and entering the world.

## 1.2.0

For players: the **Runeskald Preloader** is now part of Runeskald. It comes in this package and has Runeskald's version.
It is a small window that opens with the game and shows how your mods are doing: one line per mod (OK, ERRORS, FAILED,
DOUBLE), odd values in settings files, a check of each mod file against your game version, and the game's stage. New in
this release:

- Pages in the same window (keys `1` to `6` or `Tab`): **Live** (what mods do while you play: objects built, removed or
  changing owner, mod items in your inventory, values on your character, patches added during play, new clashes, and the
  mods' own log lines; `F` filters it), **Mods** (one row per mod: start time, patches, settings, commands, warnings,
  errors, content), **Clashes** (game methods several mods change and the order their patches run in), **Logs** (BepInEx
  and game warnings and errors, grouped with counts) and **Details** (all of activity.txt). The status screen stays as it was.
- The window closes by itself 2 minutes after the game closes; press any key to keep it open.
- A separate older copy of the Preloader in `BepInEx/patchers` and `BepInEx/plugins` is no longer needed: remove it. If it
  is still there, only one copy works.
- Settings: `BepInEx/config/r4v9n1.runeskaldpreloader.cfg` (`[Window] ShowWindow = false` hides the window). The
  dedicated server gets no window.

For players with **Jotunn** mods: Runeskald and Jotunn now work side by side. Jotunn still checks the mods built on
it; Runeskald lists them in its join check and in `runeskald report` (with the rule each one asks Jotunn to enforce)
and never refuses a join because of them. When Runeskald refuses a join, its own list with the **Copy list** button is
shown first and Jotunn's window follows when you press OK, so neither list is lost. Runeskald's join check runs before
Jotunn's. Runeskald does not reference or change Jotunn.

For mod makers (nothing changes for mods that do not use these):

- `ModCompat.ServerHas(guid)` also knows mods built on Jotunn: from the server's Runeskald hello, and on a server whose
  Runeskald does not name them (or that has no Runeskald) from Jotunn's own list of the server's mods.
- `ModelCheck.Check(prefab)` and `ModelCheck.CheckBundle(bundle)` (module `Runeskald.Assets`) list what is wrong with your own models before you register them, one line each: a material that will draw pink because its shader is in another asset bundle that is not loaded, or because the shader cannot run on the player's graphics card or graphics API, and a build piece or item without a `ZNetView` (not saved, not seen by other players). A Jotunn placeholder shader (`JVLmock_...`) is named as a note. It only reads, changes nothing and logs nothing; an empty list means no problem found. `CheckBundle(bundle)` loads every prefab of the bundle, so use it while developing or behind a setting.
- `ModServices` (new module `Runeskald.Services`): one mod offers a typed API under "<its plugin GUID>/<name>" with a version, and other mods use it without referencing its DLL: `TryGet`, or `WhenAvailable`, which runs once as soon as the provider is there, in either load order. One provider per id; a version minimum and a type check; a mismatch (also the same interface name from two DLLs) is refused with a line, never cast; `WhyMissing` says "not installed", "installed but does not provide it", "older than you need" or "type mismatch". The support report gets a "Mod services" section once a mod uses it. Nothing is sent over the network.
- `ItemValues.For(modId, item)` (module `Runeskald.Data`): per-mod values on one item, such as an enchant level or a socketed gem, under keys "<mod id>/<key>" in the game's own item data. The game copies, saves and sends them with the item, through chests, the ground, relogs and other players, so Runeskald adds no patch. Limits: a key of 64 bytes, a value of 1 KiB, 2 KiB per mod per item. For items that do not stack: the game merges stacks without looking at these values, so `ItemValues.IsStackable(item)` tells you, and a write on a stackable item logs one warning per mod.
- The API reference says, under every type, where it runs (server, zone owner, the player's own game, any), which machines need Runeskald, and whether players without Runeskald stay safe. The facts are in `docs/runs-where.json`, each with its source line, and packaging refuses a release where a public type has none.
- New page `docs/SERVER-ONLY.md`: what a mod that runs only on the server can and cannot change for players without it, which requirement to declare, how to see which players lack your mod, and what is known (and not tested) about crossplay.
- The example mod checks its item before registering it.
- README: the module table listed Compat, Sync and Shared twice; each is one complete row now.

## 1.1.4

Documentation update: no behaviour changes, the code is the same as 1.1.3.

- Runeskald is open source under the MIT license. The source is on GitHub (https://github.com/r4v9n1/Runeskald) and the license text now ships in the package as `LICENSE`.
- Mod makers can add Runeskald from NuGet with one line: `<PackageReference Include="R4V9N1.Runeskald" Version="1.1.4" PrivateAssets="all" ExcludeAssets="runtime" />`. `ExcludeAssets="runtime"` keeps `Runeskald.dll` out of your mod's output.
- The mod page on Hexium/Thunderstore links the source and states the license, and the API help file (`Runeskald.xml`) no longer carries internal notes in its comments.

## 1.1.3

- Hotkeys read their modifier keys only on the frame the main key fires (as BepInEx itself does), and the hotkey list is copied only when a hotkey is added or removed: no garbage every frame.
- Network: queued Runeskald messages wait while the connection's send queue holds more than 8 KiB (new `RuneNet.SendQueueLimitBytes`), so a large message no longer holds back the game's own world updates.
- Content: registering content from an `ObjectDBReady` handler no longer re-enters the table setup and fires `ObjectDBReady` again (it could loop until the game crashed); the new content is put in once more instead.
- Translations: adding one word writes only that word into the live table, not every word again.

## 1.1.2

- Join check: the Copy list gives each mod its Hexium link first, then its Thunderstore link (1.1.0 and 1.1.1 gave Thunderstore only). New `PackageIds.HexiumUrl(id)`.
- Admin panel more compact: smaller text (15), headings (19), rows and buttons (26 high), text fields with the same text size, and every setting row shows its name on the left and its control on the right.
- GameUI.CreateToggle fits the copied PvP box and tick to the toggle's size (22 px, or the new `size` overload) and drops the PvP label, so checkboxes are no longer much larger than the text beside them.

## 1.1.1

- GameUI.CreateText sets the game font before the text starts, so Runeskald windows and mods that use it no longer log "The LiberationSans SDF Font Asset was not found" once per text; texts made under a hidden window keep the TextMeshPro default settings (word wrap, kerning).

## 1.1.0

- New module Runeskald.Shared (SharedObjects) for any mod: RequestOwnership asks the current owner of a chest or any
  network object for it, the way the game hands over a chest when it is opened, so two games never change one object
  from old data (lost or duplicated items). Open chests and chests the player may not open stay with their owner; mods
  add their own checks with AddGuard, keep an object during a change with Hold, and send requests to whoever owns an
  object with SendToOwner. Works in single player, on a host, on joined clients and on a dedicated server; the server
  needs no Runeskald for it, an owner without Runeskald answers NoAnswer after the time-out so mods can fall back.
- RequestOwnershipAll asks the owners of several objects at once and calls back once, when every one has answered (for
  example a sort that fills many chests).
- SendToOwner messages that reach a game which just handed the object over now follow it to the new owner (and wait up
  to 3 s for the hand-over data), so a mod's request, acknowledgement or refund is not lost during a hand-over. A
  message is never sent back to a game that forwarded it; one that reaches a game which just gave the object to the
  sender itself goes back to the sender after the wait. Two hand-overs of one object within about 3 s can still drop a
  message; that is logged.
- Shared.OwnershipSet: objects a mod wants to own while an activity lasts (a build hammer out, a crafting window open).
  It asks the owners in the background, a few at a time, never claims an object another game owns and never gives one
  away. An object the mod used (MarkUsed) is kept for up to 10 s, so while one player keeps using a chest another
  player's game waits and gets it after the use stops; an object lost to another game is asked for again only while
  the mod says it is needed; an owner that does not answer (no Runeskald) is skipped for 60 s.
- Holds are now per holder: Release ends only the hold placed with Hold, an OwnershipSet's Stop ends only its own
  keeps. After an owner grants a request, the asking game waits up to 3 s more for the object's data instead of
  answering NoAnswer when the data is slow.
- Join check: a refused player gets a Copy list button on the connect-error screen. It copies every reason, grouped
  (install, change version, update, remove, ask the server admin), each with its Hexium/Thunderstore link (Hexium first) when
  the package is known. The screen shows at most 8 lines and "...and N more". Package ids come from `[RuneskaldMod(ThunderstorePackage =
  "Namespace-Name")]` or the mod manager's install folder; manual installs get no link. The full list is also in the log.
  `ModCompat.LastRefusalProblems`, `LastRefusalText`, `CopyLastRefusal()`, `PackageId(guid)`.
- Join check: content fingerprint. Items, pieces, networked prefabs, recipes, status effects, conversions and skills
  registered through Runeskald are compared per mod at join (identity only). New server config `[Join] ContentMismatch`
  in r4v9n1.runeskald.cfg: Warn (default) lets the player in and shows what differs (center message, console, log,
  `ModCompat.ContentDiffers`); Refuse refuses the join with one line per differing mod. Clients older than 1.1.0 send no
  content report: under Refuse they are refused with "install Runeskald 1.1.0 or newer". Players and servers on 1.0.x
  still join each other as before. `ContentModule.Entries` / `Fingerprint`, `ModCompat.ContentPolicy`, `ServerContent`,
  `ClientContent(peer)`.
- Fix: a prefab or recipe added through `Items.Add` / `Pieces.Add` was logged (and counted) as Runeskald's own; it now
  names the mod that called `Items.Add` / `Pieces.Add`.
- Not done: mod requirements in the server browser. The game's server list has no room for them that every server and
  client reads safely, so it was left out.
- Admin panel (Ctrl+F7, "Admin panel / Hotkey" in r4v9n1.runeskald.cfg): Mods (the server's mods against every player's),
  Players (each player's Runeskald, mods and ping), Config (every synced entry with its server value; admins change
  ServerEnforced values live) and Report tabs. Mods add their own tabs with `AdminPanel.AddTab`. Never shown on a
  dedicated server. New namespace Runeskald.Admin: `AdminQueries.RequestOverview`, `RequestConfigView`,
  `RequestServerReport` (admin only, checked by the server; needs the server's Runeskald 1.1.0 or newer).
- Server-confirmed config edits: `ConfigSync.RequestEdit` gets exactly one answer (Applied, Unchanged, BadValue,
  OutOfRange, ServerOnly, NotAdmin, NoAnswer, ...) with the value in force; `ConfigSync.EditAnswered` fires for every
  answer, also for changes made in ConfigurationManager, so a refused change is no longer silent. `ConfigSync.Configs`,
  `ModConfig.Entries` list what is synced.
- `runeskald report [local]` console command and the panel's Report tab write a support report to
  BepInEx/Runeskald/reports (versions, mods, patch modules, config sync, network and ownership state, recent warnings,
  `RuneskaldReport.AddSection` sections of mods, the server's part for admins) and copy it to the clipboard. Player and
  world names, platform ids, IP addresses, paths and the OS user name are removed. "Report / Keep files" keeps the
  newest 10.
- UI: `GameUI.CreateScrollList`, `CreateToggle`, `CreateInputField` and `CloseOnEscape` (Escape closes the topmost mod
  window instead of opening the game menu).
- Input: `InputState.IsTyping` is also true while a text field of a mod window has focus.
- `ModCompat.ServerMods` (the server's announced mods) and `NetPeer.Stats` (messages, bytes, refusals and queues per
  connection).

- New module Runeskald.State (SyncedState) for any mod: key/value stores the server owns. Joining clients get a full
  copy, then only the changes; Changed fires on every peer. Players ask for changes with Request, checked on the server
  by ClientWrites (None, AdminOnly, Anyone) and the store's Validator; server code uses Set and CompareAndSet. Persist
  keeps values in the world save (SchemaVersion and Migrate upgrade old saves; saves from a newer mod version are loaded
  and never overwritten). Typed values with Value<T>. A lost update is found and the store fetched again; a frame with
  too many changes sends a full copy. Servers announce the feature in their join handshake, so clients on a server
  without it get Ready at once with their defaults; a Request made before a store is Ready waits for it and never
  reaches a server without synced state. World data ids starting with "runeskald.state." are now reserved.
  Console: "runeskald state".

## 1.0.1

- Package: Runeskald.pdb no longer holds the build folder or a source repository link; error traces keep their line
  numbers.

## 1.0.0

- First stable release: the public API is the one 0.2.4 had, now covered by the version promise. The server and every
  player need the same Runeskald MAJOR version (1.x) to join; mods built for 0.2.x keep working unchanged.
- Package: Runeskald.xml (API help for modders' editors) and a portable Runeskald.pdb (line numbers in error traces when
  debug_enabled is on in doorstop_config.ini) ship next to Runeskald.dll.
- Join check: every line a refused player sees names the mod, both versions and what to do (install the server's version,
  disable the mod, update to the minimum, or ask the server admin).
- Versions: Runeskald follows MAJOR.MINOR.PATCH; public API is removed or changed only in a new MAJOR, after being marked
  [Obsolete] for at least one MINOR. Every Runeskald build checks its public API against the last release.

## 0.2.4

- Config sync: the player's cfg file never receives server values. While on a server, any save of a synced mod's file
  (a changed setting, a config manager, Config.Save) writes the player's own values; server values stay in memory.
- Session: each Runeskald session start step runs on its own, so one failing step is logged and the others and the
  Started event still run.

## 0.2.3

- UI: InventoryHidden fires only when the inventory really closes (the game calls Hide every frame on the main menu and
  while dead). A blocking mod window now also stops use, hotbar and other player actions, not only movement and camera.
  The Runeskald canvas follows the game's GUI scale and resolution, through the game's own scaler. Windows made with
  CreateWindow close when leaving a world.
- Content: ObjectDBReady fires once per item table, also when a mod adds items inside VanillaReady. An item with the
  same item name (m_shared.m_name) as another item is refused with an error, since the game would stack and count the
  two as one. A conversion at a station without that kind of station, or for an input the station already converts, is
  logged instead of dropped silently.
- Lookups: Prefabs.Find and GameUI.Sprite list loaded assets again only after new assets may have loaded (a world
  table, a bundle or asset loaded through Runeskald, or the new Prefabs.Refresh), not on every miss.
- Translations: a resource named X.Translations.json is skipped with a warning instead of stopping the load; each file
  loads on its own.
- Spawns: entries added after zones loaded reach the spawn systems already running.

## 0.2.2

- Network: a compressed message that announces more than deflate can produce (1032:1) is refused before any memory is
  set aside; the inflated size counts against the sender's byte budget and the channel's own limit is checked at the
  first frame.
- Network: on a server, a connection the game has not accepted yet (version, ban list, password) can use only
  Runeskald's handshake; mod channels neither take its messages nor send to it, so server config never reaches it.
- Network: a reply larger than its channel allows fails the request at once instead of waiting for the time-out.
  Refusals are logged once per connection.
- Sync: a mod whose config cannot be sent (a value over 64 KiB) is left out with an error; the other mods still sync.
  A player's change of an entry the server leaves unlocked is kept after leaving the server.
- Commands: tab completion asks the command for its options every time.

## 0.2.1

- Map: `MapPins.IsReady` is true inside the `MapReady` handler, so pins added there are kept.
- Commands: a command added in `Awake` is checked against the game's own commands once the game fills its table;
  a clash is refused with an error in the log instead of replacing or being replaced silently.
- Worldgen: `Spawns.Add` and `Vegetation.Add` refuse an entry without a prefab (return false) and never pass one to
  the game's loops.
- Sync: on a client, `ModConfig.Ready` waits for the server's snapshot, which a Runeskald server now always sends
  (empty too); with a server without Runeskald it fires at once. `WhenReady` called before a session (in `Awake`)
  waits for that session instead of being dropped.
- Data: `WorldData.For` handles always use the world that is loaded now; a world file that cannot be read is never
  overwritten that session, and an invalid one is kept as `.unreadable`. The docs no longer claim cloud-save support.

## 0.2.0

- First full release of the library modules (sync, network, compatibility, content, UI, input, commands, map, data,
  worldgen).

## 1.0.2

- Messages: `GameMessages.Center` and `GameMessages.TopLeft` sent while the loading screen covers the HUD (spawning,
  respawning, teleporting, sleeping) now wait until it is gone, so a greeting sent when the player spawns is seen. Center
  messages are shown one after another for 4 seconds each instead of the later one replacing the earlier one. Mods need
  no change.
- For modders: a getting-started guide in the README, an API reference (`docs/API.md`) generated from the code of each
  release, a `dotnet new runeskald-mod` project template and an example mod that uses each main module.

## 1.0.1

- Package: Runeskald.pdb no longer holds the build folder or a source repository link; error traces keep their line
  numbers.

## 1.0.0

- First stable release: the public API is the one 0.2.4 had, now covered by the version promise. The server and every
  player need the same Runeskald MAJOR version (1.x) to join; mods built for 0.2.x keep working unchanged.
- Package: Runeskald.xml (API help for modders' editors) and a portable Runeskald.pdb (line numbers in error traces when
  debug_enabled is on in doorstop_config.ini) ship next to Runeskald.dll.
- Join check: every line a refused player sees names the mod, both versions and what to do (install the server's version,
  disable the mod, update to the minimum, or ask the server admin).
- Versions: Runeskald follows MAJOR.MINOR.PATCH; public API is removed or changed only in a new MAJOR, after being marked
  [Obsolete] for at least one MINOR. Every Runeskald build checks its public API against the last release.

## 0.2.4

- Config sync: the player's cfg file never receives server values. While on a server, any save of a synced mod's file
  (a changed setting, a config manager, Config.Save) writes the player's own values; server values stay in memory.
- Session: each Runeskald session start step runs on its own, so one failing step is logged and the others and the
  Started event still run.

## 0.2.3

- UI: InventoryHidden fires only when the inventory really closes (the game calls Hide every frame on the main menu and
  while dead). A blocking mod window now also stops use, hotbar and other player actions, not only movement and camera.
  The Runeskald canvas follows the game's GUI scale and resolution, through the game's own scaler. Windows made with
  CreateWindow close when leaving a world.
- Content: ObjectDBReady fires once per item table, also when a mod adds items inside VanillaReady. An item with the
  same item name (m_shared.m_name) as another item is refused with an error, since the game would stack and count the
  two as one. A conversion at a station without that kind of station, or for an input the station already converts, is
  logged instead of dropped silently.
- Lookups: Prefabs.Find and GameUI.Sprite list loaded assets again only after new assets may have loaded (a world
  table, a bundle or asset loaded through Runeskald, or the new Prefabs.Refresh), not on every miss.
- Translations: a resource named X.Translations.json is skipped with a warning instead of stopping the load; each file
  loads on its own.
- Spawns: entries added after zones loaded reach the spawn systems already running.

## 0.2.2

- Network: a compressed message that announces more than deflate can produce (1032:1) is refused before any memory is
  set aside; the inflated size counts against the sender's byte budget and the channel's own limit is checked at the
  first frame.
- Network: on a server, a connection the game has not accepted yet (version, ban list, password) can use only
  Runeskald's handshake; mod channels neither take its messages nor send to it, so server config never reaches it.
- Network: a reply larger than its channel allows fails the request at once instead of waiting for the time-out.
  Refusals are logged once per connection.
- Sync: a mod whose config cannot be sent (a value over 64 KiB) is left out with an error; the other mods still sync.
  A player's change of an entry the server leaves unlocked is kept after leaving the server.
- Commands: tab completion asks the command for its options every time.

## 0.2.1

- Map: `MapPins.IsReady` is true inside the `MapReady` handler, so pins added there are kept.
- Commands: a command added in `Awake` is checked against the game's own commands once the game fills its table;
  a clash is refused with an error in the log instead of replacing or being replaced silently.
- Worldgen: `Spawns.Add` and `Vegetation.Add` refuse an entry without a prefab (return false) and never pass one to
  the game's loops.
- Sync: on a client, `ModConfig.Ready` waits for the server's snapshot, which a Runeskald server now always sends
  (empty too); with a server without Runeskald it fires at once. `WhenReady` called before a session (in `Awake`)
  waits for that session instead of being dropped.
- Data: `WorldData.For` handles always use the world that is loaded now; a world file that cannot be read is never
  overwritten that session, and an invalid one is kept as `.unreadable`. The docs no longer claim cloud-save support.

## 0.2.0

- First full release of the library modules (sync, network, compatibility, content, UI, input, commands, map, data,
  worldgen).
