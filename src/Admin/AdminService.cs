using System;
using System.Collections.Generic;
using System.Reflection;
using Runeskald.Compat;
using Runeskald.Core;
using Runeskald.Net;
using Runeskald.Pure;
using Runeskald.Sync;

namespace Runeskald.Admin
{
    /// <summary>
    /// Admin queries to the server over Runeskald's admin channel (the server checks admin on the connection itself).
    /// The same code works in single player and on a host (answered by this process on the next frame). Needs the server's
    /// Runeskald 1.1.0 or newer. Exactly one callback runs per request.
    /// </summary>
    public static class AdminQueries
    {
        internal const string ChannelName = "runeskald/admin";
        /// <summary>Large answers are paced behind game traffic (about 150 KB/s on Steam), so requests wait up to a minute.</summary>
        internal const float TimeoutSeconds = 60f;
        internal const string NoAnswerText = "No answer from the server (timed out or no longer admin)";

        private delegate bool BodyReader<T>(byte[] body, out T value, out string error);

        private static Channel _channel;
        private static MethodInfo _getNetStats;

        internal static void Init()
        {
            // Every process registers the channel: the server answers it, clients ask on it.
            _channel = RuneNet.RegisterRequests(ChannelName, OnRequest, new ChannelOptions
            {
                Direction = ChannelDirection.ClientToServer,
                AdminOnly = true,
                MaxMessageBytes = AdminCodec.ChannelMaxBytes,
            });
            FieldInfo field;
            Type f = typeof(float).MakeByRefType(), i = typeof(int).MakeByRefType();
            var members = new List<MemberInfoCheck>
            {
                MemberInfoCheck.Method(typeof(ZNet), "GetNetStats", new[] { f, f, i, f, f }, out _getNetStats),
                MemberInfoCheck.Field(typeof(TextInput), "m_inputField", out field),
                MemberInfoCheck.Field(typeof(InventoryGui), "m_pvp", out field),
                MemberInfoCheck.Field(typeof(InventoryGui), "m_recipeListScroll", out field),
            };
            if (!Patches.Apply("Admin", new List<PatchSpec>(), members)) _getNetStats = null;
        }

        /// <summary>True when this game may ask the server (admin, in a session, server Runeskald 1.1.0 or newer).</summary>
        public static bool CanQueryServer { get { return _channel != null && CurrentFeatures().QueryServer; } }

        /// <summary>Why <see cref="CanQueryServer"/> is false (empty when it is true).</summary>
        public static string WhyNot
        {
            get
            {
                if (_channel == null) return "the admin channel is not available";
                return CurrentFeatures().Reason;
            }
        }

        /// <summary>The server's versions and every connected player with its mods, admin flag and ping.</summary>
        public static void RequestOverview(Action<ServerOverview> onReply, Action<string> onFail = null)
        {
            Ask<ServerOverview>(AdminRequestKind.Overview, AdminCodec.TryReadOverview, onReply, onFail);
        }

        /// <summary>Every synced config of the server, with values, defaults, ranges and options.</summary>
        public static void RequestConfigView(Action<ConfigView> onReply, Action<string> onFail = null)
        {
            Ask<ConfigView>(AdminRequestKind.ConfigView, AdminCodec.TryReadConfigView, onReply, onFail);
        }

        /// <summary>The server's part of the support report (already cleaned of personal data on the server).</summary>
        public static void RequestServerReport(Action<string> onReply, Action<string> onFail = null)
        {
            Ask<string>(AdminRequestKind.ServerReport, AdminCodec.TryReadText, onReply, onFail);
        }

        internal static AdminFeatures CurrentFeatures()
        {
            bool? serverHas = null;
            SemVer? serverVersion = null;
            if (Session.IsClient && ModCompat.IsServerModsKnown)
            {
                serverHas = ModCompat.ServerRunsRuneskald;
                serverVersion = ModCompat.ServerVersion(RuneskaldPlugin.Guid);
            }
            return AdminRules.Features(Session.Kind, Session.LocalIsAdmin, serverHas, serverVersion);
        }

        private static void Ask<T>(AdminRequestKind kind, BodyReader<T> reader, Action<T> onReply, Action<string> onFail)
        {
            if (onReply == null) throw new ArgumentNullException("onReply");
            var features = CurrentFeatures();
            if (_channel == null || !features.QueryServer)
            {
                Fail(onFail, _channel == null ? "the admin channel is not available" : features.Reason);
                return;
            }
            _channel.RequestFromServer(new ZPackage(AdminCodec.WriteRequest(kind)), (from, reply) =>
            {
                AdminReplyStatus status; byte[] body; string error;
                if (!AdminCodec.TryReadReply(reply.GetArray(), kind, out status, out body, out error)) { Fail(onFail, "unreadable answer from the server: " + error); return; }
                if (status != AdminReplyStatus.Ok) { Fail(onFail, "the server answered " + status); return; }
                T value;
                if (!reader(body, out value, out error)) { Fail(onFail, "unreadable answer from the server: " + error); return; }
                try { onReply(value); }
                catch (Exception e) { Log.Error("An admin " + kind + " answer handler failed: " + e); }
            }, () => Fail(onFail, NoAnswerText), TimeoutSeconds);
        }

