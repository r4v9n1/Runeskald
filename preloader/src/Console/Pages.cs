using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RuneskaldPreloader.Shared;

namespace RuneskaldPreloader.Console
{
    /// <summary>activity.txt split into its "== title ==" sections, in file order.</summary>
    internal sealed class ActivityDoc
    {
        public string ReadLine;
        public readonly List<KeyValuePair<string, List<string>>> Sections = new List<KeyValuePair<string, List<string>>>();

        public static ActivityDoc Parse(string text)
        {
            var doc = new ActivityDoc();
            if (text == null) return doc;
            List<string> current = null;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.StartsWith("== ", StringComparison.Ordinal) && line.EndsWith(" ==", StringComparison.Ordinal) && line.Length > 6)
                {
                    current = new List<string>();
                    doc.Sections.Add(new KeyValuePair<string, List<string>>(line.Substring(3, line.Length - 6), current));
                }
                else if (current == null)
                {
                    if (line.StartsWith("Read ", StringComparison.Ordinal)) doc.ReadLine = line;
                }
                else if (line.Trim().Length > 0) current.Add(line.Trim());
            }
            return doc;
        }

        /// <summary>The items of the first section whose title starts with the given text; empty when the section is missing or says none.</summary>
        public List<string> Items(string titleStart)
        {
            foreach (var s in Sections)
            {
                if (!s.Key.StartsWith(titleStart, StringComparison.Ordinal)) continue;
                if (s.Value.Count == 1 && IsNone(s.Value[0])) return new List<string>();
                return s.Value;
            }
            return new List<string>();
        }

        public static bool IsNone(string item)
        {
            return item.StartsWith("none", StringComparison.Ordinal) || item.StartsWith("no ", StringComparison.Ordinal)
                || item.StartsWith("not ", StringComparison.Ordinal) || item.StartsWith("nothing", StringComparison.Ordinal)
                || item.StartsWith("Runeskald is not installed", StringComparison.Ordinal);
        }

        /// <summary>"Name: rest" items as a map (first ": " splits).</summary>
        public Dictionary<string, string> ByMod(string titleStart)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string item in Items(titleStart))
            {
                int colon = item.IndexOf(": ", StringComparison.Ordinal);
                if (colon <= 0) continue;
                string name = item.Substring(0, colon);
                if (!d.ContainsKey(name)) d[name] = item.Substring(colon + 2);
            }
            return d;
        }
    }

    /// <summary>Warnings and errors of a log, grouped: same source and same text (numbers aside) count as one row.</summary>
    internal sealed class LogDigest
    {
        public sealed class Group
        {
            public string Level;   // ERROR or WARN
            public string Source;
            public string Text;    // newest text of the group
            public int Count;
            public long LastSeen;
        }

        private const int MaxGroups = 400;
        private readonly Dictionary<string, Group> _groups = new Dictionary<string, Group>(StringComparer.Ordinal);
        private readonly bool _gameLog;
        private long _seen;
        public int Warnings, Errors;

        /// <param name="gameLog">true for Player.log: only the game's own lines count (BepInEx lines there are copies of LogOutput.log).</param>
        public LogDigest(bool gameLog) { _gameLog = gameLog; }

        public void Clear() { _groups.Clear(); Warnings = Errors = 0; _seen = 0; }

        public IEnumerable<Group> Groups { get { return _groups.Values; } }

        public void Add(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            string level, source, text;
            if (!(_gameLog ? ParseGame(line, out level, out source, out text) : ParseBepInEx(line, out level, out source, out text))) return;
            if (level == "ERROR") Errors++; else Warnings++;
            string key = level + "|" + source + "|" + Shape(text);
            Group g;
            if (!_groups.TryGetValue(key, out g))
            {
                if (_groups.Count >= MaxGroups)
                {
                    Group oldest = _groups.Values.OrderBy(x => x.LastSeen).First();
                    _groups.Remove(_groups.First(kv => kv.Value == oldest).Key);
                }
                g = new Group { Level = level, Source = source };
                _groups[key] = g;
            }
            g.Text = text;
            g.Count++;
            g.LastSeen = ++_seen;
        }

        /// <summary>"[Warning:  Source] text", "[Error  :Source] text", "[Fatal  :Source] text".</summary>
        public static bool ParseBepInEx(string line, out string level, out string source, out string text)
        {
            level = source = text = null;
            if (line.Length < 4 || line[0] != '[') return false;
            if (line.StartsWith("[Warning", StringComparison.Ordinal)) level = "WARN";
            else if (line.StartsWith("[Error", StringComparison.Ordinal) || line.StartsWith("[Fatal", StringComparison.Ordinal)) level = "ERROR";
            else return false;
            int colon = line.IndexOf(':');
            int close = line.IndexOf(']');
            if (colon < 0 || close < colon) return false;
            source = line.Substring(colon + 1, close - colon - 1).Trim();
            text = line.Substring(close + 1).Trim();
            return text.Length > 0;
        }

        private static readonly Regex GameStamp = new Regex(@"^\d{1,2}/\d{1,2}/\d{4} \d{1,2}:\d{2}:\d{2}: ", RegexOptions.CultureInvariant);
        private static readonly Regex GameProblem = new Regex(@"Exception\b|\bError\b|\berror\b|^Failed|\bfailed\b|^Missing |\bnot found\b", RegexOptions.CultureInvariant);

        /// <summary>The game's own problem lines in Player.log (exceptions, errors, failed, missing); BepInEx copies and stack frames are skipped.</summary>
        public static bool ParseGame(string line, out string level, out string source, out string text)
        {
            level = source = text = null;
            if (line.Length == 0 || line[0] == '[' || char.IsWhiteSpace(line[0])) return false;
            if (line.StartsWith("(Filename", StringComparison.Ordinal) || line.StartsWith("UnityEngine.", StringComparison.Ordinal)) return false;
            string body = GameStamp.Replace(line, "");
            if (!GameProblem.IsMatch(body)) return false;
            level = body.IndexOf("Exception", StringComparison.Ordinal) >= 0 || body.IndexOf("Error", StringComparison.Ordinal) >= 0 ? "ERROR" : "WARN";
            source = "game";
            text = body.Trim();
            return text.Length > 0;
        }

        private static readonly Regex Digits = new Regex(@"\$\w+|\d+", RegexOptions.CultureInvariant);

        /// <summary>The text with numbers replaced, so "pulled 20x" and "pulled 6x" group together.</summary>
        public static string Shape(string text) { return Digits.Replace(text ?? "", "#"); }

        public int Count(string source, string level)
        {
            int n = 0;
            foreach (var g in _groups.Values) if (g.Level == level && string.Equals(g.Source, source, StringComparison.OrdinalIgnoreCase)) n += g.Count;
            return n;
        }
    }

    /// <summary>Reads lines added to a text file since the last read; starts over when the file was replaced or shortened.</summary>
    internal sealed class LineTail
    {
        private readonly string _path;
        private readonly long _firstReadLimit;
        private long _offset = -1;
        public bool SkippedStart;

        public LineTail(string path, long firstReadLimit) { _path = path; _firstReadLimit = firstReadLimit; }

        /// <summary>New whole lines, or null when nothing changed. restarted = the file started over (clear what was built from it).</summary>
        public List<string> Read(out bool restarted)
        {
            restarted = false;
            try
            {
                var info = new FileInfo(_path);
                if (!info.Exists) return null;
                long length = info.Length;
                if (_offset < 0 || length < _offset)
                {
                    restarted = _offset >= 0;
                    SkippedStart = length > _firstReadLimit;
                    _offset = SkippedStart ? length - _firstReadLimit : 0;
                }
                if (length == _offset) return restarted ? new List<string>() : null;
                using (var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    stream.Seek(_offset, SeekOrigin.Begin);
                    var buffer = new byte[Math.Min(length - _offset, 8L * 1024 * 1024)];
                    int read = 0;
                    while (read < buffer.Length)
                    {
                        int n = stream.Read(buffer, read, buffer.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    if (read == 0) return null;
                    int lastNewline = Array.LastIndexOf(buffer, (byte)'\n', read - 1, read);
                    if (lastNewline < 0) return null;
                    _offset += lastNewline + 1;
                    return Encoding.UTF8.GetString(buffer, 0, lastNewline).Split('\n').Select(l => l.TrimEnd('\r')).ToList();
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>
    /// The Live page's rows: what the guard saw mods do (live.txt), what mods wrote to the BepInEx log, and runeskald.log's
    /// stages and problems, in the order they came. The same line again right after itself becomes one row with a count.
    /// </summary>
    internal sealed class LiveFeed
    {
        public sealed class Row
        {
            public string Time, Kind, Mod, Text;
            public int Count = 1;
        }

        public const int MaxRows = 500;
        public readonly List<Row> Rows = new List<Row>();
        public int Unseen;

        public void Clear() { Rows.Clear(); Unseen = 0; }

        public void Add(string time, string kind, string mod, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            Row last = Rows.Count > 0 ? Rows[Rows.Count - 1] : null;
            if (last != null && last.Kind == kind && last.Mod == mod && LogDigest.Shape(last.Text) == LogDigest.Shape(text))
            {
                last.Count++;
                last.Text = text;
                last.Time = time;
            }
            else
            {
                Rows.Add(new Row { Time = time, Kind = kind, Mod = mod ?? "", Text = text });
                if (Rows.Count > MaxRows) Rows.RemoveRange(0, Rows.Count - MaxRows);
            }
            Unseen++;
        }

        public void FromLiveFile(string line)
        {
            LiveEvent e = LiveRules.Parse(line);
            if (e != null) Add(e.Time, e.Kind, e.Mod, e.Text);
        }

        /// <summary>A mod's own BepInEx log line ("[Info   :Mod] text"); BepInEx's and Unity's own lines are left out.</summary>
        public void FromBepInEx(string line, string time)
        {
            if (string.IsNullOrEmpty(line) || line[0] != '[') return;
            int colon = line.IndexOf(':'), close = line.IndexOf(']');
            if (colon < 0 || close < colon) return;
            string level = line.Substring(1, colon - 1).Trim(), source = line.Substring(colon + 1, close - colon - 1).Trim(), text = line.Substring(close + 1).Trim();
            if (source == "BepInEx" || source == "Unity Log" || source == "HarmonyX" || text.Length == 0) return;
            string kind = level == "Warning" ? "WARN" : level == "Error" || level == "Fatal" ? "ERROR" : level == "Info" || level == "Message" ? "LOG" : null;
            if (kind != null) Add(time, kind, source, text);
        }

        private static readonly Regex RsLine = new Regex(@"^(\d\d:\d\d:\d\d) \[(\w+)\s*\] (.*)$", RegexOptions.CultureInvariant);

        /// <summary>runeskald.log: stages, errors, alerts, setting problems, synced settings and the end of the session.</summary>
        public void FromRuneskald(string line)
        {
            Match m = RsLine.Match(line ?? "");
            if (!m.Success) return;
            string tag = m.Groups[2].Value, text = m.Groups[3].Value, kind;
            switch (tag)
            {
                case "STAGE": case "SESSION": case "END": kind = "STAGE"; break;
                case "ERROR": case "BREAKER": kind = "ERROR"; break;
                case "ALERT": case "DOUBLE": case "CFG": kind = "ALERT"; break;
                case "SYNC": kind = "INFO"; break;
                default: return;
            }
            Add(m.Groups[1].Value, kind, "", text);
        }

        public static ConsoleColor Color(string kind)
        {
            switch (kind)
            {
                case "NEW": return ConsoleColor.Green;
                case "GONE": return ConsoleColor.DarkGray;
                case "OWNER": return ConsoleColor.Cyan;
                case "ITEM": return ConsoleColor.White;
                case "DATA": return ConsoleColor.Gray;
                case "PATCH": return ConsoleColor.Magenta;
                case "CLASH": case "ERROR": return ConsoleColor.Red;
                case "WARN": case "ALERT": return ConsoleColor.DarkYellow;
                case "STAGE": return ConsoleColor.White;
                case "LOG": return ConsoleColor.DarkGray;
                default: return ConsoleColor.Gray;
            }
        }

        /// <summary>Filter 0 = everything, 1 = what mods did in the world, 2 = problems.</summary>
        public static bool Shown(string kind, int filter)
        {
            if (filter == 1) return kind == "NEW" || kind == "GONE" || kind == "OWNER" || kind == "ITEM" || kind == "DATA" || kind == "PATCH" || kind == "CLASH" || kind == "STAGE";
            if (filter == 2) return kind == "CLASH" || kind == "ERROR" || kind == "WARN" || kind == "ALERT";
            return true;
        }

        public static readonly string[] FilterNames = { "everything", "what mods did in the world", "problems only" };
    }

    /// <summary>
    /// The window's extra pages (keys 2 to 5): what the mods are doing, read from activity.txt and the logs. The status page
    /// (key 1) stays the ScreenModel screen. Built only from files already on disk; nothing is written.
    /// </summary>
    internal sealed class Pages
    {
        public const int Status = 1, Live = 2, Mods = 3, Clashes = 4, Logs = 5, Details = 6, Count = 6;
        public static readonly string[] Titles = { null, "Status", "Live", "Mods", "Clashes", "Logs", "Details" };

        public ActivityDoc Activity = new ActivityDoc();
        public readonly LogDigest BepInExLog = new LogDigest(false);
        public readonly LogDigest GameLog = new LogDigest(true);
        public readonly LiveFeed LiveLog = new LiveFeed();
        public int LiveFilter;
        public bool GameLogSkippedStart { get; set; }
        public int Page = Status;
        private readonly int[] _scroll = new int[Count + 1];

        public int Scroll { get { return _scroll[Page]; } }

        /// <summary>Key handling for pages: returns true when the key was a page or scroll key.</summary>
        public bool Key(ConsoleKey key, int bodyRows)
        {
            int step = Math.Max(1, bodyRows - 1);
            switch (key)
            {
                case ConsoleKey.D1: case ConsoleKey.NumPad1: Page = Status; return true;
                case ConsoleKey.D2: case ConsoleKey.NumPad2: Page = Live; return true;
                case ConsoleKey.D3: case ConsoleKey.NumPad3: Page = Mods; return true;
                case ConsoleKey.D4: case ConsoleKey.NumPad4: Page = Clashes; return true;
                case ConsoleKey.D5: case ConsoleKey.NumPad5: Page = Logs; return true;
                case ConsoleKey.D6: case ConsoleKey.NumPad6: Page = Details; return true;
                case ConsoleKey.Tab: Page = Page % Count + 1; return true;
                case ConsoleKey.F:
                    if (Page != Live) return false;
                    LiveFilter = (LiveFilter + 1) % LiveFeed.FilterNames.Length;
                    _scroll[Live] = 0;
                    return true;
                case ConsoleKey.UpArrow: _scroll[Page] = Math.Max(0, _scroll[Page] - 1); return true;
                case ConsoleKey.DownArrow: _scroll[Page]++; return true;
                case ConsoleKey.PageUp: _scroll[Page] = Math.Max(0, _scroll[Page] - step); return true;
                case ConsoleKey.PageDown: case ConsoleKey.Spacebar: _scroll[Page] += step; return true;
                case ConsoleKey.Home: _scroll[Page] = 0; return true;
                case ConsoleKey.End: _scroll[Page] = int.MaxValue / 2; return true;
            }
            return false;
        }

        public void ResetSession()
        {
            Activity = new ActivityDoc();
            BepInExLog.Clear();
            GameLog.Clear();
            LiveLog.Clear();
            for (int i = 0; i < _scroll.Length; i++) _scroll[i] = 0;
        }

        private static readonly string[] ClashSections =
        {
            "Duplicate registrations", "Game methods several mods change", "Patch order requests that do nothing",
            "Content problems", "Objects and items of removed mods", "Errors by mod",
        };

        public int ClashCount()
        {
            int n = 0;
            foreach (string s in ClashSections) n += s == SharedTitle ? SharedMethods(Activity.Items(s)).Count : Activity.Items(s).Count;
            return n;
        }

        private const string SharedTitle = "Game methods several mods change";
        private static readonly Regex OrderLine = new Regex(@"^(?<m>[^:]+): prefixes run (?<o>.+?)(?<same> \(.+ have the same priority.*\))?$", RegexOptions.CultureInvariant);
        private static readonly Regex StopLine = new Regex(@"^(?<m>[^:]+): (?<who>.+?) can stop the game's own code here; the prefixes and postfixes of (?<rest>.+) still run$", RegexOptions.CultureInvariant);

        /// <summary>
        /// The shared-method lines folded to one line per game method: run order and who can skip the game's code.
        /// A line in another form is kept as written.
        /// </summary>
        public static List<string> SharedMethods(List<string> items)
        {
            var order = new List<string>();
            var byMethod = new Dictionary<string, KeyValuePair<string, List<string>>>(StringComparer.Ordinal);
            var other = new List<string>();
            foreach (string item in items)
            {
                Match o = OrderLine.Match(item), s = StopLine.Match(item);
                string method = o.Success ? o.Groups["m"].Value : s.Success ? s.Groups["m"].Value : null;
                if (method == null) { other.Add(item); continue; }
                if (!byMethod.ContainsKey(method)) { byMethod[method] = new KeyValuePair<string, List<string>>(null, new List<string>()); order.Add(method); }
                var entry = byMethod[method];
                if (o.Success) byMethod[method] = new KeyValuePair<string, List<string>>(o.Groups["o"].Value.Replace(", then ", " > ") + (o.Groups["same"].Success ? " (same priority: load order decides)" : ""), entry.Value);
                if (s.Success) entry.Value.Add(s.Groups["who"].Value);
            }
            var result = new List<string>();
            foreach (string m in order)
            {
                var e = byMethod[m];
                var parts = new List<string>();
                if (e.Key != null) parts.Add("runs " + e.Key);
                if (e.Value.Count > 0) parts.Add("can skip the game's code: " + string.Join(", ", e.Value.ToArray()));
                result.Add(m + " - " + string.Join("; ", parts.ToArray()));
            }
            result.AddRange(other);
            return result;
        }

        /// <summary>The tab line under the header: each page with a short count.</summary>
        public string TabLine()
        {
            var parts = new List<string>();
            for (int p = 1; p <= Count; p++)
            {
                string badge = "";
                if (p == Live && LiveLog.Unseen > 0 && Page != Live) badge = " (" + (LiveLog.Unseen > 99 ? "99+" : LiveLog.Unseen.ToString(CultureInfo.InvariantCulture)) + " new)";
                if (p == Clashes) { int c = ClashCount(); if (c > 0) badge = " (" + c + ")"; }
                if (p == Logs)
                {
                    int e = BepInExLog.Errors + GameLog.Errors, w = BepInExLog.Warnings + GameLog.Warnings;
                    if (e + w > 0) badge = " (" + (e > 0 ? e + " err" + (w > 0 ? ", " : "") : "") + (w > 0 ? w + " warn" : "") + ")";
                }
                string name = "[" + p + "] " + Titles[p] + badge;
                parts.Add(p == Page ? ">" + name + "<" : " " + name + " ");
            }
            return string.Join("", parts.ToArray());
        }

        /// <summary>The body of the current page (not the status page), before scrolling.</summary>
        public List<ScreenLine> Body(int width, List<ModRow> mods)
        {
            var lines = new List<ScreenLine>();
            switch (Page)
            {
                case Live: LivePage(lines, width); break;
                case Mods: ModsPage(lines, width, mods); break;
                case Clashes: ClashesPage(lines, width); break;
                case Logs: LogsPage(lines, width); break;
                case Details: DetailsPage(lines, width); break;
            }
            return lines;
        }

        /// <summary>Header, tab line, the page body scrolled to fit, and footer: exactly width x height lines.</summary>
        public List<ScreenLine> Render(int width, int height, string header, List<ModRow> mods, string footerNote)
        {
            width = Math.Max(40, width);
            height = Math.Max(12, height);
            var lines = new List<ScreenLine>();
            Action<string, ConsoleColor> add = (t, c) => lines.Add(new ScreenLine { Text = ScreenModel.Fit(t, width), Color = c });
            add(header, ConsoleColor.White);
            add(" " + TabLine(), ConsoleColor.Cyan);
            add(new string('-', width - 1), ConsoleColor.DarkGray);
            const int footerRows = 3;
            int rows = height - lines.Count - footerRows;
            List<ScreenLine> body = Body(width, mods);
            int max = Math.Max(0, body.Count - rows);
            if (_scroll[Page] > max) _scroll[Page] = max;
            int start = _scroll[Page];
            for (int i = start; i < body.Count && i < start + rows; i++) add(body[i].Text, body[i].Color);
            while (lines.Count < height - footerRows) add("", ConsoleColor.Gray);
            add(new string('-', width - 1), ConsoleColor.DarkGray);
            string where = body.Count > rows ? " lines " + (start + 1) + "-" + Math.Min(body.Count, start + rows) + " of " + body.Count + "  " : " ";
            add(where + (footerNote ?? (Activity.ReadLine != null ? Activity.ReadLine.Split('.')[0] : "activity.txt not written yet: it is read at the main menu and in the world")), ConsoleColor.Gray);
            if (Page == Live) LiveLog.Unseen = 0;
            add(" [1-6] or [Tab] pages  [Up/Down/PgUp/PgDn] scroll" + (Page == Live ? "  [F] filter" : "") + "  [Esc] status  [R] report  [Q] close", ConsoleColor.White);
            return lines;
        }

        private static void Head(List<ScreenLine> lines, string text)
        {
            if (lines.Count > 0) lines.Add(new ScreenLine { Text = "", Color = ConsoleColor.Gray });
            lines.Add(new ScreenLine { Text = " " + text, Color = ConsoleColor.White });
        }

        private static void Item(List<ScreenLine> lines, string text, int width, ConsoleColor color)
        {
            foreach (string row in ScreenModel.Wrap("   ", text, width - 1, 6)) lines.Add(new ScreenLine { Text = row, Color = color });
        }

        private static void Plain(List<ScreenLine> lines, string text, ConsoleColor color)
        {
            lines.Add(new ScreenLine { Text = text, Color = color });
        }

        /// <summary>"Runeskald 1.1.4" -> "Runeskald": the version is the last word when it starts with a digit.</summary>
        public static string BaseName(string nameVersion)
        {
            string s = (nameVersion ?? "").Trim();
            int space = s.LastIndexOf(' ');
            return space > 0 && char.IsDigit(s[space + 1]) ? s.Substring(0, space) : s;
        }

        private static readonly Regex Parens = new Regex(@"\s*\([^)]*\)", RegexOptions.CultureInvariant);
        private static readonly Regex LeadNumber = new Regex(@"^(\d+)", RegexOptions.CultureInvariant);

        /// <summary>"1 effect (A), 2 items (B, C)" -> "1 effect, 2 items".</summary>
        public static string ContentShort(string text) { return text == null ? "" : Parens.Replace(text, ""); }

        private static string Num(Dictionary<string, string> d, string name, string unit)
        {
            string v;
            if (!d.TryGetValue(name, out v)) return "-";
            Match m = LeadNumber.Match(v);
            return m.Success ? m.Groups[1].Value + unit : "-";
        }

        public sealed class ModLine
        {
            public string Name, Status, Start, Patches, Settings, Commands, Adds;
            public int Warn, Err, StartMs;
        }

        /// <summary>One row per mod with the facts of activity.txt and the BepInEx log.</summary>
        public List<ModLine> ModTable(List<ModRow> mods)
        {
            var patches = Activity.ByMod("Harmony patches per mod");
            var settings = Activity.ByMod("Settings per mod");
            var content = Activity.ByMod("Content added by mods");
            var commands = Activity.ByMod("Console commands added by mods");
            var errorsByMod = Activity.ByMod("Errors by mod");
            var start = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string item in Activity.Items("Start-up time per mod"))
            {
                // "3. Name 1.0.0: 19 ms"
                int dot = item.IndexOf(". ", StringComparison.Ordinal);
                int colon = item.LastIndexOf(": ", StringComparison.Ordinal);
                if (dot <= 0 || colon <= dot) continue;
                Match m = LeadNumber.Match(item.Substring(colon + 2));
                if (m.Success) start[BaseName(item.Substring(dot + 2, colon - dot - 2))] = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            }
            var names = new List<KeyValuePair<string, string>>(); // base name, status
            foreach (var m in mods ?? new List<ModRow>()) names.Add(new KeyValuePair<string, string>(BaseName(m.NameVersion), m.Status));
            if (names.Count == 0) foreach (string n in start.Keys) names.Add(new KeyValuePair<string, string>(n, "?"));
            var result = new List<ModLine>();
            foreach (var n in names)
            {
                string cmds;
                int ms;
                var row = new ModLine
                {
                    Name = n.Key,
                    Status = n.Value,
                    StartMs = start.TryGetValue(n.Key, out ms) ? ms : -1,
                    Patches = Num(patches, n.Key, ""),
                    Settings = Num(settings, n.Key, ""),
                    Commands = commands.TryGetValue(n.Key, out cmds) ? cmds.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries).Length.ToString(CultureInfo.InvariantCulture) : "-",
                    Adds = content.ContainsKey(n.Key) ? ContentShort(content[n.Key]) : "",
                    Warn = BepInExLog.Count(n.Key, "WARN"),
                    Err = BepInExLog.Count(n.Key, "ERROR"),
                };
                string e;
                if (errorsByMod.TryGetValue(n.Key, out e)) { Match m = LeadNumber.Match(e); if (m.Success) row.Err = Math.Max(row.Err, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)); }
                row.Start = row.StartMs >= 0 ? row.StartMs + " ms" : "-";
                result.Add(row);
            }
            return result;
        }

        private void LivePage(List<ScreenLine> lines, int width)
        {
            var rows = LiveLog.Rows.Where(r => LiveFeed.Shown(r.Kind, LiveFilter)).Reverse().ToList();
            Plain(lines, " Newest first. Showing " + LiveFeed.FilterNames[LiveFilter] + " ([F] to change)." + (ClashCount() > 0 ? " Mods already sharing game methods: page 4." : ""), ConsoleColor.DarkGray);
            if (rows.Count == 0)
            {
                Plain(lines, LiveLog.Rows.Count == 0 ? " Nothing yet. Mod actions show here while you play: building and removing mod objects, owner changes, mod items,"
                    : " Nothing of this kind yet.", ConsoleColor.DarkGray);
                if (LiveLog.Rows.Count == 0) Plain(lines, " values mods set on your character, patches added during play, clashes, and what mods write to the BepInEx log.", ConsoleColor.DarkGray);
                return;
            }
            int modWidth = Math.Min(22, Math.Max(6, rows.Max(r => r.Mod.Length) + 1));
            foreach (var r in rows)
            {
                string prefix = " " + (string.IsNullOrEmpty(r.Time) ? "--:--:--" : r.Time) + " " + r.Kind.PadRight(6) + (r.Mod.Length > modWidth - 1 ? r.Mod.Substring(0, modWidth - 2) + "~" : r.Mod).PadRight(modWidth);
                string text = r.Text + (r.Count > 1 ? "  (x" + r.Count + ")" : "");
                foreach (string row in ScreenModel.Wrap(prefix, text, width - 1, 2)) lines.Add(new ScreenLine { Text = row, Color = LiveFeed.Color(r.Kind) });
            }
        }

        private void ModsPage(List<ScreenLine> lines, int width, List<ModRow> mods)
        {
            List<ModLine> table = ModTable(mods);
            if (table.Count == 0) { Plain(lines, " Waiting for BepInEx to load the mods...", ConsoleColor.DarkGray); return; }
            int nameWidth = Math.Min(30, Math.Max(12, table.Max(r => r.Name.Length) + 1));
            Func<string, int, string> col = (s, w) => (s ?? "").Length >= w ? (s ?? "").Substring(0, w - 1) + " " : (s ?? "").PadRight(w);
            Func<string, int, string> right = (s, w) => (s ?? "").PadLeft(w - 1) + " ";
            Plain(lines, " " + col("Mod", nameWidth) + col("Status", 8) + right("Start", 9) + right("Patches", 9) + right("Settings", 10) + right("Cmds", 6) + right("Warn", 6) + right("Err", 5) + " Adds to the game", ConsoleColor.White);
            int slowest = table.Max(r => r.StartMs);
            foreach (var r in table.OrderBy(r => r.Err > 0 ? 0 : r.Warn > 0 ? 1 : 2).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
            {
                ConsoleColor c = r.Err > 0 || r.Status == "FAILED" ? ConsoleColor.Red : r.Warn > 0 || (r.Status != "OK" && r.Status != "?") ? ConsoleColor.DarkYellow : ConsoleColor.Gray;
                string start = r.Start + (r.StartMs > 0 && r.StartMs == slowest && table.Count > 1 ? "*" : "");
                Plain(lines, " " + col(r.Name, nameWidth) + col(r.Status, 8) + right(start, 9) + right(r.Patches, 9) + right(r.Settings, 10) + right(r.Commands, 6)
                    + right(r.Warn > 0 ? r.Warn.ToString(CultureInfo.InvariantCulture) : "-", 6) + right(r.Err > 0 ? r.Err.ToString(CultureInfo.InvariantCulture) : "-", 5) + " " + r.Adds, c);
            }
            int total = table.Where(r => r.StartMs > 0).Sum(r => r.StartMs);
            if (total > 0) Plain(lines, " Start-up total " + total + " ms" + (slowest > 0 ? ", * slowest" : "") + ". Warn/Err: this session's BepInEx log lines (page 5).", ConsoleColor.DarkGray);

            var keys = new List<string>();
            foreach (var kv in Activity.ByMod("Settings per mod"))
            {
                int at = kv.Value.IndexOf("; keys: ", StringComparison.Ordinal);
                if (at >= 0) keys.Add(kv.Key + ": " + kv.Value.Substring(at + 8));
            }
            Head(lines, "Keys mods use");
            if (keys.Count == 0) Item(lines, "no key settings found", width, ConsoleColor.DarkGray);
            foreach (string k in keys) Item(lines, k, width, ConsoleColor.Gray);

            Head(lines, "Synced settings (Runeskald)");
            List<string> sync = Activity.Items("Synced settings");
            if (sync.Count == 0) Item(lines, "none in this session", width, ConsoleColor.DarkGray);
            foreach (string s in sync) Item(lines, s, width, ConsoleColor.Gray);

            Head(lines, "Mod content in use (carried, loaded around you)");
            List<string> used = Activity.Items("Mod content in use");
            if (used.Count == 0) Item(lines, "none seen yet", width, ConsoleColor.DarkGray);
            foreach (string s in used) Item(lines, s, width, ConsoleColor.Gray);
        }

        private void ClashesPage(List<ScreenLine> lines, int width)
        {
            if (Activity.Sections.Count == 0) { Plain(lines, " activity.txt is not written yet: it is read at the main menu and 10 s after you enter a world.", ConsoleColor.DarkGray); return; }
            Plain(lines, " Where mods meet. Usually fine; look here first when two mods misbehave together.", ConsoleColor.DarkGray);
            foreach (string title in ClashSections)
            {
                var section = Activity.Sections.FirstOrDefault(s => s.Key.StartsWith(title, StringComparison.Ordinal));
                if (section.Key == null) continue;
                List<string> items = Activity.Items(title);
                if (title == SharedTitle) items = SharedMethods(items);
                Head(lines, (title == SharedTitle ? "Game methods several mods change" : section.Key) + (items.Count > 0 ? " (" + items.Count + ")" : ""));
                if (items.Count == 0) { Item(lines, "none", width, ConsoleColor.DarkGray); continue; }
                ConsoleColor c = title == "Errors by mod" || title == "Content problems" || title == "Duplicate registrations" ? ConsoleColor.Yellow : ConsoleColor.Gray;
                foreach (string item in items) Item(lines, item, width, c);
            }
        }

        private void LogsPage(List<ScreenLine> lines, int width)
        {
            DigestBlock(lines, width, "BepInEx log (LogOutput.log)", BepInExLog, false);
            DigestBlock(lines, width, "Game log (Player.log, the game's own lines)", GameLog, GameLogSkippedStart);
        }

        private static void DigestBlock(List<ScreenLine> lines, int width, string title, LogDigest d, bool skipped)
        {
            Head(lines, title + ": " + d.Errors + (d.Errors == 1 ? " error, " : " errors, ") + d.Warnings + (d.Warnings == 1 ? " warning" : " warnings")
                + (skipped ? " (only the last part of a long log is read)" : ""));
            var groups = d.Groups.OrderBy(g => g.Level == "ERROR" ? 0 : 1).ThenByDescending(g => g.Count).ThenByDescending(g => g.LastSeen).ToList();
            if (groups.Count == 0) { Item(lines, "none this session", width, ConsoleColor.DarkGray); return; }
            foreach (var g in groups)
            {
                string prefix = "   " + (g.Count + "x").PadLeft(5) + " " + g.Level.PadRight(6) + g.Source + ": ";
                foreach (string row in ScreenModel.Wrap(prefix, g.Text, width - 1, 3))
                    lines.Add(new ScreenLine { Text = row, Color = g.Level == "ERROR" ? ConsoleColor.Red : ConsoleColor.DarkYellow });
            }
        }

        private void DetailsPage(List<ScreenLine> lines, int width)
        {
            if (Activity.Sections.Count == 0) { Plain(lines, " activity.txt is not written yet: it is read at the main menu and 10 s after you enter a world.", ConsoleColor.DarkGray); return; }
            Plain(lines, " Everything in activity.txt, as the guard wrote it.", ConsoleColor.DarkGray);
            foreach (var s in Activity.Sections)
            {
                Head(lines, s.Key);
                bool none = s.Value.Count == 1 && ActivityDoc.IsNone(s.Value[0]);
                foreach (string item in s.Value) Item(lines, item, width, none ? ConsoleColor.DarkGray : ConsoleColor.Gray);
            }
        }
    }
}
