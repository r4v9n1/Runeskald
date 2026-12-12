using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx.Configuration;
using Mono.Cecil;
using Mono.Cecil.Cil;
using RuneskaldPreloader.Console;
using RuneskaldPreloader.Guard;
using RuneskaldPreloader.Shared;

namespace RuneskaldPreloader.Tests
{
    /// <summary>Offline tests. Exit code 0 = all passed. Args: --guard dll --managed dir --core dir --console exe.</summary>
    internal static partial class Program
    {
        private static int _passed, _failed;
        private static string _temp;
        private static Dictionary<string, string> _args;

        private static int Main(string[] args)
        {
            _args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < args.Length; i += 2) _args[args[i].TrimStart('-')] = args[i + 1];
            _temp = Path.Combine(Path.GetTempPath(), "rsp-tests-" + Process.GetCurrentProcess().Id);
            Directory.CreateDirectory(_temp);
            try
            {
                Run("Log line: format and parse round trip", LogLineRoundTrip);
                Run("Log line: folds new lines and caps length", LogLineFold);
                Run("Log writer: rotate, write once, readable while open", LogWriterBasics);
                Run("Log writer: stops at the 5 MB cap with one note", LogWriterCap);
                Run("Cfg text: a BepInEx-written file has no problems", CfgCleanFile);
                Run("Cfg text: skipped line, duplicate, no name", CfgTextProblems);
                Run("Cfg text: refused names stop the file", CfgFatalNames);
                Run("Cfg text: fatal rule agrees with real BepInEx ConfigFile", CfgFatalMatchesBepInEx);
                Run("Cfg values: real ConfigFile rewrites the file at Bind (why the snapshot is needed)", CfgBindRewrites);
                Run("Cfg values: odd values and near-miss names are reported, normal ones are not", CfgValueFindings);
                Run("Cfg values: passwords, tokens and webhooks never reach the log", CfgSecretsHidden);
                Run("Loader messages: every chainloader form", LoaderForms);
                Run("Attribution: frames, sources, ambiguity", AttributionWorks);
                Run("Attribution: summary text", AttributionSummary);
                Run("Screen: statuses, order and alerts", ScreenModelWorks);
                Run("Screen: follower reads whole lines and restarts on a new file", FollowerWorks);
                Run("Window exe: --render-once prints the screen", WindowRenderOnce);
                Run("Report: one file per session, ten kept, end of a huge log", ReportPerSession);
                Run("Shipped DLLs: start no program", NoProgramInDlls);
                Run("Report: user folder is removed", ReportPrivate);
                Run("Scan: the guard DLL matches the game (positive control)", ScanPositive);
                Run("Scan: a renamed game member is caught (negative control)", ScanNegativeMember);
                Run("Scan: a file with damaged code is named and does not stop the check of the others", ScanUnreadableCode);
                Run("Scan: Harmony target and name lookup, present and missing", ScanHarmonyAndLookup);
                Run("Scan: second run comes from the cache", ScanCache);
                RegisterActivityTests();
                RegisterAssetTests();
                RegisterFirewallTests();
                RegisterLoadTimeTests();
                RegisterPatchOrderTests();
                RegisterPagesTests();
                RegisterLiveTests();
            }
            finally
            {
                try { Directory.Delete(_temp, true); } catch (Exception) { }
            }
            System.Console.WriteLine();
            System.Console.WriteLine(_failed == 0 ? "ALL " + _passed + " TESTS PASSED" : _failed + " TESTS FAILED, " + _passed + " passed");
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                System.Console.WriteLine("ok    " + name);
            }
            catch (Exception e)
            {
                _failed++;
                System.Console.WriteLine("FAIL  " + name);
                System.Console.WriteLine("      " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static void True(bool condition, string what)
        {
            if (!condition) throw new Exception("expected: " + what);
        }

        private static void Equal<T>(T expected, T actual, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception(what + ": expected '" + expected + "', got '" + actual + "'");
        }

        private static string Arg(string name)
        {
            string v;
            if (!_args.TryGetValue(name, out v)) throw new Exception("test needs --" + name);
            return v;
        }

        // ---------- log ----------

        private static void LogLineRoundTrip()
        {
            string line = RsLine.Format(new DateTime(2026, 12, 11, 9, 5, 7), "mod", "OK      Some Mod 1.2.3");
            Equal("09:05:07 [MOD    ] OK      Some Mod 1.2.3", line, "format");
            RsLine p;
            True(RsLine.TryParse(line, out p), "parse");
            Equal("09:05:07", p.Time, "time");
            Equal("MOD", p.Tag, "tag");
            Equal("OK      Some Mod 1.2.3", p.Text, "text");
            True(!RsLine.TryParse("random text", out p), "random text is not a line");
            True(RsLine.TryParse(RsLine.Format(DateTime.Now, "SESSION", ""), out p) && p.Tag == "SESSION", "7-letter tag");
        }

        private static void LogLineFold()
        {
            Equal("a b c", RsLine.OneLine("a\r\nb\n\tc"), "folded");
            string longText = new string('x', 1000);
            string folded = RsLine.OneLine(longText);
            Equal(300, folded.Length, "capped length");
            True(folded.EndsWith("...", StringComparison.Ordinal), "ellipsis");
        }

        private static void LogWriterBasics()
        {
            string dir = Path.Combine(_temp, "log1");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "runeskald.log");
            File.WriteAllText(path, "old session\r\n");
            RsLogWriter.Rotate(path);
            True(!File.Exists(path), "old log moved");
            Equal("old session\r\n", File.ReadAllText(Path.Combine(dir, "runeskald.prev.log")), "prev log");
            using (var w = new RsLogWriter(path))
            {
                w.Write("SESSION", "start");
                True(w.WriteOnce("k", "CFG", "first"), "first once");
                True(!w.WriteOnce("k", "CFG", "again"), "second once refused");
                // The window reads while the game holds the file open.
                using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(s))
                {
                    string text = r.ReadToEnd();
                    True(text.Contains("[SESSION] start") && text.Contains("[CFG    ] first") && !text.Contains("again"), "content: " + text);
                }
                // A new session can rotate while a window still has it open.
                RsLogWriter.Rotate(Path.Combine(dir, "none.log"));
            }
            byte[] bytes = File.ReadAllBytes(path);
            True(bytes.Length > 3 && !(bytes[0] == 0xEF && bytes[1] == 0xBB), "no BOM");
        }

