using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Runeskald.Core;
using SoftReferenceableAssets;
using UnityEngine;

namespace Runeskald.Assets
{
    /// <summary>
    /// Asset loading for mods: asset bundles from a file next to the mod or embedded in its DLL, textures, sprites and text,
    /// and lookup of the game's own soft-referenced assets by name. Bundles are loaded once and shared, so two mods asking for
    /// the same bundle never trigger Unity's "bundle already loaded" error.
    /// </summary>
    public static class ModAssets
    {
        private static readonly Dictionary<string, AssetBundle> Bundles = new Dictionary<string, AssetBundle>(StringComparer.OrdinalIgnoreCase);
        private static Dictionary<string, AssetID> _vanillaByName;
        private static Dictionary<string, AssetID> _vanillaByPath;

        /// <summary>Folder of the calling mod's DLL.</summary>
        public static string ModFolder(Assembly mod = null)
        {
            mod = mod ?? Assembly.GetCallingAssembly();
            return Path.GetDirectoryName(mod.Location);
        }

        /// <summary>
        /// Loads an asset bundle. Looks for <paramref name="name"/> as a file next to the calling mod's DLL (also in an "assets"
        /// subfolder), then as an embedded resource of the DLL whose name ends with it. Returns null and logs when not found.
        /// </summary>
        public static AssetBundle LoadBundle(string name, Assembly mod = null)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("name is empty");
            mod = mod ?? Assembly.GetCallingAssembly();
            string key = mod.GetName().Name + "|" + name;
            AssetBundle bundle;
            if (Bundles.TryGetValue(key, out bundle) && bundle != null) return bundle;

            string dir = Path.GetDirectoryName(mod.Location);
            foreach (var path in new[] { Path.Combine(dir, name), Path.Combine(Path.Combine(dir, "assets"), name) })
            {
                if (!File.Exists(path)) continue;
                bundle = AlreadyLoaded(path) ?? AssetBundle.LoadFromFile(path);
                if (bundle != null) { Bundles[key] = bundle; Content.Prefabs.ForgetLoadedIndex(); return bundle; }
                Log.Error("Asset bundle file '" + path + "' could not be loaded (made with another Unity version?).");
                return null;
            }
            byte[] data = ReadEmbedded(name, mod);
            if (data != null)
            {
                bundle = AssetBundle.LoadFromMemory(data);
                if (bundle != null) { Bundles[key] = bundle; Content.Prefabs.ForgetLoadedIndex(); return bundle; }
                Log.Error("Embedded asset bundle '" + name + "' in " + mod.GetName().Name + " could not be loaded (already loaded under another name, or made with another Unity version).");
                return null;
            }
            Log.Error("Asset bundle '" + name + "' not found next to " + mod.GetName().Name + ".dll or embedded in it.");
            return null;
        }

        private static AssetBundle AlreadyLoaded(string path)
        {
            string file = Path.GetFileName(path);
            foreach (var b in AssetBundle.GetAllLoadedAssetBundles())
                if (b != null && string.Equals(b.name, file, StringComparison.OrdinalIgnoreCase)) return b;
            return null;
        }

        /// <summary>Loads one asset from a bundle and logs a clear error when it is missing.</summary>
        public static T Load<T>(AssetBundle bundle, string assetName) where T : UnityEngine.Object
        {
            if (bundle == null) { Log.Error("Load<" + typeof(T).Name + ">('" + assetName + "'): bundle is null."); return null; }
            var asset = bundle.LoadAsset<T>(assetName);
            if (asset == null) Log.Error("Asset '" + assetName + "' (" + typeof(T).Name + ") is not in bundle '" + bundle.name + "'.");
            else Content.Prefabs.ForgetLoadedIndex(); // it and what it references are loaded now
            return asset;
        }

        /// <summary>Reads an embedded resource whose name ends with <paramref name="name"/> (case ignored); null when missing.</summary>
        public static byte[] ReadEmbedded(string name, Assembly mod = null)
        {
            mod = mod ?? Assembly.GetCallingAssembly();
            string match = null;
            foreach (var r in mod.GetManifestResourceNames())
            {
                if (r.Equals(name, StringComparison.OrdinalIgnoreCase) || r.EndsWith("." + name, StringComparison.OrdinalIgnoreCase)) { match = r; break; }
            }
            if (match == null) return null;
            using (var s = mod.GetManifestResourceStream(match))
            {
                if (s == null) return null;
                var ms = new MemoryStream();
                var buf = new byte[81920];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                return ms.ToArray();
            }
        }

        /// <summary>Reads text from a file next to the mod, or an embedded resource. Null when missing.</summary>
        public static string ReadText(string name, Assembly mod = null)
        {
            mod = mod ?? Assembly.GetCallingAssembly();
            string path = Path.Combine(Path.GetDirectoryName(mod.Location), name);
            if (File.Exists(path)) return File.ReadAllText(path);
            var data = ReadEmbedded(name, mod);
            return data == null ? null : new System.Text.UTF8Encoding(false).GetString(data).TrimStart('﻿');
        }

