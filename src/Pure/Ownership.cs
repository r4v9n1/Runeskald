using System;
using System.Collections.Generic;

namespace Runeskald.Pure
{
    /// <summary>The answer to an ownership request.</summary>
    public enum OwnershipResult
    {
        /// <summary>This game owns the object now and has its latest data: it may change it.</summary>
        Granted = 0,
        /// <summary>The peer asked no longer owned the object (asked again once, then given up).</summary>
        NotOwner = 1,
        /// <summary>The owner holds the object for its own change right now.</summary>
        Held = 2,
        /// <summary>Someone has the object open (a chest window).</summary>
        InUse = 3,
        /// <summary>The asking player may not use the object (ward, private chest).</summary>
        NoAccess = 4,
        /// <summary>A mod's guard on the owner's side said no.</summary>
        Refused = 5,
        /// <summary>No answer in time: the owner does not run Runeskald, or left.</summary>
        NoAnswer = 6,
        /// <summary>The object no longer exists.</summary>
        Gone = 7,
        /// <summary>The session ended before the answer came.</summary>
        Ended = 8,
    }

    /// <summary>A network object's id (the game's ZDOID: user id and object number).</summary>
    internal struct ObjectKey : IEquatable<ObjectKey>
    {
        public readonly long User;
        public readonly uint Id;
        public ObjectKey(long user, uint id) { User = user; Id = id; }
        public bool IsNone { get { return User == 0L && Id == 0u; } }
        public bool Equals(ObjectKey o) { return User == o.User && Id == o.Id; }
        public override bool Equals(object o) { return o is ObjectKey && Equals((ObjectKey)o); }
        public override int GetHashCode() { return User.GetHashCode() * 397 ^ (int)Id; }
        public override string ToString() { return User + ":" + Id; }
    }

    /// <summary>What the ownership protocol needs from the game; the game layer and the tests each provide one.</summary>
    internal interface IOwnershipWorld
    {
        /// <summary>This game's peer id (the id objects record as owner).</summary>
        long LocalPeer { get; }
        bool Exists(ObjectKey key);
        bool IsOwner(ObjectKey key);
        /// <summary>The owner as this game knows it; 0 = nobody.</summary>
        long OwnerOf(ObjectKey key);
        /// <summary>Takes an object nobody owns.</summary>
        void Claim(ObjectKey key);
        /// <summary>Owner side: sends the object's latest data to <paramref name="peer"/>, then makes it the owner (the game's own chest rule).</summary>
        void GiveTo(ObjectKey key, long peer);
        void SendRequest(long toPeer, ObjectKey key, long playerId, long requestId);
        void SendReply(long toPeer, long requestId, OwnershipResult result);
        /// <summary>Owner side: the built-in and mods' checks; Granted when nothing objects.</summary>
        OwnershipResult Check(ObjectKey key, long fromPeer, long playerId);
    }

    /// <summary>
    /// Owner-decides ownership hand-over, the rule the game itself uses for chests: only the current owner gives an object
    /// away, after its checks, and the asking game counts it as its own only once the object's data says so (that data
    /// carries the owner's latest contents). Game-free: the game layer and the tests drive it with their own world and clock.
    /// </summary>
    internal sealed class OwnershipProtocol
    {
        public const float MaxHoldSeconds = 10f;
        public const float RetryDelaySeconds = 0.25f;
        /// <summary>After the owner granted, the asker waits this much longer than its time-out for the object's data.</summary>
        public const float OwnerDataGraceSeconds = 3f;
        /// <summary>The holder of holds placed through <see cref="Hold(ObjectKey, float, float)"/> (a mod's own change).</summary>
        public const long DefaultHolder = 0L;

        private enum Stage { WaitReply, RetryAt, WaitOwnerData }

        private sealed class Pending
        {
            public long Id;
            public ObjectKey Key;
            public long PlayerId;
            public long AskedPeer;
            public float Deadline;
            public float RetryAt;
            public bool Retried;
            public Stage Stage;
            public Action OnGranted;
            public Action<OwnershipResult> OnRefused;
        }

        private readonly IOwnershipWorld _world;
        private readonly Dictionary<long, Pending> _pending = new Dictionary<long, Pending>();
        // Per object, per holder: until when. A holder ends only its own holds; the object is held while any hold lasts.
        private readonly Dictionary<ObjectKey, Dictionary<long, float>> _holds = new Dictionary<ObjectKey, Dictionary<long, float>>();
        private long _nextId = 1;

        /// <summary>A callback threw; the protocol keeps going.</summary>
        public Action<Exception> CallbackError;

        public OwnershipProtocol(IOwnershipWorld world)
        {
            if (world == null) throw new ArgumentNullException("world");
            _world = world;
        }

        public int PendingCount { get { return _pending.Count; } }

        /// <summary>Objects this game holds for its own change now (expired holds are dropped on Tick and here).</summary>
        public int HoldCount(float now)
        {
            ExpireHolds(now);
            return _holds.Count;
        }

        private readonly long[] _resultCounts = new long[(int)OwnershipResult.Ended + 1];

