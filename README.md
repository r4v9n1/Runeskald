# Runeskald

A shared library for Valheim mods. It covers what mods use Jötunn for, and adds what Jötunn lacks: safe networking,
version checks with clear reasons, real admin checks, and a UI kit that copies the game's own controls.

It works the same way on **single player**, on a **host** (a player who opens their world to others), on a **client**
and on a **dedicated server**. On single player and a host the local game is the server: channel messages, requests,
server commands, config values and "ready" events all reach the local player without any network connection.

## Design rules

- **No IL transpilers.** Only prefix and postfix patches on stable game methods. A game update can break a module, but it cannot break the game's code.
- **All or nothing per module.** Each module checks every game member it needs before it patches anything. If one is missing, that module stays off, it says so, and the other modules still run. At start-up, `BepInEx/LogOutput.log` shows one table of module states; the console command `runeskald` shows it in game.
- **Every mod event is caught.** A failing subscriber is logged with its mod's name. It never stops other mods or the game.
- **Limits before memory.** Network sizes, counts and compressed lengths are checked before anything is allocated.
- **The server decides.** Admin rights are checked on the server against the sender's own connection, never a flag the client sends.

## Modules

| Module | What it gives a mod |
|---|---|
| `Runeskald.Session` | `Session.Kind` (None, SinglePlayer, Host, Client, DedicatedServer), `IsServer`, `HasLocalPlayer`, `LocalIsAdmin`, `IsHeadless`, and the events `Started`, `LocalPlayerSpawned`, `Ended`. |
| `Runeskald.Net` | Named channels over one game RPC. Messages of any size up to 16 MiB are split into 48 KiB fragments and compressed when that is smaller. Requests with replies and time-outs (`Request`, `RequestFromServer`), `SendToServer`, `Broadcast`, admin-only channels and direction checks. Inbound data is rate limited per connection (4 MiB/s, 24 MiB burst); unfinished messages are capped at 32 MiB and 30 s per connection. The sender is the connection itself, never a peer id the sender claims. On single player and a host, `RuneNet.LocalPeer` stands for the local player and its messages are delivered on the next frame, through the same checks. On a client, `Session.Started` comes before the connection to the server: send from `ModCompat.ServerModsKnown` on (an earlier send is dropped and logged once per channel). |
| `Runeskald.Net.ServerCards` | What a server tells players before they join: the owner's message, texts, colour and emblem (`[ServerCard]` in the server's cfg), day, defeated bosses, lines of mods (`SetLine`), and whether the player's mods fit. `Request(server, answer => ...)` in the start menu gives the server's own answer or the card of the last visit; `Verdict` and `Problems` are the join check. Runeskald draws nothing. Reading without joining needs a dedicated Steam server on the public list whose owner set `Show = Everyone`. |
| `Runeskald.Compat` | `[RuneskaldMod(requirement, versionRule)]` on a plugin class. Server and client compare mod lists (and the Valheim version) when a player joins, before the password question when both have Runeskald 1.3.0; a refused player sees the reasons on the connect-error screen and a Copy list button that copies them all, grouped, with Hexium and Thunderstore download links, Hexium first (`ThunderstorePackage = "Namespace-Name"` on the attribute, else read from the mod manager's install folder). Content registered through Runeskald is compared per mod at join; the server's `[Join] ContentMismatch` in r4v9n1.runeskald.cfg is Warn (default: join, show the differences) or Refuse. `ModCompat.ServerHas(guid)`, `ClientHas(peer, guid)`, `ClientMods(peer)`, `ServerMods`, and the `ServerModsKnown` event, which fires in every kind of session. |
| `Runeskald.Shared` | Safe changes to shared world objects (chests, fireplaces, signs, anything with a `ZNetView`) in every kind of session. `SharedObjects.RequestOwnership(view, onGranted, onRefused)` asks the object's current owner for it, the way the game hands over a chest when it is opened; change the object only in `onGranted` or while `IsMine(view)`, never with `ClaimOwnership`, so items are never lost or duplicated. Open chests and chests the player may not open stay with their owner; `AddGuard` adds your own owner-side check, `Hold` keeps an object during a change, `SendToOwner` / `RegisterOwnerMessage` send a request to whoever owns an object; owner messages follow an object to its new owner during a hand-over. `RequestOwnershipAll` asks for many objects and answers once. `OwnershipSet` asks in the background for the objects an activity wants (chests around a builder): it never claims, keeps an object for up to 10 s after the mod used it (while one player keeps using a chest, another waits), asks for a lost object again only while it is needed, and skips owners that do not answer. An owner without Runeskald answers `NoAnswer` after the time-out; the server needs no Runeskald for it. On a dedicated server, objects near the world centre (spawn) are owned by the server itself, so mods that ask for them need Runeskald on the server. |
| `Runeskald.Sync` | Server-to-client config sync for BepInEx entries (`ConfigSync.For(this).Add(entry)`). Server values are applied all-or-nothing and never written to the client's file; the client's own values come back when it leaves. Admin edits are checked against the server's admin list. `ModConfig.Ready` / `IsReady` / `WhenReady(action)` tell a mod when the values to use are final (at once on single player and a host; on a client when the server's values arrived, or at once when the server has no Runeskald; `WhenReady` called in `Awake` waits for the next session). `AddValue<T>(name, default)` syncs values that are not config entries. `ConfigSync.RequestEdit(configId, section, key, value, onAnswer)` asks the server to change a ServerEnforced entry and gets exactly one answer with the value in force; `EditAnswered` fires for every answer (also for ConfigurationManager changes); `ConfigSync.Configs` and `ModConfig.Entries` list what is synced. |
| `Runeskald.Admin` | `AdminQueries.RequestOverview` (the server's versions, every player with mods, admin flag and ping), `RequestConfigView` (every synced config on the server with values, ranges and options) and `RequestServerReport`; `CanQueryServer` / `WhyNot`. Admin only, checked by the server on the connection; needs the server's Runeskald 1.1.0 or newer. Works the same in single player and on a host. |
| `Runeskald.State` | `SyncedState.For(this).Value<T>(key, default)` and a key/value store the server owns. Clients get a full copy on join and only changes after that; `Changed` fires on every peer. Players change values with `Request`, checked on the server by `ClientWrites` (None, AdminOnly, Anyone) and your `Validator`. `Persist` keeps values in the world save; `SchemaVersion` + `Migrate` upgrade them. `Replicate = false` keeps a store on the server. Use it for world-wide state, not for per-object state (that belongs in the object's ZDO). A client on a server without it gets `Ready` at once with its defaults and `IsLive` false. |
| `Runeskald.Content` | `Prefabs.Find` / `Clone` / `Register`; `Items`, `Pieces`, `Recipes` (add, disable, edit), `StatusEffects`, `Conversions` (fermenter, smelter-type, cooking). Name clashes are refused and both owners are logged. `ContentModule.VanillaReady` fires once, when game prefabs can be cloned. |
| `Runeskald.Content.CustomSkills` | `CustomSkills.Add(new SkillDefinition { Identifier, Name, Description, Icon, IncreaseStep })`. Skills are kept in the save (the game normally drops unknown skills), named in the skills list, and work with `raiseskill` / `resetskill`. The id formula is the same one Jötunn and SkillManager use, so a mod keeping its identifier keeps players' levels. |
| `Runeskald.Assets` | Asset bundles from a file next to the DLL or embedded in it, shared between mods. Textures, sprites, text, and the game's own soft-referenced assets by name (`ModAssets.LoadVanilla<T>("name")`). `GameAssets` puts the game's own meshes, materials, shaders, icons, sounds and effects into your bundle: name an asset or child object `rs~SwordIron`, `rs~SwordIron~attach` (a child) or `rs~SwordIron#1` (second material or icon) in Unity, call `GameAssets.FillBundle(bundle)` after loading it, and only those stand-ins are replaced. `GameAssets.IncludeAll()` in `Awake` also reaches assets the game has not loaded. `GameAssets.Find<Mesh>("SwordIron/attach")` does the same from code, and `runeskald assets SwordIron` in the console lists the names to use. `ModelCheck.Check(prefab)` or `CheckBundle(bundle)` lists what is wrong with your own models before you register them: materials that will draw pink (the shader is in a bundle that is not loaded, or cannot run on the player's graphics card) and build pieces or items without a `ZNetView`. It only reads and logs nothing; an empty list means no problem found. |
| `Runeskald.Localization` | `Translations.Add(...)` and `LoadModFiles()` read JSON, YAML, CSV and TSV from `Translations/` next to the DLL, and embedded copies; no extra DLL is needed and a broken line costs only that line. `AddLanguage(...)` adds a language the game does not have, with the game's own texts filled in from a base language. English is the fallback. Words added late apply at once. Two mods with the same word are named in the log, and `Remove()` brings the earlier text back. Players correct any text in `BepInEx/config/Runeskald/Translations`; `runeskald translations reload` reads it again in the game. |
| `Runeskald.UI` | The game's fonts and sprites by name. Windows, panels, text, buttons and item slots copied from the inventory screen. Windows can be dragged and can block player input. `CreateScrollList`, `CreateToggle`, `CreateInputField`, and `CloseOnEscape` (Escape closes the topmost mod window instead of opening the game menu). `CreateSlider`, `CreateDropdown`, `CreateKeyField` and `CreateGamepadField` (the player presses the new key, the config entry is written). Windows and controls work in the start menu and in a world; build them in `GameUI.ControlsReady`. `MainMenu.AddButton(text, onClick, place)` adds an entry to the start menu. `ModKeyHints.ForItem("SwordIron", HintLine.For("Smash", hotkey))`, `ForPiece` and `When(condition, ...)` show a mod's keys in the game's key hints and follow the player's bindings. The admin panel (`AdminPanel`, Ctrl+F7): Mods, Players, Config and Report tabs, and `AdminPanel.AddTab(title, build)` for a mod's own tab. `GameMessages.Center`, `TopLeft`, `ToEveryone`, `Chat`, `Console`. |
| `Runeskald.Input` | `Hotkeys.Add(configEntry, action, options)` for BepInEx `KeyboardShortcut` entries, read through the game's input layer, with an optional gamepad button, fixed or from a config entry (`HotkeyOptions.Gamepad`, a `ConfigEntry<GamepadChord>` written as `JoyLBumper + JoyButtonY`). `ExactModifiers` ignores the key when Ctrl, Shift or Alt is held beyond the binding. `Hotkeys.SharedKeys()` and `runeskald keys` in the console list keys that two mods, or a mod and the game, react to. Ignored while the player types (chat, console, signs, map pins, build search, text fields of mod windows) or has a window open. `InputState.IsTyping`, `IsMenuOpen`, `IsBlocked`. |
| `Runeskald.Commands` | `ModCommands.Add(new CommandDef { Name, Description, Access, Target, Run })` for console (F5) commands with tab completion and quoted arguments. `Target = Server` runs the command on the server: a client forwards it and prints the replies; the server checks `AdminOnly` against the connection. A name the game already uses is refused (when added in `Awake`, the check runs once the game has filled its command table, and the refusal is logged). Built in: `runeskald` (status) and `runeskald report [local]` (the support report). |
| `Runeskald.Map` | `MapPins.MapReady`, then `MapPins.Add(position, name, sprite)` (inside the `MapReady` handler or later) for pins with your own icon, and `Remove`. |
| `Runeskald.Data` | `PlayerData.For(modId)`: per-character values saved in the character file by the game itself. `WorldData.For(modId)`: per-world values kept by the server and written when the game saves the world (in the game's local save folder, by world id; not part of the game's cloud save). The handle can be taken in `Awake` and kept; it always uses the loaded world. Events `Loaded` / `Saving`. `ItemValues.For(modId, item)`: per-mod values on one item (an enchant level, a gem), kept in the game's own item data, so they go with the item through chests, the ground, relogs and other players with no patch; limits 64 B key, 1 KiB value, 2 KiB per mod per item; for items that do not stack (a merged stack loses them, and a write on a stackable item logs one warning). |
| `Runeskald.Services` | Typed APIs between mods without a hard DLL reference: `ModServices.Provide("my.guid/level", func, "1.2.0")` in one mod, `ModServices.WhenAvailable<T>(id, "1.0.0", callback)` or `TryGet` in another (any load order). One provider per id, the id starts with the provider's plugin GUID, a version minimum and a type check; a mismatch is refused, never cast, and `WhyMissing` gives the reason in one line. Local to one game process. |
| `Runeskald.Worldgen` | `Spawns.Add(SpawnData)` / `Spawns.Edit(...)` for creature spawns; `Vegetation.Add(ZoneVegetation)` (both refuse an entry without a prefab and return false) / `Edit(...)` for trees, rocks and plants in newly generated zones. Locations are not covered yet. |

### Support report

`runeskald report` in the F5 console (or Write report in the panel's Report tab) writes
`BepInEx/Runeskald/reports/runeskald-report-<date>-<time>.txt` and copies it to the clipboard. It holds the Runeskald and
game versions, the session kind, every mod, the patch modules, each synced config entry (text values only as length and
fingerprint), network and ownership counters, the last 50 Runeskald warnings, and sections mods add with
`RuneskaldReport.AddSection(name, provider)`. An admin on a server with Runeskald 1.1.0 or newer also gets the server's
part; `runeskald report local` skips it. Player and world names, platform ids, IP addresses, paths and the OS user name
are removed before the text is written. The newest 10 reports are kept ("Report / Keep files").

## Getting started

Four steps from an empty BepInEx plugin to a mod with synced settings and a console command. Every type and member
named here is listed, with its help text, in the [API reference](docs/API.md).

### Start from the template

`templates/RuneskaldMod` is a `dotnet new` template that makes all of the steps below for you: a project with the
references, the plugin with `[RuneskaldMod]`, a synced setting and a console command, and the mod package files.

```powershell
dotnet new install path\to\Runeskald\templates\RuneskaldMod
dotnet new runeskald-mod -n MyMod
dotnet build MyMod -c Release
```

The project finds Valheim, BepInEx and Runeskald in the folder named by the environment variable `VALHEIM_INSTALL`
(set it once to your Valheim folder), or build with `-p:ValheimDir="your Valheim folder"` (the top of the .csproj explains mod manager profiles). `examples/RuneskaldExample`
is one small mod that uses each main module (settings, translations, skills, an item with a recipe, player and world
data, a request to the server, a hotkey, a window, map pins and commands), each block commented with the module it shows.

### 1. Add the dependency

From NuGet (one line in your .csproj; the package holds the same DLL and help file as the release):

```xml
<PackageReference Include="R4V9N1.Runeskald" Version="1.6.0" PrivateAssets="all" ExcludeAssets="runtime" />
```

`ExcludeAssets="runtime"` keeps `Runeskald.dll` out of your output. Or by hand: get `Runeskald.dll` and `Runeskald.xml` from the release zip (`plugins/Runeskald/`) or from a mod manager's profile, and
reference the DLL without copying it into your output (players install Runeskald once, as its own package). Keep
`Runeskald.xml` next to the DLL: your editor then shows Runeskald's help text.

```xml
<Reference Include="Runeskald">
  <HintPath>path\to\Runeskald.dll</HintPath>
  <Private>false</Private>
</Reference>
```

Declare the dependency in two places, with the lowest Runeskald version your mod needs:

- in the plugin: `[BepInDependency(RuneskaldPlugin.Guid, "1.0.1")]`, so BepInEx loads Runeskald first;
- in the package `manifest.json` (Hexium/Thunderstore): `"R4V9N1-Runeskald-1.0.1"` in `dependencies`, so mod managers install it.

Any newer 1.x Runeskald works with a mod built against 1.0.1: the release gate refuses a Runeskald that removes or
changes public API without a new major version.

### 2. A first plugin

```csharp
using BepInEx;
using Runeskald;
using Runeskald.Compat;
using Runeskald.Pure;
using Runeskald.UI;

[BepInPlugin("me.hello", "Hello", "1.0.0")]
[BepInDependency(RuneskaldPlugin.Guid, "1.0.1")]
[RuneskaldMod(ModRequirement.EveryoneMustHave, VersionMatch.Minor)]
public class HelloMod : BaseUnityPlugin
{
    private void Awake()
    {
        Session.LocalPlayerSpawned += () => GameMessages.Center("Hello from my first Runeskald mod");
    }
}
```

`[RuneskaldMod]` makes the server and each joining client compare this mod: with `EveryoneMustHave` and
`VersionMatch.Minor`, a player without the mod, or with another major or minor version, is refused with a plain reason on
the connect screen. Use `ClientMustHave`, `ServerMustHave`, `VersionCheckOnly` or `NotChecked` for other kinds of mods.

### 3. Settings the server decides

```csharp
using Runeskald.Sync;

var speed = Config.Bind("General", "Speed", 1.0f, "Speed factor");
var sync = ConfigSync.For(this);
sync.Add(speed);                     // SyncMode.ServerEnforced: the server's value wins in its sessions
sync.Ready += () => Logger.LogInfo("Speed for this session: " + speed.Value);
```

On a client, the server's values replace the local ones for the session only; the player's own file is never changed.
`Ready` (or `WhenReady(action)`) runs once the values are final for the session, so read synced settings there, not in
`Awake`. With `SyncMode.ServerEnforced` (the default) an admin can also change the value from their client and the server
saves it; with `SyncMode.ServerOnly` only the server's own config file changes it.

### 4. A console command

```csharp
using Runeskald.Commands;
using Runeskald.Pure;

ModCommands.Add(new CommandDef
{
    Name = "hello_speed",
    Description = "Sets the speed on the server: hello_speed <factor>",
    Access = CommandAccess.AdminOnly,
    Target = CommandTarget.Server,
    Run = c => c.Reply("Speed set to " + c.ArgFloat(0, 1f)),
});
```

`Target = CommandTarget.Server` runs the command on the server even when a client types it in the F5 console; admin
rights are checked on the server against the sender's own connection. `c.Arg`, `c.ArgInt` and `c.ArgFloat` read the
arguments (quoted text counts as one), `c.Reply` answers in the sender's console.

### 5. State the server decides

```csharp
using Runeskald.State;

var board = SyncedState.For(this, new StoreOptions { ClientWrites = StateWriteAccess.Anyone, Persist = true, MaxEntries = 64 });
var round = board.Value<int>("round", 0);
board.Changed += c => Logger.LogInfo(c.Key + ": " + c.OldValue + " -> " + c.NewValue);
board.WhenReady(() => Logger.LogInfo("Round " + round.Value + ", live: " + board.IsLive));

// Any player: ask the server; done runs once with the result and the server's reason.
board.Request("note", "Meet at the portal", (result, reason) => Logger.LogInfo(result + " " + reason));
// Server code: set directly.
if (round.Set(round.Value + 1) == StateResult.NotServer) Logger.LogInfo("Only the server sets values");
```

The server owns the values: a joining client gets a full copy, then only the changes. `Set`, `Remove` and
`CompareAndSet` work on the server only; players use `Request`, `RequestRemove` or `RequestCompareAndSet`, and the server
checks `ClientWrites` and your `Validator` before it applies them. `done` gets `Failed` only when no answer came within
30 seconds or the connection closed; the outcome is then unknown (the change may have been applied). Values must be valid
text: keys up to 256 bytes, values up to 64 KiB, 16384 entries and 4 MiB per store, 16 MiB over all stores of a server.

How it differs from `ModConfig.AddValue`: `AddValue` syncs a fixed set of named settings from the server's config file
and an admin edits them; a store holds any number of keys that change while the game runs, players ask for changes
through your own rules, and with `Persist` the values live in the world save, not in a config file.

### Next

The modules table above lists what else Runeskald gives a mod; `examples/RuneskaldExample` uses each of them, and the example below several at once. For every type
and member see [docs/API.md](docs/API.md), generated from the code of each release. Each type there says where it runs and
whether players without Runeskald stay safe; for mods that run only on the server, or crossplay, see
[docs/SERVER-ONLY.md](docs/SERVER-ONLY.md).

## Using it from a mod

```csharp
[BepInPlugin("me.mymod", "MyMod", "1.0.0")]
[BepInDependency(RuneskaldPlugin.Guid, "1.0.1")]
[RuneskaldMod(ModRequirement.EveryoneMustHave, VersionMatch.Minor)]
public class MyMod : BaseUnityPlugin
{
    private void Awake()
    {
        var speed = Config.Bind("General", "Speed", 1.0f, "Speed factor");
        var sync = ConfigSync.For(this);
        sync.Add(speed);
        sync.Ready += () => Logger.LogInfo("Speed for this session: " + speed.Value);

        var key = Config.Bind("Keys", "Open", new KeyboardShortcut(KeyCode.F7), "Opens the window");
        Hotkeys.Add(key, () => GameMessages.Center("Hello"));

        ModCommands.Add(new CommandDef
        {
            Name = "mymod_reset", Description = "Resets MyMod on the server",
            Access = CommandAccess.AdminOnly, Target = CommandTarget.Server,
            Run = c => c.Reply("Reset done"),
        });

        CustomSkills.Add(new SkillDefinition { Identifier = "me.mymod.Brewing", Name = "Brewing" });

        Translations.LoadModFiles();
        ContentModule.VanillaReady += () =>
        {
            var mead = Prefabs.Clone("MeadTasty", "MyMead");
            Items.Add(mead, new RecipeDef { CraftingStation = "piece_cauldron",
                Requirements = { new RequirementDef("Honey", 2), new RequirementDef("Raspberry", 4) } });
        };
    }
}
```

Reference `Runeskald.dll` with `<Private>false</Private>`. `Runeskald.xml` next to it gives your editor the API help.
The plugin GUID `r4v9n1.runeskald` is the library's permanent id: mods depend on it by that name, so it never changes.

## Building

Needs: Windows, the .NET SDK, the .NET Framework 4.7.2 Developer Pack, PowerShell, and your own Valheim install with
BepInExPack_Valheim (game and BepInEx files are not in this repository). The build needs the game's `valheim_Data\Managed` folder and the `BepInEx\core` folder of BepInExPack_Valheim. Give
them as parameters or as the environment variables `RUNESKALD_MANAGED_DIR` and `RUNESKALD_BEPINEX_DIR`:

```powershell
.\build.ps1 -ManagedDir "<game>\valheim_Data\Managed" -BepInExDir "<BepInExPack>\BepInEx\core" -OutDir "<build folder>"
pwsh .\tools\check-game-members.ps1 -ManagedDir "<game>\valheim_Data\Managed" -RuneskaldDll "<build folder>\dist\Runeskald.dll"
```

`build.ps1` runs the game-free tests first, then builds the DLL, then the Runeskald Preloader from `preloader\` (its own
tests too) into `<build folder>\preloader\dist`; output defaults to `%LOCALAPPDATA%\Runeskald-build`. The preloader's
version (`preloader\src\Shared\Shared.cs`) must equal the version in `thunderstore\manifest.json`, or the build stops.
Run `check-game-members.ps1` after every Valheim update: it checks that every patched or reflected game member exists,
and that Runeskald's hash formula (skill ids) matches the game's. Use PowerShell 7: some game types (Player) cannot be
loaded by .NET Framework, and the script then checks them in the assembly's metadata tables by name and argument count.
`-SkipTests` builds without the unit tests. To try a build, copy `Runeskald.dll` (with its .xml and .pdb) to
`BepInEx\plugins\Runeskald\`. Release packaging (the Hexium/Thunderstore zip, privacy and API gates) is done by a separate
private script and is not part of this repository.

## Releasing to NuGet

The package is made from the finished release, not built again: `dotnet pack nuget/pack.csproj -p:Version=1.6.0
-p:LibDir="folder with Runeskald.dll, .xml and .pdb" -o out`. Attach `R4V9N1.Runeskald.<version>.nupkg` to a GitHub
release tagged `v<version>`; `.github/workflows/nuget-publish.yml` then pushes it to nuget.org with Trusted Publishing
(a one-hour key per run, no stored API key). One-time setup: a Trusted Publishing policy on nuget.org for owner
`r4v9n1`, repository `Runeskald`, workflow file `nuget-publish.yml`, and the repository secret `NUGET_USER` set to the
nuget.org profile name.

## License

MIT (see `LICENSE`). Copyright (c) 2026 R4V9N1.

## Status

1.1.0 adds Runeskald.Shared, server-confirmed joining, the admin panel and report, and SyncedState: offline checks pass
(208 unit tests, API guard against 1.0.2, no break), and it was played in single player with InventoryLink 1.2.1,
CheckMyStuff 1.1.1, LightMyFire 1.2.1 and BrennivinProtection 1.0.18 before release. 1.1.1 fixes the game log font
warnings of GameUI texts. 1.1.2 makes the admin panel compact and gives Hexium links first in the join Copy list;
its look is not yet checked in game. 1.1.3 removes small per-frame costs (hotkeys, network pacing) and a content
re-entry loop. 1.1.4 is a documentation update (MIT license, source on GitHub, NuGet package); its code is the same
as 1.1.3. 1.2.2 adds `ModelCheck` for mod makers' own models; its rules flagged none of the game's 4645 prefabs and
caught every broken test model in a test run. 1.0.1 was the first stable release.
