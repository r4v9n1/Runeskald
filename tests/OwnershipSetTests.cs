using System;
using System.Collections.Generic;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    /// <summary>
    /// OwnershipSetPlanner (the rules behind Runeskald.Shared.OwnershipSet), per-holder holds, and the wait for late data
    /// after a Granted reply. The two-game runs drive the planner the way OwnershipSet does, on the SimNet of OwnershipTests.cs.
    /// </summary>
    internal static partial class Program
    {
        private static ObjectKey K(uint id) { return new ObjectKey(1, id); }

        private static OwnershipSetRules Rules(int maxPending = 16, float minGap = 0f)
        {
            return new OwnershipSetRules { MaxPending = maxPending, MinGap = minGap };
        }

        private static List<SetCandidate> Cands(params SetCandidate[] c) { return new List<SetCandidate>(c); }

        private static List<ObjectKey> Take(OwnershipSetPlanner p, float now)
        {
            var into = new List<ObjectKey>();
            p.TakeRequests(now, into);
            return into;
        }

        private static void Answer(OwnershipSetPlanner p, ObjectKey k, OwnershipResult r, float now) { p.OnResult(k, p.TicketOf(k), r, now); }

        // ---- Planner rules ----

        private static void SetMineNeverRequested()
        {
            var p = new OwnershipSetPlanner(Rules());
            p.Update(Cands(new SetCandidate(K(1), 10, true, true), new SetCandidate(K(2), 9, false, true)), 0f);
            var t = Take(p, 0f);
            Check(t.Count == 1 && t[0].Equals(K(2)), "only the object owned elsewhere is asked");
            Check(Take(p, 1f).Count == 0, "nothing asked twice while asking");
        }

        private static void SetPendingAndGapLimits()
        {
            var p = new OwnershipSetPlanner(Rules(4, 0.1f));
            var list = new List<SetCandidate>();
            for (uint i = 1; i <= 10; i++) list.Add(new SetCandidate(K(i), 9, false, true));
            p.Update(list, 0f);
            var starts = new List<float>();
            for (int f = 0; f < 100; f++)
            {
                float now = f * 0.02f;
                foreach (var k in Take(p, now)) starts.Add(now);
                Check(p.Pending <= 4, "at most 4 open requests");
            }
            Check(starts.Count == 4, "4 started, got " + starts.Count);
            for (int i = 1; i < starts.Count; i++) Check(starts[i] - starts[i - 1] >= 0.0999f, "starts at least 0.1 s apart");
        }

        private static void SetNeededFirstInOrder()
        {
            var p = new OwnershipSetPlanner(Rules());
            p.Update(Cands(new SetCandidate(K(1), 9, false, false), new SetCandidate(K(2), 9, false, true),
                           new SetCandidate(K(3), 9, false, false), new SetCandidate(K(4), 9, false, true)), 0f);
            var t = Take(p, 0f);
            Check(t.Count == 4 && t[0].Equals(K(2)) && t[1].Equals(K(4)) && t[2].Equals(K(1)) && t[3].Equals(K(3)), "order 2, 4, 1, 3");
        }

        private static void SetBusyWaitsThenAsks()
        {
            foreach (var r in new[] { OwnershipResult.Held, OwnershipResult.InUse, OwnershipResult.Refused })
            {
                var p = new OwnershipSetPlanner(Rules());
                p.Update(Cands(new SetCandidate(K(1), 9, false, true)), 0f);
                Take(p, 0f);
                Answer(p, K(1), r, 1f);
                Check(Take(p, 5.9f).Count == 0, r + ": waits");
                Check(p.StateOf(K(1), 5.9f) == SetEntryState.Waiting, r + ": Waiting");
                Check(Take(p, 6.01f).Count == 1, r + ": asked again after 5 s");
            }
        }

        private static void SetNoAccessWaits()
        {
            var p = new OwnershipSetPlanner(Rules());
            p.Update(Cands(new SetCandidate(K(1), 9, false, true)), 0f);
            Take(p, 0f);
            Answer(p, K(1), OwnershipResult.NoAccess, 1f);
            Check(Take(p, 30.9f).Count == 0, "waits 30 s");
            Check(Take(p, 31.01f).Count == 1, "asked again after 30 s");
        }

        private static void SetSilentOwnerSkipped()
        {
            var p = new OwnershipSetPlanner(Rules());
            p.Update(Cands(new SetCandidate(K(1), 9, false, true), new SetCandidate(K(2), 9, false, true), new SetCandidate(K(3), 8, false, true)), 0f);
            Take(p, 0f);
            Answer(p, K(1), OwnershipResult.NoAnswer, 3f);
            Answer(p, K(3), OwnershipResult.Held, 3f);
            Check(p.StateOf(K(1), 3f) == SetEntryState.Skipped, "Skipped");
            Answer(p, K(2), OwnershipResult.Held, 3.1f);
            var t = Take(p, 9f);
            Check(t.Count == 1 && t[0].Equals(K(3)), "every object of the silent owner is skipped; others go on");
            Check(Take(p, 63.1f).Count == 2, "asked again after 60 s");
        }

        private static void SetOwnerChangeEndsWait()
        {
            var p = new OwnershipSetPlanner(Rules());
            p.Update(Cands(new SetCandidate(K(1), 9, false, true)), 0f);
            Take(p, 0f);
            Answer(p, K(1), OwnershipResult.Held, 1f);
            Check(Take(p, 2f).Count == 0, "waits");
            p.Update(Cands(new SetCandidate(K(1), 7, false, true)), 2f);
            Check(Take(p, 2f).Count == 1, "the new owner is asked at once");
        }

        private static void SetLostAskedOnlyWhenNeeded()
        {
            var p = new OwnershipSetPlanner(Rules());
            p.Update(Cands(new SetCandidate(K(1), 10, true, false)), 0f);
            p.Update(Cands(new SetCandidate(K(1), 9, false, false)), 1f); // another game took it
            Check(Take(p, 20f).Count == 0, "not needed: never asked again");
            Check(p.StateOf(K(1), 20f) == SetEntryState.Skipped, "Skipped while not needed");
            var q = new OwnershipSetPlanner(Rules());
            q.Update(Cands(new SetCandidate(K(1), 10, true, true)), 0f);
            q.Update(Cands(new SetCandidate(K(1), 9, false, true)), 1f);
            Check(Take(q, 10.9f).Count == 0, "needed: not before Keep (10 s)");
            Check(Take(q, 11.01f).Count == 1, "needed: asked again after Keep");
            // A not-needed lost object becomes needed: asked once Keep has passed.
            p.Update(Cands(new SetCandidate(K(1), 9, false, true)), 20f);
            Check(Take(p, 20f).Count == 1, "asked once needed");
        }

        private static void SetGoneAndEnded()
        {
            var p = new OwnershipSetPlanner(Rules());
            p.Update(Cands(new SetCandidate(K(1), 9, false, true), new SetCandidate(K(2), 8, false, true)), 0f);
            Take(p, 0f);
            Answer(p, K(1), OwnershipResult.Gone, 1f);
            Check(!p.IsWanted(K(1)) && p.Count == 1, "Gone drops the entry");
            Answer(p, K(2), OwnershipResult.NoAnswer, 1f);
            p.Update(Cands(new SetCandidate(K(2), 8, false, true), new SetCandidate(K(3), 8, false, true)), 2f);
            Check(Take(p, 2f).Count == 0, "owner 8 silent");
            p.Clear();
            p.Update(Cands(new SetCandidate(K(3), 8, false, true)), 2f);
            Check(Take(p, 2f).Count == 0, "Clear keeps the silent-owner memory");
            p.Update(Cands(new SetCandidate(K(4), 9, false, true), new SetCandidate(K(3), 8, false, true)), 2f);
            Take(p, 2f);
            Answer(p, K(4), OwnershipResult.Ended, 2.5f);
            Check(p.Count == 0 && p.Pending == 0, "Ended resets the planner");
            p.Update(Cands(new SetCandidate(K(3), 8, false, true)), 3f);
            Check(Take(p, 3f).Count == 1, "and the silent-owner memory");
        }

        private static void SetDuplicateKeysCountOnce()
        {
            var p = new OwnershipSetPlanner(Rules());
            p.Update(Cands(new SetCandidate(K(1), 9, false, false), new SetCandidate(K(1), 9, false, true), new SetCandidate(K(2), 9, false, false)), 0f);
            Check(p.Count == 2, "two objects");
            var t = Take(p, 0f);
            Check(t.Count == 2 && t[0].Equals(K(1)), "asked once, needed because one copy is");
        }

        private static void SetSynchronousAnswersInTick()
        {
            var p = new OwnershipSetPlanner(Rules(1, 0.1f));
            p.Update(Cands(new SetCandidate(K(1), 0, false, true), new SetCandidate(K(2), 0, false, true), new SetCandidate(K(3), 9, false, true), new SetCandidate(K(4), 9, false, true)), 0f);
            var asked = new List<ObjectKey>();
            p.Tick(0f, () => 0f, k => false, (k, g, r) =>
            {
                asked.Add(k);
                if (k.Equals(K(1))) g();
                else if (k.Equals(K(2))) r(OwnershipResult.Gone);
            });
            Check(asked.Count == 3, "both unowned objects (no slot used) and one owned one asked, got " + asked.Count);
            Check(p.StateOf(K(1), 0f) == SetEntryState.Mine, "synchronous Granted: Mine");
            Check(!p.IsWanted(K(2)), "synchronous Gone: dropped");
            Check(p.StateOf(K(3), 0f) == SetEntryState.Asking && p.Pending == 1, "the owned one waits for its answer");

            var q = new OwnershipSetPlanner(Rules());
            q.Update(Cands(new SetCandidate(K(1), 9, false, true), new SetCandidate(K(2), 9, false, true), new SetCandidate(K(3), 9, false, true)), 0f);
            int calls = 0;
            q.Tick(0f, () => 0f, k => false, (k, g, r) => { calls++; r(OwnershipResult.Ended); });
            Check(calls == 1 && q.Count == 0, "a synchronous Ended stops the rest of the tick and resets");
        }

        private static void SetUnownedTakeNoSlots()
        {
            var p = new OwnershipSetPlanner(Rules(4, 0.1f));
            var list = new List<SetCandidate>();
            for (uint i = 1; i <= 50; i++) list.Add(new SetCandidate(K(i), 0, false, true));
            p.Update(list, 0f);
            int n = 0;
            p.Tick(0f, () => 0f, k => false, (k, g, r) => { n++; g(); });
            Check(n == 50 && p.Owned == 50, "50 objects nobody owns taken in one tick, got " + n);
        }

        private static void SetLateAnswersIgnored()
        {
            var p = new OwnershipSetPlanner(Rules());
            p.Update(Cands(new SetCandidate(K(1), 9, false, true)), 0f);
            Take(p, 0f);
            long old = p.TicketOf(K(1));
            p.Clear();
            p.OnResult(K(1), old, OwnershipResult.Granted, 1f);
            Check(p.Count == 0 && p.Owned == 0, "an answer after Clear is ignored");
            p.Update(Cands(new SetCandidate(K(1), 9, false, true)), 2f);
            Take(p, 2f);
            p.OnResult(K(1), old, OwnershipResult.Held, 2.1f);
            Check(p.StateOf(K(1), 2.1f) == SetEntryState.Asking, "an answer to an older request is ignored");
        }

        private static void SetKeepClamped()
        {
            var r = new OwnershipSetRules { Keep = 1000f, MaxPending = 99, MinGap = -1f }.Normalized();
            Check(r.Keep == OwnershipProtocol.MaxHoldSeconds && r.MaxPending == 16 && r.MinGap == 0f, "Keep 10, MaxPending 16, MinGap 0");
        }

        private static void SetLateDataNotSilent()
        {
            var p = new OwnershipSetPlanner(Rules());
            p.Update(Cands(new SetCandidate(K(1), 9, false, true), new SetCandidate(K(2), 9, false, true)), 0f);
            Action<OwnershipResult> refuse1 = null;
            p.Tick(0f, () => 3f, k => k.Equals(K(1)), (k, g, r) => { if (k.Equals(K(1))) refuse1 = r; });
            refuse1(OwnershipResult.NoAnswer);
            Check(p.StateOf(K(1), 3f) == SetEntryState.Mine, "NoAnswer for an object this game owns by then counts as Granted");
            Check(p.StateOf(K(2), 3f) == SetEntryState.Asking, "its owner is not marked silent");
        }

        // ---- Holds per holder, late data after Granted ----

        private static void HoldsPerHolder()
        {
            var net = new SimNet();
            var host = net.Add(1, true);
            var chest = net.Spawn(1, 1, 1);
            Check(host.Protocol.Hold(chest, 0f, 8f), "mod X holds");
            Check(host.Protocol.Hold(chest, 5L, 1f, 4f), "the set holds later");
            host.Protocol.ReleaseHolder(5L);
            Check(host.Protocol.IsHeld(chest, 2f), "X's hold survives the set's Stop");
            Check(!host.Protocol.IsHeldBy(chest, 5L, 2f), "the set's hold is gone");
            host.Protocol.Hold(chest, 5L, 2f, 9f);
            host.Protocol.Release(chest);
            Check(host.Protocol.IsHeld(chest, 3f), "X's Release leaves the set's hold");
            Check(!host.Protocol.IsHeld(chest, 11.01f), "each hold ends at 10 s at most");
            host.Protocol.Tick(12f);
            Check(!host.Protocol.IsHeld(chest, 12f), "expired holds are gone");
        }

        private static void GrantedWaitsForLateData()
        {
            var net = new SimNet { Latency = 0.1f, DataLatency = 4f };
            net.Add(1, true);
            var client = net.Add(2, true);
            var chest = net.Spawn(1, 1, 8);
            var o = new Outcome();
            Ask(net, client, chest, o, 3f);
            net.Run(3.5f);
            Check(o.Granted + o.Refused == 0, "no NoAnswer at the time-out after a Granted reply");
            net.Run(1f);
            o.Expect(OwnershipResult.Granted, "granted when the late data arrived");

            var net2 = new SimNet { Latency = 0.1f, DataLatency = 10f };
            net2.Add(1, true);
            var c2 = net2.Add(2, true);
            var chest2 = net2.Spawn(1, 1, 8);
            var o2 = new Outcome();
            Ask(net2, c2, chest2, o2, 3f);
            net2.Run(5.9f);
            Check(o2.Granted + o2.Refused == 0, "waits up to 3 s past the time-out");
            net2.Run(0.2f);
            o2.Expect(OwnershipResult.NoAnswer, "bounded: NoAnswer when the data never comes");
            Check(c2.Protocol.PendingCount == 0, "nothing pending");
        }

        // ---- Two games with sets on the simulated network ----

        /// <summary>The game layer of OwnershipSet, on a SimPeer.</summary>
        private sealed class SimSet
        {
            private readonly SimNet _net;
            public readonly SimPeer Peer;
            public readonly OwnershipSetPlanner Planner;
            private readonly long _holder;
            public bool Active;

            public SimSet(SimNet net, SimPeer peer, long holder)
            {
                _net = net; Peer = peer; _holder = holder;
                Planner = new OwnershipSetPlanner(new OwnershipSetRules());
                net.Tickers.Add(Tick);
            }

            public void SetWanted(ObjectKey key, bool needed)
            {
                Planner.Update(Cands(new SetCandidate(key, Peer.OwnerOf(key), Peer.IsOwner(key), needed)), _net.Now);
                Active = true;
            }

            public void MarkUsed(ObjectKey key)
            {
                if (Active && Peer.IsOwner(key)) Peer.Protocol.Hold(key, _holder, _net.Now, Planner.Rules.Keep);
            }

            public void Stop()
            {
                Active = false;
                Planner.Clear();
                Peer.Protocol.ReleaseHolder(_holder);
            }

            private void Tick()
            {
                if (!Active) return;
                Planner.Tick(_net.Now, () => _net.Now, Peer.IsOwner, (k, g, r) => Peer.Protocol.Request(k, Peer.Id, _net.Now, Planner.Rules.Timeout, g, r));
            }
        }

        /// <summary>Counts how often the real owner of an object changes.</summary>
        private sealed class OwnerWatch
        {
            public int Changes;
            public float LastChange;
            private long _owner;

            public OwnerWatch(SimNet net, ObjectKey key)
            {
                _owner = Current(net, key);
                net.Tickers.Add(() =>
                {
                    long o = Current(net, key);
                    if (o != 0L && o != _owner) { Changes++; LastChange = net.Now; _owner = o; }
                });
            }

            private static long Current(SimNet net, ObjectKey key)
            {
                foreach (var p in net.Peers.Values) if (p.IsOwner(key)) return p.Id;
                return 0L;
            }
        }

        private static void Every(SimNet net, float seconds, Action a)
        {
            float next = net.Now;
            net.Tickers.Add(() => { if (net.Now >= next) { next = net.Now + seconds; a(); } });
        }

        private static void SetsIdleSettle()
        {
            var net = new SimNet();
            var a = new SimSet(net, net.Add(1, true), 11);
            var b = new SimSet(net, net.Add(2, true), 12);
            var chest = net.Spawn(1, 1, 20);
            var watch = new OwnerWatch(net, chest);
            Every(net, 0.5f, () => { a.SetWanted(chest, false); b.SetWanted(chest, false); });
            net.Run(120f);
            Check(watch.Changes == 1, "one hand-over, got " + watch.Changes);
            Check(watch.LastChange < 2f, "and none after it settled (last at " + watch.LastChange + ")");
        }

        private static void SetsBothNeedSwapRarely()
        {
            var net = new SimNet();
            var sets = new[] { new SimSet(net, net.Add(1, true), 11), new SimSet(net, net.Add(2, true), 12) };
            var chest = net.Spawn(1, 1, 100);
            var watch = new OwnerWatch(net, chest);
            var had = new bool[2];
            Every(net, 0.5f, () =>
            {
                for (int i = 0; i < 2; i++)
                {
                    var s = sets[i];
                    s.SetWanted(chest, true);
                    bool mine = s.Peer.IsOwner(chest);
                    // Each game uses the chest once each time it gets it (takes one item), then idles.
                    if (mine && !had[i]) { s.Peer.Take(chest, 1); s.MarkUsed(chest); }
                    had[i] = mine;
                }
            });
            net.Run(120f);
            Check(watch.Changes >= 2 && watch.Changes <= 13, "swaps at most once per 10 s, got " + watch.Changes);
            int left = net.Peers[1].Known[chest].Items;
            int bags = net.Peers[1].Bag + net.Peers[2].Bag;
            Check(net.Peers[2].Known[chest].Items == left, "both games agree on the chest");
            Check(left + bags == 100, "every item kept: chest " + left + " + bags " + bags);
        }

        private static void SetsContinuousUseKeeps()
        {
            var net = new SimNet();
            var a = new SimSet(net, net.Add(1, true), 11);
            var b = new SimSet(net, net.Add(2, true), 12);
            var chest = net.Spawn(1, 1, 100);
            var watch = new OwnerWatch(net, chest);
            bool building = true;
            Every(net, 0.5f, () => { if (building) a.SetWanted(chest, true); b.SetWanted(chest, true); });
            Every(net, 2f, () => { if (building && a.Peer.IsOwner(chest)) { a.Peer.Take(chest, 1); a.MarkUsed(chest); } });
            net.Run(60f);
            Check(watch.Changes == 0, "A keeps the chest while it uses it, changes " + watch.Changes);
            var bs = b.Planner.StateOf(chest, net.Now);
            Check(bs == SetEntryState.Waiting || bs == SetEntryState.Asking, "B waits (Held), state " + bs);
            building = false;
            a.Stop();
            net.Run(16f);
            Check(watch.Changes == 1 && b.Peer.IsOwner(chest), "B gets it within about 15 s after A stops");
            int left = net.Peers[1].Known[chest].Items;
            Check(left + net.Peers[1].Bag == 100 && net.Peers[2].Known[chest].Items == left, "items kept");
        }

        private static void SetsSilentOwnerNeverClaimed()
        {
            var net = new SimNet();
            net.Add(3, false);
            var c = new SimSet(net, net.Add(2, true), 12);
            var chest = net.Spawn(1, 3, 5);
            Every(net, 0.5f, () => c.SetWanted(chest, true));
            net.Run(30f);
            Check(c.Peer.Requests == 1, "asked once, then the silent owner is skipped (" + c.Peer.Requests + " requests)");
            Check(net.Peers[3].IsOwner(chest) && !c.Peer.IsOwner(chest), "never claimed");
            Check(c.Planner.StateOf(chest, net.Now) == SetEntryState.Skipped, "Skipped");
        }

        private static void SetsStopKeepsOthersHoldAndOwnership()
        {
            var net = new SimNet();
            var a = new SimSet(net, net.Add(1, true), 11);
            var other = net.Add(2, true);
            var chest = net.Spawn(1, 1, 5);
            Every(net, 0.5f, () => { if (a.Active) a.SetWanted(chest, true); });
            net.Run(1f);
            Check(a.Peer.Protocol.Hold(chest, net.Now, 8f), "mod X holds the chest");
            a.MarkUsed(chest);
            a.Stop();
            Check(a.Peer.Protocol.IsHeld(chest, net.Now + 5f), "X's hold survives the set's Stop");
            a.Peer.Protocol.Release(chest);
            Check(!a.Peer.Protocol.IsHeld(chest, net.Now), "nothing of the set's keep is left");
            net.Run(5f);
            Check(a.Peer.IsOwner(chest) && other.OwnerOf(chest) == 1, "Stop and leaving the list give nothing away");
        }
    }
}
