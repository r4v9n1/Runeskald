using System;
using System.Collections.Generic;
using System.Reflection;
using Runeskald.Core;
using UnityEngine;

namespace Runeskald.Map
{
    /// <summary>
    /// Map pins with your own icon. The game only knows its fixed pin types (a new type number turns into a plain
    /// marker), so a Runeskald pin uses a game type for the map's filter buttons and shows your sprite.
    /// The game clears pins when it loads the player's map, so add pins in <see cref="MapReady"/> or after it.
    /// </summary>
    public static class MapPins
    {
        private static FieldInfo _hasGenerated;
        private static bool _active;
        private static bool _loaded; // set in the LoadMapData postfix, before the game sets m_hasGenerated
        private static readonly List<KeyValuePair<Minimap.PinData, Sprite>> Owned = new List<KeyValuePair<Minimap.PinData, Sprite>>();

        /// <summary>The map of this session is loaded: add your pins now. Fires once per session (not on a dedicated server).</summary>
        public static event Action MapReady;

        internal static void Init()
        {
            var members = new List<MemberInfoCheck> { MemberInfoCheck.Field(typeof(Minimap), "m_hasGenerated", out _hasGenerated) };
            var specs = new List<PatchSpec>
            {
                PatchSpec.Of(typeof(Minimap), "LoadMapData", null, PatchKind.Postfix, typeof(MapPins), nameof(LoadMapDataPostfix)),
                PatchSpec.Of(typeof(Minimap), "OnDestroy", null, PatchKind.Postfix, typeof(MapPins), nameof(MinimapDestroyPostfix)),
            };
            _active = Patches.Apply("Map", specs, members);
        }

        /// <summary>True when the map is loaded and pins can be added.</summary>
        public static bool IsReady
        {
            get
            {
                var m = Minimap.instance;
                if (!_active || m == null) return false;
                if (_loaded) return true;
                try { return (bool)_hasGenerated.GetValue(m); } catch (Exception) { return false; }
            }
        }

        /// <summary>
        /// Adds a pin. <paramref name="icon"/> replaces the type's icon (null keeps it). <paramref name="save"/> keeps the pin in
        /// the player's map save; a saved pin comes back next session as the plain game type, so for custom icons prefer
        /// unsaved pins that your mod adds again in <see cref="MapReady"/>. Returns null when the map is not ready.
        /// </summary>
        public static Minimap.PinData Add(Vector3 position, string name, Sprite icon = null, Minimap.PinType type = Minimap.PinType.Icon3, bool save = false)
        {
            if (!IsReady) { Log.WarnOnce("pin-early", "A map pin was added before the map loaded; add pins in MapPins.MapReady."); return null; }
            var pin = Minimap.instance.AddPin(position, type, name ?? "", save, false);
            if (pin != null && icon != null)
            {
                pin.m_icon = icon;
                Owned.Add(new KeyValuePair<Minimap.PinData, Sprite>(pin, icon));
            }
            return pin;
        }

        /// <summary>Removes a pin added with <see cref="Add"/> (or any pin).</summary>
        public static void Remove(Minimap.PinData pin)
        {
            if (pin == null) return;
            for (int i = Owned.Count - 1; i >= 0; i--) if (Owned[i].Key == pin) Owned.RemoveAt(i);
            if (Minimap.instance != null) Minimap.instance.RemovePin(pin);
        }

        private static void LoadMapDataPostfix()
        {
            Owned.Clear(); // loading cleared every pin
            _loaded = true; // the game sets m_hasGenerated only after LoadMapData returns; pins added in MapReady are valid
            SafeEvents.Invoke(MapReady, "MapPins.MapReady");
        }

        private static void MinimapDestroyPostfix() { Owned.Clear(); _loaded = false; }
    }
}
