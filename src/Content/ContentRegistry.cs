using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Bootstrap;
using Runeskald.Compat;
using Runeskald.Pure;

namespace Runeskald.Content
{
    /// <summary>
    /// Which mod registered which content (identity only), for the content fingerprint compared at join.
    /// Owners are kept as assemblies and turned into plugin GUIDs when read, after every plugin has loaded.
    /// </summary>
    internal static class ContentRegistry
    {
        private struct Rec
        {
            public Assembly Owner;
            public ContentKind Kind;
            public string Name;
        }

        private static readonly List<Rec> Records = new List<Rec>();
        private static readonly HashSet<string> Keys = new HashSet<string>(StringComparer.Ordinal);
        private static List<ContentEntry> _snapshot;
        private static ContentHashes _hashes;
        private static int _snapshotVersion = -1, _snapshotPlugins = -1;

        /// <summary>Goes up by one with each new record.</summary>
        internal static int Version { get; private set; }

        /// <summary>Records one registration that was accepted. Repeats are ignored.</summary>
        internal static void Record(Assembly owner, ContentKind kind, string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            string key = (owner == null ? "" : owner.FullName) + "\n" + (byte)kind + "\n" + name;
            if (!Keys.Add(key)) return;
            Records.Add(new Rec { Owner = owner, Kind = kind, Name = name });
            Version++;
        }

        /// <summary>Every record with its owner as a plugin GUID.</summary>
        internal static List<ContentEntry> Snapshot()
        {
            int plugins = Chainloader.PluginInfos == null ? 0 : Chainloader.PluginInfos.Count;
            if (_snapshot != null && _snapshotVersion == Version && _snapshotPlugins == plugins) return _snapshot;
            var guids = new Dictionary<Assembly, string>();
            var list = new List<ContentEntry>(Records.Count);
            foreach (var r in Records)
            {
                string guid;
                if (r.Owner == null) guid = "asm:unknown";
                else if (!guids.TryGetValue(r.Owner, out guid)) guids[r.Owner] = guid = OwnerGuid(r.Owner);
                list.Add(new ContentEntry(guid, r.Kind, r.Name));
            }
            _snapshot = list;
            _hashes = null;
            _snapshotVersion = Version;
            _snapshotPlugins = plugins;
            return list;
        }

        /// <summary>The fingerprint of <see cref="Snapshot"/>.</summary>
        internal static ContentHashes Hashes()
        {
            var entries = Snapshot();
            if (_hashes == null) _hashes = ContentFingerprint.Compute(entries);
            return _hashes;
        }

        /// <summary>
        /// The plugin GUID of an assembly: its one plugin; with several, the one with [RuneskaldMod], else the ordinal-first GUID;
        /// "asm:Name" for an assembly with no plugin.
        /// </summary>
        internal static string OwnerGuid(Assembly a)
        {
            if (a == typeof(ContentRegistry).Assembly) return RuneskaldPlugin.Guid;
            var all = new List<string>();
            var marked = new List<string>();
            if (Chainloader.PluginInfos != null)
            {
                foreach (var info in Chainloader.PluginInfos.Values)
                {
                    if (info == null || info.Metadata == null || info.Instance == null) continue;
                    Type t = info.Instance.GetType();
                    if (t.Assembly != a) continue;
                    all.Add(info.Metadata.GUID);
                    if (Attribute.GetCustomAttribute(t, typeof(RuneskaldModAttribute)) != null) marked.Add(info.Metadata.GUID);
                }
            }
            if (all.Count == 1) return all[0];
            if (marked.Count == 1) return marked[0];
            if (all.Count > 0) { all.Sort(StringComparer.Ordinal); return all[0]; }
            return "asm:" + a.GetName().Name;
        }
    }
}
