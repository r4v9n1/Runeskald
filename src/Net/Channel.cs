using System;
using System.Collections.Generic;
using Runeskald.Core;
using Runeskald.Pure;

namespace Runeskald.Net
{
    /// <summary>A named message channel. Get one from <see cref="RuneNet.Register"/>.</summary>
    public sealed class Channel
    {
        private sealed class PendingRequest
        {
            public NetPeer To;
            public Action<NetPeer, ZPackage> OnReply;
            public Action OnFail;
            public double Deadline;
        }

        public readonly string Name;
        public readonly int Hash;
        public readonly ChannelOptions Options;
        private readonly MessageHandler _handler;
        private readonly RequestHandler _requestHandler;
        private readonly Dictionary<uint, PendingRequest> _requests = new Dictionary<uint, PendingRequest>();
        private uint _nextCorrelation = 1;

        internal Channel(string name, ChannelOptions options, MessageHandler handler, RequestHandler requestHandler)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("Channel name is empty");
            Name = name;
            Hash = Wire.ChannelHash(name);
            Options = options;
            _handler = handler;
            _requestHandler = requestHandler;
        }

        /// <summary>
        /// Sends to one connection. <paramref name="immediate"/> skips the paced queue (use for small, order-critical messages).
        /// Sending to <see cref="RuneNet.LocalPeer"/> from the server reaches the local player on the next frame.
        /// </summary>
        public void Send(NetPeer to, ZPackage message, bool immediate = false)
        {
            CheckSize(message);
            RuneNet.Send(to, Hash, 0, FrameFlags.None, Bytes(message), immediate, toServer: false);
        }

        /// <summary>
        /// Sends to the server. On a client it goes over the connection; on single player, a host or a dedicated server it is
        /// handled by this process on the next frame, with <see cref="RuneNet.LocalPeer"/> as the sender. Does nothing when
        /// a client is not connected. On a client, <see cref="Session.Started"/> comes before the connection exists: send
        /// from <see cref="Runeskald.Compat.ModCompat.ServerModsKnown"/> on (a dropped send is logged once per channel).
        /// </summary>
        public void SendToServer(ZPackage message, bool immediate = false)
        {
            var server = RuneNet.ServerPeer;
            if (server == null) { WarnNoServer(); return; }
            CheckSize(message);
            RuneNet.Send(server, Hash, 0, FrameFlags.None, Bytes(message), immediate, toServer: true);
        }

        /// <summary>
        /// Server: sends to every connected client except <paramref name="except"/>, and, on single player or a host, to the
        /// local player too (on the next frame). Use <see cref="BroadcastToRemote"/> to leave the local player out.
        /// </summary>
        public void Broadcast(ZPackage message, NetPeer except = null, bool immediate = false)
        {
            BroadcastToRemote(message, except, immediate);
            var local = RuneNet.LocalPeer;
            if (local != null && local != except && Session.HasLocalPlayer && Options.Direction != ChannelDirection.ClientToServer)
                RuneNet.Send(local, Hash, 0, FrameFlags.None, Bytes(message), immediate, toServer: false);
        }

        /// <summary>Server: sends to every connected remote client except <paramref name="except"/>, never to the local player.</summary>
        public void BroadcastToRemote(ZPackage message, NetPeer except = null, bool immediate = false)
        {
            CheckSize(message);
            byte[] bytes = Bytes(message);
            foreach (var p in new List<NetPeer>(RuneNet.Peers))
                if (p != except && !p.IsServer && p.IsConnected) RuneNet.Send(p, Hash, 0, FrameFlags.None, bytes, immediate);
        }

        /// <summary>
        /// Sends a request on a channel registered with <see cref="RuneNet.RegisterRequests"/>. Exactly one of the callbacks runs:
        /// <paramref name="onReply"/> with the answer, or <paramref name="onFail"/> on time-out or disconnect.
        /// </summary>
        public void Request(NetPeer to, ZPackage request, Action<NetPeer, ZPackage> onReply, Action onFail = null, float timeoutSeconds = 15f)
        {
            if (onReply == null) throw new ArgumentNullException("onReply");
            CheckSize(request);
            if (to == null || !to.IsConnected) { if (onFail != null) SafeInvoke(onFail); return; }
            uint corr = _nextCorrelation++;
            if (_nextCorrelation == 0) _nextCorrelation = 1;
            _requests[corr] = new PendingRequest { To = to, OnReply = onReply, OnFail = onFail, Deadline = NetPeer.Now + Math.Max(1f, timeoutSeconds) };
            // A request to the local peer is a request from the local player to the local server.
            RuneNet.Send(to, Hash, corr, FrameFlags.Request, Bytes(request), false, toServer: to.IsLocal);
        }

        /// <summary>
        /// Sends a request to the server (over the connection, or to this process on single player and a host). On a client
        /// before the connection exists (<see cref="Session.Started"/> comes first) onFail runs at once: ask from
        /// <see cref="Runeskald.Compat.ModCompat.ServerModsKnown"/> on (a refused request is logged once per channel).
        /// </summary>
        public void RequestFromServer(ZPackage request, Action<NetPeer, ZPackage> onReply, Action onFail = null, float timeoutSeconds = 15f)
        {
            var server = RuneNet.ServerPeer;
            if (server == null) WarnNoServer();
            Request(server, request, onReply, onFail, timeoutSeconds);
        }

