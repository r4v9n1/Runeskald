using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using Runeskald.Compat;
using Runeskald.Core;
using Runeskald.Net;
using Runeskald.Pure;

namespace Runeskald.State
{
    /// <summary>
    /// Server side: the store's own check of a player's change, after the ClientWrites rule passed. It sees only real
    /// changes (Unchanged and Conflict are decided first). <paramref name="from"/> is the requesting connection
    /// (<see cref="RuneNet.LocalPeer"/> for the player on single player or a host). A validator that throws refuses the change.
    /// </summary>
    public delegate StateVerdict StateValidator(NetPeer from, StateChange change);

    /// <summary>
    /// Upgrades saved values from an older <see cref="StoreOptions.SchemaVersion"/> in place. Runs on the server for persisted
    /// stores, once per session, before the store is Ready; the upgraded values and the new schema are then saved.
    /// </summary>
    public delegate void StateMigration(int savedVersion, IDictionary<string, string> values);

    /// <summary>How a store behaves. Fixed when the store is first made.</summary>
    public sealed class StoreOptions
    {
        /// <summary>Who may change values with Request (server code may always use Set). Default: AdminOnly.</summary>
        public StateWriteAccess ClientWrites = StateWriteAccess.AdminOnly;
        /// <summary>Optional server-side check of every player's change.</summary>
        public StateValidator Validator;
        /// <summary>
        /// Keep values in the world save (server only; file runeskald_worlds/&lt;world id&gt;/runeskald.state.&lt;id&gt;.kv,
        /// written when the game saves the world).
        /// </summary>
        public bool Persist;
        /// <summary>The version of the saved values' layout (1 or more). Raise it and give <see cref="Migrate"/> when the layout changes.</summary>
        public int SchemaVersion = 1;
        /// <summary>Upgrades values saved under an older <see cref="SchemaVersion"/>. Without it, older saved values are not loaded.</summary>
        public StateMigration Migrate;
        /// <summary>Most entries; 0 = StateLimits.MaxEntries. Lower it for Anyone stores. Above the limit is refused.</summary>
        public int MaxEntries;
        /// <summary>Most bytes (keys, values and 8 per entry); 0 = StateLimits.MaxStoreBytes. Above the limit is refused.</summary>
        public int MaxBytes;
        /// <summary>
        /// Send the values to clients (default true). False keeps a store on the server only, for data players must not see:
        /// clients never receive it and their copy stays empty and not live.
        /// </summary>
        public bool Replicate = true;

        internal StoreOptions Copy()
        {
            return new StoreOptions { ClientWrites = ClientWrites, Validator = Validator, Persist = Persist, SchemaVersion = SchemaVersion, Migrate = Migrate, MaxEntries = MaxEntries, MaxBytes = MaxBytes, Replicate = Replicate };
        }

        internal bool SameAs(StoreOptions o)
        {
            return o != null && ClientWrites == o.ClientWrites && Persist == o.Persist && SchemaVersion == o.SchemaVersion && MaxEntries == o.MaxEntries
                && MaxBytes == o.MaxBytes && Replicate == o.Replicate && Equals(Validator, o.Validator) && Equals(Migrate, o.Migrate);
        }

        internal void Validate()
        {
            if (!Enum.IsDefined(typeof(StateWriteAccess), ClientWrites)) throw new ArgumentException("ClientWrites " + (int)ClientWrites + " is not a StateWriteAccess value");
            if (MaxEntries < 0 || MaxEntries > StateLimits.MaxEntries) throw new ArgumentException("MaxEntries " + MaxEntries + " is outside 0.." + StateLimits.MaxEntries + " (0 = the limit)");
            if (MaxBytes < 0 || MaxBytes > StateLimits.MaxStoreBytes) throw new ArgumentException("MaxBytes " + MaxBytes + " is outside 0.." + StateLimits.MaxStoreBytes + " (0 = the limit)");
            if (SchemaVersion < 1) throw new ArgumentException("SchemaVersion must be 1 or more");
        }
    }

