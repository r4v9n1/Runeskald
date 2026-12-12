using System;
using System.Collections.Generic;
using Runeskald.Pure;
using UnityEngine;
using UnityEngine.Rendering;

namespace Runeskald
{
    /// <summary>
    /// The current game session: single player, host, client or dedicated server, whether the local player is admin, and
    /// events for its start, the local player's first spawn and its end. Every Runeskald module uses this, so features
    /// behave the same in single player, on a hosting client and on a joined client.
    /// </summary>
    public static class Session
    {
        private static SessionKind _kind = SessionKind.None;
        private static bool _spawned;

        /// <summary>A session started (the world scene's network object exists). Argument: the session kind.</summary>
        public static event Action<SessionKind> Started;
        /// <summary>The local player spawned for the first time in this session (never on a dedicated server).</summary>
        public static event Action LocalPlayerSpawned;
        /// <summary>The session ended (back to the main menu or quitting).</summary>
        public static event Action Ended;

        /// <summary>The current session kind; <see cref="SessionKind.None"/> in the main menu.</summary>
        public static SessionKind Kind { get { return _kind; } }

        public static bool IsActive { get { return _kind != SessionKind.None; } }
        public static bool IsSinglePlayer { get { return _kind == SessionKind.SinglePlayer; } }
        public static bool IsHost { get { return _kind == SessionKind.Host; } }
        public static bool IsClient { get { return _kind == SessionKind.Client; } }
        public static bool IsDedicatedServer { get { return _kind == SessionKind.DedicatedServer; } }

        /// <summary>True on single player, a host and a dedicated server: this process decides.</summary>
        public static bool IsServer { get { return SessionRules.IsServer(_kind); } }

        /// <summary>True on single player, a host and a client: this process has its own player.</summary>
        public static bool HasLocalPlayer { get { return SessionRules.HasLocalPlayer(_kind); } }

        /// <summary>True when the local player spawned in this session.</summary>
        public static bool LocalPlayerHasSpawned { get { return _spawned; } }

        /// <summary>
        /// Whether the local player may do admin things: always on single player and a host; on a client, when the
        /// server's admin list holds this player. Servers must still check admin on every request they receive.
        /// </summary>
        public static bool LocalIsAdmin
        {
            get
            {
                if (IsServer) return true;
                var znet = ZNet.instance;
                if (znet == null) return false;
                try
                {
                    if (znet.LocalPlayerIsAdminOrHost()) return true;
                    // The server also accepts a bare Steam number in adminlist.txt; the game's client check does not.
                    var id = UserInfo.GetLocalUser().UserId;
                    return id.IsValid && AdminRules.AdminListHas(znet.GetAdminList(), id.m_platform.ToString(), id.m_userID, id.ToString());
                }
                catch (Exception) { return false; }
            }
        }

        /// <summary>True when this process has no graphics (a dedicated server). The game's own IsDedicated is not reliable.</summary>
        public static bool IsHeadless
        {
            get { return SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null || Application.isBatchMode; }
        }

        internal static void Init()
        {
            var specs = new List<Core.PatchSpec>
            {
                Core.PatchSpec.Of(typeof(ZNet), "Awake", null, Core.PatchKind.Postfix, typeof(Session), nameof(ZNetAwakePostfix), HarmonyLib.Priority.First),
                Core.PatchSpec.Of(typeof(ZNet), "OnDestroy", null, Core.PatchKind.Postfix, typeof(Session), nameof(ZNetDestroyPostfix), HarmonyLib.Priority.Last),
            };
            if (!Core.Patches.Apply("Session", specs)) return;
            Game.m_playerInitialSpawn += OnPlayerInitialSpawn;
        }

        private static void ZNetAwakePostfix(ZNet __instance)
        {
            bool openServer = false;
            try { openServer = ZNet.IsOpenServer(); } catch (Exception) { }
            _kind = SessionRules.Decide(__instance != null, __instance != null && __instance.IsServer(), openServer, IsHeadless);
            _spawned = false;
            Core.Log.Info("Session started: " + _kind + ".");
            // Library modules first, in a fixed order, then mods.
            // Each step on its own: one failing step is reported and the others, and the Started event, still run.
            Step("network", Net.RuneNet.OnSessionStarted);
            Step("mod compatibility", Compat.ModCompat.OnSessionStarted);
            Step("config sync", Sync.ConfigSync.OnSessionStarted);
            // Server stores load their saved values and are Ready before mods see Started.
            Step("synced state", State.SyncedState.OnSessionStarted);
            Core.SafeEvents.Invoke(Started, _kind, "Session.Started");
        }

        private static void Step(string what, Action step)
        {
            try { step(); }
            catch (Exception e) { Core.Log.Error("Session start step '" + what + "' failed; the other steps still run: " + e); }
        }

        private static void OnPlayerInitialSpawn()
        {
            if (_spawned) return;
            _spawned = true;
            Step("config sync spawn", Sync.ConfigSync.OnLocalPlayerSpawned);
            Core.SafeEvents.Invoke(LocalPlayerSpawned, "Session.LocalPlayerSpawned");
        }

        private static void ZNetDestroyPostfix()
        {
            if (_kind == SessionKind.None) return;
            Core.SafeEvents.Invoke(Ended, "Session.Ended");
            Core.Log.Info("Session ended: " + _kind + ".");
            _kind = SessionKind.None;
            _spawned = false;
        }
    }
}
