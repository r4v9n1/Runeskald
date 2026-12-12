using System;
using System.Collections.Generic;

namespace Runeskald.Pure
{
    /// <summary>
    /// What Runeskald knows about a mod that is built on Jotunn: its id, name and version, and the rule its own
    /// NetworkCompatibility attribute asks Jotunn to enforce (null when it has none). Runeskald only reports these rules;
    /// Jotunn enforces them.
    /// </summary>
    internal sealed class JotunnModFacts
    {
        public string Guid;
        public string Name;
        public SemVer Version;
        /// <summary>Jotunn's CompatibilityLevel as a number, null when the mod has no NetworkCompatibility attribute.</summary>
        public int? Level;
        /// <summary>Jotunn's VersionStrictness as a number, null when the mod has no NetworkCompatibility attribute.</summary>
        public int? Strictness;
    }

    /// <summary>
    /// Game-free rules of Runeskald's Jotunn support: the hello entries for Jotunn mods, the server answer that
    /// also asks Jotunn, and the text of the support report and of the join log. Runeskald never refuses a join for a
    /// Jotunn mod: the entries are NotChecked, which every Runeskald version (1.0 on) skips when comparing.
    /// </summary>
    internal static class JotunnRules
    {
        internal const string JotunnGuid = "com.jotunn.jotunn";

        /// <summary>Jotunn's CompatibilityLevel numbers as names (0 and 1 are its obsolete values).</summary>
        internal static string LevelName(int? level)
        {
            if (!level.HasValue) return "no NetworkCompatibility attribute";
            switch (level.Value)
            {
                case 0: return "NoNeedForSync";
                case 1: return "OnlySyncWhenInstalled";
                case 2: return "EveryoneMustHaveMod";
                case 3: return "ClientMustHaveMod";
                case 4: return "ServerMustHaveMod";
                case 5: return "VersionCheckOnly";
                case 6: return "NotEnforced";
                default: return "level " + level.Value;
            }
        }

        /// <summary>Jotunn's VersionStrictness numbers as names.</summary>
        internal static string StrictnessName(int? strictness)
        {
            if (!strictness.HasValue) return "";
            switch (strictness.Value)
            {
                case 0: return "None";
                case 1: return "Major";
                case 2: return "Minor";
                case 3: return "Patch";
                default: return "strictness " + strictness.Value;
            }
        }

        /// <summary>
        /// The hello entries for Jotunn and the mods built on it, skipping ids the list already holds (a mod that is both a
        /// Runeskald mod and a Jotunn mod keeps its Runeskald rule). All entries are NotChecked: they make the mods visible to
        /// ServerHas/ClientHas and to the other side's report, and never refuse anyone.
        /// </summary>
        internal static List<ModInfo> HelloEntries(SemVer? jotunnVersion, IEnumerable<JotunnModFacts> mods, ICollection<string> alreadyListed)
        {
            var result = new List<ModInfo>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (alreadyListed != null) foreach (var g in alreadyListed) seen.Add(g);
            if (jotunnVersion.HasValue && seen.Add(JotunnGuid))
                result.Add(new ModInfo(JotunnGuid, "Jotunn", jotunnVersion.Value, ModRequirement.NotChecked, VersionMatch.Any));
            if (mods != null)
                foreach (var m in mods)
                {
                    if (m == null || string.IsNullOrEmpty(m.Guid) || !seen.Add(m.Guid)) continue;
                    result.Add(new ModInfo(m.Guid, m.Name, m.Version, ModRequirement.NotChecked, VersionMatch.Any));
                }
            return result;
        }

        /// <summary>
        /// A client's answer to "does the server have this mod": the server's Runeskald hello first, then Jotunn's own list
        /// (true when Jotunn on the server sent it), else Unknown before the server's mods are known and Absent after.
        /// </summary>
        internal static int ServerAnswer(bool serverModsKnown, bool inHello, bool? jotunnSays)
        {
            if (inHello) return Present;
            if (jotunnSays == true) return Present;
            return serverModsKnown ? Absent : Unknown;
        }

        internal const int Unknown = 0, Present = 1, Absent = 2;

        /// <summary>One report line for a Jotunn mod: "guid name version, Jotunn rule ...".</summary>
        internal static string ReportLine(JotunnModFacts m)
        {
            string rule = LevelName(m.Level);
            string strict = StrictnessName(m.Strictness);
            return m.Guid + " " + m.Name + " " + m.Version + ", Jotunn rule: " + rule + (strict.Length > 0 ? ", versions " + strict : "");
        }

        /// <summary>
        /// Information lines for a client after it learned the server's mods: each local Jotunn mod the server lacks or has in
        /// another version. Only when the server announces Jotunn itself (Runeskald 1.2.0 or newer with Jotunn), because an
        /// older server's hello cannot say. Jotunn decides whether a difference refuses the join; these lines only name it.
        /// </summary>
        internal static List<string> ServerDifferences(IEnumerable<JotunnModFacts> local, IEnumerable<ModInfo> server)
        {
            var lines = new List<string>();
            if (local == null || server == null) return lines;
            var byGuid = new Dictionary<string, ModInfo>(StringComparer.Ordinal);
            foreach (var s in server) if (s != null && !byGuid.ContainsKey(s.Guid)) byGuid.Add(s.Guid, s);
            if (!byGuid.ContainsKey(JotunnGuid)) return lines;
            foreach (var m in local)
            {
                if (m == null) continue;
                ModInfo s;
                if (!byGuid.TryGetValue(m.Guid, out s))
                    lines.Add("Jotunn mod " + m.Name + " " + m.Version + " is not on the server (Jotunn rule: " + LevelName(m.Level) + ").");
                else if (!s.Version.Equals(m.Version))
                    lines.Add("Jotunn mod " + m.Name + ": server has " + s.Version + ", you have " + m.Version + " (Jotunn rule: " + LevelName(m.Level)
                        + (m.Strictness.HasValue ? ", versions " + StrictnessName(m.Strictness) : "") + ").");
            }
            return lines;
        }
    }
}
