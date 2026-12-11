using System;
using System.Collections.Generic;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    /// <summary>
    /// Owner messages (SharedObjects.SendToOwner) on the simulated network of OwnershipTests.cs: each game routes a message
    /// with OwnerMessageRules and parks it in an OwnerMessageQueue, the way SharedObjects does. Also the OwnershipBatch
    /// behind SharedObjects.RequestOwnershipAll.
    /// </summary>
    internal static partial class Program
    {
        private sealed class SimMsg
        {
            public string Name;
            public long Origin;
            public int Hops;
            public long Tx;
            public int Amount;

            public SimMsg With(long origin, int hops) { return new SimMsg { Name = Name, Origin = origin, Hops = hops, Tx = Tx, Amount = Amount }; }
        }

        /// <summary>One game's owner-message layer: the same steps as SharedObjects.OnOwnerMessageRpc and its Tick.</summary>
        private sealed class MsgNode
        {
            public readonly SimNet Net;
            public readonly SimPeer Peer;
            public readonly Dictionary<long, MsgNode> All;
            public readonly OwnerMessageQueue<SimMsg> Queue = new OwnerMessageQueue<SimMsg>();
            public readonly Dictionary<string, Action<MsgNode, ObjectKey, long, SimMsg>> Handlers = new Dictionary<string, Action<MsgNode, ObjectKey, long, SimMsg>>();
            /// <summary>The 1.0.2 rule: deliver on the owner, drop everywhere else.</summary>
            public bool OldRule;
            public int Delivered, Forwards, Dropped;
            public long LastFrom;

            public MsgNode(SimNet net, SimPeer peer, Dictionary<long, MsgNode> all)
            {
                Net = net; Peer = peer; All = all;
                all[peer.Id] = this;
                net.Tickers.Add(Tick);
            }

            public long Id { get { return Peer.Id; } }

            /// <summary>SharedObjects.SendToOwner: to the owner this game knows, origin 0, hops 0.</summary>
            public bool SendToOwner(ObjectKey key, SimMsg msg)
            {
                long owner = Peer.OwnerOf(key);
                if (!Peer.Exists(key) || owner == 0L) return false;
                Route(owner, key, msg.With(0L, 0));
                return true;
            }

            /// <summary>A routed call: handled at once when sent to this game itself (ZRoutedRpc), else after the latency.</summary>
            public void Route(long to, ObjectKey key, SimMsg msg)
            {
                long from = Id;
                if (to == Id) { Receive(from, key, msg); return; }
                Net.Send(Net.Latency, () => All[to].Receive(from, key, msg));
            }

            /// <summary>A plain routed reply to one game (not an owner message).</summary>
            public void Direct(long to, Action a)
            {
                if (to == Id) a(); else Net.Send(Net.Latency, a);
            }

            public void Receive(long sender, ObjectKey key, SimMsg msg)
            {
                long from = msg.Origin != 0L ? msg.Origin : sender;
                bool exists = Peer.Exists(key);
                bool own = exists && Peer.IsOwner(key);
                long owner = exists ? Peer.OwnerOf(key) : 0L;
                if (OldRule)
                {
                    if (own) Deliver(key, from, msg); else Dropped++;
                    return;
                }
                switch (OwnerMessageRules.Decide(exists, own, owner, Id, sender, msg.Hops))
                {
                    case OwnerMessageAction.Deliver: Deliver(key, from, msg); break;
                    case OwnerMessageAction.Forward: Forwards++; Route(owner, key, msg.With(from, msg.Hops + 1)); break;
                    case OwnerMessageAction.Wait: if (!Queue.Add(key, msg.With(from, msg.Hops), msg.Hops, sender, Net.Now)) Dropped++; break;
                    default: Dropped++; break;
                }
            }

            private void Tick()
            {
                Queue.Tick(Net.Now, Peer.Exists, Peer.IsOwner, Peer.OwnerOf, Id,
                    (k, m) => Deliver(k, m.Origin, m),
                    (k, m, owner, hops) => { Forwards++; Route(owner, k, m.With(m.Origin, hops)); },
                    (k, m) => Dropped++);
            }

            private void Deliver(ObjectKey key, long from, SimMsg msg)
            {
                Delivered++;
                LastFrom = from;
                Action<MsgNode, ObjectKey, long, SimMsg> h;
                if (Handlers.TryGetValue(msg.Name, out h)) h(this, key, from, msg);
            }
        }

        private static Dictionary<long, MsgNode> MsgNet(SimNet net, bool oldRule)
        {
            var all = new Dictionary<long, MsgNode>();
            foreach (var p in new List<SimPeer>(net.Peers.Values)) new MsgNode(net, p, all) { OldRule = oldRule };
            return all;
        }

        private static SimMsg Ping() { return new SimMsg { Name = "ping" }; }

        // ---- Routing ----

        private static void MsgDeliveredOnOwner()
        {
            var net = new SimNet();
            net.Add(1, true); net.Add(2, true);
            var n = MsgNet(net, false);
            var chest = net.Spawn(1, 1, 5);
            Check(OwnerMessageRules.Decide(true, true, 1, 1, 2, 0) == OwnerMessageAction.Deliver, "Decide on the owner = Deliver");
            Check(n[2].SendToOwner(chest, Ping()), "sent");
            net.Run(1f);
            Check(n[1].Delivered == 1 && n[1].LastFrom == 2, "delivered once on the owner with the sender kept (from " + n[1].LastFrom + ")");
        }

        private static void MsgLocalOwnerAtOnce()
        {
            var net = new SimNet();
            net.Add(1, true);
            var n = MsgNet(net, false);
            var chest = net.Spawn(1, 1, 5);
            Check(n[1].SendToOwner(chest, Ping()), "sent");
            Check(n[1].Delivered == 1 && n[1].LastFrom == 1, "handled before SendToOwner returned");
            Check(n[1].Queue.Count == 0, "nothing waits");
        }

        private static void MsgFormerOwnerForwards()
        {
            var net = new SimNet();
            var a = net.Add(1, true); net.Add(2, true); net.Add(3, true);
            var n = MsgNet(net, false);
            var chest = net.Spawn(1, 1, 5);
            a.GiveTo(chest, 2);
            Check(n[3].SendToOwner(chest, Ping()), "S still sees A and sends");
            net.Run(1f);
            Check(n[1].Forwards == 1 && n[1].Delivered == 0, "A forwarded it");
            Check(n[2].Delivered == 1 && n[2].LastFrom == 3, "B delivered it, from S (got " + n[2].LastFrom + ")");
        }

        private static void MsgBackToTheSenderThatGotIt()
        {
            // S's message to A crosses A's hand-over to S. A cannot tell this from "S gave it to me", so it waits; when the
            // wait runs out without the object coming to A, the message goes back to S once, which now owns it.
            var net = new SimNet { Latency = 0.25f, DataLatency = 0.18f };
            var a = net.Add(1, true); net.Add(2, true);
            var n = MsgNet(net, false);
            var chest = net.Spawn(1, 1, 5);
            n[2].SendToOwner(chest, Ping());
            a.GiveTo(chest, 2);
            net.Run(1f);
            Check(n[1].Queue.Count == 1 && n[1].Forwards == 0, "A waits first (no bounce at once)");
            net.Run(3f);
            Check(n[1].Forwards == 1 && n[2].Forwards == 0, "sent back once");
            Check(n[2].Delivered == 1 && n[2].LastFrom == 2 && n[1].Dropped + n[2].Dropped == 0, "delivered on S, the new owner");
            Check(!OwnerMessageRules.ReturnToSender(true, 2, 1, 2, 1), "a forwarded message never goes back to its forwarder");
        }

        private static void MsgOldOwnerToNewOwnerWaits()
        {
            // The other reading of the same message: S just gave the object to A and sends to A; A waits for the data.
            var net = new SimNet { Latency = 0.1f, DataLatency = 0.6f };
            var s = net.Add(1, true); net.Add(2, true);
            var n = MsgNet(net, false);
            var chest = net.Spawn(1, 1, 5);
            s.GiveTo(chest, 2);
            n[1].SendToOwner(chest, Ping());
            net.Run(2f);
            Check(n[2].Delivered == 1 && n[2].Forwards == 0 && n[1].Delivered == 0, "delivered on A once its data arrived, never sent back");
        }

        private static void MsgForwardWaitsForData()
        {
            // Client + client: the hand-over data goes through the server's send queue, the routed call goes at once.
            var net = new SimNet { Latency = 0.1f, DataLatency = 0.6f };
            var a = net.Add(1, true); net.Add(2, true); net.Add(3, true);
            var n = MsgNet(net, false);
            var chest = net.Spawn(1, 1, 5);
            a.GiveTo(chest, 2);
            n[3].SendToOwner(chest, Ping());
            net.Run(0.35f);
            Check(n[2].Queue.Count == 1 && n[2].Delivered == 0, "B parks the message while its copy still names A");
            Check(n[2].Forwards == 0, "B does not send it back to A");
            net.Run(1f);
            Check(n[2].Delivered == 1 && n[2].Queue.Count == 0, "delivered on B once the data says B owns it");
            Check(n[1].Delivered + n[3].Delivered == 0 && n[2].Forwards == 0 && n[1].Forwards == 1, "exactly one delivery, no bounce");
        }

        private static ObjectKey MsgCycle(SimNet net, Dictionary<long, MsgNode> n)
        {
            // A thinks B owns it, B thinks C, C thinks A; S sends to A.
            var chest = net.Spawn(1, 1, 5);
            net.Peers[1].Known[chest].Owner = 2;
            net.Peers[2].Known[chest].Owner = 3;
            net.Peers[3].Known[chest].Owner = 1;
            n[4].SendToOwner(chest, Ping());
            net.Run(0.5f);
            Check(n[1].Forwards == 1 && n[2].Forwards == 1 && n[3].Forwards == 0, "two hops, then no more forwarding");
            Check(n[3].Queue.Count == 1, "C parks it after two hops");
            return chest;
        }

        private static void MsgHopLimitWaits()
        {
            var net = new SimNet();
            for (int i = 1; i <= 4; i++) net.Add(i, true);
            var n = MsgNet(net, false);
            var chest = MsgCycle(net, n);
            net.Peers[3].Known[chest].Owner = 3; // the hand-over data reaches C
            net.Run(0.1f);
            Check(n[3].Delivered == 1 && n[3].Queue.Count == 0 && n[3].Dropped == 0, "delivered when the data arrived");

            var net2 = new SimNet();
            for (int i = 1; i <= 4; i++) net2.Add(i, true);
            var n2 = MsgNet(net2, false);
            MsgCycle(net2, n2);
            net2.Run(2.4f);
            Check(n2[3].Dropped == 0, "still waiting before 3 s");
            net2.Run(1f);
            Check(n2[3].Dropped == 1 && n2[3].Delivered == 0 && n2[3].Queue.Count == 0, "dropped once after 3 s without data");
        }

        private static void MsgNobodyTakesItDropped()
        {
            var net = new SimNet();
            net.Add(1, true); net.Add(3, true);
            var n = MsgNet(net, false);
            var chest = net.Spawn(1, 1, 5);
            net.Peers[1].Known[chest].Owner = 0; // A let it go; S has not heard
            n[3].SendToOwner(chest, Ping());
            net.Run(0.2f);
            Check(n[1].Queue.Count == 1, "it waits on A");
            net.Run(2.5f);
            Check(n[1].Dropped == 0, "not before 3 s");
            net.Run(1f);
            Check(n[1].Dropped == 1 && n[1].Delivered == 0, "dropped once at 3 s");
            net.Run(5f);
            Check(n[1].Dropped == 1, "only once");
        }

        private static void MsgBadHopCountDropped()
        {
            // The hop count comes from the network. A negative one must not buy extra forwards (it would forward again and
            // again around games whose copies disagree), and one above MaxHops is never sent by a Runeskald game.
            Check(OwnerMessageRules.Decide(true, false, 3, 1, 2, -1) == OwnerMessageAction.Drop, "Decide: hops -1 = Drop");
            Check(OwnerMessageRules.Decide(true, false, 3, 1, 2, int.MinValue) == OwnerMessageAction.Drop, "Decide: hops int.MinValue = Drop");
            Check(OwnerMessageRules.Decide(true, true, 1, 1, 2, OwnerMessageRules.MaxHops + 1) == OwnerMessageAction.Drop, "Decide: hops above MaxHops = Drop, even on the owner");
            Check(OwnerMessageRules.Decide(true, true, 1, 1, 2, OwnerMessageRules.MaxHops) == OwnerMessageAction.Deliver, "Decide: hops = MaxHops still delivers on the owner");
            Check(OwnerMessageRules.Decide(true, false, 3, 1, 2, OwnerMessageRules.MaxHops) == OwnerMessageAction.Wait, "Decide: hops = MaxHops waits elsewhere");
            // A cycle of three games that each name the next as owner: a message with hops -1000 is dropped on the first game.
            var net = new SimNet();
            for (int i = 1; i <= 4; i++) net.Add(i, true);
            var n = MsgNet(net, false);
            var chest = net.Spawn(1, 1, 5);
            net.Peers[1].Known[chest].Owner = 2;
            net.Peers[2].Known[chest].Owner = 3;
            net.Peers[3].Known[chest].Owner = 1;
            n[4].Route(1, chest, Ping().With(0L, -1000));
            net.Run(1f);
            int forwards = n[1].Forwards + n[2].Forwards + n[3].Forwards;
            Check(forwards == 0 && n[1].Dropped == 1, "no forward for a bad hop count (forwards " + forwards + ")");
        }

        private static void MsgUnknownObjectDropped()
        {
            Check(OwnerMessageRules.Decide(false, false, 0, 1, 2, 0) == OwnerMessageAction.Drop, "Decide: unknown = Drop");
            var net = new SimNet();
            net.Add(1, true); net.Add(2, true);
            var n = MsgNet(net, false);
            var chest = net.Spawn(1, 1, 5);
            n[2].SendToOwner(chest, Ping());
            net.Destroyed.Add(chest);
            net.Run(0.5f);
            Check(n[1].Dropped == 1 && n[1].Queue.Count == 0 && n[1].Delivered == 0, "dropped at once, nothing waits");
        }

        private static void MsgWaitingListBounded()
        {
            var q = new OwnerMessageQueue<int>();
            for (int i = 0; i < OwnerMessageRules.MaxWaiting; i++) Check(q.Add(new ObjectKey(1, (uint)i), i, 0, 2, 0f), "entry " + i + " kept");
            Check(!q.Add(new ObjectKey(1, 999), 999, 0, 2, 0f), "entry 257 refused");
            Check(q.Count == OwnerMessageRules.MaxWaiting, "the first 256 stay");
            var delivered = new List<int>();
            q.Tick(1f, k => true, k => true, k => 1L, 1L, (k, m) => delivered.Add(m), (k, m, o, h) => { }, (k, m) => { });
            Check(delivered.Count == 256 && delivered[0] == 0 && delivered[255] == 255, "the kept ones are delivered in order");
        }

        // ---- A fuel ledger like LightMyFire's: reserve, persist, grant, ack, refund after 30 s ----

        private sealed class Ledger
        {
            public readonly SimNet Net;
            public readonly Dictionary<long, MsgNode> Nodes;
            public readonly Dictionary<long, int> Fire = new Dictionary<long, int>();
            public const float RefundAfter = 30f;
            private long _tx = 1;

            public Ledger(SimNet net, bool oldRule, ObjectKey[] barrels)
            {
                Net = net;
                Nodes = MsgNet(net, oldRule);
                foreach (var node in Nodes.Values)
                {
                    Fire[node.Id] = 0;
                    node.Handlers["RequestFuel"] = OnRequest;
                    node.Handlers["AckFuel"] = OnAck;
                }
                net.Tickers.Add(() =>
                {
                    foreach (var node in Nodes.Values)
                        foreach (var b in barrels)
                        {
                            if (!node.Peer.IsOwner(b)) continue;
                            var c = node.Peer.Known[b];
                            if (c.Res == null) continue;
                            var due = new List<long>();
                            foreach (var r in c.Res) if (net.Now - r.Value.Value >= RefundAfter) due.Add(r.Key);
                            if (due.Count == 0) continue;
                            node.Peer.Change(b, cc => { foreach (var tx in due) { cc.Items += cc.Res[tx].Key; cc.Res.Remove(tx); } });
                        }
                });
            }

            public void Request(long requester, ObjectKey barrel, int amount)
            {
                Nodes[requester].SendToOwner(barrel, new SimMsg { Name = "RequestFuel", Tx = requester * 1000 + _tx++, Amount = amount });
            }

            private void OnRequest(MsgNode node, ObjectKey barrel, long from, SimMsg m)
            {
                var c = node.Peer.Known[barrel];
                if (c.Items < m.Amount) return;
                float now = Net.Now;
                node.Peer.Change(barrel, cc =>
                {
                    cc.Items -= m.Amount;
                    if (cc.Res == null) cc.Res = new Dictionary<long, KeyValuePair<int, float>>();
                    cc.Res[m.Tx] = new KeyValuePair<int, float>(m.Amount, now);
                });
                // The grant is a reply to the requester (a plain routed call), which then acknowledges to the barrel's owner.
                node.Direct(from, () =>
                {
                    Fire[from] += m.Amount;
                    Nodes[from].SendToOwner(barrel, new SimMsg { Name = "AckFuel", Tx = m.Tx });
                });
            }

            private void OnAck(MsgNode node, ObjectKey barrel, long from, SimMsg m)
            {
                var c = node.Peer.Known[barrel];
                if (c.Res == null || !c.Res.ContainsKey(m.Tx)) return;
                node.Peer.Change(barrel, cc => cc.Res.Remove(m.Tx));
            }

            public int Total(ObjectKey[] barrels)
            {
                int t = 0;
                foreach (var f in Fire.Values) t += f;
                foreach (var b in barrels)
                {
                    SimPeer owner = null;
                    foreach (var p in Net.Peers.Values) if (p.IsOwner(b)) owner = p;
                    t += (owner ?? Net.Peers[1]).Known[b].Items; // reserved fuel already left the barrel and is in a fire
                }
                return t;
            }

            public int OpenReservations(ObjectKey[] barrels)
            {
                int n = 0;
                foreach (var p in Net.Peers.Values)
                    foreach (var b in barrels)
                        if (p.IsOwner(b) && p.Known[b].Res != null) n += p.Known[b].Res.Count;
                return n;
            }
        }

        private static int AckAfterHandOver(bool oldRule, out int open)
        {
            // A owns the barrel, F asks for fuel, A grants, and B opens the barrel (A hands it over) before F's ack arrives.
            var net = new SimNet { Latency = 0.1f, DataLatency = 0.5f };
            var a = net.Add(1, true); net.Add(2, true); net.Add(3, true);
            var barrel = net.Spawn(1, 1, 50);
            var barrels = new[] { barrel };
            var ledger = new Ledger(net, oldRule, barrels);
            ledger.Request(3, barrel, 10);
            net.Send(0.25f, () => a.GiveTo(barrel, 2));
            net.Run(40f);
            open = ledger.OpenReservations(barrels);
            Check(net.Peers[2].IsOwner(barrel), "B owns the barrel");
            return ledger.Total(barrels);
        }

        private static void MsgOldRuleDuplicatesFuel()
        {
            int open;
            int total = AckAfterHandOver(true, out open);
            Check(total > 50, "the old drop rule duplicates fuel (total " + total + ")");
        }

        private static void MsgForwardKeepsFuelExact()
        {
            int open;
            int total = AckAfterHandOver(false, out open);
            Check(total == 50, "fuel kept exact (total " + total + ")");
            Check(open == 0, "the reservation is gone (" + open + " left)");
        }

        private static void MsgRandomHandOversKeepFuel()
        {
            var rnd = new Random(1220);
            for (int round = 0; round < 40; round++)
            {
                var net = new SimNet { Latency = 0.05f + (float)rnd.NextDouble() * 0.25f, DataLatency = 0.05f + (float)rnd.NextDouble() * 0.75f };
                for (int i = 1; i <= 5; i++) net.Add(i, true);
                var barrels = new[] { net.Spawn(1, 1 + rnd.Next(5), 50), net.Spawn(2, 1 + rnd.Next(5), 50) };
                var ledger = new Ledger(net, false, barrels);
                for (int i = 1; i <= 5; i++)
                {
                    for (int k = 0; k < 4; k++)
                    {
                        long who = i;
                        var b = barrels[rnd.Next(2)];
                        int amount = 1 + rnd.Next(5);
                        net.Send((float)rnd.NextDouble() * 20f, () => ledger.Request(who, b, amount));
                    }
                }
                foreach (var b in barrels)
                {
                    var barrel = b;
                    float t = 0.5f;
                    while (true)
                    {
                        // One hand-over per barrel at most every 4 s: a message survives a hand-over within its 3 s wait;
                        // two hand-overs of one object inside that time can drop it (logged by SharedObjects).
                        t += 4f + (float)rnd.NextDouble() * 3f;
                        if (t > 25f) break;
                        long to = 1 + rnd.Next(5);
                        net.Send(t, () =>
                        {
                            foreach (var p in net.Peers.Values)
                                if (p.IsOwner(barrel) && p.Id != to) { p.GiveTo(barrel, to); break; }
                        });
                    }
                }
                net.Run(70f);
                int total = ledger.Total(barrels);
                int dropped = 0;
                foreach (var nd in ledger.Nodes.Values) dropped += nd.Dropped;
                Check(total == 100, "round " + round + ": fuel " + total + " != 100");
                Check(dropped == 0, "round " + round + ": " + dropped + " message(s) dropped");
                Check(ledger.OpenReservations(barrels) == 0, "round " + round + ": a reservation is older than 30 s");
                foreach (var b in barrels)
                {
                    int v = net.Peers[1].Known[b].Items;
                    foreach (var p in net.Peers.Values) Check(p.Known[b].Items == v, "round " + round + ": games disagree on a barrel");
                }
            }
        }

        // ---- OwnershipBatch ----

        private sealed class BatchOutcome
        {
            public int Calls;
            public int[] Granted;
            public KeyValuePair<int, OwnershipResult>[] Refused;
            public float At;
            public void Done(int[] g, KeyValuePair<int, OwnershipResult>[] r) { Calls++; Granted = g; Refused = r; }
        }

        private static void BatchEmptyFinishesAtSeal()
        {
            var o = new BatchOutcome();
            var b = new OwnershipBatch(0, o.Done);
            Check(o.Calls == 0 && !b.IsDone, "not before Seal");
            b.Seal();
            Check(o.Calls == 1 && b.IsDone && o.Granted.Length == 0 && o.Refused.Length == 0, "done once at Seal, empty");
        }

        private static void BatchSynchronousOnceAtSeal()
        {
            var o = new BatchOutcome();
            var b = new OwnershipBatch(3, o.Done);
            b.Answer(0, OwnershipResult.Granted);
            b.Answer(1, OwnershipResult.Granted);
            b.Answer(2, OwnershipResult.Gone);
            Check(o.Calls == 0, "not before Seal although every slot is answered");
            b.Seal();
            b.Seal();
            Check(o.Calls == 1, "exactly once");
            Check(o.Granted.Length == 2 && o.Refused.Length == 1 && o.Refused[0].Key == 2 && o.Refused[0].Value == OwnershipResult.Gone, "lists");
        }

        private static void BatchLateAnswerFinishes()
        {
            var o = new BatchOutcome();
            var b = new OwnershipBatch(4, o.Done);
            b.Answer(2, OwnershipResult.Granted);
            b.Seal();
            b.Answer(0, OwnershipResult.InUse);
            b.Answer(3, OwnershipResult.Granted);
            Check(o.Calls == 0, "waits for slot 1");
            b.Answer(1, OwnershipResult.NoAnswer);
            Check(o.Calls == 1, "done on the last answer");
            Check(o.Granted.Length == 2 && o.Granted[0] == 2 && o.Granted[1] == 3, "granted indexes 2, 3");
            Check(o.Refused.Length == 2 && o.Refused[0].Key == 0 && o.Refused[0].Value == OwnershipResult.InUse
                && o.Refused[1].Key == 1 && o.Refused[1].Value == OwnershipResult.NoAnswer, "refused 0 InUse, 1 NoAnswer");
        }

        private static void BatchRepeatedAnswersIgnored()
        {
            var o = new BatchOutcome();
            var b = new OwnershipBatch(2, o.Done);
            b.Answer(0, OwnershipResult.Held);
            b.Answer(0, OwnershipResult.Granted);
            b.Answer(5, OwnershipResult.Granted);
            b.Answer(-1, OwnershipResult.Granted);
            b.Seal();
            Check(o.Calls == 0, "slot 1 still open");
            b.Answer(1, OwnershipResult.Granted);
            b.Answer(1, OwnershipResult.Refused);
            Check(o.Calls == 1 && o.Refused.Length == 1 && o.Refused[0].Value == OwnershipResult.Held && o.Granted.Length == 1, "first answers count");
        }

        private static void BatchThrowingCallbackContained()
        {
            int calls = 0, errors = 0;
            var b = new OwnershipBatch(1, (g, r) => { calls++; throw new InvalidOperationException("mod bug"); });
            b.CallbackError = e => errors++;
            b.Answer(0, OwnershipResult.Granted);
            b.Seal();
            b.Answer(0, OwnershipResult.Granted);
            b.Seal();
            Check(calls == 1 && errors == 1 && b.IsDone, "one call, one error report");
        }

        private static void BatchOverNetwork()
        {
            // A client asks three chests: one open on the host, one free on the host, one owned by a game without Runeskald.
            var net = new SimNet();
            var host = net.Add(1, true);
            var client = net.Add(2, true);
            net.Add(3, false);
            var open = net.Spawn(1, 1, 5);
            var free = net.Spawn(2, 1, 5);
            var silent = net.Spawn(3, 3, 5);
            host.Open.Add(open);
            var o = new BatchOutcome();
            var b = new OwnershipBatch(3, (g, r) => { o.Done(g, r); o.At = net.Now; });
            var keys = new[] { open, free, silent };
            for (int i = 0; i < keys.Length; i++)
            {
                int index = i;
                client.Protocol.Request(keys[i], client.Id, net.Now, 3f, () => b.Answer(index, OwnershipResult.Granted), r => b.Answer(index, r));
            }
            b.Seal();
            net.Run(2.5f);
            Check(o.Calls == 0, "waits for the silent owner");
            net.Run(1f);
            Check(o.Calls == 1, "done once");
            Check(o.At >= 2.95f && o.At <= 3.1f, "at about 3 s (" + o.At + ")");
            Check(o.Granted.Length == 1 && o.Granted[0] == 1 && client.IsOwner(free), "the free chest is granted");
            int inUse = 0, noAnswer = 0;
            foreach (var r in o.Refused) { if (r.Value == OwnershipResult.InUse) inUse++; if (r.Value == OwnershipResult.NoAnswer) noAnswer++; }
            Check(inUse == 1 && noAnswer == 1, "InUse 1, NoAnswer 1");
            net.Run(5f);
            Check(o.Calls == 1, "never again");
        }
    }
}
