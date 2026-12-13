using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Runeskald.Core;
using SoftReferenceableAssets;
using UnityEngine;

namespace Runeskald.Assets
{
    /// <summary>
    /// Asset loading for mods: asset bundles from a file next to the mod or embedded in its DLL, textures, sprites and text,
    /// and lookup of the game's own soft-referenced assets by name. Bundles are loaded once and shared: two mods that ship the
    /// same bundle get one copy, and two different bundles with the same name are never mixed up.
    /// </summary>
    public static class ModAssets
    {
        private static readonly Dictionary<string, AssetBundle> Bundles = new Dictionary<string, AssetBundle>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<Source> Sources = new List<Source>();
        private static Dictionary<string, List<string>> _vanillaByName;

        // Where a loaded bundle came from, to tell it from another one with the same name.
        private sealed class Source
        {
            internal AssetBundle Bundle;
            internal string Mod, Path;
            internal long Length;
            internal Func<Stream> Open;
            private string _hash;

            internal bool SameAs(Source o)
            {
                if (Path != null && string.Equals(Path, o.Path, StringComparison.OrdinalIgnoreCase)) return true;
                return Length == o.Length && Hash() == o.Hash(); // read only when the sizes match
            }

            private string Hash()
            {
                if (_hash != null) return _hash;
                using (var sha = SHA256.Create())
                using (var s = Open()) return _hash = BitConverter.ToString(sha.ComputeHash(s));
            }
        }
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
                string file = Path.GetFullPath(path);
                var src = new Source { Mod = mod.GetName().Name, Path = file, Length = new FileInfo(file).Length, Open = () => File.OpenRead(file) };
                return LoadOnce(key, name, src, () => AssetBundle.LoadFromFile(file));
            }
            byte[] data = ReadEmbedded(name, mod);
            if (data != null)
            {
                var src = new Source { Mod = mod.GetName().Name, Length = data.Length, Open = () => new MemoryStream(ReadEmbedded(name, mod), false) };
                return LoadOnce(key, name, src, () => AssetBundle.LoadFromMemory(data));
            }
            Log.Error("Asset bundle '" + name + "' not found next to " + mod.GetName().Name + ".dll or embedded in it.");
            return null;
        }

        private static AssetBundle LoadOnce(string key, string name, Source src, Func<AssetBundle> load)
        {
            Sources.RemoveAll(s => s.Bundle == null); // unloaded by its mod
            foreach (var s in Sources)
                if (s.SameAs(src)) return Bundles[key] = s.Bundle;
            string file = Path.GetFileName(name);
            // A bundle that a mod loaded itself, without Runeskald: its content cannot be compared, and Unity would refuse a second copy.
            foreach (var b in AssetBundle.GetAllLoadedAssetBundles())
                if (b != null && string.Equals(b.name, file, StringComparison.OrdinalIgnoreCase) && !Sources.Exists(s => s.Bundle == b))
                {
                    Log.Debug("Asset bundle '" + file + "' for " + src.Mod + " was already loaded without Runeskald; that one is used.");
                    return Bundles[key] = b;
                }
            src.Bundle = load();
            if (src.Bundle == null)
            {
                var other = Sources.Find(s => string.Equals(s.Bundle.name, file, StringComparison.OrdinalIgnoreCase));
                Log.Error("Asset bundle '" + name + "' of " + src.Mod + " could not be loaded" + (other != null
                    ? ": " + other.Mod + " has loaded a different bundle that was also built with the name '" + other.Bundle.name + "', and Unity cannot have both. One of the mods has to build its bundle under a name of its own."
                    : " (made with another Unity version, or a bundle built with the same name is already loaded?)."));
                return null;
            }
            Sources.Add(src);
            Bundles[key] = src.Bundle;
            Content.Prefabs.ForgetLoadedIndex();
            return src.Bundle;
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
            _vanillaByName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            _vanillaByPath = new Dictionary<string, AssetID>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, AssetID> all;
            try { all = Runtime.GetAllAssetPathsInBundleMappedToAssetID(); }
            catch (Exception e) { Log.Warn("The game's soft-reference index is not readable: " + e.Message); return; }
            if (all == null) return;
            foreach (var kv in all)
            {
                _vanillaByPath[kv.Key] = kv.Value;
                string n = Path.GetFileNameWithoutExtension(kv.Key);
                List<string> same;
                if (!_vanillaByName.TryGetValue(n, out same)) _vanillaByName[n] = same = new List<string>(1);
                same.Add(kv.Key); // in the game's order; which one is meant depends on the type asked for
            }
        }

        /// <summary>The asset id of a game asset by file name ("Wood") or full bundle path ("Assets/.../Wood.prefab").</summary>
        public static bool TryGetVanillaId(string nameOrPath, out AssetID id)
        {
            id = default(AssetID);
            if (string.IsNullOrEmpty(nameOrPath)) return false;
            IndexVanilla();
            if (_vanillaByPath == null) return false;
            List<string> same;
            return _vanillaByPath.TryGetValue(nameOrPath, out id) || _vanillaByName.TryGetValue(nameOrPath, out same) && _vanillaByPath.TryGetValue(same[0], out id);
        }

        // Every bundle path with this file name (or the path itself), in the game's order.
        internal static List<string> VanillaCandidates(string nameOrPath)
        {
            IndexVanilla();
            List<string> same;
            if (_vanillaByPath != null && _vanillaByPath.ContainsKey(nameOrPath)) return new List<string> { nameOrPath };
            return _vanillaByName.TryGetValue(nameOrPath, out same) ? same : new List<string>();
        }

        /// <summary>
        /// Loads a game asset that is not loaded yet, by name or path, and holds it so it stays loaded. Use for prefabs that
        /// <c>Prefabs.Find</c> does not see (locations, vegetation and other soft-referenced content). Null when missing. When a
        /// name is used by files of several kinds, the one that fits <typeparamref name="T"/> is loaded.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static T LoadVanilla<T>(string nameOrPath) where T : UnityEngine.Object
        {
            AssetID id;
            if (!TryGetVanillaId(nameOrPath, out id)) { Log.Warn("Game asset '" + nameOrPath + "' is not in the soft-reference index."); return null; }
            var asset = GameAssets.FromBundles(typeof(T), nameOrPath, Assembly.GetCallingAssembly()) as T;
            if (asset == null) { Log.Warn("Game asset '" + nameOrPath + "' failed to load as " + typeof(T).Name + "."); return null; }
            Content.Prefabs.ForgetLoadedIndex();
            return asset; // one reference is held for it, so it stays loaded for the session
        }

        /// <summary>Every game asset path in the soft-reference index (for tools and debugging).</summary>
        public static IEnumerable<string> VanillaPaths()
        {
            IndexVanilla();
            return _vanillaByPath != null ? (IEnumerable<string>)_vanillaByPath.Keys : new string[0];
        }
    }
}
