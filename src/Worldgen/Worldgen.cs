using System;
using System.Collections.Generic;
using Runeskald.Core;
using UnityEngine;

namespace Runeskald.Worldgen
{
    /// <summary>
    /// Creature spawns. Add the game's own <see cref="SpawnSystem.SpawnData"/> entries (every field the game has) and
    /// edit the game's spawns. The creature prefab must be in the world's prefab table (Prefabs.Register).
    /// Spawning runs where the game runs it (the zone owner), so this works the same in single player, host and server.
    /// </summary>
    public static class Spawns
    {
        private static readonly List<SpawnSystem.SpawnData> Added = new List<SpawnSystem.SpawnData>();
        private static readonly List<Action<SpawnSystem.SpawnData>> Edits = new List<Action<SpawnSystem.SpawnData>>();
        private static readonly HashSet<SpawnSystemList> Edited = new HashSet<SpawnSystemList>();
        private static SpawnSystemList _ours;

        internal static void Init()
        {
            var specs = new List<PatchSpec>
            {
                PatchSpec.Of(typeof(SpawnSystem), "Awake", null, PatchKind.Prefix, typeof(Spawns), nameof(SpawnSystemAwakePrefix)),
            };
            Patches.Apply("Spawns", specs);
        }

        /// <summary>
        /// Adds a spawn entry. Safe to call before the world loads. An entry without a prefab is refused (returns false):
        /// the game reads the prefab's name for every entry in its spawn loop, so one empty entry would break spawning.
        /// </summary>
        public static bool Add(SpawnSystem.SpawnData spawn)
        {
            if (spawn == null) throw new ArgumentNullException("spawn");
            if (spawn.m_prefab == null)
            {
                Log.Error("Spawn '" + spawn.m_name + "' has no prefab; not added (the game cannot run an entry without one).");
                return false;
            }
            if (!Added.Contains(spawn)) Added.Add(spawn);
            if (_ours != null && !_ours.m_spawners.Contains(spawn)) _ours.m_spawners.Add(spawn);
            return true;
        }

        /// <summary>Runs <paramref name="edit"/> once on every game spawn entry (for example to change a creature's biome or group size).</summary>
        public static void Edit(Action<SpawnSystem.SpawnData> edit)
        {
            if (edit == null) throw new ArgumentNullException("edit");
            Edits.Add(edit);
            foreach (var list in Edited) if (list != null) ApplyEdit(list, edit);
        }

        private static void ApplyEdit(SpawnSystemList list, Action<SpawnSystem.SpawnData> edit)
        {
            if (list.m_spawners == null) return;
            foreach (var s in list.m_spawners)
            {
                try { edit(s); }
                catch (Exception e) { Log.Error("A spawn edit failed on '" + (s != null ? s.m_name : "?") + "': " + e.Message); }
            }
        }

        private static void SpawnSystemAwakePrefix(SpawnSystem __instance)
        {
            if (__instance == null || __instance.m_spawnLists == null) return;
            try
            {
                foreach (var list in __instance.m_spawnLists)
                {
                    if (list == null || list == _ours || Edited.Contains(list)) continue;
                    Edited.Add(list); // shared prefab lists: each one is edited once
                    foreach (var e in Edits) ApplyEdit(list, e);
                }
                // Attached even while empty: every spawn system keeps this list object, so an entry added later (after
                // zones loaded) is used by the systems already awake, not only by those of zones loaded afterwards.
                if (_ours == null)
                {
                    var go = new GameObject("Runeskald Spawns");
                    go.SetActive(false);
                    UnityEngine.Object.DontDestroyOnLoad(go);
                    _ours = go.AddComponent<SpawnSystemList>();
                    _ours.m_spawners = new List<SpawnSystem.SpawnData>(Added);
                }
                _ours.m_spawners.RemoveAll(sp => sp == null || sp.m_prefab == null); // a prefab destroyed after Add
                if (!__instance.m_spawnLists.Contains(_ours)) __instance.m_spawnLists.Add(_ours);
            }
            catch (Exception e) { Log.Error("Adding spawns failed: " + e); }
        }
    }

    /// <summary>
    /// Vegetation (trees, rocks, ore, plants placed when a zone is first generated). Add the game's own
    /// <see cref="ZoneSystem.ZoneVegetation"/> entries and edit the game's. Only zones generated after the change get it.
    /// </summary>
    public static class Vegetation
    {
        private static readonly List<ZoneSystem.ZoneVegetation> Added = new List<ZoneSystem.ZoneVegetation>();
        private static readonly List<Action<ZoneSystem.ZoneVegetation>> Edits = new List<Action<ZoneSystem.ZoneVegetation>>();

        internal static void Init()
        {
            var specs = new List<PatchSpec>
            {
                PatchSpec.Of(typeof(ZoneSystem), "SetupLocations", null, PatchKind.Postfix, typeof(Vegetation), nameof(SetupLocationsPostfix)),
            };
            Patches.Apply("Vegetation", specs);
        }

        /// <summary>
        /// Adds a vegetation entry. An entry without a prefab is refused (returns false): the game reads the prefab's name
        /// for every entry when it places a zone's vegetation.
        /// </summary>
        public static bool Add(ZoneSystem.ZoneVegetation vegetation)
        {
            if (vegetation == null) throw new ArgumentNullException("vegetation");
            if (vegetation.m_prefab == null)
            {
                Log.Error("Vegetation '" + vegetation.m_name + "' has no prefab; not added (the game cannot place an entry without one).");
                return false;
            }
            if (!Added.Contains(vegetation)) Added.Add(vegetation);
            var zs = ZoneSystem.instance;
            if (zs != null && zs.m_vegetation != null && !zs.m_vegetation.Contains(vegetation)) zs.m_vegetation.Add(vegetation);
            return true;
        }

        public static void Edit(Action<ZoneSystem.ZoneVegetation> edit)
        {
            if (edit == null) throw new ArgumentNullException("edit");
            Edits.Add(edit);
            var zs = ZoneSystem.instance;
            if (zs != null) Apply(zs, edit);
        }

        private static void Apply(ZoneSystem zs, Action<ZoneSystem.ZoneVegetation> edit)
        {
            if (zs.m_vegetation == null) return;
            foreach (var v in zs.m_vegetation)
            {
                if (Added.Contains(v)) continue;
                try { edit(v); }
                catch (Exception e) { Log.Error("A vegetation edit failed on '" + (v != null ? v.m_name : "?") + "': " + e.Message); }
            }
        }

        private static void SetupLocationsPostfix(ZoneSystem __instance)
        {
            try { Assets.GameAssets.WorldReady(true); } // the world's tables and locations are there: what is missing now is reported
            catch (Exception e) { Log.Error("Filling game assets failed: " + e); }
            try
            {
                foreach (var e in Edits) Apply(__instance, e);
                foreach (var v in Added) if (v.m_prefab != null && !__instance.m_vegetation.Contains(v)) __instance.m_vegetation.Add(v);
            }
            catch (Exception e) { Log.Error("Adding vegetation failed: " + e); }
        }
    }
}
