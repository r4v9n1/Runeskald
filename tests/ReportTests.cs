using System;
using System.Collections.Generic;
using System.Text;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    /// <summary>The support report: cleaning, fingerprints, size cap, files, recent lines and traffic counters.</summary>
    internal static partial class Program
    {
        private static void ScrubIds()
        {
            var s = new ReportScrubber();
            string text = "a Steam_76561198000000001 b 76561198000000001 c Xbox_2535 d 0123456789ABCDEF e r4v9n1.runeskald 1.1.0";
            string clean = s.Clean(text);
            Check(!clean.Contains("76561198000000001"), "steam id removed: " + clean);
            Check(!clean.Contains("Xbox_2535"), "xbox id removed: " + clean);
            Check(!clean.Contains("0123456789ABCDEF"), "playfab id removed: " + clean);
            Check(clean.Contains("<platform-id>") && clean.Contains("<steam-id>") && clean.Contains("<playfab-id>"), "placeholders: " + clean);
            Check(clean.Contains("r4v9n1.runeskald 1.1.0"), "mod guid and version kept: " + clean);
            Check(s.Clean("number 123456789012345678 here") == "number <id> here", "long numeric ids removed");
        }

        private static void ScrubIps()
        {
            var s = new ReportScrubber();
            string clean = s.Clean("joined from 192.168.1.5:2456 and fe80::1:2:3 at 10:15:00 with 1.0.32");
            Check(!clean.Contains("192.168"), "ipv4 removed: " + clean);
            Check(!clean.Contains("fe80"), "ipv6 removed: " + clean);
            Check(clean == "joined from <ip> and <ip> at 10:15:00 with 1.0.32", "times and versions kept: " + clean);
            Check(s.Clean("version 0.217.46") == "version 0.217.46", "three-part version kept");
            Check(s.Clean("192.0.2.18") == "<ip>", "bare ipv4 removed");
        }

        private static void ScrubPaths()
        {
            var s = new ReportScrubber();
            const string root = @"D:\Games\Valheim\BepInEx";
            s.Add(root, "BepInEx");
            s.Add(root.Replace('\\', '/'), "BepInEx");
            string clean = s.Clean(@"a C:\Users\x\AppData\LocalLow\IronGate b \\nas\share\x c /home/x/.config d " + root + @"\plugins\A.dll");
            Check(!clean.Contains("Users") && !clean.Contains("nas") && !clean.Contains("/home"), "paths removed: " + clean);
            Check(clean == @"a <path> b <path> c <path> d BepInEx\plugins\A.dll", "bepinex root kept as BepInEx: " + clean);
            Check(s.Clean("mail ann.lee@example.com now") == "mail <email> now", "email removed");
            Check(s.Clean("see https://example.com/x") == "see https://example.com/x", "a URL is not a drive path");
        }

        private static void ScrubNames()
        {
            var s = new ReportScrubber();
            Check(s.Add("Ann", "<player>"), "Ann added");
            Check(s.Add("Ann Lee", "<player>"), "Ann Lee added");
            Check(!s.Add("ann", "<player>"), "duplicate (any case) skipped");
            string clean = s.Clean("player ann joined; Annual meeting; Ann Lee left; ANN again");
            Check(clean == "player <player> joined; Annual meeting; <player> left; <player> again", "names: " + clean);
            // The longer name goes first, so "Ann Lee" never leaves " Lee" behind.
            Check(!clean.Contains("Lee"), "longest first");
        }

        private static void ScrubSkipsShortAndReportWords()
        {
            var s = new ReportScrubber();
            Check(!s.Add("Al", "<player>"), "two characters skipped");
            Check(!s.Add("x", "<user>"), "one character skipped");
            Check(!s.Add("server", "<player>"), "'server' skipped");
            Check(!s.Add("Local", "<player>"), "'Local' skipped");
            Check(!s.Add("admin", "<player>"), "'admin' skipped");
            Check(!s.Add("client", "<player>"), "'client' skipped");
            Check(!s.Add("  ", "<player>"), "blank skipped");
            Check(s.Count == 0, "nothing added");
            string text = "== Session ==\nkind: Client\nserver has Runeskald: True\nclient 1: sent 3\nlocal: 0\nAl is here";
            Check(s.Clean(text) == text, "report labels survive");
        }

        private static void ScrubIdempotent()
        {
            var s = new ReportScrubber();
            s.Add("Ingrid", "<player>");
            s.Add("Midgard", "<world>");
            const string plain = "== Mods ==\nr4v9n1.runeskald Runeskald 1.1.0 EveryoneMustHave Major\nmodules: UI on, Admin on\n";
            Check(s.Clean(plain) == plain, "a clean report is unchanged");
            string dirty = "Ingrid in Midgard at 192.168.0.2 path C:\\x\\y id Steam_123 76561198000000001";
            string once = s.Clean(dirty);
            Check(s.Clean(once) == once, "twice gives the same text: " + once);
            Check(!once.Contains("Ingrid") && !once.Contains("Midgard"), "names gone");
        }

        private static void ReportFingerprint()
        {
            string fp = ReportText.Fingerprint("hello");
            Check(fp == "4f9f2cab", "FNV-1a of 'hello' is 4f9f2cab, got " + fp);
            Check(ReportText.Fingerprint("") == "811c9dc5", "FNV-1a offset basis for empty text");
            Check(ReportText.ShowValue(ConfigValueKind.Text, "hello") == "<text, 5 chars, #4f9f2cab>", "text fingerprinted");
            Check(ReportText.ShowValue(ConfigValueKind.Text, "hello") == ReportText.ShowValue(ConfigValueKind.Text, "hello"), "stable");
            Check(ReportText.ShowValue(ConfigValueKind.Bool, "true") == "true", "bool shown");
            Check(ReportText.ShowValue(ConfigValueKind.Integer, "12") == "12", "integer shown");
            Check(ReportText.ShowValue(ConfigValueKind.Choice, "Medium") == "Medium", "choice shown");
            Check(ReportText.ShowValue(ConfigValueKind.Decimal, null) == "(none)", "missing value");
        }

        private static void ReportDocumentCap()
        {
            var d = new ReportDocument();
            d.Section("Big");
            string line = new string('a', 999) + "\u00e6"; // 1001 bytes
            for (int i = 0; i < 1500; i++) d.Line(line);
            string text = d.ToText();
            int bytes = Encoding.UTF8.GetByteCount(text);
            Check(bytes <= ReportDocument.MaxBytes, "at most 1 MiB, got " + bytes);
            Check(text.TrimEnd('\n').EndsWith(" more lines", StringComparison.Ordinal), "ends with the cut line");
            int at = text.LastIndexOf("... cut: ", StringComparison.Ordinal);
            Check(at > 0, "says how much was cut");
            string n = text.Substring(at + 9).Split(' ')[0];
            int kept = text.Substring(0, at).Split('\n').Length - 1;
            Check(int.Parse(n) + kept == 1502, "kept + cut = every line (" + kept + " + " + n + ")");
            var small = new ReportDocument();
            small.Section("A");
            small.Line("x", 1);
            Check(small.ToText() == "== A ==\nx: 1\n", "a small report is not cut");
            string huge = ReportDocument.Cap(new string('\u00e6', 800000), 1000);
            Check(Encoding.UTF8.GetByteCount(huge) <= 1000, "one huge line is cut too");

            // Cleaning can make a capped report longer (placeholders are longer than short ids), so the report is capped
            // again after cleaning (RuneskaldReport.Build and BuildServerPart).
            var ids = new ReportDocument();
            ids.Section("Ids");
            for (int i = 0; i < 120000; i++) ids.Line("Xbox_" + (i % 10));
            string capped = ids.ToText();
            Check(Encoding.UTF8.GetByteCount(capped) <= ReportDocument.MaxBytes, "capped before cleaning");
            string cleaned = new ReportScrubber().Clean(capped);
            Check(Encoding.UTF8.GetByteCount(cleaned) > ReportDocument.MaxBytes, "cleaning alone goes over 1 MiB: " + Encoding.UTF8.GetByteCount(cleaned));
            string final = ReportDocument.Cap(cleaned, ReportDocument.MaxBytes);
            Check(Encoding.UTF8.GetByteCount(final) <= ReportDocument.MaxBytes && !final.Contains("Xbox_"), "capped again after cleaning, still clean");
        }

        private static void ReportFileNames()
        {
            Check(ReportFiles.FileName(new DateTime(2026, 12, 11, 9, 5, 7, DateTimeKind.Utc)) == "runeskald-report-20261211-090507.txt", "name format");
            var names = new List<string>
            {
                "runeskald-report-20261211-120000.txt",
                "notes.txt",
                "runeskald-report-20261210-080000.txt",
                "runeskald-report-20261211-120000-2.txt",
                "runeskald-report-20261209-235959.txt",
                "runeskald-report-latest.txt",
            };
            var del = ReportFiles.ToDelete(names, 2);
            Check(del.Count == 2, "two of four deleted, got " + del.Count);
            Check(del[0] == "runeskald-report-20261209-235959.txt" && del[1] == "runeskald-report-20261210-080000.txt", "the oldest: " + string.Join(",", del.ToArray()));
            Check(!del.Contains("notes.txt") && !del.Contains("runeskald-report-latest.txt"), "foreign files never listed");
            Check(ReportFiles.ToDelete(names, 10).Count == 0, "nothing beyond the keep count");
            var taken = new HashSet<string> { "runeskald-report-20261211-120000.txt", "runeskald-report-20261211-120000-2.txt" };
            Check(ReportFiles.Unique("runeskald-report-20261211-120000.txt", taken.Contains) == "runeskald-report-20261211-120000-3.txt", "clash gets -3");
            Check(ReportFiles.IsReportName("runeskald-report-20261211-120000-3.txt"), "suffixed name is a report");
        }

        private static void RecentLinesKeepNewest()
        {
            var r = new RecentLines(50);
            for (int i = 1; i <= 60; i++) r.Add("line " + i);
            var list = r.ToList();
            Check(list.Count == 50, "50 kept");
            Check(list[0] == "line 11" && list[49] == "line 60", "oldest dropped first, in order");
            for (int i = 1; i < list.Count; i++) Check(list[i] == "line " + (i + 11), "order at " + i);
            var few = new RecentLines(50);
            few.Add("a"); few.Add("b");
            Check(few.ToList().Count == 2 && few.ToList()[1] == "b", "fewer than capacity");
        }

        private static void TrafficCounterAdds()
        {
            var t = new TrafficCounter();
            t.Sent(100); t.Sent(20); t.Received(7); t.Refuse(); t.Refuse(); t.Received(-5);
            Check(t.MessagesSent == 2 && t.BytesSent == 120, "sent");
            Check(t.MessagesReceived == 2 && t.BytesReceived == 7, "received");
            Check(t.Refused == 2, "refused");
        }
    }
}
