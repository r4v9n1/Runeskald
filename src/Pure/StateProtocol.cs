using System;
using System.Collections.Generic;
using System.Globalization;

namespace Runeskald.Pure
{
    /// <summary>The outcome of a synced-state change, from Set on the server or from a player's Request.</summary>
    public enum StateResult
    {
        /// <summary>The value changed; every peer that has the store sees it.</summary>
        Applied = 0,
        /// <summary>The value already was this; nothing was sent.</summary>
        Unchanged = 1,
        /// <summary>The store's ClientWrites rule refuses this player (not an admin, or a store only server code may change).</summary>
        NotAllowed = 2,
        /// <summary>The store's validator refused, or the value is not valid Unicode text; the reason says why.</summary>
        Refused = 3,
        /// <summary>CompareAndSet: the current value was not the expected one.</summary>
        Conflict = 4,
        /// <summary>Over a limit: value bytes, entry count, store bytes or the server's total bytes.</summary>
        TooLarge = 5,
        /// <summary>The key is empty, too long, not valid text, or starts with the reserved character U+0001.</summary>
        BadKey = 6,
        /// <summary>Set was called on a client; use Request.</summary>
        NotServer = 7,
        /// <summary>No game session (main menu).</summary>
        NoSession = 8,
        /// <summary>The server does not have this store (no Runeskald, a Runeskald without synced state, or not this mod).</summary>
        NoServerState = 9,
        /// <summary>No answer (time-out or disconnect). The outcome is unknown: the server may have applied the change.</summary>
        Failed = 10,
        /// <summary>The State module is off (see the start-up table).</summary>
        ModuleOff = 11,
        /// <summary>The server could not read the request.</summary>
        Malformed = 12,
    }

    /// <summary>Who may change a store's values with Request. Server code may always use Set.</summary>
    public enum StateWriteAccess
    {
        /// <summary>Nobody: only server code changes the values (with Set).</summary>
        None = 0,
        /// <summary>Players on the server's admin list, and the local player on single player and a host.</summary>
        AdminOnly = 1,
        /// <summary>Every player; check the change in the store's validator.</summary>
        Anyone = 2,
    }

    /// <summary>A validator's answer to a player's change.</summary>
    public struct StateVerdict
    {
        /// <summary>True when the change may be applied.</summary>
        public bool Accepted;
        /// <summary>Why the change was refused; shown to the requesting player.</summary>
        public string Reason;

        /// <summary>Accepts the change.</summary>
        public static StateVerdict Accept() { return new StateVerdict { Accepted = true, Reason = "" }; }

        /// <summary>Refuses with a reason shown to the requesting player (at most 256 characters and 512 UTF-8 bytes; longer is cut).</summary>
        public static StateVerdict Refuse(string reason) { return new StateVerdict { Accepted = false, Reason = reason ?? "" }; }
    }

    /// <summary>One change of one key. NewValue null = removed, OldValue null = the key was absent.</summary>
    public sealed class StateChange
    {
        /// <summary>The store the key belongs to.</summary>
        public readonly string StoreId;
        /// <summary>The key that changed.</summary>
        public readonly string Key;
        /// <summary>The value before the change; null when the key was absent.</summary>
        public readonly string OldValue;
        /// <summary>The value after the change; null when the key was removed.</summary>
        public readonly string NewValue;
        /// <summary>True when the change came from a full copy of the server's values (join, a store made later, or a resync).</summary>
        public readonly bool FromSnapshot;

        internal StateChange(string storeId, string key, string oldValue, string newValue, bool fromSnapshot)
        {
            StoreId = storeId; Key = key; OldValue = oldValue; NewValue = newValue; FromSnapshot = fromSnapshot;
        }

        /// <summary>True when the key was removed.</summary>
        public bool Removed { get { return NewValue == null; } }
    }

    internal static class StateAccessRules
    {
        /// <summary>Whether a player's Request passes a store's ClientWrites rule. The local peer counts as admin.</summary>
        public static bool Allowed(StateWriteAccess access, bool isAdmin)
        {
            switch (access)
            {
                case StateWriteAccess.Anyone: return true;
                case StateWriteAccess.AdminOnly: return isAdmin;
                default: return false;
            }
        }
    }

    /// <summary>Where a side's store values come from.</summary>
    internal enum StateSource
    {
        /// <summary>This process is the server: its own values.</summary>
        Local,
        /// <summary>A client that does not know yet whether the server has synced state, or waits for its answer.</summary>
        Waiting,
        /// <summary>The server has no synced state (no Runeskald, an old Runeskald, or the subscription failed): defaults, not live.</summary>
        NoServer,
        /// <summary>The server answered the subscription: its values.</summary>
        Live,
    }

    /// <summary>What a client does with a player's Request of one store.</summary>
    internal enum StateRequestGate
    {
        /// <summary>The store is live: send the request to the server.</summary>
        Send,
        /// <summary>The server has no synced state or not this store: answer NoServerState and send nothing.</summary>
        NoServer,
        /// <summary>Not known yet whether the server has the store (before its mod list, or its subscription answer): hold the request.</summary>
        Wait,
    }

