using System;
using System.Collections.Generic;
using Runeskald.Core;
using Runeskald.Pure;

namespace Runeskald.Net
{
    /// <summary>Which way a channel's messages may travel. Messages in the wrong direction are dropped on arrival.</summary>
    public enum ChannelDirection { ClientToServer, ServerToClient, Both }

    public delegate void MessageHandler(NetPeer from, ZPackage message);
    public delegate ZPackage RequestHandler(NetPeer from, ZPackage request);

    public sealed class ChannelOptions
    {
        public ChannelDirection Direction = ChannelDirection.Both;
        /// <summary>Server side: only accept client messages from admins (checked by connection identity).</summary>
        public bool AdminOnly;
        /// <summary>Largest message on this channel; 0 means the global limit.</summary>
        public int MaxMessageBytes;
        /// <summary>Runeskald's own handshake channels: usable before the game accepted the client. Not for mods.</summary>
        internal bool Handshake;
    }

    /// <summary>
    /// Runeskald networking: named channels between clients and the server, any message size (split into frames and rebuilt),
    /// compression, hard size and rate limits, request/response with time-outs. Rides on the game's own per-connection RPC,
    /// so it works on Steam and PlayFab and never trusts a sender id written inside a message.
    /// </summary>
    public static class RuneNet
    {
        internal const string RpcName = "Runeskald.Net";
        public static readonly WireLimits Limits = new WireLimits();
        public static double InboundBytesPerSecond = 4 * 1024 * 1024;
        public static double InboundBurstBytes = 24 * 1024 * 1024;
        /// <summary>Bytes sent per connection per frame from the queue, so large messages never stall the game.</summary>
        public static int SendBytesPerFrame = 256 * 1024;
        /// <summary>
        /// Queued frames are sent only while the connection's send queue holds at most this many bytes, so world updates
        /// (which the game sends only while that queue is under 10 KiB) are not held back by a large message.
        /// </summary>
        public static int SendQueueLimitBytes = 8 * 1024;

        private static readonly Dictionary<int, Channel> Channels = new Dictionary<int, Channel>();
        private static readonly Dictionary<ZRpc, NetPeer> PeersByRpc = new Dictionary<ZRpc, NetPeer>();
        private static uint _nextMessageId = 1;
        private static NetPeer _local;
        private static LoopbackQueue _loopback;
        private static int _connectCounter;

        /// <summary>A connection is known (before the game handshake finished; Uid may still be 0).</summary>
        public static event Action<NetPeer> PeerConnected;
        public static event Action<NetPeer> PeerDisconnected;
        /// <summary>
        /// Runeskald's own: a connection was opened, before the game says its first word on it. On a client, what is sent here
        /// reaches the server before the game's ServerHandshake, so the server can answer that with the client's mods in hand.
        /// </summary>
        internal static event Action<NetPeer> PeerOpened;

        public static IEnumerable<NetPeer> Peers { get { return PeersByRpc.Values; } }

        /// <summary>
        /// Where messages to the server go: on a client, its connection to the server; on single player, a host or a
        /// dedicated server, <see cref="LocalPeer"/>. Null when there is no session or the client is not connected.
        /// </summary>
        public static NetPeer ServerPeer
        {
            get
            {
                if (_local != null && IsServer) return _local;
                foreach (var p in PeersByRpc.Values) if (p.IsServer && p.IsConnected) return p;
                return null;
            }
        }

        /// <summary>
        /// This process as a peer of its own, on single player, a host and a dedicated server (null on a client and in the
        /// main menu). Messages sent to it are handled on the next frame by the same channel, with the same checks.
        /// </summary>
        public static NetPeer LocalPeer { get { return _local; } }

        public static bool IsServer { get { return ZNet.instance != null && ZNet.instance.IsServer(); } }

