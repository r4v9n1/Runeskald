using System;
using System.Collections.Generic;
using System.Text;

namespace Runeskald.Pure
{
    /// <summary>
    /// The rules of ItemValues, free of the game so they are tested offline: keys "&lt;mod id&gt;/&lt;key&gt;" in the item's
    /// m_customData, and the size limits checked before a write.
    /// </summary>
    internal static class ItemKeyRules
    {
        /// <summary>Longest key, in UTF-8 bytes, without the mod prefix.</summary>
        internal const int MaxKeyBytes = 64;
        /// <summary>Longest value, in UTF-8 bytes.</summary>
        internal const int MaxValueBytes = 1024;
        /// <summary>Most bytes one mod may keep on one item: its keys (without prefix) and values together, UTF-8.</summary>
        internal const int MaxBytesPerMod = 2048;

        /// <summary>Null when the mod id can prefix keys, else the reason.</summary>
        internal static string CheckModId(string modId)
        {
            if (string.IsNullOrEmpty(modId)) return "the mod id is empty";
            if (modId.IndexOf('/') >= 0) return "the mod id '" + modId + "' contains '/'";
            return null;
        }

        internal static string Prefix(string modId) { return modId + "/"; }

        /// <summary>
        /// Null when <paramref name="key"/> = <paramref name="value"/> may be written for this mod on a dictionary that holds
        /// <paramref name="current"/> (the item's whole m_customData, may be null); else the reason. A null value is a removal
        /// and always allowed.
        /// </summary>
        internal static string CheckWrite(string modId, string key, string value, IDictionary<string, string> current)
        {
            string bad = CheckModId(modId);
            if (bad != null) return bad;
            if (string.IsNullOrEmpty(key)) return "the key is empty";
            int keyBytes = Encoding.UTF8.GetByteCount(key);
            if (keyBytes > MaxKeyBytes) return "the key '" + Short(key) + "' is " + keyBytes + " bytes, more than " + MaxKeyBytes;
            if (value == null) return null;
            int valueBytes = Encoding.UTF8.GetByteCount(value);
            if (valueBytes > MaxValueBytes) return "the value of '" + key + "' is " + valueBytes + " bytes, more than " + MaxValueBytes;
            int total = ModBytes(modId, current, key) + keyBytes + valueBytes;
            if (total > MaxBytesPerMod) return "the mod's values on this item would be " + total + " bytes, more than " + MaxBytesPerMod;
            return null;
        }

        /// <summary>The bytes this mod keeps on the item now, leaving out <paramref name="except"/> (the key being replaced).</summary>
        internal static int ModBytes(string modId, IDictionary<string, string> current, string except)
        {
            if (current == null) return 0;
            string prefix = Prefix(modId);
            int sum = 0;
            foreach (var kv in current)
            {
                if (kv.Key == null || !kv.Key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string k = kv.Key.Substring(prefix.Length);
                if (except != null && string.Equals(k, except, StringComparison.Ordinal)) continue;
                sum += Encoding.UTF8.GetByteCount(k) + (kv.Value == null ? 0 : Encoding.UTF8.GetByteCount(kv.Value));
            }
            return sum;
        }

        /// <summary>This mod's keys (without prefix), in the dictionary's order.</summary>
        internal static List<string> Keys(string modId, IDictionary<string, string> current)
        {
            var list = new List<string>();
            if (current == null) return list;
            string prefix = Prefix(modId);
            foreach (var k in current.Keys)
                if (k != null && k.StartsWith(prefix, StringComparison.Ordinal)) list.Add(k.Substring(prefix.Length));
            return list;
        }

        /// <summary>The once-per-mod warning for a value written on a stackable item.</summary>
        internal static string StackWarning(string modId, string itemName, int maxStack)
        {
            return "ItemValues: " + modId + " wrote a value on '" + itemName + "', which stacks up to " + maxStack
                + "; the game merges stacks without looking at item values, so the values of a merged stack are lost. Use ItemValues on items that do not stack.";
        }

        private static string Short(string s) { return s.Length <= 40 ? s : s.Substring(0, 40) + "..."; }
    }
}