    internal static class StateReadiness
    {
        /// <summary>
        /// The source of a side's values. A server session is always Local: it never subscribes, also not when
        /// ServerModsKnown fires there. A client waits for the server's mod list; a server without the synced-state entry
        /// in its hello has none; otherwise the client waits for the answer to its subscription.
        /// </summary>
        public static StateSource Client(bool sessionIsServer, bool serverModsKnown, bool serverHasState, bool subscribeAnswered, bool subscribeFailed)
        {
            if (sessionIsServer) return StateSource.Local;
            if (!serverModsKnown) return StateSource.Waiting;
            if (!serverHasState || subscribeFailed) return StateSource.NoServer;
            return subscribeAnswered ? StateSource.Live : StateSource.Waiting;
        }
    }

    internal enum DeltaFit
    {
        /// <summary>Every change in it is already held: skip it.</summary>
        AlreadyHave,
        /// <summary>It starts at or before what is held and ends after it: apply its final values.</summary>
        Apply,
        /// <summary>Changes between what is held and its start are missing: ask for a full copy.</summary>
        Gap,
        /// <summary>The store waits for a full copy: deltas are ignored until it arrives.</summary>
        Ignored,
    }

    internal static class StateDeltaRule
    {
        /// <summary>
        /// A coalesced delta carries the final value of every key changed in (from, to], so it is safe to apply over a
        /// full copy taken anywhere inside that range.
        /// </summary>
        public static DeltaFit Classify(long have, long from, long to)
        {
            if (to <= have) return DeltaFit.AlreadyHave;
            if (from <= have) return DeltaFit.Apply;
            return DeltaFit.Gap;
        }
    }

    /// <summary>The byte budget all stores of one server share.</summary>
    internal sealed class StateBudget
    {
        public long Used;
        public long Max = StateLimits.MaxTotalBytes;
    }

    /// <summary>
    /// The values of one store on one side. On the server it also checks limits, counts revisions and coalesces the
    /// changes of a frame into one pending delta; on a client it applies the server's full copies and deltas.
    /// </summary>
    internal sealed class StateStoreCore
    {
        public readonly string Id;
        public readonly int MaxEntries;
        public readonly int MaxBytes;
        private readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _pending = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<string> _pendingOrder = new List<string>();
        private long _pendingFrom = -1;
        private StateBudget _budget;

        /// <summary>"Run this once the values are final", per session.</summary>
        public readonly ReadyGate Gate = new ReadyGate();
        public long Revision;
        public long Bytes;
        /// <summary>Client: a full copy from the server was applied in this session.</summary>
        public bool HasSnapshot;
        /// <summary>The values are the server's (always on the server).</summary>
        public bool Live;
        /// <summary>Client: a full copy was asked for; deltas are ignored until it arrives.</summary>
        public bool Resyncing;
        public int ServerSchema;

        public StateStoreCore(string id, int maxEntries, int maxBytes)
        {
            if (StateLimits.StoreIdProblem(id) != null) throw new ArgumentException(StateLimits.StoreIdProblem(id));
            if (maxEntries < 0 || maxEntries > StateLimits.MaxEntries) throw new ArgumentException("maxEntries " + maxEntries + " is outside 0.." + StateLimits.MaxEntries);
            if (maxBytes < 0 || maxBytes > StateLimits.MaxStoreBytes) throw new ArgumentException("maxBytes " + maxBytes + " is outside 0.." + StateLimits.MaxStoreBytes);
            Id = id;
            MaxEntries = maxEntries == 0 ? StateLimits.MaxEntries : maxEntries;
            MaxBytes = maxBytes == 0 ? StateLimits.MaxStoreBytes : maxBytes;
        }

        public int Count { get { return _values.Count; } }
        public bool HasPending { get { return _pendingOrder.Count > 0; } }

        /// <summary>Shares a byte budget with other stores (the server's); null for none.</summary>
        public void UseBudget(StateBudget budget)
        {
            if (_budget != null) _budget.Used -= Bytes;
            _budget = budget;
            if (_budget != null) _budget.Used += Bytes;
        }

        public string Get(string key, string fallback)
        {
            string v;
            return key != null && _values.TryGetValue(key, out v) ? v : fallback;
        }

        public bool Contains(string key) { return key != null && _values.ContainsKey(key); }

