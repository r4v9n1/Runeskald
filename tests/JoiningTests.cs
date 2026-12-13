using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    /// <summary>Step B "Joining": package ids, refusal lists, the content report, the reject block and the content check.</summary>
    internal static partial class Program
    {
        private static string Hex(byte[] b)
        {
            var sb = new StringBuilder(b.Length * 2);
            foreach (var x in b) sb.Append(x.ToString("X2"));
            return sb.ToString();
        }

        private static bool IsAscii(string s)
        {
            foreach (char c in s) if (c > 127) return false;
            return true;
        }

        private static int Count(string text, string part)
        {
            int n = 0, i = 0;
            while ((i = text.IndexOf(part, i, StringComparison.Ordinal)) >= 0) { n++; i += part.Length; }
            return n;
        }

        private static void JoinHelloV1BytesUnchanged()
        {
            var h = new Hello { HandshakeProtocol = 1, LibraryVersion = new SemVer(1, 0, 2) };
            h.Mods.Add(new ModInfo("r4v9n1.inventorylink", "InventoryLink", new SemVer(1, 1, 1), ModRequirement.EveryoneMustHave, VersionMatch.Minor, new SemVer(1, 1, 0)));
            h.Mods.Add(new ModInfo("example.other", "Other Mod ÆØÅ", new SemVer(0, 0, 1), ModRequirement.NotChecked, VersionMatch.Any));
            // Written by hand from the 1.0.x format (int32 protocol, version, count; per mod ushort-length UTF-8 strings, version, rule bytes, minimum).
            const string golden = "01000000010000000000000002000000020000001400723476396E312E696E76656E746F72796C696E6B0D00496E76656E746F72794C696E6B0100000001000000010000000001010100000001000000000000000D006578616D706C652E6F7468657210004F74686572204D6F6420C386C398C385000000000000000001000000040300";
            Check(Hex(HelloCodec.Write(h)) == golden, "hello bytes equal the 1.0.x bytes: " + Hex(HelloCodec.Write(h)));
            h.Mods[0].PackageId = "R4V9N1-InventoryLink";
            Check(Hex(HelloCodec.Write(h)) == golden, "a package id does not change the hello bytes");
        }

        private static void JoinPackageIdForms()
        {
            Check(PackageIds.IsValid("R4V9N1-InventoryLink"), "R4V9N1-InventoryLink valid");
            Check(PackageIds.IsValid("denikson-BepInExPack_Valheim"), "denikson-BepInExPack_Valheim valid");
            foreach (var bad in new[] { null, "", "-x", "x-", "a-b-c", "a b-c", "ÆØ-x", "x", new string('a', 64) + "-" + new string('b', 64) })
                Check(!PackageIds.IsValid(bad), "invalid: '" + bad + "'");
            Check((new string('a', 64) + "-" + new string('b', 64)).Length == 129, "the long case is 129 characters");
            Check(PackageIds.IsValid(new string('a', 63) + "-" + new string('b', 64)), "128 characters is still valid");
            string ns, name;
            Check(PackageIds.TrySplit("R4V9N1-InventoryLink", out ns, out name) && ns == "R4V9N1" && name == "InventoryLink", "split at the dash");
            Check(!PackageIds.TrySplit("a-b-c", out ns, out name) && ns == null && name == null, "invalid id does not split");
        }

        private static void JoinPackageIdUrl()
        {
            Check(PackageIds.ThunderstoreUrl("R4V9N1-InventoryLink") == "https://thunderstore.io/c/valheim/p/R4V9N1/InventoryLink/", "url");
            Check(PackageIds.ThunderstoreUrl("not valid") == null && PackageIds.ThunderstoreUrl(null) == null, "invalid id has no url");
            Check(PackageIds.HexiumUrl("R4V9N1-InventoryLink") == "https://valheim.hexium.gg/mods/R4V9N1/InventoryLink", "hexium url");
            Check(PackageIds.HexiumUrl("not valid") == null && PackageIds.HexiumUrl(null) == null, "invalid id has no hexium url");
        }

        private static void JoinPackageIdInstallFolder()
        {
            Check(PackageIds.FromInstallFolder("R4V9N1-InventoryLink", "InventoryLink") == "R4V9N1-InventoryLink", "mod manager folder");
            Check(PackageIds.FromInstallFolder("InventoryLink", "InventoryLink") == null, "manual install folder");
            Check(PackageIds.FromInstallFolder("R4V9N1-Other", "InventoryLink") == null, "folder of another package");
            Check(PackageIds.FromInstallFolder("plugins", "X") == null, "plugins folder");
            Check(PackageIds.FromInstallFolder("R4V9N1-InventoryLink", null) == null, "no manifest name");
        }

        private static void JoinProblemActions()
        {
            var p = Compatibility.Evaluate(new[] { M("Alpha", "1.2.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor) }, new ModInfo[0]);
            Check(p.Count == 1 && p[0].Action == ProblemAction.Install && p[0].ModName == "Alpha" && p[0].Needed == SemVer.Parse("1.2.0") && !p[0].Installed.HasValue, "install");
            Check(p[0].Message == "Alpha 1.2.0 is required by the server but is not installed. Install Alpha 1.2.0 to join.", "install text");
            p = Compatibility.Evaluate(new ModInfo[0], new[] { M("Beta", "2.0.1", ModRequirement.ServerMustHave, VersionMatch.Minor) });
            Check(p.Count == 1 && p[0].Action == ProblemAction.Remove && p[0].ModName == "Beta" && !p[0].Needed.HasValue && p[0].Installed == SemVer.Parse("2.0.1"), "remove");
            Check(p[0].Message == "Beta 2.0.1 is installed but the server does not have it. Disable Beta to join this server, or ask the server admin to install it.", "remove text");
            p = Compatibility.Evaluate(new[] { M("Gamma", "1.2.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor) }, new[] { M("Gamma", "1.3.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor) });
            Check(p.Count == 1 && p[0].Action == ProblemAction.ChangeVersion && p[0].Needed == SemVer.Parse("1.2.0") && p[0].Installed == SemVer.Parse("1.3.0"), "change version");
            Check(p[0].Message == "Gamma: server has 1.2.0, you have 1.3.0 (major and minor version must match). Install Gamma 1.2.0 to join this server.", "change text");
            p = Compatibility.Evaluate(new[] { M("Delta", "1.5.0", ModRequirement.EveryoneMustHave, VersionMatch.Major, "1.4.0") }, new[] { M("Delta", "1.3.0", ModRequirement.EveryoneMustHave, VersionMatch.Major) });
            Check(p.Count == 1 && p[0].Action == ProblemAction.Update && p[0].Needed == SemVer.Parse("1.4.0") && p[0].Installed == SemVer.Parse("1.3.0"), "update");
            Check(p[0].Message == "Delta: the server needs at least 1.4.0, you have 1.3.0. Update Delta to 1.4.0 or newer.", "update text");
            p = Compatibility.Evaluate(new[] { M("Eps", "1.2.0", ModRequirement.EveryoneMustHave, VersionMatch.Major) }, new[] { M("Eps", "1.6.0", ModRequirement.EveryoneMustHave, VersionMatch.Major, "1.3.0") });
            Check(p.Count == 1 && p[0].Action == ProblemAction.ServerUpdate && p[0].Needed == SemVer.Parse("1.3.0") && p[0].Installed == SemVer.Parse("1.2.0"), "server update");
            Check(p[0].Message == "Eps: your version needs a server with at least 1.3.0, the server has 1.2.0. Ask the server admin to update Eps to 1.3.0 or newer.", "server update text");

            // Links: the server's id; the client's own id when the server sent none (a 1.0.x server); the client's id for Remove.
            var s = M("Gamma", "1.2.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor); s.PackageId = "R4V9N1-Gamma";
            var c = M("Gamma", "1.3.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor); c.PackageId = "Other-Gamma";
            Check(Compatibility.Evaluate(new[] { s }, new[] { c })[0].PackageId == "R4V9N1-Gamma", "server id wins");
            s.PackageId = null;
            Check(Compatibility.Evaluate(new[] { s }, new[] { c })[0].PackageId == "Other-Gamma", "own id when the server has none");
            var extra = M("Beta", "2.0.1", ModRequirement.ServerMustHave, VersionMatch.Minor); extra.PackageId = "R4V9N1-Beta";
            Check(Compatibility.Evaluate(new ModInfo[0], new[] { extra })[0].PackageId == "R4V9N1-Beta", "remove links the client's id");
            var old = new CompatibilityProblem("g", "m");
            Check(old.Action == ProblemAction.Other && old.Message == "m" && old.Guid == "g", "old constructor still works");
        }

        private static void JoinHandshakeProblem()
        {
            var p = Compatibility.HandshakeMismatchProblem(SemVer.Parse("2.0.0"), SemVer.Parse("1.0.2"));
            Check(p.Action == ProblemAction.ChangeVersion && p.Guid == "r4v9n1.runeskald" && p.Needed == SemVer.Parse("2.0.0") && p.Installed == SemVer.Parse("1.0.2"), "fields");
            Check(p.Message == Compatibility.HandshakeMismatch(SemVer.Parse("2.0.0"), SemVer.Parse("1.0.2")), "message unchanged");
            Check(p.PackageId == "R4V9N1-Runeskald", "Runeskald link");
        }

        private static CompatibilityProblem P(ProblemAction a, string name, string needed, string installed, string id)
        {
            return new CompatibilityProblem("g." + name, name + " message", a, name, needed == null ? (SemVer?)null : SemVer.Parse(needed), installed == null ? (SemVer?)null : SemVer.Parse(installed)) { PackageId = id };
        }

        private static void JoinClipboardText()
        {
            var problems = new List<CompatibilityProblem>
            {
                P(ProblemAction.ServerUpdate, "Eps", "1.3.0", "1.2.0", "R4V9N1-Eps"),
                P(ProblemAction.Remove, "Beta", null, "2.0.1", null),
                P(ProblemAction.Update, "Delta", "1.4.0", "1.3.0", "R4V9N1-Delta"),
                P(ProblemAction.ChangeVersion, "Gamma", "1.2.0", "1.3.0", "R4V9N1-Gamma"),
                P(ProblemAction.Install, "Alpha", "1.2.0", null, "R4V9N1-Alpha"),
            };
            string t = JoinReport.ClipboardText(problems, null);
            int i1 = t.IndexOf("\nINSTALL\n", StringComparison.Ordinal), i2 = t.IndexOf("\nCHANGE VERSION\n", StringComparison.Ordinal), i3 = t.IndexOf("\nUPDATE\n", StringComparison.Ordinal),
                i4 = t.IndexOf("\nREMOVE OR DISABLE\n", StringComparison.Ordinal), i5 = t.IndexOf("\nASK THE SERVER ADMIN\n", StringComparison.Ordinal);
            Check(i1 >= 0 && i1 < i2 && i2 < i3 && i3 < i4 && i4 < i5, "groups in order: " + t);
            foreach (var n in new[] { "Alpha", "Gamma", "Delta", "Eps" })
            {
                Check(Count(t, "https://thunderstore.io/c/valheim/p/R4V9N1/" + n + "/") == 1, n + " link exactly once");
                Check(Count(t, "https://valheim.hexium.gg/mods/R4V9N1/" + n + "  ") == 1, n + " hexium link exactly once");
            }
            Check(t.Contains("- Alpha 1.2.0  Hexium: https://valheim.hexium.gg/mods/R4V9N1/Alpha  Thunderstore: https://thunderstore.io/c/valheim/p/R4V9N1/Alpha/\n"), "install line with hexium first, then thunderstore");
            string betaLine = null;
            foreach (var l in t.Split('\n')) if (l.StartsWith("- Beta", StringComparison.Ordinal)) betaLine = l;
            Check(betaLine != null && betaLine.IndexOf("https://", StringComparison.Ordinal) < 0, "no link when the id is unknown: " + betaLine);
            Check(IsAscii(t), "ASCII only");
            Check(t.IndexOf("CONTENT DIFFERENCES", StringComparison.Ordinal) < 0 && t.IndexOf("OTHER", StringComparison.Ordinal) < 0, "empty groups left out");
            var diff = new ContentDifference { Owner = "g.Content", ServerCount = 2, ClientCount = 1 };
            diff.OnlyOnServer.Add(new ContentEntry("g.Content", ContentKind.Item, "SwordRune"));
            string c = JoinReport.ClipboardText(new List<CompatibilityProblem> { P(ProblemAction.ContentDiffers, "Content", null, null, "R4V9N1-Content") }, new List<ContentDifference> { diff });
            Check(c.Contains("\nCONTENT DIFFERENCES\n") && c.Contains("only on the server: Item SwordRune") && Count(c, "R4V9N1/Content/") == 1, "content group with details: " + c);
            Check(JoinReport.ClipboardText(problems, null, true, false).Contains("cut this list"), "truncation is stated");
        }

        private static void JoinScreenText()
        {
            var many = new List<CompatibilityProblem>();
            for (int i = 0; i < 20; i++) many.Add(P(ProblemAction.Install, "Mod" + i, "1.0." + i, null, null));
            var lines = JoinReport.ScreenText(many).Split('\n');
            Check(lines.Length == 9, "8 lines and a tail: " + lines.Length);
            Check(lines[0] == "Install Mod0 1.0.0", "short line: " + lines[0]);
            Check(lines[8].Contains("12 more") && lines[8].Contains("Copy list"), "tail: " + lines[8]);
            var few = many.GetRange(0, 3);
            lines = JoinReport.ScreenText(few).Split('\n');
            Check(lines.Length == 3 && !lines[2].Contains("more"), "3 lines, no tail");
        }

        private static HelloExt FullAnnounce()
        {
            var hashes = new ContentHashes();
            hashes.Owners["r4v9n1.inventorylink"] = new OwnerHash { Hash = 0x0123456789ABCDEFUL, Count = 14 };
            hashes.Owners["example.øther"] = new OwnerHash { Hash = ulong.MaxValue, Count = 0 };
            return new HelloExt
            {
                Kind = HelloExtKind.Announce,
                Content = hashes,
                PackageIds = new Dictionary<string, string> { { "r4v9n1.inventorylink", "R4V9N1-InventoryLink" }, { "r4v9n1.runeskald", "R4V9N1-Runeskald" } },
                ContentNames = new List<ContentEntry> { new ContentEntry("r4v9n1.inventorylink", ContentKind.Item, "Sværd"), new ContentEntry("example.øther", ContentKind.Skill, "Rune.Craft") },
                ContentNamesTruncated = true,
                Policy = ContentMismatchPolicy.Refuse,
            };
        }

        private static void JoinExtRoundTrip()
        {
            HelloExt back; string error;
            Check(HelloExtCodec.TryRead(HelloExtCodec.Write(new HelloExt { Kind = HelloExtKind.Offer }), out back, out error), "offer: " + error);
            Check(back.Kind == HelloExtKind.Offer && back.Content == null && back.PackageIds == null && back.ContentNames == null && !back.Policy.HasValue, "offer has no records");
            var a = FullAnnounce();
            Check(HelloExtCodec.TryRead(HelloExtCodec.Write(a), out back, out error), "announce: " + error);
            Check(back.Kind == HelloExtKind.Announce && back.Content.Owners.Count == 2, "owners");
            Check(back.Content.Owners["r4v9n1.inventorylink"].Hash == 0x0123456789ABCDEFUL && back.Content.Owners["r4v9n1.inventorylink"].Count == 14, "hash and count");
            Check(back.Content.Owners["example.øther"].Hash == ulong.MaxValue, "unicode owner");
            Check(back.PackageIds.Count == 2 && back.PackageIds["r4v9n1.runeskald"] == "R4V9N1-Runeskald", "package ids");
            Check(back.ContentNames.Count == 2 && back.ContentNames[0].Name == "Sværd" && back.ContentNames[1].Kind == ContentKind.Skill, "names with unicode");
            Check(back.ContentNamesTruncated && back.Policy == ContentMismatchPolicy.Refuse, "truncated flag and policy");
        }

        private static byte[] Record(ushort tag, byte[] payload)
        {
            return HelloExtCodec.Build(w => { w.Write(tag); w.Write(payload.Length); w.Write(payload); });
        }

        private static byte[] Ext(byte kind, params byte[][] records)
        {
            return HelloExtCodec.Build(w =>
            {
                w.Write((byte)'R'); w.Write((byte)'X'); w.Write((byte)1); w.Write(kind);
                w.Write((ushort)records.Length);
                foreach (var r in records) w.Write(r);
            });
        }

        private static void JoinTermsRecord()
        {
            HelloExt back; string error;
            var a = FullAnnounce();
            a.Terms = new JoinTerms { GameVersion = "1.0.32", NetworkVersion = 42 };
            byte[] data = HelloExtCodec.Write(a);
            Check(HelloExtCodec.TryRead(data, out back, out error), "read: " + error);
            Check(back.Terms != null && back.Terms.GameVersion == "1.0.32" && back.Terms.NetworkVersion == 42, "terms");
            Check(back.Content.Owners.Count == 2 && back.PackageIds.Count == 2 && back.Policy == ContentMismatchPolicy.Refuse, "the other records are unchanged");
            // 1.1 to 1.2 readers take records 1 to 4 and skip any higher tag by its length: the terms must be a record of their own with tag 5.
            byte[] terms = Record(5, HelloExtCodec.Build(w => { HelloCodec.WriteString(w, "1.0.32"); w.Write(42u); }));
            byte[] alone = HelloExtCodec.Write(new HelloExt { Kind = HelloExtKind.Announce, Terms = a.Terms });
            Check(Convert.ToBase64String(alone) == Convert.ToBase64String(Ext(1, terms)), "the terms are one record with tag 5");
            Check(HelloExtCodec.TryRead(HelloExtCodec.Write(FullAnnounce()), out back, out error) && back.Terms == null, "a 1.2 report has no terms");
            Check(!HelloExtCodec.TryRead(Ext(1, terms, terms), out back, out error), "duplicate terms refused");
            byte[] longName = Record(5, HelloExtCodec.Build(w => { HelloCodec.WriteString(w, new string('9', 65)); w.Write(42u); }));
            Check(!HelloExtCodec.TryRead(Ext(1, longName), out back, out error), "65 byte game version refused");
            byte[] cut = Record(5, HelloExtCodec.Build(w => { HelloCodec.WriteString(w, "1.0.32"); w.Write((ushort)42); }));
            Check(!HelloExtCodec.TryRead(Ext(1, cut), out back, out error), "cut network version refused");
            a.Terms.GameVersion = new string('9', 500);
            Check(HelloExtCodec.TryRead(HelloExtCodec.Write(a), out back, out error) && back.Terms.GameVersion.Length <= 64, "a long version is cut when written: " + error);
        }

        private static void JoinGameVersionRules()
        {
            var server = new JoinTerms { GameVersion = "1.0.32", NetworkVersion = 42 };
            Check(JoinOrder.GameProblem(server, new JoinTerms { GameVersion = "1.0.31", NetworkVersion = 42 }) == null, "same network version: the game version may differ");
            Check(JoinOrder.GameProblem(null, server) == null && JoinOrder.GameProblem(server, null) == null, "unknown: no verdict");
            var old = JoinOrder.GameProblem(server, new JoinTerms { GameVersion = "1.0.20", NetworkVersion = 41 });
            Check(old.Action == ProblemAction.GameVersion && old.Message == "Valheim: the server runs 1.0.32 (network version 42), you have 1.0.20 (network version 41). Update Valheim to join this server.", "older client: " + old.Message);
            var newer = JoinOrder.GameProblem(server, new JoinTerms { NetworkVersion = 43 });
            Check(newer.Message.Contains("you have an unknown version (network version 43)") && newer.Message.EndsWith("Ask the server admin to update the server."), "newer client: " + newer.Message);
            var all = new List<CompatibilityProblem> { P(ProblemAction.Install, "Alpha", "1.2.0", null, "R4V9N1-Alpha"), old };
            Check(JoinReport.ScreenText(all).Contains(old.Message), "on the screen: " + JoinReport.ScreenText(all));
            string list = JoinReport.ClipboardText(all, null);
            Check(list.Contains("VALHEIM VERSION") && list.Contains(old.Message) && list.IndexOf("VALHEIM VERSION", StringComparison.Ordinal) < list.IndexOf("INSTALL", StringComparison.Ordinal), "first in the list: " + list);
            RejectBlock back; string error;
            var block = new RejectBlock(); block.Problems.AddRange(all);
            Check(RejectCodec.TryRead(RejectCodec.Write(block, 4096), out back, out error) && back.Problems[1].Action == ProblemAction.GameVersion && back.Problems[1].Message == old.Message, "travels in the refusal: " + error);
        }

        private static void JoinOrderAndShortText()
        {
            Check(!JoinOrder.ConfigFirst(null) && !JoinOrder.ConfigFirst(new SemVer(1, 2, 3)) && JoinOrder.ConfigFirst(new SemVer(1, 3, 0)) && JoinOrder.ConfigFirst(new SemVer(2, 0, 0)), "config first");
            var problems = new List<CompatibilityProblem> { P(ProblemAction.Install, "SecretMod", "1.2.0", null, "R4V9N1-Alpha") };
            Check(JoinOrder.ShortText(problems).StartsWith("1 mod does not match this server."), "one");
            problems.Add(P(ProblemAction.Remove, "Beta", null, "2.0.1", null));
            problems.Insert(0, new CompatibilityProblem(JoinOrder.GameGuid, "Valheim: line", ProblemAction.GameVersion, "Valheim", null, null));
            string text = JoinOrder.ShortText(problems);
            Check(text.StartsWith("Valheim: line\n2 mods do not match this server.") && !text.Contains("SecretMod") && !text.Contains("Beta"), "names are not told: " + text);
            Check(JoinOrder.ShortText(null) == "", "nothing");
        }

        private static void JoinExtBadInput()
        {
            HelloExt back; string error;
            byte[] policy = Record(4, new byte[] { 1 });
            Check(HelloExtCodec.TryRead(Ext(1, Record(99, new byte[5]), policy), out back, out error) && back.Policy == ContentMismatchPolicy.Refuse, "unknown tag 99 skipped: " + error);
            byte[] hashes = Record(1, HelloExtCodec.Build(w => { w.Write((ushort)0); }));
            Check(!HelloExtCodec.TryRead(Ext(1, hashes, hashes), out back, out error), "duplicate record refused");
            Check(!HelloExtCodec.TryRead(Ext(1, Record(1, new byte[] { 1, 0 })), out back, out error), "truncated record payload refused");
            byte[] past = HelloExtCodec.Build(w => { w.Write((ushort)4); w.Write(10); w.Write((byte)1); });
            Check(!HelloExtCodec.TryRead(Ext(1, past), out back, out error), "record length past the end refused");
            byte[] good = Ext(1, policy);
            var trailing = new byte[good.Length + 1]; Array.Copy(good, trailing, good.Length);
            Check(!HelloExtCodec.TryRead(trailing, out back, out error), "trailing bytes refused");
            var magic = (byte[])good.Clone(); magic[0] = (byte)'Q';
            Check(!HelloExtCodec.TryRead(magic, out back, out error), "bad magic refused");
            var version = (byte[])good.Clone(); version[2] = 2;
            Check(!HelloExtCodec.TryRead(version, out back, out error), "bad version refused");
            byte[] owners = Record(1, HelloExtCodec.Build(w => { w.Write((ushort)1025); }));
            Check(!HelloExtCodec.TryRead(Ext(1, owners), out back, out error) && error.Contains("1025"), "1025 owners refused: " + error);
            byte[] names = Record(3, HelloExtCodec.Build(w => { w.Write((byte)0); w.Write(8193); }));
            Check(!HelloExtCodec.TryRead(Ext(1, names), out back, out error) && error.Contains("8193"), "8193 names refused: " + error);
            byte[] kind7 = Record(3, HelloExtCodec.Build(w => { w.Write((byte)0); w.Write(1); HelloCodec.WriteString(w, "o"); w.Write((byte)7); HelloCodec.WriteString(w, "n"); }));
            Check(!HelloExtCodec.TryRead(Ext(1, kind7), out back, out error), "kind byte 7 refused");
            byte[] badId = Record(2, HelloExtCodec.Build(w => { w.Write((ushort)1); HelloCodec.WriteString(w, "g"); HelloCodec.WriteString(w, "not-a-valid-id"); }));
            Check(!HelloExtCodec.TryRead(Ext(1, badId), out back, out error), "invalid package id refused");
            Check(!HelloExtCodec.TryRead(Random(64, 21), out back, out error), "random 64 bytes refused");
            Check(!HelloExtCodec.TryRead(new byte[0], out back, out error) && !HelloExtCodec.TryRead(null, out back, out error), "empty refused");
            Check(!HelloExtCodec.TryRead(Ext(2), out back, out error), "unknown kind refused");
        }

        private static void JoinRejectBlockRoundTrip()
        {
            var b = new RejectBlock { Ext = FullAnnounce() };
            b.Problems.Add(P(ProblemAction.Install, "Alpha", "1.2.0", null, "R4V9N1-Alpha"));
            b.Problems.Add(P(ProblemAction.Remove, "Beta", null, "2.0.1", null));
            b.Problems.Add(P(ProblemAction.ChangeVersion, "Gamma", "1.2.0", "1.3.0", "R4V9N1-Gamma"));
            b.Problems.Add(P(ProblemAction.ServerUpdate, "Eps", "1.3.0", "1.2.0", "R4V9N1-Eps"));
            b.Problems.Add(new CompatibilityProblem("g.x", "Other ÆØÅ line"));
            RejectBlock back; string error;
            Check(RejectCodec.TryRead(RejectCodec.Write(b, 60 * 1024), out back, out error), "read: " + error);
            Check(back.Problems.Count == 5 && !back.ProblemsTruncated, "count");
            for (int i = 0; i < 5; i++)
            {
                var x = b.Problems[i]; var y = back.Problems[i];
                Check(x.Guid == y.Guid && x.Message == y.Message && x.Action == y.Action && x.ModName == y.ModName && Nullable.Equals(x.Needed, y.Needed) && Nullable.Equals(x.Installed, y.Installed) && x.PackageId == y.PackageId, "problem " + i);
            }
            Check(back.Ext != null && back.Ext.PackageIds.Count == 2 && back.Ext.ContentNames.Count == 2 && back.Ext.Policy == ContentMismatchPolicy.Refuse, "nested report");
            var bytes = RejectCodec.Write(b, 60 * 1024);
            var longer = new byte[bytes.Length + 1]; Array.Copy(bytes, longer, bytes.Length);
            Check(!RejectCodec.TryRead(longer, out back, out error), "trailing bytes refused");
            var magic = (byte[])bytes.Clone(); magic[1] = (byte)'X';
            Check(!RejectCodec.TryRead(magic, out back, out error), "bad magic refused");
            var version = (byte[])bytes.Clone(); version[2] = 9;
            Check(!RejectCodec.TryRead(version, out back, out error), "unknown version refused");
            var tooMany = HelloExtCodec.Build(w => { w.Write((byte)'R'); w.Write((byte)'J'); w.Write((byte)1); w.Write((byte)0); w.Write((ushort)129); });
            Check(!RejectCodec.TryRead(tooMany, out back, out error), "129 problems refused");
            var badId = new RejectBlock(); badId.Problems.Add(P(ProblemAction.Install, "A", "1.0.0", null, "bad id"));
            Check(RejectCodec.TryRead(RejectCodec.Write(badId, 4096), out back, out error) && back.Problems[0].PackageId == null, "an invalid id is never written");
        }

        private static RejectBlock BigBlock(int nameBytes)
        {
            var b = new RejectBlock { Ext = new HelloExt { Kind = HelloExtKind.Announce, PackageIds = new Dictionary<string, string>(), ContentNames = new List<ContentEntry>() } };
            for (int i = 0; i < RejectCodec.MaxProblems; i++)
                b.Problems.Add(new CompatibilityProblem("guid.mod" + i + new string('g', 400), new string('m', 480), ProblemAction.ChangeVersion, "Mod" + i + new string('n', 400), new SemVer(1, 0, 0), new SemVer(2, 0, 0)) { PackageId = "R4V9N1-Mod" + i });
            for (int i = 0; i < HelloExtCodec.MaxContentNames; i++) b.Ext.ContentNames.Add(new ContentEntry("owner" + (i % 10), ContentKind.Item, "Item" + i + new string('x', nameBytes)));
            return b;
        }

        private static void JoinRejectBlockBudget()
        {
            RejectBlock back; string error;
            int budget = 60 * 1024;
            var big = BigBlock(30);
            var bytes = RejectCodec.Write(big, budget);
            Check(bytes != null && bytes.Length <= budget, "fits: " + (bytes == null ? -1 : bytes.Length));
            Check(RejectCodec.TryRead(bytes, out back, out error), "reads: " + error);
            Check(back.ProblemsTruncated && back.Problems.Count < RejectCodec.MaxProblems, "problems trimmed and flagged: " + back.Problems.Count);
            Check(back.Ext != null && back.Ext.ContentNamesTruncated && back.Ext.ContentNames.Count == 0, "content names dropped first and flagged");
            // Only the names too big: problems all kept, names cut.
            var namesOnly = BigBlock(30); namesOnly.Problems.RemoveRange(10, namesOnly.Problems.Count - 10);
            bytes = RejectCodec.Write(namesOnly, budget);
            Check(bytes.Length <= budget && RejectCodec.TryRead(bytes, out back, out error), "names case reads: " + error);
            Check(!back.ProblemsTruncated && back.Problems.Count == 10 && back.Ext.ContentNamesTruncated && back.Ext.ContentNames.Count > 0 && back.Ext.ContentNames.Count < HelloExtCodec.MaxContentNames, "names cut, problems kept: " + back.Ext.ContentNames.Count);
            var small = new RejectBlock { Ext = FullAnnounce() }; small.Ext.ContentNamesTruncated = false;
            small.Problems.Add(P(ProblemAction.Install, "Alpha", "1.2.0", null, "R4V9N1-Alpha"));
            Check(RejectCodec.TryRead(RejectCodec.Write(small, budget), out back, out error) && !back.ProblemsTruncated && !back.Ext.ContentNamesTruncated && back.Ext.ContentNames.Count == 2, "small input not truncated");
            Check(RejectCodec.Write(small, 5) == null, "no room at all gives null, never an exception");
        }

        /// <summary>The reject message as a ZPackage writes it: 7-bit length + UTF-8 text, then int32 length + block.</summary>
        private static int RejectMessageBytes(string text, byte[] block)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write(text);
                if (block != null) { w.Write(block.Length); w.Write(block); }
                w.Flush();
                return (int)ms.Length;
            }
        }

        private static void JoinRejectFitsChannelWithText()
        {
            // 13 lines of maximum length: client-controlled mod names of 512 bytes, each named three times in its line.
            var problems = new List<CompatibilityProblem>();
            for (int i = 0; i < 20; i++)
            {
                string name = new string('N', 500) + i.ToString("D3");
                problems.Add(new CompatibilityProblem("g" + i, name + ": server has 1.0.0, you have 2.0.0 (the full version must match). Install " + name + " 1.0.0 to join this server. " + name,
                    ProblemAction.ChangeVersion, name, new SemVer(1, 0, 0), new SemVer(2, 0, 0)));
            }
            string text = JoinReport.RejectText(problems);
            Check(text.Split('\n').Length == 13 && Encoding.UTF8.GetByteCount(text) > 15000, "13 long lines: " + Encoding.UTF8.GetByteCount(text));
            var block = BigBlock(400);
            block.Problems = problems;
            const int channel = 64 * 1024;
            var bytes = RejectCodec.Write(block, RejectCodec.BudgetFor(text, channel));
            Check(bytes != null, "block written");
            int total = RejectMessageBytes(text, bytes);
            Check(total <= channel, "text + block fit the 64 KiB reject channel: " + total);
            Check(RejectCodec.BudgetFor(new string('x', channel), channel) < 0 && RejectCodec.Write(block, RejectCodec.BudgetFor(new string('x', channel), channel)) == null, "a text filling the channel leaves no block");
        }

        private static void JoinAnnounceFitsChannel()
        {
            const int channel = 256 * 1024;
            var a = new HelloExt { Kind = HelloExtKind.Announce, Content = new ContentHashes(), PackageIds = new Dictionary<string, string>(), ContentNames = new List<ContentEntry>(), Policy = ContentMismatchPolicy.Warn };
            for (int i = 0; i < HelloExtCodec.MaxOwners; i++)
            {
                string owner = "author.mod" + i.ToString("D4") + new string('o', 40);
                a.Content.Owners[owner] = new OwnerHash { Hash = (ulong)i, Count = i };
                a.PackageIds[owner] = "Author-Mod" + i;
            }
            for (int i = 0; i < HelloExtCodec.MaxContentNames; i++) a.ContentNames.Add(new ContentEntry("author.mod0000" + new string('o', 40), ContentKind.Piece, i + new string('p', 500)));
            byte[] data; string error;
            Check(HelloExtCodec.TryWrite(a, channel, out data, out error), "written: " + error);
            Check(data.Length <= channel, "fits 256 KiB: " + data.Length);
            HelloExt back;
            Check(HelloExtCodec.TryRead(data, out back, out error), "reads: " + error);
            Check(back.Content.Owners.Count == 1024 && back.PackageIds.Count == 1024 && back.ContentNamesTruncated && back.ContentNames.Count < 8192, "hashes and ids whole, names cut and flagged");
            // Owners at the string maximum cannot fit: refused without an exception, so the caller logs an Error.
            var huge = new HelloExt { Kind = HelloExtKind.Announce, Content = new ContentHashes() };
            for (int i = 0; i < HelloExtCodec.MaxOwners; i++) huge.Content.Owners[i.ToString("D4") + new string('h', 508)] = new OwnerHash();
            Check(!HelloExtCodec.TryWrite(huge, channel, out data, out error) && data == null && error.Contains("over"), "too big fails closed: " + error);
            var tooMany = new HelloExt { Content = new ContentHashes() };
            for (int i = 0; i < 1025; i++) tooMany.Content.Owners["o" + i] = new OwnerHash();
            Check(!HelloExtCodec.TryWrite(tooMany, channel, out data, out error), "1025 owners fail closed");
            var longOwner = new HelloExt { Content = new ContentHashes() }; longOwner.Content.Owners[new string('l', 600)] = new OwnerHash();
            Check(!HelloExtCodec.TryWrite(longOwner, channel, out data, out error), "owner over 512 bytes fails closed, no exception");
        }

        private static void JoinRejectTextBytesUnchanged()
        {
            var two = Compatibility.Evaluate(
                new[] { M("Alpha", "1.2.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor), M("Gamma", "1.2.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor) },
                new[] { M("Gamma", "1.3.0", ModRequirement.EveryoneMustHave, VersionMatch.Minor) });
            string expected = "Alpha 1.2.0 is required by the server but is not installed. Install Alpha 1.2.0 to join.\nGamma: server has 1.2.0, you have 1.3.0 (major and minor version must match). Install Gamma 1.2.0 to join this server.";
            string text = JoinReport.RejectText(two);
            Check(Hex(Encoding.UTF8.GetBytes(text)) == Hex(Encoding.UTF8.GetBytes(expected)), "two lines, bytes unchanged: " + text);
            var fourteen = new List<CompatibilityProblem>();
            for (int i = 0; i < 14; i++) fourteen.Add(new CompatibilityProblem("g" + i, "line " + i));
            var sb = new StringBuilder();
            for (int i = 0; i < 12; i++) sb.Append("line ").Append(i).Append('\n');
            sb.Append("... and 2 more.");
            Check(JoinReport.RejectText(fourteen) == sb.ToString(), "12 lines and '... and 2 more.' as in 1.0.x");
            Check(JoinReport.RejectText(new List<CompatibilityProblem>()) == "", "no problems, empty text");
        }

        private static void JoinUtf8Cut()
        {
            var sb = new StringBuilder();
            while (Encoding.UTF8.GetByteCount(sb.ToString()) < 600) sb.Append("æ€"); // 2 and 3 bytes
            string longMessage = sb.ToString();
            var b = new RejectBlock();
            b.Problems.Add(new CompatibilityProblem("g", longMessage, ProblemAction.Other, new string('ø', 300), null, null));
            RejectBlock back; string error;
            byte[] bytes = null;
            try { bytes = RejectCodec.Write(b, 8192); } catch (Exception e) { Check(false, "writer threw: " + e.Message); }
            Check(RejectCodec.TryRead(bytes, out back, out error), "reads: " + error);
            string m = back.Problems[0].Message;
            Check(Encoding.UTF8.GetByteCount(m) <= 512 && m.Length > 0 && m.IndexOf('�') < 0 && longMessage.StartsWith(m, StringComparison.Ordinal), "cut on a character boundary: " + Encoding.UTF8.GetByteCount(m));
            Check(Encoding.UTF8.GetByteCount(back.Problems[0].ModName) <= 512 && back.Problems[0].ModName.IndexOf('�') < 0, "mod name cut too");
            Check(Utf8.Cut("a\U0001F600b", 4) == "a", "a surrogate pair is never split");
            Check(Utf8.Cut("a\U0001F600b", 5) == "a\U0001F600", "a whole pair fits");
        }

        private static void JoinChannelNamesDistinct()
        {
            var names = new[] { "runeskald/hello", "runeskald/reject", "runeskald/hello-ext", "runeskald/config", "runeskald/config-edit", "runeskald/command" };
            var seen = new HashSet<int>();
            foreach (var n in names) Check(seen.Add(Wire.ChannelHash(n)), "hash of " + n + " is unique");
        }

        private static List<ContentEntry> Sample()
        {
            return new List<ContentEntry>
            {
                new ContentEntry("mod.a", ContentKind.Item, "SwordRune"),
                new ContentEntry("mod.a", ContentKind.Piece, "piece_runestone"),
                new ContentEntry("mod.a", ContentKind.Recipe, "Recipe_SwordRune"),
                new ContentEntry("mod.a", ContentKind.Item, "AxeRune"),
                new ContentEntry("mod.b", ContentKind.Skill, "Mod.Runecraft"),
            };
        }

        private static void ContentHashOrderFree()
        {
            var a = ContentFingerprint.Compute(Sample());
            var shuffled = Sample(); shuffled.Reverse(); shuffled.Insert(2, new ContentEntry("mod.a", ContentKind.Item, "SwordRune"));
            var b = ContentFingerprint.Compute(shuffled);
            Check(a.Owners.Count == 2 && b.Owners.Count == 2, "two owners");
            foreach (var o in new[] { "mod.a", "mod.b" }) Check(a.Owners[o].Hash == b.Owners[o].Hash && a.Owners[o].Count == b.Owners[o].Count, o + " equal");
            Check(a.Owners["mod.a"].Count == 4, "duplicates counted once");
        }

        private static void ContentHashSensitive()
        {
            var a = ContentFingerprint.Compute(Sample());
            // Known vector, computed outside C# (SHA-256 of kind byte + UTF-8 name + 0 per sorted entry, first 8 bytes little-endian).
            Check(a.Owners["mod.a"].Hash == 9273960924794168311UL && a.Owners["mod.a"].Count == 4, "known vector: " + a.Owners["mod.a"].Hash);
            var renamed = Sample(); renamed[0] = new ContentEntry("mod.a", ContentKind.Item, "SwordRunf");
            var r = ContentFingerprint.Compute(renamed);
            Check(r.Owners["mod.a"].Hash != a.Owners["mod.a"].Hash && r.Owners["mod.b"].Hash == a.Owners["mod.b"].Hash, "rename changes only that owner");
            var kind = Sample(); kind[0] = new ContentEntry("mod.a", ContentKind.StatusEffect, "SwordRune");
            var k = ContentFingerprint.Compute(kind);
            Check(k.Owners["mod.a"].Hash != a.Owners["mod.a"].Hash && k.Owners["mod.b"].Hash == a.Owners["mod.b"].Hash, "kind change changes only that owner");
        }

        private static void ContentDifferingOwners()
        {
            var s = new ContentHashes(); var c = new ContentHashes();
            s.Owners["only.server"] = new OwnerHash { Hash = 1 };
            c.Owners["only.client"] = new OwnerHash { Hash = 2 };
            s.Owners["z.diff"] = new OwnerHash { Hash = 3, Count = 1 }; c.Owners["z.diff"] = new OwnerHash { Hash = 4, Count = 1 };
            s.Owners["a.diff"] = new OwnerHash { Hash = 5, Count = 2 }; c.Owners["a.diff"] = new OwnerHash { Hash = 6, Count = 2 };
            s.Owners["same"] = new OwnerHash { Hash = 7, Count = 3 }; c.Owners["same"] = new OwnerHash { Hash = 7, Count = 3 };
            var d = ContentFingerprint.DifferingOwners(s, c);
            Check(d.Count == 2 && d[0] == "a.diff" && d[1] == "z.diff", "both-side owners with different hashes, sorted: " + string.Join(",", d.ToArray()));
        }

        private static void ContentDiffExact()
        {
            var server = Sample();
            var client = Sample();
            client.RemoveAt(0); // client lacks SwordRune
            client.Add(new ContentEntry("mod.a", ContentKind.Item, "ClientOnly"));
            var diffs = ContentFingerprint.Diff(server, client, new[] { "mod.a" });
            Check(diffs.Count == 1 && diffs[0].Owner == "mod.a", "one owner");
            Check(diffs[0].OnlyOnServer.Count == 1 && diffs[0].OnlyOnServer[0].Name == "SwordRune", "only on server");
            Check(diffs[0].OnlyOnClient.Count == 1 && diffs[0].OnlyOnClient[0].Name == "ClientOnly", "only on client");
            Check(diffs[0].ServerCount == 4 && diffs[0].ClientCount == 4, "counts");
        }

        private static void ContentDecideTable()
        {
            var server = ContentFingerprint.Compute(Sample());
            var same = ContentFingerprint.Compute(Sample());
            var other = Sample(); other.RemoveAt(0);
            var differs = ContentFingerprint.Compute(other);
            var v11 = new SemVer(1, 1, 0); var v10 = new SemVer(1, 0, 2);
            foreach (ContentMismatchPolicy policy in new[] { ContentMismatchPolicy.Warn, ContentMismatchPolicy.Refuse })
            {
                bool refuse = policy == ContentMismatchPolicy.Refuse;
                var v = ContentCheck.Decide(server, null, false, default(SemVer), policy);
                Check(v.State == ContentState.Unknown && !v.Refuse && !v.ProtocolError, policy + ": no hello skips");
                v = ContentCheck.Decide(server, null, true, v10, policy);
                Check(v.State == ContentState.Unknown && v.Refuse == refuse && !v.ProtocolError, policy + ": old client");
                if (refuse) Check(v.Problems.Count == 1 && v.Problems[0].Action == ProblemAction.ChangeVersion && v.Problems[0].Guid == "r4v9n1.runeskald" && v.Problems[0].Message == "Install Runeskald 1.1.0 or newer: this server checks mod content", "old client problem");
                v = ContentCheck.Decide(server, null, true, v11, policy);
                Check(v.State == ContentState.Unknown && v.Refuse == refuse && v.ProtocolError && v.Reason.Contains("content report not received before PeerInfo"), policy + ": 1.1 without report is a protocol error");
                v = ContentCheck.Decide(server, same, true, v11, policy);
                Check(v.State == ContentState.Same && !v.Refuse && v.Problems.Count == 0, policy + ": same");
                v = ContentCheck.Decide(server, differs, true, v11, policy);
                Check(v.State == ContentState.Different && v.Refuse == refuse && v.DifferingOwners.Count == 1, policy + ": differs");
                if (refuse) Check(v.Problems.Count == 1 && v.Problems[0].Action == ProblemAction.ContentDiffers && v.Problems[0].Guid == "mod.a", "content problem");
                else Check(v.Problems.Count == 0, "warn has no problems");
            }
            var f = ContentCheck.Failed("boom");
            Check(f.Refuse && f.ProtocolError && f.Problems.Count == 1, "a failed check refuses (fail closed under Refuse)");
        }

        private static void ContentProblemText()
        {
            var server = ContentFingerprint.Compute(Sample());
            var other = Sample(); other.RemoveAt(0);
            var v = ContentCheck.Decide(server, ContentFingerprint.Compute(other), true, new SemVer(1, 1, 0), ContentMismatchPolicy.Refuse, g => g == "mod.a" ? "CheckMyStuff" : g);
            string m = v.Problems[0].Message;
            Check(m == "CheckMyStuff: the server's content differs from yours (server 4 entries, you 3). Same mod version but different items/pieces; check both sides' config.", m);
            Check(v.Problems[0].ModName == "CheckMyStuff", "display name");
        }

        private static void ContentHashesCopyIsSeparate()
        {
            var original = ContentFingerprint.Compute(Sample());
            int owners = original.Owners.Count;
            ulong first = original.Owners["mod.a"].Hash;
            var copy = ContentFingerprint.Copy(original);
            Check(copy != original && copy.Owners != original.Owners, "a new object");
            Check(copy.Owners.Count == owners && copy.Owners["mod.a"].Hash == first && ContentFingerprint.DifferingOwners(original, copy).Count == 0, "same values");
            copy.Owners["mod.a"] = new OwnerHash { Hash = first + 1, Count = 99 };
            copy.Owners["mod.new"] = new OwnerHash();
            copy.Owners.Remove("mod.b");
            Check(original.Owners.Count == owners && original.Owners["mod.a"].Hash == first && original.Owners.ContainsKey("mod.b") && !original.Owners.ContainsKey("mod.new"), "changing the copy leaves the original");
            Check(ContentFingerprint.Copy(null).Owners.Count == 0, "null gives an empty set");
            // ModCompat must use the internal registry, never the public copies, and the public getters must hand out copies.
            string content = File.ReadAllText(Path.Combine(SourceRoot(), Path.Combine("src", Path.Combine("Content", "ContentModule.cs"))));
            Check(content.Contains("ContentFingerprint.Copy(ContentRegistry.Hashes())") && content.Contains("ContentRegistry.Snapshot().AsReadOnly()"), "public getters hand out a copy and a read-only view");
            string compat = File.ReadAllText(Path.Combine(SourceRoot(), Path.Combine("src", Path.Combine("Compat", "ModCompat.cs"))));
            Check(compat.IndexOf("ContentModule.Fingerprint", StringComparison.Ordinal) < 0 && compat.IndexOf("ContentModule.Entries", StringComparison.Ordinal) < 0, "the join check reads the registry, not the public copies");
        }

        private static string SourceRoot([CallerFilePath] string here = "")
        {
            return Path.GetDirectoryName(Path.GetDirectoryName(here));
        }

        private static string MethodBody(string source, string signature)
        {
            int start = source.IndexOf(signature, StringComparison.Ordinal);
            if (start < 0) return null;
            int open = source.IndexOf('{', start), depth = 0;
            for (int i = open; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}' && --depth == 0) return source.Substring(start, i - start + 1);
            }
            return null;
        }

        private static void ContentRecipeOwnerViaItems()
        {
            // Game-bound code, so checked in its source here (the owner is confirmed live in the game): a recipe or prefab
            // registered through Items.Add / Pieces.Add belongs to the mod that called Items.Add, not to Runeskald.
            string content = File.ReadAllText(Path.Combine(SourceRoot(), Path.Combine("src", Path.Combine("Content", "ContentModule.cs"))));
            string prefabs = File.ReadAllText(Path.Combine(SourceRoot(), Path.Combine("src", Path.Combine("Content", "Prefabs.cs"))));
            string itemsAdd = MethodBody(content, "internal static bool Add(GameObject itemPrefab, RecipeDef recipe, Assembly owner)");
            Check(itemsAdd != null && itemsAdd.Contains("Prefabs.Register(itemPrefab, owner, ContentKind.Item)") && itemsAdd.Contains("Recipes.Add(recipe, owner)"), "Items.Add hands its caller to Prefabs.Register and Recipes.Add");
            Check(!itemsAdd.Contains("GetCallingAssembly"), "the internal Items.Add never asks for its own caller");
            string piecesAdd = MethodBody(content, "internal static bool Add(GameObject piecePrefab, PieceDef def, Assembly owner)");
            Check(piecesAdd != null && piecesAdd.Contains("Prefabs.Register(piecePrefab, owner, ContentKind.Piece)"), "Pieces.Add hands its caller to Prefabs.Register");
            string register = MethodBody(prefabs, "internal static bool Register(GameObject prefab, Assembly owner, ContentKind kind)");
            Check(register != null && !register.Contains("GetCallingAssembly"), "the internal Register uses the owner it is given");
            foreach (var source in new[] { content, prefabs, File.ReadAllText(Path.Combine(SourceRoot(), Path.Combine("src", Path.Combine("Content", "CustomSkills.cs")))) })
            {
                int i = 0;
                while ((i = source.IndexOf("Assembly.GetCallingAssembly()", i, StringComparison.Ordinal)) >= 0)
                {
                    int sig = source.LastIndexOf("public static", i, StringComparison.Ordinal);
                    int attr = source.LastIndexOf("[MethodImpl(MethodImplOptions.NoInlining)]", i, StringComparison.Ordinal);
                    Check(sig >= 0 && attr >= 0 && attr < sig && source.LastIndexOf('}', sig) < attr, "every caller capture is in a public method marked NoInlining (at " + i + ")");
                    i++;
                }
            }
        }
    }
}
