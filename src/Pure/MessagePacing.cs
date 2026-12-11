using System.Collections.Generic;

namespace Runeskald.Pure
{
    internal enum MessageSlot { Center, TopLeft }

    /// <summary>
    /// When GameMessages may hand a message to the game. Valheim has one center text line: a later center
    /// message replaces the shown one at once, and the game starts its fade-out the moment a message is shown. A message
    /// shown while the loading screen covers the HUD (first spawn, respawn, teleport, sleep) has faded before the screen
    /// clears. So messages wait while the screen is covered, and center messages are shown one after another, each for
    /// the game's own fade time, instead of replacing each other.
    /// </summary>
    internal sealed class MessagePacer<T>
    {
        /// <summary>The game's center message fade-out time (MessageHud.ShowMessage fades alpha to 0 over 4 s).</summary>
        public const float CenterSeconds = 4f;

        /// <summary>
        /// Most messages kept waiting. Center messages leave one per 4 s, so 16 is about a minute of messages; when a mod
        /// sends more while the screen is covered, the oldest are dropped instead of showing stale news for minutes.
        /// </summary>
        public const int MaxWaiting = 16;

        private struct Entry { public MessageSlot Slot; public T Item; }

        private readonly List<Entry> _waiting = new List<Entry>();
        private float _nextCenterAt = float.NegativeInfinity;

        public int WaitingCount { get { return _waiting.Count; } }

        /// <summary>Adds a message. Returns false when the oldest waiting message had to be dropped to make room.</summary>
        public bool Add(MessageSlot slot, T item)
        {
            bool kept = true;
            if (_waiting.Count >= MaxWaiting) { _waiting.RemoveAt(0); kept = false; }
            _waiting.Add(new Entry { Slot = slot, Item = item });
            return kept;
        }

        /// <summary>
        /// The messages to show now, in the order they were added. Nothing while the screen is covered. Top-left
        /// messages go at once (the game queues those itself); a center message goes only when the one before it has had
        /// its <see cref="CenterSeconds"/>, and it holds back the messages added after it so the order is kept.
        /// </summary>
        public List<KeyValuePair<MessageSlot, T>> Due(float now, bool screenClear)
        {
            var due = new List<KeyValuePair<MessageSlot, T>>();
            if (!screenClear) return due;
            while (_waiting.Count > 0)
            {
                Entry e = _waiting[0];
                if (e.Slot == MessageSlot.Center)
                {
                    if (now < _nextCenterAt) break;
                    _nextCenterAt = now + CenterSeconds;
                }
                _waiting.RemoveAt(0);
                due.Add(new KeyValuePair<MessageSlot, T>(e.Slot, e.Item));
            }
            return due;
        }

        /// <summary>A session ended: its waiting messages are dropped and the next center message may show at once.</summary>
        public void Clear()
        {
            _waiting.Clear();
            _nextCenterAt = float.NegativeInfinity;
        }
    }
}