        private static void LogWriterCap()
        {
            string path = Path.Combine(_temp, "cap.log");
            string text = new string('y', 250);
            using (var w = new RsLogWriter(path))
            {
                for (int i = 0; i < 30000; i++) w.Write("ERROR", text + i);
            }
            long length = new FileInfo(path).Length;
            True(length < RsLogWriter.SizeCap + 1024, "file stays near the cap, was " + length);
            string last = File.ReadAllLines(path).Last();
            True(last.Contains("runeskald.log is full"), "last line is the cap note: " + last);
        }

        // ---------- cfg text ----------

        private const string CleanCfg = "## Settings file was created by plugin Demo v1.0.0\r\n## Plugin GUID: demo\r\n\r\n[General]\r\n\r\n## How far\r\n# Setting type: Int32\r\n# Default value: 5\r\n# Acceptable value range: From 1 to 100\r\nDistance = 5\r\n\r\n[Look]\r\n\r\nColor = red\r\n";

        private static void CfgCleanFile()
        {
            CfgText t = CfgText.Parse(CleanCfg);
            Equal(0, t.Problems.Count, "problems");
            Equal(2, t.Entries.Count, "entries");
            Equal("5", t.Last[CfgText.KeyOf("General", "Distance")].Value, "value");
        }

        private static void CfgTextProblems()
        {
            CfgText t = CfgText.Parse("[General]\nDistance = 5\nthis is not a setting\nDistance = 7\n= 3\n");
            Equal(3, t.Problems.Count, "problem count");
            True(t.Problems.Any(p => p.Kind == CfgProblemKind.NotASetting && p.Line == 3), "not a setting on line 3");
            True(t.Problems.Any(p => p.Kind == CfgProblemKind.Duplicate && p.Line == 4 && p.Detail == "also on line 2"), "duplicate on line 4");
            True(t.Problems.Any(p => p.Kind == CfgProblemKind.NoName && p.Line == 5), "no name on line 5");
            Equal("7", t.Last[CfgText.KeyOf("General", "Distance")].Value, "last one counts");
            True(!t.Fatal, "not fatal");
            int unused;
            List<string> lines = CfgValues.Lines("demo.cfg", t, new List<BoundSetting>(), out unused);
            True(lines.Any(l => l.Contains("line 3") && l.Contains("BepInEx skips")), "skip wording");
            True(lines.Any(l => l.Contains("set twice") && l.Contains("only the last one counts")), "duplicate wording");
        }

        private static void CfgFatalNames()
        {
            CfgText t = CfgText.Parse("[General]\nIt's = 5\nAfter = 1\n");
            True(t.Fatal, "quote in key is fatal");
            Equal(2, t.Problems[0].Line, "line");
            Equal(0, t.Entries.Count, "parse stops");
            True(CfgText.Parse("[ General ]\nA = 1\n").Fatal, "spaces inside the brackets are fatal");
            True(CfgText.Parse("[A]B]\nA = 1\n").Fatal, "bracket inside a section is fatal");
            True(CfgText.Parse("[General]\nA\tB = 1\n").Fatal, "tab in a key is fatal");
            True(!CfgText.Parse("[General]\nA B = 1\n").Fatal, "inner space is allowed");
        }

