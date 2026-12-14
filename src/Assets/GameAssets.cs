using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Runeskald.Content;
using Runeskald.Core;
using Runeskald.Pure;
using SoftReferenceableAssets;
using UnityEngine;

namespace Runeskald.Assets
{
    /// <summary>
    /// The game's own meshes, materials, icons, sounds and prefabs by name, in code and inside your Unity bundle.
    /// In Unity, name an asset or a child object <c>rs~Name</c> (a stand-in) and use it where the game's asset should be;
    /// Runeskald puts the game's own there when you add the prefab (<c>Items.Add</c>, <c>Pieces.Add</c>, <c>Prefabs.Register</c>) or call
    /// <see cref="FillBundle"/> or <see cref="Fill(GameObject)"/>. <c>rs~SwordIron~attach</c> means the child "attach" of the prefab
    /// SwordIron, and <c>rs~SwordIron#1</c> its second material or icon. Only a field that holds a stand-in is changed.
    /// The console command <c>runeskald assets SwordIron</c> lists what a prefab has, with the stand-in names.
    /// </summary>
    /// <example>
    /// <code>
    /// GameAssets.IncludeAll();                                     // in Awake, only when you need assets the game has not loaded
    /// var bundle = ModAssets.LoadBundle("mymod");
    /// GameAssets.FillBundle(bundle);                               // every stand-in in the bundle
    /// Mesh blade = GameAssets.Find&lt;Mesh&gt;("SwordIron/attach");     // or from code, without a stand-in
    /// </code>
    /// </example>
    public static class GameAssets
    {
        // ---------------- finding ----------------

        private sealed class LoadedNames
        {
            internal LookupIndex<UnityEngine.Object> Index;
            internal Dictionary<string, int> Count = new Dictionary<string, int>(StringComparer.Ordinal);
        }

        private static readonly Dictionary<Type, LoadedNames> Loaded = new Dictionary<Type, LoadedNames>();
        private static readonly HashSet<int> FromGame = new HashSet<int>(); // what was found for a mod: never searched for stand-ins

        /// <summary>
        /// Finds an asset of the game by type and address, or returns null and logs one line with the closest name.
        /// The address is an asset's name ("Wood_mat"), a prefab with a child ("SwordIron/attach"; a child's own name is enough),
        /// either of them with <c>#n</c> for the n-th material or icon from 0, or a full path in the game's bundles ("Assets/...").
        /// Loaded assets are used first; only what is not loaded is loaded from the game's bundles, and then stays loaded until
        /// the game is closed.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static T Find<T>(string address) where T : UnityEngine.Object
        {
            return FindFor(typeof(T), address, Assembly.GetCallingAssembly()) as T;
        }

        /// <summary>Like <see cref="Find{T}"/>, but logs nothing when the asset is not there.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool TryFind<T>(string address, out T asset) where T : UnityEngine.Object
        {
            AssetAddress a;
            asset = StandInRules.TryRead(address, out a) ? Get(typeof(T), a, Assembly.GetCallingAssembly()) as T : null;
            return asset != null;
        }

        private static UnityEngine.Object FindFor(Type type, string address, Assembly mod)
        {
            AssetAddress a;
            if (!StandInRules.TryRead(address, out a)) { Log.Error("GameAssets.Find: '" + address + "' is not an asset address."); return null; }
            var found = Get(type, a, mod);
            if (found == null) Log.WarnOnce("gameasset:" + type.Name + ":" + a, ContentModule.Owner(mod) + ": " + StandInRules.Missing(null, Kind(type), a, Nearest(type, a), _allBy != null));
            return found;
        }

        private static UnityEngine.Object Get(Type type, AssetAddress a, Assembly mod)
        {
            bool prefabKind = type == typeof(GameObject) || typeof(Component).IsAssignableFrom(type);
            if (a.IsPath)
            {
                var direct = FromBundles(type, a.Root, mod);
                if (direct != null) return direct;
                var holder = FromBundles(typeof(GameObject), a.Root, mod) as GameObject;
                return holder != null ? TakeFrom(type, holder, a.Slot) : null;
            }
            if (type == typeof(Shader))
            {
                string name = a.ToString(); // a shader's own name holds "/" ("Custom/Creature")
                return LoadedByName(type, name) ?? Shader.Find(name) ?? ShaderFromBundles(name, mod);
            }
            if (!prefabKind && !a.InPrefab)
            {
                var asset = LoadedByName(type, a.Root) ?? FromBundles(type, a.Root, mod);
                if (asset != null) return asset;
            }
            var go = Prefabs.Find(a.Root) ?? FromBundles(typeof(GameObject), a.Root, mod) as GameObject;
            if (go == null) return null;
            if (a.Child.Length == 0) return TakeFrom(type, go, a.Slot);
            var child = ChildOf(go.transform, a.Child);
            return child != null ? Take(type, child.gameObject, a.Slot, false) : null;
        }

