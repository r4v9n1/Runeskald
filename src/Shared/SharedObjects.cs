using System;
using System.Collections.Generic;
using System.Reflection;
using Runeskald.Pure;
using UnityEngine;

namespace Runeskald.Shared
{
    /// <summary>
    /// A mod's own check on the owner's side before it gives an object away. <paramref name="view"/> is null when the
    /// owner has no instance of the object loaded (a dedicated server far from it). Return Granted when nothing objects.
    /// </summary>
    public delegate OwnershipResult OwnershipGuard(ZNetView view, ZDO zdo, long fromPeer, long playerId);

    /// <summary>
    /// Safe changes to shared world objects (chests, fireplaces, signs, any object with a ZNetView), the same in single
    /// player, on a host, on a joined client and on a dedicated server. Only the game that owns an object may change it;
    /// RequestOwnership asks the current owner for it the way the game itself does when a chest is opened,
    /// so two games never change one object from the same old data (that loses or duplicates items).
    /// <para>Rule for mods: change an object only inside onGranted, or when <see cref="IsMine"/> is true. Do not call
    /// ZNetView.ClaimOwnership on an object someone else owns.</para>
    /// <para>The owner answers only when it runs Runeskald. Otherwise onRefused gets <see cref="OwnershipResult.NoAnswer"/>
    /// after the time-out; the mod then skips the object or uses its own fallback. The server needs no Runeskald for this:
    /// it forwards the requests like any routed call.</para>
    /// </summary>
    public static class SharedObjects
    {
        public const float DefaultTimeoutSeconds = 3f;
        private const string RpcRequest = "Runeskald.Own.Request";
        private const string RpcReply = "Runeskald.Own.Reply";
        private const string RpcOwnerMessage = "Runeskald.Own.Message";

        private static OwnershipProtocol _protocol;
        private static GameWorld _world;
        private static ZRoutedRpc _registeredOn;
        private static readonly List<KeyValuePair<string, OwnershipGuard>> Guards = new List<KeyValuePair<string, OwnershipGuard>>();
        private static readonly Dictionary<string, Action<ZNetView, ZDO, long, ZPackage>> OwnerMessages = new Dictionary<string, Action<ZNetView, ZDO, long, ZPackage>>();
        private static MethodInfo _containerCheckAccess;
        private static readonly OwnerMessageQueue<WaitingMessage> Waiting = new OwnerMessageQueue<WaitingMessage>();
        private static readonly List<OwnershipSet> Sets = new List<OwnershipSet>();
        private static long _nextHolder = 1; // 0 = holds placed with Hold

        /// <summary>A message for an owner that waits for this game to become the owner.</summary>
        private struct WaitingMessage
        {
            public string Name;
            public long From;
            public ZPackage Data;
        }

        /// <summary>True while a session runs and the ownership requests are wired up.</summary>
        public static bool IsReady { get { return _protocol != null && _registeredOn != null && _registeredOn == ZRoutedRpc.instance; } }

        /// <summary>Open requests (for diagnostics).</summary>
        public static int PendingRequests { get { return _protocol == null ? 0 : _protocol.PendingCount; } }

        /// <summary>Objects this game holds now (for the support report).</summary>
        internal static int HoldCount { get { return _protocol == null ? 0 : _protocol.HoldCount(Now()); } }

        /// <summary>Finished requests by result since the session started (for the support report); null outside a session.</summary>
        internal static long[] ResultCounts { get { return _protocol == null ? null : _protocol.ResultCounts; } }

        /// <summary>True when this game owns the object now, so it may change it.</summary>
        public static bool IsMine(ZNetView view)
        {
            return view != null && view.IsValid() && view.IsOwner();
        }

        /// <summary>
        /// Asks for an object so this game may change it. Exactly one callback runs: onGranted at once when this game owns
        /// it or nobody does, later when the owner hands it over (its latest data has then arrived); onRefused with the
        /// reason otherwise. Callbacks run on the main thread; check the object again inside them, it may be gone.
        /// </summary>
        public static void RequestOwnership(ZNetView view, Action onGranted, Action<OwnershipResult> onRefused = null, float timeoutSeconds = DefaultTimeoutSeconds)
        {
            if (view == null || !view.IsValid()) { Refuse(onRefused, OwnershipResult.Gone); return; }
            RequestOwnership(view.GetZDO().m_uid, onGranted, onRefused, timeoutSeconds);
        }