        private static void CfgFatalMatchesBepInEx()
        {
            string[] samples = { "[General]\nIt's = 5\n", "[ General ]\nA = 1\n", "[A]B]\nA = 1\n", "[General]\nA\tB = 1\n", "[General]\nA B = 1\n", CleanCfg, "[General]\nx\n= 2\n" };
            for (int i = 0; i < samples.Length; i++)
            {
                string path = Path.Combine(_temp, "fatal" + i + ".cfg");
                File.WriteAllText(path, samples[i]);
                bool bepinexRefuses = false;
                try { new ConfigFile(path, false); }
                catch (ArgumentException) { bepinexRefuses = true; }
                Equal(bepinexRefuses, CfgText.Parse(samples[i]).Fatal, "sample " + i + " fatal agreement");
            }
        }

        private enum Mode { Off, Low, High }

        private const string OddCfg =
            "[General]\n" +
            "Distance = abc\n" +        // not a number
            "Count = 900\n" +            // outside 1..100
            "Mode = 99\n" +              // no such enum value
            "Speed = NaN\n" +            // not a real number
            "Scale = 1.50\n" +           // fine, written differently
            "Enabled = TRUE\n" +         // fine
            "maxcount = 5\n" +           // wrong case of MaxCount
            "Dsitance2 = 4\n" +          // typo of Distance2
            "OldSetting = 1\n" +         // left over, not reported
            "[Other]\n" +
            "Volume = 3\n";              // the mod reads it from [General]

        private static ConfigFile BindOdd(string path)
        {
            var cfg = new ConfigFile(path, false);
            cfg.Bind("General", "Distance", 5, "d");
            cfg.Bind("General", "Count", 10, new ConfigDescription("c", new AcceptableValueRange<int>(1, 100)));
            cfg.Bind("General", "Mode", Mode.Low, "m");
            cfg.Bind("General", "Speed", 1.0f, "s");
            cfg.Bind("General", "Scale", 1.5f, "s");
            cfg.Bind("General", "Enabled", false, "e");
            cfg.Bind("General", "MaxCount", 3, "m");
            cfg.Bind("General", "Distance2", 2, "d");
            cfg.Bind("General", "Volume", 1, "v");
            return cfg;
        }

        private static void CfgBindRewrites()
        {
            string path = Path.Combine(_temp, "bind.cfg");
            File.WriteAllText(path, OddCfg);
            BindOdd(path);
            string after = File.ReadAllText(path);
            True(!after.Contains("Distance = abc"), "the unreadable value is gone from the file after Bind");
            True(after.Contains("Count = 100"), "the out-of-range value was clamped and saved");
        }

        private static void CfgValueFindings()
        {
            string path = Path.Combine(_temp, "odd.cfg");
            File.WriteAllText(path, OddCfg);
            string snapshot = File.ReadAllText(path);
            ConfigFile cfg = BindOdd(path);
            int unused;
            List<string> lines = CfgValues.Lines("odd.cfg", CfgText.Parse(snapshot), CfgBinding.Read(cfg), out unused);
            Action<string, string> has = (key, words) => True(lines.Any(l => l.Contains("] " + key + " ") && l.Contains(words)), key + " line with '" + words + "' in:\n" + string.Join("\n", lines.ToArray()));
            has("Distance", "cannot be read as a whole number; BepInEx ignored it and the mod uses 5");
            has("Count", "outside the allowed values");
            has("Count", "the mod uses 100");
            has("Mode", "not one of the choices (Off, Low, High)");
            has("Speed", "not a real number");
            has("maxcount", "case-sensitive and the mod reads 'MaxCount'");
            has("Dsitance2", "did you mean 'Distance2'");
            has("Volume", "= 3 does nothing: the mod has no such setting in [Other]. It reads Volume from [General] (set to 1 there)");
            has("Volume", "delete it, or move the value to [General] if you meant it");
            True(!lines.Any(l => l.Contains("] Scale ") || l.Contains("] Enabled ") || l.Contains("OldSetting")), "no line for fine values or plain leftovers:\n" + string.Join("\n", lines.ToArray()));
            Equal(7, lines.Count, "line count");
            Equal(1, unused, "unused count");
        }

