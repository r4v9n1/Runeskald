using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Runeskald.Core;
using Runeskald.Pure;

namespace Runeskald.Data
{
    /// <summary>
    /// Per-character mod data, saved in the character file by the game itself (Player.m_customData), under keys
    /// "&lt;mod id&gt;/&lt;key&gt;" so mods never collide. Local only: other players do not see it.
    /// </summary>
    public static class PlayerData
    {
        /// <summary>A player's data was loaded from the character file (argument: that player).</summary>
        public static event Action<Player> Loaded;
        /// <summary>A player's data is about to be written: put your latest values in now (argument: that player).</summary>
        public static event Action<Player> Saving;

        internal static void Init()
        {
            var specs = new List<PatchSpec>
            {
                PatchSpec.Of(typeof(Player), "Load", new[] { typeof(ZPackage) }, PatchKind.Postfix, typeof(PlayerData), nameof(LoadPostfix)),
                PatchSpec.Of(typeof(Player), "Save", new[] { typeof(ZPackage) }, PatchKind.Prefix, typeof(PlayerData), nameof(SavePrefix)),
            };
            Patches.Apply("PlayerData", specs);
        }

        /// <summary>The data of one mod (use your mod GUID) for the local player.</summary>
        public static ModPlayerData For(string modId)
        {
            if (string.IsNullOrEmpty(modId) || modId.IndexOf('/') >= 0) throw new ArgumentException("modId is empty or contains '/'");
            return new ModPlayerData(modId, null);
        }

        /// <summary>The data of one mod for a given player object (the local player is the only one whose data is saved).</summary>
        public static ModPlayerData For(string modId, Player player)
        {
            if (string.IsNullOrEmpty(modId) || modId.IndexOf('/') >= 0) throw new ArgumentException("modId is empty or contains '/'");
            return new ModPlayerData(modId, player);
        }

        private static void LoadPostfix(Player __instance) { SafeEvents.Invoke(Loaded, __instance, "PlayerData.Loaded"); }
        private static void SavePrefix(Player __instance) { SafeEvents.Invoke(Saving, __instance, "PlayerData.Saving"); }
    }

    /// <summary>One mod's data on one character. Values are strings; store numbers with invariant culture, objects as JSON.</summary>
    public sealed class ModPlayerData
    {
        private readonly string _prefix;
        private readonly Player _player;

        internal ModPlayerData(string modId, Player player) { _prefix = modId + "/"; _player = player; }

        private Dictionary<string, string> Store
        {
            get
            {
                var p = _player != null ? _player : Player.m_localPlayer;
                return p != null ? p.m_customData : null;
            }
        }

        /// <summary>True when a player exists to hold the data.</summary>
        public bool Available { get { return Store != null; } }

        public string Get(string key, string fallback = null)
        {
            var s = Store;
            string v;
            return s != null && s.TryGetValue(_prefix + key, out v) ? v : fallback;
        }

