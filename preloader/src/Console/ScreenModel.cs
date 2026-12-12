using System;
using System.Collections.Generic;
using System.Linq;
using RuneskaldPreloader.Shared;

namespace RuneskaldPreloader.Console
{
    internal sealed class ModRow
    {
        public string Status;
        public string NameVersion;
        public string Detail;
    }

    internal sealed class ScreenLine
    {
        public string Text;
        public ConsoleColor Color;
    }

    /// <summary>What the window shows, built only from runeskald.log lines; draws to plain text lines with a color each.</summary>
    internal sealed class ScreenModel
    {
        public string Session = "Waiting for the game...";
        public string SessionTime;
        public string Stage = "Starting";
        public string Summary;
        public string GameVersion;
        public bool Ended;
        public string EndText;
        public readonly List<ModRow> Mods = new List<ModRow>();
        public readonly List<RsLine> Alerts = new List<RsLine>();

        public void Reset()
        {
            Session = "Waiting for the game...";
            SessionTime = null;
            Stage = "Starting";
            Summary = null;
            GameVersion = null;
            Ended = false;
            EndText = null;
            Mods.Clear();
            Alerts.Clear();
        }

        public void Apply(string rawLine)
        {
            RsLine line;
            if (!RsLine.TryParse(rawLine, out line)) return;
            switch (line.Tag)
            {
                case RsTags.Session:
                    Session = line.Text;
                    SessionTime = line.Time;
                    break;
                case RsTags.Stage:
                    Stage = line.Text;
                    break;
                case RsTags.Mods:
                    Summary = line.Text;
                    break;
                case RsTags.Mod:
                    ApplyMod(line.Text);
                    break;
                case RsTags.Info:
                    if (line.Text.StartsWith("Valheim ", StringComparison.Ordinal)) GameVersion = line.Text;
                    else AddAlert(line);
                    break;
                case RsTags.End:
                    Ended = true;
                    EndText = line.Text;
                    AddAlert(line);
                    break;
                default:
                    AddAlert(line);
                    break;
            }
        }

        private void AddAlert(RsLine line)
        {
            Alerts.Add(line);
            if (Alerts.Count > 500) Alerts.RemoveRange(0, Alerts.Count - 500);
        }

        private void ApplyMod(string text)
        {
            int space = text.IndexOf(' ');
            if (space <= 0) return;
            string status = text.Substring(0, space);
            string rest = text.Substring(space).Trim();
            string detail = null;
            int dash = rest.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0) { detail = rest.Substring(dash + 3); rest = rest.Substring(0, dash); }
            ModRow row = Mods.FirstOrDefault(m => m.NameVersion == rest);
            if (row == null) { row = new ModRow { NameVersion = rest }; Mods.Add(row); }
            row.Status = status;
            row.Detail = detail;
        }

        public static ConsoleColor StatusColor(string status)
        {
            switch (status)
            {
                case "OK": return ConsoleColor.Gray;
                case "ERRORS": return ConsoleColor.Yellow;
                case "FAILED": return ConsoleColor.Red;
                case "DOUBLE":
                case "WARN": return ConsoleColor.DarkYellow;
                default: return ConsoleColor.Gray;
            }
        }

        public static ConsoleColor TagColor(string tag)
        {
            switch (tag)
            {
                case RsTags.Error:
                case RsTags.Alert: return ConsoleColor.Red;
                case RsTags.Cfg:
                case RsTags.Scan: return ConsoleColor.Yellow;
                case RsTags.Double: return ConsoleColor.Yellow;
                case RsTags.Sync: return ConsoleColor.Gray;
                case RsTags.End: return ConsoleColor.Gray;
                default: return ConsoleColor.Gray;
            }
        }

        private static int Rank(string status)
        {
            switch (status)
            {
                case "FAILED": return 0;
                case "ERRORS": return 1;
                case "DOUBLE":
                case "WARN": return 2;
                case "OK": return 4;
                default: return 3;
            }
        }

