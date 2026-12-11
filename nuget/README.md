# Runeskald

Shared library for Valheim BepInEx mods: safe networking, server config sync, version checks, items, UI, hotkeys,
commands, map pins, save data and spawns. Single player, host, client and dedicated server.

This package is for **compiling** a mod against Runeskald. Players install Runeskald itself from
[Thunderstore](https://thunderstore.io/c/valheim/p/R4V9N1/Runeskald/) or Hexium, so your mod must not ship
`Runeskald.dll`. Reference it like this:

```xml
<PackageReference Include="R4V9N1.Runeskald" Version="1.1.4" PrivateAssets="all" ExcludeAssets="runtime" />
```

`ExcludeAssets="runtime"` keeps `Runeskald.dll` out of your build output; `PrivateAssets="all"` keeps it from becoming
a dependency of your own package. Reference BepInEx, Harmony and the game assemblies as you do today.

Then declare the dependency for players:

- in the plugin: `[BepInDependency(RuneskaldPlugin.Guid, "1.0.1")]`;
- in your Thunderstore `manifest.json`: `"R4V9N1-Runeskald-1.0.1"` (or newer) in `dependencies`.

Guide, API reference and source: https://github.com/r4v9n1/Runeskald (MIT license).
