using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RuneskaldPreloader.Shared
{
    /// <summary>One piece of game content (prefab, item, recipe, effect) as read from the game's lists.</summary>
    internal sealed class ContentEntry
    {
        /// <summary>prefab, item, piece, recipe or effect.</summary>
        public string Kind;
        public string Name;
        /// <summary>The game's stable hash of the name (0 when not used).</summary>
        public int Hash;
        /// <summary>The mod that added it, or null when not known.</summary>
        public string Mod;
        /// <summary>Content problems found on this entry ("no icon", "untranslated name $x", ...).</summary>
        public List<string> Problems = new List<string>();
    }

    /// <summary>A line of the game's own log the patcher kept: a removed mod's object or item.</summary>
    internal sealed class GameLine
    {
        /// <summary>missing (client: object of an unknown prefab), destroyed (host: deleted object, hash known), destroyed-near (host, no hash), lost-item.</summary>
        public string Kind;
        /// <summary>The prefab hash, or 0 when the line has none.</summary>
        public int Hash;
        /// <summary>The item or prefab name when the line names it instead of a hash.</summary>
        public string Name;
    }

    /// <summary>Content seen on an earlier start: lets a removed mod's objects be named by their hash.</summary>
    internal sealed class SeenEntry
    {
        public int Hash;
        public string Name;
        public string Mod;
        public string Version;
        public string Date;
    }

    /// <summary>Game-free rules of the asset view: vanilla list, owners, problems, removed mods, file formats.</summary>
    internal static class AssetRules
    {
        public static GameLine ParseGameLine(string message)
        {
            string key = GameLines.Key(message);
            if (key == null) return null;
            var g = new GameLine();
            string rest;
            if (key.StartsWith(GameLines.MarkMissing, StringComparison.Ordinal)) { g.Kind = "missing"; rest = key.Substring(GameLines.MarkMissing.Length); }
            else if (key.StartsWith(GameLines.MarkDestroyedFar, StringComparison.Ordinal)) { g.Kind = "destroyed"; rest = key.Substring(GameLines.MarkDestroyedFar.Length); }
            else if (key.StartsWith(GameLines.MarkDestroyedNear, StringComparison.Ordinal)) { g.Kind = "destroyed-near"; rest = ""; }
            else { g.Kind = "lost-item"; rest = key.Substring(GameLines.MarkLostItem.Length); }
            int hash;
            if (int.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out hash)) g.Hash = hash;
            else if (rest.Length > 0) g.Name = rest;
            if (g.Kind == "destroyed" && g.Hash == 0) g.Kind = "destroyed-near";
            return g;
        }

        // ---------- vanilla list ----------

        /// <summary>Reads "kind TAB name" lines; # lines are comments.</summary>
        public static HashSet<string> ParseVanilla(string text)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (text == null) return set;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.Length == 0 || line[0] == '#') continue;
                set.Add(line);
            }
            return set;
        }

        public static string VanillaKey(string kind, string name)
        {
            return kind + "\t" + name;
        }

        /// <summary>The vanilla list file name of a game version ("vanilla-1.0.32.txt").</summary>
        public static string VanillaResource(string gameVersion)
        {
            return "vanilla-" + (gameVersion ?? "") + ".txt";
        }

        /// <summary>
        /// Picks the list for this game version, or else the newest one older than it, or else the newest of all
        /// (then exact is false and new game content may be shown as added by mods).
        /// </summary>
        public static string PickVanilla(IEnumerable<string> available, string gameVersion, out bool exact)
        {
            var lists = available.Where(n => n.StartsWith("vanilla-", StringComparison.Ordinal) && n.EndsWith(".txt", StringComparison.Ordinal)).ToList();
            string want = VanillaResource(gameVersion);
            exact = lists.Contains(want);
            if (exact) return want;
            Func<string, System.Version> ver = n =>
            {
                System.Version v;
                string s = n.Substring(8, n.Length - 12);
                int cut = 0;
                while (cut < s.Length && (char.IsDigit(s[cut]) || s[cut] == '.')) cut++;
                return System.Version.TryParse(s.Substring(0, cut), out v) ? v : new System.Version(0, 0);
            };
            System.Version game;
            string gv = gameVersion ?? "";
            int c = 0;
            while (c < gv.Length && (char.IsDigit(gv[c]) || gv[c] == '.')) c++;
            if (!System.Version.TryParse(gv.Substring(0, c), out game)) game = new System.Version(int.MaxValue, 0);
            string older = lists.Where(n => ver(n) <= game).OrderByDescending(ver).FirstOrDefault();
            return older ?? lists.OrderByDescending(ver).FirstOrDefault();
        }

        // ---------- owners ----------

        /// <summary>
        /// The mod that ships an open bundle: a file with the bundle's name under a mod's folder, or an embedded resource that
        /// ends with ".name" (or is the name) in a mod's DLL. Null when no mod has it.
        /// </summary>
        public static string BundleOwner(string bundleName, IDictionary<string, string> fileToMod, IList<KeyValuePair<string, string>> resourceToMod, out string source)
        {
            source = null;
            if (string.IsNullOrEmpty(bundleName)) return null;
            string mod;
            if (fileToMod.TryGetValue(bundleName.ToLowerInvariant(), out mod)) { source = "file"; return mod; }
            string lower = bundleName.ToLowerInvariant();
            foreach (var kv in resourceToMod)
            {
                string r = kv.Key.ToLowerInvariant();
                if (r == lower || r.EndsWith("." + lower, StringComparison.Ordinal)) { source = "embedded"; return kv.Value; }
            }
            return null;
        }

        /// <summary>"Assets/Mods/Sword/RS_Sword.prefab" -> "rs_sword": how a prefab in a bundle is matched to a game prefab name.</summary>
        public static string AssetStem(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return null;
            string file = assetPath.Replace('\\', '/');
            int slash = file.LastIndexOf('/');
            if (slash >= 0) file = file.Substring(slash + 1);
            int dot = file.LastIndexOf('.');
            if (dot > 0) file = file.Substring(0, dot);
            return file.ToLowerInvariant();
        }

        /// <summary>Marks each mod entry with the mod whose bundle holds an asset of the same name; stems in two mods' bundles stay unknown.</summary>
        public static void OwnByBundles(IEnumerable<ContentEntry> added, IEnumerable<KeyValuePair<string, string>> stemAndMod)
        {
            Own(added, stemAndMod, n => n.ToLowerInvariant());
        }

        /// <summary>Owners from a list that records the registering mod per exact name (Runeskald's public content list).</summary>
        public static void OwnByRegistry(IEnumerable<ContentEntry> added, IEnumerable<KeyValuePair<string, string>> nameAndMod)
        {
            Own(added, nameAndMod, n => n);
        }

        // A name claimed by two different mods stays unknown; an owner already set is kept.
        private static void Own(IEnumerable<ContentEntry> added, IEnumerable<KeyValuePair<string, string>> keyAndMod, Func<string, string> keyOf)
        {
            var owner = new Dictionary<string, string>(StringComparer.Ordinal);
            var ambiguous = new HashSet<string>(StringComparer.Ordinal);
            foreach (var kv in keyAndMod)
            {
                if (kv.Key == null || kv.Value == null) continue;
                string known;
                if (owner.TryGetValue(kv.Key, out known)) { if (known != kv.Value) ambiguous.Add(kv.Key); }
                else owner[kv.Key] = kv.Value;
            }
            foreach (ContentEntry e in added)
            {
                if (e.Mod != null || e.Name == null) continue;
                string key = keyOf(e.Name);
                string mod;
                if (!ambiguous.Contains(key) && owner.TryGetValue(key, out mod)) e.Mod = mod;
            }
        }

        /// <summary>"2 items, 1 effect": counts per kind, in a fixed order.</summary>
        public static List<string> KindCounts(IEnumerable<ContentEntry> list)
        {
            var parts = new List<string>();
            foreach (string[] k in new[] { new[] { "item", "item", "items" }, new[] { "piece", "build piece", "build pieces" },
                new[] { "prefab", "other object", "other objects" }, new[] { "recipe", "recipe", "recipes" }, new[] { "effect", "effect", "effects" } })
            {
                int n = list.Count(e => e.Kind == k[0]);
                if (n > 0) parts.Add(Plural(n, k[1], k[2]));
            }
            return parts;
        }

        /// <summary>"LightMyFire: 5 build pieces; Brennivin: 2 items" for the mods that are named, at most max of them.</summary>
        public static string OwnerSummary(IEnumerable<ContentEntry> added, int max)
        {
            var groups = added.Where(e => e.Mod != null && e.Kind != "game recipe").GroupBy(e => e.Mod).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
            var parts = groups.Take(max).Select(g => g.Key + ": " + string.Join(", ", KindCounts(g).ToArray())).ToList();
            if (groups.Count > max) parts.Add("and " + Plural(groups.Count - max, "more mod", "more mods"));
            return string.Join("; ", parts.ToArray());
        }

        public static string OwnerText(string mod)
        {
            return mod ?? "a mod (owner unknown)";
        }

        // ---------- problems ----------

        /// <summary>Names that appear more than once in one game list: the game threw when it built its lookup, one copy is not used.</summary>
        public static List<string> DuplicateNames(IEnumerable<string> names)
        {
            return names.Where(n => !string.IsNullOrEmpty(n)).GroupBy(n => n, StringComparer.Ordinal).Where(g => g.Count() > 1)
                .Select(g => g.Key).OrderBy(n => n, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// Item name tokens ($item_x) shared by two or more item prefabs where at least one is a mod's: the inventory matches
        /// items by token, so crafting and stacking can take the wrong one. Groups of only game items are left out.
        /// </summary>
        public static List<KeyValuePair<string, List<string>>> SharedTokens(IEnumerable<KeyValuePair<string, string>> itemAndToken, ICollection<string> modItems)
        {
            return itemAndToken.Where(kv => !string.IsNullOrEmpty(kv.Value)).GroupBy(kv => kv.Value, StringComparer.Ordinal)
                .Where(g => g.Select(kv => kv.Key).Distinct().Count() > 1 && g.Any(kv => modItems.Contains(kv.Key)))
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new KeyValuePair<string, List<string>>(g.Key, g.Select(kv => kv.Key).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList()))
                .ToList();
        }

        /// <summary>A localized text the game could not translate comes back as "[token]".</summary>
        public static bool Untranslated(string token, string localized)
        {
            if (string.IsNullOrEmpty(token) || token[0] != '$') return false;
            return localized == null || (localized.StartsWith("[", StringComparison.Ordinal) && localized.EndsWith("]", StringComparison.Ordinal));
        }

        /// <summary>
        /// One runeskald.log line per mod and kind of problem: "Mod: 2 items have no icon (A, B)". Problems are the text before
        /// any ':' in ContentEntry.Problems; the first three names are listed.
        /// </summary>
        public static List<Finding> ProblemLines(IEnumerable<ContentEntry> entries, out List<Finding> infoLines)
        {
            var alerts = new List<Finding>();
            infoLines = new List<Finding>();
            var groups = entries.SelectMany(e => e.Problems.Select(p => new { e, p }))
                .GroupBy(x => (x.e.Mod ?? "") + "\n" + x.p, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
            foreach (var g in groups)
            {
                var first = g.First();
                string problem = first.p;
                var names = g.Select(x => x.e.Name).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
                string list = string.Join(", ", names.Take(3).ToArray()) + (names.Count > 3 ? " and " + (names.Count - 3) + " more" : "");
                string who = OwnerText(first.e.Mod);
                string kind = first.e.Kind;
                string text;
                bool alert = true;
                switch (problem)
                {
                    case "missing ingredient":
                        text = who + ": " + Plural(names.Count, "recipe", "recipes") + " with a missing ingredient (it costs less or nothing): " + list; break;
                    case "makes nothing":
                        text = who + ": " + Plural(names.Count, "recipe", "recipes") + " that make nothing (hidden in the crafting list): " + list; break;
                    case "no icon":
                        alert = false; text = who + ": " + Plural(names.Count, kind, kind + "s") + " without an icon: " + list; break;
                    case "untranslated":
                        alert = false; text = who + ": " + Plural(names.Count, kind, kind + "s") + " with an untranslated name: " + list; break;
                    default:
                        text = who + ": " + problem + ": " + list; break;
                }
                var f = new Finding { Key = "asset:" + (first.e.Mod ?? "?") + ":" + problem + ":" + kind, Text = text };
                (alert ? alerts : infoLines).Add(f);
            }
            return alerts;
        }

        public static string Plural(int n, string one, string many)
        {
            return n + " " + (n == 1 ? one : many);
        }

        // ---------- removed mods ----------

        /// <summary>
        /// The runeskald.log line for a removed mod's objects or items: one per mod (named from seen-content), or per name when
        /// the mod is not known. A line the game gives by item name (typed commands) is not a save problem: null.
        /// On a host a missing prefab means its objects get deleted; on a client it means the server has a mod this player lacks.
        /// </summary>
        public static Finding RemovedLine(GameLine g, IDictionary<int, SeenEntry> seen, bool host)
        {
            if (g.Hash == 0 && g.Kind != "destroyed-near") return null;
            SeenEntry s = null;
            if (g.Hash != 0) seen.TryGetValue(g.Hash, out s);
            string what = s != null ? "\"" + s.Name + "\"" : null;
            string mod = s != null && !string.IsNullOrEmpty(s.Mod) ? s.Mod : null;
            string modText = mod != null ? "mod \"" + mod + "\"" + (string.IsNullOrEmpty(s.Version) ? "" : " " + s.Version) : null;
            string id = mod ?? (s != null ? s.Name : g.Hash.ToString(CultureInfo.InvariantCulture));
            switch (g.Kind)
            {
                case "lost-item":
                    return new Finding
                    {
                        Key = "removed:item:" + id,
                        Text = "Items " + (what != null ? what + " " : "") + "from " + (modText ?? "a mod that is no longer installed")
                            + " could not be loaded and will be gone after your next save. Close the game and reinstall the mod to keep them.",
                    };
                case "destroyed-near":
                    return new Finding
                    {
                        Key = "removed:near",
                        Text = "Objects of a mod that is no longer installed are being deleted from this world near you. Close the game and reinstall the mod to keep them.",
                    };
                default:
                    if (g.Kind == "missing" && !host)
                        return new Finding
                        {
                            Key = "removed:obj:" + id,
                            Text = "This world has objects " + (what != null ? what + " " : "") + "from " + (modText ?? "a mod you do not have")
                                + " that are not shown: the server uses a mod that is not installed here.",
                        };
                    return new Finding
                    {
                        Key = "removed:obj:" + id,
                        Text = "Objects " + (what != null ? what + " " : "") + "from " + (modText ?? "a mod that is no longer installed")
                            + " are deleted from this world when you come near them. Close the game and reinstall the mod to keep them.",
                    };
            }
        }

        // ---------- seen-content.txt ----------

        public static Dictionary<int, SeenEntry> ParseSeen(string text)
        {
            var map = new Dictionary<int, SeenEntry>();
            if (text == null) return map;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.Length == 0 || line[0] == '#') continue;
                string[] p = line.Split('\t');
                int hash;
                if (p.Length < 5 || !int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out hash)) continue;
                map[hash] = new SeenEntry { Hash = hash, Name = p[1], Mod = p[2], Version = p[3], Date = p[4] };
            }
            return map;
        }

        public static string FormatSeen(IEnumerable<SeenEntry> entries)
        {
            var sb = new StringBuilder();
            sb.Append("# Runeskald Preloader: content added by mods, seen on this PC (hash, name, mod, version, last seen). Used to name a removed mod's objects.\n");
            foreach (SeenEntry e in entries.OrderBy(e => e.Name, StringComparer.Ordinal))
                sb.Append(e.Hash.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(Clean(e.Name)).Append('\t').Append(Clean(e.Mod))
                  .Append('\t').Append(Clean(e.Version)).Append('\t').Append(Clean(e.Date)).Append('\n');
            return sb.ToString();
        }

        /// <summary>Adds today's mod content to the seen list; keeps what was seen before; returns true when anything changed.</summary>
        public static bool MergeSeen(IDictionary<int, SeenEntry> seen, IEnumerable<ContentEntry> added, Func<string, string> versionOf, string date)
        {
            bool changed = false;
            foreach (ContentEntry e in added)
            {
                if (e.Hash == 0 || e.Name == null) continue;
                string mod = e.Mod ?? "";
                string ver = e.Mod != null ? (versionOf(e.Mod) ?? "") : "";
                SeenEntry s;
                if (seen.TryGetValue(e.Hash, out s) && s.Name == e.Name)
                {
                    // An unknown owner today never wipes a name learned before.
                    string newMod = mod.Length > 0 ? mod : s.Mod;
                    string newVer = mod.Length > 0 ? ver : s.Version;
                    if (s.Mod != newMod || s.Version != newVer || s.Date != date) { s.Mod = newMod; s.Version = newVer; s.Date = date; changed = true; }
                    continue;
                }
                seen[e.Hash] = new SeenEntry { Hash = e.Hash, Name = e.Name, Mod = mod, Version = ver, Date = date };
                changed = true;
            }
            return changed;
        }

        private static string Clean(string s)
        {
            return string.IsNullOrEmpty(s) ? "" : s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
        }

        /// <summary>"212 MB", "1.4 MB", "640 KB".</summary>
        public static string Size(long bytes)
        {
            if (bytes >= 100L * 1024 * 1024) return (bytes / (1024 * 1024)).ToString(CultureInfo.InvariantCulture) + " MB";
            if (bytes >= 1024L * 1024) return (bytes / (1024.0 * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
            return Math.Max(1, bytes / 1024).ToString(CultureInfo.InvariantCulture) + " KB";
        }
    }
}