        private static void CfgSecretsHidden()
        {
            string path = Path.Combine(_temp, "secret.cfg");
            const string text = "[Old]\nServerPassword = hunter22\nWebhookUrl = https://example.invalid/abc123\n[General]\nServerPassword = current99\nApiToken = notanumber7\nmy password is swordfish\n";
            File.WriteAllText(path, text);
            var cfg = new ConfigFile(path, false);
            cfg.Bind("General", "ServerPassword", "", "p");
            cfg.Bind("General", "WebhookUrl", "https://example.invalid/def456", "w");
            cfg.Bind("General", "ApiToken", 5, "t");
            int unused;
            string all = string.Join("\n", CfgValues.Lines("secret.cfg", CfgText.Parse(text), CfgBinding.Read(cfg), out unused).ToArray());
            foreach (string secret in new[] { "hunter22", "current99", "abc123", "def456", "notanumber7", "swordfish" })
                True(all.IndexOf(secret, StringComparison.Ordinal) < 0, secret + " is not in the lines:\n" + all);
            True(all.Contains("[Old] ServerPassword = (hidden) does nothing") && all.Contains("It reads ServerPassword from [General] (set to (hidden) there)"), "the finding itself is still there:\n" + all);
            True(all.Contains("[General] ApiToken = '(hidden)' cannot be read as a whole number"), "unreadable secret value:\n" + all);
            True(!CfgValues.IsSecret("Volume") && !CfgValues.IsSecret("KeyBind") && CfgValues.IsSecret("DiscordWebHook"), "which names count");
        }

        // ---------- loader and attribution ----------

        private static void LoaderForms()
        {
            LoaderEvent e = LoaderMessages.Parse("Error loading [Light My Fire 1.0.3] (r4v9n1.lightmyfire) : Could not load type X");
            True(e != null && e.Outcome == LoaderOutcome.Failed && e.Name == "Light My Fire" && e.Version == "1.0.3" && e.Guid == "r4v9n1.lightmyfire" && e.Reason == "load error: Could not load type X", "error loading");
            e = LoaderMessages.Parse("Could not load [A 1.0.0] (a.guid) because it has missing dependencies: r4v9n1.runeskald (v1.1.0 or newer)");
            True(e != null && e.Outcome == LoaderOutcome.Failed && e.Reason == "missing mod: r4v9n1.runeskald (v1.1.0 or newer)", "missing dependency: " + (e == null ? "" : e.Reason));
            e = LoaderMessages.Parse("Could not load [A 1.0.0] (a.guid) because it is incompatible with: b.guid");
            True(e != null && e.Reason == "cannot run together with: b.guid", "incompatible");
            e = LoaderMessages.Parse("Skipping [A 1.0.0] (a.guid) at BepInEx\\plugins\\x\\A.dll because a duplicate of it was already loaded from BepInEx\\plugins\\y\\A.dll");
            True(e != null && e.Outcome == LoaderOutcome.Duplicate, "duplicate");
            e = LoaderMessages.Parse("Skipping [A 1.0.0] (a.guid) at p because a newer version exists (A 1.1.0 at q)");
            True(e != null && e.Outcome == LoaderOutcome.Duplicate && e.Reason.Contains("older"), "older copy");
            e = LoaderMessages.Parse("Skipping [A 1.0.0] (a.guid) because of process filters (valheim_server)");
            True(e != null && e.Outcome == LoaderOutcome.OtherProgram, "process filter");
            e = LoaderMessages.Parse("Skipping [A 1.0.0] (a.guid) because it has a dependency that was not loaded. See previous errors for details.");
            True(e != null && e.Outcome == LoaderOutcome.Failed, "failed dependency");
            e = LoaderMessages.Parse("Plugin [A 1.0.0] (a.guid) targets a wrong version of BepInEx (6.0.0) and might not work until you update");
            True(e != null && e.Outcome == LoaderOutcome.WrongBepInEx, "wrong BepInEx");
            True(LoaderMessages.Parse("Loading [A 1.0.0] (a.guid)") == null, "normal load line is not an event");
            True(LoaderMessages.Parse("Chainloader started") == null, "other line");
        }

        private static PluginIndex DemoIndex()
        {
            var idx = new PluginIndex();
            idx.AddSource("Light My Fire", "lmf");
            idx.AddNamespace("LightMyFire", "lmf");
            idx.AddNamespace("LightMyFire.Patches", "lmf");
            idx.AddNamespace("CheckMyStuff", "cms");
            idx.AddNamespace("Shared.Util", "lmf");
            idx.AddNamespace("Shared.Util", "cms");
            idx.AddNamespace("TopLevelType", "cms");
            return idx;
        }

        private static void AttributionWorks()
        {
            PluginIndex idx = DemoIndex();
            string where;
            string mono = "NullReferenceException: Object reference not set to an instance of an object\n  at Player.Update () [0x00000] in <abc>:0\n  at LightMyFire.Patches.TorchPatch.Postfix (Player __instance) [0x00010] in <def>:0";
            Equal("lmf", idx.Attribute("Unity Log", mono, out where), "mono frame");
            Equal("LightMyFire.Patches.TorchPatch.Postfix", where, "where");
            string unity = "NullReferenceException: Object reference not set to an instance of an object\nStack trace:\nCheckMyStuff.Panel.Draw () (at <abc>:0)\nUnityEngine.GUI.CallWindowDelegate () (at <x>:0)";
            Equal("cms", idx.Attribute("Unity Log", unity, out where), "unity frame");
            Equal("cms", idx.Attribute("Unity Log", "Boom\nStack trace:\nCheckMyStuff.Panel:Draw ()", out where), "colon frame");
            Equal(null, idx.Attribute("Unity Log", "Boom\n  at (wrapper dynamic-method) Player.DMD<Player::Update>(Player)\n  at Player.Update ()", out where), "game-only and DMD frames");
            Equal(null, idx.Attribute("Unity Log", "x\n  at Shared.Util.Helper.Go ()", out where), "ambiguous namespace");
            Equal("cms", idx.Attribute("Unity Log", "x\n  at TopLevelType.Go ()", out where), "type without namespace");
            Equal("lmf", idx.Attribute("Light My Fire", "my own error text", out where), "by log source");
            Equal(null, idx.Attribute("Unity Log", "plain message without stack", out where), "no stack");
        }