    /// <summary>
    /// Server-authoritative state for mods: key/value stores the server owns. Clients get a full copy when they join and
    /// only the changes after that; Changed fires on every peer that has the store. Players ask for changes with Request,
    /// and the server checks the store's ClientWrites rule and validator. The same in single player, on a host, on a
    /// client and on a dedicated server. Use it for world-wide state; per-object state belongs in the object's ZDO.
    /// <para>The server decides it has synced state by an entry in its join handshake, so a client on a server without it
    /// (no Runeskald, or an older one) gets Ready at once with its defaults, not live, and sends nothing.</para>
    /// </summary>
    public static class SyncedState
    {
        internal const string CapabilityGuid = "r4v9n1.runeskald.state";
        internal const float SubscribeTimeoutSeconds = 60f;
        internal const float ChangeTimeoutSeconds = 30f;
        private const string StateChannelName = "runeskald/state";
        private const string RequestChannelName = "runeskald/state-req";

        private static readonly Dictionary<string, StateStore> Stores = new Dictionary<string, StateStore>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<StateStore> Order = new List<StateStore>();
        private static readonly StateEventQueue Events = new StateEventQueue();
        private static Channel _stateChannel;
        private static Channel _requestChannel;
        private static StateServer<NetPeer> _server;
        private static StateClient _client;
        private static bool _active;
        private static int _session;

        /// <summary>True when the module is on (Net and Compat on). When off, a server still keeps its own stores; requests answer ModuleOff.</summary>
        public static bool IsActive { get { return _active; } }

        /// <summary>
        /// The store under the plugin's GUID. Can be called in Awake. The GUID must be a valid store id (A-Z, a-z, 0-9, '.',
        /// '_', '-', at most 128 characters); otherwise use <see cref="For(string, StoreOptions)"/> with such an id.
        /// </summary>
        public static StateStore For(BaseUnityPlugin plugin, StoreOptions options = null)
        {
            if (plugin == null) throw new ArgumentNullException("plugin");
            string guid = plugin.Info != null && plugin.Info.Metadata != null ? plugin.Info.Metadata.GUID : null;
            string problem = StateLimits.StoreIdProblem(guid);
            if (problem != null)
                throw new ArgumentException("The plugin GUID '" + guid + "' cannot name a synced-state store: " + problem + ". Use SyncedState.For(id, options) with an id of A-Z, a-z, 0-9, '.', '_' and '-'.", "plugin");
            return For(guid, options);
        }

        /// <summary>
        /// A store under any id (your GUID plus a suffix for more stores). Called again with the same id it returns the same
        /// store; other options then throw InvalidOperationException, as does an id that differs only in letter case.
        /// </summary>
        public static StateStore For(string id, StoreOptions options = null)
        {
            string problem = StateLimits.StoreIdProblem(id);
            if (problem != null) throw new ArgumentException(problem, "id");
            if (options != null) options.Validate();
            StateStore s;
            if (Stores.TryGetValue(id, out s))
            {
                if (!string.Equals(s.Id, id, StringComparison.Ordinal))
                    throw new InvalidOperationException("Store id '" + id + "' differs from the store '" + s.Id + "' only in letter case; they would share one world file.");
                if (options != null && !s.Options.SameAs(options))
                    throw new InvalidOperationException("Store '" + id + "' already exists with other options.");
                return s;
            }
            if (Stores.Count >= StateLimits.MaxStores) throw new InvalidOperationException("There are already " + StateLimits.MaxStores + " synced-state stores.");
            s = new StateStore(id, (options ?? new StoreOptions()).Copy());
            Stores[id] = s;
            Order.Add(s);
            AttachMidSession(s);
            return s;
        }

        internal static int Count { get { return Order.Count; } }