        /// <summary>Keys starting with <paramref name="prefix"/> (all when null or empty), sorted ordinally.</summary>
        public List<string> SortedKeys(string prefix)
        {
            var list = new List<string>();
            foreach (var k in _values.Keys) if (string.IsNullOrEmpty(prefix) || k.StartsWith(prefix, StringComparison.Ordinal)) list.Add(k);
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        public Dictionary<string, string> Copy() { return new Dictionary<string, string>(_values, StringComparer.Ordinal); }

        /// <summary>What one entry costs against the byte limits.</summary>
        public static long Cost(string key, string value)
        {
            if (value == null) return 0;
            return StateLimits.TextBytes(key) + StateLimits.TextBytes(value) + StateLimits.EntryOverheadBytes;
        }

        /// <summary>
        /// Whether a change may be applied, in this order: key, value, expected value, unchanged, limits. Applied means it
        /// would change the value.
        /// </summary>
        public StateResult Check(string key, string value, bool checkExpected, string expected, out string reason)
        {
            reason = "";
            string problem = StateLimits.KeyProblem(key);
            if (problem != null) { reason = problem; return StateResult.BadKey; }
            StateResult v = StateLimits.ValueCheck(value, out reason);
            if (v != StateResult.Applied) return v;
            string old;
            bool had = _values.TryGetValue(key, out old);
            if (!had) old = null;
            if (checkExpected && !string.Equals(old, expected, StringComparison.Ordinal)) { reason = "the value changed meanwhile"; return StateResult.Conflict; }
            if (string.Equals(old, value, StringComparison.Ordinal)) return StateResult.Unchanged;
            if (value != null)
            {
                if (!had && _values.Count >= MaxEntries) { reason = "the store holds " + MaxEntries + " entries, its limit"; return StateResult.TooLarge; }
                long grow = Cost(key, value) - Cost(key, old);
                if (Bytes + grow > MaxBytes) { reason = "the store would be over " + MaxBytes + " bytes"; return StateResult.TooLarge; }
                if (_budget != null && grow > 0 && _budget.Used + grow > _budget.Max) { reason = "all stores together would be over " + _budget.Max + " bytes"; return StateResult.TooLarge; }
            }
            return StateResult.Applied;
        }

        /// <summary>Checks and applies a change; on Applied the revision grows by one and the change joins the pending delta.</summary>
        public StateResult TrySet(string key, string value, bool checkExpected, string expected, out StateChange change, out string reason)
        {
            change = null;
            StateResult r = Check(key, value, checkExpected, expected, out reason);
            if (r != StateResult.Applied) return r;
            string old = Get(key, null);
            Put(key, value);
            if (_pendingFrom < 0) _pendingFrom = Revision;
            if (!_pending.ContainsKey(key)) _pendingOrder.Add(key);
            _pending[key] = value;
            Revision++;
            change = new StateChange(Id, key, old, value, false);
            return StateResult.Applied;
        }

        private void Put(string key, string value)
        {
            string old;
            bool had = _values.TryGetValue(key, out old);
            long grow = Cost(key, value) - (had ? Cost(key, old) : 0);
            if (value == null) _values.Remove(key); else _values[key] = value;
            Bytes += grow;
            if (_budget != null) _budget.Used += grow;
        }

        /// <summary>The changes since the last call, coalesced (final value per key, in first-change order), or null.</summary>
        public StateDelta TakeDelta()
        {
            if (_pendingOrder.Count == 0) return null;
            var d = new StateDelta { StoreId = Id, From = _pendingFrom, To = Revision };
            foreach (var k in _pendingOrder) d.Entries.Add(new StateEntry(k, _pending[k]));
            DropPending();
            return d;
        }

        public void DropPending() { _pending.Clear(); _pendingOrder.Clear(); _pendingFrom = -1; }

        public StateSnapshot Snapshot(int schema)
        {
            var s = new StateSnapshot { StoreId = Id, Schema = schema, Revision = Revision };
            foreach (var k in SortedKeys(null)) s.Entries.Add(new StateEntry(k, _values[k]));
            return s;
        }

        /// <summary>
        /// Loads saved values (no revision change, no delta), in key order, within the limits. Returns the keys left out:
        /// bad keys or values, and entries over the store's or the server's limits.
        /// </summary>
        public List<string> LoadPersisted(IDictionary<string, string> values)
        {
            var skipped = new List<string>();
            if (values == null) return skipped;
            var keys = new List<string>(values.Keys);
            keys.Sort(StringComparer.Ordinal);
            foreach (var k in keys)
            {
                string reason;
                StateResult r = values[k] == null ? StateResult.Unchanged : Check(k, values[k], false, null, out reason);
                if (r == StateResult.Applied) Put(k, values[k]);
                else if (r != StateResult.Unchanged) skipped.Add(k);
            }
            return skipped;
        }

        /// <summary>Drops every value silently (no change events), the pending delta, the revision and the client flags.</summary>
        public void Clear()
        {
            if (_budget != null) _budget.Used -= Bytes;
            _values.Clear();
            DropPending();
            Revision = 0;
            Bytes = 0;
            HasSnapshot = false;
            Live = false;
            Resyncing = false;
            ServerSchema = 0;
        }

        /// <summary>Client: replaces every value with a full copy; returns the differences (FromSnapshot = true).</summary>
        public List<StateChange> ApplySnapshot(StateSnapshot s)
        {
            var changes = new List<StateChange>();
            var incoming = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var e in s.Entries) incoming[e.Key] = e.Value;
            var all = new List<string>(_values.Keys);
            foreach (var k in incoming.Keys) if (!_values.ContainsKey(k)) all.Add(k);
            all.Sort(StringComparer.Ordinal);
            foreach (var k in all)
            {
                string oldV = Get(k, null);
                string newV;
                if (!incoming.TryGetValue(k, out newV)) newV = null;
                if (string.Equals(oldV, newV, StringComparison.Ordinal)) continue;
                Put(k, newV);
                changes.Add(new StateChange(Id, k, oldV, newV, true));
            }
            Revision = s.Revision;
            ServerSchema = s.Schema;
            HasSnapshot = true;
            Resyncing = false;
            Live = true;
            return changes;
        }

