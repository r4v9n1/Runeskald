# Runeskald

Current release: **1.1.4**

A shared library for Valheim mods. Players install it because a mod needs it; it adds nothing to the game by itself.
All R4V9N1 mods (CheckMyStuff, BrennivinProtection, LightMyFire, HereComesTheVein, InventoryLink) need Runeskald
from their Runeskald versions on, and no longer use Jotunn.

It works the same on **single player**, on a **host** (a player who opens their world to others), on a **client** and
on a **dedicated server**. Install it everywhere a mod that needs it is installed: on the server too when that mod is
on the server.

## What it gives mods

- **Networking**: named channels with size, rate and compression limits checked before memory is used; requests with replies.
- **Version checks**: server and client compare mod lists when a player joins; a refused player sees the reasons on the connect-error screen.
- **Config sync**: the server's values for synced settings apply while on that server and are never written to the player's own cfg file.
- **Content**: items, pieces, recipes, status effects, station conversions and custom skills that stay in the save.
- **UI and input**: windows and controls copied from the game's own inventory screen; hotkeys that are ignored while typing.
- **Shared objects**: a mod asks a chest's (or any object's) current owner for it, the way the game does when a chest is opened, so two players never change one chest from old data and items are never lost or duplicated.
- **Clear join refusals**: a refused player gets a "Copy list" button with every mod to install, update or remove and its Hexium and Thunderstore links (Hexium first); servers can also compare mod content (warn by default).
- **Admin panel**: admins see the server's players, mods and synced settings in game and change settings with a confirmed answer; `runeskald report` writes one support file.
- **Synced state**: key/value data the server owns, copied to every player and kept in the world save.
- **Commands, map pins, per-character and per-world save data, creature spawns and vegetation.**

## How it stays safe

- No IL transpilers: only prefix and postfix patches on stable game methods.
- Each module checks every game member it needs before patching; if one is missing after a game update, that module
  stays off and says so, and the others still run. `BepInEx/LogOutput.log` lists the module states at start-up; the
  console command `runeskald` shows them in game.
- A failing mod handler is logged with its mod's name and never stops other mods or the game.
- Admin rights are checked on the server against the sender's own connection.

## For mod makers

Depend on it with `[BepInDependency("r4v9n1.runeskald", "0.2.4")]` and reference `Runeskald.dll` with
`<Private>false</Private>`. The plugin GUID `r4v9n1.runeskald` never changes. `Runeskald.xml` next to the DLL gives your
editor the API help, and `Runeskald.pdb` gives line numbers in error traces when `debug_enabled = true` in `doorstop_config.ini`.

Or get it from NuGet with one line in your .csproj (the same DLL and help file as this package):

```xml
<PackageReference Include="R4V9N1.Runeskald" Version="1.1.4" PrivateAssets="all" ExcludeAssets="runtime" />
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