        private static void AttributionSummary()
        {
            Equal("NullReferenceException in A.B.C", PluginIndex.Summary("System.NullReferenceException: Object reference not set\n at A.B.C ()", "A.B.C"), "exception");
            Equal("Could not find the thing", PluginIndex.Summary("Could not find the thing\nmore", null), "plain");
        }

        // ---------- screen ----------

        private static readonly string[] SampleLog =
        {
            "10:00:00 [SESSION] Game started - Runeskald Preloader 0.1.0, BepInEx 5.4.23.6",
            "10:00:00 [STAGE  ] Loading mods",
            "10:00:01 [CFG    ] cool.cfg line 2: setting name 'It's' contains the character ''', which BepInEx does not allow - BepInEx cannot read this file, so its mod will not load. Fix the line or delete the file.",
            "10:00:05 [MOD    ] OK      Alpha 1.0.0",
            "10:00:05 [MOD    ] OK      Zeta Mod 2.0.0",
            "10:00:05 [MOD    ] FAILED  Cool 0.1.0 - missing mod: r4v9n1.runeskald",
            "10:00:05 [MODS   ] Mods loaded: 3 mods - 2 OK, 1 failed",
            "10:00:09 [ERROR  ] Zeta Mod 2.0.0: NullReferenceException in Zeta.Update (details in the BepInEx log)",
            "10:00:09 [MOD    ] ERRORS  Zeta Mod 2.0.0 - 1 error, first: NullReferenceException in Zeta.Update",
            "10:00:12 [STAGE  ] Main menu",
            "10:00:12 [INFO   ] Valheim 0.221.4",
        };

        private static void ScreenModelWorks()
        {
            var m = new ScreenModel();
            foreach (string l in SampleLog) m.Apply(l);
            Equal("Main menu", m.Stage, "stage");
            Equal("Valheim 0.221.4", m.GameVersion, "version");
            Equal(3, m.Mods.Count, "mods");
            ModRow zeta = m.Mods.First(x => x.NameVersion == "Zeta Mod 2.0.0");
            Equal("ERRORS", zeta.Status, "zeta status updated");
            Equal("1 error, first: NullReferenceException in Zeta.Update", zeta.Detail, "zeta detail");
            Equal(2, m.Alerts.Count, "alerts (cfg and error)");
            List<ScreenLine> screen = m.Render(100, 24, "10:00:13", "00:00:13", null);
            Equal(24, screen.Count, "rendered height");
            True(screen.All(s => s.Text.Length == 99), "every line padded to width-1");
            int failed = screen.FindIndex(s => s.Text.Contains("FAILED  Cool 0.1.0"));
            int errors = screen.FindIndex(s => s.Text.Contains("ERRORS  Zeta Mod 2.0.0"));
            int ok = screen.FindIndex(s => s.Text.Contains("OK      Alpha 1.0.0"));
            True(failed > 0 && failed < errors && errors < ok, "problems first: " + failed + " " + errors + " " + ok);
            Equal(ConsoleColor.Red, screen[failed].Color, "failed is red");
            True(screen[0].Text.Contains("MAIN MENU") && screen[0].Text.Contains("10:00:13"), "header");
            m.Apply("10:02:00 [END    ] Game closed normally");
            True(m.Render(100, 24, "x", null, null)[0].Text.Contains("GAME CLOSED"), "header after END");
            List<ScreenLine> small = m.Render(60, 12, "x", null, null);
            Equal(12, small.Count, "small window height");
            List<string> wrapped = ScreenModel.Wrap(" 10:00:00 CFG    ", new string('w', 30) + " " + new string('v', 30) + " " + new string('u', 300), 60, 3);
            Equal(3, wrapped.Count, "wrapped to 3 rows");
            True(wrapped.All(r => r.Length <= 60), "rows fit");
            True(wrapped[2].EndsWith("...", StringComparison.Ordinal) && wrapped[1].StartsWith(new string(' ', 17) + "v", StringComparison.Ordinal), "indent and ellipsis");
            for (int i = 0; i < 40; i++) m.Apply("10:01:00 [CFG    ] line " + i + " " + new string('z', 150));
            List<ScreenLine> busy = m.Render(100, 24, "x", null, null);
            Equal(24, busy.Count, "busy screen keeps its height");
            True(busy.Any(s => s.Text.Contains("earlier lines in runeskald.log")) && busy.Any(s => s.Text.Contains("line 39 ")), "newest shown, older counted");
        }

