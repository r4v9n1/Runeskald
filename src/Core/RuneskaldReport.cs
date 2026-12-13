using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using Runeskald.Admin;
using Runeskald.Compat;
using Runeskald.Net;
using Runeskald.Pure;
using Runeskald.Sync;
using UnityEngine;

namespace Runeskald.Core
{
    /// <summary>
    /// The shareable support report: Runeskald and game version, session kind, mods, patch modules, config sync, network
    /// and ownership state, recent Runeskald warnings, and mod sections. Personal data (player and world names, platform
    /// ids, IPs, paths, the OS user) is removed before anything leaves the method.
    /// </summary>
    public static class RuneskaldReport
    {
        /// <summary>The report layout version written in the header.</summary>
        internal const int Format = 1;

        private sealed class ModSection
        {
            public string Name;
            public Func<string> Provider;
        }

        private static readonly List<ModSection> Sections = new List<ModSection>();

        /// <summary>
        /// Adds a section; <paramref name="provider"/> runs each time a report is built (exceptions are caught and shown as
        /// one line). Its text is cleaned like the rest. One section per name; adding the same name replaces it.
        /// </summary>
        public static void AddSection(string name, Func<string> provider)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("name is empty");
            if (provider == null) throw new ArgumentNullException("provider");
            lock (Sections)
            {
                foreach (var s in Sections)
                    if (string.Equals(s.Name, name, StringComparison.Ordinal)) { s.Provider = provider; return; }
                Sections.Add(new ModSection { Name = name, Provider = provider });
            }
        }

        /// <summary>Removes the section with that name (nothing happens when there is none).</summary>
        public static void RemoveSection(string name)
        {
            lock (Sections) Sections.RemoveAll(s => string.Equals(s.Name, name, StringComparison.Ordinal));
        }

        /// <summary>The local part of the report, cleaned of personal data.</summary>
        public static string Build()
        {
            var d = new ReportDocument();
            Describe(d, true);
            // Capped again after cleaning: placeholders can be longer than what they replace.
            return ReportDocument.Cap(Clean(d.ToText()), ReportDocument.MaxBytes);
        }

        /// <summary>The server's part, built on the server for an admin's request: cleaned there and capped at 1 MiB.</summary>
        internal static string BuildServerPart()
        {
            var d = new ReportDocument();
            Describe(d, false);
            return ReportDocument.Cap(Clean(d.ToText()), ReportDocument.MaxBytes);
        }

        /// <summary>
        /// Writes <paramref name="text"/> to BepInEx/Runeskald/reports/runeskald-report-yyyyMMdd-HHmmss.txt and returns the path
        /// relative to the game folder ("BepInEx/Runeskald/reports/..."); keeps the newest "Report / Keep files" reports.
        /// </summary>
        public static string Write(string text)
        {
            string folder = Path.Combine(Path.Combine(Paths.BepInExRootPath, "Runeskald"), "reports");
            Directory.CreateDirectory(folder);
            string name = ReportFiles.Unique(ReportFiles.FileName(DateTime.UtcNow), n => File.Exists(Path.Combine(folder, n)));
            File.WriteAllText(Path.Combine(folder, name), text ?? "", new UTF8Encoding(false));
            try
            {
                var names = new List<string>();
                foreach (var f in Directory.GetFiles(folder, ReportFiles.Prefix + "*.txt")) names.Add(Path.GetFileName(f));
                foreach (var old in ReportFiles.ToDelete(names, UI.AdminPanel.KeepReports))
                {
                    try { File.Delete(Path.Combine(folder, old)); }
                    catch (Exception e) { Log.Warn("Could not delete the old report " + old + ": " + e.Message); }
                }
            }
            catch (Exception e) { Log.Warn("Could not tidy the report folder: " + e.Message); }
            return "BepInEx/Runeskald/reports/" + name;
        }

        /// <summary>Copies text to the system clipboard; false on a headless server or when the clipboard fails.</summary>
        public static bool CopyToClipboard(string text)
        {
            if (Session.IsHeadless) return false;
            try
            {
                GUIUtility.systemCopyBuffer = text ?? "";
                return true;
            }
            catch (Exception e)
            {
                Log.Warn("Could not copy to the clipboard: " + e.Message);
                return false;
            }
        }

        /// <summary>
        /// The command and the panel's flow: builds the local part, asks the server for its part when this game is an admin
        /// client, writes the file and copies it. <paramref name="done"/> gets the text and the message to show.
        /// </summary>
        internal static void Create(bool includeServer, Action<string> progress, Action<string, string> done)
        {
            string local = Build();
            if (includeServer && !Session.IsServer && AdminQueries.CanQueryServer)
            {
                if (progress != null) progress("Asking the server for its part...");
                AdminQueries.RequestServerReport(
                    server => Finish(local + "\n== Server ==\n" + server, done),
                    reason => Finish(local + "\n== Server: " + reason + " ==\n", done));
                return;
            }
            Finish(local, done);
        }

