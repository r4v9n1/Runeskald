using System;
using System.Collections.Generic;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    /// <summary>
    /// Ownership hand-over on a simulated network of games. Each game keeps its own copy of every object (owner, owner
    /// revision, contents, data revision) and applies incoming copies by the game's rule (ZDOMan.RPC_ZDOData: a copy whose
    /// data revision is not newer is ignored). Messages arrive after a delay, in send order per delay.
    /// </summary>
    internal static partial class Program
    {
        private sealed class SimCopy
        {
            public long Owner; public int OwnerRev; public int Items; public int Rev;
            /// <summary>Reservations kept in the object's data (a ledger: transaction -> amount, time).</summary>
            public Dictionary<long, KeyValuePair<int, float>> Res;

            public SimCopy Snapshot()
            {
                return new SimCopy { Owner = Owner, OwnerRev = OwnerRev, Items = Items, Rev = Rev, Res = Res == null ? null : new Dictionary<long, KeyValuePair<int, float>>(Res) };
            }
        }

        private sealed class SimNet
        {
            public float Now;
            public float Latency = 0.1f;
            public float DataLatency = 0.1f;
            public readonly Dictionary<long, SimPeer> Peers = new Dictionary<long, SimPeer>();
            public readonly HashSet<ObjectKey> Destroyed = new HashSet<ObjectKey>();
            /// <summary>Called every simulated frame after the protocols tick (owner-message queues, sets, ledgers).</summary>
            public readonly List<Action> Tickers = new List<Action>();
            private readonly List<KeyValuePair<float, Action>> _queue = new List<KeyValuePair<float, Action>>();
            private int _seq;
            private readonly Dictionary<Action, int> _order = new Dictionary<Action, int>();

            public SimPeer Add(long id, bool runeskald)
            {
                var p = new SimPeer(this, id, runeskald);
                Peers[id] = p;
                return p;
            }

            public void Send(float delay, Action a) { _order[a] = _seq++; _queue.Add(new KeyValuePair<float, Action>(Now + delay, a)); }

            /// <summary>Creates an object owned by <paramref name="owner"/> (0 = nobody) known to every game.</summary>
            public ObjectKey Spawn(uint id, long owner, int items)
            {
                var key = new ObjectKey(1, id);
                foreach (var p in Peers.Values) p.Known[key] = new SimCopy { Owner = owner, OwnerRev = 1, Items = items, Rev = 1 };
                return key;
            }

            public void Run(float seconds)
            {
                float end = Now + seconds;
                while (true)
                {
                    float next = end;
                    foreach (var q in _queue) if (q.Key < next) next = q.Key;
                    // Ticks every 20 ms between messages, like frames.
                    float step = Math.Min(next, Now + 0.02f);
                    if (step > end) break;
                    Now = step;
                    var due = _queue.FindAll(q => q.Key <= Now);
                    due.Sort((a, b) => a.Key != b.Key ? a.Key.CompareTo(b.Key) : _order[a.Value].CompareTo(_order[b.Value]));
                    foreach (var d in due) { _queue.Remove(d); _order.Remove(d.Value); d.Value(); }
                    foreach (var p in Peers.Values) if (p.Protocol != null) p.Protocol.Tick(Now);
                    foreach (var t in Tickers.ToArray()) t();
                    if (Now >= end) break;
                }
            }
        }

        private sealed class SimPeer : IOwnershipWorld
        {
            private readonly SimNet _net;
            public readonly long Id;
            public readonly OwnershipProtocol Protocol;
            public readonly Dictionary<ObjectKey, SimCopy> Known = new Dictionary<ObjectKey, SimCopy>();
            public readonly HashSet<ObjectKey> Open = new HashSet<ObjectKey>();
            public Func<ObjectKey, long, long, OwnershipResult> Guard;
            public int Bag;
            public int Requests;

            public SimPeer(SimNet net, long id, bool runeskald)
            {
                _net = net;
                Id = id;
                if (runeskald) Protocol = new OwnershipProtocol(this);
            }

            public long LocalPeer { get { return Id; } }
            public bool Exists(ObjectKey key) { return Known.ContainsKey(key) && !_net.Destroyed.Contains(key); }
            public bool IsOwner(ObjectKey key) { SimCopy c; return Known.TryGetValue(key, out c) && c.Owner == Id; }
            public long OwnerOf(ObjectKey key) { SimCopy c; return Known.TryGetValue(key, out c) ? c.Owner : 0L; }

            public void Claim(ObjectKey key) { var c = Known[key]; c.Owner = Id; c.OwnerRev++; Broadcast(key, 0L); }

            public void GiveTo(ObjectKey key, long peer)
            {
                var c = Known[key];
                SendCopy(peer, key, c); // ForceSendZDO: the latest contents to the new owner first
                c.Owner = peer;
                c.OwnerRev++;
                Broadcast(key, 0L);
            }

            public void SendRequest(long toPeer, ObjectKey key, long playerId, long requestId)
            {
                Requests++;
                long from = Id;
                _net.Send(_net.Latency, () =>
                {
                    var p = _net.Peers[toPeer];
                    if (p.Protocol != null) p.Protocol.OnRequest(from, key, playerId, requestId, _net.Now);
                });
            }

            public void SendReply(long toPeer, long requestId, OwnershipResult result)
            {
                long from = Id;
                _net.Send(_net.Latency, () =>
                {
                    var p = _net.Peers[toPeer];
                    if (p.Protocol != null) p.Protocol.OnReply(from, requestId, result, _net.Now);
                });
            }

            public OwnershipResult Check(ObjectKey key, long fromPeer, long playerId)
            {
                if (Open.Contains(key)) return OwnershipResult.InUse;
                return Guard == null ? OwnershipResult.Granted : Guard(key, fromPeer, playerId);
            }

            /// <summary>Takes items out into the bag, the way a mod changes a chest: on the local copy, then sends it.</summary>
            public void Take(ObjectKey key, int n)
            {
                var c = Known[key];
                int t = Math.Min(n, c.Items);
                c.Items -= t;
                c.Rev++;
                Bag += t;
                Broadcast(key, 0L);
            }

            /// <summary>Any change to the object's data on this game's copy, then sent like a ZDO change.</summary>
            public void Change(ObjectKey key, Action<SimCopy> edit)
            {
                var c = Known[key];
                edit(c);
                c.Rev++;
                Broadcast(key, 0L);
            }

            private void Broadcast(ObjectKey key, long skip)
            {
                foreach (var p in _net.Peers.Values) if (p.Id != Id && p.Id != skip) SendCopy(p.Id, key, Known[key]);
            }

            private void SendCopy(long to, ObjectKey key, SimCopy c)
            {
                var snap = c.Snapshot();
                _net.Send(_net.DataLatency, () => _net.Peers[to].Receive(key, snap));
            }

            private void Receive(ObjectKey key, SimCopy s)
            {
                SimCopy c;
                if (!Known.TryGetValue(key, out c)) { Known[key] = s; return; }
                if (s.OwnerRev > c.OwnerRev) { c.Owner = s.Owner; c.OwnerRev = s.OwnerRev; }
                if (s.Rev > c.Rev) { c.Items = s.Items; c.Res = s.Res; c.Rev = s.Rev; } // ZDOMan.RPC_ZDOData: not newer = ignored
            }
        }

        private sealed class Outcome
        {
            public int Granted, Refused;
            public OwnershipResult Last = (OwnershipResult)(-1);
            public Action OnGranted { get { return () => { Granted++; Last = OwnershipResult.Granted; }; } }
            public Action<OwnershipResult> OnRefused { get { return r => { Refused++; Last = r; }; } }
            public void Expect(OwnershipResult r, string what)
            {
                Check(Granted + Refused == 1, what + ": exactly one callback, got " + (Granted + Refused));
                Check(Last == r, what + ": expected " + r + ", got " + Last);
            }
        }

        private static long Ask(SimNet net, SimPeer p, ObjectKey key, Outcome o, float timeout = 3f)
        {
            return p.Protocol.Request(key, p.Id, net.Now, timeout, o.OnGranted, o.OnRefused);
        }

        // ---- Session kinds ----

        private static void OwnSinglePlayer()
        {
            var net = new SimNet();
            var solo = net.Add(10, true);
            var chest = net.Spawn(1, 10, 5);
            var o = new Outcome();
            Check(Ask(net, solo, chest, o) == 0, "no request is sent in single player");
            o.Expect(OwnershipResult.Granted, "single player owner");
            Check(solo.Requests == 0, "no network message");
        }

        private static void OwnUnownedIsClaimed()
        {
            var net = new SimNet();
            var a = net.Add(10, true);
            net.Add(20, true);
            var chest = net.Spawn(1, 0, 5);
            var o = new Outcome();
            Ask(net, a, chest, o);
            o.Expect(OwnershipResult.Granted, "unowned object");
            Check(a.IsOwner(chest), "the asker owns it");
            net.Run(1f);
            Check(net.Peers[20].OwnerOf(chest) == 10, "the other game learns the new owner");
        }

        private static void OwnClientAsksHost()
        {
            var net = new SimNet();
            var host = net.Add(1, true);
            var client = net.Add(2, true);
            var chest = net.Spawn(1, 1, 8);
            var o = new Outcome();
            Ask(net, client, chest, o);
            Check(o.Granted + o.Refused == 0, "no answer before the network delivers");
            net.Run(1f);
            o.Expect(OwnershipResult.Granted, "client from host");
            Check(client.IsOwner(chest) && !host.IsOwner(chest), "ownership moved to the client");
            Check(client.Known[chest].Items == 8, "the client has the owner's contents");
        }

        private static void OwnDedicatedServerOwner()
        {
            // A dedicated server owns objects nobody stands near and has no instance: no built-in guard objects.
            var net = new SimNet { Latency = 0.15f, DataLatency = 0.15f };
            var server = net.Add(1, true);
            var client = net.Add(2, true);
            net.Add(3, true);
            var chest = net.Spawn(1, 1, 3);
            var o = new Outcome();
            Ask(net, client, chest, o);
            net.Run(2f);
            o.Expect(OwnershipResult.Granted, "client from dedicated server");
            Check(net.Peers[3].OwnerOf(chest) == 2, "third game sees the client as owner");
            Check(!server.IsOwner(chest), "server gave it away");
        }

        private static void OwnClientAsksClientThroughServer()
        {
            // Client to client through a dedicated server: the request is forwarded, so twice the delay.
            var net = new SimNet { Latency = 0.3f, DataLatency = 0.3f };
            net.Add(1, false); // the server does not need Runeskald to forward
            var a = net.Add(2, true);
            var b = net.Add(3, true);
            var chest = net.Spawn(1, 3, 4);
            var o = new Outcome();
            Ask(net, a, chest, o);
            net.Run(2f);
            o.Expect(OwnershipResult.Granted, "client from client");
            Check(a.IsOwner(chest) && !b.IsOwner(chest), "moved between clients");
        }

        // ---- Owner-side refusals ----

        private static void OwnRefusedInUse()
        {
            var net = new SimNet();
            var host = net.Add(1, true);
            var client = net.Add(2, true);
            var chest = net.Spawn(1, 1, 8);
            host.Open.Add(chest);
            var o = new Outcome();
            Ask(net, client, chest, o);
            net.Run(1f);
            o.Expect(OwnershipResult.InUse, "chest open on the owner");
            Check(host.IsOwner(chest) && !client.IsOwner(chest), "owner kept it");
        }

        private static void OwnRefusedByGuard()
        {
            var net = new SimNet();
            var host = net.Add(1, true);
            var client = net.Add(2, true);
            var chest = net.Spawn(1, 1, 8);
            host.Guard = (k, from, player) => player == 2 ? OwnershipResult.NoAccess : OwnershipResult.Granted;
            var o = new Outcome();
            Ask(net, client, chest, o);
            net.Run(1f);
            o.Expect(OwnershipResult.NoAccess, "guard says no access");
            Check(host.IsOwner(chest), "owner kept it");
        }

        private static void OwnRefusedHeldThenFree()
        {
            var net = new SimNet();
            var host = net.Add(1, true);
            var client = net.Add(2, true);
            var chest = net.Spawn(1, 1, 8);
            Check(host.Protocol.Hold(chest, net.Now, 2f), "owner holds");
            Check(!client.Protocol.Hold(chest, net.Now, 2f), "a non-owner cannot hold");
            var o = new Outcome();
            Ask(net, client, chest, o);
            net.Run(1f);
            o.Expect(OwnershipResult.Held, "held by owner");
            net.Run(1.5f);
            var o2 = new Outcome();
            Ask(net, client, chest, o2);
            net.Run(1f);
            o2.Expect(OwnershipResult.Granted, "granted after the hold ended");
        }

        private static void OwnHoldCappedAtTenSeconds()
        {
            var net = new SimNet();
            var host = net.Add(1, true);
            var chest = net.Spawn(1, 1, 1);
            host.Protocol.Hold(chest, 0f, 1000f);
            Check(host.Protocol.IsHeld(chest, 9.9f), "held before 10 s");
            Check(!host.Protocol.IsHeld(chest, 10.01f), "a hold ends at 10 s at most");
            host.Protocol.Hold(chest, 0f, 5f);
            host.Protocol.Release(chest);
            Check(!host.Protocol.IsHeld(chest, 1f), "release ends a hold");
        }

        // ---- Failures ----

        private static void OwnOwnerWithoutRuneskaldTimesOut()
        {
            var net = new SimNet();
            net.Add(1, false);
            var client = net.Add(2, true);
            var chest = net.Spawn(1, 1, 8);
            var o = new Outcome();
            Ask(net, client, chest, o, 2f);
            net.Run(1.9f);
            Check(o.Granted + o.Refused == 0, "still waiting before the time-out");
            net.Run(0.3f);
            o.Expect(OwnershipResult.NoAnswer, "owner without Runeskald");
            Check(!client.IsOwner(chest), "never took it");
            Check(client.Protocol.PendingCount == 0, "request cleared");
            net.Run(5f);
            Check(o.Granted + o.Refused == 1, "no second callback later");
        }

        private static void OwnReplyBeforeDataWaitsForData()
        {
            // The reply can overtake the object's data; the asker may change it only once the data says it owns it.
            var net = new SimNet { Latency = 0.1f, DataLatency = 0.6f };
            net.Add(1, true);
            var client = net.Add(2, true);
            var chest = net.Spawn(1, 1, 8);
            var o = new Outcome();
            Ask(net, client, chest, o);
            net.Run(0.4f);
            Check(o.Granted + o.Refused == 0, "not granted before the owner's data arrived");
            net.Run(1f);
            o.Expect(OwnershipResult.Granted, "granted after data");
        }

        private static void OwnOwnerMovedRetriesNewOwner()
        {
            var net = new SimNet();
            var a = net.Add(1, true);
            var b = net.Add(2, true);
            var c = net.Add(3, true);
            var chest = net.Spawn(1, 1, 8);
            // c believes a owns it, but a has already given it to b (c has not heard yet).
            a.Known[chest].Owner = 2; a.Known[chest].OwnerRev = 2;
            b.Known[chest].Owner = 2; b.Known[chest].OwnerRev = 2;
            var o = new Outcome();
            Ask(net, c, chest, o);
            net.Run(0.15f);
            c.Known[chest].Owner = 2; c.Known[chest].OwnerRev = 2; // the owner change reaches c
            net.Run(2f);
            o.Expect(OwnershipResult.Granted, "asked again at the new owner");
            Check(c.Requests == 2, "exactly one retry, got " + c.Requests + " requests");
        }

        private static void OwnNotOwnerTwiceGivesUp()
        {
            var net = new SimNet();
            var a = net.Add(1, true);
            var c = net.Add(3, true);
            var chest = net.Spawn(1, 1, 8);
            a.Known[chest].Owner = 9; // a thinks a game 9 owns it; c keeps asking a
            var o = new Outcome();
            Ask(net, c, chest, o);
            net.Run(3f);
            o.Expect(OwnershipResult.NotOwner, "gave up after one retry");
            Check(c.Requests == 2, "two requests in all");
        }

        private static void OwnObjectGone()
        {
            var net = new SimNet();
            net.Add(1, true);
            var client = net.Add(2, true);
            var chest = net.Spawn(1, 1, 8);
            var o = new Outcome();
            Ask(net, client, chest, o);
            net.Destroyed.Add(chest);
            net.Run(1f);
            o.Expect(OwnershipResult.Gone, "destroyed while waiting");
            var o2 = new Outcome();
            Ask(net, client, chest, o2);
            o2.Expect(OwnershipResult.Gone, "asking for a destroyed object");
        }

        private static void OwnForgedAndLateRepliesIgnored()
        {
            var net = new SimNet();
            net.Add(1, true);
            var client = net.Add(2, true);
            net.Add(3, true);
            var chest = net.Spawn(1, 1, 8);
            var o = new Outcome();
            long id = Ask(net, client, chest, o, 1f);
            client.Protocol.OnReply(3, id, OwnershipResult.Granted, net.Now); // not the asked game
            client.Protocol.OnReply(1, id + 99, OwnershipResult.Granted, net.Now); // unknown request
            Check(o.Granted + o.Refused == 0, "forged replies do nothing");
            net.Peers[1].Guard = (k, f, p) => OwnershipResult.Refused;
            net.Run(2f);
            o.Expect(OwnershipResult.Refused, "the real answer counts");
            client.Protocol.OnReply(1, id, OwnershipResult.Granted, net.Now); // late repeat
            Check(o.Granted + o.Refused == 1, "a late repeat does nothing");
        }

        private static void OwnSessionEndEndsRequests()
        {
            var net = new SimNet();
            net.Add(1, false);
            var client = net.Add(2, true);
            var chest = net.Spawn(1, 1, 8);
            var o = new Outcome();
            Ask(net, client, chest, o);
            client.Protocol.Hold(chest, net.Now, 5f);
            client.Protocol.Reset(OwnershipResult.Ended);
            o.Expect(OwnershipResult.Ended, "session end");
            Check(client.Protocol.PendingCount == 0, "nothing pending");
        }

        private static void OwnThrowingCallbackIsContained()
        {
            var net = new SimNet();
            var host = net.Add(1, true);
            var client = net.Add(2, true);
            var chest = net.Spawn(1, 1, 8);
            int errors = 0;
            client.Protocol.CallbackError = e => errors++;
            client.Protocol.Request(chest, 2, net.Now, 3f, () => { throw new InvalidOperationException("mod bug"); }, null);
            var o = new Outcome();
            var chest2 = net.Spawn(2, 1, 1);
            Ask(net, client, chest2, o);
            net.Run(1f);
            Check(errors == 1, "the error was reported once");
            o.Expect(OwnershipResult.Granted, "the next request still works");
        }

        // ---- The point of it: no lost or duplicated items ----

        private static int TwoTakersChestLeft(bool useProtocol, out int bags)
        {
            // Host owns a chest of 10; two clients each take 5 at the same moment.
            var net = new SimNet { Latency = 0.1f, DataLatency = 0.1f };
            var host = net.Add(1, true);
            var a = net.Add(2, true);
            var b = net.Add(3, true);
            var chest = net.Spawn(1, 1, 10);
            foreach (var p in new[] { a, b })
            {
                var me = p;
                if (useProtocol)
                {
                    Action take = null;
                    Action<OwnershipResult> retry = null;
                    take = () => { me.Protocol.Hold(chest, net.Now, 1f); me.Take(chest, 5); me.Protocol.Release(chest); };
                    retry = r => me.Protocol.Request(chest, me.Id, net.Now, 3f, take, null);
                    me.Protocol.Request(chest, me.Id, net.Now, 3f, take, retry);
                }
                else
                {
                    // The old way: claim without asking and change it at once.
                    var c = me.Known[chest];
                    c.Owner = me.Id; c.OwnerRev++;
                    me.Take(chest, 5);
                }
            }
            net.Run(5f);
            bags = host.Bag + a.Bag + b.Bag;
            int left = host.Known[chest].Items;
            Check(a.Known[chest].Items == left && b.Known[chest].Items == left, "all games agree on the chest (" + host.Known[chest].Items + "/" + a.Known[chest].Items + "/" + b.Known[chest].Items + ")");
            return left;
        }

        private static void OwnOldClaimDuplicates()
        {
            int bags;
            int left = TwoTakersChestLeft(false, out bags);
            Check(left + bags > 10, "the simulation shows the old unasked claim duplicating (chest " + left + ", bags " + bags + ")");
        }

        private static void OwnRequestsNeverDuplicate()
        {
            int bags;
            int left = TwoTakersChestLeft(true, out bags);
            Check(left + bags == 10, "items kept: chest " + left + " + bags " + bags + " = 10");
            Check(left == 0 && bags == 10, "both takes happened one after the other");
        }

        private static void OwnManyPeersStress()
        {
            // 6 clients, 3 chests, random delays: every take is counted once, nothing appears or vanishes.
            var rnd = new Random(1218);
            for (int round = 0; round < 40; round++)
            {
                var net = new SimNet { Latency = 0.05f + (float)rnd.NextDouble() * 0.3f, DataLatency = 0.05f + (float)rnd.NextDouble() * 0.5f };
                var peers = new List<SimPeer>();
                for (int i = 1; i <= 7; i++) peers.Add(net.Add(i, true));
                var chests = new List<ObjectKey>();
                for (uint c = 1; c <= 3; c++) chests.Add(net.Spawn(c, 1 + rnd.Next(7), 20));
                int asks = 0;
                foreach (var p in peers)
                {
                    for (int t = 0; t < 3; t++)
                    {
                        var me = p;
                        var chest = chests[rnd.Next(chests.Count)];
                        int n = 1 + rnd.Next(4);
                        Action take = () => { me.Protocol.Hold(chest, net.Now, 0.5f); me.Take(chest, n); me.Protocol.Release(chest); };
                        Action<OwnershipResult> again = null;
                        int tries = 0;
                        again = r => { if (++tries < 20) net.Send(0.2f, () => me.Protocol.Request(chest, me.Id, net.Now, 3f, take, again)); };
                        net.Send((float)rnd.NextDouble(), () => me.Protocol.Request(chest, me.Id, net.Now, 3f, take, again));
                        asks++;
                    }
                }
                net.Run(60f);
                int bag = 0;
                foreach (var p in peers) bag += p.Bag;
                int left = 0;
                foreach (var c in chests)
                {
                    int v = peers[0].Known[c].Items;
                    foreach (var p in peers) Check(p.Known[c].Items == v, "round " + round + ": games disagree on a chest");
                    int owners = 0;
                    foreach (var p in peers) if (p.IsOwner(c)) owners++;
                    Check(owners == 1, "round " + round + ": one owner per chest, got " + owners);
                    left += v;
                }
                Check(left + bag == 60, "round " + round + ": items " + (left + bag) + " != 60");
                foreach (var p in peers) Check(p.Protocol.PendingCount == 0, "round " + round + ": requests left pending");
            }
        }
    }
}
