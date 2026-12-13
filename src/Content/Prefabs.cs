using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Runeskald.Core;
using Runeskald.Pure;
using UnityEngine;

namespace Runeskald.Content
{
    /// <summary>
    /// Finding, cloning and registering prefabs. Clones live under an inactive root, so their components do not wake up
    /// (no ZNetView or Awake errors) until the game spawns them. Lookups use the game's own tables first.
    /// </summary>
    public static class Prefabs
    {
        private static GameObject _root;
        private static readonly Dictionary<string, GameObject> Registered = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> Owners = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly LookupIndex<GameObject> Loaded = new LookupIndex<GameObject>(ListLoadedRoots, go => go != null);
        internal static FieldInfo NamedPrefabsField;

        /// <summary>Inactive, never-destroyed parent of every clone.</summary>
        public static Transform Root
        {
            get
            {
                if (_root == null)
                {
                    _root = new GameObject("Runeskald.Prefabs");
                    _root.SetActive(false);
                    UnityEngine.Object.DontDestroyOnLoad(_root);
                }
                return _root.transform;
            }
        }

        /// <summary>Every prefab registered through Runeskald, by name.</summary>
        public static IEnumerable<GameObject> All { get { return Registered.Values; } }

        /// <summary>Finds a prefab by name: Runeskald's own, then the game's scene table, item table, build piece tables, then loaded assets.</summary>
        public static GameObject Find(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            GameObject go;
            if (Registered.TryGetValue(name, out go) && go != null) return go;
            if (ZNetScene.instance != null && (go = ZNetScene.instance.GetPrefab(name)) != null) return go;
            if (ObjectDB.instance != null && (go = ObjectDB.instance.GetItemPrefab(name)) != null) return go;
            if (ObjectDB.instance != null)
            {
                foreach (var item in ObjectDB.instance.m_items)
                {
                    var drop = item != null ? item.GetComponent<ItemDrop>() : null;
                    var table = drop != null ? drop.m_itemData.m_shared.m_buildPieces : null;
                    if (table == null) continue;
                    foreach (var p in table.m_pieces) if (p != null && p.name == name) return p;
                }
            }
            // Loaded assets last. A name that is not there is listed again only after new assets may have loaded
            // (a world table built, a bundle or asset loaded through Runeskald, or Refresh), not on every miss.
            return Loaded.TryGet(name, out go) ? go : null;
        }

        /// <summary>Like <see cref="Find"/> but returns the component, or null.</summary>
        public static T Find<T>(string name) where T : Component
        {
            var go = Find(name);
            return go != null ? go.GetComponent<T>() : null;
        }

        private static IEnumerable<KeyValuePair<string, GameObject>> ListLoadedRoots()
        {
            foreach (var go in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                // Root prefabs only: not part of a loaded scene and without a parent.
                if (go == null || go.transform.parent != null || go.scene.IsValid()) continue;
                yield return new KeyValuePair<string, GameObject>(go.name, go);
            }
        }

        /// <summary>
        /// Call after loading assets without Runeskald (your own AssetBundle.LoadAsset): the next <see cref="Find"/> of a
        /// name not found before looks through the loaded assets again. Runeskald's own loaders do this already.
        /// </summary>
        public static void Refresh() { ForgetLoadedIndex(); }

        /// <summary>Copies a prefab under a new, unique name. The copy is inactive-parented and not yet registered.</summary>
        public static GameObject Clone(GameObject source, string newName)
        {
            if (source == null) throw new ArgumentNullException("source");
            if (string.IsNullOrEmpty(newName)) throw new ArgumentException("newName is empty");
            var copy = UnityEngine.Object.Instantiate(source, Root, false);
            copy.name = newName;
            return copy;
        }

