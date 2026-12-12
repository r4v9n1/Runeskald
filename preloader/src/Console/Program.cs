using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using RuneskaldPreloader.Shared;
using Con = System.Console;

namespace RuneskaldPreloader.Console
{
    /// <summary>File names only the window used to hand over; the window is not part of the package since 1.2.3.</summary>
    internal static class WindowNames
    {
        public const string ScanResultFile = "scan-result.txt";
        /// <summary>A window whose game closed writes its pid here; the next game hands itself to that window.</summary>
        public const string WindowFile = "window.txt";
        public const string HandoffFile = "window-handoff.txt";
    }

    /// <summary>
    /// The Runeskald Preloader window (not in the package since 1.2.3; kept with its tests). Started by the preloader part with the game's process id. It checks mod files against
    /// the game version (once, cached), then shows runeskald.log as a clean status screen until the game closes.
    /// Closing this window does not touch the game.
    /// </summary>
    internal static class Program
    {
        [DllImport("kernel32.dll")] private static extern bool FreeConsole();
        [DllImport("kernel32.dll")] private static extern bool AllocConsole();
        [DllImport("kernel32.dll")] private static extern uint GetConsoleProcessList(uint[] list, uint count);
        [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int which);
        [DllImport("kernel32.dll")] private static extern bool SetStdHandle(int which, IntPtr handle);
        [DllImport("kernel32.dll")] private static extern uint GetFileType(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        private const int StdInput = -10, StdOutput = -11, StdError = -12;
        private const uint FileTypeChar = 2, GenericRead = 0x80000000, GenericWrite = 0x40000000, FileShareRead = 1, FileShareWrite = 2, OpenExisting = 3;
        private static bool _keysWork = true;

        private static string _bepinex;
        private static string _managed;
        private static int _pid;
        private static string _footer;
        private static ScanResult _scan;
        private static Pages _pages = new Pages();
        private static LineTail _bepTail, _gameTail, _rsTail, _liveTail;
        private static DateTime _activityTime;
        private static long _activityLength = -1;
        private static int _bodyRows = 20;
        private static readonly object ScanGate = new object();

        private static int Main(string[] args)
        {
            var options = ParseArgs(args);
            string value;
            if (options.TryGetValue("render-once", out value)) return RenderOnce(value, options);

            OwnConsole();
            _bepinex = options.TryGetValue("bepinex", out value) ? value : null;
            _managed = options.TryGetValue("managed", out value) ? value : null;
            _pid = options.TryGetValue("pid", out value) ? int.Parse(value) : 0;
            if (string.IsNullOrEmpty(_bepinex) || !Directory.Exists(_bepinex))
            {
                Con.WriteLine("Runeskald Preloader window: start the game to use it (it is opened by the preloader part).");
                Thread.Sleep(5000);
                return 1;
            }
            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { }
            string core = Path.Combine(_bepinex, "core");
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                string file = Path.Combine(core, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(file) ? Assembly.LoadFrom(file) : null;
            };
            if (!options.ContainsKey("noscan") && !string.IsNullOrEmpty(_managed)) StartScan(core);
            int result = Watch();
            try { File.Delete(DataPath(WindowNames.WindowFile)); } catch (Exception) { }
            return result;
        }

        private static Dictionary<string, string> ParseArgs(string[] args)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal)) continue;
                string key = args[i].Substring(2);
                string val = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : "";
                d[key] = val;
            }
            return d;
        }

        /// <summary>The game may have a BepInEx console that this process shares: take a window of its own.</summary>
        private static void OwnConsole()
        {
            try
            {
                // The window needs a console of its own with real keyboard and screen handles: a shared console
                // (the game started from a terminal) or redirected handles (a launcher that captures output)
                // would make key reads throw and mix our screen into someone else's.
                var list = new uint[8];
                bool shared = GetConsoleProcessList(list, 8) > 1;
                bool redirected = GetFileType(GetStdHandle(StdInput)) != FileTypeChar || GetFileType(GetStdHandle(StdOutput)) != FileTypeChar;
                if (shared || redirected)
                {
                    FreeConsole();
                    AllocConsole();
                    IntPtr input = CreateFile("CONIN$", GenericRead | GenericWrite, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                    IntPtr output = CreateFile("CONOUT$", GenericRead | GenericWrite, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                    SetStdHandle(StdInput, input);
                    SetStdHandle(StdOutput, output);
                    SetStdHandle(StdError, output);
                }
            }
            catch (Exception) { }
            try
            {
                Con.Title = Names.DisplayName;
                Con.OutputEncoding = new UTF8Encoding(false);
                Con.BackgroundColor = ConsoleColor.Black;
                Con.CursorVisible = false;
                if (Con.WindowWidth < 100 && Con.LargestWindowWidth >= 110) Con.WindowWidth = 110;
                if (Con.WindowHeight < 30 && Con.LargestWindowHeight >= 34) Con.WindowHeight = 34;
                Con.Clear();
            }
            catch (Exception) { }
        }

        private static void StartScan(string core)
        {
            var thread = new Thread(() =>
            {
                try
                {
                    string data = Path.Combine(_bepinex, Names.DataFolder);
                    ScanResult r = RunScan(_managed, core, Path.Combine(_bepinex, "plugins"), Path.Combine(data, "scan-cache.txt"));
                    lock (ScanGate) _scan = r;
                    var lines = new List<string> { "pid=" + _pid };
                    foreach (var p in r.Problems) lines.Add("problem\t" + p.File + "\t" + p.Text.Replace('\t', ' '));
                    lines.Add("summary\t" + r.Summary() + (r.FromCache ? "" : " (" + (r.Milliseconds / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s)"));
                    lines.Add("end");
                    Directory.CreateDirectory(data);
                    string tmp = Path.Combine(data, WindowNames.ScanResultFile + ".tmp");
                    string final = Path.Combine(data, WindowNames.ScanResultFile);
                    File.WriteAllLines(tmp, lines.ToArray(), new UTF8Encoding(false));
                    if (File.Exists(final)) File.Delete(final);
                    File.Move(tmp, final);
                }
                catch (Exception e)
                {
                    _footer = "Mod check could not run: " + e.GetType().Name;
                }
            });
            thread.IsBackground = true;
            thread.Priority = ThreadPriority.BelowNormal;
            thread.Start();
        }

        // Kept apart so Mono.Cecil loads only after the resolver above is in place.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static ScanResult RunScan(string managed, string core, string plugins, string cache)
        {
            return Scanner.RunCached(managed, core, plugins, cache);
        }

        private static int Watch()
        {
            string logPath = Path.Combine(_bepinex, Names.LogFile);
            var model = new ScreenModel();
            var reader = new LogFollower(logPath);
            ResetPages();
            int tick = 0;
            DateTime started = DateTime.Now;
            DateTime gameGoneAt = DateTime.MinValue;
            bool keepOpen = false;
            string lastDrawn = null;
            int lastWidth = 0, lastHeight = 0;
            while (true)
            {
                bool changed = reader.Poll(model);
                bool gameAlive = GameAlive();
                if (!gameAlive && gameGoneAt == DateTime.MinValue)
                {
                    gameGoneAt = DateTime.Now;
                    reader.Poll(model);
                    if (!model.Ended)
                    {
                        AppendEnd(logPath, "Game stopped without a normal quit (crash or forced close) - see the BepInEx log");
                        reader.Poll(model);
                    }
                    keepOpen = false;
                    _footer = ClosedFooter(CloseAfterGameExitSeconds);
                    try { Directory.CreateDirectory(DataPath("")); File.WriteAllText(DataPath(WindowNames.WindowFile), Process.GetCurrentProcess().Id.ToString()); } catch (Exception) { }
                    changed = true;
                }
                else if (gameGoneAt != DateTime.MinValue && TakeHandoff())
                {
                    model = new ScreenModel();
                    reader = new LogFollower(logPath);
                    ResetPages();
                    started = DateTime.Now;
                    gameGoneAt = DateTime.MinValue;
                    keepOpen = false;
                    lastWidth = 0;
                    continue;
                }
                // The extra pages read their files once a second, and only what was added or changed.
                if (tick++ % 4 == 0 && RefreshPages() && _pages.Page != Pages.Status) changed = true;
                ConsoleKey? pressed = null;
                if (_keysWork)
                {
                    try { if (Con.KeyAvailable) pressed = Con.ReadKey(true).Key; }
                    catch (InvalidOperationException) { _keysWork = false; _footer = "Keys do not work in this window (no keyboard input); close it with the X button."; changed = true; }
                }
                if (gameGoneAt != DateTime.MinValue && !keepOpen)
                {
                    // Closes by itself a while after the game ends; any key keeps it open.
                    int left = CloseAfterGameExitSeconds - (int)(DateTime.Now - gameGoneAt).TotalSeconds;
                    if (pressed.HasValue) { keepOpen = true; _footer = "Game closed. The window stays open: [S] save logs  [Q] close  (starting the game again reuses this window)"; changed = true; }
                    else if (left <= 0) return 0;
                    else _footer = ClosedFooter(left);
                }
                if (pressed.HasValue)
                {
                    var key = pressed.Value;
                    if (!HandleKey(key, model, logPath)) return 0;
                    changed = true;
                }

                int w, h;
                try { w = Con.WindowWidth; h = Con.WindowHeight; } catch (Exception) { w = 110; h = 34; }
                string clock = DateTime.Now.ToString("HH:mm:ss");
                if (changed || clock != lastDrawn || w != lastWidth || h != lastHeight)
                {
                    TimeSpan up = DateTime.Now - started;
                    string upText = ((int)up.TotalHours).ToString("00") + ":" + up.ToString("mm\\:ss");
                    _bodyRows = Math.Max(1, h - 6);
                    Draw(_pages.Page == Pages.Status ? model.Render(w, h, clock, upText, _footer)
                        : _pages.Render(w, h, model.Header(w, clock, upText), model.Mods, _footer), w != lastWidth || h != lastHeight);
                    lastDrawn = clock; lastWidth = w; lastHeight = h;
                }
                Thread.Sleep(250);
            }
        }

        /// <summary>Seconds the window stays after the game ends, unless a key is pressed.</summary>
        internal const int CloseAfterGameExitSeconds = 120;

        internal static string ClosedFooter(int secondsLeft)
        {
            return "Game closed. This window closes in " + (secondsLeft / 60) + ":" + (secondsLeft % 60).ToString("00") + " - press any key to keep it open.  [S] save logs  [Q] close";
        }

        private static void ResetPages()
        {
            int page = _pages.Page;
            _pages = new Pages { Page = page };
            _bepRead = false;
            _bepTail = new LineTail(Path.Combine(_bepinex, "LogOutput.log"), 4L * 1024 * 1024);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _gameTail = new LineTail(Path.Combine(Path.Combine(Path.Combine(Path.Combine(Path.GetDirectoryName(local), "LocalLow"), "IronGate"), "Valheim"), "Player.log"), 2L * 1024 * 1024);
            _rsTail = new LineTail(Path.Combine(_bepinex, Names.LogFile), 1024 * 1024);
            _liveTail = new LineTail(DataPath(LiveRules.File), LiveRules.MaxFileBytes + 1024);
            _activityLength = -1;
        }

        /// <summary>Reads activity.txt when it changed and the lines added to the two logs; true when anything new came in.</summary>
        private static bool RefreshPages()
        {
            bool any = false;
            try
            {
                var info = new FileInfo(DataPath(Names.ActivityFile));
                if (info.Exists && (info.LastWriteTimeUtc != _activityTime || info.Length != _activityLength))
                {
                    _activityTime = info.LastWriteTimeUtc;
                    _activityLength = info.Length;
                    using (var s = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var r = new StreamReader(s, Encoding.UTF8)) _pages.Activity = ActivityDoc.Parse(r.ReadToEnd());
                    any = true;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            bool restarted;
            List<string> rs = _rsTail.Read(out restarted);
            if (restarted) _pages.LiveLog.Clear();
            if (rs != null) { foreach (string l in rs) _pages.LiveLog.FromRuneskald(l); any = true; }
            List<string> live = _liveTail.Read(out restarted);
            if (live != null) { foreach (string l in live) _pages.LiveLog.FromLiveFile(l); any = true; }
            bool first = !_bepRead;
            any |= Feed(_bepTail, _pages.BepInExLog, first ? null : DateTime.Now.ToString("HH:mm:ss"));
            _bepRead = true;
            any |= Feed(_gameTail, _pages.GameLog, null);
            _pages.GameLogSkippedStart = _gameTail.SkippedStart;
            return any;
        }

        private static bool _bepRead;

        /// <summary>New log lines into a digest; BepInEx lines also go to the Live page (time null = read at start, time not known).</summary>
        private static bool Feed(LineTail tail, LogDigest digest, string liveTime)
        {
            bool restarted;
            List<string> lines = tail.Read(out restarted);
            if (restarted) digest.Clear();
            if (lines == null) return restarted;
            bool live = digest == _pages.BepInExLog;
            foreach (string l in lines)
            {
                digest.Add(l);
                if (live) _pages.LiveLog.FromBepInEx(l, liveTime);
            }
            return true;
        }

        private static string DataPath(string file)
        {
            return Path.Combine(Path.Combine(_bepinex, Names.DataFolder), file);
        }

        /// <summary>A new game asked this window to show its session: take its pid and start its mod check.</summary>
        private static bool TakeHandoff()
        {
            string handoff = DataPath(WindowNames.HandoffFile);
            try
            {
                if (!File.Exists(handoff)) return false;
                string[] lines = File.ReadAllLines(handoff);
                int pid;
                if (lines.Length < 2 || !int.TryParse(lines[0], out pid)) return false;
                File.Delete(DataPath(WindowNames.WindowFile));
                File.Delete(handoff);
                _pid = pid;
                _footer = null;
                lock (ScanGate) _scan = null;
                if (lines[1] == "scan" && !string.IsNullOrEmpty(_managed)) StartScan(Path.Combine(_bepinex, "core"));
                return true;
            }
            catch (Exception) { return false; }
        }

        private static bool GameAlive()
        {
            if (_pid <= 0) return true;
            try
            {
                using (var p = Process.GetProcessById(_pid)) return !p.HasExited;
            }
            catch (Exception) { return false; }
        }

        private static void AppendEnd(string logPath, string text)
        {
            try
            {
                using (var w = new RsLogWriter(logPath)) w.Write(RsTags.End, text);
            }
            catch (Exception) { }
        }

        private static List<string> ScanLines(ScanResult scan)
        {
            if (scan == null) return new List<string> { "(not run in this window: it is off in the settings or still running)" };
            var lines = new List<string>
            {
                scan.Summary() + (scan.FromCache ? " (from cache: no file changed since the last check)" : ""),
                "game references " + scan.GameRefs + ", Harmony targets " + scan.HarmonyTargets + ", name lookups " + scan.NameLookups,
            };
            foreach (var p in scan.Problems) lines.Add("  " + p.File + ": " + p.Text);
            return lines;
        }

        private static bool HandleKey(ConsoleKey key, ScreenModel model, string logPath)
        {
            if (key == ConsoleKey.Escape && _pages.Page != Pages.Status) { _pages.Page = Pages.Status; return true; }
            if (_pages.Key(key, _bodyRows)) return true;
            switch (key)
            {
                case ConsoleKey.Q:
                case ConsoleKey.Escape:
                    return false;
                case ConsoleKey.R:
                    try
                    {
                        ScanResult scan;
                        lock (ScanGate) scan = _scan;
                        string path = Report.Write(_bepinex, DateTime.Now, ScanLines(scan));
                        _footer = "Report saved: " + Report.Private(path) + " (opening it)";
                        Open(path);
                    }
                    catch (Exception e) { _footer = "Report failed: " + e.Message; }
                    break;
                case ConsoleKey.S:
                    SaveLogs(logPath);
                    break;
                case ConsoleKey.L:
                    Open(logPath);
                    break;
                case ConsoleKey.A:
                    Open(Path.Combine(Path.Combine(_bepinex, Names.DataFolder), Names.ActivityFile));
                    break;
                case ConsoleKey.B:
                    Open(Path.Combine(_bepinex, "LogOutput.log"));
                    break;
                case ConsoleKey.C:
                    Open(Path.Combine(_bepinex, "config"));
                    break;
            }
            return true;
        }

        /// <summary>Copies this session's logs to a dated folder (the next game start replaces them) and opens it.</summary>
        private static void SaveLogs(string logPath)
        {
            try
            {
                string dir = Path.Combine(Path.Combine(Path.Combine(_bepinex, Names.DataFolder), "saved-logs"), DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
                Directory.CreateDirectory(dir);
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var files = new[]
                {
                    logPath,
                    Path.Combine(_bepinex, "LogOutput.log"),
                    Path.Combine(Path.Combine(_bepinex, Names.DataFolder), Names.ActivityFile),
                    Path.Combine(Path.Combine(Path.Combine(Path.Combine(Path.GetDirectoryName(local), "LocalLow"), "IronGate"), "Valheim"), "Player.log"),
                };
                int n = 0;
                foreach (string f in files)
                {
                    if (!File.Exists(f)) continue;
                    using (var src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var dst = File.Create(Path.Combine(dir, Path.GetFileName(f)))) src.CopyTo(dst);
                    n++;
                }
                _footer = n + " logs saved to " + Report.Private(dir);
                Open(dir);
            }
            catch (Exception e) { _footer = "Saving the logs failed: " + e.Message; }
        }

        private static void Open(string path)
        {
            try
            {
                if (!File.Exists(path) && !Directory.Exists(path)) { _footer = "Not found: " + Report.Private(path); return; }
                using (Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })) { }
            }
            catch (Exception e) { _footer = "Could not open " + Path.GetFileName(path) + ": " + e.Message; }
        }

        private static void Draw(List<ScreenLine> lines, bool clear)
        {
            try
            {
                if (clear) { Con.BackgroundColor = ConsoleColor.Black; Con.Clear(); }
                for (int i = 0; i < lines.Count; i++)
                {
                    Con.SetCursorPosition(0, i);
                    Con.ForegroundColor = lines[i].Color;
                    Con.Write(lines[i].Text);
                }
                Con.SetCursorPosition(0, 0);
            }
            catch (Exception) { }
        }

        /// <summary>Test hook: render a runeskald.log once as plain text to standard output.</summary>
        private static int RenderOnce(string logPath, Dictionary<string, string> options)
        {
            var model = new ScreenModel();
            new LogFollower(logPath).Poll(model);
            string w, h;
            int width = options.TryGetValue("width", out w) ? int.Parse(w) : 100;
            int height = options.TryGetValue("height", out h) ? int.Parse(h) : 30;
            string page;
            if (options.TryGetValue("page", out page) && page != "1")
            {
                // Test hook for the extra pages: --page 2..6 with --activity, --live, --bepinex-log and --game-log files.
                var pages = new Pages { Page = int.Parse(page) };
                string file;
                if (options.TryGetValue("activity", out file)) pages.Activity = ActivityDoc.Parse(File.ReadAllText(file));
                if (options.TryGetValue("bepinex-log", out file)) foreach (string l in File.ReadAllLines(file)) pages.BepInExLog.Add(l);
                if (options.TryGetValue("game-log", out file)) foreach (string l in File.ReadAllLines(file)) pages.GameLog.Add(l);
                if (options.TryGetValue("live", out file)) foreach (string l in File.ReadAllLines(file)) pages.LiveLog.FromLiveFile(l);
                if (options.TryGetValue("bepinex-log", out file)) foreach (string l in File.ReadAllLines(file)) pages.LiveLog.FromBepInEx(l, null);
                foreach (string l in File.ReadAllLines(logPath)) pages.LiveLog.FromRuneskald(l);
                foreach (var line in pages.Render(width, height, model.Header(width, "12:00:00", null), model.Mods, null)) Con.WriteLine(line.Text.TrimEnd());
                return 0;
            }
            foreach (var line in model.Render(width, height, "12:00:00", null, null)) Con.WriteLine(line.Text.TrimEnd());
            return 0;
        }
    }
}
