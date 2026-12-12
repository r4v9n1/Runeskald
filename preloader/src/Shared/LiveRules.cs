using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace RuneskaldPreloader.Shared
{
#pragma warning disable 0649 // filled by the guard; the window only reads lines
    /// <summary>One mod object loaded around the player, as the live feed sees it.</summary>
    internal sealed class LiveObject
    {
        public string Name;
        public string Mod;
        /// <summary>piece, item or prefab.</summary>
        public string Kind;
        public long Owner;
        public float X, Z;
        /// <summary>Created on this PC in this session (its id carries this session's id).</summary>
        public bool CreatedHere;
    }

#pragma warning restore 0649

    /// <summary>One line of the live feed.</summary>
    internal sealed class LiveEvent
    {
        /// <summary>NEW, GONE, OWNER, ITEM, DATA, PATCH, CLASH, INFO.</summary>
        public string Kind;
        public string Mod;
        public string Text;
        public string Time;
    }

    /// <summary>
    /// The live feed's rules: what changed between two looks at the world, the inventory, the character's mod values and
    /// the Harmony patches, as short lines. The guard writes them to live.txt; the window shows them on its Live page.
    /// </summary>
    internal static class LiveRules
    {
        public const string File = "live.txt";
        /// <summary>live.txt starts over when it grows past this (the window sees the file shrink and reads it from the start).</summary>
        public const long MaxFileBytes = 1024 * 1024;
        public const int MaxLinesPerKind = 8;
        /// <summary>A mod object that leaves closer than this, while the player stood still, was removed (not just out of range).</summary>
        public const float RemovedWithin = 40f;
        public const float StillWithin = 8f;

        public static List<LiveEvent> Objects(Dictionary<string, LiveObject> before, Dictionary<string, LiveObject> after, float px, float pz, float moved, long me)
        {
            var created = new List<LiveEvent>();
            var gone = new List<LiveEvent>();
            var owners = new List<LiveEvent>();
            foreach (var kv in after)
            {
                LiveObject was;
                LiveObject now = kv.Value;
                if (!before.TryGetValue(kv.Key, out was))
                {
                    if (!now.CreatedHere) continue; // came into range; not new
                    string what = now.Kind == "piece" ? "built " + now.Name : now.Kind == "item" ? now.Name + " is on the ground" : "created " + now.Name;
                    created.Add(new LiveEvent { Kind = "NEW", Mod = now.Mod, Text = what + Away(now, px, pz) });
                }
                else if (was.Owner != now.Owner && was.Owner != 0 && now.Owner != 0)
                {
                    owners.Add(new LiveEvent { Kind = "OWNER", Mod = now.Mod, Text = now.Name + ": " + (now.Owner == me ? "this PC took over (was " + Who(was.Owner, me) + ")" : "owner is now " + Who(now.Owner, me) + " (was " + Who(was.Owner, me) + ")") + Away(now, px, pz) });
                }
            }
            if (moved <= StillWithin)
            {
                foreach (var kv in before)
                {
                    if (after.ContainsKey(kv.Key)) continue;
                    LiveObject was = kv.Value;
                    if (Distance(was, px, pz) > RemovedWithin) continue;
                    gone.Add(new LiveEvent { Kind = "GONE", Mod = was.Mod, Text = (was.Kind == "piece" ? "removed " : was.Kind == "item" ? "picked up or gone: " : "gone: ") + was.Name + Away(was, px, pz) });
                }
            }
            var all = new List<LiveEvent>();
            all.AddRange(Cap(created));
            all.AddRange(Cap(gone));
            all.AddRange(Cap(owners));
            return all;
        }

        private static string Who(long owner, long me) { return owner == me ? "this PC" : "another player or the server"; }

        private static float Distance(LiveObject o, float px, float pz)
        {
            float dx = o.X - px, dz = o.Z - pz;
            return (float)Math.Sqrt(dx * dx + dz * dz);
        }

        private static string Away(LiveObject o, float px, float pz)
        {
            return ", " + ((int)Math.Round(Distance(o, px, pz))).ToString(CultureInfo.InvariantCulture) + " m away";
        }

        /// <summary>Changes in how many of each mod item the player carries.</summary>
        public static List<LiveEvent> Items(Dictionary<string, int> before, Dictionary<string, int> after, Func<string, string> modOf)
        {
            var list = new List<LiveEvent>();
            foreach (string name in before.Keys.Concat(after.Keys).Distinct().OrderBy(n => n, StringComparer.Ordinal))
            {
                int b, a;
                before.TryGetValue(name, out b);
                after.TryGetValue(name, out a);
                if (a == b) continue;
                list.Add(new LiveEvent { Kind = "ITEM", Mod = modOf(name), Text = (a > b ? "+" + (a - b) : "-" + (b - a)) + " " + name + " in your inventory (now " + a + ")" });
            }
            return Cap(list);
        }

        /// <summary>Values mods keep on the character ("prefix/key"): which were set, changed or removed, per prefix.</summary>
        public static List<LiveEvent> Data(Dictionary<string, string> before, Dictionary<string, string> after)
        {
            var changed = new SortedDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in before.Keys.Concat(after.Keys).Distinct())
            {
                string b, a;
                bool hb = before.TryGetValue(key, out b), ha = after.TryGetValue(key, out a);
                if (hb && ha && b == a) continue;
                int slash = key.IndexOf('/');
                if (slash <= 0) continue;
                string prefix = key.Substring(0, slash);
                List<string> keys;
                if (!changed.TryGetValue(prefix, out keys)) changed[prefix] = keys = new List<string>();
                keys.Add(key.Substring(slash + 1) + (!ha ? " removed" : !hb ? " set" : " changed"));
            }
            var list = new List<LiveEvent>();
            foreach (var kv in changed)
            {
                kv.Value.Sort(StringComparer.Ordinal);
                list.Add(new LiveEvent
                {
                    Kind = "DATA",
                    Mod = kv.Key,
                    Text = Plural(kv.Value.Count, "value", "values") + " on your character: " + string.Join(", ", kv.Value.Take(3).ToArray()) + (kv.Value.Count > 3 ? ", ..." : ""),
                });
            }
            return Cap(list);
        }

        /// <summary>
        /// Patches added or removed after the first look, from "game method|mod" pairs. A method that another mod already
        /// changes gets a CLASH line: two mods now change it.
        /// </summary>
        public static List<LiveEvent> Patches(HashSet<string> before, HashSet<string> after)
        {
            var list = new List<LiveEvent>();
            foreach (string pair in after.Where(p => !before.Contains(p)).OrderBy(p => p, StringComparer.Ordinal))
            {
                string method, mod;
                Split(pair, out method, out mod);
                list.Add(new LiveEvent { Kind = "PATCH", Mod = mod, Text = "patched " + method + " during play" });
                var others = after.Select(p => { string m, o; Split(p, out m, out o); return m == method && o != mod ? o : null; }).Where(o => o != null).Distinct().OrderBy(o => o, StringComparer.OrdinalIgnoreCase).ToList();
                if (others.Count > 0)
                    list.Add(new LiveEvent { Kind = "CLASH", Mod = mod, Text = method + " is now changed by " + mod + " and " + string.Join(", ", others.ToArray()) });
            }
            foreach (string pair in before.Where(p => !after.Contains(p)).OrderBy(p => p, StringComparer.Ordinal))
            {
                string method, mod;
                Split(pair, out method, out mod);
                list.Add(new LiveEvent { Kind = "PATCH", Mod = mod, Text = "its patches on " + method + " were removed" });
            }
            return Cap(list);
        }

        private static void Split(string pair, out string method, out string mod)
        {
            int bar = pair.LastIndexOf('|');
            method = bar >= 0 ? pair.Substring(0, bar) : pair;
            mod = bar >= 0 ? pair.Substring(bar + 1) : "";
        }

        /// <summary>At most MaxLinesPerKind lines of one kind; the rest as one "and N more" line.</summary>
        public static List<LiveEvent> Cap(List<LiveEvent> list)
        {
            if (list.Count <= MaxLinesPerKind) return list;
            var kept = list.Take(MaxLinesPerKind - 1).ToList();
            kept.Add(new LiveEvent { Kind = list[0].Kind, Mod = "", Text = "and " + (list.Count - kept.Count) + " more like this" });
            return kept;
        }

        public static string Plural(int n, string one, string many) { return n + " " + (n == 1 ? one : many); }

        /// <summary>"HH:mm:ss|KIND|mod|text" (tabs, no tabs or line breaks inside the fields).</summary>
        public static string Line(DateTime time, LiveEvent e)
        {
            return time.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "\t" + e.Kind + "\t" + Clean(e.Mod) + "\t" + Clean(e.Text);
        }

        private static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s) sb.Append(c == '\t' || c == '\r' || c == '\n' ? ' ' : c);
            return sb.ToString();
        }

        public static LiveEvent Parse(string line)
        {
            if (string.IsNullOrEmpty(line)) return null;
            string[] f = line.Split('\t');
            if (f.Length < 4 || f[0].Length != 8) return null;
            return new LiveEvent { Time = f[0], Kind = f[1], Mod = f[2], Text = f[3] };
        }
    }
}