        /// <summary>Client: applies a delta when it fits what is held; the real changes go to <paramref name="changes"/>.</summary>
        public DeltaFit ApplyDelta(StateDelta d, List<StateChange> changes)
        {
            if (Resyncing) return DeltaFit.Ignored;
            if (!HasSnapshot) return DeltaFit.Gap;
            DeltaFit fit = StateDeltaRule.Classify(Revision, d.From, d.To);
            if (fit != DeltaFit.Apply) return fit;
            foreach (var e in d.Entries)
            {
                string oldV = Get(e.Key, null);
                if (string.Equals(oldV, e.Value, StringComparison.Ordinal)) continue;
                Put(e.Key, e.Value);
                changes.Add(new StateChange(Id, e.Key, oldV, e.Value, false));
            }
            Revision = d.To;
            return fit;
        }
    }

    /// <summary>
    /// Runs change handlers one after another, never nested: an action posted while one runs (a Set inside a Changed
    /// handler) runs after it returns, in order. A throwing action goes to the error sink and the queue goes on.
    /// </summary>
    internal sealed class StateEventQueue
    {
        private readonly Queue<Action> _queue = new Queue<Action>();
        private bool _draining;
        public Action<Exception> ErrorSink;

        public int Count { get { return _queue.Count; } }

        public void Post(Action action) { if (action != null) _queue.Enqueue(action); }

        public void Drain()
        {
            if (_draining) return;
            _draining = true;
            try
            {
                while (_queue.Count > 0)
                {
                    Action a = _queue.Dequeue();
                    try { a(); }
                    catch (Exception e) { if (ErrorSink != null) ErrorSink(e); }
                }
            }
            finally { _draining = false; }
        }

        public void Clear() { _queue.Clear(); }
    }

    /// <summary>
    /// The server side of synced state. It owns every store's values, answers subscriptions with full copies, checks
    /// players' changes (store known, ClientWrites rule, key and value, expected value, unchanged, limits, validator),
    /// and sends each frame's changes as one delta per store to the subscribers that asked for that store.
    /// TPeer is the connection type (NetPeer in the game, strings in the tests).
    /// </summary>
    internal sealed class StateServer<TPeer>
    {
        private sealed class Store
        {
            public StateStoreCore Core;
            public StateWriteAccess Access;
            public bool Replicate;
            public int Schema;
            public Func<TPeer, StateChange, StateVerdict> Validator;
        }

        private sealed class Subscriber
        {
            public int Codec;
            public readonly HashSet<string> Requested = new HashSet<string>(StringComparer.Ordinal);
        }

        private readonly Dictionary<string, Store> _stores = new Dictionary<string, Store>(StringComparer.Ordinal);
        private readonly List<Store> _order = new List<Store>();
        private readonly Dictionary<TPeer, Subscriber> _subs = new Dictionary<TPeer, Subscriber>();
        private readonly Action<TPeer, byte[]> _send;
        private readonly Action<StateChange> _changed;
        private readonly Action<StateChange> _persist;
        private readonly Action<string> _logError;
        public readonly StateBudget Budget = new StateBudget();

        /// <summary>Deltas replaced by a full copy because they were over the message limits (for diagnostics and tests).</summary>
        public int OverflowSnapshots;

        public StateServer(Action<TPeer, byte[]> sendState, Action<StateChange> changed, Action<StateChange> persist, Action<string> logError)
        {
            if (sendState == null) throw new ArgumentNullException("sendState");
            _send = sendState;
            _changed = changed;
            _persist = persist;
            _logError = logError;
        }

        public int SubscriberCount { get { return _subs.Count; } }
        public bool HasStore(string id) { return id != null && _stores.ContainsKey(id); }

        /// <summary>
        /// Adds a store with its saved values (may be null). Subscribers that already asked for its id get its full copy.
        /// Returns the saved keys left out (see <see cref="StateStoreCore.LoadPersisted"/>).
        /// </summary>
        public List<string> AddStore(StateStoreCore core, StateWriteAccess access, bool replicate, int schema, Func<TPeer, StateChange, StateVerdict> validator, IDictionary<string, string> saved)
        {
            if (core == null) throw new ArgumentNullException("core");
            if (_stores.ContainsKey(core.Id)) throw new InvalidOperationException("store " + core.Id + " is already added");
            core.Clear();
            core.UseBudget(Budget);
            List<string> skipped = core.LoadPersisted(saved);
            core.Live = true;
            core.ServerSchema = schema;
            var st = new Store { Core = core, Access = access, Replicate = replicate, Schema = schema, Validator = validator };
            _stores[core.Id] = st;
            _order.Add(st);
            if (replicate)
            {
                byte[] snap = null;
                foreach (var kv in _subs)
                {
                    if (!kv.Value.Requested.Contains(core.Id)) continue;
                    if (snap == null) snap = StateCodec.Write(core.Snapshot(schema));
                    _send(kv.Key, snap);
                }
            }
            return skipped;
        }

        /// <summary>Server code's change: checked against the limits only. Changed and persist run now; the delta goes at the next Flush.</summary>
        public StateResult Set(string storeId, string key, string value, bool checkExpected, string expected, out string reason)
        {
            reason = "";
            Store st;
            if (storeId == null || !_stores.TryGetValue(storeId, out st)) return StateResult.NoServerState;
            StateChange change;
            StateResult r = st.Core.TrySet(key, value, checkExpected, expected, out change, out reason);
            if (r == StateResult.Applied) Applied(change);
            return r;
        }

        private void Applied(StateChange change)
        {
            if (_persist != null) _persist(change);
            if (_changed != null) _changed(change);
        }

