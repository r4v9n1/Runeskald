using System;

namespace Runeskald.Pure
{
    /// <summary>
    /// Package ids ("Namespace-Name", for example "R4V9N1-InventoryLink", the same on Hexium and Thunderstore): checking them, the download page links,
    /// and reading one from a mod manager's install folder.
    /// </summary>
    public static class PackageIds
    {
        /// <summary>Longest id accepted.</summary>
        public const int MaxLength = 128;

        /// <summary>True for "Namespace-Name": exactly one dash, both parts made of A-Z, a-z, 0-9 and _ only.</summary>
        public static bool IsValid(string id)
        {
            string ns, name;
            return TrySplit(id, out ns, out name);
        }

        /// <summary>Splits a valid id at its one dash; false (and nulls) for an invalid id.</summary>
        public static bool TrySplit(string id, out string ns, out string name)
        {
            ns = null; name = null;
            if (string.IsNullOrEmpty(id) || id.Length > MaxLength) return false;
            int dash = id.IndexOf('-');
            if (dash <= 0 || dash == id.Length - 1 || id.IndexOf('-', dash + 1) >= 0) return false;
            for (int i = 0; i < id.Length; i++)
            {
                if (i == dash) continue;
                char c = id[i];
                bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_';
                if (!ok) return false;
            }
            ns = id.Substring(0, dash);
            name = id.Substring(dash + 1);
            return true;
        }

        /// <summary>The package's Hexium page, "https://valheim.hexium.gg/mods/Namespace/Name", or null for an invalid id.</summary>
        public static string HexiumUrl(string id)
        {
            string ns, name;
            if (!TrySplit(id, out ns, out name)) return null;
            return "https://valheim.hexium.gg/mods/" + ns + "/" + name;
        }

        /// <summary>The package's Thunderstore page, "https://thunderstore.io/c/valheim/p/Namespace/Name/", or null for an invalid id.</summary>
        public static string ThunderstoreUrl(string id)
        {
            string ns, name;
            if (!TrySplit(id, out ns, out name)) return null;
            return "https://thunderstore.io/c/valheim/p/" + ns + "/" + name + "/";
        }

        /// <summary>
        /// The id a mod manager install folder gives: <paramref name="folderName"/> when it is "X-<paramref name="manifestName"/>"
        /// (the package folder r2modman, Thunderstore Mod Manager and Gale make, with the manifest's name) and a valid id; else null.
        /// </summary>
        public static string FromInstallFolder(string folderName, string manifestName)
        {
            if (string.IsNullOrEmpty(folderName) || string.IsNullOrEmpty(manifestName)) return null;
            string ns, name;
            if (!TrySplit(folderName, out ns, out name)) return null;
            return string.Equals(name, manifestName, StringComparison.Ordinal) ? folderName : null;
        }
    }
}
