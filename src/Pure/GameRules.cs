using System;
using System.Collections.Generic;
using System.Text;

namespace Runeskald.Pure
{
    /// <summary>What kind of game this process is running right now.</summary>
    public enum SessionKind
    {
        /// <summary>No game session: main menu or loading.</summary>
        None = 0,
        /// <summary>A local world that nobody else can join. This process is the server and the only client.</summary>
        SinglePlayer = 1,
        /// <summary>A local world opened for others. This process is the server and also has its own player.</summary>
        Host = 2,
        /// <summary>Joined someone else's server.</summary>
        Client = 3,
        /// <summary>A headless server with no local player.</summary>
        DedicatedServer = 4,
    }

    /// <summary>Game-free decisions, kept here so they are tested without Valheim.</summary>
    public static class SessionRules
    {
        /// <summary>Decides the session kind from the game's own flags.</summary>
        public static SessionKind Decide(bool hasNetwork, bool isServer, bool openServer, bool headless)
        {
            if (!hasNetwork) return SessionKind.None;
            if (!isServer) return SessionKind.Client;
            if (headless) return SessionKind.DedicatedServer;
            return openServer ? SessionKind.Host : SessionKind.SinglePlayer;
        }

        /// <summary>True when this process is the server (single player, host or dedicated).</summary>
        public static bool IsServer(SessionKind kind)
        {
            return kind == SessionKind.SinglePlayer || kind == SessionKind.Host || kind == SessionKind.DedicatedServer;
        }

        /// <summary>True when this process has its own player (single player, host or client).</summary>
        public static bool HasLocalPlayer(SessionKind kind)
        {
            return kind == SessionKind.SinglePlayer || kind == SessionKind.Host || kind == SessionKind.Client;
        }
    }

    /// <summary>The game's own string hash (Valheim's GetStableHashCode), reproduced so ids match the game and other libraries.</summary>
    public static class GameHash
    {
        public static int Of(string s)
        {
            if (s == null) throw new ArgumentNullException("s");
            unchecked
            {
                int a = 5381;
                int b = a;
                for (int i = 0; i < s.Length && s[i] != '\0'; i += 2)
                {
                    a = ((a << 5) + a) ^ s[i];
                    if (i == s.Length - 1 || s[i + 1] == '\0') break;
                    b = ((b << 5) + b) ^ s[i + 1];
                }
                return a + b * 1566083941;
            }
        }
    }

    /// <summary>Custom skill ids. The formula is the one Jötunn and SkillManager use, so a mod that moves to Runeskald keeps its players' skill levels.</summary>
    public static class SkillIds
    {
        /// <summary>The id of a skill identifier: the absolute game hash. The identifier must never change once players have the skill.</summary>
        public static int FromIdentifier(string identifier)
        {
            if (string.IsNullOrEmpty(identifier)) throw new ArgumentException("A skill identifier is required");
            int h = GameHash.Of(identifier);
            return h == int.MinValue ? int.MaxValue : Math.Abs(h);
        }

        /// <summary>Why an id cannot be used, or null when it can. <paramref name="taken"/> maps ids already used to their owner.</summary>
        public static string Problem(int id, ICollection<int> vanillaIds, IDictionary<int, string> taken)
        {
            if (id <= 999) return "id " + id + " is in the game's own range (0 to 999)";
            if (vanillaIds != null && vanillaIds.Contains(id)) return "id " + id + " is a game skill";
            string owner;
            if (taken != null && taken.TryGetValue(id, out owner)) return "id " + id + " is already used by " + owner;
            return null;
        }
    }

