using System;
using System.Collections.Generic;

namespace RuneskaldPreloader.Shared
{
    internal enum CfgProblemKind
    {
        /// <summary>BepInEx cannot read the file at all (ConfigDefinition refuses a name): the mod that owns it fails to load.</summary>
        Unreadable,
        /// <summary>A line that is not a comment, section or setting: BepInEx skips it.</summary>
        NotASetting,
        /// <summary>The same setting twice in one section: the last one counts.</summary>
        Duplicate,
        /// <summary>A setting with an empty name.</summary>
        NoName,
    }

    internal sealed class CfgProblem
    {
        public CfgProblemKind Kind;
        public int Line;
        public string Section;
        public string Key;
        public string Detail;
    }

    internal sealed class CfgRawEntry
    {
        public string Section;
        public string Key;
        public string Value;
        public int Line;
    }

    /// <summary>
    /// Reads a BepInEx .cfg the same way BepInEx 5 ConfigFile.Reload does (trim, '#' comments, [section], first '=' splits),
    /// and lists what BepInEx would silently skip or refuse. Pure: no BepInEx or Unity types.
    /// </summary>
    internal sealed class CfgText
    {
        // BepInEx 5 ConfigDefinition refuses these in section and key names and throws, which fails the whole file.
        private static readonly char[] InvalidNameChars = { '=', '\n', '\t', '\\', '"', '\'', '[', ']' };

        public readonly List<CfgRawEntry> Entries = new List<CfgRawEntry>();
        public readonly List<CfgProblem> Problems = new List<CfgProblem>();

        /// <summary>The last value per "section\nkey", as BepInEx ends up with it.</summary>
        public readonly Dictionary<string, CfgRawEntry> Last = new Dictionary<string, CfgRawEntry>(StringComparer.Ordinal);

        public bool Fatal
        {
            get
            {
                foreach (var p in Problems) if (p.Kind == CfgProblemKind.Unreadable) return true;
                return false;
            }
        }

        public static string KeyOf(string section, string key)
        {
            return (section ?? "") + "\n" + (key ?? "");
        }

        public static CfgText Parse(string text)
        {
            var result = new CfgText();
            if (text == null) return result;
            string[] lines = text.Split('\n');
            string section = string.Empty;
            for (int i = 0; i < lines.Length; i++)
            {
                int lineNo = i + 1;
                string line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal))
                {
                    section = line.Substring(1, line.Length - 2);
                    string why = NameProblem(section);
                    if (why != null)
                    {
                        result.Problems.Add(new CfgProblem { Kind = CfgProblemKind.Unreadable, Line = lineNo, Section = section, Detail = "section name [" + section + "] " + why });
                        return result; // BepInEx stops at the first refused name
                    }
                    continue;
                }
                string[] parts = line.Split(new[] { '=' }, 2);
                if (parts.Length != 2)
                {
                    result.Problems.Add(new CfgProblem { Kind = CfgProblemKind.NotASetting, Line = lineNo, Section = section, Detail = line });
                    continue;
                }
                string key = parts[0].Trim();
                string value = parts[1].Trim();
                string keyWhy = NameProblem(key);
                if (keyWhy != null)
                {
                    result.Problems.Add(new CfgProblem { Kind = CfgProblemKind.Unreadable, Line = lineNo, Section = section, Key = key, Detail = "setting name '" + key + "' " + keyWhy });
                    return result;
                }
                if (key.Length == 0)
                {
                    result.Problems.Add(new CfgProblem { Kind = CfgProblemKind.NoName, Line = lineNo, Section = section, Detail = line });
                    continue;
                }
                var entry = new CfgRawEntry { Section = section, Key = key, Value = value, Line = lineNo };
                string k = KeyOf(section, key);
                CfgRawEntry earlier;
                if (result.Last.TryGetValue(k, out earlier))
                {
                    result.Problems.Add(new CfgProblem { Kind = CfgProblemKind.Duplicate, Line = lineNo, Section = section, Key = key, Detail = "also on line " + earlier.Line });
                }
                result.Last[k] = entry;
                result.Entries.Add(entry);
            }
            return result;
        }

        /// <summary>Null when BepInEx accepts the name; otherwise why it refuses it.</summary>
        public static string NameProblem(string name)
        {
            if (name == null) return "is missing";
            if (name != name.Trim()) return "starts or ends with a space";
            int bad = name.IndexOfAny(InvalidNameChars);
            if (bad >= 0)
            {
                char c = name[bad];
                return "contains the character " + (c == '\t' ? "TAB" : "'" + c + "'") + ", which BepInEx does not allow";
            }
            return null;
        }
    }
}
