using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RuneskaldPreloader.Shared
{
    /// <summary>
    /// One text file to share when asking for help: runeskald.log, activity.txt, the installed mod files and the last problem
    /// lines of the BepInEx log. The guard plugin keeps one per game session up to date. File reading only, no game or Unity
    /// call, so it may run on any thread. The user's folder name is replaced with %USERPROFILE%.
    /// </summary>
    internal static class Report
    {
        public const int Kept = 10;
        /// <summary>At most this much of the end of LogOutput.log is read: a mod that spams errors must not make the report slow.</summary>
        public const long MaxLogBytes = 4L * 1024 * 1024;
        private static readonly object Gate = new object();

        /// <summary>Writes the session's report (the same file each time for the same start time) and keeps the newest ten.</summary>
        public static string Write(string bepinex, DateTime session, IList<string> modCheck)
        {
            lock (Gate)
            {
                string folder = Path.Combine(bepinex, Names.DataFolder);
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, "report-" + session.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".txt");
                File.WriteAllText(path, Build(bepinex, modCheck), new UTF8Encoding(false));
                foreach (string old in Directory.GetFiles(folder, "report-*.txt").OrderByDescending(f => f, StringComparer.Ordinal).Skip(Kept))
                {
                    try { File.Delete(old); } catch (Exception) { }
                }
                return path;
            }
        }

        /// <summary><paramref name="modCheck"/>: lines of a mod check against the game version, or null when none was made.</summary>
        public static string Build(string bepinex, IList<string> modCheck)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Runeskald Preloader " + Names.Version + " report - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine();
            sb.AppendLine("== runeskald.log ==");
            sb.AppendLine(ReadShared(Path.Combine(bepinex, Names.LogFile)) ?? "(none)");
            sb.AppendLine("== What mods are doing (activity.txt) ==");
            sb.AppendLine(ReadShared(Path.Combine(Path.Combine(bepinex, Names.DataFolder), Names.ActivityFile)) ?? "(not written yet: the game has not reached the main menu, or the activity view is off)");
            if (modCheck != null)
            {
                sb.AppendLine("== Mod check against this game version ==");
                foreach (string line in modCheck) sb.AppendLine(line);
                sb.AppendLine();
            }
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
            string bep = ReadShared(Path.Combine(bepinex, "LogOutput.log"), MaxLogBytes);
            if (bep == null) sb.AppendLine("(no LogOutput.log)");
            else
            {
                var hits = bep.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("[Error", StringComparison.Ordinal) || l.StartsWith("[Fatal", StringComparison.Ordinal) || l.StartsWith("[Warning", StringComparison.Ordinal)).ToList();
                foreach (string l in hits.Skip(Math.Max(0, hits.Count - 60))) sb.AppendLine(l);
                if (hits.Count == 0) sb.AppendLine("(none)");
            }
            return Private(sb.ToString());
        }

        private static string ReadShared(string path, long max = long.MaxValue)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    bool tail = s.Length > max;
                    if (tail) s.Seek(-max, SeekOrigin.End);
                    using (var r = new StreamReader(s, Encoding.UTF8))
                    {
                        if (tail) r.ReadLine(); // the first line is cut in the middle
                        return r.ReadToEnd();
                    }
                }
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