        // The exact path first; a single name is also found deeper down (the first one, in the order of the hierarchy).
        private static Transform ChildOf(Transform root, string path)
        {
            var t = root.Find(path);
            if (t != null || path.IndexOf('/') >= 0) return t;
            foreach (var d in root.GetComponentsInChildren<Transform>(true)) if (d != root && d.name == path) return d;
            return null;
        }

        // The prefab's own first, then the first one in its children. Materials are counted over the whole prefab, models before
        // particles: an item's own object often holds only its glow, and its model is a child.
        private static UnityEngine.Object TakeFrom(Type type, GameObject go, int slot)
        {
            if (type == typeof(Material) || typeof(Texture).IsAssignableFrom(type)) return Take(type, go, slot, true);
            return Take(type, go, slot, false) ?? Take(type, go, slot, true);
        }

        // The asset of one kind that a prefab (or a child of it) uses.
        private static UnityEngine.Object Take(Type type, GameObject go, int slot, bool children)
        {
            if (type == typeof(GameObject)) return go;
            int n = slot < 0 ? 0 : slot;
            if (typeof(Component).IsAssignableFrom(type)) return go.GetComponent(type);
            if (type == typeof(Sprite))
            {
                var drop = go.GetComponent<ItemDrop>();
                var icons = drop != null && drop.m_itemData != null && drop.m_itemData.m_shared != null ? drop.m_itemData.m_shared.m_icons : null;
                if (icons != null && n < icons.Length) return icons[n];
                var piece = go.GetComponent<Piece>();
                return piece != null && n == 0 && piece.m_icon != null ? piece.m_icon : null;
            }
            if (type == typeof(Mesh))
            {
                foreach (var f in Parts<MeshFilter>(go, children)) if (f.sharedMesh != null && n-- == 0) return f.sharedMesh;
                foreach (var s in Parts<SkinnedMeshRenderer>(go, children)) if (s.sharedMesh != null && n-- == 0) return s.sharedMesh;
                foreach (var c in Parts<MeshCollider>(go, children)) if (c.sharedMesh != null && n-- == 0) return c.sharedMesh;
                return null;
            }
            if (type == typeof(Material))
            {
                foreach (var m in Materials(go, children)) if (n-- == 0) return m;
                return null;
            }
            if (typeof(Texture).IsAssignableFrom(type))
            {
                foreach (var m in Materials(go, children))
                    if (n-- == 0) { var t = m.HasProperty("_MainTex") ? m.GetTexture("_MainTex") : null; return type.IsInstanceOfType(t) ? t : null; }
                return null;
            }
            if (type == typeof(AudioClip))
            {
                foreach (var z in Parts<ZSFX>(go, children))
                    if (z.m_audioClips != null) foreach (var clip in z.m_audioClips) if (clip != null && n-- == 0) return clip;
                foreach (var s in Parts<AudioSource>(go, children)) if (s.clip != null && n-- == 0) return s.clip;
                return null;
            }
            if (type == typeof(RuntimeAnimatorController))
                foreach (var an in Parts<Animator>(go, children)) if (an.runtimeAnimatorController != null && n-- == 0) return an.runtimeAnimatorController;
            return null;
        }

        private static T[] Parts<T>(GameObject go, bool children) where T : Component
        {
            return children ? go.GetComponentsInChildren<T>(true) : go.GetComponents<T>();
        }

        // Models first, particles after them: "#0" of a torch is its wood, not its smoke.
        private static IEnumerable<Material> Materials(GameObject go, bool children)
        {
            var all = Parts<Renderer>(go, children);
            for (int pass = 0; pass < 2; pass++)
                foreach (var r in all)
                    if (r is ParticleSystemRenderer == (pass == 1))
                        foreach (var m in r.sharedMaterials) if (m != null) yield return m;
        }

        private static UnityEngine.Object LoadedByName(Type type, string name)
        {
            LoadedNames l;
            if (!Loaded.TryGetValue(type, out l))
            {
                l = new LoadedNames();
                var mine = l;
                l.Index = new LookupIndex<UnityEngine.Object>(() => ListLoaded(type, mine), o => o != null);
                Loaded[type] = l;
            }
            UnityEngine.Object found;
            if (!l.Index.TryGet(name, out found)) return null;
            int count;
            if (l.Count.TryGetValue(name, out count)) NoteOnce("repeated:" + type.Name + ":" + name, StandInRules.Repeated(Kind(type), name, count));
            return found;
        }

