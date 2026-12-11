using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Runeskald.Pure
{
    /// <summary>Text helpers of the support report: UTF-8 cutting and value fingerprints.</summary>
    internal static class ReportText
    {
        /// <summary>
        /// <paramref name="s"/> cut to at most <paramref name="maxBytes"/> bytes of UTF-8, never inside a character or a
        /// surrogate pair. Null becomes "".
        /// </summary>
        public static string FitUtf8(string s, int maxBytes)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (maxBytes <= 0) return "";
            if (s.Length * 3 <= maxBytes || Encoding.UTF8.GetByteCount(s) <= maxBytes) return s;
            int bytes = 0, i = 0;
            while (i < s.Length)
            {
                int len, chars;
                char c = s[i];
                if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { len = 4; chars = 2; }
                else if (char.IsSurrogate(c)) { len = 3; chars = 1; } // a lone surrogate is written as U+FFFD
                else if (c < 0x80) { len = 1; chars = 1; }
                else if (c < 0x800) { len = 2; chars = 1; }
                else { len = 3; chars = 1; }
                if (bytes + len > maxBytes) break;
                bytes += len;
                i += chars;
            }
            return s.Substring(0, i);
        }

        /// <summary>FNV-1a (32 bit) of the UTF-8 bytes, as 8 lower-case hex digits.</summary>
        public static string Fingerprint(string s)
        {
            uint h = 2166136261;
            foreach (byte b in Encoding.UTF8.GetBytes(s ?? ""))
            {
                h ^= b;
                h *= 16777619;
            }
            return h.ToString("x8", CultureInfo.InvariantCulture);
        }

        /// <summary>How the report shows a value: free text as "&lt;text, N chars, #fnv&gt;", every other kind as it is.</summary>
        public static string ShowValue(ConfigValueKind kind, string value)
        {
            if (value == null) return "(none)";
            if (kind == ConfigValueKind.Text) return "<text, " + value.Length + " chars, #" + Fingerprint(value) + ">";
            return value;
        }
    }

    /// <summary>
    /// Removes personal data from report text: known names and paths (longest first, case-insensitive, whole words),
    /// platform ids, IP addresses, file paths and e-mail addresses.
    /// </summary>
    internal sealed class ReportScrubber
    {
        /// <summary>Known names shorter than this are not replaced: they would wreck ordinary words.</summary>
        public const int MinSecretLength = 3;

        private static readonly HashSet<string> StopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "server", "local", "admin", "admins", "client", "clients", "player", "players", "host", "world", "game", "user",
            "report", "runeskald", "mod", "mods", "none", "true", "false", "unknown", "steam", "value", "values", "config",
            "version", "session", "peer", "peers", "net", "ping", "the", "and", "not", "yes", "path", "text", "chars",
            "bepinex", "plugins", "general", "warning", "error", "info", "debug", "section", "key", "id", "ip",
        };

        private static readonly Regex[] PlatformPatterns =
        {
            new Regex(@"\b(?:Steam|Xbox|PlayFab|PSN|None)_[A-Za-z0-9]+", RegexOptions.CultureInvariant),
            new Regex(@"\b7656119\d{10}\b", RegexOptions.CultureInvariant),
            new Regex(@"\b\d{15,20}\b", RegexOptions.CultureInvariant),
            new Regex(@"\b[0-9A-F]{16}\b", RegexOptions.CultureInvariant),
        };
        private static readonly string[] PlatformPlaceholders = { "<platform-id>", "<steam-id>", "<id>", "<playfab-id>" };

        private static readonly Regex Email = new Regex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant);
        private static readonly Regex WindowsPath = new Regex(@"\b[A-Za-z]:[\\/]\S*", RegexOptions.CultureInvariant);
        private static readonly Regex UncPath = new Regex(@"\\\\\S+", RegexOptions.CultureInvariant);
        private static readonly Regex HomePath = new Regex(@"/(?:home|Users|root)/\S*", RegexOptions.CultureInvariant);
        private static readonly Regex IPv4 = new Regex(@"(?<![\w.])(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?::\d{1,5})?(?![\w.])", RegexOptions.CultureInvariant);
        private static readonly Regex IPv6 = new Regex(@"(?<![\w:])(?:[0-9A-Fa-f]{0,4}:){3,7}[0-9A-Fa-f]{0,4}(?![\w:])", RegexOptions.CultureInvariant);

        private sealed class Secret
        {
            public string Text;
            public string Placeholder;
            public Regex Pattern;
        }

        private readonly List<Secret> _secrets = new List<Secret>();

        /// <summary>
        /// Adds a known value to replace with <paramref name="placeholder"/>. Values shorter than 3 characters, report
        /// words ("server", "local", ...) and duplicates are skipped. Returns whether the value was added.
        /// </summary>
        public bool Add(string secret, string placeholder)
        {
            if (secret == null) return false;
            secret = secret.Trim();
            if (secret.Length < MinSecretLength || StopWords.Contains(secret)) return false;
            foreach (var s in _secrets) if (string.Equals(s.Text, secret, StringComparison.OrdinalIgnoreCase)) return false;
            string pattern = Regex.Escape(secret);
            if (IsWordChar(secret[0])) pattern = @"(?<!\w)" + pattern;
            if (IsWordChar(secret[secret.Length - 1])) pattern += @"(?!\w)";
            _secrets.Add(new Secret { Text = secret, Placeholder = placeholder ?? "<removed>", Pattern = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) });
            return true;
        }

        public int Count { get { return _secrets.Count; } }

        /// <summary>The cleaned text. Running it twice gives the same text.</summary>
        public string Clean(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var ordered = new List<Secret>(_secrets);
            ordered.Sort((a, b) => b.Text.Length.CompareTo(a.Text.Length));
            foreach (var s in ordered)
            {
                string placeholder = s.Placeholder;
                text = s.Pattern.Replace(text, m => placeholder);
            }
            for (int i = 0; i < PlatformPatterns.Length; i++) text = PlatformPatterns[i].Replace(text, PlatformPlaceholders[i]);
            text = Email.Replace(text, "<email>");
            text = WindowsPath.Replace(text, "<path>");
            text = UncPath.Replace(text, "<path>");
            text = HomePath.Replace(text, "<path>");
            text = IPv4.Replace(text, m =>
            {
                for (int g = 1; g <= 4; g++) if (int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) > 255) return m.Value;
                return "<ip>";
            });
            text = IPv6.Replace(text, m =>
            {
                int hex = 0;
                foreach (char c in m.Value) if (c != ':') hex++;
                return hex == 0 ? m.Value : "<ip>";
            });
            return text;
        }

        private static bool IsWordChar(char c) { return char.IsLetterOrDigit(c) || c == '_'; }
    }

    /// <summary>The report's text, built from sections and lines, with a hard size cap.</summary>
    internal sealed class ReportDocument
    {
        /// <summary>The largest report part, in bytes of UTF-8.</summary>
        public const int MaxBytes = 1024 * 1024;

        private readonly List<string> _lines = new List<string>();

        public int LineCount { get { return _lines.Count; } }

        public void Section(string name)
        {
            if (_lines.Count > 0) _lines.Add("");
            _lines.Add("== " + (name ?? "") + " ==");
        }

        public void Line(string text)
        {
            if (text == null) { _lines.Add(""); return; }
            foreach (var l in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')) _lines.Add(l);
        }

        public void Line(string label, object value)
        {
            Line(label + ": " + (value == null ? "(none)" : Convert.ToString(value, CultureInfo.InvariantCulture)));
        }

        public string ToText() { return Cap(string.Join("\n", _lines.ToArray()) + "\n", MaxBytes); }

        /// <summary>
        /// <paramref name="text"/> when it fits <paramref name="maxBytes"/>; otherwise the first whole lines that fit, then
        /// "... cut: N more lines". The result is at most <paramref name="maxBytes"/> bytes of UTF-8.
        /// </summary>
        public static string Cap(string text, int maxBytes)
        {
            text = text ?? "";
            if (Encoding.UTF8.GetByteCount(text) <= maxBytes) return text;
            string[] lines = text.Split('\n');
            const int FooterRoom = 48;
            int budget = Math.Max(0, maxBytes - FooterRoom);
            var sb = new StringBuilder();
            int used = 0, kept = 0;
            for (; kept < lines.Length; kept++)
            {
                int len = Encoding.UTF8.GetByteCount(lines[kept]) + 1;
                if (used + len > budget) break;
                sb.Append(lines[kept]).Append('\n');
                used += len;
            }
            if (kept == 0 && lines.Length > 0)
            {
                // One line longer than the whole budget: keep its start.
                string part = ReportText.FitUtf8(lines[0], budget - 1);
                sb.Append(part).Append('\n');
                kept = 1;
            }
            sb.Append("... cut: ").Append(lines.Length - kept).Append(" more lines\n");
            return ReportText.FitUtf8(sb.ToString(), maxBytes);
        }
    }

    /// <summary>Report file names (sortable by time) and which old report files to delete.</summary>
    internal static class ReportFiles
    {
        public const string Prefix = "runeskald-report-";
        private static readonly Regex NamePattern = new Regex(@"^runeskald-report-(\d{8})-(\d{6})(?:-(\d{1,6}))?\.txt$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string FileName(DateTime utc) { return Prefix + utc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".txt"; }

        /// <summary><paramref name="name"/>, or name-2, name-3 ... when <paramref name="exists"/> says it is taken.</summary>
        public static string Unique(string name, Func<string, bool> exists)
        {
            if (exists == null || !exists(name)) return name;
            string stem = name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name;
            for (int i = 2; i < 1000; i++)
            {
                string n = stem + "-" + i + ".txt";
                if (!exists(n)) return n;
            }
            return stem + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".txt";
        }

        public static bool IsReportName(string name) { return name != null && NamePattern.IsMatch(name); }

        /// <summary>The report files (only names that match runeskald-report-*.txt) beyond the newest <paramref name="keep"/>, oldest first.</summary>
        public static List<string> ToDelete(IEnumerable<string> names, int keep)
        {
            var reports = new List<KeyValuePair<string, string>>();
            if (names != null)
                foreach (var n in names)
                {
                    var m = n == null ? null : NamePattern.Match(n);
                    if (m == null || !m.Success) continue;
                    string suffix = m.Groups[3].Success ? m.Groups[3].Value.PadLeft(6, '0') : "000001";
                    reports.Add(new KeyValuePair<string, string>(m.Groups[1].Value + m.Groups[2].Value + suffix, n));
                }
            reports.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            var delete = new List<string>();
            int extra = reports.Count - Math.Max(0, keep);
            for (int i = 0; i < extra; i++) delete.Add(reports[i].Value);
            return delete;
        }
    }

    /// <summary>The newest lines, up to a fixed count, oldest dropped first.</summary>
    internal sealed class RecentLines
    {
        private readonly string[] _ring;
        private int _next;
        private int _count;
        private readonly object _lock = new object();

        public RecentLines(int capacity) { _ring = new string[Math.Max(1, capacity)]; }

        public int Capacity { get { return _ring.Length; } }
        public int Count { get { lock (_lock) return _count; } }

        public void Add(string line)
        {
            lock (_lock)
            {
                _ring[_next] = line ?? "";
                _next = (_next + 1) % _ring.Length;
                if (_count < _ring.Length) _count++;
            }
        }

        /// <summary>The lines, oldest first.</summary>
        public List<string> ToList()
        {
            lock (_lock)
            {
                var list = new List<string>(_count);
                int start = (_next - _count + _ring.Length) % _ring.Length;
                for (int i = 0; i < _count; i++) list.Add(_ring[(start + i) % _ring.Length]);
                return list;
            }
        }

        public void Clear() { lock (_lock) { _next = 0; _count = 0; Array.Clear(_ring, 0, _ring.Length); } }
    }

    /// <summary>Messages and bytes sent, received and refused on one connection.</summary>
    internal sealed class TrafficCounter
    {
        public long MessagesSent;
        public long BytesSent;
        public long MessagesReceived;
        public long BytesReceived;
        public long Refused;

        public void Sent(int bytes) { MessagesSent++; BytesSent += Math.Max(0, bytes); }
        public void Received(int bytes) { MessagesReceived++; BytesReceived += Math.Max(0, bytes); }
        public void Refuse() { Refused++; }
    }
}