        /// <summary>Clones the prefab named <paramref name="sourceName"/>; returns null and logs when it does not exist.</summary>
        public static GameObject Clone(string sourceName, string newName)
        {
            var src = Find(sourceName);
            if (src == null)
            {
                Log.Error("Cannot clone '" + sourceName + "' as '" + newName + "': no prefab has that name.");
                return null;
            }
            return Clone(src, newName);
        }

        /// <summary>
        /// Registers a prefab so the game can spawn and save it (ZNetScene). Idempotent for the same object; a different object
        /// with a name that is already taken (by the game or another mod) is refused, and both owners are named in the log.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool Register(GameObject prefab)
        {
            return Register(prefab, Assembly.GetCallingAssembly(), ContentKind.Prefab);
        }

        // Registers for the mod owner (Items.Add and Pieces.Add pass their own caller, so the log and the content
        // fingerprint name the mod, not Runeskald). Recorded as kind; a plain prefab only when it is networked.
        internal static bool Register(GameObject prefab, Assembly owner, ContentKind kind)
        {
            if (prefab == null) throw new ArgumentNullException("prefab");
            string ownerName = ContentModule.Owner(owner);
            GameObject existing;
            if (Registered.TryGetValue(prefab.name, out existing))
            {
                if (existing == prefab) return true;
                Log.Error("Prefab name '" + prefab.name + "' from " + ownerName + " is already registered by " + Owners[prefab.name] + "; refused.");
                return false;
            }
            if (ZNetScene.instance != null)
            {
                var vanilla = ZNetScene.instance.GetPrefab(prefab.name);
                if (vanilla != null && vanilla != prefab)
                {
                    Log.Error("Prefab name '" + prefab.name + "' from " + ownerName + " is already used by the game or another mod; refused.");
                    return false;
                }
            }
            Assets.GameAssets.FillRegistered(prefab, owner);
            Registered[prefab.name] = prefab;
            Owners[prefab.name] = ownerName;
            if (kind != ContentKind.Prefab || prefab.GetComponent<ZNetView>() != null) ContentRegistry.Record(owner, kind, prefab.name);
            if (ZNetScene.instance != null) AddToScene(ZNetScene.instance, prefab);
            return true;
        }

        /// <summary>Before ZNetScene.Awake: only the prefab list, checked for name clashes (a clash would make Awake throw).</summary>
        internal static void InjectBeforeAwake(ZNetScene scene)
        {
            var names = new HashSet<int>();
            foreach (var p in scene.m_prefabs) if (p != null) names.Add(p.name.GetStableHashCode());
            foreach (var prefab in Registered.Values)
            {
                if (prefab == null || prefab.GetComponent<ZNetView>() == null || scene.m_prefabs.Contains(prefab)) continue;
                if (!names.Add(prefab.name.GetStableHashCode()))
                {
                    Log.Error("Prefab '" + prefab.name + "' (" + Owners[prefab.name] + ") has the same name as an existing prefab; not added.");
                    continue;
                }
                scene.m_prefabs.Add(prefab);
            }
        }

        private static void AddToScene(ZNetScene scene, GameObject prefab)
        {
            if (prefab == null || prefab.GetComponent<ZNetView>() == null) return; // only networked objects belong in ZNetScene
            if (scene.m_prefabs.Contains(prefab)) return;
            if (NamedPrefabsField == null) return;
            var named = NamedPrefabsField.GetValue(scene) as Dictionary<int, GameObject>;
            if (named == null) return;
            int hash = prefab.name.GetStableHashCode();
            GameObject other;
            if (named.TryGetValue(hash, out other) && other != prefab)
            {
                Log.Error("Prefab '" + prefab.name + "' collides with '" + (other != null ? other.name : "?") + "' in the game's prefab table; not added.");
                return;
            }
            scene.m_prefabs.Add(prefab);
            named[hash] = prefab;
        }

        internal static void ForgetLoadedIndex() { Loaded.Invalidate(); Assets.GameAssets.ForgetLoadedIndex(); UI.GameUI.ForgetSprites(); }
    }
}