        private static void FollowerWorks()
        {
            string path = Path.Combine(_temp, "follow.log");
            var model = new ScreenModel();
            var f = new LogFollower(path);
            True(!f.Poll(model), "no file yet");
            File.WriteAllText(path, SampleLog[0] + "\r\n" + SampleLog[3].Substring(0, 20), new UTF8Encoding(false));
            True(f.Poll(model), "first whole line read");
            Equal(0, model.Mods.Count, "half line waits");
            File.AppendAllText(path, SampleLog[3].Substring(20) + "\r\n");
            True(f.Poll(model), "rest read");
            Equal(1, model.Mods.Count, "mod line after completion");
            File.WriteAllText(path, SampleLog[0] + "\r\n");
            f.Poll(model);
            Equal(0, model.Mods.Count, "new shorter file resets the screen");
        }

        private static void WindowRenderOnce()
        {
            string path = Path.Combine(_temp, "render.log");
            File.WriteAllLines(path, SampleLog);
            var psi = new ProcessStartInfo(Arg("console"), "--render-once \"" + path + "\" --width 90 --height 20")
            { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
            using (var p = Process.Start(psi))
            {
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(30000);
                Equal(0, p.ExitCode, "exit code");
                True(output.Contains("RUNESKALD PRELOADER") && output.Contains("FAILED  Cool 0.1.0") && output.Contains("[R] report") && output.Contains("[S] save logs  [Q] close"), "output:\n" + output);
            }
        }

        private static void ReportPrivate()
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string text = Report.Private("path " + profile + "\\AppData\\x and " + profile.Replace('\\', '/') + "/y");
            True(!text.ToLowerInvariant().Contains(profile.ToLowerInvariant()) && text.Contains("%USERPROFILE%\\AppData"), text);
        }

        /// <summary>The report a session keeps: one file per session, the newest ten, only the end of a huge BepInEx log.</summary>
        private static void ReportPerSession()
        {
            string root = Path.Combine(_temp, "report", "BepInEx"), data = Path.Combine(root, Names.DataFolder);
            Directory.CreateDirectory(data);
            Directory.CreateDirectory(Path.Combine(root, "plugins", "Cool"));
            File.WriteAllText(Path.Combine(root, "plugins", "Cool", "Cool.dll"), "x");
            for (int i = 10; i < 22; i++) File.WriteAllText(Path.Combine(data, "report-202601" + i + "-120000.txt"), "old");
            File.WriteAllText(Path.Combine(root, Names.LogFile), "session line");
            var session = new DateTime(2026, 12, 12, 18, 0, 0);
            string first = Report.Write(root, session, null);
            string text = File.ReadAllText(first);
            True(text.Contains("session line") && text.Contains("plugins/Cool/Cool.dll  1 bytes") && text.Contains("(not written yet") && text.Contains("(no LogOutput.log)"), text);
            True(!text.Contains("Mod check"), "no mod check section without a check");
            File.WriteAllText(Path.Combine(data, Names.ActivityFile), "activity body");
            // The game still has the BepInEx log open for writing while the report reads it.
            using (var s = new FileStream(Path.Combine(root, "LogOutput.log"), FileMode.Create, FileAccess.Write, FileShare.Read))
            using (var w = new StreamWriter(s))
            {
                w.WriteLine("[Error  :Early] first error");
                string filler = new string('x', 1000);
                for (int i = 0; i < Report.MaxLogBytes / 1000 + 10; i++) w.WriteLine(filler);
                w.WriteLine("[Error  :Cool] last error");
                w.Flush();
                string second = Report.Write(root, session, new List<string> { "checked 3 files" });
                Equal(first, second, "same session, same file");
            }
            text = File.ReadAllText(first);
            True(text.Contains("activity body") && text.Contains("last error") && !text.Contains("first error") && text.Contains("checked 3 files"), "second report");
            Equal(Report.Kept, Directory.GetFiles(data, "report-*.txt").Length, "reports kept");
            True(File.Exists(Path.Combine(data, "report-20260121-120000.txt")) && !File.Exists(Path.Combine(data, "report-20260112-120000.txt")), "the oldest go first");
        }