        /// <summary>Registers a channel. Names must be unique; use your mod GUID as a prefix ("my.mod.guid/sync").</summary>
        public static Channel Register(string name, MessageHandler handler, ChannelOptions options = null)
        {
            return Add(new Channel(name, options ?? new ChannelOptions(), handler, null));
        }

        /// <summary>Registers a channel whose messages are requests; the handler's return value is sent back as the reply.</summary>
        public static Channel RegisterRequests(string name, RequestHandler handler, ChannelOptions options = null)
        {
            return Add(new Channel(name, options ?? new ChannelOptions(), null, handler));
        }

        private static Channel Add(Channel c)
        {
            Channel existing;
            if (Channels.TryGetValue(c.Hash, out existing))
                throw new InvalidOperationException("Channel '" + c.Name + "' collides with '" + existing.Name + "'. Use a different name.");
            Channels[c.Hash] = c;
            return c;
        }

        internal static void Init()
        {
            Limits.Validate();
            var specs = new List<PatchSpec>
            {
                PatchSpec.Of(typeof(ZNet), "OnNewConnection", new[] { typeof(ZNetPeer) }, PatchKind.Prefix, typeof(RuneNet), nameof(OnNewConnectionPrefix), HarmonyLib.Priority.First),
                PatchSpec.Of(typeof(ZNet), "OnNewConnection", new[] { typeof(ZNetPeer) }, PatchKind.Postfix, typeof(RuneNet), nameof(OnNewConnectionPostfix)),
                PatchSpec.Of(typeof(ZNet), "Disconnect", new[] { typeof(ZNetPeer) }, PatchKind.Prefix, typeof(RuneNet), nameof(DisconnectPrefix)),
                PatchSpec.Of(typeof(ZNet), "OnDestroy", null, PatchKind.Postfix, typeof(RuneNet), nameof(ZNetDestroyPostfix)),
            };
            Patches.Apply("Net", specs);
        }

        private static void OnNewConnectionPrefix(ZNetPeer peer) { Open(peer); }

        private static void OnNewConnectionPostfix(ZNetPeer peer)
        {
            var np = Find(peer) ?? Open(peer);
            if (np != null) SafeEvents.Invoke(PeerConnected, np, "RuneNet.PeerConnected");
        }

        private static NetPeer Open(ZNetPeer peer)
        {
            if (peer == null || peer.m_rpc == null) return null;
            var np = new NetPeer(peer, Limits, NetPeer.Now);
            np.ConnectOrder = ++_connectCounter;
            np.Reassembler.Admit = (channel, flags, sent, original) => AdmitMessage(np, channel, flags, sent, original);
            PeersByRpc[peer.m_rpc] = np;
            peer.m_rpc.Register<ZPackage>(RpcName, OnRpc);
            SafeEvents.Invoke(PeerOpened, np, "RuneNet.PeerOpened");
            return np;
        }

        private static void DisconnectPrefix(ZNetPeer peer)
        {
            if (peer == null || peer.m_rpc == null) return;
            NetPeer np;
            if (!PeersByRpc.TryGetValue(peer.m_rpc, out np)) return;
            Close(np);
        }

        internal static void OnSessionStarted()
        {
            if (_local != null) CloseLocal();
            if (!Session.IsServer) return;
            _local = NetPeer.CreateLocal();
            _loopback = new LoopbackQueue(Limits.MaxPendingBytesPerPeer);
        }

        private static void CloseLocal()
        {
            var np = _local;
            _local = null;
            if (_loopback != null) _loopback.Clear();
            _loopback = null;
            if (np == null || np.Closed) return;
            np.Closed = true;
            foreach (var c in Channels.Values) c.FailRequestsOf(np);
        }

        private static void ZNetDestroyPostfix()
        {
            foreach (var np in new List<NetPeer>(PeersByRpc.Values)) Close(np);
            PeersByRpc.Clear();
            _connectCounter = 0;
            CloseLocal();
            foreach (var c in Channels.Values) c.FailAllRequests();
        }

