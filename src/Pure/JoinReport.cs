using System;
using System.Collections.Generic;
using System.Text;

namespace Runeskald.Pure
{
    /// <summary>The texts a refused join shows: short lines for the connect-error screen and a full list to copy, with download links.</summary>
    public static class JoinReport
    {
        /// <summary>Most problem lines on the connect-error screen.</summary>
        public const int ScreenLines = 8;
        /// <summary>Most lines in the reject text a server sends (the text 1.0.x clients show), before "... and N more.".</summary>
        internal const int RejectTextLines = 12;

        private static readonly ProblemAction[] GroupOrder =
        {
            ProblemAction.GameVersion, ProblemAction.Install, ProblemAction.ChangeVersion, ProblemAction.Update, ProblemAction.Remove,
            ProblemAction.ServerUpdate, ProblemAction.ContentDiffers, ProblemAction.Other,
        };

        /// <summary>Short lines for the connect-error screen: at most <paramref name="maxLines"/>, then an "...and N more" line naming the Copy list button.</summary>
        public static string ScreenText(IList<CompatibilityProblem> problems, int maxLines = ScreenLines)
        {
            if (problems == null || problems.Count == 0) return "";
            if (maxLines < 1) maxLines = 1;
            var lines = new List<string>();
            foreach (var p in Ordered(problems))
            {
                if (lines.Count == maxLines) break;
                lines.Add(ShortLine(p));
            }
            int more = problems.Count - lines.Count;
            if (more > 0) lines.Add("...and " + more + " more. Press Copy list for all of them with download links.");
            return string.Join("\n", lines.ToArray());
        }

        /// <summary>
        /// The full list to copy, grouped by what to do (INSTALL, CHANGE VERSION, UPDATE, REMOVE OR DISABLE, ASK THE SERVER ADMIN,
        /// CONTENT DIFFERENCES, OTHER), one line per mod with its Hexium link and then its Thunderstore link when the package id is known. Plain ASCII punctuation.
        /// </summary>
        public static string ClipboardText(IList<CompatibilityProblem> problems, IList<ContentDifference> content)
        {
            return ClipboardText(problems, content, false, false);
        }

        // As the public ClipboardText, saying when the server had to cut the list or the content names to fit its message.
        internal static string ClipboardText(IList<CompatibilityProblem> problems, IList<ContentDifference> content, bool problemsTruncated, bool namesTruncated)
        {
            var sb = new StringBuilder();
            sb.Append("Runeskald: this server refused the join. What to do, mod by mod:\n");
            var all = problems ?? new List<CompatibilityProblem>();
            var usedDiffs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var action in GroupOrder)
            {
                bool header = false;
                foreach (var p in all)
                {
                    if (p == null || p.Action != action) continue;
                    if (!header) { sb.Append('\n').Append(GroupName(action)).Append('\n'); header = true; }
                    sb.Append("- ").Append(ClipboardLine(p));
                    string hexium = PackageIds.HexiumUrl(p.PackageId);
                    if (hexium != null) sb.Append("  Hexium: ").Append(hexium).Append("  Thunderstore: ").Append(PackageIds.ThunderstoreUrl(p.PackageId));
                    sb.Append('\n');
                    if (action == ProblemAction.ContentDiffers && content != null)
                        foreach (var d in content) if (d != null && string.Equals(d.Owner, p.Guid, StringComparison.Ordinal) && usedDiffs.Add(d.Owner)) AppendDetails(sb, d);
                }
                if (action == ProblemAction.ContentDiffers && content != null)
                {
                    foreach (var d in content)
                    {
                        if (d == null || d.Owner == null || !usedDiffs.Add(d.Owner)) continue;
                        if (!header) { sb.Append('\n').Append(GroupName(action)).Append('\n'); header = true; }
                        sb.Append("- ").Append(d.Owner).Append(": server ").Append(d.ServerCount).Append(" entries, you ").Append(d.ClientCount).Append('\n');
                        AppendDetails(sb, d);
                    }
                }
            }
            if (problemsTruncated) sb.Append("\n(The server cut this list to fit its network message; more problems were not sent.)\n");
            if (namesTruncated) sb.Append("\n(The server cut the content names to fit its network message; the lists above are not complete.)\n");
            return sb.ToString();
        }

