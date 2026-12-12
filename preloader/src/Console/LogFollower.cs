using System;
using System.IO;
using System.Text;

namespace RuneskaldPreloader.Console
{
    /// <summary>Reads lines added to runeskald.log since the last poll; starts over when a new session rotated the file.</summary>
    internal sealed class LogFollower
    {
        private readonly string _path;
        private long _offset;

        public LogFollower(string path) { _path = path; }

        public bool Poll(ScreenModel model)
        {
            try
            {
                var info = new FileInfo(_path);
                if (!info.Exists) return false;
                if (info.Length < _offset) { _offset = 0; model.Reset(); }
                if (info.Length == _offset) return false;
                byte[] buffer;
                int read = 0;
                using (var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    stream.Seek(_offset, SeekOrigin.Begin);
                    buffer = new byte[Math.Min(stream.Length - _offset, 8L * 1024 * 1024)];
                    while (read < buffer.Length)
                    {
                        int n = stream.Read(buffer, read, buffer.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                }
                // Only whole lines: a line still being written (or a UTF-8 character cut in half) waits for the next poll.
                if (read == 0) return false;
                int lastNewline = Array.LastIndexOf(buffer, (byte)'\n', read - 1, read);
                if (lastNewline < 0) return false;
                _offset += lastNewline + 1;
                string text = Encoding.UTF8.GetString(buffer, 0, lastNewline);
                foreach (string line in text.Split('\n')) model.Apply(line.TrimEnd('\r'));
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
