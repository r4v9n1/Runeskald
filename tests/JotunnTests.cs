using System;
using System.Collections.Generic;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    internal static partial class Program
    {
        private static JotunnModFacts JMod(string guid, string version, int? level = 2, int? strict = 2)
        {
            return new JotunnModFacts { Guid = guid, Name = guid.StartsWith("x.") ? guid.Substring(2) : guid.Split('.')[0], Version = SemVer.Parse(version), Level = level, Strictness = strict };
        }

        private static void JotunnHelloEntriesUnchecked()
        {
            var listed = new List<string> { "r4v9n1.runeskald", "both.mod" };
            var entries = JotunnRules.HelloEntries(SemVer.Parse("2.30.3"),
                new[] { JMod("a.mod", "1.0.0"), JMod("both.mod", "2.0.0"), JMod("a.mod", "1.0.0"), null }, listed);
            Check(entries.Count == 2, "Jotunn plus one mod (the Runeskald mod and the duplicate are skipped): " + entries.Count);
            Check(entries[0].Guid == JotunnRules.JotunnGuid && entries[0].Version.Equals(SemVer.Parse("2.30.3")), "Jotunn itself first, with its version");
            Check(entries[1].Guid == "a.mod", "the Jotunn mod");
            foreach (var e in entries)
                Check(e.Requirement == ModRequirement.NotChecked && e.Match == VersionMatch.Any, e.Guid + " is NotChecked/Any");
            Check(JotunnRules.HelloEntries(null, new[] { JMod("a.mod", "1.0.0") }, null).Count == 1, "no Jotunn version: only the mods");
        }

        private static void JotunnEntriesNeverRefuse()
        {
            // The server has Jotunn and two Jotunn mods; the client has Jotunn, one of them in another version, and a third one.
            var server = new List<ModInfo> { new ModInfo("r4v9n1.runeskald", "Runeskald", SemVer.Parse("1.2.0"), ModRequirement.VersionCheckOnly, VersionMatch.Major) };
            server.AddRange(JotunnRules.HelloEntries(SemVer.Parse("2.30.3"), new[] { JMod("a.mod", "1.0.0"), JMod("b.mod", "1.0.0") }, null));
            var client = new List<ModInfo> { new ModInfo("r4v9n1.runeskald", "Runeskald", SemVer.Parse("1.2.0"), ModRequirement.VersionCheckOnly, VersionMatch.Major) };
            client.AddRange(JotunnRules.HelloEntries(SemVer.Parse("2.29.0"), new[] { JMod("a.mod", "2.0.0"), JMod("c.mod", "1.0.0") }, null));
            Check(Compatibility.Evaluate(server, client).Count == 0, "Runeskald refuses nobody for Jotunn mods (server side view)");
            Check(Compatibility.Evaluate(client, server).Count == 0, "and nobody the other way round");
        }

        private static void JotunnServerAnswer()
        {
            Check(JotunnRules.ServerAnswer(true, true, null) == JotunnRules.Present, "in the server hello: present");
            Check(JotunnRules.ServerAnswer(true, false, true) == JotunnRules.Present, "not in the hello but Jotunn has it: present");
            Check(JotunnRules.ServerAnswer(true, false, false) == JotunnRules.Absent, "neither: absent");
            Check(JotunnRules.ServerAnswer(true, false, null) == JotunnRules.Absent, "no Jotunn here, not in hello: absent (as before)");
            Check(JotunnRules.ServerAnswer(false, false, null) == JotunnRules.Unknown, "server mods not known, no Jotunn: unknown (as before)");
            Check(JotunnRules.ServerAnswer(false, false, true) == JotunnRules.Present, "server mods not known yet but Jotunn already has the server's list: present");
            Check(JotunnRules.ServerAnswer(false, false, false) == JotunnRules.Unknown, "not known and Jotunn says no: still unknown");
        }

        private static void JotunnNamesAndReport()
        {
            string[] levels = { "NoNeedForSync", "OnlySyncWhenInstalled", "EveryoneMustHaveMod", "ClientMustHaveMod", "ServerMustHaveMod", "VersionCheckOnly", "NotEnforced" };
            for (int i = 0; i < levels.Length; i++) Check(JotunnRules.LevelName(i) == levels[i], "level " + i + " = " + levels[i]);
            Check(JotunnRules.LevelName(null) == "no NetworkCompatibility attribute", "no attribute");
            Check(JotunnRules.LevelName(9) == "level 9", "an unknown future level keeps its number");
            string[] strict = { "None", "Major", "Minor", "Patch" };
            for (int i = 0; i < strict.Length; i++) Check(JotunnRules.StrictnessName(i) == strict[i], "strictness " + i + " = " + strict[i]);
            Check(JotunnRules.ReportLine(JMod("x.probe", "1.2.3", 2, 2)) == "x.probe probe 1.2.3, Jotunn rule: EveryoneMustHaveMod, versions Minor", "report line with rule");
            Check(JotunnRules.ReportLine(JMod("x.plain", "1.0.0", null, null)) == "x.plain plain 1.0.0, Jotunn rule: no NetworkCompatibility attribute", "report line without attribute");
        }

        private static void JotunnServerDifferences()
        {
            var local = new[] { JMod("a.mod", "1.0.0"), JMod("b.mod", "1.0.0", 5, 1), JMod("c.mod", "1.0.0") };
            var oldServer = new List<ModInfo> { new ModInfo("a.mod", "a", SemVer.Parse("1.0.0"), ModRequirement.EveryoneMustHave, VersionMatch.Exact) };
            Check(JotunnRules.ServerDifferences(local, oldServer).Count == 0, "a server that does not announce Jotunn: no lines (it cannot say)");
            var server = JotunnRules.HelloEntries(SemVer.Parse("2.30.3"), new[] { JMod("a.mod", "1.0.0"), JMod("b.mod", "2.0.0") }, null);
            var lines = JotunnRules.ServerDifferences(local, server);
            Check(lines.Count == 2, "b differs and c is missing: " + lines.Count);
            Check(lines[0] == "Jotunn mod b: server has 2.0.0, you have 1.0.0 (Jotunn rule: VersionCheckOnly, versions Major).", "version line: " + lines[0]);
            Check(lines[1] == "Jotunn mod c 1.0.0 is not on the server (Jotunn rule: EveryoneMustHaveMod).", "missing line: " + lines[1]);
            Check(JotunnRules.ServerDifferences(null, server).Count == 0 && JotunnRules.ServerDifferences(local, null).Count == 0, "null lists give no lines");
        }
    }
}
