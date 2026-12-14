using System;
using System.Collections.Generic;

namespace Runeskald.Pure
{
    /// <summary>The order and the room of mod entries in the main menu: the same on every start, whatever order the mods load in.</summary>
    internal static class MenuRules
    {
        internal struct Entry
        {
            internal int Place;    // the game entry it stands behind
            internal int Order;    // the mod's own wish
            internal string Owner; // plugin GUID
            internal string Text;
        }

        internal static int Compare(Entry a, Entry b)
        {
            int c = a.Place.CompareTo(b.Place);
            if (c == 0) c = a.Order.CompareTo(b.Order);
            if (c == 0) c = string.CompareOrdinal(a.Owner, b.Owner);
            return c != 0 ? c : string.CompareOrdinal(a.Text, b.Text);
        }

        /// <summary>The least height an entry keeps; its letters are 34 high.</summary>
        internal const float LeastHeight = 36f;

        /// <summary>
        /// Fits <paramref name="count"/> entries where the game has <paramref name="gameCount"/>: the rows move closer together
        /// first, and what still does not fit raises the list, so the last entry never leaves the screen.
        /// </summary>
        internal static void Fit(int gameCount, int count, float gameHeight, out float height, out float raise)
        {
            height = gameHeight; raise = 0f;
            if (count <= gameCount || gameCount <= 0) return;
            float room = gameCount * gameHeight;
            height = Math.Max(Math.Min(LeastHeight, gameHeight), room / count);
            raise = Math.Max(0f, height * count - room);
        }
    }

    internal enum HintKind { Piece = 0, Item = 1, Condition = 2 }

    /// <summary>Which key hints of mods are shown when several fit the moment.</summary>
    internal static class HintRules
    {
        internal struct Rank
        {
            internal HintKind Kind;
            internal int Priority;
            internal string Owner;
            internal int Sequence;
        }

        /// <summary>The more exact hint first (selected piece, then item, then condition), then the higher priority, then a fixed order.</summary>
        internal static int Compare(Rank a, Rank b)
        {
            int c = a.Kind.CompareTo(b.Kind);
            if (c == 0) c = b.Priority.CompareTo(a.Priority);
            if (c == 0) c = string.CompareOrdinal(a.Owner, b.Owner);
            return c != 0 ? c : a.Sequence.CompareTo(b.Sequence);
        }

        /// <summary>
        /// Writes into <paramref name="show"/> which of the sorted hints are visible: every fitting one that adds to the game's
        /// hints, and of those that replace them only the first. True when the game's own hints are replaced.
        /// </summary>
        internal static bool Choose(IList<bool> fits, IList<bool> replaces, IList<bool> show)
        {
            bool replaced = false;
            for (int i = 0; i < fits.Count; i++)
            {
                show[i] = fits[i] && !(replaces[i] && replaced);
                if (show[i] && replaces[i]) replaced = true;
            }
            return replaced;
        }
    }
}
