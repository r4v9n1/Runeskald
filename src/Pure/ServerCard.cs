using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Runeskald.Pure
{
    /// <summary>One line a mod on the server added to its card.</summary>
    public sealed class CardLine
    {
        /// <summary>The mod's GUID and its own name for the line, "my.mod.guid/season".</summary>
        public readonly string Key;
        public readonly string Text;
        public CardLine(string key, string text) { Key = key ?? ""; Text = text ?? ""; }
    }

    /// <summary>
    /// What a server tells about itself before a player joins. Everything here was written by the server's owner, a stranger to
    /// the player: texts are cut to length and free of text tags and control characters, and nothing in it is ever run or opened.
    /// </summary>
    public sealed class ServerCard
    {
        /// <summary>One short line from the server's owner; empty when there is none.</summary>
        public string Message = "";
        /// <summary>A longer text (rules, about); may have line breaks; empty when there is none.</summary>
        public string About = "";
        /// <summary>The owner's colour as "#RRGGBB"; empty when none was chosen.</summary>
        public string Color = "";
        /// <summary>Prefab name of an item of the game whose icon stands for the server ("TrophyEikthyr"); empty when none. It may not exist.</summary>
        public string Emblem = "";
        /// <summary>The world's day, when the server tells it.</summary>
        public int? Day;
        /// <summary>The defeated bosses as the game's key names without "defeated_" ("eikthyr"); null when the server does not tell.</summary>
        public List<string> Bosses;
        /// <summary>Lines of mods on the server.</summary>
        public List<CardLine> Lines = new List<CardLine>();
        /// <summary>The server's Runeskald version.</summary>
        public SemVer Runeskald;
        /// <summary>The mods the join check looks at; null when the server does not tell them.</summary>
        public List<ModInfo> Mods;
        /// <summary>The card was too large and parts were left out.</summary>
        public bool IsCut;

        internal int HandshakeProtocol = HelloCodec.CurrentProtocol;
        internal JoinTerms Game;
    }

    /// <summary>Whether a player's game fits a server, judged from its card.</summary>
    public enum CardVerdict
    {
        /// <summary>The card does not tell the server's mods.</summary>
        Unknown = 0,
        /// <summary>Game version and checked mods match. The server still decides: password, ban list, player count, content check.</summary>
        Fits = 1,
        /// <summary>The server would refuse this game; the problems say why.</summary>
        Problems = 2,
    }

    /// <summary>Texts of a card: short and plain, without text tags and invisible characters.</summary>
    internal static class CardText
    {
        internal const int MessageChars = 160, AboutChars = 600, LineChars = 100, EmblemChars = 40, NameChars = 80;

        internal static string Clean(string text, int maxChars, bool lineBreaks)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(Math.Min(text.Length, maxChars));
            bool blank = true; // no leading blanks, no runs of blanks
            int breaks = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\r') continue;
                // Text tags ("<size=900>") need a '<': without one nothing a server sends can change how the text is drawn.
                // What looks like a tag goes whole, so the player does not read its rest; any other '<' goes alone.
                if (c == '<') { i = TagEnd(text, i); continue; }
                if (c == '\n' && lineBreaks)
                {
                    while (sb.Length > 0 && sb[sb.Length - 1] == ' ') sb.Length--;
                    if (sb.Length == 0 || ++breaks > 2) continue;
                    if (sb.Length >= maxChars) break;
                    sb.Append('\n'); blank = true; continue;
                }
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1])) continue;
                    if (sb.Length + 2 > maxChars) break;
                    sb.Append(c).Append(text[++i]); blank = false; breaks = 0; continue;
                }
                if (char.IsLowSurrogate(c)) continue;
                UnicodeCategory k = char.GetUnicodeCategory(c);
                if (k == UnicodeCategory.Format) continue; // invisible, or turns the writing direction around
                bool space = char.IsWhiteSpace(c) || char.IsControl(c);
                if (space && blank) continue;
                if (sb.Length >= maxChars) break;
                sb.Append(space ? ' ' : c); blank = space;
                if (!space) breaks = 0;
            }
            while (sb.Length > 0 && (sb[sb.Length - 1] == ' ' || sb[sb.Length - 1] == '\n')) sb.Length--;
            return sb.ToString();
        }

        private static int TagEnd(string text, int at)
        {
            if (at + 1 >= text.Length || !(char.IsLetter(text[at + 1]) || text[at + 1] == '/' || text[at + 1] == '#')) return at;
            for (int i = at + 1; i < text.Length && i - at <= 64; i++)
            {
                if (text[i] == '>') return i;
                if (text[i] == '<' || text[i] == '\n') break;
            }
            return at;
        }

        /// <summary>"#RRGGBB" in capitals, or "" when it is not a colour.</summary>
        internal static string Color(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string t = text.Trim().TrimStart('#').ToUpperInvariant();
            if (t.Length != 6) return "";
            foreach (char c in t) if (!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F'))) return "";
            return "#" + t;
        }

        /// <summary>A prefab or boss name: letters, digits, _ and - only, else "".</summary>
        internal static string Id(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string t = text.Trim();
            if (t.Length > EmblemChars) return "";
            foreach (char c in t) if (!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_' || c == '-')) return "";
            return t;
        }
    }

    /// <summary>
    /// The card as bytes: a version, then records of tag, length and data. A reader skips records it does not know, so later
    /// versions can add some; a broken card is refused whole.
    /// </summary>
    internal static class ServerCardCodec
    {
        internal const byte Format = 1;
        internal const int MaxBytes = 128 * 1024, MaxLines = 16, MaxBosses = 32;
        private const byte TagMessage = 1, TagAbout = 2, TagColor = 3, TagEmblem = 4, TagDay = 5, TagBosses = 6, TagLine = 7, TagRuneskald = 8, TagMods = 9, TagPackages = 10, TagGame = 11, TagCut = 12;

        internal static byte[] Write(ServerCard card)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write(Format);
                Text(w, TagMessage, CardText.Clean(card.Message, CardText.MessageChars, false));
                Text(w, TagAbout, CardText.Clean(card.About, CardText.AboutChars, true));
                Text(w, TagColor, CardText.Color(card.Color));
                Text(w, TagEmblem, CardText.Id(card.Emblem));
                if (card.Day.HasValue) Record(w, TagDay, BitConverter.GetBytes(card.Day.Value));
                if (card.Bosses != null) Record(w, TagBosses, Encoding.UTF8.GetBytes(string.Join(",", card.Bosses.ToArray())));
                int lines = 0;
                foreach (var line in card.Lines)
                {
                    string text = CardText.Clean(line.Text, CardText.LineChars, false);
                    if (text.Length == 0 || lines++ >= MaxLines) continue;
                    Text(w, TagLine, CardText.Clean(line.Key, CardText.NameChars, false) + "\n" + text);
                }
                if (card.Game != null)
                {
                    byte[] game = Encoding.UTF8.GetBytes(CardText.Clean(card.Game.GameVersion, 32, false));
                    var b = new byte[4 + game.Length];
                    Buffer.BlockCopy(BitConverter.GetBytes(card.Game.NetworkVersion), 0, b, 0, 4);
                    Buffer.BlockCopy(game, 0, b, 4, game.Length);
                    Record(w, TagGame, b);
                }
                var hello = new Hello { HandshakeProtocol = card.HandshakeProtocol, LibraryVersion = card.Runeskald };
                if (card.Mods != null)
                {
                    var ids = new List<string>();
                    bool anyId = false;
                    foreach (var m in card.Mods)
                    {
                        // The join check never refuses for these, so they only would make the card larger.
                        if (m.Requirement == ModRequirement.NotChecked) continue;
                        if (hello.Mods.Count >= HelloCodec.MaxMods) break;
                        hello.Mods.Add(m);
                        bool ok = PackageIds.IsValid(m.PackageId);
                        ids.Add(ok ? m.PackageId : "");
                        anyId |= ok;
                    }
                    Record(w, TagMods, HelloCodec.Write(hello));
                    if (anyId) Record(w, TagPackages, Encoding.UTF8.GetBytes(string.Join("\n", ids.ToArray())));
                }
                else Record(w, TagRuneskald, HelloCodec.Write(hello));
                if (card.IsCut) Record(w, TagCut, new byte[0]);
                w.Flush();
                return ms.ToArray();
            }
        }

        private static void Text(BinaryWriter w, byte tag, string text) { if (text.Length > 0) Record(w, tag, Encoding.UTF8.GetBytes(text)); }
        private static void Record(BinaryWriter w, byte tag, byte[] data) { w.Write(tag); w.Write(data.Length); w.Write(data); }

        internal static bool TryRead(byte[] data, out ServerCard card)
        {
            card = null;
            if (data == null || data.Length < 1 || data.Length > MaxBytes || data[0] != Format) return false;
            var c = new ServerCard();
            string packages = null;
            bool known = false;
            int at = 1;
            while (at < data.Length)
            {
                if (data.Length - at < 5) return false;
                byte tag = data[at];
                int length = BitConverter.ToInt32(data, at + 1);
                at += 5;
                if (length < 0 || length > data.Length - at) return false;
                switch (tag)
                {
                    case TagMessage: c.Message = CardText.Clean(Str(data, at, length), CardText.MessageChars, false); break;
                    case TagAbout: c.About = CardText.Clean(Str(data, at, length), CardText.AboutChars, true); break;
                    case TagColor: c.Color = CardText.Color(Str(data, at, length)); break;
                    case TagEmblem: c.Emblem = CardText.Id(Str(data, at, length)); break;
                    case TagDay:
                        if (length != 4) return false;
                        c.Day = Math.Max(0, BitConverter.ToInt32(data, at));
                        break;
                    case TagBosses:
                        c.Bosses = new List<string>();
                        foreach (string part in Str(data, at, length).Split(','))
                        {
                            string id = CardText.Id(part);
                            if (id.Length > 0 && c.Bosses.Count < MaxBosses && !c.Bosses.Contains(id)) c.Bosses.Add(id);
                        }
                        break;
                    case TagLine:
                        string line = Str(data, at, length);
                        int nl = line.IndexOf('\n');
                        if (nl < 0) return false;
                        string text = CardText.Clean(line.Substring(nl + 1), CardText.LineChars, false);
                        if (text.Length > 0 && c.Lines.Count < MaxLines) c.Lines.Add(new CardLine(CardText.Clean(line.Substring(0, nl), CardText.NameChars, false), text));
                        break;
                    case TagRuneskald:
                    case TagMods:
                        var blob = new byte[length];
                        Buffer.BlockCopy(data, at, blob, 0, length);
                        Hello hello; string error;
                        if (!HelloCodec.TryRead(blob, out hello, out error)) return false;
                        c.Runeskald = hello.LibraryVersion;
                        c.HandshakeProtocol = hello.HandshakeProtocol;
                        known = true;
                        if (tag == TagMods)
                        {
                            c.Mods = hello.Mods;
                            foreach (var m in c.Mods) m.Name = Name(m);
                        }
                        break;
                    case TagPackages: packages = Str(data, at, length); break;
                    case TagGame:
                        if (length < 4) return false;
                        c.Game = new JoinTerms { NetworkVersion = BitConverter.ToUInt32(data, at), GameVersion = CardText.Clean(Str(data, at + 4, length - 4), 32, false) };
                        break;
                    case TagCut: c.IsCut = true; break;
                }
                at += length;
            }
            if (!known) return false;
            if (packages != null && c.Mods != null)
            {
                string[] ids = packages.Split('\n');
                if (ids.Length == c.Mods.Count)
                    for (int i = 0; i < ids.Length; i++) if (PackageIds.IsValid(ids[i])) c.Mods[i].PackageId = ids[i];
            }
            card = c;
            return true;
        }

        private static string Str(byte[] data, int at, int length) { return Encoding.UTF8.GetString(data, at, length); }

        private static string Name(ModInfo m)
        {
            string name = CardText.Clean(m.Name, CardText.NameChars, false);
            return name.Length > 0 ? name : CardText.Clean(m.Guid, CardText.NameChars, false);
        }
    }

    /// <summary>
    /// A card as the short text values a Steam server answers to anyone who asks ("rules"). Two limits were measured on the
    /// game's Steam: the start menu gets at most 127 characters of a value, and the server sends all values in one datagram,
    /// which gets lost on many connections above 1200 bytes. So: values of 120, and 1100 bytes for the whole card, which
    /// leaves room for the answer's own head.
    /// </summary>
    internal static class CardRules
    {
        internal const string Prefix = "rskald";
        internal const int ValueChars = 120, TotalBytes = 1100, MaxValues = 16;
        private const int MaxInflated = 16 * 1024;

        /// <summary>
        /// The values to publish, first one under Prefix + "0". A card that is too large loses, in this order, the lines of mods,
        /// the package ids, the long text, the mod list (whole: half a list would tell a player they fit) and the bosses.
        /// </summary>
        internal static List<string> Pack(ServerCard card)
        {
            for (int step = 0; ; step++)
            {
                var c = Reduced(card, step);
                var values = Split(ServerCardCodec.Write(c));
                if (values != null) return values;
                if (step == 5) return new List<string>();
            }
        }

        private static ServerCard Reduced(ServerCard s, int step)
        {
            var c = new ServerCard
            {
                Message = s.Message, Color = s.Color, Emblem = s.Emblem, Day = s.Day, Runeskald = s.Runeskald, HandshakeProtocol = s.HandshakeProtocol, Game = s.Game,
                Lines = step < 1 ? s.Lines : new List<CardLine>(),
                About = step < 3 ? s.About : "",
                Mods = step < 4 ? s.Mods : null,
                Bosses = step < 5 ? s.Bosses : null,
            };
            if (step >= 2 && c.Mods != null)
            {
                var plain = new List<ModInfo>();
                foreach (var m in c.Mods) plain.Add(new ModInfo(m.Guid, m.Name, m.Version, m.Requirement, m.Match, m.MinimumOtherVersion));
                c.Mods = plain;
            }
            c.IsCut = s.IsCut || (step >= 1 && s.Lines.Count > 0) || (step >= 3 && !string.IsNullOrEmpty(s.About)) || (step >= 4 && s.Mods != null) || (step >= 5 && s.Bosses != null);
            return c;
        }

        private static List<string> Split(byte[] raw)
        {
            if (raw.Length > MaxInflated) return null;
            byte[] packed = Wire.Deflate(raw);
            string text = Convert.ToBase64String(packed).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            // Head of the first value: format, number of values, check number, length before packing.
            string head = "." + Check(packed).ToString("x8", CultureInfo.InvariantCulture) + "." + raw.Length.ToString(CultureInfo.InvariantCulture) + ".";
            int first = ValueChars - head.Length - 4; // "1." and up to two digits for the count
            int count = text.Length <= first ? 1 : 1 + (text.Length - first + ValueChars - 1) / ValueChars;
            if (count > MaxValues) return null;
            var values = new List<string> { "1." + count.ToString(CultureInfo.InvariantCulture) + head + text.Substring(0, Math.Min(first, text.Length)) };
            for (int at = first; at < text.Length; at += ValueChars) values.Add(text.Substring(at, Math.Min(ValueChars, text.Length - at)));
            int bytes = 0;
            for (int i = 0; i < values.Count; i++) bytes += Key(i).Length + values[i].Length + 2;
            return bytes <= TotalBytes ? values : null;
        }

        internal static string Key(int index) { return Prefix + index.ToString(CultureInfo.InvariantCulture); }

        /// <summary>Reads a card from a server's values; false when there is none, a value is missing or old, or it is broken.</summary>
        internal static bool TryUnpack(IDictionary<string, string> rules, out ServerCard card)
        {
            card = null;
            string first;
            if (rules == null || !rules.TryGetValue(Key(0), out first) || string.IsNullOrEmpty(first)) return false;
            string[] head = first.Split(new[] { '.' }, 5);
            int count, length; uint check;
            if (head.Length != 5 || head[0] != "1"
                || !int.TryParse(head[1], NumberStyles.None, CultureInfo.InvariantCulture, out count) || count < 1 || count > MaxValues
                || !uint.TryParse(head[2], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out check)
                || !int.TryParse(head[3], NumberStyles.None, CultureInfo.InvariantCulture, out length) || length > MaxInflated) return false;
            var sb = new StringBuilder(head[4]);
            for (int i = 1; i < count; i++)
            {
                string part;
                if (!rules.TryGetValue(Key(i), out part) || part == null || part.Length > 127) return false;
                sb.Append(part);
            }
            sb.Replace('-', '+').Replace('_', '/');
            while (sb.Length % 4 != 0) sb.Append('=');
            byte[] packed, raw;
            try { packed = Convert.FromBase64String(sb.ToString()); }
            catch (FormatException) { return false; }
            return Check(packed) == check && Wire.TryInflate(packed, length, out raw) && ServerCardCodec.TryRead(raw, out card);
        }

        private static uint Check(byte[] data)
        {
            uint h = 2166136261;
            unchecked { foreach (byte b in data) h = (h ^ b) * 16777619; }
            return h;
        }
    }

    internal static class CardJudge
    {
        /// <summary>The join check of both sides, run on a card: the same rules and the same lines a refused player would get.</summary>
        internal static CardVerdict Judge(ServerCard card, JoinTerms localGame, SemVer localRuneskald, int localProtocol, IEnumerable<ModInfo> localMods, out List<CompatibilityProblem> problems)
        {
            problems = new List<CompatibilityProblem>();
            if (card == null) return CardVerdict.Unknown;
            var game = JoinOrder.GameProblem(card.Game, localGame);
            if (game != null) problems.Add(game);
            if (card.HandshakeProtocol != localProtocol) problems.Add(Compatibility.HandshakeMismatchProblem(card.Runeskald, localRuneskald));
            else if (card.Mods != null) problems.AddRange(Compatibility.Evaluate(card.Mods, localMods));
            if (problems.Count > 0) return CardVerdict.Problems;
            return card.Mods == null ? CardVerdict.Unknown : CardVerdict.Fits;
        }
    }

    /// <summary>The cards of servers visited before, newest first, at most <see cref="Max"/>.</summary>
    internal sealed class CardMemory
    {
        internal const int Max = 200;

        internal sealed class Entry { internal string Server; internal DateTime SavedUtc; internal byte[] Data; }
        internal readonly List<Entry> Entries = new List<Entry>();

        internal void Put(string server, DateTime utc, byte[] data)
        {
            Entries.RemoveAll(e => e.Server == server);
            Entries.Insert(0, new Entry { Server = server, SavedUtc = utc, Data = data });
            if (Entries.Count > Max) Entries.RemoveRange(Max, Entries.Count - Max);
        }

        internal bool Remove(string server) { return Entries.RemoveAll(e => e.Server == server) > 0; }
        internal Entry Find(string server) { return Entries.Find(e => e.Server == server); }

        /// <summary>One line per server: time, server, card. Lines that cannot be read are left out.</summary>
        internal string Write()
        {
            var sb = new StringBuilder();
            foreach (var e in Entries)
                sb.Append(e.SavedUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)).Append('\t').Append(e.Server).Append('\t').Append(Convert.ToBase64String(Wire.Deflate(e.Data))).Append('\t').Append(e.Data.Length.ToString(CultureInfo.InvariantCulture)).Append('\n');
            return sb.ToString();
        }

        internal static CardMemory Read(string text)
        {
            var m = new CardMemory();
            foreach (string line in (text ?? "").Split('\n'))
            {
                string[] p = line.TrimEnd('\r').Split('\t');
                DateTime utc; int length; byte[] data;
                if (p.Length != 4 || p[1].Length == 0 || m.Entries.Count >= Max || m.Find(p[1]) != null
                    || !DateTime.TryParseExact(p[0], "yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc)
                    || !int.TryParse(p[3], NumberStyles.None, CultureInfo.InvariantCulture, out length) || length > ServerCardCodec.MaxBytes) continue;
                try { if (!Wire.TryInflate(Convert.FromBase64String(p[2]), length, out data)) continue; }
                catch (FormatException) { continue; }
                m.Entries.Add(new Entry { Server = p[1], SavedUtc = utc, Data = data });
            }
            return m;
        }
    }
}