        private static void Close(NetPeer np)
        {
            if (np.Closed) return;
            np.Closed = true;
            np.Reassembler.Clear();
            np.Outbox.Clear();
            np.OutboxBytes = 0;
            if (np.Peer.m_rpc != null) PeersByRpc.Remove(np.Peer.m_rpc);
            foreach (var c in Channels.Values) c.FailRequestsOf(np);
            SafeEvents.Invoke(PeerDisconnected, np, "RuneNet.PeerDisconnected");
        }

        /// <summary>Checked when a message's first frame arrives, before any buffer is made for it.</summary>
        private static string AdmitMessage(NetPeer from, int channelHash, FrameFlags flags, int sent, int original)
        {
            Channel channel;
            if (!Channels.TryGetValue(channelHash, out channel)) return "unknown channel (is a mod missing here?)";
            if (!PeerGate.Allowed(IsServer, from.IsServer, from.Peer.IsReady(), channel.Options.Handshake))
                return "'" + channel.Name + "' message before the game accepted the connection";
            int max = channel.Options.MaxMessageBytes > 0 ? channel.Options.MaxMessageBytes : Limits.MaxMessageBytes;
            if (original > max) return "'" + channel.Name + "' message larger than the channel allows";
            // Compressed bytes were charged as they arrived; the bytes they will inflate to are charged now, so a small
            // compressed frame cannot make this side spend more memory than the sender's byte budget.
            int extra = original - sent;
            if (extra > 0 && !from.Inbound.TryTake(extra, NetPeer.Now)) return "inflated size over the sender's byte budget";
            return null;
        }

        private static void OnRpc(ZRpc rpc, ZPackage pkg)
        {
            NetPeer from;
            if (rpc == null || !PeersByRpc.TryGetValue(rpc, out from) || from.Closed) return;
            byte[] frame = pkg.GetArray();
            double now = NetPeer.Now;
            if (!from.Inbound.TryTake(frame.Length, now))
            {
                from.Traffic.Refuse();
                Log.WarnOnce("rate:" + from.HostName, "Dropping messages from " + from + ": over " + (InboundBytesPerSecond / 1048576.0).ToString("0.#") + " MiB/s.");
                return;
            }
            AcceptResult result = from.Reassembler.Accept(frame, now);
            if (result.Status == AcceptStatus.Rejected)
            {
                from.Traffic.Refuse();
                // One warning per connection: reasons can carry sizes, and a key per reason would let a peer fill the log.
                Log.WarnOnce("bad:" + from.HostName, "Refused a message from " + from + ": " + result.Reason + " (further refusals from this connection are not logged).");
                return;
            }
            if (result.Status != AcceptStatus.Complete) return;
            from.Traffic.Received(result.Message.Payload == null ? 0 : result.Message.Payload.Length);
            Channel channel;
            if (!Channels.TryGetValue(result.Message.ChannelHash, out channel)) { from.Traffic.Refuse(); return; } // refused at admission
            if (!PeerGate.Allowed(IsServer, from.IsServer, from.Peer.IsReady(), channel.Options.Handshake)) { from.Traffic.Refuse(); return; }
            channel.Receive(from, result.Message, !from.IsServer);
        }

