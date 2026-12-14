using System;
using BepInEx;
using Runeskald.Core;

// File version only: AssemblyVersion stays 0.0.0.0 so mods built against any Runeskald bind the same way.
[assembly: System.Reflection.AssemblyFileVersion(Runeskald.RuneskaldPlugin.PluginVersion)]
[assembly: System.Reflection.AssemblyInformationalVersion(Runeskald.RuneskaldPlugin.PluginVersion)]

namespace Runeskald
{
    /// <summary>
    /// Runeskald: a shared library for Valheim mods. Mods depend on it with
    /// [BepInDependency(Runeskald.RuneskaldPlugin.Guid)] and use its modules: Session, Net, Compat, Sync, Shared, State, Content (items, pieces,
    /// recipes, custom skills), Assets, Localization, UI, Input, Commands, Map, Data and Worldgen. Works the same on single player,
    /// a host, a client and a dedicated server.
    /// Public API is semver: anything public stays source and binary compatible within a major version.
    /// </summary>
    [BepInPlugin(Guid, Name, Version)]
    public sealed class RuneskaldPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "r4v9n1.runeskald";
        public const string Guid = PluginGuid;
        public const string Name = "Runeskald";
        public const string PluginVersion = "1.6.0";
        public const string Version = PluginVersion;
        /// <summary>Runeskald's package id (the same on Hexium/Thunderstore), used for its download link when a join is refused.</summary>
        public const string ThunderstorePackage = "R4V9N1-Runeskald";

        internal static RuneskaldPlugin Instance { get; private set; }

        private void Awake()
        {
            Instance = this;
            Log.Init(Logger);
            // Fixed start order; each module checks its own game hooks and switches itself off cleanly if the game changed.
            Try("Session", Session.Init);
            Try("Net", Net.RuneNet.Init);
            Try("Compat", Compat.ModCompat.Init);
            Try("ServerCards", Net.ServerCards.Init);
            Try("Sync", Sync.ConfigSync.InitModule);
            Try("Shared", Shared.SharedObjects.Init);
            Try("State", State.SyncedState.Init);
            Try("Content", Content.ContentModule.Init);
            Try("Skills", Content.CustomSkills.Init);
            Try("Localization", Localization.Translations.Init);
            Try("UI", UI.GameUI.Init);
            Try("MainMenu", UI.MainMenu.Init);
            Try("KeyHints", UI.ModKeyHints.Init);
            Try("Messages", UI.GameMessages.Init);
            Try("Input", Input.Hotkeys.Init);
            Try("Commands", Commands.ModCommands.Init);
            Try("Map", Map.MapPins.Init);
            Try("PlayerData", Data.PlayerData.Init);
            Try("WorldData", Data.WorldData.Init);
            Try("Spawns", Worldgen.Spawns.Init);
            Try("Vegetation", Worldgen.Vegetation.Init);
            Try("Diagnostics", Diagnostics.Init);
            Try("Admin", Admin.AdminQueries.Init);
            Try("AdminPanel", UI.AdminPanel.Init);
            Log.Info(Patches.Report());
        }

        private static void Try(string module, Action init)
        {
            try { init(); }
            catch (Exception e) { Log.Error("Module " + module + " failed to start: " + e); }
        }

        private void Update()
        {
            Net.RuneNet.Tick();
            Net.ServerCards.Tick();
            Sync.ConfigSync.Tick();
            Shared.SharedObjects.Tick();
            State.SyncedState.Tick();
            Input.Hotkeys.Tick();
            UI.GameMessages.Tick();
            Localization.Translations.Tick();
        }
    }
}