        /// <summary>The shipped DLLs start no program and name no program file.</summary>
        private static void NoProgramInDlls()
        {
            string guard = Arg("guard");
            string patcher = Path.Combine(Path.GetDirectoryName(guard), "..", "..", "patchers", "RuneskaldPreloader", "RuneskaldPreloader.Patcher.dll");
            foreach (string dll in new[] { guard, patcher })
                using (var a = AssemblyDefinition.ReadAssembly(dll))
                {
                    var calls = a.MainModule.GetMemberReferences().Where(m => m.DeclaringType.FullName == "System.Diagnostics.ProcessStartInfo" || (m.DeclaringType.FullName == "System.Diagnostics.Process" && m.Name == "Start")).Select(m => m.FullName).ToList();
                    Equal(0, calls.Count, Path.GetFileName(dll) + " starts a program: " + string.Join(", ", calls));
                    foreach (var t in a.MainModule.Types)
                        foreach (var m in t.Methods.Where(x => x.HasBody))
                            foreach (var ins in m.Body.Instructions)
                            {
                                var s = ins.Operand as string;
                                if (s != null) True(s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) < 0, Path.GetFileName(dll) + " names a program: " + s);
                            }
                }
        }

        // ---------- scan ----------

        private static string PluginDirWith(string name, Action<string> fill)
        {
            string dir = Path.Combine(_temp, name, "plugins");
            Directory.CreateDirectory(dir);
            fill(dir);
            return dir;
        }

        private static void ScanPositive()
        {
            string plugins = PluginDirWith("scan-pos", d => File.Copy(Arg("guard"), Path.Combine(d, "RuneskaldPreloader.Guard.dll")));
            ScanResult r = new Scanner().Run(Arg("managed"), Arg("core"), plugins, Scanner.PluginFiles(plugins));
            Equal(1, r.FilesRead, "files");
            True(r.GameRefs > 5, "game references counted: " + r.GameRefs);
            Equal(0, r.Problems.Count, "problems: " + string.Join("; ", r.Problems.Select(p => p.Text).ToArray()));
        }

        private static void ScanNegativeMember()
        {
            string plugins = PluginDirWith("scan-neg", d =>
            {
                var rp = new ReaderParameters { AssemblyResolver = Resolver() };
                using (var a = AssemblyDefinition.ReadAssembly(Arg("guard"), rp))
                {
                    int renamed = 0;
                    foreach (var mr in a.MainModule.GetMemberReferences())
                        if (mr.Name == "m_localPlayer") { mr.Name = "m_localPlayer_Gone"; renamed++; }
                    True(renamed > 0, "the guard references Player.m_localPlayer");
                    a.Write(Path.Combine(d, "Broken.dll"));
                }
            });
            ScanResult r = new Scanner().Run(Arg("managed"), Arg("core"), plugins, Scanner.PluginFiles(plugins));
            True(r.Problems.Any(p => p.File == "Broken.dll" && p.Text.Contains("Player.m_localPlayer_Gone") && p.Text.Contains("does not have")), "caught: " + string.Join("; ", r.Problems.Select(p => p.Text).ToArray()));
        }

        private static void ScanUnreadableCode()
        {
            // A real mod file whose method bodies are damaged: it opens, and fails only when the scan reads the code.
            string plugins = PluginDirWith("scan-damaged", d =>
            {
                byte[] bytes = File.ReadAllBytes(Arg("guard"));
                using (var a = AssemblyDefinition.ReadAssembly(Arg("guard")))
                {
                    var text = a.MainModule;
                    int hit = 0;
                    foreach (TypeDefinition t in text.GetTypes())
                        foreach (MethodDefinition m in t.Methods)
                        {
                            if (!m.HasBody || m.RVA == 0) continue;
                            int at = FileOffset(bytes, m.RVA);
                            bytes[at] = 0x07; // neither a tiny nor a fat method header
                            hit++;
                        }
                    True(hit > 50, "methods damaged: " + hit);
                }
                File.WriteAllBytes(Path.Combine(d, "A_Damaged.dll"), bytes);
                File.Copy(Arg("guard"), Path.Combine(d, "B_Good.dll"));
            });
            ScanResult r = new Scanner().Run(Arg("managed"), Arg("core"), plugins, Scanner.PluginFiles(plugins));
            string all = string.Join("; ", r.Problems.Select(p => p.File + ": " + p.Text).ToArray());
            Equal(2, r.FilesRead, "both files opened");
            True(r.Problems.Any(p => p.File == "A_Damaged.dll" && p.Text.Contains("could not be read to its end")), "the damaged file is named: " + all);
            True(!r.Problems.Any(p => p.File == "B_Good.dll"), "the other file is checked as before: " + all);
        }

        private static int FileOffset(byte[] pe, int rva)
        {
            int head = BitConverter.ToInt32(pe, 0x3C), sections = BitConverter.ToUInt16(pe, head + 6), table = head + 24 + BitConverter.ToUInt16(pe, head + 20);
            for (int i = 0; i < sections; i++)
            {
                int s = table + i * 40, va = BitConverter.ToInt32(pe, s + 12), size = BitConverter.ToInt32(pe, s + 16);
                if (rva >= va && rva < va + size) return rva - va + BitConverter.ToInt32(pe, s + 20);
            }
            throw new InvalidOperationException("no section holds RVA " + rva);
        }

        private static DefaultAssemblyResolver Resolver()
        {
            var res = new DefaultAssemblyResolver();
            res.AddSearchDirectory(Arg("managed"));
            res.AddSearchDirectory(Arg("core"));
            return res;
        }

        private static void ScanHarmonyAndLookup()
        {
            string plugins = PluginDirWith("scan-harmony", d =>
            {
                var res = Resolver();
                var game = res.Resolve(AssemblyNameReference.Parse("assembly_valheim"));
                var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("FakeMod", new Version(1, 0)), "FakeMod", new ModuleParameters { Kind = ModuleKind.Dll, AssemblyResolver = res });
                var module = asm.MainModule;
                TypeReference player = module.ImportReference(game.MainModule.GetType("Player"));
                // A stand-in attribute named HarmonyPatch(Type, string): the scan matches attributes by name.
                var attr = new TypeDefinition("HarmonyLib", "HarmonyPatch", TypeAttributes.Public | TypeAttributes.Class, module.ImportReference(typeof(Attribute)));
                var ctor = new MethodDefinition(".ctor", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, module.TypeSystem.Void);
                ctor.Parameters.Add(new ParameterDefinition(module.ImportReference(typeof(Type))));
                ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
                ctor.Body.GetILProcessor().Emit(OpCodes.Ret);
                attr.Methods.Add(ctor);
                module.Types.Add(attr);
                foreach (string target in new[] { "Update", "UpdateGone" })
                {
                    var patch = new TypeDefinition("FakeMod", "Patch_" + target, TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
                    var ca = new CustomAttribute(ctor);
                    ca.ConstructorArguments.Add(new CustomAttributeArgument(module.ImportReference(typeof(Type)), player));
                    ca.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, target));
                    patch.CustomAttributes.Add(ca);
                    module.Types.Add(patch);
                }
                // typeof(Player).GetField("m_localPlayer") and typeof(Player).GetField("m_gone")
                var host = new TypeDefinition("FakeMod", "Lookups", TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
                var method = new MethodDefinition("Run", MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
                var il = method.Body.GetILProcessor();
                var fromHandle = module.ImportReference(typeof(Type).GetMethod("GetTypeFromHandle"));
                var getField = module.ImportReference(typeof(Type).GetMethod("GetField", new[] { typeof(string) }));
                foreach (string name in new[] { "m_localPlayer", "m_gone" })
                {
                    il.Emit(OpCodes.Ldtoken, player);
                    il.Emit(OpCodes.Call, fromHandle);
                    il.Emit(OpCodes.Ldstr, name);
                    il.Emit(OpCodes.Callvirt, getField);
                    il.Emit(OpCodes.Pop);
                }
                il.Emit(OpCodes.Ret);
                host.Methods.Add(method);
                module.Types.Add(host);
                asm.Write(Path.Combine(d, "FakeMod.dll"));
            });
            ScanResult r = new Scanner().Run(Arg("managed"), Arg("core"), plugins, Scanner.PluginFiles(plugins));
            string all = string.Join("; ", r.Problems.Select(p => p.Text).ToArray());
            Equal(2, r.HarmonyTargets, "harmony targets checked");
            Equal(2, r.NameLookups, "name lookups checked");
            True(r.Problems.Any(p => p.Text.Contains("patches 'Player.UpdateGone'")), "missing patch target: " + all);
            True(!r.Problems.Any(p => p.Text.Contains("'Player.Update'")), "present patch target not reported: " + all);
            True(r.Problems.Any(p => p.Text.Contains("looks up 'Player.m_gone'")), "missing lookup: " + all);
            True(!r.Problems.Any(p => p.Text.Contains("m_localPlayer'")), "present lookup not reported: " + all);
            Equal(2, r.Problems.Count, "exactly two problems: " + all);
        }

        private static void ScanCache()
        {
            string plugins = PluginDirWith("scan-cache", d => File.Copy(Arg("guard"), Path.Combine(d, "RuneskaldPreloader.Guard.dll")));
            string cache = Path.Combine(_temp, "scan-cache", "scan-cache.txt");
            ScanResult first = Scanner.RunCached(Arg("managed"), Arg("core"), plugins, cache);
            ScanResult second = Scanner.RunCached(Arg("managed"), Arg("core"), plugins, cache);
            True(!first.FromCache && second.FromCache, "second from cache");
            Equal(first.GameRefs, second.GameRefs, "same counts");
            File.SetLastWriteTimeUtc(Path.Combine(plugins, "RuneskaldPreloader.Guard.dll"), DateTime.UtcNow.AddMinutes(1));
            True(!Scanner.RunCached(Arg("managed"), Arg("core"), plugins, cache).FromCache, "a changed file is scanned again");
        }
    }
}
