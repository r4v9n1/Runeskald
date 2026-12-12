using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RuneskaldPreloader.Guard;
using RuneskaldPreloader.Shared;

namespace RuneskaldPreloader.Tests
{
    public static class OrderTarget
    {
        public static List<string> Log = new List<string>();
        [MethodImpl(MethodImplOptions.NoInlining)] public static void Act() { Log.Add("original"); }
        [MethodImpl(MethodImplOptions.NoInlining)] public static void Act2() { Log.Add("original"); }
    }

    public static class OrderPatches
    {
        public static bool A() { OrderTarget.Log.Add("A"); return false; }
        public static void B() { OrderTarget.Log.Add("B"); }
        public static bool C() { OrderTarget.Log.Add("C"); return true; }
        public static void D() { OrderTarget.Log.Add("D"); }
        public static void E() { OrderTarget.Log.Add("E"); }
        public static void Post() { OrderTarget.Log.Add("post"); }
    }

    internal static partial class Program
    {
        private static void RegisterPatchOrderTests()
        {
            Run("Patch order: PatchOrder gives the order HarmonyX really runs (game's 0Harmony)", PatchOrderMatchesHarmony);
            Run("Patch order: ties, before/after without effect, HarmonyX skip wording", PatchOrderRules);
        }

        private static HarmonyMethod M(string name, int priority = -1, string[] before = null, string[] after = null)
        {
            var h = new HarmonyMethod(typeof(OrderPatches).GetMethod(name));
            h.priority = priority; h.before = before; h.after = after; return h;
        }

        private static void PatchOrderMatchesHarmony()
        {
            var ids = new[] { "rsp.t.a", "rsp.t.b", "rsp.t.c", "rsp.t.d", "rsp.t.e" };
            try
            {
                var act = typeof(OrderTarget).GetMethod("Act");
                new Harmony("rsp.t.a").Patch(act, prefix: M("A", Priority.High));
                new Harmony("rsp.t.b").Patch(act, prefix: M("B"));
                new Harmony("rsp.t.c").Patch(act, prefix: M("C", -1, null, new[] { "rsp.t.missing" }));
                new Harmony("rsp.t.d").Patch(act, prefix: M("D", Priority.Low, new[] { "rsp.t.a" }));
                new Harmony("rsp.t.e").Patch(act, prefix: M("E", Priority.Last, null, new[] { "rsp.t.d" }), postfix: M("Post"));
                var act2 = typeof(OrderTarget).GetMethod("Act2");
                new Harmony("rsp.t.a").Patch(act2, prefix: M("A"));
                new Harmony("rsp.t.c").Patch(act2, prefix: M("C"));
                new Harmony("rsp.t.b").Patch(act2, prefix: M("B", Priority.First, new[] { "rsp.t.e" }));
                new Harmony("rsp.t.e").Patch(act2, prefix: M("E", -1, new[] { "rsp.t.b" })); // a loop: HarmonyX drops one rule

                foreach (var target in new[] { "OrderTarget.Act", "OrderTarget.Act2" })
                {
                    OrderTarget.Log.Clear();
                    if (target.EndsWith("Act", StringComparison.Ordinal)) OrderTarget.Act(); else OrderTarget.Act2();
                    string ran = string.Join(">", OrderTarget.Log.Where(x => x.Length == 1).ToArray());
                    var recs = PatchWalk.Read().Where(r => r.Target == target && r.Kind == "prefix").ToList();
                    string sorted = string.Join(">", PatchOrder.Sort(recs).Select(r => r.MethodName.Substring(r.MethodName.LastIndexOf('.') + 1)).ToArray());
                    Equal(ran, sorted, target + ": PatchOrder equals the order HarmonyX ran");
                    True(!OrderTarget.Log.Contains("original"), target + ": the false prefix stopped the original, all prefixes ran: " + string.Join(">", OrderTarget.Log.ToArray()));
                }
                var act1Recs = PatchWalk.Read().Where(r => r.Target == "OrderTarget.Act").ToList();
                True(act1Recs.Any(r => r.Owner == "rsp.t.a" && r.Priority == Priority.High), "priority read by the walk");
                True(act1Recs.Any(r => r.Owner == "rsp.t.d" && r.Before != null && r.Before.Contains("rsp.t.a")), "before read by the walk");
                var none = ActivityRules.OrderRequestsWithoutEffect(act1Recs, r => r.Owner);
                Equal(1, none.Count, "one request without effect: " + string.Join(" | ", none.ToArray()));
                Equal("OrderTarget.Act: rsp.t.c asks its prefix to run after 'rsp.t.missing', which has no prefix there, so the request does nothing (no installed mod uses that Harmony ID; that mod is probably not installed)", none[0], "request line");
            }
            finally { foreach (var id in ids) new Harmony(id).UnpatchSelf(); }
        }

        private static void PatchOrderRules()
        {
            Func<PatchRecord, string> mod = p => p.Assembly == "a" ? "Mod A" : p.Assembly == "b" ? "Mod B" : "Mod C";
            var patches = new List<PatchRecord>
            {
                P("Inventory.AddItem", "prefix", "A1", "a", true), P("Inventory.AddItem", "prefix", "B1", "b", true),
                P("Inventory.AddItem", "postfix", "C1", "c"),
            };
            var shared = ActivityRules.SharedTargets(patches, mod);
            Equal(3, shared.Count, "order line and one skip line per skipping mod: " + string.Join(" | ", shared.ToArray()));
            Equal("Inventory.AddItem: prefixes run Mod A, then Mod B (Mod A and Mod B have the same priority, so the one whose patch was added first runs first; that follows load order)", shared[0], "order with tie note");
            Equal("Inventory.AddItem: Mod A can stop the game's own code here; the prefixes and postfixes of Mod B, Mod C still run", shared[1], "skip line");

            patches[1].Priority = 600; // Mod B asks to run first
            shared = ActivityRules.SharedTargets(patches, mod);
            Equal("Inventory.AddItem: prefixes run Mod B, then Mod A", shared[0], "priority decides, no tie note");
            patches[1].Priority = 400; patches[1].After = new[] { patches[0].Owner };
            shared = ActivityRules.SharedTargets(patches, mod);
            Equal("Inventory.AddItem: prefixes run Mod A, then Mod B", shared[0], "after rule, no tie note");
            Equal(0, ActivityRules.OrderRequestsWithoutEffect(patches, mod).Count, "an after naming a patch that is there has effect");
            var fin = P("Inventory.AddItem", "finalizer", "B2", "b"); fin.After = new[] { patches[0].Owner };
            patches.Add(fin);
            var req = ActivityRules.OrderRequestsWithoutEffect(patches, mod);
            Equal("Inventory.AddItem: Mod B asks its finalizer to run after 'id.a', which has no finalizer there, so the request does nothing (Mod A is installed, but before and after only order patches of the same kind, and it has no finalizer on this method)", req.Single(), "installed mod, other kind (the owner's Equipment Sheet case)");
        }
    }
}
