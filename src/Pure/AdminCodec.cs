using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Runeskald.Pure
{
    /// <summary>The server's answer to one config edit (and the answers Runeskald gives at once without asking).</summary>
    public enum ConfigEditResult
    {
        /// <summary>The server set the value; it saved its file and sends the new value to every client.</summary>
        Applied = 0,
        /// <summary>The value already was the server's value; nothing changed.</summary>
        Unchanged = 1,
        /// <summary>The server does not sync a config with that id.</summary>
        UnknownMod = 2,
        /// <summary>The server's config has no synced entry with that section and key.</summary>
        UnknownEntry = 3,
        /// <summary>The entry is ServerOnly: only the server's own config file changes it.</summary>
        ServerOnly = 4,
        /// <summary>The text is not a value of the entry's type.</summary>
        BadValue = 5,
        /// <summary>The value is outside the entry's allowed values.</summary>
        OutOfRange = 6,
        /// <summary>This player is not on the server's admin list (answered at once, nothing sent).</summary>
        NotAdmin = 7,
        /// <summary>The server did not answer in time.</summary>
        NoAnswer = 8,
        /// <summary>Not in a game, or not connected to a server with Runeskald (answered at once, nothing sent).</summary>
        NotConnected = 9,
        /// <summary>The session ended before the answer came.</summary>
        Ended = 10,
        /// <summary>The server's Runeskald is older than 1.1.0 and cannot answer edits (answered at once, nothing sent).</summary>
        ServerTooOld = 11,
    }

    /// <summary>What kind of editor a config value needs.</summary>
    public enum ConfigValueKind
    {
        /// <summary>Free text.</summary>
        Text = 0,
        /// <summary>true or false.</summary>
        Bool = 1,
        /// <summary>A whole number.</summary>
        Integer = 2,
        /// <summary>A number with decimals.</summary>
        Decimal = 3,
        /// <summary>One of a fixed list of options (an enum or a list of acceptable values).</summary>
        Choice = 4,
        /// <summary>Any other type BepInEx can store, edited as text.</summary>
        Other = 5,
    }

    /// <summary>One game in the server overview: the server process itself, or one connected player.</summary>
    public sealed class PeerSummary
    {
        /// <summary>0 for the server process; otherwise the order in which the player connected (1, 2, ...).</summary>
        public int Number;
        /// <summary>The player's character name ("server" for a dedicated server).</summary>
        public string PlayerName = "";
        /// <summary>True for the row of the server process itself.</summary>
        public bool IsServerProcess;
        /// <summary>True when this row is the server's own player (single player or the host).</summary>
        public bool IsLocalPlayerOfServer;
        /// <summary>True when the player is on the server's admin list (always true for the server's own player).</summary>
        public bool IsAdmin;
        /// <summary>True when the game announced its mods through Runeskald.</summary>
        public bool HasRuneskald;
        /// <summary>The game's Runeskald version, when known.</summary>
        public SemVer? RuneskaldVersion;
        /// <summary>Round trip time to the server in milliseconds; -1 when unknown.</summary>
        public int PingMs = -1;
        /// <summary>False when the server left this game's mod list out because the answer would have been too large.</summary>
        public bool ModsShown = true;
        /// <summary>The mods the game announced.</summary>
        public List<ModInfo> Mods = new List<ModInfo>();
    }

    /// <summary>The server's answer to an overview request: its own versions and every connected player with its mods.</summary>
    public sealed class ServerOverview
    {
        /// <summary>The server's Runeskald version.</summary>
        public SemVer Runeskald;
        /// <summary>The server's game version text.</summary>
        public string GameVersion = "";
        /// <summary>The game network version the server's Runeskald was built against (a compile-time constant).</summary>
        public uint BuiltNetworkVersion;
        /// <summary>The kind of session the server runs.</summary>
        public SessionKind ServerKind;
        /// <summary>Row 0 is the server process, then the connected players in connection order.</summary>
        public List<PeerSummary> Peers = new List<PeerSummary>();
    }

    /// <summary>One synced entry as the server sees it.</summary>
    public sealed class ConfigViewEntry
    {
        /// <summary>The entry's section (empty for a synced value that is not a config entry).</summary>
        public string Section = "";
        /// <summary>The entry's key (the value's name for a synced value).</summary>
        public string Key = "";
        /// <summary>ServerOnly: only the server's file changes it.</summary>
        public bool ServerOnly;
        /// <summary>A synced value (ModConfig.AddValue), not a config entry: read-only here.</summary>
        public bool SyncedValue;
        /// <summary>The value or default was cut because it is over 4 KiB: read-only here.</summary>
        public bool ValueCut;
        /// <summary>What kind of editor the value needs.</summary>
        public ConfigValueKind Kind;
        /// <summary>The value's type name.</summary>
        public string TypeName = "";
        /// <summary>The value in force on the server (on a client's local view: the server's value, or the own value without one).</summary>
        public string Value = "";
        /// <summary>The entry's default value.</summary>
        public string DefaultValue = "";
        /// <summary>The entry's description.</summary>
        public string Description = "";
        /// <summary>The allowed values as BepInEx describes them; empty when any value is allowed.</summary>
        public string Acceptable = "";
        /// <summary>The lowest allowed value, or null.</summary>
        public string Min;
        /// <summary>The highest allowed value, or null.</summary>
        public string Max;
        /// <summary>The options of a Choice entry.</summary>
        public List<string> Options = new List<string>();
        // Local view only (never sent): the player's own value and whether a server value is in force.
        internal string LocalValue { get; set; }
        internal bool HasServerValue { get; set; }
    }

    /// <summary>The synced entries of one config (one ModConfig).</summary>
    public sealed class ConfigViewMod
    {
        /// <summary>The config's sync id (usually the mod's GUID).</summary>
        public string Id = "";
        /// <summary>Whether the synced values are locked to the server's values.</summary>
        public bool Locked;
        /// <summary>Whether the config has a lock entry (a server switch for the lock).</summary>
        public bool HasLockEntry;
        /// <summary>False when the server left this config out because the answer would have been too large.</summary>
        public bool Shown = true;
        /// <summary>The synced entries (empty when not shown).</summary>
        public List<ConfigViewEntry> Entries = new List<ConfigViewEntry>();
        // Local view only (never sent): the server syncs this config.
        internal bool SyncedByServer = true;
    }

    /// <summary>Every synced config of the server, with values, defaults, ranges and options.</summary>
    public sealed class ConfigView
    {
        /// <summary>The configs in registration order.</summary>
        public List<ConfigViewMod> Mods = new List<ConfigViewMod>();
    }

    /// <summary>The kinds of request on the admin channel.</summary>
    internal enum AdminRequestKind : byte { Overview = 1, ConfigView = 2, ServerReport = 3 }

    /// <summary>The status byte of an admin reply.</summary>
    internal enum AdminReplyStatus : byte { Ok = 0, UnknownKind = 1, BadProtocol = 2, NotServer = 3 }

    /// <summary>
    /// Bounded codecs of the admin channel and the edit-result channel. Every reader checks counts before it allocates,
    /// refuses trailing bytes and never throws on bad input; every writer stays under the channel's limit.
    /// </summary>
    internal static class AdminCodec
    {
        public const byte Protocol = 1;
        public const int MaxPeers = 1024;
        public const int MaxEntries = 4096;
        public const int MaxOptions = 256;
        public const int MaxHelloBytes = 1024 * 1024;
        public const int MaxViewValueBytes = 4096;
        public const int MaxTextBytes = 1024 * 1024;
        public const int MaxEditValueBytes = 64 * 1024;
        /// <summary>The admin channel's largest message.</summary>
        public const int ChannelMaxBytes = 4 * 1024 * 1024;
        /// <summary>Replies stop adding mod lists and configs past this size, well under the channel's limit.</summary>
        public const int ReplyLimitBytes = 3584 * 1024;
        // Room kept for each peer row still to come after the one being written (all but its mod list).
        private const int PeerRowReserve = 4 + 2 + HelloCodec.MaxStringBytes + 1 + 1 + 12 + 4 + 4 + 16;
        // Room kept for each config still to come (its header with entryCount -1).
        private const int ModHeaderReserve = 2 + HelloCodec.MaxStringBytes + 1 + 1 + 4 + 16;

        // ---------------- requests and reply headers ----------------

        public static byte[] WriteRequest(AdminRequestKind kind) { return new[] { Protocol, (byte)kind }; }

        /// <summary>Reads a request. False only when the bytes are not a request at all.</summary>
        public static bool TryReadRequest(byte[] data, out byte protocol, out byte kind, out string error)
        {
            protocol = 0; kind = 0; error = null;
            if (data == null || data.Length < 2) { error = "request is truncated"; return false; }
            if (data.Length > 2) { error = "trailing bytes"; return false; }
            protocol = data[0]; kind = data[1];
            return true;
        }

        public static bool IsKnownKind(byte kind) { return kind >= (byte)AdminRequestKind.Overview && kind <= (byte)AdminRequestKind.ServerReport; }

        public static byte[] WriteReply(byte kind, AdminReplyStatus status, byte[] body)
        {
            body = body ?? new byte[0];
            var b = new byte[3 + body.Length];
            b[0] = Protocol; b[1] = kind; b[2] = (byte)status;
            Buffer.BlockCopy(body, 0, b, 3, body.Length);
            return b;
        }

        public static bool TryReadReply(byte[] data, AdminRequestKind expected, out AdminReplyStatus status, out byte[] body, out string error)
        {
            status = AdminReplyStatus.Ok; body = null; error = null;
            if (data == null || data.Length < 3) { error = "reply is truncated"; return false; }
            if (data[0] != Protocol) { error = "reply protocol " + data[0] + " is not " + Protocol; return false; }
            if (data[1] != (byte)expected) { error = "reply to another request"; return false; }
            if (data[2] > (byte)AdminReplyStatus.NotServer) { error = "unknown reply status " + data[2]; return false; }
            status = (AdminReplyStatus)data[2];
            body = new byte[data.Length - 3];
            Buffer.BlockCopy(data, 3, body, 0, body.Length);
            return true;
        }

        // ---------------- overview ----------------

        public static byte[] WriteOverview(ServerOverview o) { return WriteOverview(o, ReplyLimitBytes); }

        /// <summary>
        /// Writes the overview. A peer's mod list that would take the message past <paramref name="limitBytes"/> (or is over
        /// 1 MiB alone) is left out (length -1) and the peer is marked not shown, so the reply always fits the channel.
        /// </summary>
        public static byte[] WriteOverview(ServerOverview o, int limitBytes)
        {
            if (o == null) throw new ArgumentNullException("o");
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteVersion(w, o.Runeskald);
                HelloCodec.WriteString(w, ReportText.FitUtf8(o.GameVersion, HelloCodec.MaxStringBytes));
                w.Write(o.BuiltNetworkVersion);
                w.Write((byte)o.ServerKind);
                int n = Math.Min(o.Peers.Count, MaxPeers);
                w.Write(n);
                for (int i = 0; i < n; i++)
                {
                    var p = o.Peers[i];
                    w.Write(p.Number);
                    HelloCodec.WriteString(w, ReportText.FitUtf8(p.PlayerName, HelloCodec.MaxStringBytes));
                    byte flags = 0;
                    if (p.IsServerProcess) flags |= 1;
                    if (p.IsLocalPlayerOfServer) flags |= 2;
                    if (p.IsAdmin) flags |= 4;
                    if (p.HasRuneskald) flags |= 8;
                    w.Write(flags);
                    w.Write(p.RuneskaldVersion.HasValue);
                    if (p.RuneskaldVersion.HasValue) WriteVersion(w, p.RuneskaldVersion.Value);
                    w.Write(p.PingMs);
                    byte[] hello = null;
                    if (p.ModsShown && p.Mods != null && p.Mods.Count > 0)
                    {
                        var h = new Hello { HandshakeProtocol = HelloCodec.CurrentProtocol, LibraryVersion = p.RuneskaldVersion ?? default(SemVer), Mods = Fit(p.Mods) };
                        hello = HelloCodec.Write(h);
                    }
                    w.Flush();
                    long reserve = (long)(n - i - 1) * PeerRowReserve;
                    if (!p.ModsShown || (hello != null && (hello.Length > MaxHelloBytes || ms.Length + 4 + hello.Length + reserve > limitBytes)))
                    {
                        w.Write(-1);
                        continue;
                    }
                    if (hello == null) { w.Write(0); continue; }
                    w.Write(hello.Length);
                    w.Write(hello);
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        public static bool TryReadOverview(byte[] data, out ServerOverview overview, out string error)
        {
            overview = null; error = null;
            try
            {
                using (var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8))
                {
                    var o = new ServerOverview { Runeskald = ReadVersion(r), GameVersion = HelloCodec.ReadString(r), BuiltNetworkVersion = r.ReadUInt32() };
                    byte kind = r.ReadByte();
                    if (kind > (byte)SessionKind.DedicatedServer) { error = "unknown session kind " + kind; return false; }
                    o.ServerKind = (SessionKind)kind;
                    int n = r.ReadInt32();
                    if (n < 0 || n > MaxPeers) { error = "peer count " + n + " out of range"; return false; }
                    for (int i = 0; i < n; i++)
                    {
                        var p = new PeerSummary { Number = r.ReadInt32(), PlayerName = HelloCodec.ReadString(r) };
                        byte flags = r.ReadByte();
                        if (flags > 15) { error = "unknown peer flags"; return false; }
                        p.IsServerProcess = (flags & 1) != 0;
                        p.IsLocalPlayerOfServer = (flags & 2) != 0;
                        p.IsAdmin = (flags & 4) != 0;
                        p.HasRuneskald = (flags & 8) != 0;
                        if (r.ReadBoolean()) p.RuneskaldVersion = ReadVersion(r);
                        p.PingMs = r.ReadInt32();
                        int len = r.ReadInt32();
                        if (len < -1 || len > MaxHelloBytes) { error = "mod list length " + len + " out of range"; return false; }
                        if (len == -1) p.ModsShown = false;
                        else if (len > 0)
                        {
                            byte[] b = r.ReadBytes(len);
                            if (b.Length != len) throw new EndOfStreamException();
                            Hello h; string herr;
                            if (!HelloCodec.TryRead(b, out h, out herr)) { error = "mod list of peer " + p.Number + ": " + herr; return false; }
                            p.Mods = h.Mods;
                        }
                        o.Peers.Add(p);
                    }
                    if (r.BaseStream.Position != r.BaseStream.Length) { error = "trailing bytes"; return false; }
                    overview = o;
                    return true;
                }
            }
            catch (EndOfStreamException) { error = "overview is truncated"; return false; }
            catch (ArgumentException e) { error = e.Message; return false; }
            catch (IOException e) { error = e.Message; return false; }
        }

        // Mod names and guids are kept to the hello's string limit so one long name never breaks the whole list.
        private static List<ModInfo> Fit(List<ModInfo> mods)
        {
            var list = new List<ModInfo>(Math.Min(mods.Count, HelloCodec.MaxMods));
            foreach (var m in mods)
            {
                if (m == null || string.IsNullOrEmpty(m.Guid)) continue;
                if (list.Count == HelloCodec.MaxMods) break;
                list.Add(new ModInfo(ReportText.FitUtf8(m.Guid, HelloCodec.MaxStringBytes), ReportText.FitUtf8(m.Name, HelloCodec.MaxStringBytes), m.Version, m.Requirement, m.Match, m.MinimumOtherVersion));
            }
            return list;
        }

        // ---------------- config view ----------------

        public static byte[] WriteConfigView(ConfigView v) { return WriteConfigView(v, ReplyLimitBytes); }

        /// <summary>
        /// Writes the view. Values over 4 KiB are cut and marked; a config whose entries would take the message past
        /// <paramref name="limitBytes"/> is written as not shown (entryCount -1), and so is every config after it.
        /// </summary>
        public static byte[] WriteConfigView(ConfigView v, int limitBytes)
        {
            if (v == null) throw new ArgumentNullException("v");
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                int n = Math.Min(v.Mods.Count, HelloCodec.MaxMods);
                w.Write(n);
                bool full = false;
                for (int i = 0; i < n; i++)
                {
                    var m = v.Mods[i];
                    HelloCodec.WriteString(w, ReportText.FitUtf8(m.Id, HelloCodec.MaxStringBytes));
                    w.Write(m.Locked);
                    w.Write(m.HasLockEntry);
                    byte[] entries = full || !m.Shown ? null : WriteEntries(m.Entries);
                    w.Flush();
                    long reserve = (long)(n - i - 1) * ModHeaderReserve;
                    if (entries == null || ms.Length + 4 + entries.Length + reserve > limitBytes)
                    {
                        full = full || entries != null;
                        w.Write(-1);
                        continue;
                    }
                    w.Write(entries);
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        // The entry count and the entries of one config.
        private static byte[] WriteEntries(List<ConfigViewEntry> entries)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                int n = Math.Min(entries.Count, MaxEntries);
                w.Write(n);
                for (int i = 0; i < n; i++)
                {
                    var e = entries[i];
                    string section = ReportText.FitUtf8(e.Section, HelloCodec.MaxStringBytes);
                    string key = ReportText.FitUtf8(e.Key, HelloCodec.MaxStringBytes);
                    string value = ReportText.FitUtf8(e.Value, MaxViewValueBytes);
                    string def = ReportText.FitUtf8(e.DefaultValue, MaxViewValueBytes);
                    // A cut name or value cannot be edited safely: the edit would name or set something else.
                    bool cut = e.ValueCut || section != (e.Section ?? "") || key != (e.Key ?? "") || value != (e.Value ?? "") || def != (e.DefaultValue ?? "");
                    HelloCodec.WriteString(w, section);
                    HelloCodec.WriteString(w, key);
                    byte flags = 0;
                    if (e.ServerOnly) flags |= 1;
                    if (e.SyncedValue) flags |= 2;
                    if (cut) flags |= 4;
                    w.Write(flags);
                    var options = e.Options ?? new List<string>();
                    var kind = e.Kind;
                    if (kind == ConfigValueKind.Choice && options.Count > MaxOptions) kind = ConfigValueKind.Text;
                    w.Write((byte)kind);
                    HelloCodec.WriteString(w, ReportText.FitUtf8(e.TypeName, HelloCodec.MaxStringBytes));
                    WriteLong(w, value);
                    WriteLong(w, def);
                    HelloCodec.WriteString(w, ReportText.FitUtf8(e.Description, HelloCodec.MaxStringBytes));
                    HelloCodec.WriteString(w, ReportText.FitUtf8(e.Acceptable, HelloCodec.MaxStringBytes));
                    w.Write(e.Min != null);
                    if (e.Min != null) HelloCodec.WriteString(w, ReportText.FitUtf8(e.Min, HelloCodec.MaxStringBytes));
                    w.Write(e.Max != null);
                    if (e.Max != null) HelloCodec.WriteString(w, ReportText.FitUtf8(e.Max, HelloCodec.MaxStringBytes));
                    int on = kind == ConfigValueKind.Choice ? options.Count : 0;
                    w.Write(on);
                    for (int k = 0; k < on; k++) HelloCodec.WriteString(w, ReportText.FitUtf8(options[k], HelloCodec.MaxStringBytes));
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        public static bool TryReadConfigView(byte[] data, out ConfigView view, out string error)
        {
            view = null; error = null;
            try
            {
                using (var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8))
                {
                    var v = new ConfigView();
                    int n = r.ReadInt32();
                    if (n < 0 || n > HelloCodec.MaxMods) { error = "config count " + n + " out of range"; return false; }
                    for (int i = 0; i < n; i++)
                    {
                        var m = new ConfigViewMod { Id = HelloCodec.ReadString(r), Locked = r.ReadBoolean(), HasLockEntry = r.ReadBoolean() };
                        int count = r.ReadInt32();
                        if (count < -1 || count > MaxEntries) { error = "entry count " + count + " out of range"; return false; }
                        if (count == -1) m.Shown = false;
                        for (int k = 0; k < count; k++)
                        {
                            var e = new ConfigViewEntry { Section = HelloCodec.ReadString(r), Key = HelloCodec.ReadString(r) };
                            byte flags = r.ReadByte();
                            if (flags > 7) { error = "unknown entry flags"; return false; }
                            e.ServerOnly = (flags & 1) != 0;
                            e.SyncedValue = (flags & 2) != 0;
                            e.ValueCut = (flags & 4) != 0;
                            byte kind = r.ReadByte();
                            if (kind > (byte)ConfigValueKind.Other) { error = "unknown value kind " + kind; return false; }
                            e.Kind = (ConfigValueKind)kind;
                            e.TypeName = HelloCodec.ReadString(r);
                            e.Value = ReadLong(r, MaxViewValueBytes);
                            e.DefaultValue = ReadLong(r, MaxViewValueBytes);
                            e.Description = HelloCodec.ReadString(r);
                            e.Acceptable = HelloCodec.ReadString(r);
                            if (r.ReadBoolean()) e.Min = HelloCodec.ReadString(r);
                            if (r.ReadBoolean()) e.Max = HelloCodec.ReadString(r);
                            int on = r.ReadInt32();
                            if (on < 0 || on > MaxOptions) { error = "option count " + on + " out of range"; return false; }
                            for (int o = 0; o < on; o++) e.Options.Add(HelloCodec.ReadString(r));
                            m.Entries.Add(e);
                        }
                        v.Mods.Add(m);
                    }
                    if (r.BaseStream.Position != r.BaseStream.Length) { error = "trailing bytes"; return false; }
                    view = v;
                    return true;
                }
            }
            catch (EndOfStreamException) { error = "config view is truncated"; return false; }
            catch (ArgumentException e) { error = e.Message; return false; }
            catch (IOException e) { error = e.Message; return false; }
        }

        // ---------------- report text ----------------

        /// <summary>Writes text, cut to 1 MiB of UTF-8 on a character boundary.</summary>
        public static byte[] WriteText(string text)
        {
            byte[] b = Encoding.UTF8.GetBytes(ReportText.FitUtf8(text, MaxTextBytes));
            var all = new byte[4 + b.Length];
            BitConverter.GetBytes(b.Length).CopyTo(all, 0);
            if (!BitConverter.IsLittleEndian) Array.Reverse(all, 0, 4);
            Buffer.BlockCopy(b, 0, all, 4, b.Length);
            return all;
        }

        public static bool TryReadText(byte[] data, out string text, out string error)
        {
            text = null; error = null;
            try
            {
                using (var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8))
                {
                    text = ReadLong(r, MaxTextBytes);
                    if (r.BaseStream.Position != r.BaseStream.Length) { text = null; error = "trailing bytes"; return false; }
                    return true;
                }
            }
            catch (EndOfStreamException) { error = "text is truncated"; return false; }
            catch (ArgumentException e) { error = e.Message; return false; }
            catch (IOException e) { error = e.Message; return false; }
        }

        // ---------------- edit results ----------------

        /// <summary>The server's answer to one edit. Only the server's own results (Applied to OutOfRange) go on the wire.</summary>
        public static byte[] WriteEditResult(string configId, string section, string key, ConfigEditResult result, string valueInForce)
        {
            if ((int)result < 0 || result > ConfigEditResult.OutOfRange) throw new ArgumentException("result " + result + " is not a server answer");
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write(Protocol);
                HelloCodec.WriteString(w, configId);
                HelloCodec.WriteString(w, section);
                HelloCodec.WriteString(w, key);
                w.Write((byte)result);
                byte[] b = Encoding.UTF8.GetBytes(valueInForce ?? "");
                if (b.Length > MaxEditValueBytes) b = new byte[0]; // unknown rather than refused: the result itself still counts
                w.Write(b.Length);
                w.Write(b);
                w.Flush();
                return ms.ToArray();
            }
        }

        public static bool TryReadEditResult(byte[] data, out string configId, out string section, out string key, out ConfigEditResult result, out string valueInForce, out string error)
        {
            configId = section = key = valueInForce = error = null; result = ConfigEditResult.NoAnswer;
            try
            {
                using (var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8))
                {
                    byte protocol = r.ReadByte();
                    if (protocol != Protocol) { error = "edit result protocol " + protocol + " is not " + Protocol; return false; }
                    string id = HelloCodec.ReadString(r), s = HelloCodec.ReadString(r), k = HelloCodec.ReadString(r);
                    byte res = r.ReadByte();
                    if (res > (byte)ConfigEditResult.OutOfRange) { error = "unknown edit result " + res; return false; }
                    string v = ReadLong(r, MaxEditValueBytes);
                    if (r.BaseStream.Position != r.BaseStream.Length) { error = "trailing bytes"; return false; }
                    configId = id; section = s; key = k; result = (ConfigEditResult)res; valueInForce = v;
                    return true;
                }
            }
            catch (EndOfStreamException) { error = "edit result is truncated"; return false; }
            catch (ArgumentException e) { error = e.Message; return false; }
            catch (IOException e) { error = e.Message; return false; }
        }

        // ---------------- helpers ----------------

        private static void WriteVersion(BinaryWriter w, SemVer v) { w.Write(v.Major); w.Write(v.Minor); w.Write(v.Patch); }
        private static SemVer ReadVersion(BinaryReader r) { return new SemVer(r.ReadInt32(), r.ReadInt32(), r.ReadInt32()); }

        private static void WriteLong(BinaryWriter w, string s)
        {
            byte[] b = Encoding.UTF8.GetBytes(s ?? "");
            w.Write(b.Length);
            w.Write(b);
        }

        private static string ReadLong(BinaryReader r, int max)
        {
            int len = r.ReadInt32();
            if (len < 0 || len > max) throw new ArgumentException("length " + len + " out of range");
            byte[] b = r.ReadBytes(len);
            if (b.Length != len) throw new EndOfStreamException();
            return Encoding.UTF8.GetString(b);
        }
    }
}