        internal static void Init()
        {
            Events.ErrorSink = e => Log.Error("A synced-state event failed: " + e);
            Session.Ended += OnSessionEnded;
            var members = new List<MemberInfoCheck> { MemberInfoCheck.Module("Net"), MemberInfoCheck.Module("Compat") };
            if (!Patches.Apply("State", new List<PatchSpec>(), members)) return;
            _stateChannel = RuneNet.Register(StateChannelName, OnStateMessage,
                new ChannelOptions { Direction = ChannelDirection.ServerToClient, MaxMessageBytes = StateCodec.MaxStateMessageBytes });
            _requestChannel = RuneNet.RegisterRequests(RequestChannelName, OnRequest,
                new ChannelOptions { Direction = ChannelDirection.ClientToServer, MaxMessageBytes = StateCodec.MaxRequestMessageBytes });
            RuneNet.PeerDisconnected += OnPeerDisconnected;
            ModCompat.ServerModsKnown += OnServerModsKnown;
            // Clients learn that this server has synced state from this entry in its hello. Older Runeskald ignores it.
            ModCompat.AddCapability(new ModInfo(CapabilityGuid, "Runeskald synced state", new SemVer(StateCodec.Version, 0, 0), ModRequirement.NotChecked, VersionMatch.Any));
            _active = true;
        }

        /// <summary>Session start step: the server loads its stores and they are Ready before Session.Started fires.</summary>
        internal static void OnSessionStarted()
        {
            DropSession();
            _session++;
            foreach (var s in Order) s.Core.Gate.SessionStarted();
            if (Session.IsServer)
            {
                _server = new StateServer<NetPeer>(SendState, PostChanged, Persist, Log.Error);
                foreach (var s in Order) AttachServer(s);
            }
            else if (Session.IsClient)
            {
                _client = new StateClient(PostChanged, RequestResync, Log.Error, PostReady);
                foreach (var s in Order) _client.AddStore(s.Core);
                if (!_active) _client.OnServerModsKnown(false);
            }
            Events.Drain();
        }

        private static void OnSessionEnded()
        {
            DropSession();
            _session++;
            foreach (var s in Order) s.Core.Gate.SessionEnded();
        }

        /// <summary>Values are dropped without Changed; the server and client of the session go with it.</summary>
        private static void DropSession()
        {
            _server = null;
            StateClient client = _client;
            _client = null;
            if (client != null) client.DropWaiting(); // held requests answer NoSession; done still runs exactly once
            Events.Clear();
            foreach (var s in Order) { s.Core.Clear(); s.Core.UseBudget(null); s.PersistStatus = null; }
        }

        internal static void Tick()
        {
            if (_server != null)
            {
                try { _server.Flush(); }
                catch (Exception e) { Log.Error("Sending synced-state changes failed: " + e); }
            }
            Events.Drain();
        }

        private static void AttachMidSession(StateStore s)
        {
            if (!Session.IsActive) return;
            if (_server != null) AttachServer(s);
            else if (_client != null) { _client.AddStore(s.Core); PumpSubscribe(); }
            Events.Drain();
        }

        private static void AttachServer(StateStore s)
        {
            Dictionary<string, string> saved = s.Options.Persist ? LoadSaved(s) : null;
            StateValidator v = s.Options.Validator;
            Func<NetPeer, StateChange, StateVerdict> validator = v == null ? null : (Func<NetPeer, StateChange, StateVerdict>)((p, c) => v(p, c));
            List<string> skipped = _server.AddStore(s.Core, s.Options.ClientWrites, s.Options.Replicate, s.Options.SchemaVersion, validator, saved);
            if (skipped.Count > 0)
                Log.Warn("Store " + s.Id + ": " + skipped.Count + " saved entries were not loaded (bad key or value, or over the store's limits), first: '" + skipped[0] + "'. They stay in the file.");
            Events.Post(s.MarkReady);
        }