        /// <summary>Finished requests by result since this protocol was made (one per session).</summary>
        public long[] ResultCounts { get { return (long[])_resultCounts.Clone(); } }

        /// <summary>
        /// Asks for an object. Granted at once when this game owns it or nobody does; otherwise the owner is asked and
        /// exactly one callback runs later. Returns the request id (0 when it finished at once).
        /// </summary>
        public long Request(ObjectKey key, long playerId, float now, float timeoutSeconds, Action onGranted, Action<OwnershipResult> onRefused)
        {
            if (!_world.Exists(key)) { Finish(null, onRefused, OwnershipResult.Gone); return 0; }
            if (_world.IsOwner(key)) { Finish(onGranted, null, OwnershipResult.Granted); return 0; }
            long owner = _world.OwnerOf(key);
            if (owner == 0L) { _world.Claim(key); Finish(onGranted, null, OwnershipResult.Granted); return 0; }

            var p = new Pending
            {
                Id = _nextId++, Key = key, PlayerId = playerId, AskedPeer = owner,
                Deadline = now + Math.Max(0.5f, timeoutSeconds), Stage = Stage.WaitReply,
                OnGranted = onGranted, OnRefused = onRefused,
            };
            _pending[p.Id] = p;
            _world.SendRequest(owner, key, playerId, p.Id);
            return p.Id;
        }

        /// <summary>Owner side: another game asks for an object.</summary>
        public void OnRequest(long fromPeer, ObjectKey key, long playerId, long requestId, float now)
        {
            OwnershipResult result = Decide(key, fromPeer, playerId, now);
            if (result == OwnershipResult.Granted) _world.GiveTo(key, fromPeer);
            _world.SendReply(fromPeer, requestId, result);
        }

        /// <summary>The owner-side verdict, without acting on it.</summary>
        public OwnershipResult Decide(ObjectKey key, long fromPeer, long playerId, float now)
        {
            if (!_world.Exists(key)) return OwnershipResult.Gone;
            if (!_world.IsOwner(key)) return OwnershipResult.NotOwner;
            if (IsHeld(key, now)) return OwnershipResult.Held;
            return _world.Check(key, fromPeer, playerId);
        }

        /// <summary>Requester side: the asked peer answered. Unknown, late or repeated answers are ignored.</summary>
        public void OnReply(long fromPeer, long requestId, OwnershipResult result, float now)
        {
            Pending p;
            if (!_pending.TryGetValue(requestId, out p) || p.Stage != Stage.WaitReply || fromPeer != p.AskedPeer) return;
            if (result == OwnershipResult.Granted)
            {
                // Ownership is moving to this game; the data can come after the time-out (it goes through the game's send
                // queue). Wait for it a bounded time longer instead of answering NoAnswer.
                p.Stage = Stage.WaitOwnerData;
                p.Deadline += OwnerDataGraceSeconds;
                Tick(now);
                return;
            }
            if (result == OwnershipResult.NotOwner && !p.Retried)
            {
                p.Retried = true;
                p.Stage = Stage.RetryAt;
                p.RetryAt = now + RetryDelaySeconds;
                return;
            }
            Complete(p, result);
        }

        /// <summary>Call every frame: finishes requests whose data arrived, retries, and times out the rest.</summary>
        public void Tick(float now)
        {
            if (_pending.Count == 0) { ExpireHolds(now); return; }
            foreach (var p in new List<Pending>(_pending.Values))
            {
                if (!_pending.ContainsKey(p.Id)) continue;
                if (!_world.Exists(p.Key)) { Complete(p, OwnershipResult.Gone); continue; }
                if (p.Stage == Stage.WaitOwnerData || p.Stage == Stage.RetryAt)
                {
                    if (_world.IsOwner(p.Key)) { Complete(p, OwnershipResult.Granted); continue; }
                }
                if (p.Stage == Stage.RetryAt && now >= p.RetryAt)
                {
                    long owner = _world.OwnerOf(p.Key);
                    if (owner == 0L) { _world.Claim(p.Key); Complete(p, OwnershipResult.Granted); continue; }
                    p.AskedPeer = owner;
                    p.Stage = Stage.WaitReply;
                    _world.SendRequest(owner, p.Key, p.PlayerId, p.Id);
                    continue;
                }
                if (now >= p.Deadline) Complete(p, OwnershipResult.NoAnswer);
            }
            ExpireHolds(now);
        }

        /// <summary>Keeps an owned object for this game's own change: requests get Held until it ends (at most 10 s).</summary>
        public bool Hold(ObjectKey key, float now, float seconds) { return Hold(key, DefaultHolder, now, seconds); }

        /// <summary>The same for one holder: a new hold of the same holder replaces its earlier one; other holders' stay.</summary>
        public bool Hold(ObjectKey key, long holder, float now, float seconds)
        {
            if (!_world.IsOwner(key)) return false;
            Dictionary<long, float> byHolder;
            if (!_holds.TryGetValue(key, out byHolder)) { byHolder = new Dictionary<long, float>(); _holds[key] = byHolder; }
            byHolder[holder] = now + Math.Min(MaxHoldSeconds, Math.Max(0f, seconds));
            return true;
        }

