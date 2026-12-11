# RuneskaldModTemplate

Made from the Runeskald mod template (`dotnet new runeskald-mod`).

- Build: `dotnet build -c Release`. The DLL is in `bin\Release\net472`. Set the environment variable `VALHEIM_INSTALL`
  to your Valheim folder once, or add `-p:ValheimDir="your Valheim folder"`; see the comments at the top of the .csproj
  for mod manager profiles.
- Try it: copy the DLL into `BepInEx\plugins\RuneskaldModTemplate` (game closed), start Valheim, spawn: the greeting shows.
  In the F5 console, the command `runeskaldmodtemplate_greeting` answers there with the server's greeting (it runs on
  the server, so its reply goes to the console of whoever typed it).
- Release: put the DLL in `plugins\` of a zip with `thunderstore\manifest.json`, `README.md`, `CHANGELOG.md` and a
  256x256 `icon.png`. Raise `Version` and `version_number` and add a changelog entry for every release.
- Learn more: the Runeskald README's Getting started and `docs\API.md`.