        // A mod that talks to the server at Session.Started on a client lost the message without a word.
        private void WarnNoServer()
        {
            if (!Session.IsClient) return;
            Log.WarnOnce("net-noserver:" + Name, "Channel " + Name + ": a message to the server was dropped because this client has no connection to the server (not yet, or not any more). On a client, Session.Started comes before the connection: send from ModCompat.ServerModsKnown on. Logged once per channel.");
        }

        /// <param name="from">The sender.</param>
        /// <param name="m">The message.</param>
        /// <param name="toServer">True when the message is for this process's server side (a client sent it).</param>
        internal void Receive(NetPeer from, WireMessage m, bool toServer)
        {
            // A reply answers a request this side sent to exactly that peer, so it skips the direction rule (a request on a
            // client-to-server channel is answered server-to-client).
            if ((m.Flags & FrameFlags.Response) != 0)
            {
                PendingRequest pr;
                if (!_requests.TryGetValue(m.CorrelationId, out pr) || pr.To != from) return; // late, unknown or from someone else
                int maxReply = Options.MaxMessageBytes > 0 ? Options.MaxMessageBytes : RuneNet.Limits.MaxMessageBytes;
                _requests.Remove(m.CorrelationId);
                if (m.Payload.Length > maxReply)
                {
                    // The request is answered, just not usably: end it now instead of letting the caller wait for its time-out.
                    Log.Warn("Reply on '" + Name + "' from " + from + " is " + m.Payload.Length + " bytes, over " + maxReply + "; the request failed.");
                    if (pr.OnFail != null) SafeInvoke(pr.OnFail);
                    return;
                }
                try { pr.OnReply(from, new ZPackage(m.Payload)); }
                catch (Exception e) { Log.Error("Reply handler of '" + Name + "' failed: " + e); }
                return;
            }

            if (!DirectionAllowed(from, toServer))
            {
                from.Traffic.Refuse();
                Log.WarnOnce("dir:" + Name + ":" + from.HostName, "Dropped a '" + Name + "' message from " + from + ": wrong direction.");
                return;
            }
            if (RuneNet.IsServer && toServer && Options.AdminOnly && !from.IsAdmin)
            {
                from.Traffic.Refuse();
                Log.WarnOnce("admin:" + Name + ":" + from.HostName, "Dropped a '" + Name + "' message from " + from + ": admins only.");
                return;
            }
            int max = Options.MaxMessageBytes > 0 ? Options.MaxMessageBytes : RuneNet.Limits.MaxMessageBytes;
            if (m.Payload.Length > max)
            {
                from.Traffic.Refuse();
                Log.WarnOnce("size:" + Name + ":" + from.HostName, "Dropped a '" + Name + "' message from " + from + ": " + m.Payload.Length + " bytes is over " + max + ".");
                return;
            }

            if ((m.Flags & FrameFlags.Request) != 0)
            {
                if (_requestHandler == null) return;
                ZPackage reply = null;
                try { reply = _requestHandler(from, new ZPackage(m.Payload)); }
                catch (Exception e) { Log.Error("Request handler of '" + Name + "' failed: " + e); }
                if (reply != null) RuneNet.Send(from, Hash, m.CorrelationId, FrameFlags.Response, Bytes(reply), false, toServer: !toServer);
                return;
            }

            if (_handler == null) return;
            try { _handler(from, new ZPackage(m.Payload)); }
            catch (Exception e) { Log.Error("Handler of '" + Name + "' failed on a message from " + from + ": " + e); }
        }

        private bool DirectionAllowed(NetPeer from, bool toServer)
        {
            switch (Options.Direction)
            {
                case ChannelDirection.ClientToServer: return RuneNet.IsServer && toServer;
                case ChannelDirection.ServerToClient: return from.IsServer && !toServer;
                default: return true;
            }
        }

        /// <summary>Requests this side sent on the channel that wait for their answer.</summary>
        internal int PendingCount { get { return _requests.Count; } }

        internal void ExpireRequests(double now)
        {
            if (_requests.Count == 0) return;
            List<uint> late = null;
            foreach (var kv in _requests) if (now > kv.Value.Deadline) (late ?? (late = new List<uint>())).Add(kv.Key);
            if (late == null) return;
            foreach (var id in late) { var pr = _requests[id]; _requests.Remove(id); if (pr.OnFail != null) SafeInvoke(pr.OnFail); }
        }

        internal void FailRequestsOf(NetPeer peer)
        {
            List<uint> ids = null;
            foreach (var kv in _requests) if (kv.Value.To == peer) (ids ?? (ids = new List<uint>())).Add(kv.Key);
            if (ids == null) return;
            foreach (var id in ids) { var pr = _requests[id]; _requests.Remove(id); if (pr.OnFail != null) SafeInvoke(pr.OnFail); }
        }

        internal void FailAllRequests()
        {
            var all = new List<PendingRequest>(_requests.Values);
            _requests.Clear();
            foreach (var pr in all) if (pr.OnFail != null) SafeInvoke(pr.OnFail);
        }

        private void SafeInvoke(Action a)
        {
            try { a(); } catch (Exception e) { Log.Error("Failure callback of '" + Name + "' failed: " + e); }
        }

        private void CheckSize(ZPackage message)
        {
            if (message == null) throw new ArgumentNullException("message");
            int max = Options.MaxMessageBytes > 0 ? Options.MaxMessageBytes : RuneNet.Limits.MaxMessageBytes;
            if (message.Size() > max) throw new ArgumentException("Message on '" + Name + "' is " + message.Size() + " bytes, over the " + max + " byte limit");
        }

        private static byte[] Bytes(ZPackage p)
        {
            byte[] raw = p.GetArray();
            return raw;
        }
    }
}
