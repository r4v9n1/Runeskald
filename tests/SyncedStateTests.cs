using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    /// <summary>
    /// Synced state (Runeskald.State) on a simulated network: one server and any number of clients. Every message is
    /// encoded to bytes and decoded again by StateCodec, and travels with a per-link delay in frames, first in first out per
    /// link (as the game's connection does). Requests from the local player (single player, host) take one frame each way,
    /// like the RuneNet loopback. The server's pending changes are flushed at the end of every frame, like SyncedState.Tick.
    /// </summary>
    internal static partial class Program
    {
        private sealed class SimStateNet
        {
            private sealed class Item { public int Due; public long Seq; public string Link; public Action Run; }

            public int Frame;
            public readonly StateServer<string> Server;
            public readonly Dictionary<string, SimStateClient> Clients = new Dictionary<string, SimStateClient>();
            public readonly List<StateChange> ServerChanges = new List<StateChange>();
            public readonly List<string> Errors = new List<string>();
            /// <summary>Return true to lose a state message (snapshot or delta) to a client.</summary>
            public Func<string, StateMessage, bool> DropState;
            public int LocalLatency = 1;
            private readonly List<Item> _queue = new List<Item>();
            private readonly Dictionary<string, int> _lastDue = new Dictionary<string, int>();
            private long _seq;

            public SimStateNet()
            {
                Server = new StateServer<string>(SendState, c => ServerChanges.Add(c), null, e => Errors.Add(e));
            }

            public StateStoreCore AddServerStore(string id, StateWriteAccess access = StateWriteAccess.Anyone, Func<string, StateChange, StateVerdict> validator = null,
                bool replicate = true, int maxEntries = 0, IDictionary<string, string> saved = null)
            {
                var core = new StateStoreCore(id, maxEntries, 0);
                Server.AddStore(core, access, replicate, 1, validator, saved);
                return core;
            }

            public SimStateClient AddClient(string name, bool admin = false, int latency = 2)
            {
                var c = new SimStateClient(this, name, admin, latency);
                Clients[name] = c;
                return c;
            }

            public void Enqueue(string link, int latency, Action run)
            {
                int due = Frame + Math.Max(1, latency);
                int last;
                if (_lastDue.TryGetValue(link, out last) && last > due) due = last;
                _lastDue[link] = due;
                _queue.Add(new Item { Due = due, Seq = _seq++, Link = link, Run = run });
            }

            public void DropLink(string link) { _queue.RemoveAll(i => i.Link == link); }

            private void SendState(string peer, byte[] bytes)
            {
                SimStateClient c;
                if (!Clients.TryGetValue(peer, out c) || !c.Connected) throw new Exception("state sent to " + peer + ", which is not connected");
                c.StateSent++;
                StateMessage m; string error;
                if (!StateCodec.TryRead(bytes, out m, out error)) throw new Exception("server wrote an unreadable message: " + error);
                if (m.Kind == StateMessageKind.Snapshot) c.SnapshotsSent++;
                if (m.Kind == StateMessageKind.Delta) c.DeltasSent++;
                if (DropState != null && DropState(peer, m)) return;
                Enqueue("s>" + peer, c.Latency, () => { if (c.Connected) c.Client.OnStateMessage(bytes); });
            }

            /// <summary>The local player's request to its own server (single player, host): handled next frame, answered the frame after.</summary>
            public void LocalRequest(StateMessage request, Action<StateMessage> onReply)
            {
                byte[] bytes = StateCodec.Write(request);
                Enqueue("local>s", LocalLatency, () =>
                {
                    byte[] reply = Server.OnRequest("local", true, bytes);
                    Enqueue("s>local", LocalLatency, () => onReply(Read(reply)));
                });
            }

            public void Step()
            {
                Frame++;
                while (true)
                {
                    Item next = null;
                    foreach (var i in _queue) if (i.Due <= Frame && (next == null || i.Seq < next.Seq)) next = i;
                    if (next == null) break;
                    _queue.Remove(next);
                    next.Run();
                }
                Server.Flush();
            }

            public void Run(int frames) { for (int i = 0; i < frames; i++) Step(); }
        }

        private sealed class SimStateClient
        {
            private readonly SimStateNet _net;
            public readonly string Name;
            public readonly bool Admin;
            public int Latency;
            public bool Connected = true;
            public readonly StateClient Client;
            public readonly Dictionary<string, StateStoreCore> Stores = new Dictionary<string, StateStoreCore>();
            public readonly List<StateChange> Changes = new List<StateChange>();
            public readonly List<string> Ready = new List<string>();
            public readonly List<string> Errors = new List<string>();
            public int RequestsSent, StateSent, SnapshotsSent, DeltasSent;
            private readonly Dictionary<long, Action> _pendingFail = new Dictionary<long, Action>();
            private long _nextId;

            public SimStateClient(SimStateNet net, string name, bool admin, int latency)
            {
                _net = net; Name = name; Admin = admin; Latency = latency;
                Client = new StateClient(c => Changes.Add(c), Resync, e => Errors.Add(e), id => Ready.Add(id));
            }

            public StateStoreCore AddStore(string id)
            {
                var core = new StateStoreCore(id, 0, 0);
                Stores[id] = core;
                Client.AddStore(core);
                Pump();
                return core;
            }

            public void Join(bool serverHasState) { Client.OnServerModsKnown(serverHasState); Pump(); }

            public void Pump()
            {
                List<string> ids = Client.TakeSubscribeBatch();
                if (ids == null) return;
                var s = new StateSubscribe();
                s.StoreIds.AddRange(ids);
                Send(s, reply => { Client.OnSubscribeReply(ids, (StateSubscribeReply)reply); Pump(); }, () => Client.OnSubscribeFailed(ids));
            }

            private void Resync(string id)
            {
                Send(new StateResync { StoreId = id }, reply => Client.OnResyncReply(id, (StateResyncReply)reply), () => Client.OnResyncReply(id, null));
            }

            public void Request(string store, string key, string value, Action<StateResult, string> done, bool cas = false, string expected = null)
            {
                // The same gate as SyncedState.Request.
                StateRequestGate gate = Client.RequestGate(store);
                if (gate == StateRequestGate.NoServer) { done(StateResult.NoServerState, ""); return; }
                if (gate == StateRequestGate.Wait)
                {
                    if (!Client.Defer(store, () => Request(store, key, value, done, cas, expected), () => done(StateResult.NoSession, ""))) done(StateResult.Failed, "");
                    return;
                }
                Send(new StateChangeRequest { StoreId = store, Key = key, NewValue = value, HasExpected = cas, Expected = expected },
                    reply => { var r = (StateChangeReply)reply; Client.OnChangeReply(store, r); done(r.Result, r.Reason); },
                    () => done(StateResult.Failed, ""));
            }

            private void Send(StateMessage request, Action<StateMessage> onReply, Action onFail)
            {
                if (!Connected) { onFail(); return; }
                RequestsSent++;
                long id = _nextId++;
                _pendingFail[id] = onFail;
                byte[] bytes = StateCodec.Write(request);
                _net.Enqueue(Name + ">s", Latency, () =>
                {
                    if (!Connected) return;
                    byte[] reply = _net.Server.OnRequest(Name, Admin, bytes);
                    _net.Enqueue("s>" + Name, Latency, () =>
                    {
                        if (!Connected || !_pendingFail.Remove(id)) return;
                        onReply(Read(reply));
                    });
                });
            }

            public void Disconnect()
            {
                Connected = false;
                _net.Server.Unsubscribe(Name);
                _net.DropLink(Name + ">s");
                _net.DropLink("s>" + Name);
                var fails = new List<Action>(_pendingFail.Values);
                _pendingFail.Clear();
                foreach (var f in fails) f();
            }
        }

        private static StateMessage Read(byte[] bytes)
        {
            StateMessage m; string error;
            if (!StateCodec.TryRead(bytes, out m, out error)) throw new Exception("unreadable message: " + error);
            return m;
        }

        private static StateMessage RoundTrip(StateMessage m) { return Read(StateCodec.Write(m)); }

        private static bool SameValues(StateStoreCore a, StateStoreCore b)
        {
            if (a.Count != b.Count) return false;
            foreach (var k in a.SortedKeys(null)) if (a.Get(k, null) != b.Get(k, null)) return false;
            return true;
        }

        private static StateResult SetOn(StateServer<string> server, string store, string key, string value)
        {
            string reason;
            return server.Set(store, key, value, false, null, out reason);
        }

        // ---------------- codec ----------------

        private static void StateCodecRoundTrip()
        {
            string odd = "ÆØÅ 日本 \U0001F600 line\nbreak = \\ \"q\"";
            var snap = (StateSnapshot)RoundTrip(new StateSnapshot { StoreId = "me.mod.board", Schema = 3, Revision = 42, Entries = { new StateEntry("a", ""), new StateEntry("b" + odd, odd) } });
            Check(snap.StoreId == "me.mod.board" && snap.Schema == 3 && snap.Revision == 42 && snap.Entries.Count == 2, "snapshot header");
            Check(snap.Entries[0].Value == "" && snap.Entries[1].Key == "b" + odd && snap.Entries[1].Value == odd, "snapshot entries keep awkward text and the empty value");
            var delta = (StateDelta)RoundTrip(new StateDelta { StoreId = "x", From = 5, To = 9, Entries = { new StateEntry("k", null), new StateEntry("e", ""), new StateEntry(odd, odd) } });
            Check(delta.From == 5 && delta.To == 9 && delta.Entries[0].Value == null && delta.Entries[1].Value == "" && delta.Entries[2].Value == odd, "delta: absent and empty values differ");
            var sub = (StateSubscribe)RoundTrip(new StateSubscribe { StoreIds = { "a", "b.c" } });
            Check(sub.MaxCodec == 1 && sub.StoreIds.Count == 2 && sub.StoreIds[1] == "b.c", "subscribe");
            var subReply = (StateSubscribeReply)RoundTrip(new StateSubscribeReply { Stores = { new StateStoreInfo("a", 2, 77) } });
            Check(subReply.Stores.Count == 1 && subReply.Stores[0].Schema == 2 && subReply.Stores[0].Revision == 77, "subscribe reply carries schema and revision");
            var ch = (StateChangeRequest)RoundTrip(new StateChangeRequest { StoreId = "a", Key = odd, NewValue = null });
            Check(ch.Key == odd && ch.NewValue == null && !ch.HasExpected, "change without expected");
            ch = (StateChangeRequest)RoundTrip(new StateChangeRequest { StoreId = "a", Key = "k", NewValue = "", HasExpected = true, Expected = null });
            Check(ch.NewValue == "" && ch.HasExpected && ch.Expected == null, "change with expected absent");
            ch = (StateChangeRequest)RoundTrip(new StateChangeRequest { StoreId = "a", Key = "k", NewValue = "2", HasExpected = true, Expected = "1" });
            Check(ch.Expected == "1", "change with expected value");
            var cr = (StateChangeReply)RoundTrip(new StateChangeReply { Result = StateResult.Refused, Reason = "no " + odd, Revision = 12 });
            Check(cr.Result == StateResult.Refused && cr.Reason == "no " + odd && cr.Revision == 12, "change reply");
            var rs = (StateResync)RoundTrip(new StateResync { StoreId = "z-1_2.3" });
            Check(rs.StoreId == "z-1_2.3", "resync");
            var rr = (StateResyncReply)RoundTrip(new StateResyncReply { Result = StateResult.NoServerState, Revision = 0 });
            Check(rr.Result == StateResult.NoServerState, "resync reply");
        }

        private static void ExpectRefused(byte[] bytes, string what)
        {
            StateMessage m; string error;
            bool ok;
            try { ok = StateCodec.TryRead(bytes, out m, out error); }
            catch (Exception e) { throw new Exception(what + ": threw " + e.GetType().Name); }
            Check(!ok, what + " was accepted");
        }

        private static byte[] Raw(Action<BinaryWriter> write)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms, new UTF8Encoding(false));
            write(w);
            w.Flush();
            return ms.ToArray();
        }

        private static void RawKey(BinaryWriter w, string key) { byte[] b = Encoding.UTF8.GetBytes(key); w.Write((ushort)b.Length); w.Write(b); }

        private static void StateCodecBadInput()
        {
            byte[] good = StateCodec.Write(new StateSnapshot { StoreId = "s", Revision = 3, Entries = { new StateEntry("a", "1"), new StateEntry("b", "22") } });
            for (int n = 0; n < good.Length; n++) { var cut = new byte[n]; Array.Copy(good, cut, n); ExpectRefused(cut, "snapshot cut at " + n); }
            byte[] change = StateCodec.Write(new StateChangeRequest { StoreId = "s", Key = "k", NewValue = "v", HasExpected = true, Expected = "e" });
            for (int n = 0; n < change.Length; n++) { var cut = new byte[n]; Array.Copy(change, cut, n); ExpectRefused(cut, "change cut at " + n); }
            var trailing = new byte[good.Length + 1]; Array.Copy(good, trailing, good.Length); ExpectRefused(trailing, "trailing byte");
            ExpectRefused(new byte[] { 99, 1 }, "unknown kind");
            var v2 = (byte[])good.Clone(); v2[1] = 2; ExpectRefused(v2, "codec version 2");
            ExpectRefused(Raw(w => { w.Write((byte)1); w.Write((byte)1); RawKey(w, "s"); w.Write(1); w.Write(0L); w.Write(StateLimits.MaxEntries + 1); }), "snapshot count over MaxEntries");
            ExpectRefused(Raw(w => { w.Write((byte)10); w.Write((byte)1); w.Write((byte)1); w.Write(StateLimits.MaxStores + 1); }), "subscribe count over MaxStores");
            ExpectRefused(Raw(w => { w.Write((byte)1); w.Write((byte)1); RawKey(w, "s"); w.Write(1); w.Write(0L); w.Write(1); RawKey(w, new string('k', 257)); w.Write(0); }), "key over 256 bytes");
            // Announces 65537 value bytes but carries 1: refused on the length, before any read of that size.
            ExpectRefused(Raw(w => { w.Write((byte)1); w.Write((byte)1); RawKey(w, "s"); w.Write(1); w.Write(0L); w.Write(1); RawKey(w, "k"); w.Write(65537); w.Write((byte)1); }), "value over 65536 bytes");
            ExpectRefused(Raw(w => { w.Write((byte)1); w.Write((byte)1); RawKey(w, "s"); w.Write(1); w.Write(0L); w.Write(1); RawKey(w, "k"); w.Write(int.MaxValue); }), "value length int.MaxValue");
            ExpectRefused(Raw(w => { w.Write((byte)2); w.Write((byte)1); RawKey(w, "s"); w.Write(5L); w.Write(5L); w.Write(1); RawKey(w, "k"); w.Write((byte)0); }), "delta to <= from");
            ExpectRefused(Raw(w => { w.Write((byte)2); w.Write((byte)1); RawKey(w, "s"); w.Write(1L); w.Write(2L); w.Write(2); RawKey(w, "k"); w.Write((byte)0); RawKey(w, "k"); w.Write((byte)0); }), "duplicate key in a delta");
            ExpectRefused(Raw(w => { w.Write((byte)1); w.Write((byte)1); RawKey(w, "s"); w.Write(1); w.Write(0L); w.Write(2); RawKey(w, "k"); w.Write(0); RawKey(w, "k"); w.Write(0); }), "duplicate key in a snapshot");
            ExpectRefused(Raw(w => { w.Write((byte)2); w.Write((byte)1); RawKey(w, "s"); w.Write(1L); w.Write(2L); w.Write(1); RawKey(w, "\u0001schema"); w.Write((byte)0); }), "reserved U+0001 key");
            ExpectRefused(Raw(w => { w.Write((byte)14); w.Write((byte)1); RawKey(w, "bad id"); }), "store id with a space");
            ExpectRefused(Raw(w => { w.Write((byte)13); w.Write((byte)1); w.Write(99); w.Write((ushort)0); w.Write(0L); }), "unknown result");
            ExpectRefused(Raw(w => { w.Write((byte)14); w.Write((byte)1); w.Write((ushort)2); w.Write((byte)0xC3); w.Write((byte)0x28); }), "invalid UTF-8");
            var rnd = new Random(1222);
            for (int i = 0; i < 500; i++)
            {
                byte[] junk = new byte[rnd.Next(0, 200)];
                rnd.NextBytes(junk);
                if (junk.Length > 1 && i % 2 == 0) { junk[0] = (byte)new[] { 1, 2, 10, 11, 12, 13, 14, 15 }[rnd.Next(8)]; junk[1] = 1; }
                StateMessage m; string error;
                try { StateCodec.TryRead(junk, out m, out error); }
                catch (Exception e) { throw new Exception("random bytes #" + i + " threw " + e.GetType().Name); }
            }
        }

        private static void StateReasonByteBound()
        {
            string cjk = new string('日', 300); // 3 UTF-8 bytes each
            string bound = StateLimits.BoundReason(cjk);
            Check(Encoding.UTF8.GetByteCount(bound) <= StateLimits.MaxReasonBytes && bound.Length == 170, "CJK reason cut to 512 bytes at a character boundary (" + bound.Length + " chars)");
            var r = (StateChangeReply)RoundTrip(new StateChangeReply { Result = StateResult.Refused, Reason = cjk });
            Check(r.Reason == bound, "a 900-byte reason is written cut, never refused by the writer");
            string emoji = string.Concat(System.Linq.Enumerable.Repeat("\U0001F600", 200)); // surrogate pairs, 4 bytes each
            string eb = StateLimits.BoundReason(emoji);
            Check(eb.Length == 256 && !char.IsHighSurrogate(eb[eb.Length - 1]), "no pair is split");
            Check(StateLimits.BoundReason(new string('x', 300)).Length == 256, "ASCII reason cut to 256 characters");
            Check(StateLimits.BoundReason("a\uD800b") == "a�b", "lone surrogate replaced");
        }

        private static void StateIdsAndKeys()
        {
            Check(StateLimits.StoreIdProblem(null) != null && StateLimits.StoreIdProblem("") != null, "empty id refused");
            Check(StateLimits.StoreIdProblem(new string('a', 129)) != null && StateLimits.StoreIdProblem(new string('a', 128)) == null, "id length 128");
            Check(StateLimits.StoreIdProblem("a/b") != null && StateLimits.StoreIdProblem("a b") != null && StateLimits.StoreIdProblem("æ") != null, "'/', space and non-ASCII refused");
            Check(StateLimits.StoreIdProblem("r4v9n1.runeskald.example-board_2") == null, "normal id accepted");
            Check(StateLimits.KeyProblem(null) != null && StateLimits.KeyProblem("") != null, "empty key refused");
            Check(StateLimits.KeyProblem(new string('k', 256)) == null && StateLimits.KeyProblem(new string('k', 257)) != null, "256 bytes ok, 257 refused");
            Check(StateLimits.KeyProblem(new string('日', 85)) == null && StateLimits.KeyProblem(new string('日', 86)) != null, "multi-byte characters counted as bytes");
            Check(StateLimits.KeyProblem("\u0001x") != null && StateLimits.KeyProblem("x\u0001") == null, "only a leading U+0001 is reserved");
            Check(StateLimits.KeyProblem("a\uD800") != null, "lone surrogate key refused");
        }

        // ---------------- store core ----------------

        private static void StateStoreCoreBasics()
        {
            var s = new StateStoreCore("s", 0, 0);
            StateChange c; string reason;
            Check(s.TrySet("a", "1", false, null, out c, out reason) == StateResult.Applied && s.Revision == 1 && c.OldValue == null && c.NewValue == "1", "set applies, revision 1");
            s.TakeDelta();
            Check(s.TrySet("a", "1", false, null, out c, out reason) == StateResult.Unchanged && s.Revision == 1 && !s.HasPending, "same text is Unchanged, no revision, no delta");
            Check(s.TrySet("zz", null, false, null, out c, out reason) == StateResult.Unchanged && s.Revision == 1, "removing an absent key is Unchanged");
            Check(s.TrySet("a", null, false, null, out c, out reason) == StateResult.Applied && c.Removed && s.Count == 0 && s.Bytes == 0, "remove applies and frees its bytes");
            Check(s.TrySet("\u0001x", "1", false, null, out c, out reason) == StateResult.BadKey, "reserved key BadKey");
            Check(s.TrySet("v", "a\uDC00", false, null, out c, out reason) == StateResult.Refused, "invalid text value refused");
        }

        private static void StateStoreCoreLimits()
        {
            var s = new StateStoreCore("s", 3, 200);
            StateChange c; string reason;
            Check(s.TrySet("big", new string('v', 65537), false, null, out c, out reason) == StateResult.TooLarge, "65537-byte value TooLarge");
            Check(s.TrySet("a", "1", false, null, out c, out reason) == StateResult.Applied, "a");
            Check(s.TrySet("b", "1", false, null, out c, out reason) == StateResult.Applied, "b");
            Check(s.TrySet("c", "1", false, null, out c, out reason) == StateResult.Applied, "c");
            long rev = s.Revision, bytes = s.Bytes;
            var before = s.TakeDelta();
            Check(s.TrySet("d", "1", false, null, out c, out reason) == StateResult.TooLarge, "entry MaxEntries+1 TooLarge");
            Check(s.Revision == rev && s.Bytes == bytes && !s.HasPending && s.Count == 3 && before.Entries.Count == 3, "refusal changed nothing");
            Check(s.TrySet("a", new string('x', 200), false, null, out c, out reason) == StateResult.TooLarge && s.Get("a", null) == "1" && s.Bytes == bytes, "over MaxBytes TooLarge, unchanged");
            Check(s.TrySet("a", new string('x', 160), false, null, out c, out reason) == StateResult.Applied, "growing within MaxBytes");
            long full = s.Bytes;
            Check(s.TrySet("b", "12", false, null, out c, out reason) == StateResult.TooLarge || full + 1 <= 200, "byte budget is enforced");
            Check(s.TrySet("a", "y", false, null, out c, out reason) == StateResult.Applied && s.Bytes < full, "replacing with a smaller value under a full budget is allowed");
            // The server's total over every store
            var budget = new StateBudget { Max = 100 };
            var s1 = new StateStoreCore("one", 0, 0); s1.UseBudget(budget);
            var s2 = new StateStoreCore("two", 0, 0); s2.UseBudget(budget);
            Check(s1.TrySet("k", new string('a', 60), false, null, out c, out reason) == StateResult.Applied, "first store within the total");
            Check(s2.TrySet("k", new string('a', 60), false, null, out c, out reason) == StateResult.TooLarge && s2.Count == 0, "second store over the server's total is TooLarge");
            s1.Clear();
            Check(budget.Used == 0 && s2.TrySet("k", new string('a', 60), false, null, out c, out reason) == StateResult.Applied, "clearing returns the bytes to the total");
            bool threw = false;
            try { new StateStoreCore("x", StateLimits.MaxEntries + 1, 0); } catch (ArgumentException) { threw = true; }
            Check(threw, "MaxEntries over the limit refused");
            threw = false;
            try { new StateStoreCore("x", 0, StateLimits.MaxStoreBytes + 1); } catch (ArgumentException) { threw = true; }
            Check(threw, "MaxBytes over the limit refused");
        }

        private static void StateCompareAndSet()
        {
            var net = new SimStateNet();
            int calls = 0;
            net.AddServerStore("cas", StateWriteAccess.Anyone, (p, ch) => { calls++; return StateVerdict.Accept(); });
            Check(SetOn(net.Server, "cas", "k", "1") == StateResult.Applied, "setup");
            string reason;
            Check(net.Server.Set("cas", "k", "2", true, "1", out reason) == StateResult.Applied, "matching expected applies");
            Check(net.Server.Set("cas", "k", "3", true, "1", out reason) == StateResult.Conflict, "stale expected Conflict");
            Check(net.Server.Set("cas", "new", "x", true, null, out reason) == StateResult.Applied, "expected null means absent");
            Check(net.Server.Set("cas", "new", "y", true, null, out reason) == StateResult.Conflict, "expected absent but present Conflict");
            var a = net.AddClient("A");
            a.AddStore("cas");
            a.Join(true);
            net.Run(10);
            var results = new List<StateResult>();
            a.Request("cas", "k", "2", (r, why) => results.Add(r), true, "1"); // stale and same text: Conflict, not Unchanged
            net.Run(10);
            Check(results.Count == 1 && results[0] == StateResult.Conflict && calls == 0, "Conflict is decided before Unchanged and before the validator");
        }

        private static void StateDeltaCoalescing()
        {
            var s = new StateStoreCore("s", 0, 0);
            StateChange c; string reason;
            s.TrySet("z", "A", false, null, out c, out reason);
            s.TrySet("a", "1", false, null, out c, out reason);
            s.TakeDelta();
            s.TrySet("z", "B", false, null, out c, out reason);
            s.TrySet("y", "1", false, null, out c, out reason);
            s.TrySet("z", "C", false, null, out c, out reason);
            s.TrySet("y", null, false, null, out c, out reason);
            s.TrySet("a", "2", false, null, out c, out reason);
            s.TrySet("a", "1", false, null, out c, out reason);
            var d = s.TakeDelta();
            Check(d.From == 2 && d.To == 8, "from/to span every change (" + d.From + ".." + d.To + ")");
            Check(d.Entries.Count == 3 && d.Entries[0].Key == "z" && d.Entries[0].Value == "C" && d.Entries[1].Key == "y" && d.Entries[1].Value == null && d.Entries[2].Key == "a" && d.Entries[2].Value == "1",
                "A->B->C sends C once; set then remove sends remove; first-change order");
            var client = new StateStoreCore("s", 0, 0);
            client.ApplySnapshot(new StateSnapshot { StoreId = "s", Revision = 2, Entries = { new StateEntry("a", "1"), new StateEntry("z", "A") } });
            var changes = new List<StateChange>();
            Check(client.ApplyDelta(d, changes) == DeltaFit.Apply && client.Revision == 8, "applied");
            Check(changes.Count == 1 && changes[0].Key == "z", "A->B->A sends A and the client sees no Changed for it");
            Check(s.TakeDelta() == null, "nothing pending after taking");
        }

        private static void StateDeltaRuleCases()
        {
            Check(StateDeltaRule.Classify(5, 3, 5) == DeltaFit.AlreadyHave && StateDeltaRule.Classify(5, 1, 4) == DeltaFit.AlreadyHave, "to <= have");
            Check(StateDeltaRule.Classify(5, 5, 7) == DeltaFit.Apply, "from == have");
            Check(StateDeltaRule.Classify(5, 3, 7) == DeltaFit.Apply, "from < have < to");
            Check(StateDeltaRule.Classify(5, 6, 7) == DeltaFit.Gap, "from > have");
            // A full copy taken mid-frame: the delta started before it; applying gives the server's final state.
            var server = new StateStoreCore("s", 0, 0);
            StateChange c; string reason;
            server.TrySet("a", "1", false, null, out c, out reason);
            server.TrySet("b", "1", false, null, out c, out reason);
            var mid = server.Snapshot(1);
            server.TrySet("a", "2", false, null, out c, out reason);
            var d = server.TakeDelta();
            var client = new StateStoreCore("s", 0, 0);
            client.ApplySnapshot(mid);
            var changes = new List<StateChange>();
            Check(client.ApplyDelta(d, changes) == DeltaFit.Apply && SameValues(client, server) && client.Revision == server.Revision, "overlapping delta ends equal");
            Check(changes.Count == 1 && changes[0].Key == "a", "only the real change fires");
        }

        private static void StateAccessRulesCases()
        {
            Check(!StateAccessRules.Allowed(StateWriteAccess.None, true) && !StateAccessRules.Allowed(StateWriteAccess.None, false), "None refuses everyone, also admins and the local peer");
            Check(StateAccessRules.Allowed(StateWriteAccess.AdminOnly, true) && !StateAccessRules.Allowed(StateWriteAccess.AdminOnly, false), "AdminOnly");
            Check(StateAccessRules.Allowed(StateWriteAccess.Anyone, false) && StateAccessRules.Allowed(StateWriteAccess.Anyone, true), "Anyone");
        }

        private static void StateReadinessCases()
        {
            Check(StateReadiness.Client(true, true, true, false, false) == StateSource.Local && StateReadiness.Client(true, false, false, false, false) == StateSource.Local,
                "a server session never subscribes, also when ServerModsKnown fires there");
            Check(StateReadiness.Client(false, false, true, false, false) == StateSource.Waiting, "waiting until mods are known");
            Check(StateReadiness.Client(false, true, false, false, false) == StateSource.NoServer, "server without the synced-state hello entry (vanilla, 1.0.2) -> NoServer");
            Check(StateReadiness.Client(false, true, true, false, false) == StateSource.Waiting, "server with it: waiting for the answer");
            Check(StateReadiness.Client(false, true, true, true, false) == StateSource.Live, "answered -> Live");
            Check(StateReadiness.Client(false, true, true, false, true) == StateSource.NoServer, "subscription failed -> NoServer");
            // An old server (no entry): no Subscribe at all, stores Ready and not live.
            var net = new SimStateNet();
            var a = net.AddClient("A");
            var core = a.AddStore("x");
            Check(a.Ready.Count == 0, "not ready before the server's mods are known");
            a.Join(false);
            net.Run(5);
            Check(a.RequestsSent == 0 && a.Ready.Count == 1 && !core.Live, "no Subscribe sent to a server without synced state; Ready, not live");
        }

        // ---------------- simulated sessions ----------------

        private static void StateSimSinglePlayer()
        {
            var net = new SimStateNet();
            var store = net.AddServerStore("board", StateWriteAccess.AdminOnly, (p, c) => c.NewValue.Length > 5 ? StateVerdict.Refuse("too long") : StateVerdict.Accept());
            var results = new List<string>();
            int start = net.Frame;
            int appliedAt = -1;
            net.LocalRequest(new StateChangeRequest { StoreId = "board", Key = "note", NewValue = "hello" }, r =>
            {
                var cr = (StateChangeReply)r;
                results.Add(cr.Result + ":" + store.Get("note", null) + ":" + (net.Frame - start));
            });
            net.Step();
            appliedAt = net.ServerChanges.Count;
            Check(appliedAt == 1 && store.Get("note", null) == "hello", "applied one frame later through access and validator");
            Check(results.Count == 0, "reply not yet");
            net.Step();
            Check(results.Count == 1 && results[0] == "Applied:hello:2", "reply one frame after, done sees the new value (" + (results.Count > 0 ? results[0] : "") + ")");
            Check(net.ServerChanges.Count == 1, "Changed fired exactly once");
            net.LocalRequest(new StateChangeRequest { StoreId = "board", Key = "note", NewValue = "toolong" }, r => results.Add(((StateChangeReply)r).Result + ":" + ((StateChangeReply)r).Reason));
            net.Run(2);
            Check(results[1] == "Refused:too long" && store.Get("note", null) == "hello", "validator refusal reaches the local player");
        }

        private static void StateSimHostAndClient()
        {
            var net = new SimStateNet();
            var host = net.AddServerStore("s", StateWriteAccess.Anyone);
            var c = net.AddClient("C");
            var cs = c.AddStore("s");
            c.Join(true);
            net.Run(10);
            Check(cs.Live && c.Ready.Count == 1, "client live and ready");
            int deltas = c.DeltasSent;
            SetOn(net.Server, "s", "a", "1"); SetOn(net.Server, "s", "a", "2"); SetOn(net.Server, "s", "b", "1");
            net.Run(10);
            Check(c.DeltasSent == deltas + 1 && SameValues(cs, host) && cs.Revision == host.Revision, "host Sets of one frame reach the client as one delta");
            string seen = null;
            int changedBefore = -1;
            c.Request("s", "x", "fromclient", (r, why) => { seen = r + ":" + cs.Get("x", null); changedBefore = c.Changes.FindIndex(ch => ch.Key == "x"); });
            net.Run(10);
            Check(host.Get("x", null) == "fromclient", "applied on the server");
            Check(seen == "Applied:fromclient" && changedBefore >= 0, "the client's Changed fired before done(Applied), and Get returns the new value inside done");
        }

        private static void StateSimDedicatedStress()
        {
            var rnd = new Random(1222);
            var net = new SimStateNet();
            var server = net.AddServerStore("w", StateWriteAccess.Anyone);
            var a = net.AddClient("A", false, 2);
            var b = net.AddClient("B", false, 3);
            var sa = a.AddStore("w");
            var sb = b.AddStore("w");
            a.Join(true); b.Join(true);
            net.Run(10);
            int applied = 0, conflicts = 0;
            string[] keys = { "a", "b", "c", "d" };
            for (int round = 0; round < 40; round++)
            {
                a.Latency = rnd.Next(1, 5); b.Latency = rnd.Next(1, 5);
                for (int i = 0; i < 6; i++)
                {
                    int who = rnd.Next(3);
                    int what = rnd.Next(3);
                    string key = keys[rnd.Next(keys.Length)];
                    string val = rnd.Next(4) == 0 ? null : "v" + rnd.Next(100);
                    if (what == 2)
                    {
                        // CAS counter: read this side's value, +1, Applied or Conflict
                        if (who == 0)
                        {
                            string cur = server.Get("count", null);
                            string reason;
                            var r = net.Server.Set("w", "count", ((cur == null ? 0 : int.Parse(cur)) + 1).ToString(), true, cur, out reason);
                            if (r == StateResult.Applied) applied++; else conflicts++;
                        }
                        else
                        {
                            var cl = who == 1 ? a : b;
                            var core = who == 1 ? sa : sb;
                            string cur = core.Get("count", null);
                            cl.Request("w", "count", ((cur == null ? 0 : int.Parse(cur)) + 1).ToString(), (r, why) => { if (r == StateResult.Applied) applied++; else if (r == StateResult.Conflict) conflicts++; }, true, cur);
                        }
                    }
                    else if (who == 0) SetOn(net.Server, "w", key, val);
                    else (who == 1 ? a : b).Request("w", key, val, (r, why) => { });
                }
                net.Run(rnd.Next(0, 3));
            }
            net.Run(40);
            Check(SameValues(sa, server) && SameValues(sb, server), "server and both clients hold identical values");
            Check(sa.Revision == server.Revision && sb.Revision == server.Revision, "and identical revisions");
            int count = server.Get("count", null) == null ? 0 : int.Parse(server.Get("count", null));
            Check(count == applied, "CAS counter " + count + " equals the Applied results " + applied + " (" + conflicts + " conflicts)");
            Check(a.Errors.Count == 0 && b.Errors.Count == 0 && net.Errors.Count == 0, "no errors");
        }

        private static void StateSimLateJoiner()
        {
            var net = new SimStateNet();
            var server = net.AddServerStore("s");
            var j = net.AddClient("J", false, 1);
            var js = j.AddStore("s");
            j.Join(true);         // the Subscribe arrives in the next frame
            SetOn(net.Server, "s", "a", "1"); SetOn(net.Server, "s", "b", "2"); SetOn(net.Server, "s", "c", "3"); // same frame, before Flush
            net.Run(10);
            Check(SameValues(js, server), "late joiner holds every value");
            Check(j.Changes.Count == 3 && j.Changes.TrueForAll(ch => ch.FromSnapshot), "each value exactly once, from the full copy (no lost and no doubled Changed)");
            var net2 = new SimStateNet();
            var s2 = net2.AddServerStore("s");
            for (int i = 0; i < 1000; i++) { SetOn(net2.Server, "s", "k" + (i % 50), "v" + i); if (i % 10 == 0) net2.Step(); }
            var k = net2.AddClient("K");
            var ks = k.AddStore("s");
            k.Join(true);
            net2.Run(10);
            Check(k.SnapshotsSent == 1 && k.DeltasSent == 0 && SameValues(ks, s2) && ks.Revision == 1000, "a joiner after 1000 changes gets one full copy, not 1000 deltas");
        }

        private static void StateSimRefusals()
        {
            var net = new SimStateNet();
            var admin = net.AddServerStore("adm", StateWriteAccess.AdminOnly);
            string longReason = new string('r', 300);
            var any = net.AddServerStore("any", StateWriteAccess.Anyone, (p, c) =>
            {
                if (c.NewValue == "boom") throw new InvalidOperationException("validator bug");
                return c.NewValue == "no" ? StateVerdict.Refuse(longReason) : StateVerdict.Accept();
            });
            var none = net.AddServerStore("none", StateWriteAccess.None);
            var p1 = net.AddClient("P");
            var boss = net.AddClient("Boss", true);
            foreach (var c in new[] { p1, boss }) { c.AddStore("adm"); c.AddStore("any"); c.AddStore("none"); c.Join(true); }
            net.Run(10);
            var got = new Dictionary<string, string>();
            p1.Request("adm", "k", "v", (r, why) => got["adm"] = r.ToString());
            boss.Request("adm", "k", "boss", (r, why) => got["admBoss"] = r.ToString());
            p1.Request("any", "k", "no", (r, why) => got["refuse"] = r + ":" + why);
            p1.Request("any", "k", "boom", (r, why) => got["boom"] = r + ":" + why);
            boss.Request("none", "k", "v", (r, why) => got["none"] = r.ToString());
            net.Run(20);
            Check(got["adm"] == "NotAllowed" && got["admBoss"] == "Applied", "AdminOnly refuses a non-admin, accepts an admin");
            Check(got["refuse"] == "Refused:" + new string('r', 256), "validator reason reaches the requester verbatim, cut to 256");
            Check(got["boom"] == "Refused:validator failed" && net.Errors.Count == 1 && net.Errors[0].Contains("validator bug"), "a throwing validator gives Refused and logs an error");
            Check(got["none"] == "NotAllowed", "None refuses admins too");
            Check(!any.Contains("k") && !none.Contains("k") && admin.Get("k", null) == "boss", "values unchanged on the server");
            Check(SameValues(p1.Stores["any"], any) && SameValues(boss.Stores["adm"], admin), "and on every peer");
        }

        private static void StateSimGap()
        {
            var net = new SimStateNet();
            var server = net.AddServerStore("s");
            var a = net.AddClient("A");
            var b = net.AddClient("B");
            var sa = a.AddStore("s"); var sb = b.AddStore("s");
            a.Join(true); b.Join(true);
            net.Run(10);
            bool dropped = false;
            net.DropState = (to, m) => { if (to == "B" && m.Kind == StateMessageKind.Delta && !dropped) { dropped = true; return true; } return false; };
            SetOn(net.Server, "s", "a", "1");
            net.Step();
            int requestsBefore = b.RequestsSent;
            for (int i = 0; i < 5; i++) { SetOn(net.Server, "s", "b", "x" + i); net.Step(); }
            net.Run(20);
            Check(b.Client.ResyncsAsked == 1 && b.RequestsSent == requestsBefore + 1, "B detects the gap and sends one Resync (" + b.Client.ResyncsAsked + ")");
            Check(SameValues(sb, server) && sb.Revision == server.Revision, "B ends equal to the server");
            Check(b.Errors.Count == 1 && b.Errors[0].Contains("missing update"), "the gap is logged as an error once");
            Check(a.Client.ResyncsAsked == 0 && SameValues(sa, server) && a.Errors.Count == 0, "A is unaffected");
        }

        private static void StateSimDroppedSnapshotAndLastDelta()
        {
            var net = new SimStateNet();
            var server = net.AddServerStore("s");
            SetOn(net.Server, "s", "a", "1");
            var b = net.AddClient("B");
            var sb = b.AddStore("s");
            bool droppedSnap = false;
            net.DropState = (to, m) => { if (m.Kind == StateMessageKind.Snapshot && !droppedSnap) { droppedSnap = true; return true; } return false; };
            b.Join(true);
            net.Run(20);
            Check(droppedSnap && b.Client.ResyncsAsked == 1 && SameValues(sb, server) && sb.HasSnapshot, "a lost full copy is found through the revision in the subscribe reply and fetched again");
            // A lost last delta: no later delta shows the gap, the next reply's revision does.
            bool droppedDelta = false;
            net.DropState = (to, m) => { if (m.Kind == StateMessageKind.Delta && !droppedDelta) { droppedDelta = true; return true; } return false; };
            SetOn(net.Server, "s", "a", "2");
            net.Run(10);
            Check(droppedDelta && sb.Get("a", null) == "1", "B missed the last change");
            StateResult got = StateResult.Failed;
            b.Request("s", "zzz", null, (r, why) => got = r); // Unchanged, but its reply names revision 2
            net.Run(20);
            Check(got == StateResult.Unchanged && b.Client.ResyncsAsked == 2 && sb.Get("a", null) == "2" && sb.Revision == server.Revision, "the reply's revision finds the lost delta");
        }

        private static void StateSimMissingStore()
        {
            var net = new SimStateNet();
            net.AddServerStore("has");
            var c = net.AddClient("C");
            var x = c.AddStore("x");
            c.AddStore("has");
            c.Join(true);
            net.Run(10);
            Check(c.Client.IsSettled("x") && !x.Live && x.Count == 0, "store the server lacks: Ready, not live, defaults");
            StateResult got = StateResult.Applied;
            int sent = c.RequestsSent;
            c.Request("x", "k", "v", (r, why) => got = r);
            Check(got == StateResult.NoServerState && c.RequestsSent == sent, "Request answers NoServerState without a message");
            var old = new SimStateNet();
            var o = old.AddClient("O");
            o.AddStore("x");
            o.Join(false);
            got = StateResult.Applied;
            o.Request("x", "k", "v", (r, why) => got = r);
            old.Run(5);
            Check(got == StateResult.NoServerState && o.RequestsSent == 0, "server without synced state: no message sent at all");
        }

        private static void StateSimRequestBeforeKnown()
        {
            // An old server (no synced-state hello entry): a Request made before the mod list is known sends nothing at all.
            var old = new SimStateNet();
            var o = old.AddClient("O");
            o.AddStore("x");
            var got = new List<StateResult>();
            o.Request("x", "k", "v", (r, why) => got.Add(r));
            old.Run(5);
            Check(got.Count == 0 && o.RequestsSent == 0 && o.Client.WaitingCount == 1, "a Request before the server's mods are known is held, nothing sent");
            o.Join(false);
            old.Run(5);
            Check(got.Count == 1 && got[0] == StateResult.NoServerState && o.RequestsSent == 0 && o.Client.WaitingCount == 0, "old server: the held Request answers NoServerState, no message ever sent");

            // A server with synced state: the held Request goes out after the subscription answer, and applies.
            var net = new SimStateNet();
            var srv = net.AddServerStore("s");
            net.AddServerStore("t");
            var c = net.AddClient("C");
            var cs = c.AddStore("s");
            var ct = c.AddStore("t");
            var lacks = c.AddStore("none");
            got.Clear();
            string seen = null;
            c.Request("s", "k", "v", (r, why) => { got.Add(r); seen = cs.Get("k", null); });
            c.Request("none", "k", "v", (r, why) => got.Add(r));
            net.Run(5);
            Check(got.Count == 0 && c.RequestsSent == 0, "nothing sent before the mod list is known");
            c.Join(true);
            net.Run(20);
            Check(c.RequestsSent == 2, "one Subscribe, then the one Request for a store the server has (" + c.RequestsSent + ")");
            Check(got.Count == 2 && got.Contains(StateResult.NoServerState) && got.Contains(StateResult.Applied) && seen == "v" && srv.Get("k", null) == "v",
                "after Ready: the store the server lacks answers NoServerState unsent, the other is Applied and held on this side");
            Check(!lacks.Live && ct.Live && c.Errors.Count == 0, "no errors");

            // The session ends while requests wait: each done runs once with NoSession, and never again.
            var net2 = new SimStateNet();
            net2.AddServerStore("s");
            var d = net2.AddClient("D");
            d.AddStore("s");
            got.Clear();
            d.Request("s", "k", "v", (r, why) => got.Add(r));
            d.Client.DropWaiting();
            d.Join(true);
            net2.Run(20);
            Check(got.Count == 1 && got[0] == StateResult.NoSession && d.RequestsSent == 1, "session end: held requests answer NoSession once and are not sent later");
        }

        private static void StateSimMidSessionStores()
        {
            var net = new SimStateNet();
            var a = net.AddClient("A");
            var b = net.AddClient("B");
            var la = a.AddStore("late");
            a.Join(true); b.Join(true);
            net.Run(10);
            Check(a.Client.IsSettled("late") && !la.Live, "store not on the server yet: Ready, not live");
            var srv = net.AddServerStore("late", StateWriteAccess.Anyone, null, true, 0, new Dictionary<string, string> { { "saved", "1" } });
            net.Run(10);
            Check(la.Live && la.Get("saved", null) == "1" && a.Changes.Exists(ch => ch.FromSnapshot && ch.Key == "saved"), "a store the server makes later reaches the subscriber that asked for it and turns live");
            Check(b.SnapshotsSent == 0, "a client that did not ask for it gets nothing");
            SetOn(net.Server, "late", "k", "v");
            net.Run(10);
            var lb = b.AddStore("late");
            net.Run(10);
            Check(lb.Live && SameValues(lb, srv) && b.Client.IsSettled("late"), "a client store made mid-session subscribes on its own and is live");
        }

        private static void StateSimDeltaOverflow()
        {
            var net = new SimStateNet();
            var server = net.AddServerStore("big");
            var c = net.AddClient("C");
            var cs = c.AddStore("big");
            c.Join(true);
            net.Run(10);
            for (int i = 0; i < StateLimits.MaxEntries; i++) SetOn(net.Server, "big", "old" + i, "v");
            net.Run(10);
            Check(cs.Count == StateLimits.MaxEntries && net.Server.OverflowSnapshots == 0, "a full store fits one delta");
            for (int i = 0; i < StateLimits.MaxEntries; i++) SetOn(net.Server, "big", "old" + i, null);
            for (int i = 0; i < StateLimits.MaxEntries; i++) SetOn(net.Server, "big", "new" + i, "w");
            net.Run(10);
            Check(net.Server.OverflowSnapshots == 1, "a frame's delta of " + (2 * StateLimits.MaxEntries) + " entries is replaced by a full copy");
            Check(SameValues(cs, server) && cs.Revision == server.Revision && c.Errors.Count == 0, "the client ends equal, with no gap");
            SetOn(net.Server, "big", "new0", "after");
            net.Run(10);
            Check(cs.Get("new0", null) == "after" && cs.Revision == server.Revision, "later deltas start from the full copy");
        }

        private static void StateSimReplicateAndTotal()
        {
            var net = new SimStateNet();
            var secret = net.AddServerStore("secret", StateWriteAccess.AdminOnly, null, false);
            SetOn(net.Server, "secret", "pw", "hunter2");
            var c = net.AddClient("C", true);
            var cs = c.AddStore("secret");
            c.Join(true);
            net.Run(10);
            SetOn(net.Server, "secret", "pw", "changed");
            net.Run(10);
            Check(c.StateSent == 0 && !cs.Live && cs.Count == 0 && c.Client.IsSettled("secret"), "a store with Replicate off never reaches clients");
            net.Server.Budget.Max = net.Server.Budget.Used + 50;
            net.AddServerStore("other");
            Check(SetOn(net.Server, "other", "k", new string('x', 100)) == StateResult.TooLarge, "the server's total byte limit covers every store");
        }

        private static void StateSimHostRace()
        {
            var net = new SimStateNet();
            var server = net.AddServerStore("cnt", StateWriteAccess.Anyone);
            SetOn(net.Server, "cnt", "count", "5");
            var c = net.AddClient("C", false, 1);
            c.AddStore("cnt");
            c.Join(true);
            net.Run(10);
            var results = new List<StateResult>();
            net.LocalRequest(new StateChangeRequest { StoreId = "cnt", Key = "count", NewValue = "6", HasExpected = true, Expected = "5" }, r => results.Add(((StateChangeReply)r).Result));
            c.Request("cnt", "count", "6", (r, why) => results.Add(r), true, "5");
            net.Run(10);
            Check(results.Count == 2 && results.FindAll(r => r == StateResult.Applied).Count == 1 && results.FindAll(r => r == StateResult.Conflict).Count == 1, "host player and client racing CAS: one Applied, one Conflict");
            Check(server.Get("count", null) == "6", "applied once");
        }

        private static void StateSimDisconnect()
        {
            var net = new SimStateNet();
            var server = net.AddServerStore("s");
            var a = net.AddClient("A", false, 3);
            a.AddStore("s");
            a.Join(true);
            net.Run(15);
            StateResult got = StateResult.Applied;
            a.Request("s", "k", "v", (r, why) => got = r);
            net.Run(3); // the server applied it, the reply is still on its way
            Check(server.Get("k", null) == "v", "applied on the server");
            int sent = a.StateSent;
            a.Disconnect();
            Check(got == StateResult.Failed, "disconnect after Applied: the requester gets Failed (outcome unknown)");
            Check(net.Server.SubscriberCount == 0, "unsubscribed");
            SetOn(net.Server, "s", "k2", "x");
            net.Run(5);
            Check(a.StateSent == sent, "no deltas to a peer that left");
        }

        private static void StateEventsQueue()
        {
            var q = new StateEventQueue();
            var order = new List<string>();
            var errors = new List<Exception>();
            q.ErrorSink = e => errors.Add(e);
            q.Post(() =>
            {
                order.Add("h1-start");
                q.Post(() => order.Add("nested-1"));
                q.Drain(); // a Set inside a handler: never nested
                q.Post(() => order.Add("nested-2"));
                order.Add("h1-end");
            });
            q.Post(() => { throw new InvalidOperationException("bad handler"); });
            q.Post(() => order.Add("h3"));
            q.Drain();
            Check(string.Join(",", order.ToArray()) == "h1-start,h1-end,h3,nested-1,nested-2", "handlers in order, posts from a handler run after the ones already waiting (" + string.Join(",", order.ToArray()) + ")");
            Check(errors.Count == 1 && q.Count == 0, "a throwing handler does not stop the others or the queue");
        }

        private static void StatePersistenceRules()
        {
            Dictionary<string, string> values, fileValues; List<string> skipped; string error;
            Check(StatePersistence.Prepare(null, 1, null, out values, out fileValues, out skipped, out error) == PersistLoad.Fresh, "no file -> Fresh");
            var saved = new Dictionary<string, string> { { "a", "1" }, { StatePersistence.SchemaKey, "2" } };
            Check(StatePersistence.Prepare(saved, 2, null, out values, out fileValues, out skipped, out error) == PersistLoad.Loaded && values.Count == 1 && fileValues == null, "same schema -> Loaded");
            var noKey = new Dictionary<string, string> { { "a", "1" } };
            Check(StatePersistence.Prepare(noKey, 3, null, out values, out fileValues, out skipped, out error) == PersistLoad.Loaded, "no schema key -> Loaded");
            var core = new StateStoreCore("p", 0, 0);
            core.LoadPersisted(values);
            Check(core.Revision == 0 && !core.HasPending && core.Get("a", null) == "1", "loading changes no revision and makes no delta");
            int calls = 0;
            var old = new Dictionary<string, string> { { "a", "1" }, { StatePersistence.SchemaKey, "1" } };
            var load = StatePersistence.Prepare(old, 2, (v, d) => { calls++; Check(v == 1 && !d.ContainsKey(StatePersistence.SchemaKey), "migrate sees the old version and no schema key"); d["a"] = "upgraded"; d["b"] = "new"; },
                out values, out fileValues, out skipped, out error);
            Check(load == PersistLoad.Migrated && calls == 1 && values["a"] == "upgraded" && old["a"] == "1", "older schema -> Migrate called once on a copy");
            Check(fileValues[StatePersistence.SchemaKey] == "2" && fileValues["b"] == "new", "migrated file content carries the new schema");
            Check(StatePersistence.Prepare(new Dictionary<string, string> { { "a", "1" }, { StatePersistence.SchemaKey, "9" } }, 2, null, out values, out fileValues, out skipped, out error) == PersistLoad.NewerSchema && values["a"] == "1", "newer schema -> values loaded");
            Check(StatePersistence.Prepare(old, 2, (v, d) => { throw new Exception("bad migrate"); }, out values, out fileValues, out skipped, out error) == PersistLoad.MigrateFailed && values.Count == 0 && error.Contains("bad migrate"), "Migrate throwing -> nothing loaded");
            Check(StatePersistence.Prepare(old, 2, null, out values, out fileValues, out skipped, out error) == PersistLoad.MigrateFailed, "older schema without Migrate -> nothing loaded");
            var bad = new Dictionary<string, string> { { "ok", "1" }, { "\u0001other", "x" }, { "big", new string('v', 65537) }, { new string('k', 300), "v" } };
            Check(StatePersistence.Prepare(bad, 1, null, out values, out fileValues, out skipped, out error) == PersistLoad.Loaded && values.Count == 1 && skipped.Count == 3 && bad.Count == 4, "bad keys and oversize values skipped and reported, file entries kept");
        }

        private static void StatePersistenceWrites()
        {
            // Fresh: the schema key is written with the first change, not before.
            var file = new KvStore();
            Dictionary<string, string> values, fileValues; List<string> skipped; string error;
            var load = StatePersistence.Prepare(file.Data, 1, null, out values, out fileValues, out skipped, out error);
            StatePersistence.ApplyLoad(file, load, fileValues);
            Check(load == PersistLoad.Fresh && file.Data.Count == 0 && !file.Dirty, "fresh store writes nothing until it changes");
            Check(StatePersistence.Write(file, "a", "1", 1) && file.Data["a"] == "1" && file.Data[StatePersistence.SchemaKey] == "1" && file.Dirty, "first change writes the value and the schema key");
            Check(StatePersistence.Write(file, "a", null, 1) && !file.Data.ContainsKey("a"), "a removal is written through");
            // Migration persists across two sessions.
            var world = new KvStore();
            world.Data["a"] = "1"; world.Data[StatePersistence.SchemaKey] = "1";
            int calls = 0;
            Action<int, IDictionary<string, string>> migrate = (v, d) => { calls++; d["a"] = "m" + d["a"]; };
            load = StatePersistence.Prepare(world.Data, 2, migrate, out values, out fileValues, out skipped, out error);
            StatePersistence.ApplyLoad(world, load, fileValues);
            Check(load == PersistLoad.Migrated && world.Dirty && world.Data["a"] == "m1" && world.Data[StatePersistence.SchemaKey] == "2", "session 1: migrated values and schema rewritten, file dirty");
            world.Dirty = false; // the game saved the world
            load = StatePersistence.Prepare(world.Data, 2, migrate, out values, out fileValues, out skipped, out error);
            Check(load == PersistLoad.Loaded && calls == 1 && values["a"] == "m1", "session 2: loaded, Migrate not called again");
            // Newer schema and failed migration block writes.
            var newer = new KvStore();
            newer.Data["a"] = "1"; newer.Data[StatePersistence.SchemaKey] = "5";
            load = StatePersistence.Prepare(newer.Data, 2, null, out values, out fileValues, out skipped, out error);
            StatePersistence.ApplyLoad(newer, load, fileValues);
            Check(newer.WriteBlocked && !StatePersistence.Write(newer, "a", "2", 2) && newer.Data["a"] == "1" && newer.Data[StatePersistence.SchemaKey] == "5", "NewerSchema blocks writes; the file keeps the newer data");
            var failed = new KvStore();
            failed.Data["a"] = "1"; failed.Data[StatePersistence.SchemaKey] = "1";
            load = StatePersistence.Prepare(failed.Data, 2, (v, d) => { throw new Exception("x"); }, out values, out fileValues, out skipped, out error);
            StatePersistence.ApplyLoad(failed, load, fileValues);
            Check(failed.WriteBlocked && !StatePersistence.Write(failed, "a", "2", 2), "MigrateFailed blocks writes");
            // The world data prefix is reserved.
            Check(StatePersistence.IsReservedWorldDataId("runeskald.state.x") && StatePersistence.IsReservedWorldDataId("Runeskald.State.x") && StatePersistence.IsReservedWorldDataId("runeskald.state.") , "reserved prefix, any case");
            Check(StatePersistence.IsReservedWorldDataId("runeskald.state.a b") && !StatePersistence.IsReservedWorldDataId("runeskald.stat") && !StatePersistence.IsReservedWorldDataId("me.runeskald.state.x"), "only ids whose file name starts with it");
            Check(StatePersistence.FileStem("a/b c") == "a_b_c", "file stem rule kept");
        }

        private static void StateSessionLifecycle()
        {
            var core = new StateStoreCore("life", 0, 0);
            int early = 0;
            Check(core.Gate.TryQueue(() => early++), "WhenReady before a session waits");
            // session 1
            core.Gate.SessionStarted();
            var changes = new List<StateChange>();
            var client = new StateClient(c => changes.Add(c), id => { }, e => { }, id => { var run = core.Gate.MarkReady(); if (run != null) foreach (var a in run) a(); });
            client.AddStore(core);
            client.OnServerModsKnown(true);
            var ids = client.TakeSubscribeBatch();
            client.OnStateMessage(StateCodec.Write(new StateSnapshot { StoreId = "life", Revision = 4, Entries = { new StateEntry("k", "v") } }));
            client.OnSubscribeReply(ids, new StateSubscribeReply { Stores = { new StateStoreInfo("life", 1, 4) } });
            Check(early == 1 && core.Live && changes.Count == 1, "runs at that session's Ready");
            int dropped = 0;
            // session end: values cleared without Changed, waiting actions dropped
            core.Gate.SessionEnded();
            core.Gate.TryQueue(() => dropped++);
            core.Clear();
            core.Gate.SessionEnded();
            Check(core.Count == 0 && changes.Count == 1 && !core.Live && core.Revision == 0, "session end clears values without Changed");
            int next = 0;
            core.Gate.TryQueue(() => next++);
            core.Gate.SessionStarted();
            var client2 = new StateClient(c => changes.Add(c), id => { }, e => { }, id => { var run = core.Gate.MarkReady(); if (run != null) foreach (var a in run) a(); });
            client2.AddStore(core);
            client2.OnServerModsKnown(false);
            Check(dropped == 0 && next == 1, "an action from the ended session is dropped; one from before the next session runs at its Ready");
        }
    }
}