        /// <summary>The same by object id, for objects this game knows but has no instance of.</summary>
        public static void RequestOwnership(ZDOID id, Action onGranted, Action<OwnershipResult> onRefused = null, float timeoutSeconds = DefaultTimeoutSeconds)
        {
            if (!EnsureWired()) { Refuse(onRefused, OwnershipResult.Ended); return; }
            _protocol.Request(Key(id), LocalPlayerId(), Now(), timeoutSeconds, onGranted, onRefused);
        }

        /// <summary>
        /// Asks for several objects at once (for example every chest a sort wants to fill). onDone runs exactly once, on the
        /// main thread, after every object is answered: granted, refused, or timed out (NoAnswer). Objects this game owns or
        /// nobody owns are granted at once; if all are, onDone runs before this returns. Null or invalid views count as Gone;
        /// the same object given twice is asked once and listed once. Change the granted objects only inside onDone or while
        /// <see cref="IsMine"/> is true: nothing keeps an object granted early while the batch waits for slower answers.
        /// </summary>
        public static void RequestOwnershipAll(IList<ZNetView> views, Action<OwnershipBatchResult> onDone, float timeoutSeconds = DefaultTimeoutSeconds)
        {
            var slots = new List<ZNetView>();
            var valid = new List<bool>();
            var seen = new HashSet<ZDOID>();
            if (views != null)
            {
                foreach (var v in views)
                {
                    bool ok = v != null && v.IsValid() && v.GetZDO() != null;
                    if (ok && !seen.Add(v.GetZDO().m_uid)) continue;
                    slots.Add(v);
                    valid.Add(ok);
                }
            }
            var batch = new OwnershipBatch(slots.Count, (granted, refused) =>
            {
                if (onDone == null) return;
                var result = new OwnershipBatchResult();
                foreach (int i in granted) result.GrantedList.Add(slots[i]);
                foreach (var r in refused) result.RefusedList.Add(new KeyValuePair<ZNetView, OwnershipResult>(slots[r.Key], r.Value));
                onDone(result);
            });
            batch.CallbackError = e => Core.Log.Error("An ownership callback of a mod threw: " + e);
            for (int i = 0; i < slots.Count; i++)
            {
                int index = i;
                if (!valid[index]) { batch.Answer(index, OwnershipResult.Gone); continue; }
                RequestOwnership(slots[index], () => batch.Answer(index, OwnershipResult.Granted), r => batch.Answer(index, r), timeoutSeconds);
            }
            batch.Seal();
        }

        /// <summary>
        /// Keeps an object this game owns for its own change (at most 10 s): other games' requests get Held meanwhile.
        /// Use it around a change that spans frames. False when this game does not own it.
        /// </summary>
        public static bool Hold(ZNetView view, float seconds)
        {
            return IsMine(view) && EnsureWired() && _protocol.Hold(Key(view.GetZDO().m_uid), Now(), seconds);
        }

        /// <summary>Ends the hold placed with <see cref="Hold"/>. Keeps of an <see cref="OwnershipSet"/> are not affected.</summary>
        public static void Release(ZNetView view)
        {
            if (_protocol != null && view != null && view.IsValid()) _protocol.Release(Key(view.GetZDO().m_uid));
        }

        /// <summary>
        /// Adds a check the owner runs before giving any object away (for example: a fireplace mid-refuel). Built in:
        /// a chest someone has open is InUse, a chest the asking player may not open is NoAccess. One guard per name;
        /// adding the same name again replaces it.
        /// </summary>
        public static void AddGuard(string name, OwnershipGuard guard)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("A guard needs a name (the mod's GUID).", "name");
            if (guard == null) throw new ArgumentNullException("guard");
            RemoveGuard(name);
            Guards.Add(new KeyValuePair<string, OwnershipGuard>(name, guard));
        }

        public static void RemoveGuard(string name)
        {
            Guards.RemoveAll(g => g.Key == name);
        }

