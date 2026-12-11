using System;
using System.IO;
using BepInEx;
using Newtonsoft.Json.Linq;
using Runeskald.Core;
using Runeskald.Pure;

namespace Runeskald.Compat
{
    /// <summary>
    /// Finds a mod's Thunderstore package id: the [RuneskaldMod(ThunderstorePackage = ...)] value, else the mod manager install
    /// folder (BepInEx/plugins/&lt;Namespace&gt;-&lt;Name&gt;/ with manifest.json naming &lt;Name&gt;). Manual installs get none.
    /// </summary>
    internal static class PackageIdLookup
    {
        private const int MaxLevels = 4;

        internal static string For(PluginInfo info, RuneskaldModAttribute attr)
        {
            if (info == null || info.Metadata == null) return null;
            if (attr != null && !string.IsNullOrEmpty(attr.ThunderstorePackage))
            {
                if (PackageIds.IsValid(attr.ThunderstorePackage)) return attr.ThunderstorePackage;
                Log.Warn(info.Metadata.GUID + ": ThunderstorePackage '" + attr.ThunderstorePackage + "' is not a package id (Namespace-Name); ignored.");
            }
            try { return FromInstallFolder(info.Location); }
            catch (Exception e)
            {
                Log.Warn(info.Metadata.GUID + ": could not read its install folder for a package id: " + e.Message);
                return null;
            }
        }

        private static string FromInstallFolder(string dllPath)
        {
            if (string.IsNullOrEmpty(dllPath) || string.IsNullOrEmpty(Paths.PluginPath)) return null;
            string root = Path.GetFullPath(Paths.PluginPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string dir = Path.GetDirectoryName(Path.GetFullPath(dllPath));
            for (int level = 0; level < MaxLevels && !string.IsNullOrEmpty(dir); level++)
            {
                string full = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                // Stay inside BepInEx/plugins: the plugins folder itself and anything above it are never a package folder.
                if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
                string manifest = Path.Combine(full, "manifest.json");
                if (File.Exists(manifest))
                {
                    var json = JObject.Parse(File.ReadAllText(manifest));
                    var name = json["name"];
                    return PackageIds.FromInstallFolder(Path.GetFileName(full), name != null && name.Type == JTokenType.String ? (string)name : null);
                }
                dir = Path.GetDirectoryName(full);
            }
            return null;
        }
    }
}