        private static Dictionary<string, string> LoadSaved(StateStore s)
        {
            KvStore file = Data.WorldData.Store(StatePersistence.FilePrefix + s.Id);
            if (file == null)
            {
                s.PersistStatus = "memory only (no world data)";
                Log.Error("Store " + s.Id + " keeps its values in the world save, but there is no world data here (WorldData module off or no world loaded): its values live in memory only this session.");
                return null;
            }
            Dictionary<string, string> values, fileValues; List<string> skipped; string error;
            StateMigration migrate = s.Options.Migrate;
            PersistLoad load = StatePersistence.Prepare(file.Data, s.Options.SchemaVersion, migrate == null ? null : (Action<int, IDictionary<string, string>>)((v, d) => migrate(v, d)),
                out values, out fileValues, out skipped, out error);
            StatePersistence.ApplyLoad(file, load, fileValues);
            s.PersistStatus = load.ToString() + (file.WriteBlocked ? ", not saved this session" : "");
            switch (load)
            {
                case PersistLoad.MigrateFailed:
                    Log.Error("Store " + s.Id + ": the saved values were not loaded (" + error + "). The file is kept as it is and not written this session.");
                    return null;
                case PersistLoad.NewerSchema:
                    Log.Warn("Store " + s.Id + ": the saved values come from a newer version of the mod (schema above " + s.Options.SchemaVersion + "). They are loaded, and the file is not written this session.");
                    break;
                case PersistLoad.Migrated:
                    Log.Info("Store " + s.Id + ": saved values upgraded to schema " + s.Options.SchemaVersion + ".");
                    break;
            }
            if (skipped.Count > 0)
                Log.Warn("Store " + s.Id + ": " + skipped.Count + " saved entries have a bad key or value and were not loaded, first: '" + skipped[0] + "'. They stay in the file.");
            return values;
        }

        private static void Persist(StateChange change)
        {
            StateStore s = Find(change.StoreId);
            if (s == null || !s.Options.Persist) return;
            KvStore file = Data.WorldData.Store(StatePersistence.FilePrefix + s.Id);
            if (file == null)
            {
                Log.WarnOnce("state-nofile:" + s.Id, "Store " + s.Id + ": no world data here; changes are kept in memory only.");
                return;
            }
            if (!StatePersistence.Write(file, change.Key, change.NewValue, s.Options.SchemaVersion))
                Log.WarnOnce("state-blocked:" + s.Id, "Store " + s.Id + ": changes apply but are not saved this session (the world file is from a newer version, unreadable, or failed to upgrade).");
        }

        private static StateStore Find(string id)
        {
            StateStore s;
            return id != null && Stores.TryGetValue(id, out s) && string.Equals(s.Id, id, StringComparison.Ordinal) ? s : null;
        }

        private static void PostChanged(StateChange change)
        {
            StateStore s = Find(change.StoreId);
            if (s != null) Events.Post(() => s.RaiseChanged(change));
        }

        private static void PostReady(string id)
        {
            StateStore s = Find(id);
            if (s != null) Events.Post(s.MarkReady);
        }

        private static void SendState(NetPeer to, byte[] bytes)
        {
            if (_stateChannel == null || to == null || to.IsLocal) return;
            _stateChannel.Send(to, new ZPackage(bytes));
        }

        private static void OnPeerDisconnected(NetPeer peer)
        {
            if (_server != null) _server.Unsubscribe(peer);
        }

        /// <summary>
        /// Client: the server's mod list is known. Server sessions return at once: their stores were loaded and made Ready
        /// in the session start step, so a server's stores are Ready from Session.Started onward.
        /// </summary>
        private static void OnServerModsKnown()
        {
            if (Session.IsServer || _client == null) return;
            _client.OnServerModsKnown(ModCompat.ServerHas(CapabilityGuid) == ServerModState.Present);
            PumpSubscribe();
            Events.Drain();
        }

