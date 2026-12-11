using System;
using System.Collections.Generic;

namespace Runeskald.Pure
{
    /// <summary>
    /// "Run this once the values are final" for one session. Actions queued before a session (for example in a mod's
    /// Awake) wait for that session's Ready; actions still waiting when a session ends are dropped with it.
    /// </summary>
    public sealed class ReadyGate
    {
        private readonly List<Action> _pending = new List<Action>();
        private bool _ready;

        public bool IsReady { get { return _ready; } }
        public int PendingCount { get { return _pending.Count; } }

        /// <summary>Queues <paramref name="action"/> and returns true, or returns false when already ready (run it now).</summary>
        public bool TryQueue(Action action)
        {
            if (action == null) throw new ArgumentNullException("action");
            if (_ready) return false;
            _pending.Add(action);
            return true;
        }

        /// <summary>Marks ready. Returns the queued actions to run, in order, or null when it was ready already.</summary>
        public List<Action> MarkReady()
        {
            if (_ready) return null;
            _ready = true;
            var run = new List<Action>(_pending);
            _pending.Clear();
            return run;
        }

        /// <summary>A session starts: values are not final yet; actions queued before it keep waiting for it.</summary>
        public void SessionStarted() { _ready = false; }

        /// <summary>A session ends: not ready, and actions that waited for it are dropped.</summary>
        public void SessionEnded() { _ready = false; _pending.Clear(); }
    }

    public static class ConfigReadiness
    {
        /// <summary>
        /// Client side: whether a mod's synced values are final. They are when the server's snapshot arrived (a server with
        /// Runeskald always sends one after the handshake, empty when it syncs nothing), when the server is known to run
        /// no Runeskald at all (nothing will arrive), or, as the last resort, once the local player spawned.
        /// </summary>
        public static bool ClientReady(bool serverModsKnown, bool serverHasRuneskald, bool snapshotReceived, bool playerSpawned)
        {
            if (snapshotReceived || playerSpawned) return true;
            return serverModsKnown && !serverHasRuneskald;
        }
    }

    public enum CommandAdmission
    {
        /// <summary>Another mod already registered this name.</summary>
        RefusedDuplicate,
        /// <summary>The game's command table is not filled yet: keep it and check when it is.</summary>
        Queued,
        /// <summary>Create the command now.</summary>
        Accept,
        /// <summary>The game already has a command with this name.</summary>
        RefusedGame,
    }

    public static class CommandAdmissionRules
    {
        /// <summary>
        /// Whether a mod command may be created. The game fills its command table on the first Terminal.Awake, after
        /// plugins load, so a name can only be checked against the game's own commands once that table exists.
        /// </summary>
        public static CommandAdmission Admit(string name, bool takenByMod, bool gameTableReady, Func<string, bool> gameHas)
        {
            if (takenByMod) return CommandAdmission.RefusedDuplicate;
            if (!gameTableReady) return CommandAdmission.Queued;
            return gameHas != null && gameHas(name) ? CommandAdmission.RefusedGame : CommandAdmission.Accept;
        }
    }

    public enum KvLoadStatus
    {
        /// <summary>No file yet: start empty.</summary>
        Missing,
        Loaded,
        /// <summary>The file exists but is not valid data: it is kept as a copy and the store starts empty.</summary>
        Unreadable,
        /// <summary>The file could not be read at all (locked, no access): the store refuses writes so it never replaces it.</summary>
        ReadFailed,
    }

    /// <summary>The key/value data of one mod in one world.</summary>
    public sealed class KvStore
    {
        public readonly Dictionary<string, string> Data = new Dictionary<string, string>(StringComparer.Ordinal);
        public bool Dirty;
        /// <summary>True when the world's file could not be read: writing would destroy data we never saw.</summary>
        public bool WriteBlocked;
    }

    /// <summary>
    /// The open stores of the current world. A store is loaded the first time it is asked for while a world exists,
    /// never earlier, so a handle taken before the world loaded (or kept from an earlier session) reads and writes
    /// the right world's data and never saves an empty store over a file it did not read.
    /// </summary>
    public sealed class WorldStores
    {
        public delegate KvLoadStatus Loader(string modId, out Dictionary<string, string> data);

        private readonly Dictionary<string, KvStore> _open = new Dictionary<string, KvStore>(StringComparer.Ordinal);
        private long _world;

        /// <summary>The world the open stores belong to (0 when none).</summary>
        public long World { get { return _world; } }

        /// <summary>True when <paramref name="worldUid"/> differs from the world of the open stores (save those first, then <see cref="Reset"/>).</summary>
        public bool IsOtherWorld(long worldUid) { return _world != 0 && worldUid != _world; }

        /// <summary>The store of a mod in <paramref name="worldUid"/>, loading it on first use.</summary>
        public KvStore Open(long worldUid, string modId, Loader load)
        {
            if (worldUid == 0) throw new ArgumentException("No world");
            if (string.IsNullOrEmpty(modId)) throw new ArgumentException("modId is empty");
            if (load == null) throw new ArgumentNullException("load");
            if (_world != worldUid) { _open.Clear(); _world = worldUid; }
            KvStore s;
            if (_open.TryGetValue(modId, out s)) return s;
            s = new KvStore();
            Dictionary<string, string> data;
            KvLoadStatus status = load(modId, out data);
            if (status == KvLoadStatus.Loaded && data != null) foreach (var kv in data) s.Data[kv.Key] = kv.Value;
            if (status == KvLoadStatus.ReadFailed) s.WriteBlocked = true;
            _open[modId] = s;
            return s;
        }

        /// <summary>The open stores that have unsaved changes and may be written.</summary>
        public List<KeyValuePair<string, KvStore>> ToSave()
        {
            var list = new List<KeyValuePair<string, KvStore>>();
            foreach (var kv in _open) if (kv.Value.Dirty && !kv.Value.WriteBlocked) list.Add(kv);
            return list;
        }

        public void Reset() { _open.Clear(); _world = 0; }
    }
}