        /// <summary>Answers one request (Subscribe, Change or Resync) from a peer; returns the reply's bytes.</summary>
        public byte[] OnRequest(TPeer from, bool isAdmin, byte[] request)
        {
            StateMessage m; string error;
            if (!StateCodec.TryRead(request, out m, out error))
                return StateCodec.Write(new StateChangeReply { Result = StateResult.Malformed, Reason = error ?? "" });
            switch (m.Kind)
            {
                case StateMessageKind.Subscribe: return StateCodec.Write(Subscribe(from, (StateSubscribe)m));
                case StateMessageKind.Change: return StateCodec.Write(Change(from, isAdmin, (StateChangeRequest)m));
                case StateMessageKind.Resync: return StateCodec.Write(Resync(from, ((StateResync)m).StoreId));
                default: return StateCodec.Write(new StateChangeReply { Result = StateResult.Malformed, Reason = "not a request" });
            }
        }

        private StateSubscribeReply Subscribe(TPeer from, StateSubscribe s)
        {
            // Pending changes go out first, so the full copies below are the start of this peer's changes.
            Flush();
            Subscriber sub;
            if (!_subs.TryGetValue(from, out sub)) _subs[from] = sub = new Subscriber { Codec = Math.Min((int)StateCodec.Version, s.MaxCodec) };
            var reply = new StateSubscribeReply();
            foreach (var id in s.StoreIds)
            {
                if (!sub.Requested.Contains(id))
                {
                    if (sub.Requested.Count >= StateLimits.MaxStores) continue;
                    sub.Requested.Add(id);
                }
                Store st;
                if (!_stores.TryGetValue(id, out st) || !st.Replicate) continue;
                _send(from, StateCodec.Write(st.Core.Snapshot(st.Schema)));
                reply.Stores.Add(new StateStoreInfo(id, st.Schema, st.Core.Revision));
            }
            return reply;
        }

        private StateChangeReply Change(TPeer from, bool isAdmin, StateChangeRequest c)
        {
            Store st;
            if (!_stores.TryGetValue(c.StoreId, out st)) return new StateChangeReply { Result = StateResult.NoServerState };
            // Every reply carries the store's revision; this side's changes go out first, so the requester holds that revision.
            StateChangeReply reply = ChangeChecked(from, isAdmin, st, c);
            FlushStore(st);
            reply.Revision = st.Core.Revision;
            return reply;
        }

        private StateChangeReply ChangeChecked(TPeer from, bool isAdmin, Store st, StateChangeRequest c)
        {
            if (!StateAccessRules.Allowed(st.Access, isAdmin)) return new StateChangeReply { Result = StateResult.NotAllowed, Reason = st.Access == StateWriteAccess.None ? "only the server changes this store" : "admins only" };
            string reason;
            StateResult r = st.Core.Check(c.Key, c.NewValue, c.HasExpected, c.Expected, out reason);
            if (r != StateResult.Applied) return new StateChangeReply { Result = r, Reason = reason };
            if (st.Validator != null)
            {
                StateVerdict verdict;
                try { verdict = st.Validator(from, new StateChange(st.Core.Id, c.Key, st.Core.Get(c.Key, null), c.NewValue, false)); }
                catch (Exception e)
                {
                    if (_logError != null) _logError("The validator of store " + st.Core.Id + " failed; the change is refused: " + e);
                    return new StateChangeReply { Result = StateResult.Refused, Reason = "validator failed" };
                }
                if (!verdict.Accepted) return new StateChangeReply { Result = StateResult.Refused, Reason = StateLimits.BoundReason(verdict.Reason) };
            }
            StateChange change;
            r = st.Core.TrySet(c.Key, c.NewValue, c.HasExpected, c.Expected, out change, out reason);
            if (r == StateResult.Applied) Applied(change);
            return new StateChangeReply { Result = r, Reason = reason };
        }

        private StateResyncReply Resync(TPeer from, string id)
        {
            Subscriber sub; Store st;
            if (!_subs.TryGetValue(from, out sub) || !sub.Requested.Contains(id) || !_stores.TryGetValue(id, out st) || !st.Replicate)
                return new StateResyncReply { Result = StateResult.NoServerState };
            FlushStore(st);
            _send(from, StateCodec.Write(st.Core.Snapshot(st.Schema)));
            return new StateResyncReply { Result = StateResult.Applied, Revision = st.Core.Revision };
        }

        /// <summary>A peer left: no more messages to it.</summary>
        public void Unsubscribe(TPeer peer) { _subs.Remove(peer); }

        /// <summary>Sends every store's pending changes (once per frame, and before a subscription is answered).</summary>
        public void Flush() { foreach (var st in _order) FlushStore(st); }

        private void FlushStore(Store st)
        {
            StateDelta d = st.Core.TakeDelta();
            if (d == null || !st.Replicate) return;
            List<TPeer> to = null;
            foreach (var kv in _subs) if (kv.Value.Requested.Contains(st.Core.Id)) (to ?? (to = new List<TPeer>())).Add(kv.Key);
            if (to == null) return;
            byte[] bytes;
            if (d.Entries.Count > StateLimits.MaxEntries || StateCodec.DeltaSize(d) > StateCodec.MaxStateMessageBytes)
            {
                // Removed keys count toward neither limit of the store, so one frame's delta can outgrow a message: the
                // subscribers get a full copy at the current revision instead, and later deltas start from it.
                OverflowSnapshots++;
                bytes = StateCodec.Write(st.Core.Snapshot(st.Schema));
            }
            else bytes = StateCodec.Write(d);
            foreach (var p in to) _send(p, bytes);
        }