        private static void PumpSubscribe()
        {
            if (_client == null || !_active) return;
            List<string> ids = _client.TakeSubscribeBatch();
            if (ids == null) return;
            int session = _session;
            var msg = new StateSubscribe();
            msg.StoreIds.AddRange(ids);
            _requestChannel.RequestFromServer(new ZPackage(StateCodec.Write(msg)),
                (server, reply) =>
                {
                    if (session != _session || _client == null) return;
                    StateMessage m; string error;
                    if (StateCodec.TryRead(reply.GetArray(), out m, out error) && m.Kind == StateMessageKind.SubscribeReply)
                        _client.OnSubscribeReply(ids, (StateSubscribeReply)m);
                    else
                    {
                        Log.Error("The server's answer to the synced-state subscription is unreadable: " + (error ?? m.Kind.ToString()));
                        _client.OnSubscribeFailed(ids);
                    }
                    PumpSubscribe();
                    Events.Drain();
                },
                () =>
                {
                    if (session != _session || _client == null) return;
                    if (RuneNet.ServerPeer == null) return; // the connection closed: the session is ending
                    _client.OnSubscribeFailed(ids);
                    Events.Drain();
                },
                SubscribeTimeoutSeconds);
        }

        private static void RequestResync(string id)
        {
            if (_requestChannel == null) return;
            int session = _session;
            _requestChannel.RequestFromServer(new ZPackage(StateCodec.Write(new StateResync { StoreId = id })),
                (server, reply) =>
                {
                    if (session != _session || _client == null) return;
                    StateMessage m; string error;
                    _client.OnResyncReply(id, StateCodec.TryRead(reply.GetArray(), out m, out error) && m.Kind == StateMessageKind.ResyncReply ? (StateResyncReply)m : null);
                    Events.Drain();
                },
                () =>
                {
                    if (session != _session || _client == null || RuneNet.ServerPeer == null) return;
                    _client.OnResyncReply(id, null);
                    Events.Drain();
                },
                SubscribeTimeoutSeconds);
        }

        private static void OnStateMessage(NetPeer from, ZPackage message)
        {
            if (_client == null) return;
            _client.OnStateMessage(message.GetArray());
            Events.Drain();
        }

        private static ZPackage OnRequest(NetPeer from, ZPackage request)
        {
            byte[] reply;
            if (_server == null) reply = StateCodec.Write(new StateChangeReply { Result = Session.IsActive ? StateResult.NoServerState : StateResult.NoSession });
            else reply = _server.OnRequest(from, from.IsAdmin, request.GetArray());
            Events.Drain();
            return new ZPackage(reply);
        }

        internal static StateResult ServerSet(StateStore s, string key, string value, bool checkExpected, string expected)
        {
            if (!Session.IsActive) return StateResult.NoSession;
            if (!Session.IsServer) return StateResult.NotServer;
            if (_server == null) return StateResult.NoSession;
            string reason;
            StateResult r = _server.Set(s.Id, key, value, checkExpected, expected, out reason);
            Events.Drain();
            return r;
        }

