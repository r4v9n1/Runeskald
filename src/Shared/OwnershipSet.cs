using System;
using System.Collections.Generic;
using Runeskald.Pure;

namespace Runeskald.Shared
{
    /// <summary>The answers of <see cref="SharedObjects.RequestOwnershipAll"/>.</summary>
    public sealed class OwnershipBatchResult
    {
        internal readonly List<ZNetView> GrantedList = new List<ZNetView>();
        internal readonly List<KeyValuePair<ZNetView, OwnershipResult>> RefusedList = new List<KeyValuePair<ZNetView, OwnershipResult>>();

        internal OwnershipBatchResult() { }

        /// <summary>Objects this game owns now (check IsMine again before a later change).</summary>
        public IList<ZNetView> Granted { get { return GrantedList.AsReadOnly(); } }

        /// <summary>Objects not handed over, with the reason.</summary>
        public IList<KeyValuePair<ZNetView, OwnershipResult>> Refused { get { return RefusedList.AsReadOnly(); } }

        /// <summary>How many objects were refused for <paramref name="reason"/>.</summary>
        public int CountOf(OwnershipResult reason)
        {
            int n = 0;
            foreach (var r in RefusedList) if (r.Value == reason) n++;
            return n;
        }
    }

    /// <summary>Tuning for an <see cref="OwnershipSet"/>. The defaults suit chests around a player.</summary>
    public sealed class OwnershipSetOptions
    {
        /// <summary>Most open requests at once (1-16). Default 4.</summary>
        public int MaxPendingRequests = 4;
        /// <summary>Least time between two new requests, so a set never floods an owner (seconds). Default 0.1.</summary>
        public float MinSecondsBetweenRequests = 0.1f;
        /// <summary>
        /// After the mod uses an object (<see cref="OwnershipSet.MarkUsed"/>), the set keeps it this long: other games'
        /// requests get Held meanwhile (at most 10 s, the hold limit). A lost object is not asked for again before this has
        /// passed. Default 10.
        /// </summary>
        public float KeepSeconds = 10f;
        /// <summary>Wait after Held, InUse or Refused before asking again (unless the owner changes). Default 5.</summary>
        public float BusyRetrySeconds = 5f;
        /// <summary>Wait after NoAccess before asking again. Default 30.</summary>
        public float NoAccessRetrySeconds = 30f;
        /// <summary>After NoAnswer, objects of that owner are skipped this long (it most likely runs no Runeskald). Default 60.</summary>
        public float SilentOwnerSeconds = 60f;
        /// <summary>Time-out of each request. Default <see cref="SharedObjects.DefaultTimeoutSeconds"/>.</summary>
        public float TimeoutSeconds = SharedObjects.DefaultTimeoutSeconds;
    }

    /// <summary>Where an object stands in an <see cref="OwnershipSet"/>.</summary>
    public enum OwnershipSetState
    {
        /// <summary>Not in the set's wanted list.</summary>
        NotWanted = 0,
        /// <summary>This game owns it.</summary>
        Mine = 1,
        /// <summary>Its owner is being asked.</summary>
        Asking = 2,
        /// <summary>It will be asked for (after a wait, or when a request slot is free).</summary>
        Waiting = 3,
        /// <summary>Not asked for now: its owner did not answer, or it was lost to another game and is not needed.</summary>
        Skipped = 4,
    }

    /// <summary>
    /// Objects a mod wants to own while an activity lasts (a build hammer out, a crafting window open). The set asks the
    /// owners in the background, a few at a time, through <see cref="SharedObjects.RequestOwnership(ZNetView, Action, Action{OwnershipResult}, float)"/>.
    /// It never claims an object another game owns and never gives anything away. The mod changes an object only while
    /// <see cref="SharedObjects.IsMine"/> is true. Two games that want the same objects do not trade them back and forth: an
    /// object the mod used is kept for KeepSeconds; an object lost to another game is asked for again only when it is
    /// needed; an owner that does not answer is skipped. While one game keeps using an object, another game that asks gets
    /// Held until the use stops. Create one set per activity and keep it; it is ticked by Runeskald.
    /// </summary>
    public sealed class OwnershipSet
    {
        private readonly OwnershipSetPlanner _planner;
        private readonly long _holder;
        private readonly List<SetCandidate> _candidates = new List<SetCandidate>();