        public StateStoreCore Core(string id)
        {
            Store st;
            return id != null && _stores.TryGetValue(id, out st) ? st.Core : null;
        }
    }

    /// <summary>
    /// The client side of synced state: asks the server for the stores this side has, applies the full copies and deltas,
    /// detects missing updates (a delta that does not follow what is held, or a reply naming a revision not held) and asks
    /// for a full copy once, and decides when each store's values are final.
    /// </summary>
    internal sealed class StateClient
    {
        private sealed class Entry
        {
            public StateStoreCore Core;
            public bool Requested;
            public bool Settled;
        }

        private readonly Dictionary<string, Entry> _stores = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly List<Entry> _order = new List<Entry>();
        private readonly Action<StateChange> _changed;
        private readonly Action<string> _requestResync;
        private readonly Action<string> _logError;
        private readonly Action<string> _ready;
        private bool _modsKnown, _serverHasState, _answered, _failed, _inFlight;
        private readonly Dictionary<string, List<KeyValuePair<Action, Action>>> _waiting = new Dictionary<string, List<KeyValuePair<Action, Action>>>(StringComparer.Ordinal);
        private int _waitingCount;

        /// <summary>Most requests held at once while the server's synced state is not known yet.</summary>
        public const int MaxWaitingRequests = 1024;

        public StateClient(Action<StateChange> changed, Action<string> requestResync, Action<string> logError, Action<string> ready)
        {
            _changed = changed;
            _requestResync = requestResync;
            _logError = logError;
            _ready = ready;
        }

        public StateSource Source { get { return StateReadiness.Client(false, _modsKnown, _serverHasState, _answered, _failed); } }

        /// <summary>Resync requests sent (for tests and diagnostics).</summary>
        public int ResyncsAsked;

        public void AddStore(StateStoreCore core)
        {
            if (core == null) throw new ArgumentNullException("core");
            if (_stores.ContainsKey(core.Id)) throw new InvalidOperationException("store " + core.Id + " is already added");
            core.Clear();
            core.UseBudget(null);
            var e = new Entry { Core = core };
            _stores[core.Id] = e;
            _order.Add(e);
            if (Source == StateSource.NoServer) Settle(e);
        }

        public StateStoreCore Core(string id)
        {
            Entry e;
            return id != null && _stores.TryGetValue(id, out e) ? e.Core : null;
        }

        /// <summary>The server's mod list is known: whether its hello carries the synced-state entry.</summary>
        public void OnServerModsKnown(bool serverHasState)
        {
            _modsKnown = true;
            _serverHasState = serverHasState;
            if (Source == StateSource.NoServer) foreach (var e in _order) if (!e.Requested) Settle(e);
        }

        /// <summary>The store ids to subscribe to now, or null (nothing new, a subscription in flight, or no server state).</summary>
        public List<string> TakeSubscribeBatch()
        {
            if (_inFlight || !_modsKnown || !_serverHasState || _failed) return null;
            List<string> ids = null;
            foreach (var e in _order)
            {
                if (e.Requested) continue;
                if (ids != null && ids.Count >= StateLimits.MaxStores) break;
                e.Requested = true;
                (ids ?? (ids = new List<string>())).Add(e.Core.Id);
            }
            if (ids != null) _inFlight = true;
            return ids;
        }

        public void OnSubscribeReply(List<string> asked, StateSubscribeReply reply)
        {
            _inFlight = false;
            _answered = true;
            var listed = new Dictionary<string, StateStoreInfo>(StringComparer.Ordinal);
            foreach (var i in reply.Stores) listed[i.StoreId] = i;
            foreach (var id in asked)
            {
                Entry e;
                if (!_stores.TryGetValue(id, out e)) continue;
                StateStoreInfo info;
                if (listed.TryGetValue(id, out info))
                {
                    e.Core.ServerSchema = info.Schema;
                    e.Core.Live = true;
                    if (!e.Core.HasSnapshot || e.Core.Revision < info.Revision)
                        AskResync(e, "the full copy of store " + id + " (revision " + info.Revision + ") did not arrive; asking for it again");
                }
                Settle(e);
            }
        }

        public void OnSubscribeFailed(List<string> asked)
        {
            _inFlight = false;
            _failed = true;
            if (_logError != null) _logError("The server did not answer the synced-state subscription; stores " + string.Join(", ", asked.ToArray()) + " use their defaults (not live) this session.");
            foreach (var e in _order) if (!e.Settled) Settle(e);
        }

        /// <summary>A message on the state channel: a full copy or a delta of one store.</summary>
        public void OnStateMessage(byte[] bytes)
        {
            StateMessage m; string error;
            if (!StateCodec.TryRead(bytes, out m, out error))
            {
                if (_logError != null) _logError("Unreadable synced-state message from the server: " + error);
                return;
            }
            Entry e;
            if (m.Kind == StateMessageKind.Snapshot)
            {
                var s = (StateSnapshot)m;
                if (!_stores.TryGetValue(s.StoreId, out e) || !e.Requested) return; // never asked: nothing to do with it
                foreach (var c in e.Core.ApplySnapshot(s)) Changed(c);
                return;
            }
            if (m.Kind != StateMessageKind.Delta) return;
            var d = (StateDelta)m;
            if (!_stores.TryGetValue(d.StoreId, out e) || !e.Requested) return;
            var changes = new List<StateChange>();
            DeltaFit fit = e.Core.ApplyDelta(d, changes);
            foreach (var c in changes) Changed(c);
            if (fit == DeltaFit.Gap)
                AskResync(e, "missing update from the server for store " + d.StoreId + ": have revision " + (e.Core.HasSnapshot ? e.Core.Revision.ToString(CultureInfo.InvariantCulture) : "none")
                    + ", got changes from " + d.From + "; asking for a full copy");
        }