        private static void Finish(string text, Action<string, string> done)
        {
            string message;
            try
            {
                string path = Write(text);
                bool copied = CopyToClipboard(text);
                long kb = (Encoding.UTF8.GetByteCount(text) + 1023) / 1024;
                message = "Report written: " + path + " (" + kb + " KB)" + (copied ? "; copied to the clipboard." : ".");
            }
            catch (Exception e)
            {
                Log.Error("Writing the report failed: " + e);
                message = "Writing the report failed: " + e.Message;
            }
            try { done(text, message); }
            catch (Exception e) { Log.Error("Report callback failed: " + e); }
        }

        // ---------------- content ----------------

        private static void Describe(ReportDocument d, bool withModSections)
        {
            Step(d, "Header", Header);
            Step(d, "Session", SessionPart);
            Step(d, "Mods", ModsPart);
            Step(d, "Patch modules", x => x.Line(Patches.Report()));
            Step(d, "Config sync", ConfigSync.DescribeForReport);
            Step(d, "Game assets", Assets.GameAssets.DescribeForReport);
            Step(d, "Net", NetPart);
            Step(d, "Ownership", OwnershipPart);
            Step(d, "Recent warnings", x =>
            {
                var recent = Log.Recent;
                if (recent.Count == 0) x.Line("(none)");
                foreach (var line in recent) x.Line(line);
            });
            if (!withModSections) return;
            List<ModSection> sections;
            lock (Sections) sections = new List<ModSection>(Sections);
            foreach (var s in sections)
            {
                d.Section(s.Name);
                try { d.Line(s.Provider() ?? ""); }
                catch (Exception e) { d.Line("(this section failed: " + e.GetType().Name + ": " + e.Message + ")"); }
            }
        }

        private static void Step(ReportDocument d, string name, Action<ReportDocument> part)
        {
            d.Section(name);
            try { part(d); }
            catch (Exception e) { d.Line("(this part failed: " + e.GetType().Name + ": " + e.Message + ")"); }
        }