        // Assets from files before objects made while the game runs (Unity gives those negative ids), stand-ins left out.
        private static IEnumerable<KeyValuePair<string, UnityEngine.Object>> ListLoaded(Type type, LoadedNames l)
        {
            var count = new Dictionary<string, int>(StringComparer.Ordinal);
            var made = new List<KeyValuePair<string, UnityEngine.Object>>();
            var files = new List<KeyValuePair<string, UnityEngine.Object>>();
            foreach (var o in Resources.FindObjectsOfTypeAll(type))
            {
                if (o == null) continue;
                string name = o.name;
                if (string.IsNullOrEmpty(name) || StandInRules.IsStandIn(name)) continue;
                var kv = new KeyValuePair<string, UnityEngine.Object>(name, o);
                if (o.GetInstanceID() < 0) { made.Add(kv); continue; }
                files.Add(kv);
                int c;
                count.TryGetValue(name, out c);
                count[name] = c + 1;
            }
            l.Count.Clear();
            foreach (var kv in count) if (kv.Value > 1) l.Count[kv.Key] = kv.Value;
            files.AddRange(made);
            return files;
        }

        internal static void ForgetLoadedIndex() { foreach (var l in Loaded.Values) l.Index.Invalidate(); }

        // ---------------- the game's bundles ----------------

        private static string _allBy; // the mod that asked for all assets first
        private static readonly FieldInfo AllField = typeof(Runtime).GetField("s_allAssetsLoadable", BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly FieldInfo LoaderField = typeof(Runtime).GetField("s_assetLoader", BindingFlags.NonPublic | BindingFlags.Static);

        private sealed class Hold
        {
            internal string Path;
            internal SoftReference<UnityEngine.Object> Reference;
            internal readonly HashSet<string> Mods = new HashSet<string>(StringComparer.Ordinal);
        }

        private static readonly Dictionary<string, Hold> Holds = new Dictionary<string, Hold>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Lets this game load every asset it ships (meshes, materials, textures, sounds, shaders), not only those its own
        /// prefabs have loaded. Call it in your plugin's Awake: the game reads the list once, when it starts. Nothing is loaded
        /// until it is asked for. Returns false, with a log line, when it is too late. Without any mod asking, nothing changes.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool IncludeAll()
        {
            string mod = ContentModule.Owner(Assembly.GetCallingAssembly());
            if (_allBy != null) return true;
            if (AllField != null && (bool)AllField.GetValue(null)) { _allBy = "another mod, not through Runeskald"; return true; }
            if (LoaderField != null && LoaderField.GetValue(null) != null)
            {
                Log.Error(mod + " called GameAssets.IncludeAll too late: the game has already read its asset list. Call it in the plugin's Awake.");
                return false;
            }
            Runtime.MakeAllAssetsLoadable();
            _allBy = mod;
            Log.Info("All of the game's assets can be loaded by name (asked for by " + mod + ").");
            return true;
        }

        // The main asset of a file is what the game's loader gives; a mesh in an fbx or the sprite of a png is taken from the
        // same bundle by type while the loader holds it.
        internal static UnityEngine.Object FromBundles(Type type, string nameOrPath, Assembly mod)
        {
            var paths = ModAssets.VanillaCandidates(nameOrPath);
            if (!nameOrPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)) paths = StandInRules.Fitting(Kind(type), paths);
            foreach (string path in paths)
            {
                Hold hold;
                if (!Holds.TryGetValue(path, out hold))
                {
                    AssetID id;
                    if (!ModAssets.TryGetVanillaId(path, out id)) continue;
                    var sr = new SoftReference<UnityEngine.Object>(id);
                    if (!sr.IsValid || sr.Load() != LoadResult.Succeeded) continue;
                    hold = new Hold { Path = path, Reference = sr };
                    var asset = Typed(type, hold);
                    if (asset == null) { sr.Release(); continue; } // another kind of asset with this name
                    Holds[path] = hold;
                    hold.Mods.Add(ContentModule.Owner(mod)); // no new listing of what is loaded: the hold itself is found from now on
                    return asset;
                }
                var again = Typed(type, hold);
                if (again == null) continue;
                hold.Mods.Add(ContentModule.Owner(mod));
                return again;
            }
            return null;
        }

        private static UnityEngine.Object Typed(Type type, Hold hold)
        {
            var main = hold.Reference.Asset;
            if (type.IsInstanceOfType(main)) return main;
            if (main == null || typeof(Component).IsAssignableFrom(type)) return null;
            foreach (var b in AssetBundle.GetAllLoadedAssetBundles())
                if (b != null && !b.isStreamedSceneAssetBundle && b.Contains(hold.Path)) return b.LoadAsset(hold.Path, type);
            return null;
        }

        private static UnityEngine.Object ShaderFromBundles(string name, Assembly mod)
        {
            var s = FromBundles(typeof(Shader), name.Substring(name.LastIndexOf('/') + 1), mod);
            return s != null && s.name == name ? s : null; // the file's name is only a guess; the shader's own name decides
        }

