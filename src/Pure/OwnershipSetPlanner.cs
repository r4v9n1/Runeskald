using System;
using System.Collections.Generic;

namespace Runeskald.Pure
{
    /// <summary>One wanted object as the game sees it now.</summary>
    internal struct SetCandidate
    {
        public ObjectKey Key;
        /// <summary>The owner as this game knows it; 0 = nobody.</summary>
        public long Owner;
        public bool Mine;
        public bool Needed;

        public SetCandidate(ObjectKey key, long owner, bool mine, bool needed) { Key = key; Owner = owner; Mine = mine; Needed = needed; }
    }

    /// <summary>Where an object stands in a set (mirrors the public Runeskald.Shared.OwnershipSetState).</summary>
    internal enum SetEntryState { NotWanted, Mine, Asking, Waiting, Skipped }

    /// <summary>The tuning of an ownership set, already checked (see <see cref="Normalized"/>).</summary>
    internal sealed class OwnershipSetRules
    {
        public int MaxPending = 4;
        public float MinGap = 0.1f;
        public float Keep = 10f;
        public float BusyRetry = 5f;
        public float NoAccessRetry = 30f;
        public float SilentOwner = 60f;
        public float Timeout = 3f;
        public const float NotOwnerRetry = 1f;

        /// <summary>A copy with every value in range: MaxPending 1-16, Keep 0 to the hold limit, no negative times.</summary>
        public OwnershipSetRules Normalized()
        {
            return new OwnershipSetRules
            {
                MaxPending = Math.Max(1, Math.Min(16, MaxPending)),
                MinGap = Fix(MinGap),
                Keep = Math.Min(OwnershipProtocol.MaxHoldSeconds, Fix(Keep)),
                BusyRetry = Fix(BusyRetry),
                NoAccessRetry = Fix(NoAccessRetry),
                SilentOwner = Fix(SilentOwner),
                Timeout = Math.Max(0.5f, Fix(Timeout)),
            };
        }

        private static float Fix(float v) { return float.IsNaN(v) || v < 0f ? 0f : (float.IsInfinity(v) ? 3600f : v); }
    }

    /// <summary>
    /// The game-free rules of an ownership set: which wanted objects to ask for, when, and what an answer means. It never
    /// claims or gives anything away itself; the requests go through the ownership protocol (which claims an object nobody
    /// owns, its existing rule). Keeps are placed by the game layer only when an object is really used.
    /// <para>Rules: an object this game owns is never asked for. An object lost to another game is asked for again only while
    /// it is needed, and not before Keep has passed. Held, InUse and Refused wait BusyRetry, NoAccess waits NoAccessRetry,
    /// NotOwner waits 1 s; NoAnswer skips every object of that owner for SilentOwner. A change of owner ends a wait at once.
    /// Needed objects are asked first, each group in list order, with at most MaxPending open requests and MinGap between two
    /// starts; objects nobody owns are taken at once (no network) and use neither.</para>
    /// </summary>
    internal sealed class OwnershipSetPlanner
    {
        private sealed class Entry
        {
            public ObjectKey Key;
            public long LastOwner;
            public long AskedOwner;
            public bool Mine;
            public bool Needed;
            public bool Asking;
            public bool Lost;
            public float RetryAt;
            public long Ticket;
        }

        private readonly OwnershipSetRules _rules;
        private readonly Dictionary<ObjectKey, Entry> _entries = new Dictionary<ObjectKey, Entry>();
        private readonly List<Entry> _order = new List<Entry>();
        private readonly Dictionary<long, float> _silentOwners = new Dictionary<long, float>();
        private readonly List<ObjectKey> _take = new List<ObjectKey>();
        private float _lastStart = float.NegativeInfinity;
        private long _nextTicket = 1;

        public OwnershipSetPlanner(OwnershipSetRules rules)
        {
            _rules = (rules ?? new OwnershipSetRules()).Normalized();
        }

        public OwnershipSetRules Rules { get { return _rules; } }

        /// <summary>Wanted objects in the list now.</summary>
        public int Count { get { return _order.Count; } }

        public int Pending
        {
            get { int n = 0; foreach (var e in _order) if (e.Asking) n++; return n; }
        }

        public int Owned
        {
            get { int n = 0; foreach (var e in _order) if (e.Mine) n++; return n; }
        }

        public bool IsWanted(ObjectKey key) { return _entries.ContainsKey(key); }

        /// <summary>
        /// Replaces the wanted list (ask order). The same object given twice counts once (needed when any copy is). Objects
        /// left out are forgotten. An owner change ends a wait; an object that was this game's and is not any more is lost.
        /// </summary>
        public void Update(IList<SetCandidate> wanted, float now)
        {
            var seen = new Dictionary<ObjectKey, Entry>();
            _order.Clear();
            if (wanted != null)
            {
                foreach (var c in wanted)
                {
                    Entry e;
                    if (seen.TryGetValue(c.Key, out e)) { e.Needed |= c.Needed; continue; }
                    if (!_entries.TryGetValue(c.Key, out e))
                    {
                        e = new Entry { Key = c.Key, LastOwner = c.Owner, Mine = c.Mine };
                    }
                    else
                    {
                        if (c.Owner != e.LastOwner) { e.RetryAt = 0f; e.LastOwner = c.Owner; }
                        if (e.Mine && !c.Mine) { e.Lost = true; e.RetryAt = now + _rules.Keep; }
                        e.Mine = c.Mine;
                    }
                    if (e.Mine) e.Lost = false;
                    e.Needed = c.Needed;
                    seen[c.Key] = e;
                    _order.Add(e);
                }
            }
            _entries.Clear();
            foreach (var kv in seen) _entries[kv.Key] = kv.Value;
        }

