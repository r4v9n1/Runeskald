using System;
using System.Collections.Generic;
using System.Globalization;

namespace Runeskald.Pure
{
    /// <summary>
    /// Where a game asset is: a name ("Wood_mat"), or a prefab with the child to look at ("SwordIron/attach/blade") and, for
    /// things that come in lists (the materials of a renderer, the icons of an item), which one ("SwordIron#1", from 0).
    /// </summary>
    internal sealed class AssetAddress
    {
        /// <summary>The asset's or prefab's name, or the full path in the game's bundles ("Assets/...").</summary>
        internal string Root = "";
        /// <summary>The child inside the prefab, parts joined with "/"; empty for the prefab itself.</summary>
        internal string Child = "";
        /// <summary>Which one of a list, from 0; -1 when the address does not say.</summary>
        internal int Slot = -1;

        /// <summary>True when the address can only mean something inside a prefab, not an asset with that name.</summary>
        internal bool InPrefab { get { return Child.Length > 0 || Slot >= 0; } }
        internal bool IsPath { get { return Root.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase); } }

        public override string ToString()
        {
            return Root + (Child.Length > 0 ? "/" + Child : "") + (Slot >= 0 ? "#" + Slot.ToString(CultureInfo.InvariantCulture) : "");
        }
    }

    /// <summary>Names of stand-ins in mod bundles, and which game asset is meant. Free of the game so the tests can run it.</summary>
    internal static class StandInRules
    {
        /// <summary>
        /// An asset or child object whose name starts with this is replaced by the game's own. The parts after it are joined
        /// with "~", because an asset's name is its file name, which cannot hold "/" or ":".
        /// </summary>
        internal const string Marker = "rs~";

        internal static bool IsStandIn(string name) { return name != null && name.StartsWith(Marker, StringComparison.Ordinal); }

        /// <summary>Reads a stand-in's name ("rs~SwordIron~attach~blade#1"); false when it is none or names nothing.</summary>
        internal static bool TryParse(string name, out AssetAddress address)
        {
            address = null;
            if (!IsStandIn(name)) return false;
            return TryRead(StripCopySuffix(name.Substring(Marker.Length)).Replace('~', '/'), out address);
        }

        /// <summary>
        /// Like <see cref="TryParse"/>, but with a copy number kept: the game has children that are really called "Sword (1)".
        /// False when the name has no such ending, so there is nothing else to try.
        /// </summary>
        internal static bool TryParseExact(string name, out AssetAddress address)
        {
            address = null;
            if (!IsStandIn(name)) return false;
            string rest = name.Substring(Marker.Length);
            return StripCopySuffix(rest) != rest && TryRead(rest.Replace('~', '/'), out address);
        }

        /// <summary>Reads an address as code writes it ("SwordIron/attach/blade#1", or a full path "Assets/.../x.mat").</summary>
        internal static bool TryRead(string text, out AssetAddress address)
        {
            address = null;
            if (string.IsNullOrEmpty(text)) return false;
            var a = new AssetAddress();
            int hash = text.LastIndexOf('#');
            if (hash >= 0)
            {
                int slot;
                if (!int.TryParse(text.Substring(hash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out slot)) return false;
                a.Slot = slot;
                text = text.Substring(0, hash);
            }
            a.Root = text;
            if (!a.IsPath)
            {
                int slash = text.IndexOf('/');
                if (slash >= 0) { a.Root = text.Substring(0, slash); a.Child = text.Substring(slash + 1); }
                if (a.Child.Length > 0 && (a.Child[0] == '/' || a.Child[a.Child.Length - 1] == '/' || a.Child.Contains("//"))) return false;
                if (slash >= 0 && a.Child.Length == 0) return false;
            }
            if (a.Root.Trim().Length == 0) return false;
            address = a;
            return true;
        }

        /// <summary>The stand-in name for an address, as a mod maker gives it to a file or child object.</summary>
        internal static string NameFor(AssetAddress a) { return Marker + a.ToString().Replace('/', '~'); }

        /// <summary>Takes off what Unity adds to the name of a copy: " (Instance)", "(Clone)" and " (2)".</summary>
        internal static string StripCopySuffix(string name)
        {
            while (true)
            {
                string before = name;
                if (name.EndsWith(" (Instance)", StringComparison.Ordinal)) name = name.Substring(0, name.Length - 11);
                else if (name.EndsWith("(Clone)", StringComparison.Ordinal)) name = name.Substring(0, name.Length - 7);
                else if (name.EndsWith(")", StringComparison.Ordinal))
                {
                    int open = name.LastIndexOf(" (", StringComparison.Ordinal);
                    int n;
                    if (open > 0 && int.TryParse(name.Substring(open + 2, name.Length - open - 3), NumberStyles.None, CultureInfo.InvariantCulture, out n)) name = name.Substring(0, open);
                }
                if (name == before) return name;
            }
        }

        private static readonly Dictionary<string, string[]> Extensions = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            { "GameObject", new[] { ".prefab", ".fbx", ".obj" } },
            { "Mesh", new[] { ".obj", ".fbx", ".asset" } },
            { "Material", new[] { ".mat" } },
            { "Texture", new[] { ".png", ".tga", ".tif", ".jpg", ".psd", ".exr", ".asset" } },
            { "Sprite", new[] { ".png", ".tga", ".tif", ".jpg", ".psd" } },
            { "AudioClip", new[] { ".wav", ".mp3", ".ogg" } },
            { "Shader", new[] { ".shader" } },
            { "RuntimeAnimatorController", new[] { ".controller", ".overridecontroller" } },
            { "AnimationClip", new[] { ".anim", ".fbx" } },
            { "PhysicsMaterial", new[] { ".physicmaterial" } },
            { "ScriptableObject", new[] { ".asset" } },
        };

        /// <summary>
        /// The bundle paths that can hold an asset of this kind, best first: by the order of file types above, then in the
        /// order the game lists them. An unknown kind keeps them all.
        /// </summary>
        internal static List<string> Fitting(string kind, IEnumerable<string> paths)
        {
            var all = new List<string>(paths);
            string[] wanted;
            if (kind == null || !Extensions.TryGetValue(kind, out wanted)) return all;
            var result = new List<string>();
            foreach (string ext in wanted)
                foreach (string p in all)
                    if (p.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) result.Add(p);
            return result;
        }

        /// <summary>The line for an asset that is not in the game (or not loadable), with the closest name when there is one.</summary>
        internal static string Missing(string where, string kind, AssetAddress address, string nearest, bool allAssets)
        {
            return (string.IsNullOrEmpty(where) ? "" : where + ": ") + "the game has no " + kind + " '" + address + "' that can be loaded" +
                (nearest != null ? " (closest name: '" + nearest + "')" : "") +
                (allAssets ? "." : ". Assets that only exist in the game's bundles need GameAssets.IncludeAll() in the mod's Awake.");
        }

        /// <summary>The line when a name is used by several assets of one kind.</summary>
        internal static string Repeated(string kind, string name, int count)
        {
            return "The game has " + count.ToString(CultureInfo.InvariantCulture) + " loaded assets of type " + kind + " named '" + name +
                "'; one of them is used. Name the prefab it is in to be exact, for example 'SwordIron/attach' (runeskald assets <prefab> lists them).";
        }

        /// <summary>The summary of one mod's stand-ins.</summary>
        internal static string Summary(string mod, int filled, int missing, int skipped)
        {
            return "Game assets for " + mod + ": " + filled.ToString(CultureInfo.InvariantCulture) + " filled in, " + missing.ToString(CultureInfo.InvariantCulture) + " missing" +
                (skipped > 0 ? ", " + skipped.ToString(CultureInfo.InvariantCulture) + " not needed on a dedicated server" : "") + ".";
        }

        /// <summary>Kinds only a machine that draws or plays sound needs: not finding one on a dedicated server is no problem.</summary>
        internal static bool OnlyForPlayers(string kind)
        {
            return kind == "Shader" || kind == "Material" || kind == "Texture" || kind == "Sprite" || kind == "AudioClip";
        }
    }
}