        // ---------------- stand-ins ----------------

        private sealed class Waiting
        {
            internal GameObject Prefab;
            internal UnityEngine.Object[] Others; // materials and data assets of a bundle
            internal Assembly Mod;
        }

        private sealed class Tally
        {
            internal int Filled;
            internal readonly HashSet<string> Skipped = new HashSet<string>(StringComparer.Ordinal);
            internal readonly List<string> Missing = new List<string>();
            internal string Reported;
        }

        private static readonly List<Waiting> Pending = new List<Waiting>();
        private static readonly SortedDictionary<string, Tally> Tallies = new SortedDictionary<string, Tally>(StringComparer.Ordinal);
        private static readonly List<string> Notes = new List<string>();
        private static bool _worldSeen;

        /// <summary>
        /// Fills every stand-in in the prefab: in the fields of its scripts (effect lists and other nested values too), renderers,
        /// meshes, colliders, sounds, animators, the textures and shader of its materials, and child objects named
        /// <c>rs~Prefab</c> or <c>rs~Prefab~child</c>, which become a copy of the game's object (its looks only when it is a
        /// networked object). Use the prefab this returns: it is a copy when child objects were filled, because Unity does not
        /// allow those changes in a bundle's own prefab. Adding the prefab fills everything else by itself.
        /// What cannot be found yet is tried again when a world loads, and logged then if it is still missing.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static GameObject Fill(GameObject prefab)
        {
            if (prefab == null) throw new ArgumentNullException("prefab");
            return Fill(prefab, Assembly.GetCallingAssembly(), true);
        }

        /// <summary>
        /// Fills the stand-ins in every prefab, material and data asset of your bundle, effect prefabs your items use included.
        /// Call it once, right after loading the bundle. Prefabs with stand-ins as child objects also need <see cref="Fill(GameObject)"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void FillBundle(AssetBundle bundle)
        {
            if (bundle == null) throw new ArgumentNullException("bundle");
            var mod = Assembly.GetCallingAssembly();
            var others = new List<UnityEngine.Object>();
            foreach (var o in bundle.LoadAllAssets())
            {
                var go = o as GameObject;
                if (go != null) Fill(go, mod, false);
                else if (!StandInRules.IsStandIn(o.name) && (o is Material || o is ScriptableObject)) others.Add(o);
            }
            Prefabs.ForgetLoadedIndex();
            var w = new Waiting { Others = others.ToArray(), Mod = mod };
            if (others.Count > 0 && !Run(w)) Pending.Add(w);
            if (_worldSeen) Report(false);
        }

        // Prefabs.Register, also for items and pieces: the caller keeps its prefab, so it is filled in place.
        internal static void FillRegistered(GameObject prefab, Assembly mod)
        {
            try { Fill(prefab, mod, false); }
            catch (Exception e) { Log.Error("Filling the game assets of '" + prefab.name + "' failed: " + e); }
        }

        private static GameObject Fill(GameObject prefab, Assembly mod, bool mayCopy)
        {
            var kids = ChildStandIns(prefab);
            if (kids.Count > 0 && !prefab.scene.IsValid())
            {
                if (mayCopy) prefab = Prefabs.Clone(prefab, prefab.name);
                else Note(ContentModule.Owner(mod) + ": '" + prefab.name + "' has child objects named " + StandInRules.Marker + "... ('" + kids[0].name + "'). Register what GameAssets.Fill(prefab) returns, or they stay empty.");
            }
            foreach (var p in Pending) if (p.Prefab == prefab) { Run(p); return prefab; }
            var w = new Waiting { Prefab = prefab, Mod = mod };
            if (!Run(w)) Pending.Add(w);
            if (_worldSeen) Report(false);
            return prefab;
        }

        /// <summary>Tries what is still missing again: a world's tables are ready, so more of the game is loaded.</summary>
        internal static void WorldReady(bool last)
        {
            _worldSeen = true;
            foreach (var t in Tallies.Values) t.Missing.Clear();
            for (int i = Pending.Count - 1; i >= 0; i--)
            {
                bool done;
                try { done = Pending[i].Prefab == null && Pending[i].Others == null || Run(Pending[i]); }
                catch (Exception e) { Log.Error("Filling game assets failed: " + e); done = true; }
                if (done) Pending.RemoveAt(i);
            }
            if (last) Report(true);
        }

        private static void Report(bool always)
        {
            foreach (var kv in Tallies)
            {
                string line = StandInRules.Summary(kv.Key, kv.Value.Filled, kv.Value.Missing.Count, kv.Value.Skipped.Count);
                if (line == kv.Value.Reported || (!always && kv.Value.Missing.Count == 0)) continue;
                kv.Value.Reported = line;
                if (kv.Value.Missing.Count > 0) Log.Warn(line); else Log.Info(line);
                foreach (string m in kv.Value.Missing) Log.WarnOnce("standin:" + kv.Key + ":" + m, "  " + m);
            }
        }

