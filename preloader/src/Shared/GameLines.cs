using System;

namespace RuneskaldPreloader.Shared
{
    /// <summary>The game's own log lines about a removed mod's objects and items (shared by the patcher's tap and the guard).</summary>
    internal static class GameLines
    {
        public const string MarkMissing = "Missing prefab hash: ";
        public const string MarkDestroyedNear = "Destroyed invalid prefab ZDO:";
        public const string MarkDestroyedFar = "Destroyed invalid predab ZDO:";
        public const string MarkLostItem = "Failed to find item prefab ";
        public static readonly string[] Marks = { MarkMissing, MarkDestroyedNear, MarkDestroyedFar, MarkLostItem };

        /// <summary>
        /// The part of a game log line that names one problem, used to keep one copy per problem in the patcher's tap
        /// (the game puts a time stamp in front; a deleted object's id differs per object, so near deletions share one key).
        /// Returns null for lines that are none of the four kinds.
        /// </summary>
        public static string Key(string message)
        {
            if (string.IsNullOrEmpty(message)) return null;
            foreach (string mark in Marks)
            {
                int at = message.IndexOf(mark, StringComparison.Ordinal);
                if (at < 0) continue;
                if (mark == MarkDestroyedNear) return mark;
                if (mark == MarkDestroyedFar)
                {
                    int h = message.LastIndexOf("prefab hash:", StringComparison.Ordinal);
                    // the raw line names the hash after "prefab hash:"; an already keyed line is the mark and the hash
                    return h >= 0 ? mark + message.Substring(h + 12).Trim() : mark + message.Substring(at + mark.Length).Trim();
                }
                return mark + message.Substring(at + mark.Length).Trim();
            }
            return null;
        }
    }
}