        private static void Header(ReportDocument d)
        {
            d.Line("Report format", Format);
            d.Line("Runeskald", RuneskaldPlugin.Version);
            d.Line("Game", AdminQueries.GameVersionText());
            d.Line("Built for network version (compile time)", global::Version.c_networkVersion);
            d.Line("Written (UTC)", DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
        }

        private static void SessionPart(ReportDocument d)
        {
            d.Line("Kind", Session.Kind);
            d.Line("Admin", Session.LocalIsAdmin ? "yes" : "no");
            d.Line("Headless", Session.IsHeadless ? "yes" : "no");
            if (Session.IsClient)
            {
                var version = ModCompat.ServerVersion(RuneskaldPlugin.Guid);
                d.Line("Server has Runeskald", ModCompat.ServerHas(RuneskaldPlugin.Guid) + (version.HasValue ? " " + version.Value : ""));
            }
            int peers = 0;
            foreach (var p in RuneNet.Peers) if (!p.IsLocal) peers++;
            d.Line("Peers connected", peers);
            var znet = ZNet.instance;
            if (znet != null) d.Line("Players", znet.GetNrOfPlayers());
        }

        private static void ModsPart(ReportDocument d)
        {
            d.Line("Announced mods", ModCompat.LocalMods.Count);
            foreach (var m in ModCompat.LocalMods)
                d.Line("  " + m.Guid + " " + m.Name + " " + m.Version + " " + m.Requirement + " " + m.Match);
            var dependents = ModCompat.RuneskaldDependents();
            d.Line("Uses Runeskald, not announced", dependents.Count);
            foreach (var m in dependents) d.Line("  " + m);
            var others = ModCompat.OtherPlugins();
            d.Line("Other plugins", others.Count);
            foreach (var m in others) d.Line("  " + m);
            JotunnPart(d);
            if (Session.IsClient && ModCompat.IsServerModsKnown)
            {
                var problems = Compatibility.Evaluate(ModCompat.ServerMods, ModCompat.LocalMods);
                d.Line("Differences with the server", problems.Count);
                foreach (var p in problems) d.Line("  " + p.Message);
            }
        }

        /// <summary>Jotunn and the mods built on it, with the rule each asks Jotunn to enforce and, on a client, the server's answer.</summary>
        private static void JotunnPart(ReportDocument d)
        {
            if (!JotunnInterop.Loaded) { d.Line("Jotunn", "not installed"); return; }
            d.Line("Jotunn", JotunnInterop.Version.ToString() + " (its mods are announced unchecked; Jotunn enforces their rules)");
            var mods = JotunnInterop.Mods();
            d.Line("Mods built on Jotunn", mods.Count);
            bool client = Session.IsClient && ModCompat.IsServerModsKnown;
            foreach (var m in mods)
                d.Line("  " + JotunnRules.ReportLine(m) + (client ? ", server: " + ModCompat.ServerHas(m.Guid) : ""));
        }

        private static void NetPart(ReportDocument d)
        {
            float lq, rq, outB, inB; int ping;
            if (AdminQueries.TryGetNetStats(out lq, out rq, out ping, out outB, out inB))
                d.Line("Game net: quality local " + lq.ToString("0.00") + ", remote " + rq.ToString("0.00") + ", ping " + ping
                    + " ms, out " + (outB / 1024f).ToString("0.0") + " KB/s, in " + (inB / 1024f).ToString("0.0") + " KB/s");
            else d.Line("Game net: not available");
            int client = 0;
            var peers = new List<NetPeer>(RuneNet.Peers);
            peers.Sort((a, b) => a.ConnectOrder.CompareTo(b.ConnectOrder));
            if (RuneNet.LocalPeer != null) peers.Insert(0, RuneNet.LocalPeer);
            foreach (var p in peers)
            {
                string label = p.IsLocal ? "local" : (p.IsServer ? "server" : "client " + (++client));
                var s = p.Stats;
                d.Line("  " + label + ": sent " + s.MessagesSent + " msgs / " + s.BytesSent + " B, received " + s.MessagesReceived + " msgs / "
                    + s.BytesReceived + " B, refused " + s.Refused + ", outbox " + s.OutboxBytes + " B, pending " + s.PendingMessages
                    + " msgs / " + s.PendingBytes + " B");
            }
            d.Line("Loopback queue", RuneNet.LoopbackCount + " msgs / " + RuneNet.LoopbackBytes + " B");
            foreach (var ch in RuneNet.AllChannels)
                if (ch.PendingCount > 0) d.Line("  pending requests on " + ch.Name + ": " + ch.PendingCount);
        }

        private static void OwnershipPart(ReportDocument d)
        {
            d.Line("Ready", Shared.SharedObjects.IsReady ? "yes" : "no");
            d.Line("Pending requests", Shared.SharedObjects.PendingRequests);
            d.Line("Holds", Shared.SharedObjects.HoldCount);
            var counts = Shared.SharedObjects.ResultCounts;
            if (counts == null) { d.Line("Finished requests: (no session)"); return; }
            var sb = new StringBuilder("Finished requests:");
            for (int i = 0; i < counts.Length; i++) sb.Append(' ').Append((OwnershipResult)i).Append(' ').Append(counts[i]).Append(i + 1 < counts.Length ? "," : "");
            d.Line(sb.ToString());
        }

        // ---------------- cleaning ----------------

        private static string Clean(string text)
        {
            var s = new ReportScrubber();
            foreach (var p in RuneNet.Peers) AddName(s, SafeName(p));
            try
            {
                var znet = ZNet.instance;
                if (znet != null) foreach (var info in znet.GetPlayerList()) AddName(s, info.m_name);
            }
            catch (Exception) { }
            try
            {
                var game = Game.instance;
                if (game != null && game.GetPlayerProfile() != null) AddName(s, game.GetPlayerProfile().GetName());
                if (Player.m_localPlayer != null) AddName(s, Player.m_localPlayer.GetPlayerName());
            }
            catch (Exception) { }
            try
            {
                var world = ZNet.World;
                if (world != null) s.Add(world.m_name, "<world>");
            }
            catch (Exception) { }
            try
            {
                AddPath(s, Paths.BepInExRootPath, "BepInEx");
                AddPath(s, Paths.GameRootPath, "<game>");
            }
            catch (Exception) { }
            try { s.Add(Environment.UserName, "<user>"); } catch (Exception) { }
            return s.Clean(text);
        }

        private static string SafeName(NetPeer p)
        {
            try { return p.PlayerName; } catch (Exception) { return null; }
        }

        private static void AddName(ReportScrubber s, string name) { s.Add(name, "<player>"); }

        private static void AddPath(ReportScrubber s, string path, string placeholder)
        {
            if (string.IsNullOrEmpty(path)) return;
            path = path.TrimEnd('\\', '/');
            s.Add(path, placeholder);
            s.Add(path.Replace('\\', '/'), placeholder);
            s.Add(path.Replace('/', '\\'), placeholder);
        }
    }
}