        public int GetInt(string key, int fallback)
        {
            int v;
            return int.TryParse(Get(key), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        public float GetFloat(string key, float fallback)
        {
            float v;
            return float.TryParse(Get(key), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        public bool GetBool(string key, bool fallback)
        {
            string v = Get(key);
            return v == null ? fallback : v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Sets a value; false when no player exists yet.</summary>
        public bool Set(string key, string value)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("key is empty");
            var s = Store;
            if (s == null) return false;
            if (value == null) s.Remove(_prefix + key); else s[_prefix + key] = value;
            return true;
        }

        public bool Set(string key, int value) { return Set(key, value.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        public bool Set(string key, float value) { return Set(key, value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)); }
        public bool Set(string key, bool value) { return Set(key, value ? "1" : "0"); }

        public bool Remove(string key) { var s = Store; return s != null && s.Remove(_prefix + key); }

        public List<string> Keys
        {
            get
            {
                var list = new List<string>();
                var s = Store;
                if (s == null) return list;
                foreach (var k in s.Keys) if (k.StartsWith(_prefix, StringComparison.Ordinal)) list.Add(k.Substring(_prefix.Length));
                return list;
            }
        }
    }

    /// <summary>
    /// Per-world mod data, kept by the server (single player, host or dedicated server) and written whenever the game
    /// saves the world. Files live in the game's local save folder under runeskald_worlds/&lt;world id&gt;/&lt;mod id&gt;.kv,
    /// so they follow the world's id, not its file name. They are not part of the game's cloud save. Clients have no
    /// world data: ask the server through a Runeskald channel.
    /// A handle from <see cref="For"/> can be taken at any time (also in Awake) and kept: it always reads and writes the
    /// data of the world that is loaded now, and the world's file is read the first time the data is used.
    /// </summary>
    public static class WorldData
    {
        private static readonly WorldStores Stores = new WorldStores();
        private static readonly Dictionary<string, ModWorldData> Handles = new Dictionary<string, ModWorldData>(StringComparer.Ordinal);
        private static bool _active;

        /// <summary>The world is about to be saved: write your latest values now. Fires on the server only.</summary>
        public static event Action Saving;

        internal static void Init()
        {
            System.Reflection.FieldInfo f;
            var members = new List<MemberInfoCheck> { MemberInfoCheck.Field(typeof(ZNet), "WorldSaveStarted", out f) };
            _active = Patches.Apply("WorldData", new List<PatchSpec>(), members);
            if (!_active) return;
            ZNet.WorldSaveStarted += OnWorldSaveStarted;
            // Data is written only when the game saves the world, so mod data never runs ahead of the world it belongs to.
            Session.Ended += () => Stores.Reset();
        }

        /// <summary>True on the server once a world is loaded.</summary>
        public static bool Available
        {
            get { return _active && Session.IsServer && ZNet.World != null && ZNet.World.m_uid != 0; }
        }

        /// <summary>
        /// The data of one mod (use your mod GUID). On a client, or before a world is loaded, it is empty and refuses writes.
        /// Ids whose file name would start with "runeskald.state." are reserved for synced state and throw ArgumentException.
        /// </summary>
        public static ModWorldData For(string modId)
        {
            if (string.IsNullOrEmpty(modId)) throw new ArgumentException("modId is empty");
            if (StatePersistence.IsReservedWorldDataId(modId))
                throw new ArgumentException("World data ids starting with '" + StatePersistence.FilePrefix + "' are reserved for synced state (Runeskald.State); use your mod GUID.", "modId");
            ModWorldData h;
            if (!Handles.TryGetValue(modId, out h)) Handles[modId] = h = new ModWorldData(modId);
            return h;
        }

        /// <summary>The store of a mod in the loaded world, read from its file on first use; null when there is no world data.</summary>
        internal static KvStore Store(string modId)
        {
            if (!Available) return null;
            long uid = ZNet.World.m_uid;
            if (Stores.IsOtherWorld(uid))
            {
                // A new world in the same session: the old world's data was written when the game saved that world.
                if (Stores.ToSave().Count > 0) Log.Warn("World data changed after the last save of world " + Stores.World + " was dropped: the world was switched before it was saved.");
                Stores.Reset();
            }
            return Stores.Open(uid, modId, Load);
        }

        private static KvLoadStatus Load(string modId, out Dictionary<string, string> data)
        {
            data = null;
            string path = PathFor(modId);
            string text;
            try
            {
                if (!File.Exists(path)) return KvLoadStatus.Missing;
                text = File.ReadAllText(path, Encoding.UTF8);
            }
            catch (Exception e)
            {
                Log.Error("World data " + path + " could not be read (" + e.Message + "); " + modId + " cannot save world data until the next session, so the file is never replaced unseen.");
                return KvLoadStatus.ReadFailed;
            }
            string error;
            if (!KvCodec.TryRead(text, out data, out error))
            {
                string bad = path + ".unreadable";
                try { File.Copy(path, bad, true); }
                catch (Exception e)
                {
                    Log.Error("World data " + path + " is unreadable (" + error + ") and no copy could be kept (" + e.Message + "); it will not be replaced.");
                    data = null;
                    return KvLoadStatus.ReadFailed;
                }
                Log.Error("World data " + path + " is unreadable (" + error + "); kept a copy as " + bad + " and started empty.");
                data = null;
                return KvLoadStatus.Unreadable;
            }
            return KvLoadStatus.Loaded;
        }

        internal static string Folder()
        {
            string root = Utils.GetSaveDataPath(FileHelpers.FileSource.Local);
            if (string.IsNullOrEmpty(root)) root = UnityEngine.Application.persistentDataPath;
            return Path.Combine(Path.Combine(root, "runeskald_worlds"), ZNet.World.m_uid.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        private static string PathFor(string modId)
        {
            return Path.Combine(Folder(), StatePersistence.FileStem(modId) + ".kv");
        }

        private static void OnWorldSaveStarted()
        {
            if (!Available) return;
            SafeEvents.Invoke(Saving, "WorldData.Saving");
            if (Stores.IsOtherWorld(ZNet.World.m_uid)) return;
            foreach (var kv in Stores.ToSave())
            {
                try { WriteTo(PathFor(kv.Key), kv.Value); }
                catch (Exception e) { Log.Error("World data of " + kv.Key + " could not be saved: " + e.Message); }
            }
        }

        private static void WriteTo(string path, KvStore store)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, KvCodec.Write(store.Data), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
            store.Dirty = false;
        }
    }

    /// <summary>
    /// One mod's data in the loaded world. The handle can be kept across worlds and sessions: every call uses the
    /// world that is loaded at that moment.
    /// </summary>
    public sealed class ModWorldData
    {
        public readonly string ModId;

        internal ModWorldData(string modId) { ModId = modId; }

        /// <summary>True when there is world data to read and write now (server with a loaded world).</summary>
        public bool Available { get { return WorldData.Available; } }

        public string Get(string key, string fallback = null)
        {
            var store = WorldData.Store(ModId);
            string v;
            return store != null && key != null && store.Data.TryGetValue(key, out v) ? v : fallback;
        }

        public int GetInt(string key, int fallback)
        {
            int v;
            return int.TryParse(Get(key), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        public float GetFloat(string key, float fallback)
        {
            float v;
            return float.TryParse(Get(key), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        /// <summary>
        /// Sets a value (null removes it). False when there is no world data now (a client, or no world loaded) or when the
        /// world's file could not be read this session (writing would replace data that was never seen).
        /// </summary>
        public bool Set(string key, string value)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("key is empty");
            var store = WorldData.Store(ModId);
            if (store == null)
            {
                Log.WarnOnce("wd-none:" + ModId, ModId + " wrote world data where there is none (only the server keeps world data, once a world is loaded).");
                return false;
            }
            if (store.WriteBlocked)
            {
                Log.WarnOnce("wd-blocked:" + ModId, ModId + ": world data was not readable this session; the change is not kept.");
                return false;
            }
            string old;
            bool had = store.Data.TryGetValue(key, out old);
            if (value == null) { if (had) { store.Data.Remove(key); store.Dirty = true; } return true; }
            if (had && old == value) return true;
            store.Data[key] = value;
            store.Dirty = true;
            return true;
        }

        public bool Set(string key, int value) { return Set(key, value.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        public bool Set(string key, float value) { return Set(key, value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)); }
        public bool Remove(string key) { return Set(key, null); }

        public List<string> Keys
        {
            get
            {
                var store = WorldData.Store(ModId);
                return store == null ? new List<string>() : new List<string>(store.Data.Keys);
            }
        }
    }
}