    /// <summary>Splits a command's text into arguments. Double quotes group words; a backslash escapes a quote or backslash.</summary>
    public static class CommandLine
    {
        public static string[] Split(string text)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(text)) return list.ToArray();
            var sb = new StringBuilder();
            bool inQuotes = false, have = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\\' && i + 1 < text.Length && (text[i + 1] == '"' || text[i + 1] == '\\')) { sb.Append(text[++i]); have = true; continue; }
                if (c == '"') { inQuotes = !inQuotes; have = true; continue; }
                if (!inQuotes && char.IsWhiteSpace(c))
                {
                    if (have) { list.Add(sb.ToString()); sb.Length = 0; have = false; }
                    continue;
                }
                sb.Append(c);
                have = true;
            }
            if (have) list.Add(sb.ToString());
            return list.ToArray();
        }
    }

    /// <summary>Who may run a command.</summary>
    public enum CommandAccess
    {
        /// <summary>Every player.</summary>
        Anyone = 0,
        /// <summary>Only admins of the server (the host and single player count as admin).</summary>
        AdminOnly = 1,
    }

    public static class CommandRules
    {
        public static bool Allowed(CommandAccess access, bool isAdmin)
        {
            return access == CommandAccess.Anyone || isAdmin;
        }
    }

    /// <summary>
    /// Text format for mod key/value data files: a header line, then one "key=value" line per entry. Backslash escapes
    /// keep any key and value on one line, so a file stays readable and diffable.
    /// </summary>
    public static class KvCodec
    {
        public const string Header = "runeskald-kv 1";
        public const int MaxEntries = 100000;
        public const int MaxKeyChars = 512;
        public const int MaxValueChars = 1024 * 1024;

        public static string Write(IDictionary<string, string> data)
        {
            if (data == null) throw new ArgumentNullException("data");
            if (data.Count > MaxEntries) throw new ArgumentException("more than " + MaxEntries + " entries");
            var keys = new List<string>(data.Keys);
            keys.Sort(StringComparer.Ordinal);
            var sb = new StringBuilder();
            sb.Append(Header).Append('\n');
            foreach (var k in keys)
            {
                if (string.IsNullOrEmpty(k) || k.Length > MaxKeyChars) throw new ArgumentException("key is empty or longer than " + MaxKeyChars);
                string v = data[k] ?? "";
                if (v.Length > MaxValueChars) throw new ArgumentException("value of '" + k + "' is longer than " + MaxValueChars);
                Escape(sb, k, true);
                sb.Append('=');
                Escape(sb, v, false);
                sb.Append('\n');
            }
            return sb.ToString();
        }

        public static bool TryRead(string text, out Dictionary<string, string> data, out string error)
        {
            data = null; error = null;
            if (text == null) { error = "no text"; return false; }
            var lines = text.Replace("\r\n", "\n").Split('\n');
            if (lines.Length == 0 || lines[0] != Header) { error = "missing header '" + Header + "'"; return false; }
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length == 0) continue;
                int eq = FindSeparator(line);
                if (eq <= 0) { error = "line " + (i + 1) + " has no key"; return false; }
                string key, value;
                if (!TryUnescape(line.Substring(0, eq), out key) || !TryUnescape(line.Substring(eq + 1), out value)) { error = "line " + (i + 1) + " has a bad escape"; return false; }
                if (key.Length > MaxKeyChars || value.Length > MaxValueChars) { error = "line " + (i + 1) + " is too long"; return false; }
                if (result.Count >= MaxEntries) { error = "more than " + MaxEntries + " entries"; return false; }
                result[key] = value;
            }
            data = result;
            return true;
        }

        private static void Escape(StringBuilder sb, string s, bool isKey)
        {
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '=': if (isKey) sb.Append("\\="); else sb.Append('='); break;
                    default: sb.Append(c); break;
                }
            }
        }

        private static int FindSeparator(string line)
        {
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '\\') { i++; continue; }
                if (line[i] == '=') return i;
            }
            return -1;
        }

        private static bool TryUnescape(string s, out string result)
        {
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c != '\\') { sb.Append(c); continue; }
                if (++i >= s.Length) { result = null; return false; }
                switch (s[i])
                {
                    case '\\': sb.Append('\\'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case '=': sb.Append('='); break;
                    default: result = null; return false;
                }
            }
            result = sb.ToString();
            return true;
        }
    }

    /// <summary>A bounded first-in first-out queue of messages a process sends to itself (single player and host).</summary>
    public sealed class LoopbackQueue
    {
        public sealed class Item
        {
            public int ChannelHash;
            public uint CorrelationId;
            public FrameFlags Flags;
            public byte[] Payload;
            /// <summary>True when the local client sent it to the local server; false when the server sent it to the local client.</summary>
            public bool ToServer;
        }

        private readonly Queue<Item> _items = new Queue<Item>();
        private readonly long _maxBytes;
        private long _bytes;

        public LoopbackQueue(long maxBytes)
        {
            if (maxBytes <= 0) throw new ArgumentOutOfRangeException("maxBytes");
            _maxBytes = maxBytes;
        }

        public int Count { get { return _items.Count; } }
        public long Bytes { get { return _bytes; } }

        /// <summary>Adds a message; false (and nothing queued) when it would go over the byte limit.</summary>
        public bool TryEnqueue(Item item)
        {
            if (item == null) throw new ArgumentNullException("item");
            long size = item.Payload == null ? 0 : item.Payload.Length;
            if (_bytes + size > _maxBytes) return false;
            _items.Enqueue(item);
            _bytes += size;
            return true;
        }

        /// <summary>Takes the messages queued so far. Messages queued while they are handled wait for the next call.</summary>
        public List<Item> TakeAll()
        {
            var list = new List<Item>(_items);
            _items.Clear();
            _bytes = 0;
            return list;
        }

        public void Clear() { _items.Clear(); _bytes = 0; }
    }
}