        internal static void Request(StateStore s, string key, string value, bool checkExpected, string expected, Action<StateResult, string> done)
        {
            var once = new DoneOnce(s.Id, done);
            if (!Session.IsActive) { once.Run(StateResult.NoSession, "not in a game"); return; }
            if (!_active) { once.Run(StateResult.ModuleOff, "the State module is off"); return; }
            string reason = StateLimits.KeyProblem(key);
            if (reason != null) { once.Run(StateResult.BadKey, reason); return; }
            StateResult valueCheck = StateLimits.ValueCheck(value, out reason);
            if (valueCheck != StateResult.Applied) { once.Run(valueCheck, reason); return; }
            if (_client != null)
            {
                StateRequestGate gate = _client.RequestGate(s.Id);
                if (gate == StateRequestGate.NoServer)
                {
                    once.Run(StateResult.NoServerState, "the server does not have store " + s.Id);
                    return;
                }
                if (gate == StateRequestGate.Wait)
                {
                    // Not known yet whether the server has this store: send nothing until it is (an old server would warn
                    // about an unknown channel). The request goes out after the store's Ready.
                    if (!_client.Defer(s.Id, () => Events.Post(() => Request(s, key, value, checkExpected, expected, done)),
                            () => once.Run(StateResult.NoSession, "the session ended before the server's synced state was known")))
                        once.Run(StateResult.Failed, "too many requests wait for the server's synced state; nothing was sent");
                    return;
                }
            }
            else if (_server == null) { once.Run(StateResult.NoSession, "not in a game"); return; }
            var msg = new StateChangeRequest { StoreId = s.Id, Key = key, NewValue = value, HasExpected = checkExpected, Expected = expected };
            int session = _session;
            _requestChannel.RequestFromServer(new ZPackage(StateCodec.Write(msg)),
                (server, reply) =>
                {
                    StateMessage m; string error;
                    if (!StateCodec.TryRead(reply.GetArray(), out m, out error) || m.Kind != StateMessageKind.ChangeReply)
                    {
                        once.Run(StateResult.Failed, "the server's answer is unreadable; the outcome is unknown");
                        return;
                    }
                    var r = (StateChangeReply)m;
                    if (session == _session && _client != null) _client.OnChangeReply(s.Id, r);
                    Events.Post(() => once.Run(r.Result, r.Reason));
                    Events.Drain();
                },
                () => once.Run(StateResult.Failed, "no answer from the server within " + ChangeTimeoutSeconds + " s or the connection closed; the change may have been applied"),
                ChangeTimeoutSeconds);
        }

        /// <summary>Runs a request's callback exactly once, catching what it throws.</summary>
        private sealed class DoneOnce
        {
            private readonly string _id;
            private Action<StateResult, string> _done;
            public DoneOnce(string id, Action<StateResult, string> done) { _id = id; _done = done; }
            public void Run(StateResult result, string reason)
            {
                var d = _done;
                _done = null;
                if (d == null) return;
                try { d(result, reason ?? ""); }
                catch (Exception e) { SafeEvents.Report(d, "StateStore.Request(" + _id + ") callback", e); }
            }
        }

        /// <summary>Lines for the "runeskald state" console command.</summary>
        internal static List<string> Describe()
        {
            var lines = new List<string>();
            lines.Add("Synced state stores: " + Order.Count + (_active ? "" : " (module OFF)") + (_server != null ? ", subscribers: " + _server.SubscriberCount + ", total bytes: " + _server.Budget.Used : ""));
            foreach (var s in Order)
                lines.Add("  " + s.Id + ": ready " + (s.IsReady ? "yes" : "no") + ", live " + (s.IsLive ? "yes" : "no") + ", rev " + s.Revision + ", count " + s.Count
                    + ", bytes " + s.Core.Bytes + (s.Options.Persist ? ", persist " + (s.PersistStatus ?? "-") : "") + (s.Options.Replicate ? "" : ", server only"));
            return lines;
        }
    }

    /// <summary>One synced-state store: string keys and values the server owns. Get one from <see cref="SyncedState.For(string, StoreOptions)"/>.</summary>
    public sealed class StateStore
    {
        internal readonly StateStoreCore Core;
        internal readonly StoreOptions Options;
        internal string PersistStatus;
        private readonly Dictionary<string, Type> _typedTypes = new Dictionary<string, Type>(StringComparer.Ordinal);
        private readonly Dictionary<string, Action<StateChange>> _typed = new Dictionary<string, Action<StateChange>>(StringComparer.Ordinal);
        private readonly Dictionary<string, object> _typedHandles = new Dictionary<string, object>(StringComparer.Ordinal);

        internal StateStore(string id, StoreOptions options)
        {
            Options = options;
            Core = new StateStoreCore(id, options.MaxEntries, options.MaxBytes);
        }

        /// <summary>The store's id.</summary>
        public string Id { get { return Core.Id; } }

        /// <summary>
        /// Fires once per session when the values are final. Server: in the session start step, after the saved values
        /// loaded (before Session.Started). Client: when the server answered the subscription, or at once when the server
        /// has no synced state.
        /// </summary>
        public event Action Ready;

