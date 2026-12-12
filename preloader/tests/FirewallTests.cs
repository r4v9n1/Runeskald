using System;
using System.Linq;
using RuneskaldPreloader.Shared;

namespace RuneskaldPreloader.Tests
{
    internal static partial class Program
    {
        private static void RegisterFirewallTests()
        {
            Run("Firewall: HarmonyX error line gives the patch and the game method", FirewallParse);
            Run("Firewall: an error that fits several mods blames none of them", FirewallSeveralMods);
            Run("Firewall: breaker opens once, at 5 in 10 s or 20 in all", FirewallBreaker);
        }

        private static void FirewallParse()
        {
            // The line HarmonyX wrote in the PF1 game run (2026-12-12), and the stack frame form of a rebuilt method.
            const string real = "Error while running static void PF1BadPatches::Prefix(). Error: System.InvalidOperationException: PF1Bad test throw 26\n  at PF1BadPatches.Prefix () [0x0003c] in C:\\x\\Bad.cs:24 ";
            Equal("PF1BadPatches::Prefix", FirewallRules.PatchOf(real), "patch of the real line");
            Equal<string>(null, FirewallRules.OriginalOf(real), "no DMD frame in that stack");
            const string nested = "Error while running static System.Boolean My.Mod.Patches+Inner::Pre(Player __instance, System.Single& dt). Error: System.NullReferenceException\n"
                + "  at My.Mod.Patches+Inner.Pre (Player __instance) [0x0] in <x>:0\n  at (wrapper dynamic-method) Player.DMD<Player::Update>(Player)";
            Equal("My.Mod.Patches+Inner::Pre", FirewallRules.PatchOf(nested), "patch with namespace, nested type and arguments");
            Equal("Player::Update", FirewallRules.OriginalOf(nested), "game method from the DMD frame");
            Equal("Inventory::AddItem<T>", FirewallRules.OriginalOf("at DMD<Inventory::AddItem<T>>(x)"), "nested angle brackets");
            Equal<string>(null, FirewallRules.PatchOf("Error while loading something"), "other Harmony errors are ignored");
            Equal<string>(null, FirewallRules.PatchOf(null), "null line");
            Equal("Inner.Pre", FirewallRules.Short("My.Mod.Patches+Inner::Pre"), "short form, nested");
            Equal("Player.Update", FirewallRules.Short("Player::Update"), "short form, no namespace");
            string names = string.Join(",", FirewallRules.NamesOf("A.B+C", "C", "M").ToArray());
            Equal("A.B+C::M,A.B.C::M,C::M", names, "names a patch can carry in the line");
            string line = FirewallRules.BreakerLine("PF1Bad 0.0.1", "Player.Update", 5, true);
            True(line.StartsWith("PF1Bad 0.0.1: its patch on Player.Update failed 5 times (5 within 10 s) and is switched off until the game restarts", StringComparison.Ordinal), "breaker line: " + line);
            True(line.EndsWith("as if PF1Bad 0.0.1 were not installed", StringComparison.Ordinal), "breaker line says what the game does now");
            Equal("InvalidOperationException in PF1BadPatches.Prefix (caught, the game kept running)", PluginIndex.Summary(real, "PF1BadPatches.Prefix"), "ERROR line for a caught patch error");
            Equal("NullReferenceException in X.Y", PluginIndex.Summary("System.NullReferenceException: Object reference not set\n  at X.Y ()", "X.Y"), "other errors unchanged");
        }

        private static FirewallCandidate Candidate(string type, string method, string original, string mod)
        {
            return new FirewallCandidate { TypeFullName = type, Method = method, OriginalName = original, Mod = mod };
        }

        private static string Picked(string patch, string original, params FirewallCandidate[] all)
        {
            return string.Join(",", FirewallRules.ModsOf(FirewallRules.Pick(all.ToList(), patch, original)).ToArray());
        }

        private static void FirewallSeveralMods()
        {
            // One helper class (ServerSync style) built into two mods, both on the same game method.
            var a = Candidate("ServerSync.ConfigSync+Reset", "Postfix", "ZNet::Shutdown", "Mod A");
            var b = Candidate("ServerSync.ConfigSync+Reset", "Postfix", "ZNet::Shutdown", "Mod B");
            Equal("Mod A,Mod B", Picked("ServerSync.ConfigSync+Reset::Postfix", null, b, a), "both stay in doubt without a game method in the stack");
            Equal("Mod A,Mod B", Picked("ServerSync.ConfigSync+Reset::Postfix", "ZNet::Shutdown", a, b), "and with it, when both patch that method");
            b.OriginalName = "ZNet::Awake";
            Equal("Mod B", Picked("ServerSync.ConfigSync+Reset::Postfix", "ZNet::Awake", a, b), "the game method decides when only one patches it");
            Equal("Mod A,Mod B", Picked("ServerSync.ConfigSync+Reset::Postfix", "ZNet::Other", a, b), "a game method neither patches decides nothing");
            // A class without a namespace against one that only shares the short name.
            var plain = Candidate("Patches", "Prefix", "Player::Update", "Mod C");
            var spaced = Candidate("Other.Patches", "Prefix", "Player::Update", "Mod D");
            Equal("Mod C", Picked("Patches::Prefix", null, spaced, plain), "the full name wins over the short name");
            Equal("Mod D", Picked("Other.Patches::Prefix", null, spaced), "one mod only");
            Equal("Mod A", Picked("ServerSync.ConfigSync.Reset::Postfix", null, a), "nested type written with a dot");
            string line = FirewallRules.UnsureLine(new[] { "Mod A", "Mod B" }, "ZNet.Shutdown", 5);
            Equal("Mod A or Mod B: a patch on ZNet.Shutdown failed 5 times; these mods carry the same code and the error does not say whose copy failed, so nothing is switched off", line, "the line");
        }

        private static void FirewallBreaker()
        {
            var door = new FirewallDoor();
            for (int i = 0; i < 4; i++) True(!door.Add(i * 2.0), "4 errors within 10 s keep the door shut (" + i + ")");
            True(door.Add(8.0), "the 5th within 10 s opens it");
            True(door.Open && door.OpenedByBurst, "opened by the burst rule");
            True(!door.Add(8.5), "opens only once");
            Equal(6, door.Errors, "errors after opening are still counted");

            var slow = new FirewallDoor();
            int opened = 0;
            for (int i = 0; i < 25; i++) if (slow.Add(i * 3.0)) { opened++; Equal(20, slow.Errors, "the session rule opens at the 20th error"); }
            Equal(1, opened, "spread errors open the door once");
            True(slow.Open && !slow.OpenedByBurst, "opened by the session rule, never by a burst at 3 s apart");

            var edge = new FirewallDoor();
            foreach (double t in new[] { 0.0, 1.0, 2.0, 3.0, 13.5 }) True(!edge.Add(t), "errors older than 10 s drop out of the burst (" + t + ")");
        }
    }
}
