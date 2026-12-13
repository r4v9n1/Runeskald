using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Runeskald.Pure
{
    /// <summary>One word of a translation file.</summary>
    internal struct TranslationEntry
    {
        internal string Language; // null: the file itself is for one language
        internal string Key;
        internal string Text;
    }

    /// <summary>What a translation file gave: its words, and a "line N: ..." text for each line that could not be used.</summary>
    internal sealed class TranslationFile
    {
        internal readonly List<TranslationEntry> Words = new List<TranslationEntry>();
        internal readonly List<string> Problems = new List<string>();

        internal void Add(string language, string key, string text, int line)
        {
            key = (key ?? "").Trim();
            if (key.Length > 0 && key[0] == '$') key = key.Substring(1);
            if (key.Length == 0) { Problem(line, "the key is empty"); return; }
            Words.Add(new TranslationEntry { Language = language, Key = key, Text = (text ?? "").Replace("\r\n", "\n") });
        }

        internal void Problem(int line, string what) { Problems.Add("line " + line + ": " + what); }
    }

    /// <summary>Readers for translation files. One line that cannot be used is reported with its number; the rest is used.</summary>
    internal static class TranslationFormats
    {
        internal enum Format { None, Json, Csv, Tsv, Yaml }

        /// <summary>By the exact extension, any case. (A "*.yml" search on .NET Framework also finds "x.yml~".)</summary>
        internal static Format Of(string fileName)
        {
            switch ((Path.GetExtension(fileName ?? "") ?? "").ToLowerInvariant())
            {
                case ".json": return Format.Json;
                case ".csv": return Format.Csv;
                case ".tsv": return Format.Tsv;
                case ".yaml": case ".yml": return Format.Yaml;
                default: return Format.None;
            }
        }

        /// <summary>A sheet names its languages in the first row, so its file name does not matter.</summary>
        internal static bool IsSheet(Format f) { return f == Format.Csv || f == Format.Tsv; }

        /// <summary>
        /// Reads a sheet: the first row is "key,English,German,...", each further row a key and its texts. Fields may be quoted
        /// (RFC 4180). An empty cell means "not translated". Rows whose key starts with // are comments. A .csv whose first
        /// row has semicolons and no comma (the spreadsheet programs of many countries) is read with semicolons.
        /// </summary>
        internal static TranslationFile ReadSheet(string text, char separator)
        {
            var file = new TranslationFile();
            text = text ?? "";
            if (separator == ',')
            {
                int eol = text.IndexOf('\n');
                string first = eol < 0 ? text : text.Substring(0, eol);
                if (first.IndexOf(',') < 0 && first.IndexOf(';') >= 0) separator = ';';
            }
            List<string> header = null;
            foreach (var row in Rows(text, separator, file))
            {
                if (row.Value.Count == 1 && row.Value[0].Trim().Length == 0) continue; // empty line
                if (header == null)
                {
                    header = row.Value.ConvertAll(c => c.Trim());
                    if (header.Count < 2) { file.Problem(row.Key, "the first row must be a key column and one column per language"); return file; }
                    continue;
                }
                string key = row.Value[0].Trim();
                if (key.StartsWith("//", StringComparison.Ordinal)) continue;
                if (row.Value.Count > header.Count) { file.Problem(row.Key, "more columns than the first row (put a text that holds the separator in quotes)"); continue; }
                for (int i = 1; i < row.Value.Count; i++)
                {
                    string cell = row.Value[i].Trim();
                    if (cell.Length > 0 && header[i].Length > 0) file.Add(header[i], key, cell, row.Key);
                }
            }
            return file;
        }

        /// <summary>The cells of the first row only (the languages a game sheet has).</summary>
        internal static List<string> Header(string text)
        {
            foreach (var row in Rows(text ?? "", ',', new TranslationFile())) return row.Value.ConvertAll(c => c.Trim());
            return new List<string>();
        }

        /// <summary>The rows with the line each starts on.</summary>
        private static IEnumerable<KeyValuePair<int, List<string>>> Rows(string text, char separator, TranslationFile file)
        {
            var row = new List<string>();
            var cell = new StringBuilder();
            int line = 1, start = 1, quoteLine = 0;
            bool quoted = false;
            for (int i = text.Length > 0 && text[0] == '﻿' ? 1 : 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\n') line++;
                if (quoted)
                {
                    if (c != '"') cell.Append(c);
                    else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else quoted = false;
                }
                // A quote opens a quoted field only at the field's start; elsewhere it is an ordinary character.
                else if (c == '"' && cell.ToString().Trim().Length == 0) { quoted = true; quoteLine = line; cell.Length = 0; }
                else if (c == separator) { row.Add(cell.ToString()); cell.Length = 0; }
                else if (c == '\n')
                {
                    row.Add(cell.ToString()); cell.Length = 0;
                    yield return new KeyValuePair<int, List<string>>(start, row);
                    row = new List<string>();
                    start = line;
                }
                else if (c != '\r') cell.Append(c);
            }
            if (quoted) { file.Problem(quoteLine, "a quote is opened and never closed; everything after it is left out"); yield break; }
            if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); yield return new KeyValuePair<int, List<string>>(start, row); }
        }

        /// <summary>
        /// Reads a flat YAML file: "key: text" lines, plain or in single or double quotes, "|" and "&gt;" text blocks and # comments.
        /// Lists, nested maps and other YAML are reported, never guessed.
        /// </summary>
        internal static TranslationFile ReadYaml(string text)
        {
            var file = new TranslationFile();
            string[] lines = (text ?? "").TrimStart('﻿').Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                int at = i + 1;
                string line = lines[i].TrimEnd();
                if (line.Length == 0 || line[0] == '#' || line == "---" || line == "...") continue;
                if (line.TrimStart()[0] == '#') continue;
                bool hasBlock = Block(lines, i);
                if (line[0] == ' ' || line[0] == '\t' || line == "-" || line.StartsWith("- ", StringComparison.Ordinal))
                {
                    file.Problem(at, "only \"key: text\" lines are read here, no lists and no indented keys");
                    if (hasBlock) i = BlockEnd(lines, i);
                    while (i + 1 < lines.Length && Indented(lines[i + 1])) i++; // one report for the whole part
                    continue;
                }
                string key, error = null, value = null;
                int colon;
                if (line[0] == '"' || line[0] == '\'')
                {
                    int end;
                    key = Quoted(line, 0, out end, out error);
                    colon = key == null ? -1 : end;
                    if (key != null && (end >= line.Length || line[end] != ':')) error = "a ':' is missing after the key";
                }
                else
                {
                    colon = line.IndexOf(": ", StringComparison.Ordinal);
                    if (colon < 0 && line[line.Length - 1] == ':') colon = line.Length - 1;
                    if (colon < 0) error = "expected \"key: text\"";
                    key = colon < 0 ? null : line.Substring(0, colon);
                }
                if (error == null)
                {
                    string rest = line.Substring(colon + 1).Trim();
                    if (rest.Length > 0 && (rest[0] == '|' || rest[0] == '>') && rest.TrimEnd('-', '+').Length == 1)
                    {
                        int end = BlockEnd(lines, i);
                        value = BlockText(lines, i + 1, end, rest[0] == '>' ? " " : "\n");
                        i = end;
                    }
                    else if (hasBlock)
                    {
                        error = "the indented lines after it are not read here (use | for a text of several lines)";
                        i = BlockEnd(lines, i);
                    }
                    else if (rest.Length > 0 && (rest[0] == '"' || rest[0] == '\''))
                    {
                        int end;
                        value = Quoted(rest, 0, out end, out error);
                        if (value != null && end < rest.Length && !rest.Substring(end).TrimStart().StartsWith("#", StringComparison.Ordinal)) error = "there is text after the closing quote";
                    }
                    else if (rest.Length > 0 && "[]{}&*!@`%".IndexOf(rest[0]) >= 0) error = "a text that starts with " + rest[0] + " must be in quotes";
                    else
                    {
                        int comment = rest.Length > 0 && rest[0] == '#' ? 0 : rest.IndexOf(" #", StringComparison.Ordinal);
                        value = (comment < 0 ? rest : rest.Substring(0, comment)).TrimEnd();
                    }
                }
                if (error != null) file.Problem(at, error);
                else file.Add(null, key, value, at);
            }
            return file;
        }

        private static bool Indented(string line) { return line.Length > 0 && (line[0] == ' ' || line[0] == '\t') && line.Trim().Length > 0; }

        /// <summary>Whether the next line with text is indented (belongs to line i).</summary>
        private static bool Block(string[] lines, int i)
        {
            for (int n = i + 1; n < lines.Length; n++) if (lines[n].Trim().Length > 0) return Indented(lines[n]) && lines[n].TrimStart()[0] != '#';
            return false;
        }

        /// <summary>The last indented line that belongs to line i (i when there is none).</summary>
        private static int BlockEnd(string[] lines, int i)
        {
            int last = i;
            for (int n = i + 1; n < lines.Length; n++)
            {
                if (lines[n].Trim().Length == 0) continue;
                if (!Indented(lines[n])) break;
                last = n;
            }
            return last;
        }

        private static string BlockText(string[] lines, int from, int to, string join)
        {
            int indent = -1;
            var parts = new List<string>();
            for (int n = from; n <= to; n++)
            {
                string l = lines[n].TrimEnd();
                int lead = l.Length - l.TrimStart().Length;
                if (indent < 0 && l.Length > 0) indent = lead;
                parts.Add(l.Length == 0 ? "" : l.Substring(Math.Min(lead, Math.Max(indent, 0))));
            }
            return string.Join(join, parts.ToArray());
        }

        /// <summary>The text in the quotes that open at <paramref name="at"/>; end is the index after the closing quote. Null with a reason when it is broken.</summary>
        private static string Quoted(string s, int at, out int end, out string error)
        {
            char quote = s[at];
            var sb = new StringBuilder();
            error = null;
            for (int i = at + 1; i < s.Length; i++)
            {
                char c = s[i];
                if (c == quote)
                {
                    if (quote == '\'' && i + 1 < s.Length && s[i + 1] == '\'') { sb.Append('\''); i++; continue; }
                    end = i + 1;
                    return sb.ToString();
                }
                if (quote == '\'' || c != '\\') { sb.Append(c); continue; }
                char e = ++i < s.Length ? s[i] : '\0';
                int code;
                if (e == 'n') sb.Append('\n');
                else if (e == 't') sb.Append('\t');
                else if (e == 'r') sb.Append('\r');
                else if (e == '"' || e == '\\' || e == '/') sb.Append(e);
                else if (e == 'u' && i + 4 < s.Length && int.TryParse(s.Substring(i + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out code)) { sb.Append((char)code); i += 4; }
                else { end = s.Length; error = "\\" + (e == '\0' ? "" : e.ToString()) + " is not a known escape (write \\\\ for a backslash)"; return null; }
            }
            end = s.Length;
            error = "the closing quote is missing";
            return null;
        }
    }

    internal static class LanguageRules
    {
        /// <summary>The known name closest to a mistyped one (case ignored, at most two letters off), or null.</summary>
        internal static string Nearest(string name, IEnumerable<string> known)
        {
            string best = null;
            int bestDistance = 3;
            foreach (var k in known)
            {
                int d = Distance((name ?? "").ToLowerInvariant(), k.ToLowerInvariant());
                if (d < bestDistance && d < k.Length / 2) { best = k; bestDistance = d; }
            }
            return best;
        }

        private static int Distance(string a, string b)
        {
            var prev = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) prev[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                var cur = new int[b.Length + 1];
                cur[0] = i;
                for (int j = 1; j <= b.Length; j++)
                    cur[j] = Math.Min(Math.Min(cur[j - 1], prev[j]) + 1, prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                prev = cur;
            }
            return prev[b.Length];
        }

        /// <summary>A name the game's settings page can show: letters, digits and _ (it looks up "$language_name").</summary>
        internal static bool IsValidName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            foreach (char c in name) if (!char.IsLetterOrDigit(c) && c != '_') return false;
            return true;
        }
    }
}