        private static Tally TallyOf(Assembly mod)
        {
            string name = ContentModule.Owner(mod);
            Tally t;
            if (!Tallies.TryGetValue(name, out t)) Tallies[name] = t = new Tally();
            return t;
        }

        private static List<Transform> ChildStandIns(GameObject prefab)
        {
            var list = new List<Transform>();
            foreach (var t in prefab.GetComponentsInChildren<Transform>(true))
                if (t != prefab.transform && StandInRules.IsStandIn(t.name)) list.Add(t);
            return list;
        }

        // True when nothing is left to try again.
        private static bool Run(Waiting w)
        {
            var walk = new Walk { Mod = w.Mod };
            if (w.Prefab != null) walk.Prefab(w.Prefab);
            if (w.Others != null) foreach (var o in w.Others) { walk.Where = o != null ? o.name : ""; walk.Asset(o); }
            if (walk.Filled == 0 && walk.Missing.Count == 0 && walk.Skipped.Count == 0) return true; // a mod without stand-ins is not listed
            var t = TallyOf(w.Mod);
            t.Filled += walk.Filled;
            t.Skipped.UnionWith(walk.Skipped);
            foreach (string m in walk.Missing) if (!t.Missing.Contains(m)) t.Missing.Add(m);
            return walk.Missing.Count == 0;
        }

        private sealed class ByReference : IEqualityComparer<object>
        {
            bool IEqualityComparer<object>.Equals(object a, object b) { return ReferenceEquals(a, b); }
            int IEqualityComparer<object>.GetHashCode(object o) { return RuntimeHelpers.GetHashCode(o); }
        }

        // One pass over one prefab or asset. It follows the mod's own materials and data assets, not references to other
        // prefabs (those would lead through the whole game); FillBundle covers the mod's other prefabs.
        private sealed class Walk
        {
            internal Assembly Mod;
            internal string Where = "";
            internal int Filled;
            internal readonly List<string> Skipped = new List<string>();
            internal readonly List<string> Missing = new List<string>();
            private readonly HashSet<object> _seen = new HashSet<object>(new ByReference());
            private readonly Dictionary<GameObject, GameObject> _replaced = new Dictionary<GameObject, GameObject>();

            internal void Prefab(GameObject prefab)
            {
                if (prefab.scene.IsValid()) foreach (var t in ChildStandIns(prefab)) Child(prefab, t);
                foreach (var c in prefab.GetComponentsInChildren<Component>(true))
                {
                    if (c == null || _replaced.ContainsKey(c.gameObject)) continue; // a script the game does not have, or a stand-in that goes
                    Where = prefab.name + (c.gameObject == prefab ? "" : "/" + c.gameObject.name) + ", " + c.GetType().Name;
                    Native(c);
                    if (c is MonoBehaviour) Fields(c, c.GetType());
                }
                foreach (var old in _replaced.Keys) UnityEngine.Object.DestroyImmediate(old);
            }

            private void Child(GameObject prefab, Transform stand)
            {
                if (stand == null) return;
                for (var p = stand.parent; p != null; p = p.parent) if (_replaced.ContainsKey(p.gameObject)) return; // inside another stand-in
                Where = prefab.name + "/" + stand.name;
                var source = Lookup(typeof(GameObject), stand.name) as GameObject;
                if (source == null) return;
                // Made under the inactive root: nothing in the copy wakes up before its scripts are sorted out.
                var copy = UnityEngine.Object.Instantiate(source, Prefabs.Root, false);
                if (copy.GetComponentInChildren<ZNetView>(true) != null) LooksOnly(copy);
                copy.name = source.name;
                copy.SetActive(stand.gameObject.activeSelf);
                copy.transform.SetParent(stand.parent, false);
                copy.transform.localPosition = stand.localPosition;
                copy.transform.localRotation = stand.localRotation;
                copy.transform.localScale = stand.localScale;
                copy.transform.SetSiblingIndex(stand.GetSiblingIndex());
                _replaced[stand.gameObject] = copy;
                FromGame.Add(copy.GetInstanceID());
            }

            // A second networked object inside a prefab would be saved as an object of its own: only what is seen and
            // touched stays. Scripts that need each other go over several rounds.
            private static void LooksOnly(GameObject copy)
            {
                for (int before = int.MaxValue; ;)
                {
                    int left = 0;
                    foreach (var s in copy.GetComponentsInChildren<MonoBehaviour>(true))
                    {
                        if (s == null || s is LightFlicker || s is LightLod) continue;
                        if (Needed(s)) { left++; continue; }
                        UnityEngine.Object.DestroyImmediate(s);
                    }
                    if (left == 0 || left >= before) break;
                    before = left;
                }
                foreach (var b in copy.GetComponentsInChildren<Rigidbody>(true)) UnityEngine.Object.DestroyImmediate(b);
            }

