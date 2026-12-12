using System;
using System.Collections.Generic;
using System.Globalization;
using Runeskald.Core;
using Runeskald.Pure;

namespace Runeskald.Data
{
    /// <summary>
    /// Per-mod values on one item (an enchant level, a socketed gem, an owner tag), kept in the game's own
    /// <c>ItemDrop.ItemData.m_customData</c> under keys "&lt;mod id&gt;/&lt;key&gt;" so mods never collide. The game itself
    /// copies, saves and sends that field, so the values go with the item through inventories, chests, the ground,
    /// relogs and other players, also players without Runeskald. Runeskald adds no patch for it.
    /// <para>Limits, checked before a write: a key of 64 bytes, a value of 1 KiB, 2 KiB per mod per item (UTF-8).</para>
    /// <para>Use it on items that do not stack: the game merges stacks without looking at these values, so a merged
    /// stack's values are lost. A write on a stackable item works but logs one warning per mod.</para>
    /// <para>The values are written by whoever holds the item (its inventory or chest owner) and can be changed by a
    /// modified client: keep facts that must be trusted on the server.</para>
    /// <example><code>
    /// ModItemData d = ItemValues.For("my.guid", item);
    /// d.Set("enchant", 3);
    /// int level = d.GetInt("enchant", 0);
    /// </code></example>
    /// </summary>
    public static class ItemValues
    {
        /// <summary>The values of one mod (use your mod GUID) on <paramref name="item"/>.</summary>
        public static ModItemData For(string modId, ItemDrop.ItemData item)
        {
            string bad = ItemKeyRules.CheckModId(modId);
            if (bad != null) throw new ArgumentException(bad);
            if (item == null) throw new ArgumentNullException("item");
            return new ModItemData(modId, item);
        }

        /// <summary>True when the item stacks (more than 1 per slot): values on it are lost when stacks merge.</summary>
        public static bool IsStackable(ItemDrop.ItemData item)
        {
            return item != null && item.m_shared != null && item.m_shared.m_maxStackSize > 1;
        }
    }

    /// <summary>One mod's values on one item. Values are strings; numbers are stored with invariant culture.</summary>
    public sealed class ModItemData
    {
        private readonly string _modId;
        private readonly string _prefix;
        private readonly ItemDrop.ItemData _item;

        internal ModItemData(string modId, ItemDrop.ItemData item)
        {
            _modId = modId;
            _prefix = ItemKeyRules.Prefix(modId);
            _item = item;
        }

        /// <summary>The item these values belong to.</summary>
        public ItemDrop.ItemData Item { get { return _item; } }

        public string Get(string key, string fallback = null)
        {
            var s = _item.m_customData;
            string v;
            return s != null && key != null && s.TryGetValue(_prefix + key, out v) ? v : fallback;
        }

        public int GetInt(string key, int fallback)
        {
            int v;
            return int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        public float GetFloat(string key, float fallback)
        {
            float v;
            return float.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        public bool GetBool(string key, bool fallback)
        {
            string v = Get(key);
            return v == null ? fallback : v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Sets a value (null removes it). False, with one warning per mod and reason, when a limit would be passed; the
        /// item is then unchanged.
        /// </summary>
        public bool Set(string key, string value)
        {
            if (_item.m_customData == null) _item.m_customData = new Dictionary<string, string>();
            string refused = ItemKeyRules.CheckWrite(_modId, key, value, _item.m_customData);
            if (refused != null)
            {
                Log.WarnOnce("ItemValues|" + _modId + "|" + refused, "ItemValues: " + _modId + " could not write: " + refused + ".");
                return false;
            }
            if (value == null) { _item.m_customData.Remove(_prefix + key); return true; }
            if (ItemValues.IsStackable(_item))
                Log.WarnOnce("ItemValues|stack|" + _modId, ItemKeyRules.StackWarning(_modId, _item.m_shared.m_name, _item.m_shared.m_maxStackSize));
            _item.m_customData[_prefix + key] = value;
            return true;
        }

        public bool Set(string key, int value) { return Set(key, value.ToString(CultureInfo.InvariantCulture)); }
        public bool Set(string key, float value) { return Set(key, value.ToString("R", CultureInfo.InvariantCulture)); }
        public bool Set(string key, bool value) { return Set(key, value ? "1" : "0"); }

        /// <summary>Removes a value; false when it was not there.</summary>
        public bool Remove(string key)
        {
            return key != null && _item.m_customData != null && _item.m_customData.Remove(_prefix + key);
        }

        /// <summary>This mod's keys on the item.</summary>
        public List<string> Keys { get { return ItemKeyRules.Keys(_modId, _item.m_customData); } }
    }
}
