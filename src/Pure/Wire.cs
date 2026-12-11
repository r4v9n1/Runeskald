using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Runeskald.Pure
{
    [Flags]
    public enum FrameFlags : byte
    {
        None = 0,
        Compressed = 1,
        Request = 2,
        Response = 4,
    }

    /// <summary>Hard limits of the wire layer. Every limit is checked before memory is spent on the data it guards.</summary>
    public sealed class WireLimits
    {
        /// <summary>Largest message (after decompression) a peer may send. Default 16 MiB.</summary>
        public int MaxMessageBytes = 16 * 1024 * 1024;
        /// <summary>Payload bytes per frame. Kept far below the Steam and PlayFab per-message limits.</summary>
        public int FragmentPayloadBytes = 48 * 1024;
        /// <summary>Bytes held for unfinished messages from one peer. Default 32 MiB.</summary>
        public int MaxPendingBytesPerPeer = 32 * 1024 * 1024;
        /// <summary>Unfinished messages held from one peer at once.</summary>
        public int MaxPendingMessagesPerPeer = 32;
        /// <summary>An unfinished message is dropped this many seconds after its last fragment.</summary>
        public double ReassemblyTimeoutSeconds = 30.0;
        /// <summary>Payloads this size or larger are compressed when that makes them smaller.</summary>
        public int CompressThresholdBytes = 2048;

        public int MaxFragmentCount { get { return (MaxMessageBytes + FragmentPayloadBytes - 1) / FragmentPayloadBytes + 1; } }

        public void Validate()
        {
            if (MaxMessageBytes < 1024) throw new ArgumentException("MaxMessageBytes must be at least 1024");
            if (FragmentPayloadBytes < 1024 || FragmentPayloadBytes > 400 * 1024) throw new ArgumentException("FragmentPayloadBytes must be 1 KiB to 400 KiB");
            if (MaxPendingBytesPerPeer < MaxMessageBytes) throw new ArgumentException("MaxPendingBytesPerPeer must be at least MaxMessageBytes");
            if (MaxFragmentCount > ushort.MaxValue) throw new ArgumentException("Too many fragments for MaxMessageBytes/FragmentPayloadBytes");
        }
    }

    public sealed class WireMessage
    {
        public int ChannelHash;
        public uint MessageId;
        public uint CorrelationId;
        public FrameFlags Flags;
        public byte[] Payload;
    }

    /// <summary>
    /// Frame layout (little endian), 27 header bytes then the payload slice:
    /// magic 'R', protocol, flags, channel hash, message id, correlation id, sent length, original length, fragment index, fragment count.
    /// </summary>
    public static class Wire
    {
        public const byte Magic = 0x52;
        public const byte Protocol = 1;
        public const int HeaderBytes = 27;

        /// <summary>FNV-1a 32 bit of the UTF-8 name: stable across runtimes and game versions (does not use Valheim's hash).</summary>
        public static int ChannelHash(string name)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("Channel name is empty");
            unchecked
            {
                uint h = 2166136261;
                foreach (byte b in Encoding.UTF8.GetBytes(name)) { h ^= b; h *= 16777619; }
                return (int)h;
            }
        }

        public static List<byte[]> Encode(int channelHash, uint messageId, uint correlationId, FrameFlags flags, byte[] payload, WireLimits limits)
        {
            if (payload == null) payload = new byte[0];
            if (limits == null) throw new ArgumentNullException("limits");
            if (payload.Length > limits.MaxMessageBytes)
                throw new ArgumentException("Message of " + payload.Length + " bytes is over the " + limits.MaxMessageBytes + " byte limit");

            flags &= ~FrameFlags.Compressed;
            byte[] body = payload;
            if (payload.Length >= limits.CompressThresholdBytes)
            {
                byte[] packed = Deflate(payload);
                if (packed.Length < payload.Length) { body = packed; flags |= FrameFlags.Compressed; }
            }

            int per = limits.FragmentPayloadBytes;
            int count = Math.Max(1, (body.Length + per - 1) / per);
            var frames = new List<byte[]>(count);
            for (int i = 0; i < count; i++)
            {
                int offset = i * per;
                int len = Math.Min(per, body.Length - offset);
                if (len < 0) len = 0;
                var frame = new byte[HeaderBytes + len];
                using (var ms = new MemoryStream(frame))
                using (var w = new BinaryWriter(ms))
                {
                    w.Write(Magic);
                    w.Write(Protocol);
                    w.Write((byte)flags);
                    w.Write(channelHash);
                    w.Write(messageId);
                    w.Write(correlationId);
                    w.Write(body.Length);
                    w.Write(payload.Length);
                    w.Write((ushort)i);
                    w.Write((ushort)count);
                    w.Write(body, offset, len);
                }
                frames.Add(frame);
            }
            return frames;
        }

        public static byte[] Deflate(byte[] data)
        {
            using (var output = new MemoryStream())
            {
                using (var z = new DeflateStream(output, CompressionMode.Compress, true)) z.Write(data, 0, data.Length);
                return output.ToArray();
            }
        }

        /// <summary>Inflates at most <paramref name="expectedLength"/> bytes; more data, less data or a broken stream is refused.</summary>
        public static bool TryInflate(byte[] data, int expectedLength, out byte[] result)
        {
            result = null;
            if (expectedLength < 0) return false;
            var buffer = new byte[expectedLength];
            try
            {
                using (var input = new MemoryStream(data))
                using (var z = new DeflateStream(input, CompressionMode.Decompress))
                {
                    int total = 0;
                    while (total < expectedLength)
                    {
                        int n = z.Read(buffer, total, expectedLength - total);
                        if (n <= 0) break;
                        total += n;
                    }
                    if (total != expectedLength) return false;
                    if (z.ReadByte() != -1) return false; // more data than announced: refuse (decompression bomb guard)
                }
            }
            catch (InvalidDataException) { return false; }
            result = buffer;
            return true;
        }
    }

    public enum AcceptStatus { Incomplete, Complete, Rejected }

    public struct AcceptResult
    {
        public AcceptStatus Status;
        public WireMessage Message;
        public string Reason;
        public static AcceptResult Incomplete() { return new AcceptResult { Status = AcceptStatus.Incomplete }; }
        public static AcceptResult Reject(string reason) { return new AcceptResult { Status = AcceptStatus.Rejected, Reason = reason }; }
    }

    /// <summary>
    /// Asked once per message, when its first frame arrives and before any buffer is made: null admits it, any other
    /// text refuses it with that reason. Used for per-channel limits and the sender's byte budget.
    /// </summary>
    public delegate string MessageAdmission(int channelHash, FrameFlags flags, int sentBytes, int originalBytes);

    /// <summary>Rebuilds messages from one peer's frames. One instance per connection; not thread safe (Unity main thread).</summary>
    public sealed class Reassembler
    {
        /// <summary>
        /// Deflate cannot expand data by more than 1032:1 (zlib technical details); a compressed message that announces more
        /// than its compressed size times this (plus the stream's few header bytes) was not made by a real encoder.
        /// </summary>
        public const int MaxInflateRatio = 1032;
        public const int InflateSlackBytes = 64;

        /// <summary>Optional check per message (see <see cref="MessageAdmission"/>).</summary>
        public MessageAdmission Admit;

        private sealed class Pending
        {
            public FrameFlags Flags;
            public int ChannelHash;
            public uint CorrelationId;
            public int SentLength;
            public int OriginalLength;
            public byte[] Buffer;
            public bool[] Have;
            public int Received;
            public double LastSeen;
        }

        private readonly WireLimits _limits;
        private readonly Dictionary<uint, Pending> _pending = new Dictionary<uint, Pending>();
        private long _pendingBytes;

        public Reassembler(WireLimits limits) { _limits = limits ?? throw new ArgumentNullException("limits"); }

        public int PendingMessages { get { return _pending.Count; } }
        public long PendingBytes { get { return _pendingBytes; } }

        public AcceptResult Accept(byte[] frame, double now)
        {
            Expire(now);
            if (frame == null || frame.Length < Wire.HeaderBytes) return AcceptResult.Reject("frame shorter than its header");
            byte magic, protocol; FrameFlags flags; int channel, sent, original; uint id, corr; ushort index, count;
            using (var r = new BinaryReader(new MemoryStream(frame, 0, Wire.HeaderBytes)))
            {
                magic = r.ReadByte(); protocol = r.ReadByte(); flags = (FrameFlags)r.ReadByte();
                channel = r.ReadInt32(); id = r.ReadUInt32(); corr = r.ReadUInt32();
                sent = r.ReadInt32(); original = r.ReadInt32(); index = r.ReadUInt16(); count = r.ReadUInt16();
            }
            if (magic != Wire.Magic) return AcceptResult.Reject("bad magic byte");
            if (protocol != Wire.Protocol) return AcceptResult.Reject("wire protocol " + protocol + " is not " + Wire.Protocol);
            if (original < 0 || original > _limits.MaxMessageBytes) return AcceptResult.Reject("announced size " + original + " is over the limit");
            if (sent < 0 || sent > _limits.MaxMessageBytes) return AcceptResult.Reject("announced sent size " + sent + " is over the limit");
            bool compressed = (flags & FrameFlags.Compressed) != 0;
            if (!compressed && sent != original) return AcceptResult.Reject("uncompressed frame with differing sizes");
            if (compressed && original > (long)sent * MaxInflateRatio + InflateSlackBytes) return AcceptResult.Reject("compressed size cannot inflate to the announced size");
            int per = _limits.FragmentPayloadBytes;
            int expectedCount = Math.Max(1, (sent + per - 1) / per);
            if (count != expectedCount || count > _limits.MaxFragmentCount) return AcceptResult.Reject("fragment count " + count + " does not fit size " + sent);
            if (index >= count) return AcceptResult.Reject("fragment index out of range");
            int sliceOffset = index * per;
            int sliceLength = Math.Min(per, sent - sliceOffset);
            if (sliceLength < 0) sliceLength = 0;
            if (frame.Length - Wire.HeaderBytes != sliceLength) return AcceptResult.Reject("fragment length does not match its position");

            Pending p;
            if (count == 1)
            {
                string refused = AdmitMessage(channel, flags, sent, original);
                if (refused != null) return AcceptResult.Reject(refused);
                var single = new byte[sent];
                Buffer.BlockCopy(frame, Wire.HeaderBytes, single, 0, sent);
                return Finish(channel, id, corr, flags, single, original);
            }
            if (!_pending.TryGetValue(id, out p))
            {
                if (_pending.Count >= _limits.MaxPendingMessagesPerPeer) return AcceptResult.Reject("too many unfinished messages");
                if (_pendingBytes + sent > _limits.MaxPendingBytesPerPeer) return AcceptResult.Reject("too many unfinished bytes");
                string refused = AdmitMessage(channel, flags, sent, original);
                if (refused != null) return AcceptResult.Reject(refused);
                p = new Pending { Flags = flags, ChannelHash = channel, CorrelationId = corr, SentLength = sent, OriginalLength = original, Buffer = new byte[sent], Have = new bool[count] };
                _pending[id] = p;
                _pendingBytes += sent;
            }
            else if (p.Flags != flags || p.ChannelHash != channel || p.CorrelationId != corr || p.SentLength != sent || p.OriginalLength != original || p.Have.Length != count)
            {
                Drop(id, p);
                return AcceptResult.Reject("fragment header differs from earlier fragments");
            }
            if (p.Have[index]) { Drop(id, p); return AcceptResult.Reject("duplicate fragment"); }
            Buffer.BlockCopy(frame, Wire.HeaderBytes, p.Buffer, sliceOffset, sliceLength);
            p.Have[index] = true;
            p.Received++;
            p.LastSeen = now;
            if (p.Received < count) return AcceptResult.Incomplete();
            Drop(id, p);
            return Finish(channel, id, corr, flags, p.Buffer, original);
        }

        private string AdmitMessage(int channel, FrameFlags flags, int sent, int original)
        {
            var admit = Admit;
            if (admit == null) return null;
            try { return admit(channel, flags, sent, original); }
            catch (Exception e) { return "admission check failed: " + e.Message; }
        }

        private AcceptResult Finish(int channel, uint id, uint corr, FrameFlags flags, byte[] body, int original)
        {
            byte[] payload = body;
            if ((flags & FrameFlags.Compressed) != 0)
            {
                if (!Wire.TryInflate(body, original, out payload)) return AcceptResult.Reject("compressed data does not inflate to its announced size");
            }
            return new AcceptResult
            {
                Status = AcceptStatus.Complete,
                Message = new WireMessage { ChannelHash = channel, MessageId = id, CorrelationId = corr, Flags = flags & ~FrameFlags.Compressed, Payload = payload },
            };
        }

        private void Drop(uint id, Pending p)
        {
            if (_pending.Remove(id)) _pendingBytes -= p.SentLength;
        }

        public int Expire(double now)
        {
            if (_pending.Count == 0) return 0;
            List<uint> old = null;
            foreach (var kv in _pending)
                if (now - kv.Value.LastSeen > _limits.ReassemblyTimeoutSeconds) (old ?? (old = new List<uint>())).Add(kv.Key);
            if (old == null) return 0;
            foreach (var id in old) Drop(id, _pending[id]);
            return old.Count;
        }

        public void Clear() { _pending.Clear(); _pendingBytes = 0; }
    }

    /// <summary>Which connections may use a channel before the game has accepted them.</summary>
    public static class PeerGate
    {
        /// <summary>
        /// On the server, a client is accepted when the game finished its checks (version, ban list, password) and gave
        /// it an id. Before that only the handshake channels may carry messages, both ways.
        /// </summary>
        public static bool Allowed(bool thisIsServer, bool otherIsServer, bool otherAccepted, bool handshakeChannel)
        {
            if (!thisIsServer || otherIsServer) return true; // a client talks to its server; the game guards that link
            return otherAccepted || handshakeChannel;
        }
    }

    /// <summary>Byte budget per second with a burst allowance.</summary>
    public sealed class TokenBucket
    {
        private readonly double _rate;
        private readonly double _burst;
        private double _tokens;
        private double _last;

        public TokenBucket(double bytesPerSecond, double burstBytes, double now)
        {
            _rate = bytesPerSecond; _burst = burstBytes; _tokens = burstBytes; _last = now;
        }

        public bool TryTake(double amount, double now)
        {
            double elapsed = now - _last;
            if (elapsed > 0) { _tokens = Math.Min(_burst, _tokens + elapsed * _rate); _last = now; }
            if (_tokens < amount) return false;
            _tokens -= amount;
            return true;
        }
    }
}