            private static bool Needed(Component c)
            {
                foreach (var other in c.GetComponents<MonoBehaviour>())
                {
                    if (other == null || other == c) continue;
                    foreach (RequireComponent r in other.GetType().GetCustomAttributes(typeof(RequireComponent), true))
                        if (Is(r.m_Type0, c) || Is(r.m_Type1, c) || Is(r.m_Type2, c)) return true;
                }
                return false;
            }

            private static bool Is(Type t, Component c) { return t != null && t.IsInstanceOfType(c); }

            private void Native(Component c)
            {
                var r = c as Renderer;
                if (r != null)
                {
                    var mats = r.sharedMaterials;
                    bool changed = false;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        UnityEngine.Object m = mats[i];
                        if (Swap(typeof(Material), ref m)) { mats[i] = (Material)m; changed = true; }
                        else Asset(m);
                    }
                    if (changed) r.sharedMaterials = mats;
                    var sr = r as SpriteRenderer;
                    if (sr != null) { UnityEngine.Object s = sr.sprite; if (Swap(typeof(Sprite), ref s)) sr.sprite = (Sprite)s; }
                    var skin = r as SkinnedMeshRenderer;
                    if (skin != null) { UnityEngine.Object m = skin.sharedMesh; if (Swap(typeof(Mesh), ref m)) skin.sharedMesh = (Mesh)m; }
                    var ps = r as ParticleSystemRenderer;
                    if (ps != null)
                    {
                        UnityEngine.Object trail = ps.trailMaterial;
                        if (Swap(typeof(Material), ref trail)) ps.trailMaterial = (Material)trail; else Asset(trail);
                        UnityEngine.Object m = ps.mesh;
                        if (Swap(typeof(Mesh), ref m)) ps.mesh = (Mesh)m;
                    }
                    return;
                }
                var f = c as MeshFilter;
                if (f != null) { UnityEngine.Object m = f.sharedMesh; if (Swap(typeof(Mesh), ref m)) f.sharedMesh = (Mesh)m; return; }
                var col = c as Collider;
                if (col != null)
                {
                    UnityEngine.Object pm = col.sharedMaterial;
                    if (Swap(typeof(PhysicsMaterial), ref pm)) col.sharedMaterial = (PhysicsMaterial)pm;
                    var mc = col as MeshCollider;
                    if (mc != null) { UnityEngine.Object m = mc.sharedMesh; if (Swap(typeof(Mesh), ref m)) mc.sharedMesh = (Mesh)m; }
                    return;
                }
                var a = c as AudioSource;
                if (a != null) { UnityEngine.Object clip = a.clip; if (Swap(typeof(AudioClip), ref clip)) a.clip = (AudioClip)clip; return; }
                var an = c as Animator;
                if (an != null) { UnityEngine.Object ac = an.runtimeAnimatorController; if (Swap(typeof(RuntimeAnimatorController), ref ac)) an.runtimeAnimatorController = (RuntimeAnimatorController)ac; }
            }

            /// <summary>Stand-ins inside a material (shader, textures) or a data asset.</summary>
            internal void Asset(UnityEngine.Object o)
            {
                if (o == null || FromGame.Contains(o.GetInstanceID()) || !_seen.Add(o)) return;
                var m = o as Material;
                if (m == null) { if (o is ScriptableObject) Fields(o, o.GetType()); return; }
                var shader = m.shader;
                if (shader != null && StandInRules.IsStandIn(shader.name))
                {
                    int queue = m.renderQueue;
                    bool own = queue != shader.renderQueue;
                    UnityEngine.Object s = shader;
                    if (Swap(typeof(Shader), ref s)) { m.shader = (Shader)s; if (own) m.renderQueue = queue; }
                }
                foreach (string p in m.GetTexturePropertyNames())
                {
                    UnityEngine.Object t = m.GetTexture(p);
                    if (Swap(typeof(Texture), ref t)) m.SetTexture(p, (Texture)t);
                }
            }

            // Every field Unity fills from the bundle, through lists and nested values. Returns true when something in a
            // value type changed and has to be written back.
            private bool Fields(object holder, Type type)
            {
                bool any = false;
                foreach (var f in FieldPlan.Of(type))
                {
                    object v = f.GetValue(holder);
                    if (v == null) continue;
                    bool write;
                    v = Value(v, f.FieldType, out write);
                    if (write) { f.SetValue(holder, v); any = true; }
                }
                return any;
            }

