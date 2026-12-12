using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace RuneskaldPreloader.Shared
{
    /// <summary>One Harmony patch on one game method, as read from Harmony's own list.</summary>
    internal sealed class PatchRecord
    {
        /// <summary>Unique per patched game method within one walk.</summary>
        public string TargetKey;
        /// <summary>"Type.Method" for people.</summary>
        public string Target;
        /// <summary>prefix, postfix, transpiler or finalizer.</summary>
        public string Kind;
        /// <summary>Identity of the patch method (module + metadata token).</summary>
        public string MethodId;
        public string MethodName;
        /// <summary>Full name of the class that holds the patch method.</summary>
        public string TypeName;
        /// <summary>The patch method's assembly name, or null when Harmony could not resolve it.</summary>
        public string Assembly;
        public string Owner;
        /// <summary>A prefix that returns bool and so may stop the game's own code (under HarmonyX the other prefixes still run).</summary>
        public bool BoolPrefix;
        /// <summary>Harmony's order fields: higher priority runs first, then the lower index (the order patches were added).</summary>
        public int Priority = 400;
        public int Index;
        /// <summary>Harmony IDs this patch must run before or after (may be null).</summary>
        public string[] Before;
        public string[] After;
    }

    internal sealed class KeySetting
    {
        public string Mod;
        public string Setting;
        public string Combo;
    }

    internal sealed class HandlerRecord
    {
        public string Event;
        public string MethodId;
        public string MethodName;
        /// <summary>Identity of the handler's target object (0 for static handlers).</summary>
        public int TargetId;
        public string Mod;
    }

    internal sealed class PluginFile
    {
        public string Guid;
        public string Name;
        public string TypeName;
        public string Location;
        public long Length;
        /// <summary>SHA-256 of the file, filled only for files that share a length with another mod's file.</summary>
        public string Hash;
    }

    internal sealed class SyncRow
    {
        public string Mod;
        public bool Ready;
        public bool ServerValues;
        public bool Locked;
    }

    /// <summary>A duplicate-registration finding: one line in runeskald.log, written once per key.</summary>
    internal sealed class Finding
    {
        public string Key;
        public string Text;
    }

    /// <summary>Game-free rules of the activity view: duplicates, risky shared patches, key clashes, synced settings.</summary>
    internal static class ActivityRules
    {
        /// <summary>Frameworks other mods run inside: an error in their code is first blamed on the mod that called them.</summary>
        private static readonly string[] LibraryRoots = { "Runeskald", "Jotunn", "ServerSync", "BepInEx", "HarmonyLib", "Harmony", "0Harmony", "MonoMod", "Mono.Cecil", "RuneskaldPreloader" };

        /// <summary>True for a library namespace or assembly name ("Jotunn.Managers", "ServerSync", "MonoMod.Utils").</summary>
        public static bool IsLibrary(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            foreach (string root in LibraryRoots)
            {
                if (name.Length == root.Length ? string.Equals(name, root, StringComparison.Ordinal)
                    : name.StartsWith(root, StringComparison.Ordinal) && name[root.Length] == '.') return true;
            }
            return false;
        }

        // ---------- patches ----------

        /// <summary>
        /// The same patch method applied twice to one game method. Harmony keeps both copies and runs both, so whatever
        /// the patch changes happens twice. One finding per mod, naming the first case.
        /// </summary>
        public static List<Finding> DuplicatePatches(IEnumerable<PatchRecord> patches, Func<PatchRecord, string> modOf)
        {
            var byMod = new Dictionary<string, List<PatchRecord>>(StringComparer.Ordinal);
            foreach (var g in patches.Where(p => p.Assembly != null).GroupBy(p => p.TargetKey + "\n" + p.Kind + "\n" + p.MethodId))
            {
                if (g.Count() < 2) continue;
                PatchRecord first = g.First();
                string mod = modOf(first) ?? first.Assembly;
                List<PatchRecord> list;
                if (!byMod.TryGetValue(mod, out list)) byMod[mod] = list = new List<PatchRecord>();
                list.Add(first);
            }
            var findings = new List<Finding>();
            foreach (var kv in byMod.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                PatchRecord p = kv.Value[0];
                string more = kv.Value.Count > 1 ? " and " + (kv.Value.Count - 1) + " more" : "";
                findings.Add(new Finding
                {
                    Key = "patch:" + kv.Key,
                    Text = "Duplicate registration: " + kv.Key + " applied the same patch twice to " + p.Target + " (" + p.Kind + ")" + more + " - it runs twice there",
                });
            }
            return findings;
        }

        /// <summary>
        /// Game methods where mods' patches can get in each other's way: report lines only, never alerts. Orders are HarmonyX's
        /// real run order (PatchOrder). Under HarmonyX a prefix that returns false stops only the game's own code (and so the
        /// transpiler changes inside it); every other prefix, postfix and finalizer still runs.
        /// </summary>
        public static List<string> SharedTargets(IEnumerable<PatchRecord> patches, Func<PatchRecord, string> modOf)
        {
            var lines = new List<string>();
            foreach (var g in patches.Where(p => p.Assembly != null).GroupBy(p => p.TargetKey).OrderBy(x => x.First().Target, StringComparer.Ordinal))
            {
                Func<PatchRecord, string> mod = p => modOf(p) ?? p.Assembly;
                var mods = g.Select(mod).Distinct(StringComparer.Ordinal).ToList();
                if (mods.Count < 2) continue;
                string target = g.First().Target;
                List<PatchRecord> transpilers = PatchOrder.Sort(g.Where(p => p.Kind == "transpiler").ToList());
                List<string> transpilerMods = OrderedMods(transpilers, mod);
                if (transpilerMods.Count >= 2)
                    lines.Add(target + ": code rewritten by " + string.Join(", then ", transpilerMods.ToArray()) + TieNote(transpilers, mod));
                var skippers = g.Where(p => p.BoolPrefix).Select(mod).Distinct(StringComparer.Ordinal).ToList();
                if (skippers.Count == 0) continue;
                List<PatchRecord> prefixes = PatchOrder.Sort(g.Where(p => p.Kind == "prefix").ToList());
                List<string> prefixMods = OrderedMods(prefixes, mod);
                if (prefixMods.Count >= 2)
                    lines.Add(target + ": prefixes run " + string.Join(", then ", prefixMods.ToArray()) + TieNote(prefixes, mod));
                foreach (string s in skippers.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    var others = mods.Where(m => m != s).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
                    var rewriters = transpilerMods.Where(m => m != s).ToArray();
                    lines.Add(target + ": " + s + " can stop the game's own code here"
                        + (rewriters.Length > 0 ? " (and with it the changes " + string.Join(", ", rewriters) + " made inside it)" : "")
                        + "; the prefixes and postfixes of " + string.Join(", ", others) + " still run");
                }
            }
            return lines;
        }

        /// <summary>Mods in the order their first patch runs.</summary>
        private static List<string> OrderedMods(List<PatchRecord> ordered, Func<PatchRecord, string> mod)
        {
            var list = new List<string>();
            foreach (var p in ordered) { string m = mod(p); if (!list.Contains(m)) list.Add(m); }
            return list;
        }

        /// <summary>" (X and Y have the same priority: the one added first runs first)" when two mods next to each other in the order are only ordered by when they were added.</summary>
        private static string TieNote(List<PatchRecord> ordered, Func<PatchRecord, string> mod)
        {
            for (int i = 0; i + 1 < ordered.Count; i++)
            {
                PatchRecord a = ordered[i], b = ordered[i + 1];
                string ma = mod(a), mb = mod(b);
                if (ma == mb || a.Priority != b.Priority) continue;
                bool ruled = Names(a.Before, b.Owner) || Names(a.After, b.Owner) || Names(b.Before, a.Owner) || Names(b.After, a.Owner);
                if (!ruled) return " (" + ma + " and " + mb + " have the same priority, so the one whose patch was added first runs first; that follows load order)";
            }
            return "";
        }

        private static bool Names(string[] ids, string owner)
        {
            return ids != null && owner != null && Array.IndexOf(ids, owner) >= 0;
        }

        /// <summary>
        /// Patches that ask to run before or after a Harmony ID that has no patch of the same kind on that game method:
        /// HarmonyX ignores the request (usually the other mod is not installed). Report lines, never alerts; one per mod, method and ID.
        /// </summary>
        public static List<string> OrderRequestsWithoutEffect(IEnumerable<PatchRecord> patches, Func<PatchRecord, string> modOf)
        {
            var lines = new SortedSet<string>(StringComparer.Ordinal);
            var all = patches.Where(p => p.Assembly != null).ToList();
            var installed = new Dictionary<string, string>(StringComparer.Ordinal); // Harmony ID -> mod, for IDs that patch anything
            foreach (var p in all) if (p.Owner != null && !installed.ContainsKey(p.Owner)) installed[p.Owner] = modOf(p) ?? p.Assembly;
            foreach (var g in all.GroupBy(p => p.TargetKey + "\n" + p.Kind))
            {
                var owners = new HashSet<string>(g.Select(p => p.Owner ?? ""), StringComparer.Ordinal);
                foreach (var p in g)
                {
                    foreach (var pair in new[] { new { Word = "before", Ids = p.Before }, new { Word = "after", Ids = p.After } })
                    {
                        if (pair.Ids == null) continue;
                        foreach (string id in pair.Ids)
                        {
                            if (string.IsNullOrEmpty(id) || id == p.Owner || owners.Contains(id)) continue;
                            string other;
                            string why = installed.TryGetValue(id, out other)
                                ? " (" + other + " is installed, but before and after only order patches of the same kind, and it has no " + p.Kind + " on this method)"
                                : " (no installed mod uses that Harmony ID; that mod is probably not installed)";
                            lines.Add(p.Target + ": " + (modOf(p) ?? p.Assembly) + " asks its " + p.Kind + " to run " + pair.Word + " '" + id + "', which has no " + p.Kind + " there, so the request does nothing" + why);
                        }
                    }
                }
            }
            return lines.ToList();
        }

        /// <summary>Patch counts per mod: "12 patches on 9 game methods (3 prefix, 9 postfix)".</summary>
        public static SortedDictionary<string, string> PatchCounts(IEnumerable<PatchRecord> patches, Func<PatchRecord, string> modOf, out Dictionary<string, int> totals)
        {
            var result = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            totals = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var g in patches.GroupBy(p => p.Assembly == null ? "(patch method not found)" : modOf(p) ?? p.Assembly))
            {
                var kinds = g.GroupBy(p => p.Kind).OrderBy(k => KindOrder(k.Key)).Select(k => k.Count() + " " + k.Key).ToArray();
                int targets = g.Select(p => p.TargetKey).Distinct().Count();
                totals[g.Key] = g.Count();
                result[g.Key] = g.Count() + (g.Count() == 1 ? " patch" : " patches") + " on " + targets + (targets == 1 ? " game method" : " game methods") + " (" + string.Join(", ", kinds) + ")";
            }
            return result;
        }

        private static int KindOrder(string kind)
        {
            switch (kind)
            {
                case "prefix": return 0;
                case "postfix": return 1;
                case "transpiler": return 2;
                case "finalizer": return 3;
                default: return 4;
            }
        }

        // ---------- settings ----------

        /// <summary>A key or key combination in one form: modifiers sorted, then the main key; null for no key.</summary>
        public static string Combo(string mainKey, IEnumerable<string> modifiers)
        {
            if (string.IsNullOrEmpty(mainKey) || mainKey == "None") return null;
            var mods = (modifiers ?? Enumerable.Empty<string>()).Where(m => !string.IsNullOrEmpty(m) && m != "None").Distinct(StringComparer.Ordinal).OrderBy(m => m, StringComparer.Ordinal).ToList();
            mods.Add(mainKey);
            return string.Join(" + ", mods.ToArray());
        }

        /// <summary>The same key or key combination set in two different mods.</summary>
        public static List<Finding> KeyClashes(IEnumerable<KeySetting> keys)
        {
            var findings = new List<Finding>();
            foreach (var g in keys.Where(k => k.Combo != null).GroupBy(k => k.Combo, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var perMod = g.GroupBy(k => k.Mod, StringComparer.Ordinal).Select(m => m.First()).OrderBy(k => k.Mod, StringComparer.OrdinalIgnoreCase).ToList();
                if (perMod.Count < 2) continue;
                findings.Add(new Finding
                {
                    Key = "key:" + g.Key,
                    Text = "Same key in two mods: " + g.Key + " is set in " + string.Join(" and ", perMod.Select(k => k.Mod + " (" + k.Setting + ")").ToArray()) + " - change one of them if both react",
                });
            }
            return findings;
        }

        /// <summary>Two mods whose settings go to the same file (GUIDs that differ only in letter case).</summary>
        public static List<Finding> SharedSettingsFiles(IEnumerable<KeyValuePair<string, string>> modAndPath)
        {
            var findings = new List<Finding>();
            foreach (var g in modAndPath.Where(kv => !string.IsNullOrEmpty(kv.Value)).GroupBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase))
            {
                var mods = g.Select(kv => kv.Key).Distinct(StringComparer.Ordinal).OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToArray();
                if (mods.Length < 2) continue;
                string file = System.IO.Path.GetFileName(g.Key);
                findings.Add(new Finding
                {
                    Key = "cfgfile:" + g.Key.ToLowerInvariant(),
                    Text = "Duplicate registration: " + string.Join(" and ", mods) + " write the same settings file " + file + " - their settings overwrite each other",
                });
            }
            return findings;
        }

        // ---------- handlers and mod files ----------

        /// <summary>One handler added twice to the same game event: it runs twice each time.</summary>
        public static List<Finding> HandlerDoubles(IEnumerable<HandlerRecord> handlers)
        {
            var findings = new List<Finding>();
            foreach (var g in handlers.GroupBy(h => h.Event + "\n" + h.MethodId + "\n" + h.TargetId))
            {
                int n = g.Count();
                if (n < 2) continue;
                HandlerRecord h = g.First();
                findings.Add(new Finding
                {
                    Key = "handler:" + h.Event + ":" + h.MethodId,
                    Text = "Duplicate registration: " + (h.Mod ?? "a mod") + " handles " + h.Event + " " + Times(n) + " (" + h.MethodName + ") - it runs " + Times(n) + " each time",
                });
            }
            return findings;
        }

        private static string Times(int n)
        {
            return n == 2 ? "twice" : n + " times";
        }

        /// <summary>The same mod installed under two GUIDs: same plugin class name, or byte-identical files.</summary>
        public static List<Finding> SameModTwice(IList<PluginFile> plugins)
        {
            var findings = new List<Finding>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            Action<IEnumerable<PluginFile>, string> add = (group, why) =>
            {
                var list = group.GroupBy(p => p.Guid, StringComparer.Ordinal).Select(x => x.First()).OrderBy(p => p.Guid, StringComparer.Ordinal).ToList();
                if (list.Count < 2) return;
                string key = "twice:" + string.Join("|", list.Select(p => p.Guid).ToArray());
                if (!seen.Add(key)) return;
                findings.Add(new Finding
                {
                    Key = key,
                    Text = "Duplicate registration: one mod is installed twice under different IDs (" + why + "): " + string.Join(" and ", list.Select(p => p.Name + " [" + p.Guid + "]").ToArray()) + " - keep one",
                });
            };
            foreach (var g in plugins.Where(p => !string.IsNullOrEmpty(p.TypeName)).GroupBy(p => p.TypeName, StringComparer.Ordinal))
                add(g, "same code");
            foreach (var g in plugins.Where(p => !string.IsNullOrEmpty(p.Hash)).GroupBy(p => p.Hash, StringComparer.Ordinal))
            {
                if (g.Select(p => p.Location).Distinct(StringComparer.OrdinalIgnoreCase).Count() < 2) continue; // one file with two plugins in it
                add(g, "identical files");
            }
            return findings;
        }

        /// <summary>Which files are worth hashing: only files that share their length with another mod's file.</summary>
        public static List<PluginFile> HashCandidates(IList<PluginFile> plugins)
        {
            return plugins.Where(p => p.Length > 0 && !string.IsNullOrEmpty(p.Location))
                .GroupBy(p => p.Length)
                .Where(g => g.Select(p => p.Location).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
                .SelectMany(g => g).ToList();
        }

        // ---------- synced settings ----------

        /// <summary>
        /// One line on where mods' synced settings come from, or null while it is not settled yet (clients wait up to
        /// <paramref name="patience"/> seconds for the server's values before naming the mods that still wait).
        /// </summary>
        public static string SyncLine(IList<SyncRow> rows, bool isHost, double waitedSeconds, double patience)
        {
            if (rows == null || rows.Count == 0) return null;
            var names = new Func<IEnumerable<SyncRow>, string>(r => string.Join(", ", r.Select(x => x.Mod).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray()));
            if (isHost) return "Synced settings: you host this world, so this PC's settings are used for " + names(rows);
            var waiting = rows.Where(r => !r.Ready).ToList();
            if (waiting.Count > 0 && waitedSeconds < patience) return null;
            var parts = new List<string>();
            var server = rows.Where(r => r.Ready && r.ServerValues).ToList();
            if (server.Count > 0)
            {
                var locked = server.Where(r => r.Locked).ToList();
                string lockText = locked.Count == 0 ? "" : locked.Count == server.Count ? " (locked by the server)" : " (locked by the server: " + names(locked) + ")";
                parts.Add("the server's settings for " + names(server) + lockText);
            }
            var own = rows.Where(r => r.Ready && !r.ServerValues).ToList();
            if (own.Count > 0) parts.Add("this PC's settings for " + names(own) + " (the server sends none)");
            if (waiting.Count > 0) parts.Add("still waiting for the server's settings: " + names(waiting));
            return "Synced settings: " + string.Join("; ", parts.ToArray());
        }

        /// <summary>Sync state of one mod for the report.</summary>
        public static string SyncState(SyncRow r, bool isHost)
        {
            if (isHost) return "this PC's settings (host)";
            if (!r.Ready) return "waiting for the server's settings";
            if (r.ServerValues) return "server's settings" + (r.Locked ? ", locked" : ", not locked");
            return "this PC's settings (the server sends none)";
        }

        /// <summary>The game refuses a second network message with a name that is already registered (ZRoutedRpc.Register).</summary>
        public static bool IsRoutedRpcClash(string message)
        {
            if (string.IsNullOrEmpty(message)) return false;
            return (message.IndexOf("ZRoutedRpc.Register", StringComparison.Ordinal) >= 0 || message.IndexOf("ZRoutedRpc:Register", StringComparison.Ordinal) >= 0)
                && message.IndexOf("same key", StringComparison.Ordinal) >= 0;
        }

        public static Finding RoutedRpcClash(string mod)
        {
            return new Finding
            {
                Key = "rpc:" + (mod ?? "?"),
                Text = "Duplicate registration: " + (mod ?? "a mod") + " registered a network message name that is already taken - the game refused the second one",
            };
        }

        // ---------- the report file ----------

        public static void Section(StringBuilder sb, string title, IEnumerable<string> lines, string none)
        {
            sb.AppendLine("== " + title + " ==");
            int n = 0;
            foreach (string l in lines) { sb.AppendLine("  " + l); n++; }
            if (n == 0) sb.AppendLine("  " + none);
            sb.AppendLine();
        }
    }
}
