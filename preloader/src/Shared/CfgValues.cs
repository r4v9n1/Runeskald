using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RuneskaldPreloader.Shared
{
    /// <summary>One setting a mod has bound, seen through plain delegates so the checks need no BepInEx types.</summary>
    internal sealed class BoundSetting
    {
        public string Section;
        public string Key;
        public Type SettingType;
        /// <summary>Text to value, as BepInEx converts it; throws when BepInEx would refuse the text.</summary>
        public Func<string, object> Convert;
        /// <summary>Null when the setting has no allowed range or list.</summary>
        public Func<object, bool> IsAllowed;
        public string AllowedText;
        /// <summary>The value the mod has now, as text.</summary>
        public string Current;
    }

    internal sealed class CfgFinding
    {
        public string Section;
        public string Key;
        public string Message;
    }

    /// <summary>
    /// Compares what the user wrote in a .cfg (read before any mod loaded) with what the mod bound.
    /// Reports only values BepInEx ignores or changes without telling the user: text it cannot read,
    /// values outside the allowed range, enum numbers with no name, NaN or Infinity, and names the mod never reads
    /// that are almost the name it does read (wrong case, small typo, wrong section).
    /// </summary>
    internal static class CfgValues
    {
        public static List<CfgFinding> Check(CfgText raw, IList<BoundSetting> bound, out int unusedCount)
        {
            var findings = new List<CfgFinding>();
            unusedCount = 0;
            if (raw == null || bound == null) return findings;
            var byKey = new Dictionary<string, BoundSetting>(StringComparer.Ordinal);
            foreach (var b in bound) byKey[CfgText.KeyOf(b.Section, b.Key)] = b;

            foreach (var kv in raw.Last)
            {
                CfgRawEntry r = kv.Value;
                BoundSetting b;
                if (byKey.TryGetValue(kv.Key, out b))
                {
                    string msg = CheckValue(r.Value, b);
                    if (msg != null) findings.Add(new CfgFinding { Section = r.Section, Key = r.Key, Message = msg });
                    continue;
                }
                string near = NearName(r, bound);
                if (near != null) findings.Add(new CfgFinding { Section = r.Section, Key = r.Key, Message = near });
                else unusedCount++;
            }
            return findings;
        }

        public const string Hidden = "(hidden)";
        private static readonly string[] SecretWords = { "password", "passwd", "passphrase", "token", "secret", "webhook", "apikey", "api_key", "api key", "credential", "privatekey" };

        /// <summary>True when a setting's name (or a raw line) speaks of a secret; its value never goes into a log.</summary>
        public static bool IsSecret(string name)
        {
            if (name == null) return false;
            foreach (string w in SecretWords) if (name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static string Shown(string key, string value)
        {
            return IsSecret(key) ? Hidden : Short(value);
        }

        /// <summary>The user-facing lines for one settings file: lines BepInEx skips, settings set twice, then odd values.</summary>
        public static List<string> Lines(string file, CfgText raw, IList<BoundSetting> bound, out int unusedCount)
        {
            var lines = new List<string>();
            foreach (CfgProblem p in raw.Problems)
            {
                switch (p.Kind)
                {
                    case CfgProblemKind.NotASetting:
                        lines.Add(file + " line " + p.Line + ": '" + Shown(p.Detail, p.Detail) + "' is not a setting; BepInEx skips this line");
                        break;
                    case CfgProblemKind.Duplicate:
                        lines.Add("[" + p.Section + "] " + p.Key + " is set twice (line " + p.Line + ", " + p.Detail + "); only the last one counts");
                        break;
                    case CfgProblemKind.NoName:
                        lines.Add(file + " line " + p.Line + ": '" + Shown(p.Detail, p.Detail) + "' has no setting name");
                        break;
                }
            }
            foreach (CfgFinding f in Check(raw, bound, out unusedCount))
                lines.Add("[" + f.Section + "] " + f.Key + " " + f.Message);
            return lines;
        }

        public static string CheckValue(string text, BoundSetting b)
        {
            object value;
            string shown = Shown(b.Key, text), current = Shown(b.Key, b.Current);
            try
            {
                value = b.Convert(text);
            }
            catch (Exception)
            {
                return "= '" + shown + "' cannot be read as " + TypeWord(b.SettingType) + "; BepInEx ignored it and the mod uses " + current;
            }
            Type t = b.SettingType;
            if (t != null && t.IsEnum && value != null && !t.IsDefined(typeof(FlagsAttribute), false) && !Enum.IsDefined(t, value))
            {
                return "= '" + shown + "' is not one of the choices (" + Short(string.Join(", ", Enum.GetNames(t))) + ")";
            }
            if (value is float || value is double)
            {
                double d = System.Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d)) return "= '" + shown + "' is not a real number";
            }
            if (b.IsAllowed != null)
            {
                bool ok;
                try { ok = b.IsAllowed(value); } catch (Exception) { ok = true; }
                if (!ok) return "= '" + shown + "' is outside the allowed values (" + Short(b.AllowedText) + "); the mod uses " + current;
            }
            return null;
        }

        private static string NearName(CfgRawEntry r, IList<BoundSetting> bound)
        {
            // Same name, other section: the mod reads it elsewhere.
            var otherSection = bound.Where(b => string.Equals(b.Key, r.Key, StringComparison.Ordinal) && !string.Equals(b.Section, r.Section, StringComparison.Ordinal)).ToList();
            if (otherSection.Count == 1)
            {
                BoundSetting used = otherSection[0];
                return "= " + Shown(r.Key, r.Value) + " does nothing: the mod has no such setting in [" + r.Section + "]. It reads " + r.Key
                    + " from [" + used.Section + "] (set to " + Shown(r.Key, used.Current) + " there). Probably left over from an older version"
                    + " of the mod, or put in the wrong section: delete it, or move the value to [" + used.Section + "] if you meant it";
            }
            foreach (var b in bound)
            {
                if (!string.Equals(b.Section, r.Section, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(b.Key, r.Key, StringComparison.OrdinalIgnoreCase))
                    return "is ignored: names are case-sensitive and the mod reads '" + b.Key + "'";
            }
            if (r.Key.Length < 6) return null;
            BoundSetting best = null;
            int bestDistance = int.MaxValue, ties = 0;
            foreach (var b in bound)
            {
                if (!string.Equals(b.Section, r.Section, StringComparison.Ordinal) || b.Key.Length < 6) continue;
                int d = Distance(b.Key.ToLowerInvariant(), r.Key.ToLowerInvariant(), 2);
                if (d < bestDistance) { best = b; bestDistance = d; ties = 1; }
                else if (d == bestDistance) ties++;
            }
            if (best != null && bestDistance <= 2 && ties == 1)
                return "is ignored: no setting has that name; did you mean '" + best.Key + "'?";
            return null;
        }

        /// <summary>Levenshtein distance, stopping early once it passes the limit.</summary>
        public static int Distance(string a, string b, int limit)
        {
            if (Math.Abs(a.Length - b.Length) > limit) return limit + 1;
            var prev = new int[b.Length + 1];
            var cur = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) prev[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                cur[0] = i;
                int rowMin = cur[0];
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + cost);
                    if (cur[j] < rowMin) rowMin = cur[j];
                }
                if (rowMin > limit) return limit + 1;
                var swap = prev; prev = cur; cur = swap;
            }
            return prev[b.Length];
        }

        private static string TypeWord(Type t)
        {
            if (t == null) return "a value";
            if (t == typeof(bool)) return "true/false";
            if (t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte) || t == typeof(uint) || t == typeof(ulong) || t == typeof(ushort) || t == typeof(sbyte)) return "a whole number";
            if (t == typeof(float) || t == typeof(double) || t == typeof(decimal)) return "a number";
            if (t.IsEnum) return "one of the choices (" + Short(string.Join(", ", Enum.GetNames(t))) + ")";
            return t.Name;
        }

        public static string Short(string s)
        {
            if (s == null) return "";
            s = RsLine.OneLine(s);
            return s.Length > 60 ? s.Substring(0, 57) + "..." : s;
        }
    }
}
