using System;
using System.Collections.Generic;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    internal static partial class Program
    {
        private static void ReadyGateBeforeSession()
        {
            var g = new ReadyGate();
            int ran = 0;
            Check(g.TryQueue(() => ran++), "queued in Awake (no session)");
            g.SessionStarted(); // used to clear the queue (defect)
            Check(g.PendingCount == 1 && ran == 0, "session start keeps the action waiting");
            var run = g.MarkReady();
            Check(run != null && run.Count == 1, "Ready hands back the action");
            foreach (var a in run) a();
            Check(ran == 1 && g.IsReady, "action ran once, gate ready");
        }

        private static void ReadyGateOnceAndEnd()
        {
            var g = new ReadyGate();
            g.SessionStarted();
            Check(g.MarkReady() != null, "first Ready");
            Check(g.MarkReady() == null, "second Ready does nothing");
            Check(!g.TryQueue(() => { }), "when ready the caller runs the action now");
            g.SessionEnded();
            Check(!g.IsReady, "not ready after the session");
            g.SessionStarted();
            Check(g.TryQueue(() => { }), "queued in the new session");
            g.SessionEnded();
            Check(g.PendingCount == 0, "waiting actions dropped with their session");
        }

        private static void ConfigReadinessRules()
        {
            Check(!ConfigReadiness.ClientReady(false, false, false, false), "nothing known yet");
            Check(!ConfigReadiness.ClientReady(true, true, false, false), "server has Runeskald: wait for its snapshot");
            Check(ConfigReadiness.ClientReady(true, true, true, false), "snapshot arrived");
            Check(ConfigReadiness.ClientReady(true, false, false, false), "server without Runeskald: local values are final");
            Check(!ConfigReadiness.ClientReady(false, false, false, false), "server mods unknown: not final");
            Check(ConfigReadiness.ClientReady(true, true, false, true), "last resort: player spawned");
        }

        private static void CommandAdmissionOrder()
        {
            var game = new HashSet<string> { "help", "kick" };
            Func<string, bool> has = game.Contains;
            Check(CommandAdmissionRules.Admit("help", false, false, has) == CommandAdmission.Queued, "Awake: game table empty, queued (old code accepted it)");
            Check(CommandAdmissionRules.Admit("help", false, true, has) == CommandAdmission.RefusedGame, "after InitTerminal: game name refused");
            Check(CommandAdmissionRules.Admit("mymod_go", false, true, has) == CommandAdmission.Accept, "own name accepted");
            Check(CommandAdmissionRules.Admit("mymod_go", true, true, has) == CommandAdmission.RefusedDuplicate, "second mod with the same name refused");
            Check(CommandAdmissionRules.Admit("mymod_go", true, false, has) == CommandAdmission.RefusedDuplicate, "duplicate refused before the table too");
        }

        private static void WorldStoresLazyLoad()
        {
            var stores = new WorldStores();
            int loads = 0;
            WorldStores.Loader load = (string id, out Dictionary<string, string> data) =>
            {
                loads++;
                data = new Dictionary<string, string> { { "seen", "yes" } };
                return KvLoadStatus.Loaded;
            };
            var a = stores.Open(11, "mod.a", load);
            Check(loads == 1 && a.Data["seen"] == "yes", "file read on first use");
            Check(stores.Open(11, "mod.a", load) == a && loads == 1, "same store, read once");
            a.Data["k"] = "v"; a.Dirty = true;
            Check(stores.ToSave().Count == 1, "dirty store is saved");
            Check(stores.IsOtherWorld(12) && !stores.IsOtherWorld(11), "other world detected");
            var b = stores.Open(12, "mod.a", load);
            Check(b != a && loads == 2 && !b.Data.ContainsKey("k"), "new world: its own file, no data of the old world");
            stores.Reset();
            Check(stores.World == 0 && stores.ToSave().Count == 0, "reset at session end");
            bool threw = false;
            try { stores.Open(0, "mod.a", load); } catch (ArgumentException) { threw = true; }
            Check(threw, "no store without a world");
        }

        private static void WorldStoresReadFailed()
        {
            var stores = new WorldStores();
            WorldStores.Loader fail = (string id, out Dictionary<string, string> data) => { data = null; return KvLoadStatus.ReadFailed; };
            var s = stores.Open(5, "mod.b", fail);
            Check(s.WriteBlocked, "unreadable file blocks writes");
            s.Dirty = true;
            Check(stores.ToSave().Count == 0, "blocked store is never written");
            WorldStores.Loader bad = (string id, out Dictionary<string, string> data) => { data = null; return KvLoadStatus.Unreadable; };
            var t = stores.Open(5, "mod.c", bad);
            Check(!t.WriteBlocked && t.Data.Count == 0, "invalid file (copy kept by the caller) starts empty and may be written");
        }
    }
}