        private static void Fail(Action<string> onFail, string reason)
        {
            if (onFail == null) { Log.Info("Admin request failed: " + reason); return; }
            try { onFail(reason); }
            catch (Exception e) { Log.Error("An admin request failure handler failed: " + e); }
        }

        // ---------------- server side ----------------

        private static ZPackage OnRequest(NetPeer from, ZPackage request)
        {
            if (!Session.IsServer) return null;
            byte protocol, kind; string error;
            if (!AdminCodec.TryReadRequest(request.GetArray(), out protocol, out kind, out error))
            {
                Log.WarnOnce("adminreq:" + from.HostName, "Unreadable admin request from " + from + ": " + error);
                return null;
            }
            if (protocol != AdminCodec.Protocol) return new ZPackage(AdminCodec.WriteReply(kind, AdminReplyStatus.BadProtocol, null));
            if (!AdminCodec.IsKnownKind(kind)) return new ZPackage(AdminCodec.WriteReply(kind, AdminReplyStatus.UnknownKind, null));
            try
            {
                byte[] body;
                switch ((AdminRequestKind)kind)
                {
                    case AdminRequestKind.Overview: body = AdminCodec.WriteOverview(BuildOverview()); break;
                    case AdminRequestKind.ConfigView: body = AdminCodec.WriteConfigView(ConfigSync.BuildView()); break;
                    default: body = AdminCodec.WriteText(RuneskaldReport.BuildServerPart()); break;
                }
                return new ZPackage(AdminCodec.WriteReply(kind, AdminReplyStatus.Ok, body));
            }
            catch (Exception e)
            {
                Log.Error("Admin request " + (AdminRequestKind)kind + " from " + from + " failed: " + e);
                return null;
            }
        }

        /// <summary>Row 0 is this process, then the connected players in connection order. No host names or platform ids.</summary>
        internal static ServerOverview BuildOverview()
        {
            var own = SemVer.Parse(RuneskaldPlugin.Version);
            var o = new ServerOverview
            {
                Runeskald = own,
                GameVersion = GameVersionText(),
                BuiltNetworkVersion = global::Version.c_networkVersion,
                ServerKind = Session.Kind,
            };
            o.Peers.Add(new PeerSummary
            {
                Number = 0,
                PlayerName = Session.HasLocalPlayer ? LocalPlayerName() : "server",
                IsServerProcess = true,
                IsLocalPlayerOfServer = Session.HasLocalPlayer,
                IsAdmin = true,
                HasRuneskald = true,
                RuneskaldVersion = own,
                PingMs = 0,
                Mods = new List<ModInfo>(ModCompat.LocalMods),
            });
            foreach (var p in ConnectedClients())
            {
                o.Peers.Add(new PeerSummary
                {
                    Number = p.ConnectOrder,
                    PlayerName = p.PlayerName ?? "",
                    IsAdmin = p.IsAdmin,
                    HasRuneskald = ModCompat.ClientHasRuneskald(p),
                    RuneskaldVersion = ModCompat.ClientRuneskaldVersion(p),
                    PingMs = Ping(p),
                    Mods = new List<ModInfo>(ModCompat.ClientMods(p)),
                });
            }
            return o;
        }

        /// <summary>Server: the remote clients the game accepted, in connection order.</summary>
        internal static List<NetPeer> ConnectedClients()
        {
            var list = new List<NetPeer>();
            foreach (var p in RuneNet.Peers)
                if (!p.IsLocal && !p.IsServer && p.IsConnected && p.Peer.IsReady()) list.Add(p);
            list.Sort((a, b) => a.ConnectOrder.CompareTo(b.ConnectOrder));
            return list;
        }

        internal static string GameVersionText()
        {
            try { return global::Version.CurrentVersion.ToString(); }
            catch (Exception) { return "unknown"; }
        }

        internal static string LocalPlayerName()
        {
            try
            {
                var p = Player.m_localPlayer;
                if (p != null) return p.GetPlayerName();
                var game = Game.instance;
                if (game != null && game.GetPlayerProfile() != null) return game.GetPlayerProfile().GetName();
            }
            catch (Exception) { }
            return "local";
        }

        private static int Ping(NetPeer p)
        {
            try
            {
                if (p.Peer == null || p.Peer.m_socket == null) return -1;
                float lq, rq, outB, inB; int ping;
                p.Peer.m_socket.GetConnectionQuality(out lq, out rq, out ping, out outB, out inB);
                return ping;
            }
            catch (Exception) { return -1; }
        }

        /// <summary>The game's own network numbers (ZNet.GetNetStats); false when not available.</summary>
        internal static bool TryGetNetStats(out float localQuality, out float remoteQuality, out int ping, out float outBytesPerSecond, out float inBytesPerSecond)
        {
            localQuality = remoteQuality = outBytesPerSecond = inBytesPerSecond = 0f; ping = 0;
            var znet = ZNet.instance;
            if (_getNetStats == null || znet == null) return false;
            try
            {
                var args = new object[] { 0f, 0f, 0, 0f, 0f };
                _getNetStats.Invoke(znet, args);
                localQuality = (float)args[0]; remoteQuality = (float)args[1]; ping = (int)args[2];
                outBytesPerSecond = (float)args[3]; inBytesPerSecond = (float)args[4];
                return true;
            }
            catch (Exception) { return false; }
        }
    }
}
