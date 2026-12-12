using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RuneskaldPreloader.Shared
{
    /// <summary>
    /// runeskald.log: the short, user-facing log next to LogOutput.log. One line per event:
    /// "HH:mm:ss [TAG    ] text". Technical detail stays in BepInEx's own log.
    /// Each issue is written once (by key); the file stops growing at a size cap.
    /// </summary>
    internal static class RsTags
    {
        public const string Session = "SESSION";
        public const string Stage = "STAGE";
        public const string Mods = "MODS";
        public const string Mod = "MOD";
        public const string Scan = "SCAN";
        public const string Cfg = "CFG";
        public const string Error = "ERROR";
        public const string Alert = "ALERT";
        public const string Info = "INFO";
        public const string Double = "DOUBLE";
        public const string Breaker = "BREAKER";
        public const string Sync = "SYNC";
        public const string Assets = "ASSETS";
        public const string End = "END";
        public const int Width = 7;
    }

    internal struct RsLine
    {
        public string Time;
        public string Tag;
        public string Text;

        public static string Format(DateTime time, string tag, string text)
        {
            string t = (tag ?? RsTags.Info).ToUpperInvariant();
            if (t.Length > RsTags.Width) t = t.Substring(0, RsTags.Width);
            return time.ToString("HH:mm:ss") + " [" + t.PadRight(RsTags.Width) + "] " + OneLine(text);
        }

        /// <summary>Folds a message to one line of at most 300 characters.</summary>
        public static string OneLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(Math.Min(text.Length, 300));
            bool space = false;
            foreach (char c in text)
            {
                if (c == '\r' || c == '\n' || c == '\t' || char.IsControl(c))
                {
                    if (!space && sb.Length > 0) { sb.Append(' '); space = true; }
                    continue;
                }
                sb.Append(c);
                space = c == ' ';
                if (sb.Length >= 300) { sb.Length = 297; sb.Append("..."); break; }
            }
            return sb.ToString().TrimEnd();
        }

        public static bool TryParse(string line, out RsLine parsed)
        {
            parsed = default(RsLine);
            // "HH:mm:ss [TAG    ] text"
            if (line == null || line.Length < 19 || line[2] != ':' || line[5] != ':' || line[8] != ' ' || line[9] != '[') return false;
            int close = line.IndexOf(']', 10);
            if (close < 0 || close > 10 + RsTags.Width + 1) return false;
            parsed.Time = line.Substring(0, 8);
            parsed.Tag = line.Substring(10, close - 10).Trim();
            parsed.Text = close + 2 <= line.Length ? line.Substring(Math.Min(close + 2, line.Length)) : "";
            return parsed.Tag.Length > 0;
        }
    }

    /// <summary>Appends lines to runeskald.log. Thread-safe; tiny volume (a few lines per stage), so it writes in place.</summary>
    internal sealed class RsLogWriter : IDisposable
    {
        public const long SizeCap = 5L * 1024 * 1024;
        private readonly object _gate = new object();
        private readonly HashSet<string> _onceKeys = new HashSet<string>(StringComparer.Ordinal);
        private readonly string _path;
        private FileStream _stream;
        private bool _capped;
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        public RsLogWriter(string path)
        {
            _path = path;
        }

        public string Path { get { return _path; } }

        /// <summary>Moves the last session's log to runeskald.prev.log so each game start begins a clean file.</summary>
        public static void Rotate(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                string prev = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path), "runeskald.prev.log");
                if (File.Exists(prev)) File.Delete(prev);
                File.Move(path, prev);
            }
            catch (Exception)
            {
                // A window from the last session may still hold the file without delete sharing: start it empty instead.
                try { using (new FileStream(path, FileMode.Truncate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { } }
                catch (Exception) { }
            }
        }

        public void Write(string tag, string text)
        {
            WriteAt(DateTime.Now, tag, text);
        }

        /// <summary>Writes the line only the first time this key is seen in this session.</summary>
        public bool WriteOnce(string key, string tag, string text)
        {
            lock (_gate)
            {
                if (!_onceKeys.Add(key ?? "")) return false;
            }
            Write(tag, text);
            return true;
        }

        public void WriteAt(DateTime time, string tag, string text)
        {
            string line = RsLine.Format(time, tag, text) + "\r\n";
            lock (_gate)
            {
                if (_capped) return;
                try
                {
                    if (_stream == null)
                    {
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path));
                        _stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    }
                    if (_stream.Length >= SizeCap)
                    {
                        _capped = true;
                        line = RsLine.Format(time, RsTags.Info, "runeskald.log is full (5 MB); later lines are only in the BepInEx log") + "\r\n";
                    }
                    byte[] bytes = Utf8NoBom.GetBytes(line);
                    _stream.Write(bytes, 0, bytes.Length);
                    _stream.Flush();
                }
                catch (Exception)
                {
                    // The log must never break the game: drop the line.
                }
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_stream != null) { try { _stream.Dispose(); } catch (Exception) { } _stream = null; }
            }
        }
    }
}