        /// <summary>True after <see cref="Ready"/> fired in this session.</summary>
        public bool IsReady { get { return Core.Gate.IsReady; } }

        /// <summary>Runs the action now when ready, else at Ready. Called before a session (Awake), it waits for that session. Dropped at session end.</summary>
        public void WhenReady(Action action)
        {
            if (action == null) throw new ArgumentNullException("action");
            if (!Core.Gate.TryQueue(action)) SafeEvents.Invoke(action, "StateStore.WhenReady(" + Id + ")");
        }

        /// <summary>
        /// True when the values are the server's: always on a server; on a client when the server has this store. A store the
        /// server makes after this client joined turns live when its full copy arrives (Changed fires with FromSnapshot).
        /// </summary>
        public bool IsLive { get { return Core.Live; } }

        /// <summary>The server's SchemaVersion of this store (this side's own on a server; 0 on a client until the server answered).</summary>
        public int ServerSchemaVersion { get { return Core.ServerSchema; } }

        /// <summary>The server's change counter of this store in this session (0 at session start).</summary>
        public long Revision { get { return Core.Revision; } }

        /// <summary>Number of keys.</summary>
        public int Count { get { return Core.Count; } }

        /// <summary>A key changed. The store already holds the new value. Main thread. Not fired when a session ends (values are cleared silently).</summary>
        public event Action<StateChange> Changed;

        /// <summary>The value of a key, or <paramref name="fallback"/> when absent.</summary>
        public string Get(string key, string fallback = null) { return Core.Get(key, fallback); }

        /// <summary>True when the key has a value.</summary>
        public bool Contains(string key) { return Core.Contains(key); }

        /// <summary>All keys, sorted ordinally.</summary>
        public List<string> Keys { get { return Core.SortedKeys(null); } }

        /// <summary>The keys starting with <paramref name="prefix"/>, sorted ordinally.</summary>
        public List<string> KeysWithPrefix(string prefix) { return Core.SortedKeys(prefix ?? ""); }

        /// <summary>Server only: sets a value (null removes it), checked against the limits only. Clients get NotServer; use Request.</summary>
        public StateResult Set(string key, string value) { return SyncedState.ServerSet(this, key, value, false, null); }

        /// <summary>Server only: removes a key.</summary>
        public StateResult Remove(string key) { return SyncedState.ServerSet(this, key, null, false, null); }

        /// <summary>Server only: sets the value only when the current value equals <paramref name="expected"/> (null = absent), else Conflict.</summary>
        public StateResult CompareAndSet(string key, string expected, string value) { return SyncedState.ServerSet(this, key, value, true, expected); }

        /// <summary>
        /// Asks the server to change a value (null removes it); the server checks ClientWrites and the validator. done runs
        /// exactly once, on the main thread, with the result and the reason. On Applied this side already holds the new
        /// value (when the store is replicated). Failed means no answer within 30 s or the connection closed: the outcome
        /// is unknown, the change may have been applied. On a client, a request made before the store is Ready waits and
        /// is sent after Ready (nothing is sent to a server without synced state; it answers NoServerState then).
        /// </summary>
        public void Request(string key, string value, Action<StateResult, string> done = null) { SyncedState.Request(this, key, value, false, null, done); }

        /// <summary>Asks the server to remove a key (see <see cref="Request"/>).</summary>
        public void RequestRemove(string key, Action<StateResult, string> done = null) { SyncedState.Request(this, key, null, false, null, done); }

        /// <summary>Asks the server to set the value only when it still equals <paramref name="expected"/> (null = absent); Conflict otherwise.</summary>
        public void RequestCompareAndSet(string key, string expected, string value, Action<StateResult, string> done = null) { SyncedState.Request(this, key, value, true, expected, done); }

