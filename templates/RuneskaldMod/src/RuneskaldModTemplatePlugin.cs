using BepInEx;
using BepInEx.Configuration;
using Runeskald;
using Runeskald.Commands;
using Runeskald.Compat;
using Runeskald.Pure;
using Runeskald.Sync;
using Runeskald.UI;

namespace RuneskaldModTemplate
{
    [BepInPlugin(Guid, Name, Version)]
    [BepInDependency(RuneskaldPlugin.Guid, "1.0.1")]
    // Server and every client must run this mod with the same major and minor version; others are refused with the reason.
    [RuneskaldMod(ModRequirement.EveryoneMustHave, VersionMatch.Minor)]
    public class RuneskaldModTemplatePlugin : BaseUnityPlugin
    {
        public const string Guid = "yourname.RuneskaldModTemplate";
        public const string Name = "RuneskaldModTemplate";
        public const string Version = "0.1.0";

        private ConfigEntry<string> greeting;

        private void Awake()
        {
            greeting = Config.Bind("General", "Greeting", "Welcome to the world", "Shown when you spawn. The server's value is used.");
            ModConfig sync = ConfigSync.For(this);
            sync.Add(greeting);

            Session.LocalPlayerSpawned += () => sync.WhenReady(() => GameMessages.Center(greeting.Value));

            ModCommands.Add(new CommandDef
            {
                Name = Name.ToLowerInvariant() + "_greeting",
                Description = "Shows this server's greeting",
                Access = CommandAccess.Anyone,
                Target = CommandTarget.Server,
                Run = c => c.Reply(greeting.Value),
            });

            Logger.LogInfo(Name + " " + Version + " loaded");
        }
    }
}