        /// <summary>The reject text a server sends: the full messages, at most 12, then "... and N more." (bytes unchanged since 1.0.0).</summary>
        internal static string RejectText(IList<CompatibilityProblem> problems)
        {
            var lines = new List<string>();
            if (problems != null) foreach (var p in problems) lines.Add(p.Message);
            if (lines.Count > RejectTextLines) { int more = lines.Count - RejectTextLines; lines = lines.GetRange(0, RejectTextLines); lines.Add("... and " + more + " more."); }
            return string.Join("\n", lines.ToArray());
        }

        private static IEnumerable<CompatibilityProblem> Ordered(IList<CompatibilityProblem> problems)
        {
            foreach (var action in GroupOrder)
                foreach (var p in problems)
                    if (p != null && p.Action == action) yield return p;
            foreach (var p in problems)
                if (p != null && Array.IndexOf(GroupOrder, p.Action) < 0) yield return p;
        }

        private static string GroupName(ProblemAction a)
        {
            switch (a)
            {
                case ProblemAction.GameVersion: return "VALHEIM VERSION";
                case ProblemAction.Install: return "INSTALL";
                case ProblemAction.ChangeVersion: return "CHANGE VERSION";
                case ProblemAction.Update: return "UPDATE";
                case ProblemAction.Remove: return "REMOVE OR DISABLE";
                case ProblemAction.ServerUpdate: return "ASK THE SERVER ADMIN";
                case ProblemAction.ContentDiffers: return "CONTENT DIFFERENCES";
                default: return "OTHER";
            }
        }

        private static string V(SemVer? v) { return v.HasValue ? v.Value.ToString() : "?"; }

        private static string ShortLine(CompatibilityProblem p)
        {
            switch (p.Action)
            {
                case ProblemAction.Install: return "Install " + p.ModName + " " + V(p.Needed);
                case ProblemAction.ChangeVersion: return "Change " + p.ModName + " " + V(p.Installed) + " to " + V(p.Needed);
                case ProblemAction.Update: return "Update " + p.ModName + " " + V(p.Installed) + " to " + V(p.Needed) + " or newer";
                case ProblemAction.Remove: return "Remove or disable " + p.ModName + " " + V(p.Installed);
                case ProblemAction.ServerUpdate: return "Server admin: update " + p.ModName + " " + V(p.Installed) + " to " + V(p.Needed) + " or newer";
                case ProblemAction.ContentDiffers: return p.ModName + ": content differs from the server's";
                default: return p.Message ?? "";
            }
        }

        private static string ClipboardLine(CompatibilityProblem p)
        {
            switch (p.Action)
            {
                case ProblemAction.Install: return p.ModName + " " + V(p.Needed);
                case ProblemAction.ChangeVersion: return p.ModName + " " + V(p.Needed) + " (you have " + V(p.Installed) + ")";
                case ProblemAction.Update: return p.ModName + " " + V(p.Needed) + " or newer (you have " + V(p.Installed) + ")";
                case ProblemAction.Remove: return p.ModName + " " + V(p.Installed) + " (the server does not have it)";
                case ProblemAction.ServerUpdate: return p.ModName + ": the server has " + V(p.Installed) + ", your version needs " + V(p.Needed) + " or newer";
                case ProblemAction.ContentDiffers: return p.Message ?? p.ModName;
                default: return p.Message ?? "";
            }
        }

        private static void AppendDetails(StringBuilder sb, ContentDifference d)
        {
            foreach (var e in d.OnlyOnServer) sb.Append("    only on the server: ").Append(e.Kind).Append(' ').Append(e.Name).Append('\n');
            foreach (var e in d.OnlyOnClient) sb.Append("    only on your side: ").Append(e.Kind).Append(' ').Append(e.Name).Append('\n');
        }
    }
}