        /// <summary>Creates a set. <paramref name="name"/> = the mod's GUID (for logs).</summary>
        public OwnershipSet(string name, OwnershipSetOptions options = null)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("A set needs a name (the mod's GUID).", "name");
            var o = options ?? new OwnershipSetOptions();
            Name = name;
            _planner = new OwnershipSetPlanner(new OwnershipSetRules
            {
                MaxPending = o.MaxPendingRequests,
                MinGap = o.MinSecondsBetweenRequests,
                Keep = o.KeepSeconds,
                BusyRetry = o.BusyRetrySeconds,
                NoAccessRetry = o.NoAccessRetrySeconds,
                SilentOwner = o.SilentOwnerSeconds,
                Timeout = o.TimeoutSeconds,
            });
            _holder = SharedObjects.NewHolder();
        }

        /// <summary>The name given at creation (the mod's GUID).</summary>
        public string Name { get; private set; }

        /// <summary>True between <see cref="SetWanted"/> and <see cref="Stop"/>.</summary>
        public bool Active { get; private set; }

        /// <summary>Objects this game owns among the wanted ones (for diagnostics).</summary>
        public int OwnedCount { get { return _planner.Owned; } }

        /// <summary>Open requests of this set.</summary>
        public int PendingCount { get { return _planner.Pending; } }

        /// <summary>
        /// Replaces the wanted objects, in the order to ask (nearest first), and activates the set. <paramref name="needed"/>
        /// marks the objects the activity cannot do without right now (for example: the player is short of a material and
        /// this chest has it); null = all needed. An object lost to another game is asked for again only while needed. The
        /// same object given twice counts once. Objects left out are forgotten; their ownership stays as the game decides.
        /// Call it whenever the candidates change (for example twice a second).
        /// </summary>
        public void SetWanted(IList<ZNetView> views, Predicate<ZNetView> needed = null)
        {
            _candidates.Clear();
            if (views != null)
            {
                foreach (var v in views)
                {
                    if (v == null || !v.IsValid()) continue;
                    ZDO zdo = v.GetZDO();
                    if (zdo == null) continue;
                    _candidates.Add(new SetCandidate(SharedObjects.KeyOf(zdo.m_uid), zdo.GetOwner(), SharedObjects.IsMine(v), needed == null || needed(v)));
                }
            }
            _planner.Update(_candidates, SharedObjects.Clock());
            _candidates.Clear();
            Active = true;
            SharedObjects.AddSet(this);
        }

        /// <summary>
        /// The activity used this owned object now (for example took items from it): keeps it for KeepSeconds more, so other
        /// games' requests get Held. Ignored when this game does not own it or the set is stopped.
        /// </summary>
        public void MarkUsed(ZNetView view)
        {
            if (!Active || !SharedObjects.IsMine(view)) return;
            SharedObjects.HoldKey(SharedObjects.KeyOf(view.GetZDO().m_uid), _holder, _planner.Rules.Keep);
        }

        /// <summary>The state of one object in this set.</summary>
        public OwnershipSetState GetState(ZNetView view)
        {
            if (view == null || !view.IsValid() || view.GetZDO() == null) return OwnershipSetState.NotWanted;
            switch (_planner.StateOf(SharedObjects.KeyOf(view.GetZDO().m_uid), SharedObjects.Clock()))
            {
                case SetEntryState.Mine: return OwnershipSetState.Mine;
                case SetEntryState.Asking: return OwnershipSetState.Asking;
                case SetEntryState.Waiting: return OwnershipSetState.Waiting;
                case SetEntryState.Skipped: return OwnershipSetState.Skipped;
                default: return OwnershipSetState.NotWanted;
            }
        }

        /// <summary>Ends the activity: forgets the wanted objects and ends the keeps this set placed (never ownership).</summary>
        public void Stop()
        {
            Active = false;
            _planner.Clear();
            SharedObjects.ReleaseHolder(_holder);
            SharedObjects.RemoveSet(this); // Runeskald ticks only active sets, so sets a mod drops are not kept alive
        }

        internal void Tick(float now)
        {
            if (!Active || _planner.Count == 0 || !SharedObjects.IsReady) return;
            _planner.Tick(now, SharedObjects.Clock, SharedObjects.IsOwnerKey,
                (key, onGranted, onRefused) => SharedObjects.RequestOwnership(SharedObjects.IdOf(key), onGranted, onRefused, _planner.Rules.Timeout));
        }

        internal void OnSessionReset()
        {
            _planner.Reset();
        }
    }
}