        /// <summary>
        /// Handles messages sent with <see cref="SendToOwner"/> under <paramref name="name"/>. The handler runs only on the
        /// object's current owner; view is null when that owner has no instance loaded. A message that reaches a game which
        /// just gave the object away follows it to the new owner (at most 2 hops) and waits up to 3 s for the hand-over data;
        /// after that it is dropped with a warning. <c>sender</c> is the game that called SendToOwner, also after forwarding.
        /// </summary>
        public static void RegisterOwnerMessage(string name, Action<ZNetView, ZDO, long, ZPackage> handler)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("A message needs a name.", "name");
            if (handler == null) throw new ArgumentNullException("handler");
            OwnerMessages[name] = handler;
        }

        /// <summary>
        /// Sends a message to whoever owns the object now (the game that may change it), for requests a mod wants the
        /// owner to carry out itself. False when the object is unknown or nobody owns it. The owner must run Runeskald and
        /// the mod that registered the name. When this game is the owner, the handler runs before SendToOwner returns. A
        /// message that reaches a game which just gave the object away follows it to the new owner (at most 2 hops) and
        /// waits up to 3 s for the hand-over data.
        /// </summary>
        public static bool SendToOwner(ZDOID id, string name, ZPackage data)
        {
            if (!EnsureWired() || ZDOMan.instance == null) return false;
            ZDO zdo = ZDOMan.instance.GetZDO(id);
            if (zdo == null) return false;
            long owner = zdo.GetOwner();
            if (owner == 0L) return false;
            var pkg = new ZPackage();
            pkg.Write(id);
            pkg.Write(name ?? "");
            pkg.Write(0L); // origin: 0 = the routed sender
            pkg.Write(0);  // hops
            pkg.Write(data ?? new ZPackage());
            ZRoutedRpc.instance.InvokeRoutedRPC(owner, RpcOwnerMessage, pkg);
            return true;
        }

        internal static long NewHolder() { return _nextHolder++; }

        /// <summary>A keep of one holder (an ownership set) on an object this game owns.</summary>
        internal static bool HoldKey(ObjectKey key, long holder, float seconds)
        {
            return EnsureWired() && _protocol.Hold(key, holder, Now(), seconds);
        }

        internal static void ReleaseHolder(long holder)
        {
            if (_protocol != null) _protocol.ReleaseHolder(holder);
        }

        internal static void AddSet(OwnershipSet set)
        {
            if (set != null && !Sets.Contains(set)) Sets.Add(set);
        }

        internal static void RemoveSet(OwnershipSet set)
        {
            Sets.Remove(set);
        }

        internal static bool IsOwnerKey(ObjectKey key)
        {
            ZDO zdo = ZDOMan.instance == null ? null : ZDOMan.instance.GetZDO(Id(key));
            return zdo != null && zdo.IsOwner();
        }

        internal static ObjectKey KeyOf(ZDOID id) { return Key(id); }
        internal static ZDOID IdOf(ObjectKey key) { return Id(key); }
        internal static float Clock() { return Now(); }

        internal static void Init()
        {
            Session.Started += kind => { Reset(OwnershipResult.Ended); EnsureWired(); };
            Session.Ended += () => Reset(OwnershipResult.Ended);
        }

        internal static void Tick()
        {
            if (_protocol == null) { if (Session.IsActive) EnsureWired(); return; }
            if (_registeredOn != null && _registeredOn != ZRoutedRpc.instance) { Reset(OwnershipResult.Ended); return; }
            try { _protocol.Tick(Now()); }
            catch (Exception e) { Core.Log.WarnOnce("Shared.Tick", "Ownership requests: " + e); }
            try { TickWaiting(); }
            catch (Exception e) { Core.Log.WarnOnce("Shared.Waiting", "Waiting owner messages: " + e); }
            if (Sets.Count == 0) return;
            foreach (var set in Sets.ToArray())
            {
                try { set.Tick(Now()); }
                catch (Exception e) { Core.Log.WarnOnce("Shared.Set." + set.Name, "Ownership set '" + set.Name + "': " + e); }
            }
        }

        private static void Reset(OwnershipResult why)
        {
            var old = _protocol;
            _protocol = null;
            _registeredOn = null;
            Waiting.Clear();
            if (old != null) old.Reset(why);
            foreach (var set in Sets.ToArray()) set.OnSessionReset();
        }

        private static void TickWaiting()
        {
            if (Waiting.Count == 0 || _world == null) return;
            var world = _world;
            Waiting.Tick(Now(), world.Exists, world.IsOwner, world.OwnerOf, world.LocalPeer,
                (key, m) => Deliver(key, m.Name, m.From, m.Data),
                (key, m, owner, hops) => Forward(owner, Id(key), m.Name, m.From, hops, m.Data),
                (key, m) => Core.Log.WarnOnce("Shared.MessageDropped." + m.Name, "Owner message '" + m.Name + "' for " + Id(key) + " dropped: no game took the object within 3 s."));
        }

        private static void Deliver(ObjectKey key, string name, long from, ZPackage data)
        {
            Action<ZNetView, ZDO, long, ZPackage> handler;
            if (!OwnerMessages.TryGetValue(name, out handler)) return;
            ZDO zdo = ZDOMan.instance == null ? null : ZDOMan.instance.GetZDO(Id(key));
            if (zdo == null || !zdo.IsOwner()) return;
            try { handler(FindView(zdo), zdo, from, data); }
            catch (Exception e) { Core.Log.WarnOnce("Shared.Message." + name, "Owner message '" + name + "' from " + from + " failed: " + e); }
        }

        private static void Forward(long owner, ZDOID id, string name, long from, int hops, ZPackage data)
        {
            if (ZRoutedRpc.instance == null) return;
            var pkg = new ZPackage();
            pkg.Write(id);
            pkg.Write(name);
            pkg.Write(from);
            pkg.Write(hops);
            pkg.Write(data ?? new ZPackage());
            ZRoutedRpc.instance.InvokeRoutedRPC(owner, RpcOwnerMessage, pkg);
        }

        private static bool EnsureWired()
        {
            var rpc = ZRoutedRpc.instance;
            if (rpc == null || ZDOMan.instance == null) return false;
            if (_protocol != null && _registeredOn == rpc) return true;
            Reset(OwnershipResult.Ended);
            _world = new GameWorld();
            _protocol = new OwnershipProtocol(_world);
            _protocol.CallbackError = e => Core.Log.Error("An ownership callback of a mod threw: " + e);
            rpc.Register<ZPackage>(RpcRequest, OnRequestRpc);
            rpc.Register<ZPackage>(RpcReply, OnReplyRpc);
            rpc.Register<ZPackage>(RpcOwnerMessage, OnOwnerMessageRpc);
            _registeredOn = rpc;
            return true;
        }

        private static void OnRequestRpc(long sender, ZPackage pkg)
        {
            if (_protocol == null) return;
            try
            {
                ZDOID id = pkg.ReadZDOID();
                long playerId = pkg.ReadLong();
                long requestId = pkg.ReadLong();
                _protocol.OnRequest(sender, Key(id), playerId, requestId, Now());
            }
            catch (Exception e) { Core.Log.WarnOnce("Shared.Request", "Bad ownership request from " + sender + ": " + e.Message); }
        }

        private static void OnReplyRpc(long sender, ZPackage pkg)
        {
            if (_protocol == null) return;
            try
            {
                long requestId = pkg.ReadLong();
                int result = pkg.ReadInt();
                if (!Enum.IsDefined(typeof(OwnershipResult), result)) return;
                _protocol.OnReply(sender, requestId, (OwnershipResult)result, Now());
            }
            catch (Exception e) { Core.Log.WarnOnce("Shared.Reply", "Bad ownership reply from " + sender + ": " + e.Message); }
        }

        private static void OnOwnerMessageRpc(long sender, ZPackage pkg)
        {
            try
            {
                ZDOID id = pkg.ReadZDOID();
                string name = pkg.ReadString();
                long origin = pkg.ReadLong();
                int hops = pkg.ReadInt();
                ZPackage data = pkg.ReadPackage();
                if (!OwnerMessages.ContainsKey(name)) return;
                long from = origin != 0L ? origin : sender;
                ZDO zdo = ZDOMan.instance == null ? null : ZDOMan.instance.GetZDO(id);
                bool exists = zdo != null;
                bool isOwner = exists && zdo.IsOwner();
                long owner = exists ? zdo.GetOwner() : 0L;
                switch (OwnerMessageRules.Decide(exists, isOwner, owner, ZDOMan.GetSessionID(), sender, hops))
                {
                    case OwnerMessageAction.Deliver:
                        Deliver(Key(id), name, from, data);
                        break;
                    case OwnerMessageAction.Forward:
                        Forward(owner, id, name, from, hops + 1, data);
                        break;
                    case OwnerMessageAction.Wait:
                        if (!Waiting.Add(Key(id), new WaitingMessage { Name = name, From = from, Data = data }, hops, sender, Now()))
                            Core.Log.WarnOnce("Shared.MessageQueueFull", "Owner messages: " + OwnerMessageRules.MaxWaiting + " are already waiting for a hand-over; '" + name + "' for " + id + " dropped.");
                        break;
                }
            }
            catch (Exception e) { Core.Log.WarnOnce("Shared.Message", "Owner message from " + sender + " failed: " + e); }
        }

        private static OwnershipResult CheckGuards(ObjectKey key, long fromPeer, long playerId)
        {
            ZDO zdo = ZDOMan.instance.GetZDO(Id(key));
            if (zdo == null) return OwnershipResult.Gone;
            ZNetView view = FindView(zdo);
            OwnershipResult built = ContainerGuard(view, fromPeer, playerId);
            if (built != OwnershipResult.Granted) return built;
            foreach (var g in Guards.ToArray())
            {
                OwnershipResult r;
                try { r = g.Value(view, zdo, fromPeer, playerId); }
                catch (Exception e) { Core.Log.WarnOnce("Shared.Guard." + g.Key, "Ownership guard '" + g.Key + "' threw; counted as Refused: " + e); r = OwnershipResult.Refused; }
                if (r != OwnershipResult.Granted) return r == OwnershipResult.NoAnswer ? OwnershipResult.Refused : r;
            }
            return OwnershipResult.Granted;
        }

        /// <summary>
        /// The game's own rules for objects players use: a ship with a player on board and a cart being pulled stay with
        /// their owner (the game moves them on that peer), and so do open chests and chests the player may not open
        /// (Container.RPC_RequestOpen). Ship and cart storage is a Container on a child object that shares the vehicle's
        /// ZNetView (Container.m_rootObjectOverride), so every Container under the view is checked.
        /// </summary>
        private static OwnershipResult ContainerGuard(ZNetView view, long fromPeer, long playerId)
        {
            if (view == null) return OwnershipResult.Granted;
            var ship = view.GetComponent<Ship>();
            if (ship != null && ship.HasPlayerOnboard()) return OwnershipResult.InUse;
            var vagon = view.GetComponent<Vagon>();
            if (vagon != null && vagon.InUse()) return OwnershipResult.InUse;
            var containers = view.GetComponentsInChildren<Container>(true);
            if (containers.Length == 0) return OwnershipResult.Granted;
            if (_containerCheckAccess == null)
                _containerCheckAccess = typeof(Container).GetMethod("CheckAccess", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(long) }, null);
            foreach (var container in containers)
            {
                if (container.IsInUse() || (container.m_wagon != null && container.m_wagon.InUse())) return OwnershipResult.InUse;
                if (_containerCheckAccess == null) { Core.Log.WarnOnce("Shared.CheckAccess", "Container.CheckAccess not found: chest access is not checked."); continue; }
                if (!(bool)_containerCheckAccess.Invoke(container, new object[] { playerId })) return OwnershipResult.NoAccess;
            }
            return OwnershipResult.Granted;
        }

        private static ZNetView FindView(ZDO zdo)
        {
            return ZNetScene.instance == null ? null : ZNetScene.instance.FindInstance(zdo);
        }

        private static void Refuse(Action<OwnershipResult> onRefused, OwnershipResult why)
        {
            if (onRefused == null) return;
            try { onRefused(why); }
            catch (Exception e) { Core.Log.Error("An ownership callback of a mod threw: " + e); }
        }

        private static long LocalPlayerId()
        {
            try { return Game.instance != null && Game.instance.GetPlayerProfile() != null ? Game.instance.GetPlayerProfile().GetPlayerID() : 0L; }
            catch (Exception) { return 0L; }
        }

        private static float Now() { return Time.realtimeSinceStartup; }
        private static ObjectKey Key(ZDOID id) { return new ObjectKey(id.UserID, id.ID); }
        private static ZDOID Id(ObjectKey key) { return new ZDOID(key.User, key.Id); }

        private sealed class GameWorld : IOwnershipWorld
        {
            public long LocalPeer { get { return ZDOMan.GetSessionID(); } }
            public bool Exists(ObjectKey key) { return Get(key) != null; }
            public bool IsOwner(ObjectKey key) { var z = Get(key); return z != null && z.IsOwner(); }
            public long OwnerOf(ObjectKey key) { var z = Get(key); return z == null ? 0L : z.GetOwner(); }
            public void Claim(ObjectKey key) { var z = Get(key); if (z != null) z.SetOwner(ZDOMan.GetSessionID()); }

            public void GiveTo(ObjectKey key, long peer)
            {
                var z = Get(key);
                if (z == null) return;
                // The game's order (Container.RPC_RequestOpen): latest data to the new owner first, then the owner change.
                ZDOMan.instance.ForceSendZDO(peer, z.m_uid);
                z.SetOwner(peer);
            }

            public void SendRequest(long toPeer, ObjectKey key, long playerId, long requestId)
            {
                var pkg = new ZPackage();
                pkg.Write(Id(key));
                pkg.Write(playerId);
                pkg.Write(requestId);
                ZRoutedRpc.instance.InvokeRoutedRPC(toPeer, RpcRequest, pkg);
            }

            public void SendReply(long toPeer, long requestId, OwnershipResult result)
            {
                var pkg = new ZPackage();
                pkg.Write(requestId);
                pkg.Write((int)result);
                ZRoutedRpc.instance.InvokeRoutedRPC(toPeer, RpcReply, pkg);
            }

            public OwnershipResult Check(ObjectKey key, long fromPeer, long playerId) { return CheckGuards(key, fromPeer, playerId); }

            private static ZDO Get(ObjectKey key) { return ZDOMan.instance == null ? null : ZDOMan.instance.GetZDO(Id(key)); }
        }
    }
}
