# Runeskald

Current release: **1.6.0**

A shared library for Valheim mods. Players install it because a mod needs it; it adds nothing to the game by itself.
All R4V9N1 mods (CheckMyStuff, BrennivinProtection, LightMyFire, HereComesTheVein, InventoryLink) need Runeskald
from their Runeskald versions on, and no longer use Jotunn.

It works the same on **single player**, on a **host** (a player who opens their world to others), on a **client** and
on a **dedicated server**. Install it everywhere a mod that needs it is installed: on the server too when that mod is
on the server.

## Runeskald Preloader (included)

It keeps an eye on your mods and writes what it finds to files you can read or share. It opens no window and starts no
other program.

- `BepInEx/runeskald.log`: one line per mod (**OK**, **ERRORS** with the first error, **FAILED** with the reason,
  **DOUBLE**), odd values in settings files, and the game's stage, without the wall of text in the BepInEx log.
- `BepInEx/RuneskaldPreloader/activity.txt`: what each mod does (patches, settings, keys, commands, content), and where
  mods change the same game code.
- `BepInEx/RuneskaldPreloader/live.txt`: what mods do around you while you play.
- `BepInEx/RuneskaldPreloader/report-<date>.txt`: one report per game session to share when you ask for help (your user
  folder name removed); the newest ten are kept.

When a mod's patch on a game method keeps failing, it is switched off there until the game restarts, so the game goes on.
Settings are in `BepInEx/config/r4v9n1.runeskaldpreloader.cfg`.

## Works with Jotunn mods

Runeskald and Jotunn can be installed together. Jotunn still checks the mods built on it; Runeskald does not reference
or change Jotunn. Runeskald lists Jotunn and its mods in its join check and in `runeskald report`, never refuses a join
because of them, and lets mods ask whether the server has a Jotunn mod. Runeskald's join check runs first, and when
Runeskald refuses a join, its own list with the **Copy list** button is shown first and Jotunn's window follows when
you press OK.

## For server owners: the server card

In the server's `BepInEx/config/r4v9n1.runeskald.cfg`, section `[ServerCard]`:

- `Message`, `About`, `Color` and `Emblem` are what players read about your server.
- `Show = Visitors` (default) gives the card to players who joined. `Show = Everyone` lets anyone read it without joining or
  knowing the password; nothing is public until you choose that. `Show = Off` gives it to nobody.
- `ShowMods` (off) and `ShowProgress` (on) choose whether the card for everyone has your mod list, and the day and bosses.

Players need a mod that shows cards in the start menu.

## What it gives mods

- **Networking**: named channels with size, rate and compression limits checked before memory is used; requests with replies.
- **Version checks**: server and client compare mod lists when a player joins; a refused player sees the reasons on the connect-error screen.
- **Server cards**: a server tells players about itself before they join (message, rules, day, bosses, and whether their mods fit), when its owner wants that; a menu mod shows it.
- **Config sync**: the server's values for synced settings apply while on that server and are never written to the player's own cfg file.
- **Content**: items, pieces, recipes, status effects, station conversions and custom skills that stay in the save.
- **UI and input**: windows and controls that look like the game's own, in the start menu and in a world; start menu entries; key hints; fields where the player presses a new key; hotkeys that are ignored while typing.
- **Shared objects**: a mod asks a chest's (or any object's) current owner for it, the way the game does when a chest is opened, so two players never change one chest from old data and items are never lost or duplicated.
- **Clear join refusals**: a refused player gets a "Copy list" button with every mod to install, update or remove and its Hexium/Thunderstore links (Hexium first); servers can also compare mod content (warn by default).
- **Admin panel**: admins see the server's players, mods and synced settings in game and change settings with a confirmed answer; `runeskald report` writes one support file.
- **Synced state**: key/value data the server owns, copied to every player and kept in the world save.
- **Values on items**: a mod keeps its own values on one item (an enchant, a gem) in the game's own item data; they travel with the item.
- **Services between mods**: one mod offers a typed API, others use it without a hard reference, in any load order, with version and type checks.
- **Model check for mod makers**: lists materials in a mod's own models that will draw pink and build pieces or items that are not networked, before they are registered; it only reads.
- **Commands, map pins, per-character and per-world save data, creature spawns and vegetation.**

## How it stays safe

- No IL transpilers: only prefix and postfix patches on stable game methods.
- Each module checks every game member it needs before patching; if one is missing after a game update, that module
  stays off and says so, and the others still run. `BepInEx/LogOutput.log` lists the module states at start-up; the
  console command `runeskald` shows them in game.
- A failing mod handler is logged with its mod's name and never stops other mods or the game.
- Admin rights are checked on the server against the sender's own connection.

## For mod makers

Depend on it with `[BepInDependency("r4v9n1.runeskald", "1.0.1")]` (the lowest Runeskald version your mod needs; `"1.2.2"` if you use something new in 1.2.2) and reference `Runeskald.dll` with
`<Private>false</Private>`. The plugin GUID `r4v9n1.runeskald` never changes. `Runeskald.xml` next to the DLL gives your
editor the API help, and `Runeskald.pdb` gives line numbers in error traces when `debug_enabled = true` in `doorstop_config.ini`.

Or get it from NuGet with one line in your .csproj (the same DLL and help file as this package):

```xml
<PackageReference Include="R4V9N1.Runeskald" Version="1.6.0" PrivateAssets="all" ExcludeAssets="runtime" />
```

`ExcludeAssets="runtime"` keeps `Runeskald.dll` out of your mod's output: players install Runeskald once, as its own
package. Source, a working example mod and the full API page: https://github.com/r4v9n1/Runeskald

### Versions and compatibility

Versions are MAJOR.MINOR.PATCH. A mod built against one Runeskald keeps working with every later release of the same
MAJOR version: public types and members are never removed, renamed or changed in a MINOR or PATCH release. Something
that has to go is first marked `[Obsolete]` with its replacement named, for at least one MINOR release, and removed only
in the next MAJOR. Every release is checked against the previous one by the build, and a break without a MAJOR bump is refused.

## About

I use AI to review code, assist with optimization and integrity; I manually test and review every mod, and all decisions and code remain my own.

## License

MIT, Copyright (c) 2026 R4V9N1. Source: https://github.com/r4v9n1/Runeskald. The license text is in `LICENSE` in this
package.

## Requirements

- BepInExPack Valheim
