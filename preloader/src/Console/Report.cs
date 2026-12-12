using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using RuneskaldPreloader.Shared;

namespace RuneskaldPreloader.Console
{
    /// <summary>
    /// The on-demand report (key R): runeskald.log, the full mod check, the installed mod files and the last problem lines
    /// of the BepInEx log, in one text file to share when asking for help. The user's folder name is replaced with %USERPROFILE%.
    /// </summary>
    internal static class Report
    {
        public static string Write(string bepinex, ScanResult scan)
        {
            string folder = Path.Combine(bepinex, Names.DataFolder);
            Directory.CreateDirectory(folder);
            foreach (string old in Directory.GetFiles(folder, "report-*.txt").OrderByDescending(f => f, StringComparer.Ordinal).Skip(9))
            {
                try { File.Delete(old); } catch (Exception) { }
            }
            string path = Path.Combine(folder, "report-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt");
            File.WriteAllText(path, Build(bepinex, scan), new UTF8Encoding(false));
            return path;
        }

        public static string Build(string bepinex, ScanResult scan)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Runeskald Preloader " + Names.Version + " report - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine();
            sb.AppendLine("== runeskald.log ==");
            sb.AppendLine(ReadShared(Path.Combine(bepinex, Names.LogFile)) ?? "(none)");
            sb.AppendLine("== What mods are doing (activity.txt) ==");
            sb.AppendLine(ReadShared(Path.Combine(Path.Combine(bepinex, Names.DataFolder), Names.ActivityFile)) ?? "(not written yet: the game has not reached the main menu, or the activity view is off)");
            sb.AppendLine("== Mod check against this game version ==");
            if (scan == null) sb.AppendLine("(not run in this window: it is off in the settings or still running)");
            else
            {
                sb.AppendLine(scan.Summary() + (scan.FromCache ? " (from cache: no file changed since the last check)" : ""));
                sb.AppendLine("game references " + scan.GameRefs + ", Harmony targets " + scan.HarmonyTargets + ", name lookups " + scan.NameLookups);
                foreach (var p in scan.Problems) sb.AppendLine("  " + p.File + ": " + p.Text);
            }
            sb.AppendLine();
            sb.AppendLine("== Installed files ==");
            foreach (string sub in new[] { "patchers", "plugins" })
            {
                string dir = Path.Combine(bepinex, sub);
                if (!Directory.Exists(dir)) continue;
                foreach (string f in Directory.GetFiles(dir, "*.dll", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    string version = "";
                    try { version = FileVersionInfo.GetVersionInfo(f).FileVersion ?? ""; } catch (Exception) { }
                    sb.AppendLine("  " + sub + "/" + f.Substring(dir.Length).TrimStart('\\', '/').Replace('\\', '/') + "  " + new FileInfo(f).Length + " bytes  " + version);
                }
            }
            sb.AppendLine();
            sb.AppendLine("== Last warnings and errors in the BepInEx log ==");
            string bep = ReadShared(Path.Combine(bepinex, "LogOutput.log"));
            if (bep == null) sb.AppendLine("(no LogOutput.log)");
            else
            {
                var hits = bep.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("[Error", StringComparison.Ordinal) || l.StartsWith("[Fatal", StringComparison.Ordinal) || l.StartsWith("[Warning", StringComparison.Ordinal)).ToList();
                foreach (string l in hits.Skip(Math.Max(0, hits.Count - 60))) sb.AppendLine(l);
                if (hits.Count == 0) sb.AppendLine("(none)");
            }
            return Private(sb.ToString());
        }

        private static string ReadShared(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(s, Encoding.UTF8))
                    return r.ReadToEnd();
            }
            catch (Exception) { return null; }
        }

        /// <summary>Replaces the user's profile folder and account name, so a shared report carries no personal names.</summary>
        public static string Private(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(profile))
            {
                text = Replace(text, profile, "%USERPROFILE%");
                text = Replace(text, profile.Replace('\\', '/'), "%USERPROFILE%");
            }
            string user = Environment.UserName;
            if (!string.IsNullOrEmpty(user) && user.Length >= 3)
            {
                text = Replace(text, "\\" + user + "\\", "\\%USERNAME%\\");
                text = Replace(text, "/" + user + "/", "/%USERNAME%/");
            }
            return text;
        }

        private static string Replace(string text, string find, string with)
        {
            int i = 0;
            var sb = new StringBuilder();
            while (true)
            {
                int j = text.IndexOf(find, i, StringComparison.OrdinalIgnoreCase);
                if (j < 0) { sb.Append(text, i, text.Length - i); return sb.ToString(); }
                sb.Append(text, i, j - i).Append(with);
                i = j + find.Length;
            }
        }
    }
}
