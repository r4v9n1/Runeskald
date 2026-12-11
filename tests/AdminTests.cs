using System;
using System.Collections.Generic;
using System.Text;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    /// <summary>Admin panel logic: codecs, features per session, edit rules, the edit tracker and the mod matrix.</summary>
    internal static partial class Program
    {
        private static ModInfo Mod(string guid, int major, int minor, int patch)
        {
            return new ModInfo(guid, guid + " name", new SemVer(major, minor, patch), ModRequirement.EveryoneMustHave, VersionMatch.Minor);
        }

        private static ServerOverview SampleOverview()
        {
            var o = new ServerOverview { Runeskald = new SemVer(1, 1, 0), GameVersion = "0.221.4", BuiltNetworkVersion = 42, ServerKind = SessionKind.Host };
            o.Peers.Add(new PeerSummary
            {
                Number = 0, PlayerName = "Høst \U0001F600", IsServerProcess = true, IsLocalPlayerOfServer = true, IsAdmin = true,
                HasRuneskald = true, RuneskaldVersion = new SemVer(1, 1, 0), PingMs = 0,
                Mods = new List<ModInfo> { Mod("r4v9n1.runeskald", 1, 1, 0), Mod("r4v9n1.lightmyfire", 1, 2, 3) },
            });
            o.Peers.Add(new PeerSummary
            {
                Number = 1, PlayerName = "Ann", IsAdmin = false, HasRuneskald = true, RuneskaldVersion = new SemVer(1, 0, 2), PingMs = 87,
                Mods = new List<ModInfo> { Mod("r4v9n1.runeskald", 1, 0, 2) },
            });
            o.Peers.Add(new PeerSummary { Number = 2, PlayerName = "Bjørn", HasRuneskald = false, PingMs = -1 });
            return o;
        }

        private static void AdminOverviewRoundTrip()
        {
            var o = SampleOverview();
            byte[] b = AdminCodec.WriteOverview(o);
            ServerOverview r; string err;
            Check(AdminCodec.TryReadOverview(b, out r, out err), "read: " + err);
            Check(r.Runeskald == o.Runeskald && r.GameVersion == "0.221.4" && r.BuiltNetworkVersion == 42 && r.ServerKind == SessionKind.Host, "header");
            Check(r.Peers.Count == 3, "three rows");
            for (int i = 0; i < 3; i++)
            {
                var a = o.Peers[i]; var c = r.Peers[i];
                Check(a.Number == c.Number && a.PlayerName == c.PlayerName, "row " + i + " number and name");
                Check(a.IsServerProcess == c.IsServerProcess && a.IsLocalPlayerOfServer == c.IsLocalPlayerOfServer && a.IsAdmin == c.IsAdmin && a.HasRuneskald == c.HasRuneskald, "row " + i + " flags");
                Check(a.RuneskaldVersion == c.RuneskaldVersion && a.PingMs == c.PingMs && c.ModsShown, "row " + i + " version and ping");
                Check(a.Mods.Count == c.Mods.Count, "row " + i + " mod count");
                for (int k = 0; k < a.Mods.Count; k++)
                    Check(a.Mods[k].Guid == c.Mods[k].Guid && a.Mods[k].Name == c.Mods[k].Name && a.Mods[k].Version == c.Mods[k].Version && a.Mods[k].Requirement == c.Mods[k].Requirement && a.Mods[k].Match == c.Mods[k].Match, "row " + i + " mod " + k);
            }
            Check(r.Peers[2].PingMs == -1 && !r.Peers[2].RuneskaldVersion.HasValue, "unknown ping and version");
        }

        private static ConfigView SampleView()
        {
            var v = new ConfigView();
            var m = new ConfigViewMod { Id = "r4v9n1.lightmyfire", Locked = true, HasLockEntry = true };
            m.Entries.Add(new ConfigViewEntry { Section = "General", Key = "FeedRange", Kind = ConfigValueKind.Integer, TypeName = "Int32", Value = "8", DefaultValue = "5", Description = "Feed range in metres", Acceptable = "# Acceptable value range: From 1 to 20", Min = "1", Max = "20" });
            var choice = new ConfigViewEntry { Section = "General", Key = "Mode", Kind = ConfigValueKind.Choice, TypeName = "Speed", Value = "Fast", DefaultValue = "Slow" };
            choice.Options.AddRange(new[] { "Slow", "Medium", "Fast" });
            m.Entries.Add(choice);
            m.Entries.Add(new ConfigViewEntry { Section = "Server", Key = "Secret", ServerOnly = true, Kind = ConfigValueKind.Text, TypeName = "String", Value = "x", DefaultValue = "" });
            m.Entries.Add(new ConfigViewEntry { Section = "", Key = "visits", SyncedValue = true, Kind = ConfigValueKind.Other, TypeName = "value", Value = "AQID" });
            m.Entries.Add(new ConfigViewEntry { Section = "General", Key = "Long", Kind = ConfigValueKind.Text, TypeName = "String", Value = new string('v', 5000), DefaultValue = "" });
            v.Mods.Add(m);
            v.Mods.Add(new ConfigViewMod { Id = "r4v9n1.empty" });
            return v;
        }

        private static void AdminConfigViewRoundTrip()
        {
            var v = SampleView();
            ConfigView r; string err;
            Check(AdminCodec.TryReadConfigView(AdminCodec.WriteConfigView(v), out r, out err), "read: " + err);
            Check(r.Mods.Count == 2 && r.Mods[0].Id == "r4v9n1.lightmyfire" && r.Mods[0].Locked && r.Mods[0].HasLockEntry && r.Mods[0].Shown, "mod header");
            Check(r.Mods[1].Id == "r4v9n1.empty" && r.Mods[1].Entries.Count == 0 && r.Mods[1].Shown, "empty mod");
            var e = r.Mods[0].Entries;
            Check(e.Count == 5, "five entries");
            Check(e[0].Key == "FeedRange" && e[0].Kind == ConfigValueKind.Integer && e[0].Value == "8" && e[0].DefaultValue == "5" && e[0].Min == "1" && e[0].Max == "20" && e[0].Description == "Feed range in metres" && e[0].Acceptable.Contains("From 1 to 20"), "range entry");
            Check(!e[0].ServerOnly && !e[0].SyncedValue && !e[0].ValueCut, "range entry flags");
            Check(e[1].Kind == ConfigValueKind.Choice && e[1].Options.Count == 3 && e[1].Options[1] == "Medium" && e[1].Min == null && e[1].Max == null, "choice entry");
            Check(e[2].ServerOnly && !e[2].SyncedValue, "server only flag");
            Check(e[3].SyncedValue && e[3].Section == "", "synced value flag");
            Check(e[4].ValueCut && e[4].Value.Length == AdminCodec.MaxViewValueBytes, "a long value is cut and marked");
        }

        private static void AdminCodecRefusesBadInput()
        {
            string err;
            ServerOverview o; ConfigView v;
            byte[] good = AdminCodec.WriteOverview(SampleOverview());
            for (int cut = 0; cut < good.Length; cut += 7)
            {
                var part = new byte[cut];
                Buffer.BlockCopy(good, 0, part, 0, cut);
                Check(!AdminCodec.TryReadOverview(part, out o, out err), "truncated overview at " + cut);
            }
            var trailing = new byte[good.Length + 1];
            Buffer.BlockCopy(good, 0, trailing, 0, good.Length);
            Check(!AdminCodec.TryReadOverview(trailing, out o, out err) && err == "trailing bytes", "trailing overview bytes: " + err);

            // Peer count 1025: header (12 + 2 + 7 + 4 + 1) then the count.
            byte[] head = AdminCodec.WriteOverview(new ServerOverview { GameVersion = "0.221.4" });
            BitConverter.GetBytes(AdminCodec.MaxPeers + 1).CopyTo(head, head.Length - 4);
            Check(!AdminCodec.TryReadOverview(head, out o, out err) && err.Contains("out of range"), "over 1024 peers: " + err);

            byte[] vg = AdminCodec.WriteConfigView(SampleView());
            var vt = new byte[vg.Length + 1];
            Buffer.BlockCopy(vg, 0, vt, 0, vg.Length);
            Check(!AdminCodec.TryReadConfigView(vt, out v, out err), "trailing view bytes");
            var vc = new byte[vg.Length - 3];
            Buffer.BlockCopy(vg, 0, vc, 0, vc.Length);
            Check(!AdminCodec.TryReadConfigView(vc, out v, out err), "truncated view");

            var many = new ConfigView();
            many.Mods.Add(new ConfigViewMod { Id = "a" });
            byte[] mb = AdminCodec.WriteConfigView(many);
            BitConverter.GetBytes(AdminCodec.MaxEntries + 1).CopyTo(mb, mb.Length - 4);
            Check(!AdminCodec.TryReadConfigView(mb, out v, out err) && err.Contains("entry count"), "over 4096 entries: " + err);

            var opt = new ConfigView();
            var om = new ConfigViewMod { Id = "a" };
            om.Entries.Add(new ConfigViewEntry { Key = "k", Kind = ConfigValueKind.Choice });
            opt.Mods.Add(om);
            byte[] ob = AdminCodec.WriteConfigView(opt);
            BitConverter.GetBytes(AdminCodec.MaxOptions + 1).CopyTo(ob, ob.Length - 4);
            Check(!AdminCodec.TryReadConfigView(ob, out v, out err) && err.Contains("option count"), "over 256 options: " + err);

            AdminReplyStatus st; byte[] body;
            byte[] reply = AdminCodec.WriteReply((byte)AdminRequestKind.Overview, AdminReplyStatus.Ok, new byte[] { 1, 2 });
            Check(AdminCodec.TryReadReply(reply, AdminRequestKind.Overview, out st, out body, out err) && body.Length == 2, "reply ok");
            reply[0] = 9;
            Check(!AdminCodec.TryReadReply(reply, AdminRequestKind.Overview, out st, out body, out err) && err.Contains("protocol"), "unknown reply protocol");
            reply[0] = AdminCodec.Protocol;
            Check(!AdminCodec.TryReadReply(reply, AdminRequestKind.ConfigView, out st, out body, out err), "reply to another request");
            byte p, k;
            Check(AdminCodec.TryReadRequest(AdminCodec.WriteRequest(AdminRequestKind.ServerReport), out p, out k, out err) && p == AdminCodec.Protocol && k == 3, "request round trip");
            Check(!AdminCodec.TryReadRequest(new byte[] { 1, 1, 0 }, out p, out k, out err), "request trailing byte");
            Check(!AdminCodec.TryReadRequest(new byte[] { 1 }, out p, out k, out err), "request truncated");
            Check(!AdminCodec.IsKnownKind(0) && !AdminCodec.IsKnownKind(4) && AdminCodec.IsKnownKind(2), "known kinds");

            string cfg, sec, key, val; ConfigEditResult res;
            byte[] er = AdminCodec.WriteEditResult("m", "s", "k", ConfigEditResult.Applied, "1");
            er[er.Length - 6] = 7; // the result byte (before int32 length 1 and one value byte)
            Check(!AdminCodec.TryReadEditResult(er, out cfg, out sec, out key, out res, out val, out err) && err.Contains("unknown edit result"), "edit result above 6: " + err);
            byte[] ep = AdminCodec.WriteEditResult("m", "s", "k", ConfigEditResult.Applied, "1");
            ep[0] = 2;
            Check(!AdminCodec.TryReadEditResult(ep, out cfg, out sec, out key, out res, out val, out err), "edit result unknown protocol");
            string text;
            Check(AdminCodec.TryReadText(AdminCodec.WriteText("report ✓"), out text, out err) && text == "report ✓", "text round trip");
            Check(!AdminCodec.TryReadText(new byte[] { 255, 255, 255, 127 }, out text, out err), "text length over 1 MiB refused");
        }

        private static void AdminCodecCutsOnCharacterBoundary()
        {
            var sb = new StringBuilder();
            while (Encoding.UTF8.GetByteCount(sb.ToString()) < 600) sb.Append("æ\U0001F600");
            string longText = sb.ToString();
            var v = new ConfigView();
            var m = new ConfigViewMod { Id = "m" };
            m.Entries.Add(new ConfigViewEntry { Section = "S", Key = "K", Kind = ConfigValueKind.Text, Description = longText, Acceptable = longText });
            v.Mods.Add(m);
            ConfigView r; string err;
            Check(AdminCodec.TryReadConfigView(AdminCodec.WriteConfigView(v), out r, out err), "read: " + err);
            string d = r.Mods[0].Entries[0].Description;
            int bytes = Encoding.UTF8.GetByteCount(d);
            Check(bytes <= 512 && bytes > 500, "at most 512 bytes, got " + bytes);
            Check(longText.StartsWith(d, StringComparison.Ordinal), "a prefix of the original");
            Check(!char.IsHighSurrogate(d[d.Length - 1]), "no half surrogate pair at the end");
            Check(!d.Contains("�"), "no broken character");
            string cut = ReportText.FitUtf8("ab\U0001F600", 5);
            Check(cut == "ab", "an emoji that does not fit is left out whole");
        }

        private static void AdminViewOverLimitMarksRest()
        {
            var v = new ConfigView();
            for (int i = 0; i < 40; i++)
            {
                var m = new ConfigViewMod { Id = "mod" + i };
                for (int k = 0; k < 40; k++)
                    m.Entries.Add(new ConfigViewEntry { Section = "S", Key = "K" + k, Kind = ConfigValueKind.Text, Value = new string('x', 4000), DefaultValue = new string('y', 4000) });
                v.Mods.Add(m);
            }
            byte[] b = AdminCodec.WriteConfigView(v);
            Check(b.Length <= AdminCodec.ReplyLimitBytes && b.Length <= AdminCodec.ChannelMaxBytes, "at most 3.5 MiB, got " + b.Length);
            ConfigView r; string err;
            Check(AdminCodec.TryReadConfigView(b, out r, out err), "read: " + err);
            Check(r.Mods.Count == 40, "every mod is listed");
            int shown = 0; bool hiddenSeen = false;
            foreach (var m in r.Mods)
            {
                if (m.Shown) { Check(!hiddenSeen, "no mod shown after the first not shown"); Check(m.Entries.Count == 40, "shown mods are whole"); shown++; }
                else { hiddenSeen = true; Check(m.Entries.Count == 0, "not shown has no entries"); }
            }
            Check(shown > 0 && hiddenSeen, "some shown (" + shown + "), the rest not shown");
        }

        private static void AdminOverviewStaysUnderChannelMax()
        {
            var o = new ServerOverview { Runeskald = new SemVer(1, 1, 0), GameVersion = "0.221.4" };
            for (int p = 0; p < 8; p++)
            {
                var row = new PeerSummary { Number = p, PlayerName = "p" + p, HasRuneskald = true, RuneskaldVersion = new SemVer(1, 1, 0), IsServerProcess = p == 0 };
                for (int i = 0; i < 1000; i++) row.Mods.Add(new ModInfo(p + "." + i + new string('g', 480), new string('n', 480), new SemVer(1, 0, i), ModRequirement.NotChecked, VersionMatch.Any));
                o.Peers.Add(row);
            }
            byte[] one = HelloCodec.Write(new Hello { HandshakeProtocol = 1, LibraryVersion = new SemVer(1, 1, 0), Mods = o.Peers[1].Mods });
            Check(one.Length > 900 * 1024 && one.Length <= AdminCodec.MaxHelloBytes, "each hello is about 1 MiB: " + one.Length);
            byte[] b = AdminCodec.WriteOverview(o);
            Check(b.Length <= AdminCodec.ReplyLimitBytes && b.Length < AdminCodec.ChannelMaxBytes, "under the channel max: " + b.Length);
            ServerOverview r; string err;
            Check(AdminCodec.TryReadOverview(b, out r, out err), "read: " + err);
            Check(r.Peers.Count == 8, "every peer listed");
            int shown = 0;
            foreach (var p in r.Peers) if (p.ModsShown) { shown++; Check(p.Mods.Count == 1000, "a shown list is whole"); }
            Check(shown >= 2 && shown < 8, "some lists shown, the rest marked not shown: " + shown);
            Check(!r.Peers[7].ModsShown && r.Peers[7].PlayerName == "p7", "a row past the cap keeps its name and is marked");
        }

        private static void EditResultRoundTrip()
        {
            foreach (ConfigEditResult res in new[] { ConfigEditResult.Applied, ConfigEditResult.Unchanged, ConfigEditResult.UnknownMod, ConfigEditResult.UnknownEntry, ConfigEditResult.ServerOnly, ConfigEditResult.BadValue, ConfigEditResult.OutOfRange })
            {
                byte[] b = AdminCodec.WriteEditResult("r4v9n1.lightmyfire", "General", "FeedRange", res, "12");
                string id, s, k, v, err; ConfigEditResult r;
                Check(AdminCodec.TryReadEditResult(b, out id, out s, out k, out r, out v, out err), "read " + res + ": " + err);
                Check(id == "r4v9n1.lightmyfire" && s == "General" && k == "FeedRange" && r == res && v == "12", "fields of " + res);
                var t = new byte[b.Length + 1];
                Buffer.BlockCopy(b, 0, t, 0, b.Length);
                Check(!AdminCodec.TryReadEditResult(t, out id, out s, out k, out r, out v, out err), "trailing byte refused");
                var c = new byte[b.Length - 1];
                Buffer.BlockCopy(b, 0, c, 0, c.Length);
                Check(!AdminCodec.TryReadEditResult(c, out id, out s, out k, out r, out v, out err), "truncated refused");
            }
            bool threw = false;
            try { AdminCodec.WriteEditResult("m", "s", "k", ConfigEditResult.NotAdmin, ""); } catch (ArgumentException) { threw = true; }
            Check(threw, "client-side results never go on the wire");
            string id2, s2, k2, v2, e2; ConfigEditResult r2;
            Check(AdminCodec.TryReadEditResult(AdminCodec.WriteEditResult("m", "s", "k", ConfigEditResult.Applied, new string('z', 70000)), out id2, out s2, out k2, out r2, out v2, out e2) && v2 == "", "a value over 64 KiB is sent as unknown");
        }

        private static void ConfigEditRulesEveryResult()
        {
            Check(ConfigEditRules.Decide(false, false, true, true, false) == ConfigEditResult.UnknownEntry, "unknown entry");
            Check(ConfigEditRules.Decide(true, true, true, true, false) == ConfigEditResult.ServerOnly, "server only");
            Check(ConfigEditRules.Decide(true, false, false, true, false) == ConfigEditResult.BadValue, "bad value");
            Check(ConfigEditRules.Decide(true, false, true, false, false) == ConfigEditResult.OutOfRange, "out of range");
            Check(ConfigEditRules.Decide(true, false, true, true, true) == ConfigEditResult.Unchanged, "unchanged");
            Check(ConfigEditRules.Decide(true, false, true, true, false) == ConfigEditResult.Applied, "applied");
            Check(ConfigEditRules.Decide(true, true, false, false, true) == ConfigEditResult.ServerOnly, "server only wins over a bad value");
        }

        private static void ConfigEditFormChecks()
        {
            string n, e;
            Check(ConfigEditForm.Check(ConfigValueKind.Bool, "TRUE", null, null, null, out n, out e) && n == "true", "bool TRUE");
            Check(!ConfigEditForm.Check(ConfigValueKind.Bool, "yes", null, null, null, out n, out e), "bool yes refused");
            Check(ConfigEditForm.Check(ConfigValueKind.Integer, "12", null, null, null, out n, out e) && n == "12", "integer 12");
            Check(!ConfigEditForm.Check(ConfigValueKind.Integer, "1.5", null, null, null, out n, out e), "integer 1.5 refused");
            Check(ConfigEditForm.Check(ConfigValueKind.Decimal, "0,5", null, null, null, out n, out e) && n == "0.5", "decimal 0,5 gives 0.5, got " + n);
            Check(!ConfigEditForm.Check(ConfigValueKind.Decimal, "NaN", null, null, null, out n, out e), "NaN refused");
            Check(ConfigEditForm.Check(ConfigValueKind.Choice, "medium", null, null, new[] { "Slow", "Medium", "Fast" }, out n, out e) && n == "Medium", "choice normalized");
            Check(!ConfigEditForm.Check(ConfigValueKind.Choice, "turbo", null, null, new[] { "Slow", "Medium" }, out n, out e), "unknown choice refused");
            Check(!ConfigEditForm.Check(ConfigValueKind.Integer, "11", "1", "10", null, out n, out e) && e.Contains("highest"), "11 over max 10 refused");
            Check(!ConfigEditForm.Check(ConfigValueKind.Integer, "0", "1", "10", null, out n, out e) && e.Contains("lowest"), "0 under min 1 refused");
            Check(ConfigEditForm.Check(ConfigValueKind.Integer, "10", "1", "10", null, out n, out e), "10 at max ok");
            Check(!ConfigEditForm.Check(ConfigValueKind.Decimal, "2.5", "0", "2", null, out n, out e), "decimal over max refused");
            Check(ConfigEditForm.Check(ConfigValueKind.Text, "hello", null, null, null, out n, out e) && n == "hello", "text");
            Check(!ConfigEditForm.Check(ConfigValueKind.Text, new string('a', 64 * 1024 + 1), null, null, null, out n, out e), "text over 64 KiB refused");
            Check(ConfigEditForm.Check(ConfigValueKind.Other, new string('a', 64 * 1024), null, null, null, out n, out e), "64 KiB exactly ok");
        }

        private static void EditTrackerOldestFirst()
        {
            var t = new EditTracker();
            var got = new List<string>();
            string a = EditTracker.Key("m", "S", "A"), b = EditTracker.Key("m", "S", "B");
            t.Add(a, 0, 10, (r, v) => got.Add("a1 " + r + " " + v));
            t.Add(b, 0, 10, (r, v) => got.Add("b1 " + r + " " + v));
            t.Add(a, 0, 10, (r, v) => got.Add("a2 " + r + " " + v));
            Check(t.Answer(a, ConfigEditResult.Applied, "1") == 2, "first answer delivered");
            Check(got.Count == 1 && got[0] == "a1 Applied 1", "oldest edit of the entry: " + string.Join("|", got.ToArray()));
            Check(t.PendingCount == 2, "the other entry and the second edit wait");
            Check(t.Answer(a, ConfigEditResult.OutOfRange, "1") == 2 && got[1] == "a2 OutOfRange 1", "second answer to the second edit");
            Check(t.PendingCount == 1, "entry B untouched");
            Check(t.Answer(b, ConfigEditResult.Unchanged, "x") == 2 && got[2] == "b1 Unchanged x", "B answered");
        }

        private static void EditTrackerTimeoutAndReset()
        {
            var t = new EditTracker();
            int noAnswer = 0, ended = 0, other = 0;
            string k = EditTracker.Key("m", "S", "K");
            t.Add(k, 0, 10, (r, v) => { if (r == ConfigEditResult.NoAnswer) noAnswer++; else other++; });
            t.Tick(9.9);
            Check(noAnswer == 0, "not before the time-out");
            t.Tick(10.0);
            Check(noAnswer == 1, "NoAnswer at the time-out");
            t.Tick(20.0);
            Check(noAnswer == 1, "exactly once");
            Check(t.Answer(k, ConfigEditResult.Applied, "1") == 0 && other == 0, "a late answer is ignored");
            t.Add(k, 30, 10, (r, v) => { if (r == ConfigEditResult.Ended) ended++; });
            t.Add(EditTracker.Key("m", "S", "L"), 30, 10, (r, v) => { if (r == ConfigEditResult.Ended) ended++; });
            t.Reset(ConfigEditResult.Ended);
            Check(ended == 2 && t.PendingCount == 0, "Reset answers Ended to all");
        }

        private static void EditTrackerThrowingCallback()
        {
            var t = new EditTracker();
            int errors = 0, ok = 0;
            t.CallbackError = e => errors++;
            string k = EditTracker.Key("m", "S", "K");
            t.Add(k, 0, 5, (r, v) => { throw new InvalidOperationException("mod bug"); });
            t.Add(k, 0, 5, (r, v) => ok++);
            t.Add(k, 0, 5, (r, v) => { throw new InvalidOperationException("mod bug 2"); });
            t.Add(k, 0, 5, (r, v) => ok++);
            t.Answer(k, ConfigEditResult.Applied, "1");
            t.Answer(k, ConfigEditResult.Applied, "1");
            t.Tick(6);
            Check(errors == 2 && ok == 2, "contained (" + errors + " errors, " + ok + " ok)");
        }

        // A ConfigurationManager edit (no callback) then a panel edit of the same entry: each answer goes to its own edit.
        private static void EditTrackerBothEditPaths()
        {
            var t = new EditTracker();
            string k = EditTracker.Key("r4v9n1.lightmyfire", "General", "FeedRange");
            ConfigEditResult? panel = null; string panelValue = null;
            t.Add(k, 0, 60, null);
            t.Add(k, 0, 60, (r, v) => { panel = r; panelValue = v; });
            Check(t.Answer(k, ConfigEditResult.OutOfRange, "8") == 1, "the first answer belongs to the ConfigurationManager edit");
            Check(!panel.HasValue, "the panel edit still waits");
            Check(t.Answer(k, ConfigEditResult.Applied, "12") == 2, "the second answer reaches the panel");
            Check(panel == ConfigEditResult.Applied && panelValue == "12", "the panel gets its own answer");
            Check(t.Answer(k, ConfigEditResult.Applied, "12") == 0, "nothing left: an extra answer is unmatched");
        }

        // Two admins edit the same entry; the server applies in arrival order and answers each sender. Single player and a
        // host deliver both ways through the loopback queue (the local client is the sender).
        private static void EditResultsReachTheirSender()
        {
            string guid = "r4v9n1.lightmyfire";
            string key = EditTracker.Key(guid, "General", "FeedRange");
            string serverValue = "5";
            var admin = new Dictionary<int, EditTracker> { { 1, new EditTracker() }, { 2, new EditTracker() } };
            var answers = new Dictionary<int, List<string>> { { 1, new List<string>() }, { 2, new List<string>() } };
            var toServer = new List<KeyValuePair<int, byte[]>>();
            var toClient = new List<KeyValuePair<int, byte[]>>();
            Action<int, string> send = (who, value) =>
            {
                int w = who;
                admin[w].Add(key, 0, 60, (r, v) => answers[w].Add(r + " " + v));
                toServer.Add(new KeyValuePair<int, byte[]>(w, ConfigCodec.WriteEdit(guid, new ConfigValue("General", "FeedRange", value))));
            };
            send(1, "7"); send(2, "9"); send(1, "9");
            foreach (var m in toServer)
            {
                string id; ConfigValue cv; string err;
                Check(ConfigCodec.TryReadEdit(m.Value, out id, out cv, out err), "server reads the edit");
                var res = ConfigEditRules.Decide(true, false, true, true, cv.Value == serverValue);
                if (res == ConfigEditResult.Applied) serverValue = cv.Value;
                toClient.Add(new KeyValuePair<int, byte[]>(m.Key, AdminCodec.WriteEditResult(id, cv.Section, cv.Key, res, serverValue)));
            }
            foreach (var m in toClient)
            {
                string id, s, k, v, err; ConfigEditResult r;
                Check(AdminCodec.TryReadEditResult(m.Value, out id, out s, out k, out r, out v, out err), "client reads the result");
                Check(admin[m.Key].Answer(EditTracker.Key(id, s, k), r, v) == 2, "the sender had the edit waiting");
            }
            Check(answers[1].Count == 2 && answers[1][0] == "Applied 7" && answers[1][1] == "Unchanged 9", "admin 1: " + string.Join("|", answers[1].ToArray()));
            Check(answers[2].Count == 1 && answers[2][0] == "Applied 9", "admin 2: " + string.Join("|", answers[2].ToArray()));
            Check(serverValue == "9", "the later edit is the server's value");

            // Loopback: the local player is the sender; the edit goes ToServer and its result comes back ToServer = false.
            var loop = new LoopbackQueue(1 << 20);
            var local = new EditTracker();
            ConfigEditResult? got = null;
            local.Add(key, 0, 60, (r, v) => got = r);
            Check(loop.TryEnqueue(new LoopbackQueue.Item { ToServer = true, Payload = ConfigCodec.WriteEdit(guid, new ConfigValue("General", "FeedRange", "3")) }), "edit queued");
            foreach (var item in loop.TakeAll())
            {
                Check(item.ToServer, "the edit reaches the server side");
                string id; ConfigValue cv; string err;
                Check(ConfigCodec.TryReadEdit(item.Payload, out id, out cv, out err), "loopback edit read");
                Check(EditResultRules.ShouldSend(true, null), "the local player always gets its result");
                loop.TryEnqueue(new LoopbackQueue.Item { ToServer = false, Payload = AdminCodec.WriteEditResult(id, cv.Section, cv.Key, ConfigEditResult.Applied, cv.Value) });
            }
            Check(got == null, "the result waits for the next loopback delivery");
            foreach (var item in loop.TakeAll())
            {
                Check(!item.ToServer, "the result goes to the local client");
                string id, s, k, v, err; ConfigEditResult r;
                Check(AdminCodec.TryReadEditResult(item.Payload, out id, out s, out k, out r, out v, out err), "loopback result read");
                local.Answer(EditTracker.Key(id, s, k), r, v);
            }
            Check(got == ConfigEditResult.Applied, "loopback delivers the result");
        }

        private static void EditResultOnlyToNewClients()
        {
            Check(EditResultRules.ShouldSend(true, null), "local player");
            Check(EditResultRules.ShouldSend(false, new SemVer(1, 1, 0)), "client 1.1.0");
            Check(EditResultRules.ShouldSend(false, new SemVer(2, 0, 0)), "client 2.0.0");
            Check(!EditResultRules.ShouldSend(false, new SemVer(1, 0, 2)), "client 1.0.2 does not know the channel");
            Check(!EditResultRules.ShouldSend(false, null), "client without a known Runeskald version");
        }

        private static void AdminFeaturesPerSession()
        {
            var v110 = new SemVer(1, 1, 0); var v102 = new SemVer(1, 0, 2);
            var f = AdminRules.Features(SessionKind.None, false, null, null);
            Check(!f.ShowPanel && !f.QueryServer && !f.Edit && f.EditRefusal == ConfigEditResult.NotConnected, "none");
            foreach (var k in new[] { SessionKind.SinglePlayer, SessionKind.Host })
            {
                f = AdminRules.Features(k, true, null, null);
                Check(f.ShowPanel && f.QueryServer && f.Edit && f.ShowPlayers && f.Reason == "", k + " queries and edits");
            }
            f = AdminRules.Features(SessionKind.Client, true, true, v110);
            Check(f.ShowPanel && f.QueryServer && f.Edit && f.ShowPlayers, "admin client, server 1.1.0");
            f = AdminRules.Features(SessionKind.Client, true, true, v102);
            Check(f.ShowPanel && !f.QueryServer && !f.Edit && !f.ShowPlayers && f.EditRefusal == ConfigEditResult.ServerTooOld && f.Reason.Contains("1.0.2"), "server 1.0.2: " + f.Reason);
            f = AdminRules.Features(SessionKind.Client, false, true, v110);
            Check(f.ShowPanel && !f.QueryServer && !f.Edit && !f.ShowPlayers && f.EditRefusal == ConfigEditResult.NotAdmin, "non-admin read-only");
            f = AdminRules.Features(SessionKind.Client, true, false, null);
            Check(f.ShowPanel && !f.QueryServer && !f.Edit && f.EditRefusal == ConfigEditResult.NotConnected && f.Reason.Contains("no Runeskald"), "server without Runeskald: NotConnected");
            f = AdminRules.Features(SessionKind.Client, false, false, null);
            Check(f.EditRefusal == ConfigEditResult.NotConnected, "server without Runeskald answers the same for non-admins");
            f = AdminRules.Features(SessionKind.Client, true, null, null);
            Check(f.ShowPanel && !f.QueryServer && f.EditRefusal == ConfigEditResult.NotConnected, "server unknown: no query");
            f = AdminRules.Features(SessionKind.DedicatedServer, true, null, null);
            Check(!f.ShowPanel && !f.QueryServer && !f.Edit, "dedicated server: no panel");
            Check(AdminRules.FirstServerVersionWithAdmin == new SemVer(1, 1, 0), "first admin version is 1.1.0");
        }

        private static void PanelHotkeyRules()
        {
            Check(AdminRules.HotkeyAction(false, false, true) == PanelHotkeyAction.Open, "opens in a session with no window open");
            Check(AdminRules.HotkeyAction(false, true, true) == PanelHotkeyAction.None, "not over a game window");
            Check(AdminRules.HotkeyAction(false, false, false) == PanelHotkeyAction.None, "not outside a session");
            Check(AdminRules.HotkeyAction(true, true, true) == PanelHotkeyAction.Close, "closes always");
            Check(AdminRules.HotkeyAction(true, false, false) == PanelHotkeyAction.Close, "closes outside a session too");
        }

        private static void ModMatrixCases()
        {
            var server = new List<ModInfo> { Mod("a", 1, 0, 0), Mod("b", 2, 0, 0) };
            var peers = new List<PeerSummary>
            {
                new PeerSummary { Number = 0, IsServerProcess = true, HasRuneskald = true, Mods = server },
                new PeerSummary { Number = 1, PlayerName = "Ann", HasRuneskald = true, Mods = new List<ModInfo> { Mod("a", 1, 0, 0), Mod("b", 2, 0, 0) } },
                new PeerSummary { Number = 2, PlayerName = "Bo", HasRuneskald = true, Mods = new List<ModInfo> { Mod("a", 1, 0, 1), Mod("c", 3, 0, 0) } },
                new PeerSummary { Number = 3, PlayerName = "Cy", HasRuneskald = false },
            };
            var rows = ModMatrix.Build(server, peers);
            Check(rows.Count == 3, "a, b and the extra c");
            var a = rows[0]; var b = rows[1]; var c = rows[2];
            Check(a.Guid == "a" && a.PlayersKnown == 2 && a.PlayersSame == 1 && a.Different.Count == 1 && a.Different[0] == "#2 Bo 1.0.1" && a.PlayersUnknown == 1, "a: " + a.Describe());
            Check(b.PlayersSame == 1 && b.Missing.Count == 1 && b.Missing[0] == "#2", "b missing on #2: " + b.Describe());
            Check(!c.ServerVersion.HasValue && c.ExtraOn.Count == 1 && c.ExtraOn[0] == "#2 3.0.0", "c only on a client: " + c.Describe());
            Check(a.Describe().Contains("1 of 2 players same") && a.Describe().Contains("different: #2 Bo 1.0.1") && a.Describe().Contains("unknown: 1"), "row text: " + a.Describe());
            var diff = ModMatrix.PeerDifferences(server, peers[2]);
            Check(diff.Count == 3, "Bo: different a, missing b, extra c: " + string.Join("|", diff.ToArray()));
            Check(ModMatrix.PeerDifferences(server, peers[3])[0].Contains("no Runeskald"), "no Runeskald: mods unknown");
            Check(ModMatrix.PeerDifferences(server, peers[1]).Count == 0, "same mods: no lines");
        }

        private static void OwnershipCounters()
        {
            var net = new SimNet();
            var host = net.Add(1, true);
            var client = net.Add(2, true);
            net.Add(3, false);
            var own = net.Spawn(1, 2, 1);
            var hosts = net.Spawn(2, 1, 1);
            var silent = net.Spawn(3, 3, 1);
            var o1 = new Outcome(); var o2 = new Outcome(); var o3 = new Outcome(); var o4 = new Outcome();
            Ask(net, client, own, o1);
            Ask(net, client, hosts, o2);
            Ask(net, client, silent, o3, 1f);
            net.Run(2f);
            o1.Expect(OwnershipResult.Granted, "owned at once");
            o2.Expect(OwnershipResult.Granted, "after the hand-over");
            o3.Expect(OwnershipResult.NoAnswer, "silent owner");
            var silent2 = net.Spawn(4, 3, 1);
            Ask(net, client, silent2, o4, 5f);
            client.Protocol.Reset(OwnershipResult.Ended);
            o4.Expect(OwnershipResult.Ended, "session end");
            long[] counts = client.Protocol.ResultCounts;
            Check(counts[(int)OwnershipResult.Granted] == 2, "two granted, got " + counts[(int)OwnershipResult.Granted]);
            Check(counts[(int)OwnershipResult.NoAnswer] == 1, "one NoAnswer");
            Check(counts[(int)OwnershipResult.Ended] == 1, "one Ended");
            long sum = 0; foreach (var c in counts) sum += c;
            Check(sum == 4, "every finished request counted once, got " + sum);
            counts[0] = 99;
            Check(client.Protocol.ResultCounts[0] == 2, "the counts are a copy");

            var h1 = net.Spawn(5, 1, 1);
            var h2 = net.Spawn(6, 1, 1);
            Check(host.Protocol.HoldCount(0f) == 0, "no holds");
            Check(host.Protocol.Hold(h1, 0f, 5f) && host.Protocol.Hold(h2, 0f, 2f), "the owner holds");
            Check(host.Protocol.HoldCount(1f) == 2, "two holds");
            host.Protocol.Release(h1);
            Check(host.Protocol.HoldCount(1f) == 1, "release drops one");
            Check(host.Protocol.HoldCount(2.5f) == 0, "expiry drops the other");
        }
    }
}
