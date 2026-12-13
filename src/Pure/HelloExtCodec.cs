using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Runeskald.Pure
{
    /// <summary>Kind of a content report message.</summary>
    public enum HelloExtKind : byte
    {
        /// <summary>Server to client: "send me your report" (no records, so nothing leaks before the password).</summary>
        Offer = 0,
        /// <summary>A report: content fingerprints, package ids, and (server only) content names and the content policy.</summary>
        Announce = 1,
    }

    /// <summary>
    /// The content report that travels next to the hello (channel "runeskald/hello-ext") from Runeskald 1.1.0 on. The hello
    /// itself is unchanged, so 1.0.x peers keep working. Each part is optional: null means not sent.
    /// </summary>
    public sealed class HelloExt
    {
        /// <summary>The first Runeskald version that sends content reports.</summary>
        public static readonly SemVer SinceVersion = new SemVer(1, 1, 0);

        /// <summary>Offer or Announce.</summary>
        public HelloExtKind Kind;
        /// <summary>Content fingerprints by owner (record 1).</summary>
        public ContentHashes Content;
        /// <summary>Mod GUID to package id (record 2).</summary>
        public Dictionary<string, string> PackageIds;
        /// <summary>Content names of the owners that differ (record 3, server to client only).</summary>
        public List<ContentEntry> ContentNames;
        /// <summary>True when <see cref="ContentNames"/> was cut to fit the message.</summary>
        public bool ContentNamesTruncated;
        /// <summary>The server's content policy (record 4).</summary>
        public ContentMismatchPolicy? Policy;
        /// <summary>The client's game version (record 5, client to server only, from Runeskald 1.3.0; older readers skip it).</summary>
        internal JoinTerms Terms;
    }

    /// <summary>Bounded reader and writer for <see cref="HelloExt"/>. Unknown records are skipped; anything broken is refused.</summary>
    public static class HelloExtCodec
    {
        /// <summary>Most owners in a fingerprint record.</summary>
        public const int MaxOwners = 1024;
        /// <summary>Most content names in a names record.</summary>
        public const int MaxContentNames = 8192;
        private const int MaxRecords = 16;
        private const byte Version = 1;
        private const ushort TagHashes = 1, TagPackageIds = 2, TagNames = 3, TagPolicy = 4, TagTerms = 5;
        private const int MaxGameVersionBytes = 64;
        private const int RecordHeader = 6;          // ushort tag + int32 length
        private const int NamesHeader = RecordHeader + 1 + 4;

        /// <summary>Writes a report with no size limit. Throws ArgumentException when it cannot be written (too many owners or ids).</summary>
        public static byte[] Write(HelloExt ext)
        {
            byte[] data; string error;
            if (!TryWrite(ext, int.MaxValue, out data, out error)) throw new ArgumentException(error);
            return data;
        }

        /// <summary>
        /// Writes a report of at most <paramref name="maxBytes"/>. Content names are cut first (flagged truncated, or left out when
        /// not even their header fits); when the rest still does not fit, nothing is written and <paramref name="error"/> says why.
        /// Never throws.
        /// </summary>
        internal static bool TryWrite(HelloExt ext, int maxBytes, out byte[] data, out string error)
        {
            data = null; error = null;
            try
            {
                if (ext == null) { error = "no report"; return false; }
                var records = new List<KeyValuePair<ushort, byte[]>>();
                if (ext.Content != null && ext.Content.Owners != null)
                {
                    if (ext.Content.Owners.Count > MaxOwners) { error = ext.Content.Owners.Count + " content owners, over " + MaxOwners; return false; }
                    var owners = new List<string>(ext.Content.Owners.Keys);
                    owners.Sort(StringComparer.Ordinal);
                    records.Add(new KeyValuePair<ushort, byte[]>(TagHashes, Build(w =>
                    {
                        w.Write((ushort)owners.Count);
                        foreach (var o in owners)
                        {
                            var h = ext.Content.Owners[o];
                            HelloCodec.WriteString(w, o); // an owner over 512 bytes throws: caught below, nothing written
                            w.Write(h.Count);
                            w.Write(h.Hash);
                        }
                    })));
                }
                if (ext.PackageIds != null)
                {
                    var ids = new List<KeyValuePair<string, string>>();
                    foreach (var kv in ext.PackageIds)
                        if (!string.IsNullOrEmpty(kv.Key) && Encoding.UTF8.GetByteCount(kv.Key) <= HelloCodec.MaxStringBytes && PackageIds.IsValid(kv.Value)) ids.Add(kv);
                    if (ids.Count > HelloCodec.MaxMods) { error = ids.Count + " package ids, over " + HelloCodec.MaxMods; return false; }
                    ids.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
                    records.Add(new KeyValuePair<ushort, byte[]>(TagPackageIds, Build(w =>
                    {
                        w.Write((ushort)ids.Count);
                        foreach (var kv in ids) { HelloCodec.WriteString(w, kv.Key); HelloCodec.WriteString(w, kv.Value); }
                    })));
                }
                if (ext.Policy.HasValue)
                {
                    byte p = (byte)ext.Policy.Value;
                    records.Add(new KeyValuePair<ushort, byte[]>(TagPolicy, new[] { p }));
                }
                if (ext.Terms != null)
                    records.Add(new KeyValuePair<ushort, byte[]>(TagTerms, Build(w =>
                    {
                        HelloCodec.WriteString(w, Utf8.Cut(ext.Terms.GameVersion, MaxGameVersionBytes));
                        w.Write(ext.Terms.NetworkVersion);
                    })));

                int fixedSize = 4 + 2;
                foreach (var r in records) fixedSize += RecordHeader + r.Value.Length;
                if (fixedSize > maxBytes) { error = "content report is " + fixedSize + " bytes without content names, over " + maxBytes; return false; }

                if (ext.ContentNames != null && (long)fixedSize + NamesHeader <= maxBytes)
                {
                    long room = (long)maxBytes - fixedSize - NamesHeader;
                    bool truncated = ext.ContentNamesTruncated;
                    var kept = new List<byte[]>();
                    foreach (var e in ext.ContentNames)
                    {
                        if (kept.Count >= MaxContentNames) { truncated = true; break; }
                        if (e.Owner == null || e.Name == null || (byte)e.Kind > (byte)ContentKind.Skill
                            || Encoding.UTF8.GetByteCount(e.Owner) > HelloCodec.MaxStringBytes || Encoding.UTF8.GetByteCount(e.Name) > HelloCodec.MaxStringBytes)
                        { truncated = true; continue; }
                        byte[] one = Build(w => { HelloCodec.WriteString(w, e.Owner); w.Write((byte)e.Kind); HelloCodec.WriteString(w, e.Name); });
                        if (one.Length > room) { truncated = true; break; }
                        room -= one.Length;
                        kept.Add(one);
                    }
                    records.Add(new KeyValuePair<ushort, byte[]>(TagNames, Build(w =>
                    {
                        w.Write((byte)(truncated ? 1 : 0));
                        w.Write(kept.Count);
                        foreach (var one in kept) w.Write(one);
                    })));
                }

                data = Build(w =>
                {
                    w.Write((byte)'R'); w.Write((byte)'X'); w.Write(Version); w.Write((byte)ext.Kind);
                    w.Write((ushort)records.Count);
                    foreach (var r in records) { w.Write(r.Key); w.Write(r.Value.Length); w.Write(r.Value); }
                });
                if (data.Length > maxBytes) { data = null; error = "content report over " + maxBytes + " bytes"; return false; }
                return true;
            }
            catch (Exception e) { data = null; error = "content report not written: " + e.Message; return false; }
        }

        /// <summary>Reads a report. Refuses bad magic or version, counts over the limits, duplicate records, invalid ids and trailing bytes.</summary>
        public static bool TryRead(byte[] data, out HelloExt ext, out string error)
        {
            ext = null; error = null;
            if (data == null || data.Length == 0) { error = "empty report"; return false; }
            try
            {
                using (var r = new BinaryReader(new MemoryStream(data, false), Encoding.UTF8))
                {
                    if (r.ReadByte() != 'R' || r.ReadByte() != 'X') { error = "bad magic"; return false; }
                    byte version = r.ReadByte();
                    if (version != Version) { error = "unknown report version " + version; return false; }
                    byte kind = r.ReadByte();
                    if (kind > (byte)HelloExtKind.Announce) { error = "unknown report kind " + kind; return false; }
                    var e = new HelloExt { Kind = (HelloExtKind)kind };
                    int count = r.ReadUInt16();
                    if (count > MaxRecords) { error = count + " records, over " + MaxRecords; return false; }
                    var seen = new HashSet<ushort>();
                    for (int i = 0; i < count; i++)
                    {
                        ushort tag = r.ReadUInt16();
                        int length = r.ReadInt32();
                        long remaining = r.BaseStream.Length - r.BaseStream.Position;
                        if (length < 0 || length > remaining) { error = "record " + tag + " length " + length + " past the end"; return false; }
                        byte[] payload = r.ReadBytes(length);
                        if (tag < TagHashes || tag > TagTerms) continue; // a newer record: skipped
                        if (!seen.Add(tag)) { error = "duplicate record " + tag; return false; }
                        if (!ReadRecord(tag, payload, e, out error)) return false;
                    }
                    if (r.BaseStream.Position != r.BaseStream.Length) { error = "trailing bytes"; return false; }
                    ext = e;
                    return true;
                }
            }
            catch (EndOfStreamException) { error = "report is truncated"; return false; }
            catch (IOException ex) { error = ex.Message; return false; }
            catch (ArgumentException ex) { error = ex.Message; return false; }
        }

        private static bool ReadRecord(ushort tag, byte[] payload, HelloExt e, out string error)
        {
            error = null;
            using (var r = new BinaryReader(new MemoryStream(payload, false), Encoding.UTF8))
            {
                switch (tag)
                {
                    case TagHashes:
                    {
                        int n = r.ReadUInt16();
                        if (n > MaxOwners) { error = n + " content owners, over " + MaxOwners; return false; }
                        var h = new ContentHashes();
                        for (int i = 0; i < n; i++)
                        {
                            string owner = HelloCodec.ReadString(r);
                            int c = r.ReadInt32();
                            ulong hash = r.ReadUInt64();
                            if (string.IsNullOrEmpty(owner) || c < 0) { error = "bad content owner"; return false; }
                            if (h.Owners.ContainsKey(owner)) { error = "duplicate content owner"; return false; }
                            h.Owners[owner] = new OwnerHash { Count = c, Hash = hash };
                        }
                        e.Content = h;
                        break;
                    }
                    case TagPackageIds:
                    {
                        int n = r.ReadUInt16();
                        if (n > HelloCodec.MaxMods) { error = n + " package ids, over " + HelloCodec.MaxMods; return false; }
                        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
                        for (int i = 0; i < n; i++)
                        {
                            string guid = HelloCodec.ReadString(r);
                            string id = HelloCodec.ReadString(r);
                            if (string.IsNullOrEmpty(guid) || !PackageIds.IsValid(id)) { error = "invalid package id"; return false; }
                            ids[guid] = id;
                        }
                        e.PackageIds = ids;
                        break;
                    }
                    case TagNames:
                    {
                        byte truncated = r.ReadByte();
                        if (truncated > 1) { error = "bad truncated flag"; return false; }
                        int n = r.ReadInt32();
                        if (n < 0 || n > MaxContentNames) { error = n + " content names, over " + MaxContentNames; return false; }
                        var names = new List<ContentEntry>(Math.Min(n, 1024));
                        for (int i = 0; i < n; i++)
                        {
                            string owner = HelloCodec.ReadString(r);
                            byte kind = r.ReadByte();
                            if (kind > (byte)ContentKind.Skill) { error = "unknown content kind " + kind; return false; }
                            string name = HelloCodec.ReadString(r);
                            names.Add(new ContentEntry(owner, (ContentKind)kind, name));
                        }
                        e.ContentNames = names;
                        e.ContentNamesTruncated = truncated == 1;
                        break;
                    }
                    case TagPolicy:
                    {
                        byte p = r.ReadByte();
                        if (p > (byte)ContentMismatchPolicy.Refuse) { error = "unknown content policy " + p; return false; }
                        e.Policy = (ContentMismatchPolicy)p;
                        break;
                    }
                    case TagTerms:
                    {
                        string game = HelloCodec.ReadString(r);
                        if (Encoding.UTF8.GetByteCount(game) > MaxGameVersionBytes) { error = "game version over " + MaxGameVersionBytes + " bytes"; return false; }
                        e.Terms = new JoinTerms { GameVersion = game, NetworkVersion = r.ReadUInt32() };
                        break;
                    }
                }
                if (r.BaseStream.Position != r.BaseStream.Length) { error = "record " + tag + " has trailing bytes"; return false; }
            }
            return true;
        }

        internal static byte[] Build(Action<BinaryWriter> write)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                write(w);
                w.Flush();
                return ms.ToArray();
            }
        }
    }

    /// <summary>The structured refusal a 1.1+ server appends after the reject text (1.0.x clients never read it).</summary>
    public sealed class RejectBlock
    {
        /// <summary>The refusal reasons.</summary>
        public List<CompatibilityProblem> Problems = new List<CompatibilityProblem>();
        /// <summary>True when trailing problems were left out to fit the message.</summary>
        public bool ProblemsTruncated;
        /// <summary>The server's report (package ids, fingerprints, names of differing content), or null.</summary>
        public HelloExt Ext;
    }

    /// <summary>Bounded reader and writer for <see cref="RejectBlock"/>.</summary>
    public static class RejectCodec
    {
        /// <summary>Most problems in a block.</summary>
        public const int MaxProblems = 128;
        private const byte Version = 1;
        private const int FixedBytes = 4 + 2 + 4; // magic, version, flags; count; ext length
        /// <summary>Room kept free in the reject message beyond the counted bytes.</summary>
        internal const int Margin = 16;

        /// <summary>
        /// The block budget for one reject message on a channel of <paramref name="channelMax"/> bytes: the text's UTF-8 bytes, its
        /// length prefix (up to 5 bytes) and the block's 4-byte length are taken off first.
        /// </summary>
        internal static int BudgetFor(string text, int channelMax)
        {
            return channelMax - Encoding.UTF8.GetByteCount(text ?? "") - 5 - 4 - Margin;
        }

        /// <summary>
        /// Writes a block of at most <paramref name="maxBytes"/>: content names are dropped first, then trailing problems
        /// (flagged), then the report. Returns null only when not even an empty block fits. Never throws.
        /// </summary>
        public static byte[] Write(RejectBlock block, int maxBytes)
        {
            try
            {
                if (block == null || maxBytes < FixedBytes) return null;
                var problems = new List<byte[]>();
                bool truncated = block.ProblemsTruncated;
                if (block.Problems != null)
                {
                    foreach (var p in block.Problems)
                    {
                        if (p == null) continue;
                        if (problems.Count >= MaxProblems) { truncated = true; break; }
                        problems.Add(WriteProblem(p));
                    }
                }
                var prefix = new long[problems.Count + 1];
                for (int i = 0; i < problems.Count; i++) prefix[i + 1] = prefix[i] + problems[i].Length;

                byte[] ext = null;
                int keep = problems.Count;
                if (block.Ext != null)
                {
                    string error;
                    byte[] full;
                    byte[] cut;
                    long room = maxBytes - FixedBytes - prefix[keep];
                    if (HelloExtCodec.TryWrite(block.Ext, int.MaxValue, out full, out error) && full.Length <= room) ext = full;
                    else if (room > 0 && HelloExtCodec.TryWrite(block.Ext, (int)room, out cut, out error)) ext = cut; // every problem kept, names cut
                    else
                    {
                        // Problems must be trimmed: content names go first and entirely (the names record emptied and flagged).
                        var smallest = new HelloExt { Kind = block.Ext.Kind, Content = block.Ext.Content, PackageIds = block.Ext.PackageIds, Policy = block.Ext.Policy,
                            ContentNames = block.Ext.ContentNames != null ? new List<ContentEntry>() : null, ContentNamesTruncated = block.Ext.ContentNames != null };
                        byte[] min;
                        if (HelloExtCodec.TryWrite(smallest, int.MaxValue, out min, out error))
                        {
                            int k = keep;
                            while (k > 0 && FixedBytes + prefix[k] + min.Length > maxBytes) k--;
                            if (FixedBytes + prefix[k] + min.Length <= maxBytes) { ext = min; keep = k; }
                        }
                    }
                }
                if (ext == null) while (keep > 0 && FixedBytes + prefix[keep] > maxBytes) keep--;
                if (keep < problems.Count) truncated = true;

                return HelloExtCodec.Build(w =>
                {
                    w.Write((byte)'R'); w.Write((byte)'J'); w.Write(Version);
                    w.Write((byte)(truncated ? 1 : 0));
                    w.Write((ushort)keep);
                    for (int i = 0; i < keep; i++) w.Write(problems[i]);
                    if (ext == null) w.Write(0);
                    else { w.Write(ext.Length); w.Write(ext); }
                });
            }
            catch (Exception) { return null; }
        }

        private static byte[] WriteProblem(CompatibilityProblem p)
        {
            return HelloExtCodec.Build(w =>
            {
                HelloCodec.WriteString(w, Utf8.Cut(p.Guid, HelloCodec.MaxStringBytes));
                HelloCodec.WriteString(w, Utf8.Cut(p.ModName, HelloCodec.MaxStringBytes));
                w.Write((byte)((int)p.Action <= (int)ProblemAction.GameVersion && (int)p.Action >= 0 ? (int)p.Action : 0));
                w.Write((byte)((p.Needed.HasValue ? 1 : 0) | (p.Installed.HasValue ? 2 : 0)));
                if (p.Needed.HasValue) WriteVersion(w, p.Needed.Value);
                if (p.Installed.HasValue) WriteVersion(w, p.Installed.Value);
                HelloCodec.WriteString(w, PackageIds.IsValid(p.PackageId) ? p.PackageId : "");
                HelloCodec.WriteString(w, Utf8.Cut(p.Message, HelloCodec.MaxStringBytes));
            });
        }

        /// <summary>Reads a block. Refuses bad magic or version, counts over the limits, invalid ids and trailing bytes.</summary>
        public static bool TryRead(byte[] data, out RejectBlock block, out string error)
        {
            block = null; error = null;
            if (data == null || data.Length == 0) { error = "empty block"; return false; }
            try
            {
                using (var r = new BinaryReader(new MemoryStream(data, false), Encoding.UTF8))
                {
                    if (r.ReadByte() != 'R' || r.ReadByte() != 'J') { error = "bad magic"; return false; }
                    byte version = r.ReadByte();
                    if (version != Version) { error = "unknown block version " + version; return false; }
                    byte flags = r.ReadByte();
                    int n = r.ReadUInt16();
                    if (n > MaxProblems) { error = n + " problems, over " + MaxProblems; return false; }
                    var b = new RejectBlock { ProblemsTruncated = (flags & 1) != 0 };
                    for (int i = 0; i < n; i++)
                    {
                        string guid = HelloCodec.ReadString(r);
                        string modName = HelloCodec.ReadString(r);
                        byte action = r.ReadByte();
                        if (action > (byte)ProblemAction.GameVersion) { error = "unknown action " + action; return false; }
                        byte has = r.ReadByte();
                        if (has > 3) { error = "bad version flags"; return false; }
                        SemVer? needed = null, installed = null;
                        if ((has & 1) != 0) needed = ReadVersion(r);
                        if ((has & 2) != 0) installed = ReadVersion(r);
                        string id = HelloCodec.ReadString(r);
                        if (id.Length > 0 && !PackageIds.IsValid(id)) { error = "invalid package id"; return false; }
                        string message = HelloCodec.ReadString(r);
                        b.Problems.Add(new CompatibilityProblem(guid, message, (ProblemAction)action, modName, needed, installed) { PackageId = id.Length > 0 ? id : null });
                    }
                    int extLength = r.ReadInt32();
                    long remaining = r.BaseStream.Length - r.BaseStream.Position;
                    if (extLength < 0 || extLength > remaining) { error = "report length " + extLength + " past the end"; return false; }
                    if (extLength > 0)
                    {
                        HelloExt ext;
                        if (!HelloExtCodec.TryRead(r.ReadBytes(extLength), out ext, out error)) { error = "report: " + error; return false; }
                        b.Ext = ext;
                    }
                    if (r.BaseStream.Position != r.BaseStream.Length) { error = "trailing bytes"; return false; }
                    block = b;
                    return true;
                }
            }
            catch (EndOfStreamException) { error = "block is truncated"; return false; }
            catch (IOException e) { error = e.Message; return false; }
            catch (ArgumentException e) { error = e.Message; return false; }
        }

        private static void WriteVersion(BinaryWriter w, SemVer v) { w.Write(v.Major); w.Write(v.Minor); w.Write(v.Patch); }
        private static SemVer ReadVersion(BinaryReader r) { return new SemVer(r.ReadInt32(), r.ReadInt32(), r.ReadInt32()); }
    }

    /// <summary>UTF-8 helpers.</summary>
    internal static class Utf8
    {
        /// <summary>The longest start of <paramref name="s"/> that is at most <paramref name="maxBytes"/> UTF-8 bytes, cut between characters (never inside a surrogate pair).</summary>
        internal static string Cut(string s, int maxBytes)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (maxBytes <= 0) return "";
            if (Encoding.UTF8.GetByteCount(s) <= maxBytes) return s;
            int bytes = 0, i = 0;
            while (i < s.Length)
            {
                int step = char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? 2 : 1;
                int size = Encoding.UTF8.GetByteCount(s.ToCharArray(i, step));
                if (bytes + size > maxBytes) break;
                bytes += size;
                i += step;
            }
            return s.Substring(0, i);
        }
    }
}