        /// <summary>A texture from PNG or JPG bytes (file next to the mod or embedded). Null when missing or unreadable.</summary>
        public static Texture2D LoadTexture(string name, Assembly mod = null, bool linear = false)
        {
            mod = mod ?? Assembly.GetCallingAssembly();
            string path = Path.Combine(Path.GetDirectoryName(mod.Location), name);
            byte[] data = File.Exists(path) ? File.ReadAllBytes(path) : ReadEmbedded(name, mod);
            if (data == null) { Log.Error("Texture '" + name + "' not found for " + mod.GetName().Name + "."); return null; }
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear);
            if (!DecodeImage(tex, data))
            {
                UnityEngine.Object.Destroy(tex);
                Log.Error("Texture '" + name + "' is not a PNG or JPG.");
                return null;
            }
            tex.name = Path.GetFileNameWithoutExtension(name);
            tex.wrapMode = TextureWrapMode.Clamp;
            return tex;
        }

        private static MethodInfo _loadImage;

        // ImageConversion.LoadImage(Texture2D, byte[], bool), found by reflection: newer Unity adds a ReadOnlySpan overload
        // that a net472 mod cannot compile against, and the byte[] one exists in every Unity version Valheim used.
        private static bool DecodeImage(Texture2D tex, byte[] data)
        {
            if (_loadImage == null)
            {
                _loadImage = typeof(ImageConversion).GetMethod("LoadImage", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Texture2D), typeof(byte[]), typeof(bool) }, null);
                if (_loadImage == null) { Log.Error("ImageConversion.LoadImage(Texture2D, byte[], bool) is missing in this game version."); return false; }
            }
            return (bool)_loadImage.Invoke(null, new object[] { tex, data, false });
        }

        /// <summary>A sprite of a whole texture (or of a file/resource name).</summary>
        public static Sprite LoadSprite(string name, Assembly mod = null, float pixelsPerUnit = 100f)
        {
            var tex = LoadTexture(name, mod ?? Assembly.GetCallingAssembly());
            return tex == null ? null : ToSprite(tex, pixelsPerUnit);
        }

        public static Sprite ToSprite(Texture2D tex, float pixelsPerUnit = 100f)
        {
            if (tex == null) return null;
            var s = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), pixelsPerUnit);
            s.name = tex.name;
            return s;
        }

        // ---- The game's own soft-referenced assets (not loaded until asked for) ----

        private static void IndexVanilla()
        {
            if (_vanillaByName != null) return;
            _vanillaByName = new Dictionary<string, AssetID>(StringComparer.Ordinal);
            _vanillaByPath = new Dictionary<string, AssetID>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, AssetID> all;
            try { all = Runtime.GetAllAssetPathsInBundleMappedToAssetID(); }
            catch (Exception e) { Log.Warn("The game's soft-reference index is not readable: " + e.Message); return; }
            if (all == null) return;
            foreach (var kv in all)
            {
                _vanillaByPath[kv.Key] = kv.Value;
                string n = Path.GetFileNameWithoutExtension(kv.Key);
                if (!_vanillaByName.ContainsKey(n)) _vanillaByName[n] = kv.Value; // first wins; use the full path when names repeat
            }
        }

        /// <summary>The asset id of a game asset by file name ("Wood") or full bundle path ("Assets/.../Wood.prefab").</summary>
        public static bool TryGetVanillaId(string nameOrPath, out AssetID id)
        {
            id = default(AssetID);
            if (string.IsNullOrEmpty(nameOrPath)) return false;
            IndexVanilla();
            if (_vanillaByPath == null) return false;
            return _vanillaByPath.TryGetValue(nameOrPath, out id) || _vanillaByName.TryGetValue(nameOrPath, out id);
        }

        /// <summary>
        /// Loads a game asset that is not loaded yet, by name or path, and holds it so it stays loaded. Use for prefabs that
        /// <c>Prefabs.Find</c> does not see (locations, vegetation and other soft-referenced content). Null when missing.
        /// </summary>
        public static T LoadVanilla<T>(string nameOrPath) where T : UnityEngine.Object
        {
            AssetID id;
            if (!TryGetVanillaId(nameOrPath, out id)) { Log.Warn("Game asset '" + nameOrPath + "' is not in the soft-reference index."); return null; }
            var sr = new SoftReference<T>(id);
            if (!sr.IsValid) return null;
            if (sr.Load() != LoadResult.Succeeded) { Log.Warn("Game asset '" + nameOrPath + "' failed to load."); return null; }
            Content.Prefabs.ForgetLoadedIndex();
            return sr.Asset; // Load holds one reference, so the asset stays loaded for the session
        }

        /// <summary>Every game asset path in the soft-reference index (for tools and debugging).</summary>
        public static IEnumerable<string> VanillaPaths()
        {
            IndexVanilla();
            return _vanillaByPath != null ? (IEnumerable<string>)_vanillaByPath.Keys : new string[0];
        }
    }
}