        /// <summary>
        /// Sends one message. For the local peer, <paramref name="toServer"/> says which side it is for: true when the local
        /// player sends to the local server, false when the local server sends to the local player.
        /// </summary>
        internal static void Send(NetPeer to, int channelHash, uint correlation, FrameFlags flags, byte[] payload, bool immediate, bool toServer = false)
        {
            if (to == null || !to.IsConnected) return;
            if (!to.IsLocal)
            {
                Channel channel;
                bool handshake = Channels.TryGetValue(channelHash, out channel) && channel.Options.Handshake;
                // Nothing but the handshake reaches a client the game has not accepted (wrong password, banned, still joining).
                if (!PeerGate.Allowed(IsServer, to.IsServer, to.Peer.IsReady(), handshake)) return;
            }
            if (to.IsLocal)
            {
                var item = new LoopbackQueue.Item { ChannelHash = channelHash, CorrelationId = correlation, Flags = flags, Payload = payload ?? new byte[0], ToServer = toServer };
                if (_loopback == null || !_loopback.TryEnqueue(item))
                    Log.WarnOnce("loopfull", "Dropping a local message: over " + (Limits.MaxPendingBytesPerPeer / 1048576) + " MiB waiting for the next frame.");
                else to.Traffic.Sent(item.Payload.Length);
                return;
            }
            List<byte[]> frames = Wire.Encode(channelHash, _nextMessageId++, correlation, flags, payload, Limits);
            to.Traffic.Sent(payload == null ? 0 : payload.Length);
            if (_nextMessageId == 0) _nextMessageId = 1;
            if (immediate || (to.Outbox.Count == 0 && frames.Count == 1))
            {
                foreach (var f in frames) to.Peer.m_rpc.Invoke(RpcName, new ZPackage(f));
                return;
            }
            foreach (var f in frames) { to.Outbox.Enqueue(f); to.OutboxBytes += f.Length; }
        }

        private static int SendQueueBytes(NetPeer np)
        {
            try { return np.Peer.m_socket != null ? np.Peer.m_socket.GetSendQueueSize() : 0; }
            catch (Exception) { return 0; } // a socket that cannot tell: keep the per-frame budget only
        }

        internal static void Tick()
        {
            double now = NetPeer.Now;
            DeliverLoopback();
            List<NetPeer> gone = null;
            foreach (var np in PeersByRpc.Values)
            {
                if (np.Closed) continue;
                if (np.Peer.m_rpc == null || !np.Peer.m_rpc.IsConnected()) { (gone ?? (gone = new List<NetPeer>())).Add(np); continue; }
                np.Reassembler.Expire(now);
                int budget = SendBytesPerFrame;
                while (np.Outbox.Count > 0 && budget > 0 && np.IsConnected && SendQueueBytes(np) <= SendQueueLimitBytes)
                {
                    byte[] f = np.Outbox.Dequeue();
                    np.OutboxBytes -= f.Length;
                    budget -= f.Length;
                    np.Peer.m_rpc.Invoke(RpcName, new ZPackage(f));
                }
            }
            if (gone != null) foreach (var np in gone) Close(np);
            foreach (var c in Channels.Values) c.ExpireRequests(now);
        }

        /// <summary>Hands the local messages queued last frame to their channels. Messages they send now wait for the next frame.</summary>
        private static void DeliverLoopback()
        {
            if (_loopback == null || _loopback.Count == 0 || _local == null) return;
            var from = _local;
            foreach (var item in _loopback.TakeAll())
            {
                if (from.Closed) return;
                Channel channel;
                if (!Channels.TryGetValue(item.ChannelHash, out channel)) continue;
                var m = new WireMessage { ChannelHash = item.ChannelHash, CorrelationId = item.CorrelationId, Flags = item.Flags, Payload = item.Payload };
                from.Traffic.Received(item.Payload == null ? 0 : item.Payload.Length);
                channel.Receive(from, m, item.ToServer);
            }
        }

        /// <summary>Every registered channel (the report lists pending requests per channel).</summary>
        internal static IEnumerable<Channel> AllChannels { get { return Channels.Values; } }

        /// <summary>Local messages waiting for the next frame.</summary>
        internal static int LoopbackCount { get { return _loopback == null ? 0 : _loopback.Count; } }
        internal static long LoopbackBytes { get { return _loopback == null ? 0 : _loopback.Bytes; } }

        internal static NetPeer Find(ZRpc rpc)
        {
            NetPeer np;
            return rpc != null && PeersByRpc.TryGetValue(rpc, out np) ? np : null;
        }

        internal static NetPeer Find(ZNetPeer peer) { return peer == null ? null : Find(peer.m_rpc); }
    }
}
