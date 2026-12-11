using System.Collections.Generic;
using Runeskald.Pure;
using UnityEngine;

namespace Runeskald.Net
{
    /// <summary>
    /// The other end of one connection. Identity comes from the connection itself (socket host name and the game's peer),
    /// never from a field inside a message, so a client cannot pose as the server, an admin or another player.
    /// On single player and a host, <see cref="RuneNet.LocalPeer"/> stands for this process itself: messages between the
    /// local player and the local server pass through it, with the same checks, on the next frame.
    /// </summary>
    public sealed class NetPeer
    {
        internal readonly ZNetPeer Peer;
        internal readonly Reassembler Reassembler;
        internal readonly TokenBucket Inbound;
        internal readonly Queue<byte[]> Outbox = new Queue<byte[]>();
        internal long OutboxBytes;
        internal bool Closed;
        internal readonly TrafficCounter Traffic = new TrafficCounter();
        /// <summary>Server: the order in which this connection came (1, 2, ...); the report and the panel number clients by it.</summary>
        internal int ConnectOrder;
        private readonly bool _local;

        internal NetPeer(ZNetPeer peer, WireLimits limits, double now)
        {
            Peer = peer;
            Reassembler = new Reassembler(limits);
            Inbound = new TokenBucket(RuneNet.InboundBytesPerSecond, RuneNet.InboundBurstBytes, now);
        }

        private NetPeer()
        {
            _local = true;
        }

        internal static NetPeer CreateLocal() { return new NetPeer(); }

        /// <summary>True for <see cref="RuneNet.LocalPeer"/>: this process on single player or a host.</summary>
        public bool IsLocal { get { return _local; } }

        /// <summary>The game's id for this peer (0 until the game handshake finished). The local peer has this process's own id.</summary>
        public long Uid
        {
            get
            {
                if (_local) { try { return ZNet.GetUID(); } catch (System.Exception) { return 0; } }
                return Peer.m_uid;
            }
        }

        /// <summary>The platform id of the connection (Steam id or PlayFab id); this is what the admin list holds. Empty for the local peer.</summary>
        public string HostName { get { return _local || Peer.m_socket == null ? "" : Peer.m_socket.GetHostName(); } }

        public string PlayerName
        {
            get
            {
                if (!_local) return Peer.m_playerName;
                var p = Player.m_localPlayer;
                return p != null ? p.GetPlayerName() : "local";
            }
        }

        /// <summary>
        /// True when the other end is the server (seen from a client). The local peer is the server's own process, so it is
        /// true for it too: messages from the local server to the local player are server messages.
        /// </summary>
        public bool IsServer { get { return _local || Peer.m_server; } }

        /// <summary>
        /// Server side: whether this client is on the server's admin list, checked against the connection's own platform id.
        /// The local peer (single player or the host) is always admin. Always false for remote peers seen from a client.
        /// </summary>
        public bool IsAdmin
        {
            get
            {
                if (_local) return true;
                var znet = ZNet.instance;
                return znet != null && znet.IsServer() && !string.IsNullOrEmpty(HostName) && znet.IsAdmin(HostName);
            }
        }

        public bool IsConnected
        {
            get
            {
                if (_local) return !Closed;
                return !Closed && Peer.m_rpc != null && Peer.m_rpc.IsConnected();
            }
        }

        /// <summary>Messages and bytes this connection sent and received through Runeskald, refusals, and what still waits.</summary>
        public NetPeerStats Stats
        {
            get
            {
                return new NetPeerStats
                {
                    MessagesSent = Traffic.MessagesSent,
                    BytesSent = Traffic.BytesSent,
                    MessagesReceived = Traffic.MessagesReceived,
                    BytesReceived = Traffic.BytesReceived,
                    Refused = Traffic.Refused,
                    OutboxBytes = OutboxBytes,
                    PendingMessages = Reassembler == null ? 0 : Reassembler.PendingMessages,
                    PendingBytes = Reassembler == null ? 0 : Reassembler.PendingBytes,
                };
            }
        }

        public override string ToString()
        {
            if (_local) return PlayerName + " (local)";
            return (string.IsNullOrEmpty(PlayerName) ? "peer" : PlayerName) + " (" + (IsServer ? "server" : HostName) + ")";
        }

        internal static double Now { get { return Time.realtimeSinceStartup; } }
    }

    /// <summary>Runeskald traffic of one connection (see <see cref="NetPeer.Stats"/>). Counts start when the connection does.</summary>
    public struct NetPeerStats
    {
        /// <summary>Messages sent to this connection.</summary>
        public long MessagesSent;
        /// <summary>Bytes of those messages (before framing and compression).</summary>
        public long BytesSent;
        /// <summary>Whole messages received from this connection.</summary>
        public long MessagesReceived;
        /// <summary>Bytes of those messages.</summary>
        public long BytesReceived;
        /// <summary>Frames or messages from this connection that were refused (rate, size, unknown channel, direction, admin).</summary>
        public long Refused;
        /// <summary>Frame bytes waiting in the paced send queue.</summary>
        public long OutboxBytes;
        /// <summary>Messages from this connection still being rebuilt from their frames.</summary>
        public int PendingMessages;
        /// <summary>Bytes buffered for those messages.</summary>
        public long PendingBytes;
    }
}