            private object Value(object v, Type declared, out bool write)
            {
                write = false;
                if (typeof(UnityEngine.Object).IsAssignableFrom(declared))
                {
                    var o = v as UnityEngine.Object;
                    if (o == null) return v;
                    if (Swap(declared, ref o)) { write = true; return o; }
                    if (o is Material || o is ScriptableObject) Asset(o);
                    return v;
                }
                var list = v as System.Collections.IList;
                if (list != null)
                {
                    if (!_seen.Add(v)) return v;
                    var element = FieldPlan.ElementOf(declared);
                    for (int i = 0; i < list.Count; i++)
                    {
                        object e = list[i];
                        if (e == null) continue;
                        bool w;
                        e = Value(e, element, out w);
                        if (w) list[i] = e;
                    }
                    return v;
                }
                if (declared.IsValueType) { write = Fields(v, declared); return v; }
                if (_seen.Add(v)) Fields(v, v.GetType());
                return v;
            }

            private bool Swap(Type declared, ref UnityEngine.Object value)
            {
                if (value == null) return false;
                var component = value as Component;
                string name = component != null ? component.gameObject.name : value.name;
                if (!StandInRules.IsStandIn(name)) return false;
                var type = declared == typeof(UnityEngine.Object) ? value.GetType() : declared;
                GameObject made;
                var go = component != null ? component.gameObject : value as GameObject;
                if (go != null && _replaced.TryGetValue(go, out made))
                {
                    value = type == typeof(GameObject) ? (UnityEngine.Object)made : made.GetComponent(type);
                    return value != null;
                }
                // A child stand-in is an object of this prefab, handled with the hierarchy; it is not a reference to the game's prefab.
                if (go != null && go.transform.parent != null) return false;
                var found = Lookup(type, name);
                if (found == null) return false;
                value = found;
                return true;
            }

            private UnityEngine.Object Lookup(Type type, string name)
            {
                AssetAddress a;
                string kind = Kind(type);
                bool read;
                if (type == typeof(Shader)) // its own name holds "/" and may hold "~"
                {
                    a = new AssetAddress { Root = name.Substring(StandInRules.Marker.Length) };
                    read = a.Root.Length > 0;
                }
                else read = StandInRules.TryParse(name, out a);
                if (!read) { Missing.Add(Where + ": '" + name + "' names no asset."); return null; }
                AssetAddress exact;
                var found = (type != typeof(Shader) && StandInRules.TryParseExact(name, out exact) ? Get(type, exact, Mod) : null) ?? Get(type, a, Mod);
                if (found != null) { Filled++; FromGame.Add(found.GetInstanceID()); return found; }
                if (Session.IsHeadless && StandInRules.OnlyForPlayers(kind)) { Skipped.Add(Where + name); return null; }
                Missing.Add(StandInRules.Missing(Where, kind, a, _worldSeen ? Nearest(type, a) : null, _allBy != null));
                return null;
            }
        }

        // The fields of a script that can hold an asset, worked out once per type: what Unity itself would save.
        private static class FieldPlan
        {
            private static readonly Dictionary<Type, FieldInfo[]> Plans = new Dictionary<Type, FieldInfo[]>();
            private static readonly Dictionary<Type, bool> Holds = new Dictionary<Type, bool>();

            internal static FieldInfo[] Of(Type type)
            {
                FieldInfo[] plan;
                if (Plans.TryGetValue(type, out plan)) return plan;
                var list = new List<FieldInfo>();
                for (var t = type; t != null && t != typeof(object) && t != typeof(MonoBehaviour) && t != typeof(ScriptableObject); t = t.BaseType)
                    foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                        if (!f.IsInitOnly && !f.IsNotSerialized && (f.IsPublic || f.IsDefined(typeof(SerializeField), false)) && CanHold(f.FieldType)) list.Add(f);
                return Plans[type] = list.ToArray();
            }

            internal static Type ElementOf(Type t) { return t.IsArray ? t.GetElementType() : t.GetGenericArguments()[0]; }

            private static bool CanHold(Type t)
            {
                if (typeof(UnityEngine.Object).IsAssignableFrom(t)) return true;
                bool known;
                if (Holds.TryGetValue(t, out known)) return known;
                if (t.IsArray) return Holds[t] = t.GetArrayRank() == 1 && CanHold(t.GetElementType());
                if (t.IsGenericType) return Holds[t] = t.GetGenericTypeDefinition() == typeof(List<>) && CanHold(ElementOf(t));
                if (t.IsPrimitive || t.IsEnum || t.IsPointer || t.IsAbstract || t.IsInterface || !t.IsSerializable || t.Namespace != null && (t.Namespace.StartsWith("System", StringComparison.Ordinal) || t.Namespace.StartsWith("UnityEngine", StringComparison.Ordinal))) return Holds[t] = false;
                Holds[t] = true; // a type that holds itself: looked at through its other fields
                return Holds[t] = Of(t).Length > 0;
            }
        }

        // ---------------- words ----------------