        /// <summary>
        /// Picks the objects to ask for now, marks them Asking and adds them to <paramref name="into"/>. Returns how many.
        /// </summary>
        public int TakeRequests(float now, List<ObjectKey> into)
        {
            int taken = 0;
            int pending = Pending;
            for (int pass = 0; pass < 2; pass++)
            {
                bool neededPass = pass == 0;
                foreach (var e in _order)
                {
                    if (e.Needed != neededPass || e.Mine || e.Asking || now < e.RetryAt) continue;
                    if (e.Lost && !e.Needed) continue;
                    if (IsSilent(e.LastOwner, now)) continue;
                    bool atOnce = e.LastOwner == 0L; // nobody owns it: taken without a message
                    if (!atOnce)
                    {
                        if (pending >= _rules.MaxPending) continue;
                        if (_rules.MinGap > 0f && now - _lastStart < _rules.MinGap) continue;
                        _lastStart = now;
                        pending++;
                    }
                    e.Asking = true;
                    e.AskedOwner = e.LastOwner;
                    e.Ticket = _nextTicket++;
                    into.Add(e.Key);
                    taken++;
                }
            }
            return taken;
        }

        /// <summary>The ticket of the open request for an object (0 when none); answers carry it back.</summary>
        public long TicketOf(ObjectKey key)
        {
            Entry e;
            return _entries.TryGetValue(key, out e) && e.Asking ? e.Ticket : 0L;
        }

        /// <summary>An answer. Answers for objects no longer wanted, or for an older request, are ignored.</summary>
        public void OnResult(ObjectKey key, long ticket, OwnershipResult result, float now)
        {
            Entry e;
            if (!_entries.TryGetValue(key, out e) || !e.Asking || e.Ticket != ticket) return;
            e.Asking = false;
            switch (result)
            {
                case OwnershipResult.Granted:
                    e.Mine = true; e.Lost = false; e.RetryAt = 0f;
                    break;
                case OwnershipResult.Held:
                case OwnershipResult.InUse:
                case OwnershipResult.Refused:
                    e.RetryAt = now + _rules.BusyRetry;
                    break;
                case OwnershipResult.NoAccess:
                    e.RetryAt = now + _rules.NoAccessRetry;
                    break;
                case OwnershipResult.NoAnswer:
                    if (e.AskedOwner != 0L) _silentOwners[e.AskedOwner] = now + _rules.SilentOwner;
                    e.RetryAt = now + _rules.SilentOwner;
                    break;
                case OwnershipResult.NotOwner:
                    e.RetryAt = now + OwnershipSetRules.NotOwnerRetry;
                    break;
                case OwnershipResult.Gone:
                    _entries.Remove(key);
                    _order.Remove(e);
                    break;
                case OwnershipResult.Ended:
                    Reset();
                    break;
            }
        }

        /// <summary>
        /// One planning step: takes the requests due now (a copy, so answers that come back at once may change the list) and
        /// starts each through <paramref name="request"/>(key, onGranted, onRefused). A NoAnswer for an object this game owns by
        /// then counts as Granted (the data came late), so its owner is not marked silent.
        /// </summary>
        public void Tick(float now, Func<float> clock, Func<ObjectKey, bool> isOwner, Action<ObjectKey, Action, Action<OwnershipResult>> request)
        {
            _take.Clear();
            if (TakeRequests(now, _take) == 0) return;
            ObjectKey[] keys = _take.ToArray();
            _take.Clear();
            foreach (var k in keys)
            {
                ObjectKey key = k;
                long ticket = TicketOf(key);
                if (ticket == 0L) continue; // an answer during this loop ended or dropped it
                request(key,
                    () => OnResult(key, ticket, OwnershipResult.Granted, clock()),
                    r => OnResult(key, ticket, r == OwnershipResult.NoAnswer && isOwner(key) ? OwnershipResult.Granted : r, clock()));
            }
        }

        public SetEntryState StateOf(ObjectKey key, float now)
        {
            Entry e;
            if (!_entries.TryGetValue(key, out e)) return SetEntryState.NotWanted;
            if (e.Mine) return SetEntryState.Mine;
            if (e.Asking) return SetEntryState.Asking;
            if ((e.Lost && !e.Needed) || IsSilent(e.LastOwner, now)) return SetEntryState.Skipped;
            return SetEntryState.Waiting;
        }

        /// <summary>Forgets the wanted objects; keeps the silent-owner memory.</summary>
        public void Clear()
        {
            _entries.Clear();
            _order.Clear();
        }

        /// <summary>Forgets everything (session end).</summary>
        public void Reset()
        {
            Clear();
            _silentOwners.Clear();
            _lastStart = float.NegativeInfinity;
        }

        private bool IsSilent(long owner, float now)
        {
            float until;
            return owner != 0L && _silentOwners.TryGetValue(owner, out until) && now < until;
        }
    }
}