        /// <summary>
        /// A typed view of one key; T is any type BepInEx config can store (TomlTypeConverter). The same key with another T
        /// throws InvalidOperationException; an unsupported T throws ArgumentException.
        /// </summary>
        public StateValue<T> Value<T>(string key, T defaultValue)
        {
            string problem = StateLimits.KeyProblem(key);
            if (problem != null) throw new ArgumentException(problem, "key");
            if (!TomlTypeConverter.CanConvert(typeof(T))) throw new ArgumentException(typeof(T).Name + " cannot be stored; use a type BepInEx config supports");
            Type known;
            if (_typedTypes.TryGetValue(key, out known))
            {
                if (known != typeof(T)) throw new InvalidOperationException("Key '" + key + "' of store " + Id + " is already used as " + known.Name);
                return (StateValue<T>)_typedHandles[key];
            }
            var handle = new StateValue<T>(this, key, defaultValue);
            _typedTypes[key] = typeof(T);
            _typedHandles[key] = handle;
            _typed[key] = handle.OnChanged;
            return handle;
        }

        internal void RaiseChanged(StateChange change)
        {
            SafeEvents.Invoke(Changed, change, "StateStore.Changed(" + Id + ")");
            Action<StateChange> typed;
            if (_typed.TryGetValue(change.Key, out typed)) typed(change);
        }

        internal void MarkReady()
        {
            var pending = Core.Gate.MarkReady();
            if (pending == null) return;
            foreach (var a in pending) SafeEvents.Invoke(a, "StateStore.WhenReady(" + Id + ")");
            SafeEvents.Invoke(Ready, "StateStore.Ready(" + Id + ")");
        }
    }

    /// <summary>A typed view of one key of a <see cref="StateStore"/>. Get one from <see cref="StateStore.Value{T}"/>.</summary>
    public sealed class StateValue<T>
    {
        private readonly StateStore _store;
        private readonly T _default;

        internal StateValue(StateStore store, string key, T defaultValue)
        {
            _store = store;
            Key = key;
            _default = defaultValue;
        }

        /// <summary>The key.</summary>
        public string Key { get; private set; }

        /// <summary>The parsed value, or the default when absent or unparsable (warned once).</summary>
        public T Value
        {
            get
            {
                string text = _store.Get(Key);
                if (text == null) return _default;
                T v;
                return TryParse(text, out v) ? v : _default;
            }
        }

        /// <summary>True when the key has a value.</summary>
        public bool HasValue { get { return _store.Contains(Key); } }

        /// <summary>The value changed (the default when removed). Not fired when the new text cannot be parsed as T.</summary>
        public event Action<T> Changed;

        /// <summary>Server only: sets the value (see <see cref="StateStore.Set"/>).</summary>
        public StateResult Set(T value) { return _store.Set(Key, ToText(value)); }

        /// <summary>Server only: removes the key.</summary>
        public StateResult Remove() { return _store.Remove(Key); }

        /// <summary>Asks the server to set the value (see <see cref="StateStore.Request"/>).</summary>
        public void Request(T value, Action<StateResult, string> done = null) { _store.Request(Key, ToText(value), done); }

        internal void OnChanged(StateChange change)
        {
            T v;
            if (change.NewValue == null) v = _default;
            else if (!TryParse(change.NewValue, out v)) return;
            SafeEvents.Invoke(Changed, v, "StateValue.Changed(" + _store.Id + "/" + Key + ")");
        }

        private static string ToText(T value)
        {
            object boxed = value;
            return boxed == null ? null : TomlTypeConverter.ConvertToString(boxed, typeof(T));
        }

        private bool TryParse(string text, out T value)
        {
            try { value = (T)TomlTypeConverter.ConvertToValue(text, typeof(T)); return true; }
            catch (Exception)
            {
                Log.WarnOnce("state-parse:" + _store.Id + "/" + Key, "Store " + _store.Id + ": the value of '" + Key + "' is not a " + typeof(T).Name + "; the default is used.");
                value = _default;
                return false;
            }
        }
    }
}
