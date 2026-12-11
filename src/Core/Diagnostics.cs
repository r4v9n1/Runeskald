using System;
using System.Collections.Generic;
using Runeskald.Commands;
using Runeskald.Pure;

namespace Runeskald.Core
{
    /// <summary>The "runeskald" console command: version, session, modules and what each mod registered.</summary>
    internal static class Diagnostics
    {
        internal static void Init()
        {
            ModCommands.Add(new CommandDef
            {
                Name = "runeskald",
                Description = "Runeskald status: session, modules and registered content; \"runeskald report [local]\" writes the support report",
                Run = Run,
                Options = () => new List<string> { "modules", "mods", "state", "report" },
            });
        }

        private static void Run(CommandContext c)
        {
            string what = c.Arg(0);
            if (what == "report")
            {
                bool local = c.Arg(1) == "local";
                RuneskaldReport.Create(!local, c.Reply, (text, message) => c.Reply(message));
                return;
            }
            c.Reply("Runeskald " + RuneskaldPlugin.Version + " - session: " + Session.Kind + (Session.IsActive ? "" : " (not in a game)")
                + ", admin: " + (Session.LocalIsAdmin ? "yes" : "no"));
            if (what == "" || what == "modules")
                foreach (var line in Patches.Report().Split('\n')) c.Reply(line.TrimEnd());
            if (what == "" || what == "mods")
            {
                c.Reply("Local mods announced: " + Compat.ModCompat.LocalMods.Count);
                foreach (var m in Compat.ModCompat.LocalMods) c.Reply("  " + m.Guid + " " + m.Version);
                if (Session.IsClient)
                    c.Reply("Server has Runeskald: " + Compat.ModCompat.ServerHas(RuneskaldPlugin.Guid));
                c.Reply("Synced mod configs: " + Sync.ConfigSync.Count + ", hotkeys: " + Input.Hotkeys.Count
                    + ", commands: " + ModCommands.Count + ", custom skills: " + Content.CustomSkills.Count);
            }
            if (what == "" || what == "state")
                foreach (var line in State.SyncedState.Describe()) c.Reply(line);
        }
    }
}
