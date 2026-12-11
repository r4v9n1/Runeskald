using System;
using System.Collections.Generic;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    internal static partial class Program
    {
        private static void SessionKinds()
        {
            Check(SessionRules.Decide(false, false, false, false) == SessionKind.None, "no ZNet = none");
            Check(SessionRules.Decide(true, true, false, false) == SessionKind.SinglePlayer, "server, not open = single player");
            Check(SessionRules.Decide(true, true, true, false) == SessionKind.Host, "server, open = host");
            Check(SessionRules.Decide(true, false, false, false) == SessionKind.Client, "not server = client");
            Check(SessionRules.Decide(true, false, true, true) == SessionKind.Client, "client stays client even headless");
            Check(SessionRules.Decide(true, true, true, true) == SessionKind.DedicatedServer, "headless server = dedicated");
            Check(SessionRules.Decide(true, true, false, true) == SessionKind.DedicatedServer, "headless without open flag = dedicated");
            foreach (SessionKind k in Enum.GetValues(typeof(SessionKind)))
            {
                bool server = k == SessionKind.SinglePlayer || k == SessionKind.Host || k == SessionKind.DedicatedServer;
                bool player = k == SessionKind.SinglePlayer || k == SessionKind.Host || k == SessionKind.Client;
                Check(SessionRules.IsServer(k) == server, "IsServer " + k);
                Check(SessionRules.HasLocalPlayer(k) == player, "HasLocalPlayer " + k);
            }
        }

        private static void GameHashValues()
        {
            // Reference values from an independent implementation of the game's algorithm; check-game-members.ps1 -RuneskaldDll
            // compares against the game's own method as well.
            Check(GameHash.Of("") == 371857150, "empty: " + GameHash.Of(""));
            Check(GameHash.Of("a") == 372029373, "a: " + GameHash.Of("a"));
            Check(GameHash.Of("Runecraft") == 1635032532, "Runecraft: " + GameHash.Of("Runecraft"));
            Check(GameHash.Of("MyMod.Runecraft") == 1634721416, "MyMod.Runecraft: " + GameHash.Of("MyMod.Runecraft"));
            Check(GameHash.Of("ab") != GameHash.Of("ba"), "order matters");
        }

        private static void SkillIdRules()
        {
            Check(SkillIds.FromIdentifier("MyMod.Runecraft") == 1634721416, "positive hash kept");
            int id = SkillIds.FromIdentifier("x");
            Check(id >= 0, "never negative");
            bool threw = false;
            try { SkillIds.FromIdentifier(""); } catch (ArgumentException) { threw = true; }
            Check(threw, "empty identifier refused");
            var vanilla = new List<int> { 1, 2, 100, 999 };
            Check(SkillIds.Problem(500, vanilla, null) != null, "game range refused");
            Check(SkillIds.Problem(999, vanilla, null) != null, "999 refused");
            Check(SkillIds.Problem(1000, new List<int> { 1000 }, null) != null, "vanilla id refused");
            var taken = new Dictionary<int, string> { { 123456, "OtherMod" } };
            string p = SkillIds.Problem(123456, vanilla, taken);
            Check(p != null && p.Contains("OtherMod"), "taken id names its owner");
            Check(SkillIds.Problem(123457, vanilla, taken) == null, "free id accepted");
        }

        private static void CommandLineSplit()
        {
            Check(CommandLine.Split(null).Length == 0 && CommandLine.Split("   ").Length == 0, "empty");
            var a = CommandLine.Split("  give  wood 10 ");
            Check(a.Length == 3 && a[0] == "give" && a[1] == "wood" && a[2] == "10", "spaces");
            var b = CommandLine.Split("say \"hello big world\" now");
            Check(b.Length == 3 && b[1] == "hello big world", "quotes group");
            var c = CommandLine.Split("a \"\" b");
            Check(c.Length == 3 && c[1] == "", "empty quoted argument kept");
            var d = CommandLine.Split("x \\\"q\\\" C:\\\\dir C:\\path");
            Check(d.Length == 4 && d[1] == "\"q\"" && d[2] == "C:\\dir" && d[3] == "C:\\path", "escapes: " + string.Join("|", d));
        }

        private static void CommandAccessRules()
        {
            Check(CommandRules.Allowed(CommandAccess.Anyone, false), "anyone, not admin");
            Check(CommandRules.Allowed(CommandAccess.AdminOnly, true), "admin, admin");
            Check(!CommandRules.Allowed(CommandAccess.AdminOnly, false), "admin only refuses non-admin");
        }

        private static void KvRoundTrip()
        {
            var d = new Dictionary<string, string>
            {
                { "plain", "value" },
                { "with=equals", "a=b=c" },
                { "multi\nline", "one\r\ntwo\nthree" },
                { "back\\slash", "end\\" },
                { "empty", "" },
                { "unicode ÆØÅ", "ᚱᚢᚾᛖ" },
            };
            string text = KvCodec.Write(d);
            Check(text.StartsWith(KvCodec.Header + "\n"), "header");
            Check(text == KvCodec.Write(new Dictionary<string, string>(d)), "deterministic");
            Dictionary<string, string> back; string error;
            Check(KvCodec.TryRead(text, out back, out error), "read: " + error);
            Check(back.Count == d.Count, "count");
            foreach (var kv in d) Check(back.ContainsKey(kv.Key) && back[kv.Key] == kv.Value, "value of " + kv.Key);
            Check(KvCodec.TryRead(text.Replace("\n", "\r\n"), out back, out error) && back.Count == d.Count, "CRLF file reads");
        }

        private static void KvBadInput()
        {
            Dictionary<string, string> back; string error;
            Check(!KvCodec.TryRead(null, out back, out error), "null");
            Check(!KvCodec.TryRead("", out back, out error), "no header");
            Check(!KvCodec.TryRead("runeskald-kv 2\na=b\n", out back, out error), "other version");
            Check(!KvCodec.TryRead(KvCodec.Header + "\nnoequals\n", out back, out error), "no separator");
            Check(!KvCodec.TryRead(KvCodec.Header + "\n=value\n", out back, out error), "empty key");
            Check(!KvCodec.TryRead(KvCodec.Header + "\na=bad\\x\n", out back, out error), "bad escape");
            Check(!KvCodec.TryRead(KvCodec.Header + "\na=trailing\\\n", out back, out error), "trailing backslash");
            bool threw = false;
            try { KvCodec.Write(new Dictionary<string, string> { { "", "x" } }); } catch (ArgumentException) { threw = true; }
            Check(threw, "empty key refused at write");
        }

        private static void LoopbackOrder()
        {
            var q = new LoopbackQueue(10);
            Check(q.TryEnqueue(new LoopbackQueue.Item { ChannelHash = 1, Payload = new byte[4] }), "first");
            Check(q.TryEnqueue(new LoopbackQueue.Item { ChannelHash = 2, Payload = new byte[6], ToServer = true }), "second fills");
            Check(!q.TryEnqueue(new LoopbackQueue.Item { ChannelHash = 3, Payload = new byte[1] }), "over the limit refused");
            Check(q.TryEnqueue(new LoopbackQueue.Item { ChannelHash = 4, Payload = null }), "empty payload fits");
            Check(q.Count == 3 && q.Bytes == 10, "count and bytes");
            var all = q.TakeAll();
            Check(all.Count == 3 && all[0].ChannelHash == 1 && all[1].ChannelHash == 2 && all[1].ToServer && all[2].ChannelHash == 4, "order and direction kept");
            Check(q.Count == 0 && q.Bytes == 0, "emptied");
            Check(q.TryEnqueue(new LoopbackQueue.Item { Payload = new byte[10] }), "limit free again");
            bool threw = false;
            try { new LoopbackQueue(0); } catch (ArgumentOutOfRangeException) { threw = true; }
            Check(threw, "zero limit refused");
        }
    }
}