        /// <summary>The answer to a change request: a revision this side does not hold means an update was lost.</summary>
        public void OnChangeReply(string storeId, StateChangeReply reply)
        {
            Entry e;
            if (reply == null || storeId == null || !_stores.TryGetValue(storeId, out e)) return;
            if (!e.Core.Live || !e.Core.HasSnapshot || e.Core.Resyncing) return;
            if (e.Core.Revision < reply.Revision)
                AskResync(e, "missing update from the server for store " + storeId + ": have revision " + e.Core.Revision + ", the server is at " + reply.Revision + "; asking for a full copy");
        }

        /// <summary>The answer to a resync request (null when it failed).</summary>
        public void OnResyncReply(string storeId, StateResyncReply reply)
        {
            Entry e;
            if (storeId == null || !_stores.TryGetValue(storeId, out e)) return;
            bool waited = e.Core.Resyncing;
            e.Core.Resyncing = false;
            if (reply == null) { if (_logError != null) _logError("The server did not send the full copy of store " + storeId + "; its values may be out of date."); return; }
            if (reply.Result != StateResult.Applied)
            {
                if (_logError != null) _logError("The server refused a full copy of store " + storeId + " (" + reply.Result + "); its values may be out of date.");
                return;
            }
            if ((!e.Core.HasSnapshot || e.Core.Revision < reply.Revision) && _logError != null)
                _logError("The full copy of store " + storeId + " (revision " + reply.Revision + ") did not arrive" + (waited ? "" : " either") + "; its values may be out of date until the next change.");
        }

        private void AskResync(Entry e, string why)
        {
            if (e.Core.Resyncing) return;
            e.Core.Resyncing = true;
            ResyncsAsked++;
            if (_logError != null) _logError(why);
            if (_requestResync != null) _requestResync(e.Core.Id);
        }

        private void Changed(StateChange c) { if (_changed != null) _changed(c); }

        /// <summary>
        /// What to do with a player's Request of store <paramref name="id"/>. A request is never sent before it is known that
        /// the server has the store: an old server (Runeskald without synced state) would get a message on a channel it does
        /// not know, and a server without Runeskald would leave it unanswered until the time-out.
        /// </summary>
        public StateRequestGate RequestGate(string id)
        {
            Entry e;
            if (id == null || !_stores.TryGetValue(id, out e)) return StateRequestGate.NoServer;
            if (e.Settled) return e.Core.Live ? StateRequestGate.Send : StateRequestGate.NoServer;
            return Source == StateSource.NoServer ? StateRequestGate.NoServer : StateRequestGate.Wait;
        }

        /// <summary>Requests held until their store is settled (for tests and diagnostics).</summary>
        public int WaitingCount { get { return _waitingCount; } }

        /// <summary>
        /// Holds a request until store <paramref name="id"/> is settled: then <paramref name="resume"/> runs (after the store's
        /// Ready was posted). <paramref name="drop"/> runs instead when the session ends first. False when too many wait.
        /// </summary>
        public bool Defer(string id, Action resume, Action drop)
        {
            if (resume == null) throw new ArgumentNullException("resume");
            if (_waitingCount >= MaxWaitingRequests) return false;
            List<KeyValuePair<Action, Action>> list;
            if (!_waiting.TryGetValue(id, out list)) _waiting[id] = list = new List<KeyValuePair<Action, Action>>();
            list.Add(new KeyValuePair<Action, Action>(resume, drop));
            _waitingCount++;
            return true;
        }

        /// <summary>The session ends: every held request gets its drop action, once.</summary>
        public void DropWaiting()
        {
            var all = new List<KeyValuePair<Action, Action>>();
            foreach (var list in _waiting.Values) all.AddRange(list);
            _waiting.Clear();
            _waitingCount = 0;
            foreach (var w in all) if (w.Value != null) w.Value();
        }

        private void Settle(Entry e)
        {
            if (e.Settled) return;
            e.Settled = true;
            if (_ready != null) _ready(e.Core.Id);
            List<KeyValuePair<Action, Action>> held;
            if (!_waiting.TryGetValue(e.Core.Id, out held)) return;
            _waiting.Remove(e.Core.Id);
            _waitingCount -= held.Count;
            foreach (var w in held) w.Key();
        }

        /// <summary>True when the store's values are final for this session.</summary>
        public bool IsSettled(string id)
        {
            Entry e;
            return id != null && _stores.TryGetValue(id, out e) && e.Settled;
        }
    }