        /// <summary>Ends the hold placed through <see cref="Hold(ObjectKey, float, float)"/>; other holders' holds stay.</summary>
        public void Release(ObjectKey key) { Release(key, DefaultHolder); }

        /// <summary>Ends one holder's hold on one object.</summary>
        public void Release(ObjectKey key, long holder)
        {
            Dictionary<long, float> byHolder;
            if (!_holds.TryGetValue(key, out byHolder)) return;
            byHolder.Remove(holder);
            if (byHolder.Count == 0) _holds.Remove(key);
        }

        /// <summary>Ends every hold of one holder.</summary>
        public void ReleaseHolder(long holder)
        {
            if (_holds.Count == 0) return;
            foreach (var key in new List<ObjectKey>(_holds.Keys)) Release(key, holder);
        }

        /// <summary>True while any holder's hold on the object lasts.</summary>
        public bool IsHeld(ObjectKey key, float now)
        {
            Dictionary<long, float> byHolder;
            if (!_holds.TryGetValue(key, out byHolder)) return false;
            foreach (var until in byHolder.Values) if (now < until) return true;
            return false;
        }

        /// <summary>True while this holder's hold on the object lasts.</summary>
        public bool IsHeldBy(ObjectKey key, long holder, float now)
        {
            Dictionary<long, float> byHolder;
            float until;
            return _holds.TryGetValue(key, out byHolder) && byHolder.TryGetValue(holder, out until) && now < until;
        }

        /// <summary>Ends every open request with <paramref name="result"/> and drops all holds (session end).</summary>
        public void Reset(OwnershipResult result)
        {
            foreach (var p in new List<Pending>(_pending.Values)) Complete(p, result);
            _pending.Clear();
            _holds.Clear();
        }

        private void ExpireHolds(float now)
        {
            if (_holds.Count == 0) return;
            List<KeyValuePair<ObjectKey, long>> done = null;
            foreach (var kv in _holds)
                foreach (var h in kv.Value)
                    if (now >= h.Value) (done ?? (done = new List<KeyValuePair<ObjectKey, long>>())).Add(new KeyValuePair<ObjectKey, long>(kv.Key, h.Key));
            if (done != null) foreach (var d in done) Release(d.Key, d.Value);
        }

        private void Complete(Pending p, OwnershipResult result)
        {
            _pending.Remove(p.Id);
            Finish(p.OnGranted, p.OnRefused, result);
        }

        private void Finish(Action onGranted, Action<OwnershipResult> onRefused, OwnershipResult result)
        {
            int index = (int)result;
            if (index >= 0 && index < _resultCounts.Length) _resultCounts[index]++;
            try
            {
                if (result == OwnershipResult.Granted) { if (onGranted != null) onGranted(); }
                else if (onRefused != null) onRefused(result);
            }
            catch (Exception e)
            {
                if (CallbackError != null) CallbackError(e);
            }
        }
    }

    /// <summary>
    /// The answers to several ownership requests made at once, one slot per object. The first answer per slot counts;
    /// onDone runs exactly once, after <see cref="Seal"/> and once every slot is answered (at Seal when all already are).
    /// </summary>
    internal sealed class OwnershipBatch
    {
        private readonly OwnershipResult?[] _answers;
        private readonly Action<int[], KeyValuePair<int, OwnershipResult>[]> _onDone;
        private int _open;
        private bool _sealed;

        /// <summary>The done callback threw; it is not called again.</summary>
        public Action<Exception> CallbackError;

        public OwnershipBatch(int count, Action<int[], KeyValuePair<int, OwnershipResult>[]> onDone)
        {
            if (count < 0) throw new ArgumentOutOfRangeException("count");
            _answers = new OwnershipResult?[count];
            _open = count;
            _onDone = onDone;
        }

        public bool IsDone { get; private set; }
        public int Count { get { return _answers.Length; } }

        /// <summary>The answer for one slot. Later answers for the same slot and answers out of range are ignored.</summary>
        public void Answer(int index, OwnershipResult result)
        {
            if (index < 0 || index >= _answers.Length || _answers[index].HasValue) return;
            _answers[index] = result;
            _open--;
            TryFinish();
        }

        /// <summary>Call after every request was sent.</summary>
        public void Seal()
        {
            if (_sealed) return;
            _sealed = true;
            TryFinish();
        }

        private void TryFinish()
        {
            if (!_sealed || _open > 0 || IsDone) return;
            IsDone = true;
            var granted = new List<int>();
            var refused = new List<KeyValuePair<int, OwnershipResult>>();
            for (int i = 0; i < _answers.Length; i++)
            {
                OwnershipResult r = _answers[i].Value;
                if (r == OwnershipResult.Granted) granted.Add(i);
                else refused.Add(new KeyValuePair<int, OwnershipResult>(i, r));
            }
            if (_onDone == null) return;
            try { _onDone(granted.ToArray(), refused.ToArray()); }
            catch (Exception e) { if (CallbackError != null) CallbackError(e); }
        }
    }
}
