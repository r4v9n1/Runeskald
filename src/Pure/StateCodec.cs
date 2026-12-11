using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Runeskald.Pure
{
    /// <summary>Hard limits of synced state (module Runeskald.State). Every one is checked before any memory is spent.</summary>
    public static class StateLimits
    {
        /// <summary>Longest store id, in characters. Ids use only A-Z, a-z, 0-9, '.', '_' and '-'.</summary>
        public const int MaxStoreIdChars = 128;
        /// <summary>Longest key, in UTF-8 bytes. A key is not empty and does not start with the reserved character U+0001.</summary>
        public const int MaxKeyBytes = 256;
        /// <summary>Largest value, in UTF-8 bytes.</summary>
        public const int MaxValueBytes = 64 * 1024;
        /// <summary>Most entries in one store.</summary>
        public const int MaxEntries = 16384;
        /// <summary>Largest store: the UTF-8 bytes of its keys and values plus <see cref="EntryOverheadBytes"/> per entry.</summary>
        public const int MaxStoreBytes = 4 * 1024 * 1024;
        /// <summary>
        /// Largest total of all stores of one server, counted like <see cref="MaxStoreBytes"/>. It stays well under the 24 MiB a
        /// client accepts from the server in one burst, so a joining client can take every store's full copy at once.
        /// </summary>
        public const int MaxTotalBytes = 16 * 1024 * 1024;
        /// <summary>Bytes counted for each entry on top of its key and value (what the entry costs on the wire).</summary>
        public const int EntryOverheadBytes = 8;
        /// <summary>Most stores in one game.</summary>
        public const int MaxStores = 1024;
        /// <summary>Longest refusal reason a player is shown, in characters.</summary>
        public const int MaxReasonChars = 256;
        /// <summary>Longest refusal reason on the wire, in UTF-8 bytes; a longer reason is cut at a character boundary.</summary>
        public const int MaxReasonBytes = 512;

        private static readonly UTF8Encoding Strict = new UTF8Encoding(false, true);

        /// <summary>Why <paramref name="id"/> cannot be used as a store id, or null when it can.</summary>
        public static string StoreIdProblem(string id)
        {
            if (string.IsNullOrEmpty(id)) return "the store id is empty";
            if (id.Length > MaxStoreIdChars) return "the store id is longer than " + MaxStoreIdChars + " characters";
            foreach (char c in id)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-';
                if (!ok) return "the store id '" + id + "' has a character other than A-Z, a-z, 0-9, '.', '_' and '-'";
            }
            return null;
        }

        /// <summary>Why <paramref name="key"/> cannot be used as a key, or null when it can.</summary>
        public static string KeyProblem(string key)
        {
            if (string.IsNullOrEmpty(key)) return "the key is empty";
            if (key[0] == '\u0001') return "keys starting with U+0001 are reserved";
            int bytes = TextBytes(key);
            if (bytes < 0) return "the key is not valid Unicode text";
            if (bytes > MaxKeyBytes) return "the key is " + bytes + " UTF-8 bytes, over " + MaxKeyBytes;
            return null;
        }

        /// <summary>UTF-8 byte count of <paramref name="text"/>, or -1 when it is not valid Unicode (a lone surrogate).</summary>
        internal static int TextBytes(string text)
        {
            if (text == null) return 0;
            try { return Strict.GetByteCount(text); }
            catch (ArgumentException) { return -1; }
        }

        /// <summary>Checks a value: Applied when it may be stored (null = remove), else TooLarge or Refused with a reason.</summary>
        internal static StateResult ValueCheck(string value, out string reason)
        {
            reason = "";
            if (value == null) return StateResult.Applied;
            if (value.Length > MaxValueBytes) { reason = "the value is over " + MaxValueBytes + " bytes"; return StateResult.TooLarge; }
            int bytes = TextBytes(value);
            if (bytes < 0) { reason = "the value is not valid Unicode text"; return StateResult.Refused; }
            if (bytes > MaxValueBytes) { reason = "the value is " + bytes + " UTF-8 bytes, over " + MaxValueBytes; return StateResult.TooLarge; }
            return StateResult.Applied;
        }

        /// <summary>
        /// A reason as it is sent: at most <see cref="MaxReasonChars"/> characters and <see cref="MaxReasonBytes"/> UTF-8 bytes,
        /// cut at a character boundary (never inside a surrogate pair); lone surrogates become U+FFFD.
        /// </summary>
        internal static string BoundReason(string reason)
        {
            if (string.IsNullOrEmpty(reason)) return "";
            var sb = new StringBuilder();
            int bytes = 0, chars = 0;
            for (int i = 0; i < reason.Length && chars < MaxReasonChars; i++)
            {
                char c = reason[i];
                string piece;
                if (char.IsHighSurrogate(c) && i + 1 < reason.Length && char.IsLowSurrogate(reason[i + 1])) { piece = reason.Substring(i, 2); i++; }
                else if (char.IsSurrogate(c)) piece = "�";
                else piece = c.ToString();
                int n = Strict.GetByteCount(piece);
                if (bytes + n > MaxReasonBytes || chars + piece.Length > MaxReasonChars) break;
                sb.Append(piece);
                bytes += n;
                chars += piece.Length;
            }
            return sb.ToString();
        }
    }

    /// <summary>The kinds of synced-state messages. 1-9 travel on the state channel, 10-19 on the request channel.</summary>
    internal enum StateMessageKind : byte
    {
        Snapshot = 1,
        Delta = 2,
        Subscribe = 10,
        SubscribeReply = 11,
        Change = 12,
        ChangeReply = 13,
        Resync = 14,
        ResyncReply = 15,
    }

    /// <summary>One key and its value (null = removed).</summary>
    internal sealed class StateEntry
    {
        public string Key;
        public string Value;
        public StateEntry(string key, string value) { Key = key; Value = value; }
    }

    internal abstract class StateMessage
    {
        public abstract StateMessageKind Kind { get; }
    }

    /// <summary>Every value of one store at one revision.</summary>
    internal sealed class StateSnapshot : StateMessage
    {
        public string StoreId;
        public int Schema;
        public long Revision;
        public List<StateEntry> Entries = new List<StateEntry>();
        public override StateMessageKind Kind { get { return StateMessageKind.Snapshot; } }
    }

    /// <summary>The final value of every key that changed between revisions From (exclusive) and To (inclusive).</summary>
    internal sealed class StateDelta : StateMessage
    {
        public string StoreId;
        public long From;
        public long To;
        public List<StateEntry> Entries = new List<StateEntry>();
        public override StateMessageKind Kind { get { return StateMessageKind.Delta; } }
    }

    /// <summary>Client to server: send me these stores (and their changes from now on).</summary>
    internal sealed class StateSubscribe : StateMessage
    {
        public int MaxCodec = StateCodec.Version;
        public List<string> StoreIds = new List<string>();
        public override StateMessageKind Kind { get { return StateMessageKind.Subscribe; } }
    }

    /// <summary>One store the server has, with the revision of the full copy it just sent.</summary>
    internal sealed class StateStoreInfo
    {
        public string StoreId;
        public int Schema;
        public long Revision;
        public StateStoreInfo(string id, int schema, long revision) { StoreId = id; Schema = schema; Revision = revision; }
    }

    internal sealed class StateSubscribeReply : StateMessage
    {
        public List<StateStoreInfo> Stores = new List<StateStoreInfo>();
        public override StateMessageKind Kind { get { return StateMessageKind.SubscribeReply; } }
    }

    internal sealed class StateChangeRequest : StateMessage
    {
        public string StoreId;
        public string Key;
        public string NewValue;
        public bool HasExpected;
        public string Expected;
        public override StateMessageKind Kind { get { return StateMessageKind.Change; } }
    }

    internal sealed class StateChangeReply : StateMessage
    {
        public StateResult Result;
        public string Reason = "";
        public long Revision;
        public override StateMessageKind Kind { get { return StateMessageKind.ChangeReply; } }
    }

    internal sealed class StateResync : StateMessage
    {
        public string StoreId;
        public override StateMessageKind Kind { get { return StateMessageKind.Resync; } }
    }

    internal sealed class StateResyncReply : StateMessage
    {
        public StateResult Result;
        public long Revision;
        public override StateMessageKind Kind { get { return StateMessageKind.ResyncReply; } }
    }

    /// <summary>
    /// Bounded reader and writer for synced-state messages. Little endian, UTF-8. Every message starts with its kind and
    /// the codec version. The reader checks every count and length against the limits before it reads the bytes, and
    /// refuses unknown kinds, other codec versions, trailing bytes, duplicate or reserved keys and invalid text.
    /// </summary>
    internal static class StateCodec
    {
        public const byte Version = 1;
        public const int MaxIdBytes = 512;
        /// <summary>Largest message on the state channel: a full store plus headers.</summary>
        public const int MaxStateMessageBytes = StateLimits.MaxStoreBytes + 64 * 1024;
        /// <summary>Largest message (request or reply) on the request channel.</summary>
        public const int MaxRequestMessageBytes = 192 * 1024;

        private static readonly UTF8Encoding Strict = new UTF8Encoding(false, true);

        public static byte[] Write(StateMessage m)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Strict))
            {
                w.Write((byte)m.Kind);
                w.Write(Version);
                switch (m.Kind)
                {
                    case StateMessageKind.Snapshot:
                    {
                        var s = (StateSnapshot)m;
                        WriteId(w, s.StoreId); w.Write(s.Schema); w.Write(s.Revision); w.Write(s.Entries.Count);
                        foreach (var e in s.Entries) { WriteKey(w, e.Key); WriteVal(w, e.Value ?? ""); }
                        break;
                    }
                    case StateMessageKind.Delta:
                    {
                        var d = (StateDelta)m;
                        WriteId(w, d.StoreId); w.Write(d.From); w.Write(d.To); w.Write(d.Entries.Count);
                        foreach (var e in d.Entries) { WriteKey(w, e.Key); WriteOptVal(w, e.Value); }
                        break;
                    }
                    case StateMessageKind.Subscribe:
                    {
                        var s = (StateSubscribe)m;
                        w.Write((byte)s.MaxCodec); w.Write(s.StoreIds.Count);
                        foreach (var id in s.StoreIds) WriteId(w, id);
                        break;
                    }
                    case StateMessageKind.SubscribeReply:
                    {
                        var r = (StateSubscribeReply)m;
                        w.Write(r.Stores.Count);
                        foreach (var i in r.Stores) { WriteId(w, i.StoreId); w.Write(i.Schema); w.Write(i.Revision); }
                        break;
                    }
                    case StateMessageKind.Change:
                    {
                        var c = (StateChangeRequest)m;
                        WriteId(w, c.StoreId); WriteKey(w, c.Key); WriteOptVal(w, c.NewValue);
                        w.Write((byte)(c.HasExpected ? 1 : 0));
                        if (c.HasExpected) WriteOptVal(w, c.Expected);
                        break;
                    }
                    case StateMessageKind.ChangeReply:
                    {
                        var r = (StateChangeReply)m;
                        w.Write((int)r.Result); WriteReason(w, r.Reason); w.Write(r.Revision);
                        break;
                    }
                    case StateMessageKind.Resync:
                        WriteId(w, ((StateResync)m).StoreId);
                        break;
                    case StateMessageKind.ResyncReply:
                    {
                        var r = (StateResyncReply)m;
                        w.Write((int)r.Result); w.Write(r.Revision);
                        break;
                    }
                    default: throw new ArgumentException("unknown message kind " + m.Kind);
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        /// <summary>The encoded size of a delta, computed without encoding it (to decide whether it fits a message).</summary>
        public static long DeltaSize(StateDelta d)
        {
            long n = 2 + 2 + Encoding.UTF8.GetByteCount(d.StoreId ?? "") + 8 + 8 + 4;
            foreach (var e in d.Entries)
            {
                n += 2 + Encoding.UTF8.GetByteCount(e.Key) + 1;
                if (e.Value != null) n += 4 + Encoding.UTF8.GetByteCount(e.Value);
            }
            return n;
        }

        public static bool TryRead(byte[] data, out StateMessage message, out string error)
        {
            message = null; error = null;
            if (data == null || data.Length < 2) { error = "message is truncated"; return false; }
            try
            {
                using (var r = new BinaryReader(new MemoryStream(data, false), Strict))
                {
                    byte kind = r.ReadByte();
                    byte codec = r.ReadByte();
                    if (codec != Version) { error = "codec version " + codec + " is not " + Version; return false; }
                    StateMessage m;
                    switch ((StateMessageKind)kind)
                    {
                        case StateMessageKind.Snapshot: m = ReadSnapshot(r); break;
                        case StateMessageKind.Delta: m = ReadDelta(r); break;
                        case StateMessageKind.Subscribe:
                        {
                            var s = new StateSubscribe { MaxCodec = r.ReadByte() };
                            if (s.MaxCodec < 1) throw new InvalidDataException("codec version 0");
                            int n = Count(r, 0, StateLimits.MaxStores, 3);
                            var seen = new HashSet<string>(StringComparer.Ordinal);
                            for (int i = 0; i < n; i++)
                            {
                                string id = ReadId(r);
                                if (!seen.Add(id)) throw new InvalidDataException("store " + id + " listed twice");
                                s.StoreIds.Add(id);
                            }
                            m = s;
                            break;
                        }
                        case StateMessageKind.SubscribeReply:
                        {
                            var s = new StateSubscribeReply();
                            int n = Count(r, 0, StateLimits.MaxStores, 15);
                            var seen = new HashSet<string>(StringComparer.Ordinal);
                            for (int i = 0; i < n; i++)
                            {
                                string id = ReadId(r);
                                int schema = r.ReadInt32();
                                long rev = r.ReadInt64();
                                if (rev < 0) throw new InvalidDataException("negative revision");
                                if (!seen.Add(id)) throw new InvalidDataException("store " + id + " listed twice");
                                s.Stores.Add(new StateStoreInfo(id, schema, rev));
                            }
                            m = s;
                            break;
                        }
                        case StateMessageKind.Change:
                        {
                            var c = new StateChangeRequest { StoreId = ReadId(r), Key = ReadKey(r), NewValue = ReadOptVal(r) };
                            byte has = r.ReadByte();
                            if (has > 1) throw new InvalidDataException("bad expected flag");
                            c.HasExpected = has == 1;
                            if (c.HasExpected) c.Expected = ReadOptVal(r);
                            m = c;
                            break;
                        }
                        case StateMessageKind.ChangeReply:
                        {
                            var c = new StateChangeReply { Result = ReadResult(r), Reason = ReadReason(r), Revision = r.ReadInt64() };
                            if (c.Revision < 0) throw new InvalidDataException("negative revision");
                            m = c;
                            break;
                        }
                        case StateMessageKind.Resync: m = new StateResync { StoreId = ReadId(r) }; break;
                        case StateMessageKind.ResyncReply:
                        {
                            var c = new StateResyncReply { Result = ReadResult(r), Revision = r.ReadInt64() };
                            if (c.Revision < 0) throw new InvalidDataException("negative revision");
                            m = c;
                            break;
                        }
                        default: error = "unknown message kind " + kind; return false;
                    }
                    if (r.BaseStream.Position != r.BaseStream.Length) { error = "trailing bytes"; return false; }
                    message = m;
                    return true;
                }
            }
            catch (EndOfStreamException) { error = "message is truncated"; return false; }
            catch (IOException e) { error = e.Message; return false; }
            catch (InvalidDataException e) { error = e.Message; return false; }
            catch (ArgumentException e) { error = e.Message; return false; } // also DecoderFallbackException: invalid UTF-8
        }

        private static StateSnapshot ReadSnapshot(BinaryReader r)
        {
            var s = new StateSnapshot { StoreId = ReadId(r), Schema = r.ReadInt32(), Revision = r.ReadInt64() };
            if (s.Revision < 0) throw new InvalidDataException("negative revision");
            int n = Count(r, 0, StateLimits.MaxEntries, 7);
            string last = null;
            for (int i = 0; i < n; i++)
            {
                string key = ReadKey(r);
                if (last != null && string.CompareOrdinal(last, key) >= 0) throw new InvalidDataException("keys not sorted or listed twice");
                s.Entries.Add(new StateEntry(key, ReadVal(r)));
                last = key;
            }
            return s;
        }

        private static StateDelta ReadDelta(BinaryReader r)
        {
            var d = new StateDelta { StoreId = ReadId(r), From = r.ReadInt64(), To = r.ReadInt64() };
            if (d.From < 0 || d.To <= d.From) throw new InvalidDataException("revisions " + d.From + ".." + d.To + " out of order");
            int n = Count(r, 1, StateLimits.MaxEntries, 4);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < n; i++)
            {
                string key = ReadKey(r);
                if (!seen.Add(key)) throw new InvalidDataException("key listed twice");
                d.Entries.Add(new StateEntry(key, ReadOptVal(r)));
            }
            return d;
        }

        /// <summary>Reads a count and checks it against the range and against the bytes left (each item needs at least minItemBytes).</summary>
        private static int Count(BinaryReader r, int min, int max, int minItemBytes)
        {
            int n = r.ReadInt32();
            if (n < min || n > max) throw new InvalidDataException("count " + n + " out of range " + min + ".." + max);
            if ((long)n * minItemBytes > Left(r)) throw new EndOfStreamException();
            return n;
        }

        private static long Left(BinaryReader r) { return r.BaseStream.Length - r.BaseStream.Position; }

        private static byte[] Bytes(BinaryReader r, int len)
        {
            if (len > Left(r)) throw new EndOfStreamException();
            byte[] b = r.ReadBytes(len);
            if (b.Length != len) throw new EndOfStreamException();
            return b;
        }

        private static StateResult ReadResult(BinaryReader r)
        {
            int v = r.ReadInt32();
            if (!Enum.IsDefined(typeof(StateResult), v)) throw new InvalidDataException("unknown result " + v);
            return (StateResult)v;
        }

        private static void WriteId(BinaryWriter w, string id)
        {
            byte[] b = Strict.GetBytes(id ?? "");
            if (b.Length > MaxIdBytes) throw new ArgumentException("store id longer than " + MaxIdBytes + " bytes");
            w.Write((ushort)b.Length); w.Write(b);
        }

        private static string ReadId(BinaryReader r)
        {
            int len = r.ReadUInt16();
            if (len > MaxIdBytes) throw new InvalidDataException("store id longer than " + MaxIdBytes + " bytes");
            string id = Strict.GetString(Bytes(r, len));
            string problem = StateLimits.StoreIdProblem(id);
            if (problem != null) throw new InvalidDataException(problem);
            return id;
        }

        private static void WriteKey(BinaryWriter w, string key)
        {
            byte[] b = Strict.GetBytes(key ?? "");
            if (b.Length > StateLimits.MaxKeyBytes) throw new ArgumentException("key longer than " + StateLimits.MaxKeyBytes + " bytes");
            w.Write((ushort)b.Length); w.Write(b);
        }

        private static string ReadKey(BinaryReader r)
        {
            int len = r.ReadUInt16();
            if (len > StateLimits.MaxKeyBytes) throw new InvalidDataException("key longer than " + StateLimits.MaxKeyBytes + " bytes");
            string key = Strict.GetString(Bytes(r, len));
            string problem = StateLimits.KeyProblem(key);
            if (problem != null) throw new InvalidDataException(problem);
            return key;
        }

        private static void WriteVal(BinaryWriter w, string value)
        {
            byte[] b = Strict.GetBytes(value);
            if (b.Length > StateLimits.MaxValueBytes) throw new ArgumentException("value longer than " + StateLimits.MaxValueBytes + " bytes");
            w.Write(b.Length); w.Write(b);
        }

        private static string ReadVal(BinaryReader r)
        {
            int len = r.ReadInt32();
            if (len < 0 || len > StateLimits.MaxValueBytes) throw new InvalidDataException("value length " + len + " out of range");
            return Strict.GetString(Bytes(r, len));
        }

        private static void WriteOptVal(BinaryWriter w, string value)
        {
            w.Write((byte)(value != null ? 1 : 0));
            if (value != null) WriteVal(w, value);
        }

        private static string ReadOptVal(BinaryReader r)
        {
            byte present = r.ReadByte();
            if (present > 1) throw new InvalidDataException("bad value flag");
            return present == 1 ? ReadVal(r) : null;
        }

        private static void WriteReason(BinaryWriter w, string reason)
        {
            byte[] b = Strict.GetBytes(StateLimits.BoundReason(reason));
            w.Write((ushort)b.Length); w.Write(b);
        }

        private static string ReadReason(BinaryReader r)
        {
            int len = r.ReadUInt16();
            if (len > StateLimits.MaxReasonBytes) throw new InvalidDataException("reason longer than " + StateLimits.MaxReasonBytes + " bytes");
            return Strict.GetString(Bytes(r, len));
        }
    }
}