        private static string Kind(Type type)
        {
            if (typeof(Texture).IsAssignableFrom(type)) return "Texture";
            if (typeof(Component).IsAssignableFrom(type)) return type == typeof(Component) ? "GameObject" : type.Name;
            return typeof(ScriptableObject).IsAssignableFrom(type) && type != typeof(ScriptableObject) ? "ScriptableObject" : type.Name;
        }

        private static string Nearest(Type type, AssetAddress a)
        {
            if (a.IsPath) return null;
            var names = new HashSet<string>(StringComparer.Ordinal);
            bool prefab = type == typeof(GameObject) || typeof(Component).IsAssignableFrom(type) || a.InPrefab;
            if (!prefab || type == typeof(Shader)) { LoadedByName(type, a.Root); foreach (string n in Loaded[type].Index.Names) names.Add(n); }
            if (ZNetScene.instance != null) foreach (var p in ZNetScene.instance.m_prefabs) if (p != null) names.Add(p.name);
            foreach (string path in StandInRules.Fitting(prefab ? "GameObject" : Kind(type), ModAssets.VanillaPaths())) names.Add(System.IO.Path.GetFileNameWithoutExtension(path));
            string near = LanguageRules.Nearest(a.Root, names);
            return near == a.Root ? null : near; // the prefab is there, the child is not
        }

        private static void Note(string line) { NoteOnce(line, line); }

        private static void NoteOnce(string key, string line)
        {
            if (Notes.Contains(line)) return;
            Notes.Add(line);
            Log.WarnOnce("gameassets:" + key, line);
        }

        /// <summary>What a prefab uses, one line each: the kind, the asset's name and the stand-in name for it. For the console command.</summary>
        internal static List<string> Describe(string prefab)
        {
            var lines = new List<string>();
            var go = Prefabs.Find(prefab) ?? FromBundles(typeof(GameObject), prefab, typeof(GameAssets).Assembly) as GameObject;
            if (go == null)
            {
                string near = Nearest(typeof(GameObject), new AssetAddress { Root = prefab });
                lines.Add("No prefab is named '" + prefab + "'" + (near != null ? " (closest: " + near + ")" : "") + ".");
                return lines;
            }
            for (int i = 0; ; i++)
            {
                var icon = Take(typeof(Sprite), go, i, false);
                if (icon == null) break;
                Add(lines, "icon", icon, go, go.transform, i);
            }
            foreach (var t in go.GetComponentsInChildren<Transform>(true))
            {
                foreach (var type in new[] { typeof(Mesh), typeof(Material), typeof(AudioClip) })
                    for (int i = 0; ; i++)
                    {
                        var o = Take(type, t.gameObject, i, false);
                        if (o == null) break;
                        int slot = i;
                        if (type == typeof(Material) && t == go.transform) // counted over the whole prefab, see TakeFrom
                            for (slot = 0; TakeFrom(type, go, slot) != o;) slot++;
                        Add(lines, type == typeof(AudioClip) ? "sound" : type.Name.ToLowerInvariant(), o, go, t, slot);
                    }
            }
            if (lines.Count == 0) lines.Add(prefab + " has no mesh, material, icon or sound.");
            return lines;
        }

        private static void Add(List<string> lines, string kind, UnityEngine.Object o, GameObject root, Transform t, int slot)
        {
            string path = "";
            for (var p = t; p != root.transform; p = p.parent) path = p.name + (path.Length > 0 ? "/" + path : "");
            // "#0" on the prefab itself says "in this prefab", not "the asset with this name".
            var a = new AssetAddress { Root = root.name, Child = path, Slot = slot > 0 || path.Length == 0 ? slot : -1 };
            lines.Add(kind + " '" + o.name + "': " + StandInRules.NameFor(a));
        }

        internal static void DescribeForReport(ReportDocument d)
        {
            d.Line("All game assets loadable", _allBy == null ? "not asked for" : "yes, asked for by " + _allBy);
            foreach (var kv in Tallies)
            {
                d.Line(StandInRules.Summary(kv.Key, kv.Value.Filled, kv.Value.Missing.Count, kv.Value.Skipped.Count));
                foreach (string m in kv.Value.Missing) d.Line("  " + m);
            }
            foreach (string n in Notes) d.Line(n);
            d.Line("Game assets kept loaded for mods", Holds.Count);
            var paths = new List<string>(Holds.Keys);
            paths.Sort(StringComparer.Ordinal);
            for (int i = 0; i < paths.Count && i < 50; i++)
            {
                var mods = new List<string>(Holds[paths[i]].Mods);
                mods.Sort(StringComparer.Ordinal);
                d.Line("  " + paths[i] + " (" + string.Join(", ", mods.ToArray()) + ")");
            }
            if (paths.Count > 50) d.Line("  and " + (paths.Count - 50) + " more");
        }
    }
}
