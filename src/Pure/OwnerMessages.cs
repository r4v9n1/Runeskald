using System;
using System.Collections.Generic;

namespace Runeskald.Pure
{
    /// <summary>What a game does with a message for an object's owner that it received.</summary>
    internal enum OwnerMessageAction { Deliver, Forward, Wait, Drop }

    /// <summary>
    /// Where a message for an object's owner goes on a game that received it. A message sent to a game that has just given
    /// the object away follows the object to the owner that game knows, but never back to the game it came from: on the new
    /// owner the hand-over data often arrives after the forwarded message, and its copy then still names the old owner. The
    /// message waits there for the data instead of bouncing back.
    /// </summary>
    internal static class OwnerMessageRules
    {
        public const int MaxHops = 2;
        /// <summary>How long a message waits for this game to become the owner (= SharedObjects.DefaultTimeoutSeconds).</summary>
        public const float WaitSeconds = 3f;
        public const int MaxWaiting = 256;

        /// <summary>
        /// When a waiting message's time is up: true when it came straight from its sender (no forward yet) and this game
        /// names that sender as the owner. This game gave the object to the sender, so it goes back there once (one hop)
        /// instead of being dropped; the sender delivers it, or waits for its own hand-over data.
        /// </summary>
        public static bool ReturnToSender(bool exists, long owner, long localPeer, long immediateSender, int hops)
        {
            return exists && hops == 0 && owner != 0L && owner != localPeer && owner == immediateSender && hops < MaxHops;
        }

        /// <summary>
        /// Deliver when this game owns the object. Forward to the owner this game knows when that is another game, not the
        /// game the message just came from (<paramref name="immediateSender"/>), and the message has made fewer than
        /// <see cref="MaxHops"/> hops. Otherwise wait for the hand-over data. Unknown objects are dropped.
        /// <para>A message that came straight from its sender to a game that names that sender as the owner is ambiguous: the
        /// sender may have just given the object to this game (the data is on its way: wait), or this game may have just given
        /// it to the sender. <see cref="ReturnToSender"/> covers the second case when the wait runs out.</para>
        /// <para>The hop count comes from the network: a value no Runeskald game sends (below 0 or above MaxHops) is dropped, so
        /// a bad package cannot buy itself more forwards.</para>
        /// </summary>
        public static OwnerMessageAction Decide(bool exists, bool isOwner, long owner, long localPeer, long immediateSender, int hops)
        {
            if (!exists || hops < 0 || hops > MaxHops) return OwnerMessageAction.Drop;
            if (isOwner) return OwnerMessageAction.Deliver;
            if (owner != 0L && owner != localPeer && owner != immediateSender && hops < MaxHops) return OwnerMessageAction.Forward;
            return OwnerMessageAction.Wait;
        }
    }

    /// <summary>
    /// Messages waiting for this game to become the owner of their object. Game-free: the game layer passes its world and
    /// clock. A waiting message is delivered as soon as this game owns the object, whatever its hop count. When the known
    /// owner changes to a third game (not this one, not the game the message came from) and hops are left, it is forwarded
    /// there. When <see cref="OwnerMessageRules.WaitSeconds"/> have passed it goes back to its sender if
    /// <see cref="OwnerMessageRules.ReturnToSender"/> says so, else it is dropped; it is dropped at once when the object is gone.
    /// </summary>
    internal sealed class OwnerMessageQueue<T>
    {
        private sealed class Entry
        {
            public ObjectKey Key;
            public T Message;
            public int Hops;
            public long ImmediateSender;
            public float Added;
        }

        private readonly List<Entry> _entries = new List<Entry>();

        public int Count { get { return _entries.Count; } }

        /// <summary>False when full: the waiting ones stay, the new one is refused (the caller logs it).</summary>
        public bool Add(ObjectKey key, T message, int hops, long immediateSender, float now)
        {
            if (_entries.Count >= OwnerMessageRules.MaxWaiting) return false;
            _entries.Add(new Entry { Key = key, Message = message, Hops = hops, ImmediateSender = immediateSender, Added = now });
            return true;
        }

        /// <summary>
        /// Delivers, forwards or drops waiting messages. <paramref name="forward"/> gets the owner to send to and the new hop
        /// count. The callbacks may add new messages; those are looked at on the next tick.
        /// </summary>
        public void Tick(float now, Func<ObjectKey, bool> exists, Func<ObjectKey, bool> isOwner, Func<ObjectKey, long> ownerOf, long localPeer,
                         Action<ObjectKey, T> deliver, Action<ObjectKey, T, long, int> forward, Action<ObjectKey, T> onDropped)
        {
            if (_entries.Count == 0) return;
            foreach (var e in _entries.ToArray())
            {
                bool there = exists(e.Key);
                bool mine = there && isOwner(e.Key);
                long owner = there ? ownerOf(e.Key) : 0L;
                OwnerMessageAction action = OwnerMessageRules.Decide(there, mine, owner, localPeer, e.ImmediateSender, e.Hops);
                if (action == OwnerMessageAction.Wait && now < e.Added + OwnerMessageRules.WaitSeconds) continue;
                _entries.Remove(e);
                if (action == OwnerMessageAction.Deliver) deliver(e.Key, e.Message);
                else if (action == OwnerMessageAction.Forward) forward(e.Key, e.Message, owner, e.Hops + 1);
                else if (action == OwnerMessageAction.Wait && OwnerMessageRules.ReturnToSender(there, owner, localPeer, e.ImmediateSender, e.Hops))
                    forward(e.Key, e.Message, owner, e.Hops + 1);
                else onDropped(e.Key, e.Message);
            }
        }

        public void Clear() { _entries.Clear(); }
    }
}