        /// <summary>The whole screen as width x height lines (padded), problems first.</summary>
        public List<ScreenLine> Render(int width, int height, string clock, string uptime, string footerNote)
        {
            width = Math.Max(40, width);
            height = Math.Max(12, height);
            var lines = new List<ScreenLine>();
            Action<string, ConsoleColor> add = (t, c) => lines.Add(new ScreenLine { Text = Fit(t, width), Color = c });

            add(Header(width, clock, uptime), ConsoleColor.White);
            add(" " + (GameVersion ?? Session) + (Summary != null ? "   |   " + Summary : ""), ConsoleColor.Gray);
            add(new string('-', width - 1), ConsoleColor.DarkGray);

            const int footerRows = 3;
            int bodyRows = height - lines.Count - footerRows;
            int alertRowsWanted = Math.Min(Alerts.Count + 1, Math.Max(4, bodyRows / 2));
            int modRows = Math.Max(2, bodyRows - alertRowsWanted - 1);

            var ordered = Mods.OrderBy(m => Rank(m.Status)).ThenBy(m => m.NameVersion, StringComparer.OrdinalIgnoreCase).ToList();
            if (ordered.Count == 0) add(" Mods: waiting for BepInEx to load them...", ConsoleColor.DarkGray);
            int shown = 0;
            foreach (var m in ordered)
            {
                bool lastRow = shown == modRows - 1 && ordered.Count > modRows;
                if (lastRow)
                {
                    int okLeft = ordered.Skip(shown).Count(x => x.Status == "OK");
                    int otherLeft = ordered.Count - shown - okLeft;
                    add("  ... " + (ordered.Count - shown) + " more" + (otherLeft == 0 ? ", all OK" : " (" + otherLeft + " not OK)") + " - make the window taller to see them", ConsoleColor.DarkGray);
                    shown++;
                    break;
                }
                if (shown >= modRows) break;
                string text = "  " + m.Status.PadRight(7) + " " + m.NameVersion + (m.Detail != null ? "   " + m.Detail : "");
                add(text, StatusColor(m.Status));
                shown++;
            }
            add(new string('-', width - 1), ConsoleColor.DarkGray);

            int alertRows = height - lines.Count - footerRows;
            if (Alerts.Count == 0) add(" No problems reported.", ConsoleColor.DarkGray);
            else
            {
                // Newest at the bottom; each alert wraps onto at most 3 rows.
                var blocks = new List<List<ScreenLine>>();
                int used = 0, hidden = 0;
                for (int i = Alerts.Count - 1; i >= 0; i--)
                {
                    var a = Alerts[i];
                    List<string> rows = Wrap(" " + a.Time + " " + a.Tag.PadRight(6) + " ", a.Text, width - 1, 3);
                    int room = alertRows - used - (i > 0 ? 1 : 0);
                    if (rows.Count > room) { hidden = i + 1; break; }
                    blocks.Insert(0, rows.Select(r => new ScreenLine { Text = Fit(r, width), Color = TagColor(a.Tag) }).ToList());
                    used += rows.Count;
                }
                if (hidden > 0) add(" (" + hidden + " earlier lines in runeskald.log - press L)", ConsoleColor.DarkGray);
                foreach (var b in blocks) lines.AddRange(b);
            }
            while (lines.Count < height - footerRows) add("", ConsoleColor.Gray);
            add(new string('-', width - 1), ConsoleColor.DarkGray);
            add(" " + (footerNote ?? ""), ConsoleColor.Gray);
            add(" [2-6] pages [R] report  [L] log [B] BepInEx log  [C] settings  [S] save logs  [Q] close", ConsoleColor.White);
            return lines;
        }

        /// <summary>The top line: name, version, stage on the left; uptime and clock on the right.</summary>
        public string Header(int width, string clock, string uptime)
        {
            string head = " RUNESKALD PRELOADER " + Names.Version + "   " + (Ended ? "GAME CLOSED" : Stage.ToUpperInvariant());
            string right = (uptime != null ? "up " + uptime + "   " : "") + clock + " ";
            return head.PadRight(Math.Max(0, width - 1 - right.Length)) + right;
        }

        /// <summary>Wraps text after a prefix at word breaks; follow-on rows are indented under the text.</summary>
        public static List<string> Wrap(string prefix, string text, int max, int maxRows)
        {
            var rows = new List<string>();
            string indent = new string(' ', prefix.Length);
            string rest = text ?? "";
            string lead = prefix;
            int room = Math.Max(10, max - prefix.Length);
            while (rest.Length > 0 && rows.Count < maxRows)
            {
                if (rest.Length <= room) { rows.Add(lead + rest); rest = ""; break; }
                if (rows.Count == maxRows - 1) { rows.Add(lead + rest.Substring(0, room - 3) + "..."); rest = ""; break; }
                int cut = rest.LastIndexOf(' ', room);
                if (cut < room / 2) cut = room;
                rows.Add(lead + rest.Substring(0, cut).TrimEnd());
                rest = rest.Substring(cut).TrimStart();
                lead = indent;
            }
            if (rows.Count == 0) rows.Add(prefix);
            return rows;
        }

        internal static string Fit(string text, int width)
        {
            text = text ?? "";
            int max = width - 1; // never write the last column: it scrolls some consoles
            if (text.Length > max) text = text.Substring(0, Math.Max(0, max - 3)) + "...";
            return text.PadRight(max);
        }
    }
}