    /// <summary>How a persisted store's saved values were loaded.</summary>
    internal enum PersistLoad
    {
        /// <summary>No saved values: start empty; the schema key is written with the first change.</summary>
        Fresh,
        /// <summary>Saved under this schema (or with no schema key): loaded as they are.</summary>
        Loaded,
        /// <summary>Saved under an older schema: Migrate upgraded a copy; the file is rewritten with it and the new schema.</summary>
        Migrated,
        /// <summary>Saved by a newer version of the mod: loaded, and the file is not written this session.</summary>
        NewerSchema,
        /// <summary>Migrate failed (or is missing, or the schema key is unreadable): nothing loaded, the file is not written.</summary>
        MigrateFailed,
    }

    /// <summary>The rules for a persisted store's file: loading, migration and write-through.</summary>
    internal static class StatePersistence
    {
        public const string SchemaKey = "\u0001schema";
        /// <summary>World data ids of persisted stores: this prefix plus the store id. Mods cannot open such ids with WorldData.For.</summary>
        public const string FilePrefix = "runeskald.state.";

        /// <summary>The file name stem of a world data id: letters, digits, '.', '-' and '_' kept, every other character '_'.</summary>
        public static string FileStem(string worldDataId)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char c in worldDataId ?? "") sb.Append(char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_' ? c : '_');
            return sb.ToString();
        }

        /// <summary>
        /// True when a mod's world data id would share a file with a persisted store: its file stem starts with the
        /// reserved prefix, in any letter case (save folders do not tell case apart on Windows).
        /// </summary>
        public static bool IsReservedWorldDataId(string worldDataId)
        {
            return FileStem(worldDataId).StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Decides how saved values load. <paramref name="values"/> are the values to load (bad keys and oversize values left
        /// out and listed in <paramref name="skipped"/>); <paramref name="fileValues"/> is the file's new content after a
        /// migration (null when the file stays as it is).
        /// </summary>
        public static PersistLoad Prepare(IDictionary<string, string> saved, int currentSchema, Action<int, IDictionary<string, string>> migrate,
            out Dictionary<string, string> values, out Dictionary<string, string> fileValues, out List<string> skipped, out string error)
        {
            values = new Dictionary<string, string>(StringComparer.Ordinal);
            fileValues = null;
            skipped = new List<string>();
            error = null;
            if (saved == null || saved.Count == 0) return PersistLoad.Fresh;
            var copy = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in saved) if (kv.Key != SchemaKey) copy[kv.Key] = kv.Value;
            string schemaText;
            int savedSchema = currentSchema;
            if (saved.TryGetValue(SchemaKey, out schemaText) && !int.TryParse(schemaText, NumberStyles.Integer, CultureInfo.InvariantCulture, out savedSchema))
            {
                error = "its schema version '" + schemaText + "' is not a number";
                return PersistLoad.MigrateFailed;
            }
            PersistLoad result = PersistLoad.Loaded;
            if (savedSchema > currentSchema) result = PersistLoad.NewerSchema;
            else if (savedSchema < currentSchema)
            {
                if (migrate == null) { error = "it was saved under schema " + savedSchema + ", this version uses " + currentSchema + " and the store has no Migrate"; return PersistLoad.MigrateFailed; }
                try { migrate(savedSchema, copy); }
                catch (Exception e) { error = "Migrate from schema " + savedSchema + " to " + currentSchema + " failed: " + e; return PersistLoad.MigrateFailed; }
                fileValues = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var kv in copy) if (kv.Key != SchemaKey && kv.Value != null) fileValues[kv.Key] = kv.Value;
                fileValues[SchemaKey] = currentSchema.ToString(CultureInfo.InvariantCulture);
                result = PersistLoad.Migrated;
            }
            foreach (var kv in copy)
            {
                string reason;
                if (kv.Key == SchemaKey || kv.Value == null) continue;
                if (StateLimits.KeyProblem(kv.Key) != null || StateLimits.ValueCheck(kv.Value, out reason) != StateResult.Applied) { skipped.Add(kv.Key); continue; }
                values[kv.Key] = kv.Value;
            }
            skipped.Sort(StringComparer.Ordinal);
            return result;
        }

        /// <summary>Applies the load result to the store's file: rewritten after a migration, write-blocked for a newer schema or a failed migration.</summary>
        public static void ApplyLoad(KvStore file, PersistLoad load, Dictionary<string, string> fileValues)
        {
            if (file == null) return;
            if (load == PersistLoad.NewerSchema || load == PersistLoad.MigrateFailed) { file.WriteBlocked = true; return; }
            if (load != PersistLoad.Migrated || fileValues == null || file.WriteBlocked) return;
            file.Data.Clear();
            foreach (var kv in fileValues) file.Data[kv.Key] = kv.Value;
            file.Dirty = true;
        }

        /// <summary>Writes one applied change through to the file (and the schema key when it is missing). False when the file is write-blocked.</summary>
        public static bool Write(KvStore file, string key, string value, int schema)
        {
            if (file == null || file.WriteBlocked) return false;
            string old;
            bool had = file.Data.TryGetValue(key, out old);
            if (value == null) { if (had) { file.Data.Remove(key); file.Dirty = true; } }
            else if (!had || old != value) { file.Data[key] = value; file.Dirty = true; }
            string schemaText = schema.ToString(CultureInfo.InvariantCulture);
            string savedSchema;
            if (!file.Data.TryGetValue(SchemaKey, out savedSchema) || savedSchema != schemaText) { file.Data[SchemaKey] = schemaText; file.Dirty = true; }
            return true;
        }
    }
}
