using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;
using RuneskaldPreloader.Guard;
using RuneskaldPreloader.Shared;

namespace RuneskaldPreloader.Tests
{
    public static class TwiceTarget
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Run(int x) { return x + 1; }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Once(int x) { return x + 2; }
    }

    public static class TwicePatch
    {
        public static int Calls;
        public static void Prefix() { Calls++; }
        public static void Postfix() { }
        public static bool Skipper() { return true; }
    }

    public static class ThrowTarget
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Start(int x) { return x + 1; }
    }

    public static class ThrowPatch
    {
        public static void Postfix() { throw new InvalidOperationException("test: patch failed on purpose"); }
    }

    internal static partial class Program
    {
        private static void RegisterActivityTests()
        {
            Run("Activity: real Harmony - a patch applied twice is listed twice, runs twice, gives one finding", HarmonyPatchTwice);
            Run("Activity: different patches are not duplicates; shared-method notes", PatchRules);
            Run("Activity: key clashes only across mods; no key and order do not matter", KeyRules);
            Run("Activity: key settings read from a real BepInEx ConfigFile", KeysFromConfigFile);
            Run("Activity: settings files shared by two mods", SharedSettingsFileRule);
            Run("Activity: a handler added twice to one event, and not for two objects", HandlerRules);
            Run("Activity: one mod under two IDs (same code, identical files); one file with two plugins is fine", SameModRules);
            Run("Activity: synced settings line for host, client and waiting", SyncRules);
            Run("Activity: network message name clash", RpcClashRule);
            Run("Attribution: Runeskald's handler line names the mod; library frames are passed over", AttributionLibraries);
            Run("Attribution: several mods in one DLL, each found by its own namespace", AttributionSharedDll);
            Run("Attribution: the stack of the code that logged an error is not the fault's stack", AttributionLogCallFrames);
            Run("Attribution: an error inside a patched game method goes to its only patcher, never to one of several", AttributionPatchedMethod);
            Run("Attribution: real Harmony - a throwing postfix shows its own frame or the patched method", AttributionRealThrowingPatch);
        }

        private static string TestMod(PatchRecord p)
        {
            return p.Assembly == "RuneskaldPreloader.Tests" ? "Test Mod" : null;
        }

        private static void HarmonyPatchTwice()
        {
            var h = new Harmony("rsp.tests.twice");
            try
            {
                var prefix = new HarmonyMethod(typeof(TwicePatch).GetMethod("Prefix"));
                h.Patch(typeof(TwiceTarget).GetMethod("Run"), prefix: prefix);
                h.Patch(typeof(TwiceTarget).GetMethod("Run"), prefix: prefix); // the mistake: the same patch again
                h.Patch(typeof(TwiceTarget).GetMethod("Once"), prefix: prefix, postfix: new HarmonyMethod(typeof(TwicePatch).GetMethod("Postfix")));

                TwicePatch.Calls = 0;
                Equal(2, TwiceTarget.Run(1), "original still runs");
                Equal(2, TwicePatch.Calls, "prefix calls for one call of the twice-patched method");
                TwicePatch.Calls = 0;
                TwiceTarget.Once(1);
                Equal(1, TwicePatch.Calls, "prefix calls for the once-patched method");

                List<PatchRecord> all = PatchWalk.Read();
                var run = all.Where(r => r.Target == "TwiceTarget.Run").ToList();
                var once = all.Where(r => r.Target == "TwiceTarget.Once").ToList();
                Equal(2, run.Count, "walk records on Run");
                Equal(2, once.Count, "walk records on Once");
                True(run.All(r => r.Assembly == "RuneskaldPreloader.Tests" && r.TypeName == "RuneskaldPreloader.Tests.TwicePatch" && r.Owner == "rsp.tests.twice" && r.Kind == "prefix"), "assembly, class, owner and kind read");
                Equal(run[0].MethodId, run[1].MethodId, "same patch method id");

                List<Finding> f = ActivityRules.DuplicatePatches(all, TestMod);
                Equal(1, f.Count, "findings");
                True(f[0].Text.StartsWith("Duplicate registration: Test Mod applied the same patch twice to TwiceTarget.Run (prefix)", StringComparison.Ordinal), f[0].Text);
                Dictionary<string, int> totals;
                var counts = ActivityRules.PatchCounts(all.Where(r => r.Target.StartsWith("TwiceTarget.", StringComparison.Ordinal)), TestMod, out totals);
                Equal("4 patches on 2 game methods (3 prefix, 1 postfix)", counts["Test Mod"], "count line");
            }
            finally { h.UnpatchSelf(); }
            Equal(0, PatchWalk.Read().Count(r => r.Target.StartsWith("TwiceTarget.", StringComparison.Ordinal)), "records after unpatch");
        }

        private static int s_index;
        private static PatchRecord P(string target, string kind, string method, string asm, bool boolPrefix = false)
        {
            return new PatchRecord { TargetKey = "k:" + target, Target = target, Kind = kind, MethodId = asm + ":" + method, MethodName = method, Assembly = asm, BoolPrefix = boolPrefix, Owner = "id." + asm, Index = s_index++ };
        }

        private static void PatchRules()
        {
            Func<PatchRecord, string> mod = p => p.Assembly == "a" ? "Mod A" : p.Assembly == "b" ? "Mod B" : null;
            var patches = new List<PatchRecord>
            {
                P("Player.Update", "prefix", "A1", "a"), P("Player.Update", "postfix", "A1", "a"), P("Player.Update", "prefix", "A2", "a"),
                P("Player.Update", "prefix", "B1", "b"),
                P("Humanoid.Pickup", "transpiler", "A3", "a"), P("Humanoid.Pickup", "transpiler", "B2", "b"),
                P("Humanoid.Pickup", "prefix", "B3", "b", true),
                P("Game.Start", "prefix", "A4", "a", true),
            };
            Equal(0, ActivityRules.DuplicatePatches(patches, mod).Count, "no duplicates");
            List<string> shared = ActivityRules.SharedTargets(patches, mod);
            Equal(2, shared.Count, "shared lines: " + string.Join(" | ", shared.ToArray()));
            True(shared.Any(l => l.StartsWith("Humanoid.Pickup: code rewritten by Mod A, then Mod B (Mod A and Mod B have the same priority", StringComparison.Ordinal)), "transpilers in run order: " + string.Join(" | ", shared.ToArray()));
            True(shared.Any(l => l == "Humanoid.Pickup: Mod B can stop the game's own code here (and with it the changes Mod A made inside it); the prefixes and postfixes of Mod A still run"), "skip line under HarmonyX rules");
            True(!shared.Any(l => l.StartsWith("Game.Start", StringComparison.Ordinal)), "a bool prefix alone is not shared");
            True(!shared.Any(l => l.StartsWith("Player.Update", StringComparison.Ordinal)), "plain prefixes and postfixes are not flagged");
            var unknown = new List<PatchRecord> { P("X.Y", "prefix", "Z", null) };
            unknown[0].Assembly = null;
            Equal(0, ActivityRules.DuplicatePatches(new[] { unknown[0], unknown[0] }, mod).Count, "unresolved patch methods are never called duplicates");
        }

        private static void KeyRules()
        {
            Equal("LeftControl + F7", ActivityRules.Combo("F7", new[] { "LeftControl" }), "combo");
            Equal("LeftAlt + LeftControl + F7", ActivityRules.Combo("F7", new[] { "LeftControl", "LeftAlt", "LeftControl" }), "sorted and distinct");
            Equal(null, ActivityRules.Combo("None", new[] { "LeftControl" }), "no key");
            var keys = new List<KeySetting>
            {
                new KeySetting { Mod = "Runeskald", Setting = "[General] Hotkey", Combo = ActivityRules.Combo("F7", new[] { "LeftControl" }) },
                new KeySetting { Mod = "Probe", Setting = "[Keys] Open", Combo = ActivityRules.Combo("F7", new[] { "LeftControl" }) },
                new KeySetting { Mod = "Probe", Setting = "[Keys] Other", Combo = ActivityRules.Combo("F7", new[] { "LeftControl" }) },
                new KeySetting { Mod = "Solo", Setting = "[Keys] A", Combo = "X" },
                new KeySetting { Mod = "Solo", Setting = "[Keys] B", Combo = "X" },
                new KeySetting { Mod = "Other", Setting = "[Keys] C", Combo = ActivityRules.Combo("X", new[] { "LeftAlt" }) },
            };
            List<Finding> f = ActivityRules.KeyClashes(keys);
            Equal(1, f.Count, "clashes");
            Equal("Same key in two mods: LeftControl + F7 is set in Probe ([Keys] Open) and Runeskald ([General] Hotkey) - change one of them if both react", f[0].Text, "text");
        }

        private static void KeysFromConfigFile()
        {
            string path = Path.Combine(_temp, "keys.cfg");
            var cfg = new ConfigFile(path, true);
            cfg.Bind("Keys", "Open", new BepInEx.Configuration.KeyboardShortcut(UnityEngine.KeyCode.F7, UnityEngine.KeyCode.LeftControl), "a shortcut");
            cfg.Bind("Keys", "Single", UnityEngine.KeyCode.X, "a key");
            cfg.Bind("Keys", "Unset", BepInEx.Configuration.KeyboardShortcut.Empty, "no key");
            cfg.Bind("General", "Number", 3, "not a key");
            ConfigWalk.Result r = ConfigWalk.Read(cfg, "Probe");
            Equal(4, r.Settings, "settings");
            Equal(path, r.Path, "path");
            Equal("[Keys] Open = LeftControl + F7; [Keys] Single = X", string.Join("; ", r.Keys.OrderBy(k => k.Setting).Select(k => k.Setting + " = " + k.Combo).ToArray()), "keys");
        }

        private static void SharedSettingsFileRule()
        {
            var f = ActivityRules.SharedSettingsFiles(new[]
            {
                new KeyValuePair<string, string>("Mod A", @"C:\g\BepInEx\config\Some.Mod.cfg"),
                new KeyValuePair<string, string>("Mod B", @"C:\g\BepInEx\config\some.mod.cfg"),
                new KeyValuePair<string, string>("Mod C", @"C:\g\BepInEx\config\other.cfg"),
            });
            Equal(1, f.Count, "findings");
            Equal("Duplicate registration: Mod A and Mod B write the same settings file Some.Mod.cfg - their settings overwrite each other", f[0].Text, "text");
        }

        private static void HandlerRules()
        {
            var h = new List<HandlerRecord>
            {
                new HandlerRecord { Event = "ZNet.WorldSaveStarted", MethodId = "m1", MethodName = "Saver.OnSave", TargetId = 0, Mod = "Mod A" },
                new HandlerRecord { Event = "ZNet.WorldSaveStarted", MethodId = "m1", MethodName = "Saver.OnSave", TargetId = 0, Mod = "Mod A" },
                new HandlerRecord { Event = "ZNet.WorldSaveFinished", MethodId = "m2", MethodName = "Box.OnDone", TargetId = 1, Mod = "Mod B" },
                new HandlerRecord { Event = "ZNet.WorldSaveFinished", MethodId = "m2", MethodName = "Box.OnDone", TargetId = 2, Mod = "Mod B" },
                new HandlerRecord { Event = "ZNet.WorldSaveFinished", MethodId = "m1", MethodName = "Saver.OnSave", TargetId = 0, Mod = "Mod A" },
            };
            List<Finding> f = ActivityRules.HandlerDoubles(h);
            Equal(1, f.Count, "findings");
            Equal("Duplicate registration: Mod A handles ZNet.WorldSaveStarted twice (Saver.OnSave) - it runs twice each time", f[0].Text, "text");
            h.Add(new HandlerRecord { Event = "ZNet.WorldSaveStarted", MethodId = "m1", MethodName = "Saver.OnSave", TargetId = 0, Mod = "Mod A" });
            True(ActivityRules.HandlerDoubles(h)[0].Text.Contains("3 times"), "three times");

            // A real delegate: the same static method added twice shows up twice in the invocation list.
            Action d = null;
            d += TwicePatch.Postfix;
            d += TwicePatch.Postfix;
            Equal(2, d.GetInvocationList().Length, "invocation list keeps both");
        }

        private static void SameModRules()
        {
            var plugins = new List<PluginFile>
            {
                new PluginFile { Guid = "a.one", Name = "Alpha", TypeName = "Alpha.Plugin", Location = @"C:\p\Alpha\Alpha.dll", Length = 100 },
                new PluginFile { Guid = "a.two", Name = "Alpha Copy", TypeName = "Alpha.Plugin", Location = @"C:\p\Copy\Alpha.dll", Length = 100 },
                new PluginFile { Guid = "b.one", Name = "Beta", TypeName = "Beta.Plugin", Location = @"C:\p\Beta.dll", Length = 200, Hash = "H1" },
                new PluginFile { Guid = "b.two", Name = "Beta Renamed", TypeName = "BetaFork.Plugin", Location = @"C:\p\Fork.dll", Length = 200, Hash = "H1" },
                new PluginFile { Guid = "c.one", Name = "Pack One", TypeName = "Pack.One", Location = @"C:\p\Pack.dll", Length = 300, Hash = "H2" },
                new PluginFile { Guid = "c.two", Name = "Pack Two", TypeName = "Pack.Two", Location = @"C:\p\Pack.dll", Length = 300, Hash = "H2" },
            };
            List<Finding> f = ActivityRules.SameModTwice(plugins);
            Equal(2, f.Count, "findings: " + string.Join(" | ", f.Select(x => x.Text).ToArray()));
            True(f.Any(x => x.Text.Contains("(same code): Alpha [a.one] and Alpha Copy [a.two]")), "same class");
            True(f.Any(x => x.Text.Contains("(identical files): Beta [b.one] and Beta Renamed [b.two]")), "same bytes");
            var candidates = ActivityRules.HashCandidates(plugins).Select(p => p.Guid).OrderBy(x => x).ToArray();
            Equal("a.one,a.two,b.one,b.two", string.Join(",", candidates), "only same-length different files are hashed");
        }

        private static void SyncRules()
        {
            var rows = new List<SyncRow>
            {
                new SyncRow { Mod = "Light My Fire", Ready = true, ServerValues = true, Locked = true },
                new SyncRow { Mod = "Brennivin", Ready = true, ServerValues = true, Locked = false },
                new SyncRow { Mod = "Inventory Link", Ready = true, ServerValues = false },
                new SyncRow { Mod = "Vein", Ready = false },
            };
            Equal("Synced settings: you host this world, so this PC's settings are used for Brennivin, Inventory Link, Light My Fire, Vein", ActivityRules.SyncLine(rows, true, 0, 15), "host");
            Equal(null, ActivityRules.SyncLine(rows, false, 3, 15), "client still settling");
            Equal("Synced settings: the server's settings for Brennivin, Light My Fire (locked by the server: Light My Fire); this PC's settings for Inventory Link (the server sends none); still waiting for the server's settings: Vein",
                ActivityRules.SyncLine(rows, false, 16, 15), "client after the wait");
            rows.RemoveAt(3);
            rows.RemoveAt(2);
            rows[1].Locked = true;
            Equal("Synced settings: the server's settings for Brennivin, Light My Fire (locked by the server)", ActivityRules.SyncLine(rows, false, 1, 15), "all locked");
            Equal(null, ActivityRules.SyncLine(new List<SyncRow>(), false, 100, 15), "no synced mods: no line");
        }

        private static void RpcClashRule()
        {
            string unity = "ArgumentException: An item with the same key has already been added. Key: 123\n  at System.Collections.Generic.Dictionary`2[TKey,TValue].Add (TKey key, TValue value)\n  at ZRoutedRpc.Register[T] (System.String name, System.Action`2[T1,T2] f) [0x0] in <x>:0\n  at Probe.Net.Setup () [0x0] in <y>:0";
            True(ActivityRules.IsRoutedRpcClash(unity), "Mono stack");
            True(!ActivityRules.IsRoutedRpcClash("ArgumentException: An item with the same key has already been added\n at Other.Thing.Add ()"), "other dictionary");
            Equal("Duplicate registration: Probe registered a network message name that is already taken - the game refused the second one", ActivityRules.RoutedRpcClash("Probe").Text, "text");
        }

        private static void AttributionLogCallFrames()
        {
            var idx = new PluginIndex();
            idx.AddNamespace("LogMod", "logmod");
            idx.AddNamespace("ModA", "moda");
            // Valheim's own code threw; a mod that wraps Unity's log handler only passed the error on. The text is what
            // Unity handed a log listener in game (P-B2, 2026-12-11), with the game method in place of the probe's.
            string gameError = "NullReferenceException: Object reference not set to an instance of an object\nStack trace:\n"
                + "Player.Update () (at <25afd34e62554be3a75cb3626372bea4>:0)\nUnityEngine.DebugLogHandler:LogException(Exception, Object)\n"
                + "LogMod.Handler:LogException(Exception, Object)\nUnityEngine.Debug:CallOverridenDebugHandler(Exception, Object)\n";
            Equal(null, idx.Attribute("Unity Log", gameError).Guid, "a log wrapper is not blamed for the game's error");
            string modError = gameError.Replace("Player.Update ()", "ModA.Thing.Run ()");
            Equal("moda", idx.Attribute("Unity Log", modError).Guid, "the mod in the error's own frames");
            Equal("ModA.Thing.Run", idx.Attribute("Unity Log", modError).Where, "where");
            string dotnet = "NullReferenceException: x\nStack trace:\n  at Player.Update () [0x00006] in <a>:0 \nLogMod.Handler:LogException(Exception, Object)\n";
            Equal(null, idx.Attribute("Unity Log", dotnet).Guid, ".NET 'at' frames count as the error's own");
            // Debug.LogError has no exception: its stack is the code that logged it, which is the mod.
            string logged = "something broke\nStack trace:\nModA.Thing:Run()\nUnityEngine.Debug:LogError(Object)\n";
            Equal("moda", idx.Attribute("Unity Log", logged).Guid, "Debug.LogError from a mod");
        }

        private static void AttributionPatchedMethod()
        {
            var idx = new PluginIndex();
            idx.AddNamespace("RspProbe.WorldThrow", "worldthrow");
            idx.AddNamespace("LogMod", "logmod");
            // The exact text Unity handed a log listener in game (P-B2 raw 4, 2026-12-11 19:52), the probe's log wrapper
            // renamed into LogMod: only the patched method is in the error's own stack.
            string msg = "InvalidOperationException: probe: world load patch failed on purpose\nStack trace:\n"
                + "(wrapper dynamic-method) Game.DMD<Game::Start>(Game) \nUnityEngine.DebugLogHandler:LogException(Exception, Object) \n"
                + "LogMod.CountingHandler:LogException(Exception, Object) \nUnityEngine.Debug:CallOverridenDebugHandler(Exception, Object) \n";
            Equal("Game::Start", PluginIndex.PatchedFrame(msg), "patched method read");
            Equal(null, idx.Attribute("Unity Log", msg).Guid, "no patcher lookup: no blame (and not the log wrapper)");
            var asked = new List<string>();
            idx.SolePatcherOf = t => { asked.Add(t); return t == "Game::Start" ? "worldthrow" : null; };
            Attribution a = idx.Attribute("Unity Log", msg);
            Equal("worldthrow", a.Guid, "the only patcher");
            Equal("Game.Start", a.Where, "where");
            True(a.How.StartsWith("likely: thrown inside Game.Start, which only this mod patches", StringComparison.Ordinal), a.How);
            idx.SolePatcherOf = t => null; // several mods (or code of no mod) patch it
            Equal(null, idx.Attribute("Unity Log", msg).Guid, "several patchers: no single blame");
            idx.SolePatcherOf = t => "worldthrow";
            Equal("logmod", idx.Attribute("Unity Log", msg.Replace("(wrapper dynamic-method) Game.DMD<Game::Start>(Game)", "LogMod.X.Y () (at <a>:0)")).Guid, "a mod frame wins over the patcher rule");
        }

        private static void AttributionRealThrowingPatch()
        {
            var h = new Harmony("rsp.tests.throw");
            string msg = null;
            try
            {
                h.Patch(typeof(ThrowTarget).GetMethod("Start"), postfix: new HarmonyMethod(typeof(ThrowPatch).GetMethod("Postfix")));
                try { ThrowTarget.Start(1); }
                catch (InvalidOperationException e) { msg = e.GetType().Name + ": " + e.Message + "\nStack trace:\n" + e.StackTrace; }
            }
            finally { h.UnpatchSelf(); }
            True(msg != null, "the patch threw");
            var idx = new PluginIndex();
            idx.AddNamespace("RuneskaldPreloader.Tests", "tests");
            idx.SolePatcherOf = t => t == "RuneskaldPreloader.Tests.ThrowTarget::Start" ? "tests" : null;
            string target = PluginIndex.PatchedFrame(msg);
            bool own = PluginIndex.Frames(msg).Any(f => f == "RuneskaldPreloader.Tests.ThrowPatch.Postfix");
            System.Console.WriteLine("        stack seen: " + (own ? "the postfix's own frame" : "only the patched method " + target));
            True(own || target == "RuneskaldPreloader.Tests.ThrowTarget::Start", "postfix frame or patched-method frame present: " + msg.Replace("\n", " | "));
            Equal("tests", idx.Attribute("Unity Log", msg).Guid, "blamed on the patching mod either way");
        }

        private static void AttributionSharedDll()
        {
            // As the guard builds it for one DLL with two mods: each mod owns only its own namespace.
            var idx = new PluginIndex();
            idx.AddNamespace("RspProbe.Doubler", "doubler");
            idx.AddNamespace("RspProbe.Thrower", "thrower");
            Equal("doubler", idx.GuidOfType("RspProbe.Doubler.SpawnPatch"), "patch class");
            Equal("doubler", idx.GuidOfType("RspProbe.Doubler.DoublerPlugin+Nested"), "nested class");
            Equal(null, idx.GuidOfType("RspProbe.Shared.Helper"), "shared helper namespace has no owner");
            Equal("thrower", idx.Attribute("Unity Log", "NullReferenceException: x\n  at RspProbe.Thrower.ThrowerPlugin.Explode () [0x0] in <a>:0").Guid, "error frame");
        }

        private static void AttributionLibraries()
        {
            var idx = new PluginIndex();
            idx.AddSource("Runeskald", "r4v9n1.runeskald");
            idx.AddNamespace("Runeskald.Core", "r4v9n1.runeskald");
            idx.AddAssembly("Runeskald", "r4v9n1.runeskald");
            idx.AddSource("Light My Fire", "lmf");
            idx.AddNamespace("LightMyFire", "lmf");
            idx.AddAssembly("LightMyFire", "lmf");

            Attribution a = idx.Attribute("Runeskald", "A handler of Session.LocalPlayerSpawned from LightMyFire failed: System.NullReferenceException: x\n  at LightMyFire.Torch.OnSpawn () [0x0] in <a>:0\n  at Runeskald.Core.SafeEvents.Invoke () [0x0] in <b>:0");
            Equal("lmf", a.Guid, "handler line");
            Equal("LightMyFire.Torch.OnSpawn", a.Where, "where");
            True(a.How.StartsWith("certain", StringComparison.Ordinal), a.How);

            a = idx.Attribute("Unity Log", "NullReferenceException: x\n  at Runeskald.Core.Helper.Go () [0x0] in <b>:0\n  at LightMyFire.Torch.Update () [0x0] in <a>:0");
            Equal("lmf", a.Guid, "library frame passed over");
            True(a.How.StartsWith("likely", StringComparison.Ordinal), a.How);

            a = idx.Attribute("Unity Log", "NullReferenceException: x\n  at Runeskald.Core.Helper.Go () [0x0] in <b>:0\n  at Player.Update () [0x0] in <c>:0");
            Equal("r4v9n1.runeskald", a.Guid, "only a library frame: the library");

            a = idx.Attribute("Runeskald", "Runeskald's own message\n  at LightMyFire.Torch.Update () [0x0] in <a>:0");
            Equal("lmf", a.Guid, "a library's log line with a mod frame goes to the mod");
            a = idx.Attribute("Runeskald", "Runeskald's own message");
            Equal("r4v9n1.runeskald", a.Guid, "a library's own line without a mod frame");
            True(a.How.StartsWith("certain", StringComparison.Ordinal), a.How);
            a = idx.Attribute("Light My Fire", "plain");
            Equal("lmf", a.Guid, "mod's own source");
        }
    }
}
