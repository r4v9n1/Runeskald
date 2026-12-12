# Server-only and crossplay recipe

Some players will join your server without Runeskald: players who did not install your mod, and console players, who
cannot install mods at all. This page says what a mod that runs only on the server can do for them, what it cannot do,
and how to find out which players lack your mod. Every public type in [API.md](API.md) carries a line saying where it
runs, which machines need Runeskald, and whether players without Runeskald stay safe; the lines come from
`docs/runs-where.json`, and packaging refuses a release where a public type has no line.

## Who runs what in Valheim

- **The server** (a dedicated server, or the player who hosts) keeps the world save, the global keys and the list of
  players. Only code on the server sees all of these.
- **The zone owner.** Each zone (64 m square) and each networked object has one owner, usually the player standing
  nearest. The owner runs that zone's creature spawns, AI, drops and station work, not the server.
- **Every machine for itself.** Items, recipes, build pieces, status effects and conversions are tables each machine
  loads into its own game. A machine without your mod has the vanilla tables.

So a mod that runs only on the server can change only what the server itself decides or stores.

## What a server-only mod can change for every player

| What | Runeskald type | Notes |
|---|---|---|
| World-wide saved values | `WorldData`, `ModWorldData` | Stored in the server's save folder; clients never see the files. |
| Server-side state | `SyncedState` with `StoreOptions.Replicate = false` | Kept on the server only; with `Persist` it is saved with the world. |
| Commands answered by the server | `ModCommands` with `CommandTarget.Server` | The command is typed on a client with Runeskald and your mod; the server checks the sender's connection. |
| Messages to everyone | `GameMessages.ToEveryone` | Uses the game's own broadcast, so players without Runeskald see it too. |
| The game's own world-wide state | the game's API (for example global keys) | Vanilla clients read these through the game itself; Runeskald adds nothing here. |

## What a server-only mod cannot change near players without the mod

| What | Runeskald type | Why |
|---|---|---|
| Creature spawns | `Spawns` | The zone owner spawns from its own tables, so a change applies only in zones a modded player owns. |
| Trees, rocks, ore | `Vegetation` | The machine that first generates a zone places its own vegetation. |
| New items, pieces, prefabs | `Items`, `Pieces`, `Prefabs` | A game without the mod does not create objects of an unknown prefab; that player never sees them. |
| Recipes | `Recipes` | Recipes live in each machine's own tables; a vanilla player keeps the vanilla ones. |
| Status effects | `StatusEffects` | A vanilla game does not know the effect, so it cannot show or run it. |
| Smelter, kiln, fermenter output | `Conversions` | The station's owner runs its own conversion list. |

Mods that add content need Runeskald and the mod on the server **and** on every client. Say so with
`[RuneskaldMod(ModRequirement.EveryoneMustHave)]`: the server then refuses players without it, with a reason they can
read, instead of letting them in to a world they cannot see properly.

## Which requirement to declare

| Your mod | Declare | A player without it |
|---|---|---|
| Runs only on the server | `ServerMustHave` | Joins normally. |
| Adds content or must match on both ends | `EveryoneMustHave` | Is refused at join, with the reason. |
| Must be on clients when the server has it | `ClientMustHave` | Is refused at join when the server has the mod. |
| Works alone on either side | `VersionCheckOnly` or `NotChecked` | Joins normally. |

Runeskald itself refuses nobody: it announces itself as version-check only, so only your mod's requirement decides.

## Which of my players lack my mod

On the server, `ModCompat.ClientMods(peer)` lists the mods a connected client announced. It is empty for a client without
Runeskald, and it lists only mods that carry `[RuneskaldMod]`. Treat an empty list as "this player has neither
Runeskald nor your mod" and keep that player to what the first table above allows. Channels (`RuneNet`) to such a player
get no answer: requests end in their `onFail` callback after the time-out, because a game without Runeskald silently skips
the message.

## Crossplay

Console players cannot install mods, so on a crossplay server they are always players without your mod: everything above
applies to them.

Whether BepInEx mods run on a server started with crossplay is disputed and **not tested by Runeskald**:
- [WinterNode's crossplay guide](https://winternode.com/blog/valheim/valheim-crossplay-server-guide) (updated
  2026-12-01) says "Crossplay and BepInEx mods cannot run at the same time".
- [low.ms](https://low.ms/knowledgebase/valheim-client-side-vs-server-side-mods) says enabling crossplay does not stop
  BepInEx loading, and [ServersideQoL](https://thunderstore.io/c/valheim/p/ArgusMagnus/ServersideQoL/) says it is
  "compatible with vanilla/console (e.g. XBox, PS, Switch) clients".

Test your own server before you promise crossplay support: start it with `-crossplay`, check the BepInEx log for your
mod's load line, and join with a player without the mod.

## What has been checked

- Each line in API.md cites the source line it was drawn from (`docs/runs-where.json`, field `source`).
- That a vanilla game silently skips an unknown network message and does not create objects of an unknown prefab was read
  in the game's own code (Valheim 1.0.32: `ZRpc.HandlePackage`, `ZNetScene.CreateObject`).
- Not yet tested in a game with a second player: a vanilla player owning a zone next to a server that edits spawns, and
  any crossplay server.
