using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using Runeskald.Core;
using Runeskald.Net;
using Runeskald.Pure;

namespace Runeskald.Sync
{
    public enum SyncMode
    {
        /// <summary>The server's value wins on clients; admins can change it from their client and the server saves it.</summary>
        ServerEnforced = 0,
        /// <summary>The server's value wins on clients; only the server's own config file changes it.</summary>
        ServerOnly = 1,
    }

    /// <summary>
    /// Server-to-client config sync for BepInEx config entries.
    /// Server values are applied all-or-nothing, never written into the client's config file, and the client's own
    /// values come back when it leaves the server. Admin edits are checked against the admin list using the connection's
    /// own platform id.
    /// </summary>
    public static class ConfigSync
    {
        private const string SnapshotChannel = "runeskald/config";
        private const string EditChannel = "runeskald/config-edit";
        private const string EditResultChannel = "runeskald/config-edit-result";
        /// <summary>How long an edit made outside the panel (ConfigurationManager) waits for the server's answer.</summary>
        private const float ImplicitEditTimeoutSeconds = 10f;
        /// <summary>The largest edit message (both edit channels).</summary>
        private const int EditMaxBytes = 80 * 1024;

        private static Channel _snapshots;
        private static Channel _edits;
        private static Channel _editResults;
        private static readonly Dictionary<string, ModConfig> Mods = new Dictionary<string, ModConfig>(StringComparer.Ordinal);
        private static readonly List<ModConfig> Order = new List<ModConfig>(); // registration order of Mods
        /// <summary>Client: edits waiting for the server's answer, from RequestEdit and from ConfigurationManager.</summary>
        internal static readonly EditTracker Edits = new EditTracker { CallbackError = e => Log.Error("A config edit answer handler failed: " + e) };

        /// <summary>Every config registered with For(...), in registration order (a copy).</summary>
        public static IList<ModConfig> Configs { get { return new List<ModConfig>(Order).AsReadOnly(); } }

        /// <summary>Client: the server answered an edit (RequestEdit, or a change made in ConfigurationManager while admin).</summary>
        public static event Action<ConfigEditAnswer> EditAnswered;
        private static readonly HashSet<ModConfig> Dirty = new HashSet<ModConfig>();
        internal static bool Applying;
        private static bool _snapshotReceived; // client: the server's snapshot of this session arrived
        private static bool _beforeWorld; // client: it was applied before the game built the world
        private static readonly List<ConfigSnapshot> Held = new List<ConfigSnapshot>(); // client: arrived before this client's own join check
        private static bool _holding;
        private static readonly HashSet<NetPeer> SentFirst = new HashSet<NetPeer>(); // server: clients that got the config before PeerInfo
        private static readonly List<string> Unusable = new List<string>(); // client: server configs that could not be applied, to show once

        /// <summary>Client: whether values are final now (see <see cref="ConfigReadiness.ClientReady"/>).</summary>
        private static bool ClientValuesFinal
        {
            get
            {
                return ConfigReadiness.ClientReady(Compat.ModCompat.IsServerModsKnown,
                    Compat.ModCompat.ServerRunsRuneskald,
                    _snapshotReceived, Session.LocalPlayerHasSpawned);
            }
        }

        /// <summary>The sync handle for a plugin's own config file.</summary>
        public static ModConfig For(BaseUnityPlugin plugin)
        {
            if (plugin == null) throw new ArgumentNullException("plugin");
            return For(plugin.Info.Metadata.GUID, plugin.Config);
        }

        /// <summary>The sync handle for any config file, under a stable id (use your mod GUID, plus a suffix for extra files).</summary>
        public static ModConfig For(string id, ConfigFile file)
        {
            if (string.IsNullOrEmpty(id)) throw new ArgumentException("id is empty");
            if (file == null) throw new ArgumentNullException("file");
            ModConfig mc;
            if (Mods.TryGetValue(id, out mc))
            {
                if (mc.File != file) throw new InvalidOperationException("Config sync id '" + id + "' is already used for another config file");
                return mc;
            }
            mc = new ModConfig(id, file);
            Mods[id] = mc;
            Order.Add(mc);
            // Created mid-session: settle Ready the same way the session start would have.
            if (Session.IsServer) mc.MarkReady();
            else if (Session.IsClient && ClientValuesFinal) mc.MarkReady();
            return mc;
        }

        internal static void InitModule()
        {
            _snapshots = RuneNet.Register(SnapshotChannel, OnSnapshot, new ChannelOptions { Direction = ChannelDirection.ServerToClient });
            _edits = RuneNet.Register(EditChannel, OnEdit, new ChannelOptions { Direction = ChannelDirection.ClientToServer, AdminOnly = true, MaxMessageBytes = EditMaxBytes });
            _editResults = RuneNet.Register(EditResultChannel, OnEditResult, new ChannelOptions { Direction = ChannelDirection.ServerToClient, MaxMessageBytes = EditMaxBytes });
            var specs = new List<PatchSpec>
            {
                PatchSpec.Of(typeof(ZNet), "RPC_PeerInfo", new[] { typeof(ZRpc), typeof(ZPackage) }, PatchKind.Postfix, typeof(ConfigSync), nameof(PeerInfoPostfix)),
                PatchSpec.Of(typeof(ZNet), "SendPeerInfo", new[] { typeof(ZRpc), typeof(string) }, PatchKind.Prefix, typeof(ConfigSync), nameof(SendPeerInfoPrefix)),
                PatchSpec.Of(typeof(ZNet), "OnDestroy", null, PatchKind.Postfix, typeof(ConfigSync), nameof(OnSessionEnd)),
                // Server values live in memory only: any save of a synced mod's file writes the player's own values.
                PatchSpec.Of(typeof(ConfigFile), "Save", Type.EmptyTypes, PatchKind.Prefix, typeof(ConfigSync), nameof(SavePrefix)),
                PatchSpec.Of(typeof(ConfigFile), "Save", Type.EmptyTypes, PatchKind.Finalizer, typeof(ConfigSync), nameof(SaveFinalizer)),
                PatchSpec.Of(typeof(ConfigEntryBase), "GetSerializedValue", Type.EmptyTypes, PatchKind.Postfix, typeof(ConfigSync), nameof(SerializedValuePostfix)),
            };
            if (!Patches.Apply("Sync", specs)) return;
            Compat.ModCompat.ServerModsKnown += OnServerModsKnown;
            RuneNet.PeerDisconnected += p => SentFirst.Remove(p);
        }

        // The synced mod whose file is being saved right now; null outside a save (and for files of unsynced mods).
        [ThreadStatic] private static ModConfig _saving;

        private static void SavePrefix(ConfigFile __instance)
        {
            _saving = null;
            foreach (var mc in Mods.Values) if (mc.File == __instance && mc.HasServerValues) { _saving = mc; break; }
        }

        private static Exception SaveFinalizer(Exception __exception) { _saving = null; return __exception; }

        private static void SerializedValuePostfix(ConfigEntryBase __instance, ref string __result)
        {
            var mc = _saving;
            if (mc == null || __instance.ConfigFile != mc.File) return;
            try { __result = mc.TextToSave(__instance, __result); }
            catch (Exception e) { Log.Error(mc.Id + ": could not keep the player's value of " + __instance.Definition + " in the file: " + e.Message); }
        }

        internal static void OnSessionStarted()
        {
            Dirty.Clear();
            ResetArrival();
            // WhenReady actions registered before the session (a mod's Awake) keep waiting for this session's Ready.
            foreach (var mc in new List<ModConfig>(Mods.Values)) mc.SessionStarted();
            if (!Session.IsServer) return;
            // Single player, host or dedicated server: this process is the authority, its own values are final.
            foreach (var mc in new List<ModConfig>(Mods.Values)) mc.MarkReady();
        }

        private static void OnServerModsKnown()
        {
            if (!Session.IsClient) return;
            // A server without Runeskald sends nothing: the local values are final. A server with Runeskald always sends
            // a snapshot after the handshake (empty when it syncs nothing), and Ready waits for it: a mod's guid alone
            // does not say whether the server syncs its config (mods without [RuneskaldMod] are not announced).
            if (!ClientValuesFinal) return;
            foreach (var mc in new List<ModConfig>(Mods.Values)) mc.MarkReady();
        }

        internal static void OnLocalPlayerSpawned()
        {
            ApplyHeld(); // normally done at the join check
            ShowUnusable();
            // Last resort: a client whose server never sent values for a mod still gets Ready once its player is in the world.
            foreach (var mc in new List<ModConfig>(Mods.Values)) mc.MarkReady();
        }

        /// <summary>
        /// Server: the game accepted a client and is about to answer it. A 1.3.0 client gets every synced value before that
        /// answer, so its world is built with the server's values from the start.
        /// </summary>
        private static void SendPeerInfoPrefix(ZNet __instance, ZRpc rpc)
        {
            if (!__instance.IsServer()) return;
            try
            {
                NetPeer peer = RuneNet.Find(rpc);
                if (peer == null || !peer.Peer.IsReady() || !JoinOrder.ConfigFirst(Compat.ModCompat.ClientRuneskaldVersion(peer))) return;
                _snapshots.Send(peer, new ZPackage(WriteSnapshots(Mods.Values)), immediate: true);
                SentFirst.Add(peer);
            }
            catch (Exception e) { Log.Error("Sending the config before the join answer failed; it is sent after it: " + e); }
        }

        /// <summary>Server: a client finished the game handshake; a client older than 1.3.0 gets every synced value now.</summary>
        private static void PeerInfoPostfix(ZNet __instance, ZRpc rpc)
        {
            if (!__instance.IsServer()) return;
            NetPeer peer = RuneNet.Find(rpc);
            if (peer == null || !peer.Peer.IsReady() || SentFirst.Contains(peer)) return;
            // Always sent, empty too: it tells the client that every value the server syncs has arrived.
            _snapshots.Send(peer, new ZPackage(WriteSnapshots(Mods.Values)), immediate: true);
        }

        internal static int Count { get { return Mods.Count; } }

        internal static void MarkDirty(ModConfig mc) { if (RuneNet.IsServer) Dirty.Add(mc); }

        internal static void Tick()
        {
            // Before the early return: time-outs must end while nothing is dirty, which is almost always.
            Edits.Tick(NetPeer.Now);
            if (Dirty.Count == 0) return;
            var changed = new List<ModConfig>(Dirty);
            Dirty.Clear();
            // Remote clients only: on a host the local player already uses the server's own values.
            if (RuneNet.IsServer && changed.Exists(m => m.Count > 0)) _snapshots.BroadcastToRemote(new ZPackage(WriteSnapshots(changed)));
        }

        /// <summary>
        /// The snapshots of the given mods in one message. A mod whose values cannot be written (too long, too many) is left
        /// out with an error, so one mod never stops the others from syncing.
        /// </summary>
        private static byte[] WriteSnapshots(IEnumerable<ModConfig> mods)
        {
            var good = new List<ConfigSnapshot>();
            foreach (var mc in new List<ModConfig>(mods))
            {
                if (mc.Count == 0) continue;
                try
                {
                    var snap = mc.Snapshot();
                    ConfigCodec.WriteSnapshots(new List<ConfigSnapshot> { snap }); // validates this mod's values alone
                    good.Add(snap);
                }
                catch (Exception e)
                {
                    Log.Error(mc.Id + ": config not synced, its values cannot be sent: " + e.Message);
                }
            }
            return ConfigCodec.WriteSnapshots(good);
        }

        private static void OnSnapshot(NetPeer from, ZPackage pkg)
        {
            List<ConfigSnapshot> snapshots; string error;
            if (!ConfigCodec.TryReadSnapshots(pkg.GetArray(), out snapshots, out error))
            {
                Log.Warn("Unreadable config from the server: " + error);
                return;
            }
            // Sent ahead of the game's answer: hold it until this client's own join check passed, so a refused join changes
            // nothing. Without the join check module nothing would release it, so it applies at once.
            if (!Compat.ModCompat.IsServerModsKnown && !Session.LocalPlayerHasSpawned && Patches.IsActive("Compat"))
            {
                Held.AddRange(snapshots);
                _holding = true;
                return;
            }
            Apply(snapshots);
        }

        /// <summary>Client: applies the config held since before the join check (nothing when none is held). Never throws.</summary>
        internal static void ApplyHeld()
        {
            if (!_holding) return;
            _holding = false;
            var held = new List<ConfigSnapshot>(Held);
            Held.Clear();
            try
            {
                _beforeWorld = !Session.LocalPlayerHasSpawned;
                Apply(held);
                Log.Info("The server's config (" + held.Count + " mods) is in force" + (_beforeWorld ? " before the world is built." : "."));
            }
            catch (Exception e) { Log.Error("Applying the server's config failed: " + e); }
        }

        private static void Apply(List<ConfigSnapshot> snapshots)
        {
            foreach (var s in snapshots)
            {
                ModConfig mc;
                if (!Mods.TryGetValue(s.ModGuid, out mc)) continue;
                string problem = mc.ApplyServer(s);
                if (problem == null) continue;
                Log.Warn(problem + " All current values of this mod stay in force.");
                Unusable.Add(problem);
            }
            if (Session.LocalPlayerHasSpawned) ShowUnusable();
            if (_snapshotReceived) return;
            // The first snapshot carries every synced mod of the server: a mod not in it keeps its local values.
            _snapshotReceived = true;
            foreach (var mc in new List<ModConfig>(Mods.Values)) mc.MarkReady();
        }

        /// <summary>Client: tells the player which mods do not follow the server's config, and why.</summary>
        private static void ShowUnusable()
        {
            if (Unusable.Count == 0) return;
            UI.GameMessages.Center((Unusable.Count == 1 ? "The server's config of 1 mod" : "The server's config of " + Unusable.Count + " mods")
                + " cannot be used here. Details: console (F5) and log.");
            foreach (var line in Unusable) UI.GameMessages.Console("Runeskald: " + line + " Install the server's version of this mod.");
            Unusable.Clear();
        }

        private static void ResetArrival()
        {
            _snapshotReceived = false;
            _beforeWorld = false;
            _holding = false;
            Held.Clear();
            SentFirst.Clear();
            Unusable.Clear();
        }

        private static void OnEdit(NetPeer from, ZPackage pkg)
        {
            string guid; ConfigValue value; string error;
            if (!ConfigCodec.TryReadEdit(pkg.GetArray(), out guid, out value, out error))
            {
                // No answer: the config and entry are unknown.
                Log.Warn("Unreadable config edit from " + from + ": " + error);
                return;
            }
            ModConfig mc;
            string inForce = "";
            ConfigEditResult result = Mods.TryGetValue(guid, out mc) ? mc.ApplyAdminEdit(from, value, out inForce) : ConfigEditResult.UnknownMod;
            // Only the local player and clients whose Runeskald knows the result channel get it: an older client would
            // refuse the unknown channel and stop logging this connection's later refusals.
            if (_editResults == null || !from.IsConnected || !EditResultRules.ShouldSend(from.IsLocal, Compat.ModCompat.ClientRuneskaldVersion(from))) return;
            try
            {
                _editResults.Send(from, new ZPackage(AdminCodec.WriteEditResult(guid, value.Section, value.Key, result, inForce)), immediate: true);
            }
            catch (Exception e) { Log.Warn("Could not answer a config edit of " + guid + ": " + e.Message); }
        }

        private static void OnEditResult(NetPeer from, ZPackage pkg)
        {
            string id, section, key, inForce, error; ConfigEditResult result;
            if (!AdminCodec.TryReadEditResult(pkg.GetArray(), out id, out section, out key, out result, out inForce, out error))
            {
                Log.Warn("Unreadable config edit answer from the server: " + error);
                return;
            }
            int matched = Edits.Answer(EditTracker.Key(id, section, key), result, inForce);
            if (matched < 2 && result != ConfigEditResult.Applied && result != ConfigEditResult.Unchanged)
                Log.Warn("The server refused your change of " + id + " " + section + "/" + key + ": " + result
                    + (string.IsNullOrEmpty(inForce) ? "" : " (value in force: " + inForce + ")") + ".");
            var answer = new ConfigEditAnswer { ConfigId = id, Section = section, Key = key, Result = result, ValueInForce = inForce };
            SafeEvents.Invoke(EditAnswered, answer, "ConfigSync.EditAnswered");
        }

        internal static void SendEdit(ModConfig mc, ConfigValue value) { SendEdit(mc.Id, value); }

        /// <summary>Sends an edit of any synced config by id (the mod need not be installed here).</summary>
        internal static void SendEdit(string configId, ConfigValue value)
        {
            _edits.SendToServer(new ZPackage(ConfigCodec.WriteEdit(configId, value)));
        }

        /// <summary>Client: an edit from ConfigurationManager waits for its answer too, so answers stay matched in order.</summary>
        internal static void TrackImplicitEdit(string configId, ConfigValue value)
        {
            if (RuneNet.ServerPeer == null) return; // nothing is sent
            Edits.Add(EditTracker.Key(configId, value.Section, value.Key), NetPeer.Now, ImplicitEditTimeoutSeconds, null);
        }

        /// <summary>
        /// Client or host: asks the server to set a ServerEnforced entry of any synced config (the mod need not be installed
        /// here). The server checks admin, mode, type and range; exactly one answer comes: onAnswer(result, valueInForce).
        /// Answers at once with NotAdmin, NotConnected or ServerTooOld without sending.
        /// </summary>
        /// <param name="configId">The config's sync id (the id given to For; usually the mod's GUID).</param>
        /// <param name="section">The entry's section.</param>
        /// <param name="key">The entry's key.</param>
        /// <param name="value">The new value as config text (as in the .cfg file).</param>
        /// <param name="onAnswer">Runs once with the result and the value in force on the server (null when unknown).</param>
        /// <param name="timeoutSeconds">How long to wait before answering NoAnswer.</param>
        public static void RequestEdit(string configId, string section, string key, string value, Action<ConfigEditResult, string> onAnswer = null, float timeoutSeconds = 10f)
        {
            if (string.IsNullOrEmpty(configId)) throw new ArgumentException("configId is empty");
            if (key == null) throw new ArgumentNullException("key");
            var features = Admin.AdminQueries.CurrentFeatures();
            if (!features.Edit || _edits == null)
            {
                var refusal = features.Edit ? ConfigEditResult.NotConnected : features.EditRefusal;
                if (onAnswer != null)
                {
                    try { onAnswer(refusal, null); }
                    catch (Exception e) { Log.Error("A config edit answer handler failed: " + e); }
                }
                return;
            }
            var cv = new ConfigValue(section ?? "", key, value ?? "");
            byte[] bytes = ConfigCodec.WriteEdit(configId, cv); // throws on names over 512 bytes before anything waits
            // The channel refuses larger edits by throwing in SendToServer; refuse here, before the edit waits for an answer
            // that would then come as a second, NoAnswer, callback.
            if (bytes.Length > EditMaxBytes) throw new ArgumentException("The edit of " + configId + " " + cv.Section + "/" + key + " is " + bytes.Length + " bytes, over the " + EditMaxBytes + " byte limit", "value");
            if (RuneNet.ServerPeer == null)
            {
                if (onAnswer != null)
                {
                    try { onAnswer(ConfigEditResult.NotConnected, null); }
                    catch (Exception e) { Log.Error("A config edit answer handler failed: " + e); }
                }
                return;
            }
            Edits.Add(EditTracker.Key(configId, cv.Section, cv.Key), NetPeer.Now, timeoutSeconds, onAnswer);
            _edits.SendToServer(new ZPackage(bytes));
        }

        /// <summary>Every synced config of this process as the server sees it (the server's answer to a config view request).</summary>
        internal static ConfigView BuildView()
        {
            var v = new ConfigView();
            foreach (var mc in new List<ModConfig>(Order)) v.Mods.Add(mc.DescribeView(false));
            return v;
        }

        /// <summary>This game's own synced configs: on a client the server's values where they are in force, read-only in the panel.</summary>
        internal static ConfigView BuildLocalView()
        {
            var v = new ConfigView();
            foreach (var mc in new List<ModConfig>(Order)) v.Mods.Add(mc.DescribeView(true));
            return v;
        }

        /// <summary>The config sync part of the support report.</summary>
        internal static void DescribeForReport(ReportDocument d)
        {
            d.Line("Synced configs", Order.Count);
            if (Session.IsClient)
                d.Line("Server config", !_snapshotReceived ? "none received" : _beforeWorld ? "in force before the world was built" : "in force after the join");
            foreach (var mc in new List<ModConfig>(Order))
            {
                d.Line("  " + mc.Id + ": ready " + mc.IsReady + ", server values " + mc.UsingServerValues + ", locked " + mc.IsLocked + ", entries " + mc.Count);
                var view = mc.DescribeView(true);
                foreach (var e in view.Entries)
                {
                    string mode = e.SyncedValue ? "value" : (e.ServerOnly ? "ServerOnly" : "ServerEnforced");
                    string local = ReportText.ShowValue(e.Kind, e.LocalValue);
                    string server = e.HasServerValue ? ReportText.ShowValue(e.Kind, e.Value) : "(none)";
                    string inForce = RuneNet.IsServer ? "server (this game)" : (e.HasServerValue && mc.IsLocked ? "server" : "local");
                    d.Line("    " + (e.SyncedValue ? e.Key : e.Section + "/" + e.Key) + " [" + mode + "] local " + local + ", server " + server + ", in force: " + inForce);
                }
            }
        }

        private static void OnSessionEnd()
        {
            Edits.Reset(ConfigEditResult.Ended);
            Dirty.Clear();
            ResetArrival();
            // A copy: restoring a value runs every SettingChanged handler, and another mod's handler may add a ModConfig.
            foreach (var mc in new List<ModConfig>(Mods.Values)) { mc.RestoreLocal(); mc.SessionEnded(); }
        }
    }

    /// <summary>Synced entries of one config file.</summary>
    public sealed class ModConfig
    {
        private sealed class Item
        {
            public ConfigEntryBase Entry;
            public SyncMode Mode;
            public string ServerValue;
            public bool HasLocal;
            public object LocalValue;
            public List<KeyValuePair<object, MemberInfo>> ReadOnlyFlags;
            public List<object> ReadOnlyOriginal;
        }

        public readonly string Id;
        public readonly ConfigFile File;
        private readonly Dictionary<ConfigDefinition, Item> _items = new Dictionary<ConfigDefinition, Item>();
        internal const string ValueSection = "\u0001value";
        private readonly Dictionary<string, SyncedValueBase> _values = new Dictionary<string, SyncedValueBase>(StringComparer.Ordinal);
        private ConfigEntry<bool> _lock;
        private bool _serverLocked;
        private bool _hasServerValues;
        private readonly ReadyGate _gate = new ReadyGate();

        /// <summary>Client: server values were applied (argument: true for the first snapshot of the session).</summary>
        public event Action<bool> Synchronized;

        /// <summary>
        /// Fired once per session when the values to use are final: at session start on single player, a host and a
        /// dedicated server; on a client when the server's values arrived, or when the server does not sync this mod.
        /// </summary>
        public event Action Ready;

        /// <summary>True after <see cref="Ready"/> fired in this session.</summary>
        public bool IsReady { get { return _gate.IsReady; } }

        /// <summary>
        /// Runs <paramref name="action"/> now if the values are final, otherwise once they are. Called before a session
        /// (for example in Awake), it waits for the next session's Ready; actions still waiting when a session ends are dropped.
        /// </summary>
        public void WhenReady(Action action)
        {
            if (action == null) throw new ArgumentNullException("action");
            if (!_gate.TryQueue(action)) SafeEvents.Invoke(action, "ModConfig.WhenReady(" + Id + ")");
        }

        internal void MarkReady()
        {
            var pending = _gate.MarkReady();
            if (pending == null) return;
            foreach (var a in pending) SafeEvents.Invoke(a, "ModConfig.WhenReady(" + Id + ")");
            SafeEvents.Invoke(Ready, "ModConfig.Ready(" + Id + ")");
        }

        internal void SessionStarted() { _gate.SessionStarted(); }
        internal void SessionEnded() { _gate.SessionEnded(); }

        internal ModConfig(string id, ConfigFile file)
        {
            Id = id;
            File = file;
            File.SettingChanged += OnSettingChanged;
        }

        internal int Count { get { return _items.Count + _values.Count; } }

        /// <summary>
        /// A synced value that is not a config entry (a list, a computed setting, server state). The server sets
        /// <see cref="SyncedValue{T}.Value"/> and every client gets it; T is any type BepInEx config can store.
        /// </summary>
        public SyncedValue<T> AddValue<T>(string name, T defaultValue)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("name is empty");
            if (!TomlTypeConverter.CanConvert(typeof(T))) throw new ArgumentException(typeof(T).Name + " cannot be synced; use a type BepInEx config supports");
            SyncedValueBase existing;
            if (_values.TryGetValue(name, out existing))
            {
                var same = existing as SyncedValue<T>;
                if (same == null) throw new InvalidOperationException("Synced value '" + name + "' of " + Id + " already exists with another type");
                return same;
            }
            var v = new SyncedValue<T>(this, name, defaultValue);
            _values[name] = v;
            ConfigSync.MarkDirty(this);
            return v;
        }

        internal void ValueChanged() { ConfigSync.MarkDirty(this); }

        /// <summary>True on a client while the server's values are in force.</summary>
        public bool UsingServerValues { get { return _hasServerValues; } }

        /// <summary>Whether synced values are currently locked to the server's (always true without a lock entry).</summary>
        public bool IsLocked { get { return _hasServerValues ? _serverLocked : (_lock == null || _lock.Value); } }

        public ModConfig Add(ConfigEntryBase entry, SyncMode mode = SyncMode.ServerEnforced)
        {
            if (entry == null) throw new ArgumentNullException("entry");
            if (entry.ConfigFile != File) throw new ArgumentException(entry.Definition + " belongs to another config file");
            if (!_items.ContainsKey(entry.Definition))
            {
                _items[entry.Definition] = new Item { Entry = entry, Mode = mode };
                ConfigSync.MarkDirty(this);
            }
            return this;
        }

        /// <summary>Adds every entry of the file whose description tags carry IsAdminOnly = true (ConfigurationManager attributes), for easy migration.</summary>
        public ModConfig AddAdminOnlyTagged(SyncMode mode = SyncMode.ServerEnforced)
        {
            foreach (var key in File.Keys)
            {
                var entry = File[key];
                if (entry != null && TagFlag(entry, "IsAdminOnly")) Add(entry, mode);
            }
            return this;
        }

        /// <summary>
        /// A server-side switch: when its value is false, clients keep their own values for this file's synced entries.
        /// Without one, synced entries are always locked.
        /// </summary>
        public ModConfig SetLockEntry(ConfigEntry<bool> lockEntry)
        {
            _lock = lockEntry;
            if (lockEntry != null) Add(lockEntry, SyncMode.ServerOnly);
            return this;
        }

        internal ConfigSnapshot Snapshot()
        {
            var s = new ConfigSnapshot { ModGuid = Id, Locked = _lock == null || _lock.Value };
            foreach (var it in _items.Values)
                s.Values.Add(new ConfigValue(it.Entry.Definition.Section, it.Entry.Definition.Key, TomlTypeConverter.ConvertToString(it.Entry.BoxedValue, it.Entry.SettingType)));
            foreach (var v in _values.Values) s.Values.Add(new ConfigValue(ValueSection, v.Name, v.Serialize()));
            return s;
        }

        /// <summary>Client: puts the server's values in force; returns null, or why none of them could be used.</summary>
        internal string ApplyServer(ConfigSnapshot s)
        {
            // Validate every value first; apply nothing if any is bad, so a client never runs a half-synced setup.
            var parsed = new List<KeyValuePair<Item, object>>();
            var parsedValues = new List<KeyValuePair<SyncedValueBase, object>>();
            foreach (var v in s.Values)
            {
                if (v.Section == ValueSection)
                {
                    SyncedValueBase sv;
                    if (!_values.TryGetValue(v.Key, out sv)) continue;
                    object pv;
                    if (!sv.TryParse(v.Value, out pv)) return Id + ": the server's synced value '" + v.Key + "' is not a " + sv.ValueType.Name + ".";
                    parsedValues.Add(new KeyValuePair<SyncedValueBase, object>(sv, pv));
                    continue;
                }
                Item it;
                if (!_items.TryGetValue(new ConfigDefinition(v.Section, v.Key), out it)) continue; // the server's newer mod version may have more entries
                object value;
                try { value = TomlTypeConverter.ConvertToValue(v.Value, it.Entry.SettingType); }
                catch (Exception e) { return Id + ": the server's value of " + v.Section + "/" + v.Key + " is not a " + it.Entry.SettingType.Name + " (" + e.Message + ")."; }
                var acceptable = it.Entry.Description != null ? it.Entry.Description.AcceptableValues : null;
                if (acceptable != null && !acceptable.IsValid(value))
                    return Id + ": the server's value '" + v.Value + "' of " + v.Section + "/" + v.Key + " is outside the range your version allows.";
                parsed.Add(new KeyValuePair<Item, object>(it, value));
            }

            bool first = !_hasServerValues;
            bool save = File.SaveOnConfigSet;
            ConfigSync.Applying = true;
            File.SaveOnConfigSet = false; // server values never reach the client's file
            try
            {
                _serverLocked = s.Locked;
                foreach (var kv in parsed)
                {
                    Item it = kv.Key;
                    if (!it.HasLocal) { it.LocalValue = it.Entry.BoxedValue; it.HasLocal = true; }
                    it.ServerValue = TomlTypeConverter.ConvertToString(kv.Value, it.Entry.SettingType);
                    if (_serverLocked || it.Entry == _lock) it.Entry.BoxedValue = kv.Value;
                    else it.Entry.BoxedValue = it.LocalValue; // unlocked: the player's own value
                    SetReadOnly(it, _serverLocked && it.Entry != _lock);
                }
                _hasServerValues = true;
            }
            finally
            {
                File.SaveOnConfigSet = save;
                ConfigSync.Applying = false;
            }
            foreach (var kv in parsedValues) kv.Key.ApplyServer(kv.Value);
            SafeEvents.Invoke(Synchronized, first, "ModConfig.Synchronized(" + Id + ")");
            MarkReady();
            return null;
        }

        /// <summary>Server: applies an admin's edit; returns the verdict and the value in force afterwards.</summary>
        internal ConfigEditResult ApplyAdminEdit(NetPeer from, ConfigValue v, out string inForce)
        {
            inForce = "";
            Item it = null;
            bool known = v.Section != ValueSection && v.Section != null && v.Key != null && _items.TryGetValue(new ConfigDefinition(v.Section, v.Key), out it);
            if (!known) return ConfigEditRules.Decide(false, false, false, false, false);
            inForce = CurrentText(it);
            bool serverOnly = it.Mode != SyncMode.ServerEnforced;
            object value = null;
            bool parsed = false, inRange = false, equal = false;
            if (!serverOnly)
            {
                try { value = TomlTypeConverter.ConvertToValue(v.Value, it.Entry.SettingType); parsed = value != null; }
                catch (Exception) { parsed = false; }
                if (parsed)
                {
                    var acceptable = it.Entry.Description != null ? it.Entry.Description.AcceptableValues : null;
                    inRange = acceptable == null || acceptable.IsValid(value);
                    equal = string.Equals(TomlTypeConverter.ConvertToString(value, it.Entry.SettingType), inForce, StringComparison.Ordinal);
                }
            }
            var result = ConfigEditRules.Decide(true, serverOnly, parsed, inRange, equal);
            switch (result)
            {
                case ConfigEditResult.ServerOnly:
                    Log.Warn(Id + ": " + from + " tried to change server-only " + v.Section + "/" + v.Key + "; refused.");
                    break;
                case ConfigEditResult.BadValue:
                    Log.Warn(Id + ": bad value for " + v.Section + "/" + v.Key + " from " + from + "; refused.");
                    break;
                case ConfigEditResult.OutOfRange:
                    Log.Warn(Id + ": out-of-range value for " + v.Section + "/" + v.Key + " from " + from + "; refused.");
                    break;
                case ConfigEditResult.Applied:
                    Log.Info(Id + ": admin " + from + " set " + v.Section + "/" + v.Key + " = " + v.Value);
                    it.Entry.BoxedValue = value; // saved to the server's file and broadcast through SettingChanged
                    inForce = CurrentText(it);
                    break;
            }
            return result;
        }

        private static string CurrentText(Item it)
        {
            try { return TomlTypeConverter.ConvertToString(it.Entry.BoxedValue, it.Entry.SettingType); }
            catch (Exception) { return ""; }
        }

        /// <summary>The synced entries (lock entry included) with their mode and, on a client, the server's value.</summary>
        public IList<SyncedEntryInfo> Entries
        {
            get
            {
                var list = new List<SyncedEntryInfo>(_items.Count);
                foreach (var it in _items.Values)
                    list.Add(new SyncedEntryInfo { Entry = it.Entry, Mode = it.Mode, ServerValue = it.ServerValue, IsLockEntry = it.Entry == _lock });
                return list.AsReadOnly();
            }
        }

        /// <summary>
        /// This config for the admin panel and the report. <paramref name="local"/>: the client's own view (the server's value
        /// where it is in force, the player's own value kept aside); otherwise the server's view of its values.
        /// </summary>
        internal ConfigViewMod DescribeView(bool local)
        {
            var m = new ConfigViewMod { Id = Id, Locked = IsLocked, HasLockEntry = _lock != null };
            m.SyncedByServer = !local || RuneNet.IsServer || _hasServerValues;
            foreach (var it in _items.Values)
            {
                ConfigViewEntry e;
                try { e = ConfigEntryView.Describe(it.Entry, it.Mode == SyncMode.ServerOnly); }
                catch (Exception ex) { Log.Warn(Id + ": could not describe " + it.Entry.Definition + ": " + ex.Message); continue; }
                if (local)
                {
                    e.LocalValue = it.HasLocal ? ToText(it.LocalValue, it.Entry.SettingType) : e.Value;
                    e.HasServerValue = it.ServerValue != null || RuneNet.IsServer;
                    if (it.ServerValue != null) e.Value = it.ServerValue;
                }
                m.Entries.Add(e);
            }
            foreach (var v in _values.Values)
            {
                string text;
                try { text = v.Serialize(); } catch (Exception) { text = ""; }
                var e = new ConfigViewEntry { Section = "", Key = v.Name, SyncedValue = true, Kind = ConfigEntryView.KindOf(v.ValueType), TypeName = v.ValueType.Name, Value = text, DefaultValue = "" };
                if (local) { e.LocalValue = text; e.HasServerValue = v.HasServerValue || RuneNet.IsServer; }
                m.Entries.Add(e);
            }
            return m;
        }

        private static string ToText(object value, Type type)
        {
            try { return TomlTypeConverter.ConvertToString(value, type); }
            catch (Exception) { return ""; }
        }

        private void OnSettingChanged(object sender, SettingChangedEventArgs e)
        {
            if (ConfigSync.Applying || e == null || e.ChangedSetting == null) return;
            Item it;
            if (!_items.TryGetValue(e.ChangedSetting.Definition, out it)) return;

            if (RuneNet.IsServer) { ConfigSync.MarkDirty(this); return; }
            if (!_hasServerValues) return;
            if (it.Entry != _lock && (!_serverLocked || it.ServerValue == null))
            {
                // The player's own value is in force (the lock entry itself always follows the server): remember the
                // change, so leaving the server keeps it.
                if (it.HasLocal) it.LocalValue = it.Entry.BoxedValue;
                return;
            }

            // A local change on a client while the server's value is in force.
            string wanted = TomlTypeConverter.ConvertToString(it.Entry.BoxedValue, it.Entry.SettingType);
            if (it.Mode == SyncMode.ServerEnforced && ZNet.instance != null && ZNet.instance.LocalPlayerIsAdminOrHost())
            {
                var edit = new ConfigValue(it.Entry.Definition.Section, it.Entry.Definition.Key, wanted);
                ConfigSync.TrackImplicitEdit(Id, edit);
                ConfigSync.SendEdit(this, edit);
            }
            else
                Log.Info(Id + ": " + it.Entry.Definition + " is set by the server; local change undone.");

            // Show the server's value until the server echoes the edit back.
            bool save = File.SaveOnConfigSet;
            ConfigSync.Applying = true;
            File.SaveOnConfigSet = false;
            try { it.Entry.BoxedValue = TomlTypeConverter.ConvertToValue(it.ServerValue, it.Entry.SettingType); }
            finally { File.SaveOnConfigSet = save; ConfigSync.Applying = false; }
        }

        internal bool HasServerValues { get { return _hasServerValues; } }

        /// <summary>The text a save writes for <paramref name="entry"/>: the player's own value while server values are applied.</summary>
        internal string TextToSave(ConfigEntryBase entry, string inForce)
        {
            Item it;
            if (!_items.TryGetValue(entry.Definition, out it) || it.Entry != entry) return inForce;
            string local = it.HasLocal ? TomlTypeConverter.ConvertToString(it.LocalValue, entry.SettingType) : null;
            return ConfigSaveRules.TextToSave(inForce, _hasServerValues, it.HasLocal, local);
        }

        internal void RestoreLocal()
        {
            if (!_hasServerValues) return;
            bool save = File.SaveOnConfigSet;
            ConfigSync.Applying = true;
            File.SaveOnConfigSet = false;
            try
            {
                foreach (var it in _items.Values)
                {
                    if (it.HasLocal) it.Entry.BoxedValue = it.LocalValue;
                    SetReadOnly(it, false);
                    it.HasLocal = false;
                    it.LocalValue = null;
                    it.ServerValue = null;
                }
            }
            finally { File.SaveOnConfigSet = save; ConfigSync.Applying = false; }
            foreach (var v in _values.Values) v.RestoreLocal();
            _hasServerValues = false;
            _serverLocked = false;
        }

        /// <summary>Sets ReadOnly on the entry's ConfigurationManager tag objects, remembering and later restoring the mod's own value.</summary>
        private static void SetReadOnly(Item it, bool readOnly)
        {
            if (readOnly)
            {
                if (it.ReadOnlyFlags != null) return;
                it.ReadOnlyFlags = new List<KeyValuePair<object, MemberInfo>>();
                it.ReadOnlyOriginal = new List<object>();
                var tags = it.Entry.Description != null ? it.Entry.Description.Tags : null;
                if (tags == null) return;
                foreach (var tag in tags)
                {
                    if (tag == null) continue;
                    MemberInfo m = (MemberInfo)tag.GetType().GetField("ReadOnly") ?? tag.GetType().GetProperty("ReadOnly");
                    if (m == null) continue;
                    Type t = m is FieldInfo ? ((FieldInfo)m).FieldType : ((PropertyInfo)m).PropertyType;
                    if (t != typeof(bool) && t != typeof(bool?)) continue;
                    it.ReadOnlyFlags.Add(new KeyValuePair<object, MemberInfo>(tag, m));
                    it.ReadOnlyOriginal.Add(Get(tag, m));
                    Set(tag, m, true);
                }
                return;
            }
            if (it.ReadOnlyFlags == null) return;
            for (int i = 0; i < it.ReadOnlyFlags.Count; i++) Set(it.ReadOnlyFlags[i].Key, it.ReadOnlyFlags[i].Value, it.ReadOnlyOriginal[i]);
            it.ReadOnlyFlags = null;
            it.ReadOnlyOriginal = null;
        }

        private static object Get(object o, MemberInfo m) { return m is FieldInfo ? ((FieldInfo)m).GetValue(o) : ((PropertyInfo)m).GetValue(o, null); }

        private static void Set(object o, MemberInfo m, object v)
        {
            try
            {
                if (m is FieldInfo) ((FieldInfo)m).SetValue(o, v);
                else if (((PropertyInfo)m).CanWrite) ((PropertyInfo)m).SetValue(o, v, null);
            }
            catch (Exception e) { Log.Debug("Could not set ReadOnly on a config tag: " + e.Message); }
        }

        private static bool TagFlag(ConfigEntryBase entry, string name)
        {
            var tags = entry.Description != null ? entry.Description.Tags : null;
            if (tags == null) return false;
            foreach (var tag in tags)
            {
                if (tag == null) continue;
                var f = tag.GetType().GetField(name);
                object v = f != null ? f.GetValue(tag) : null;
                if (v == null) { var p = tag.GetType().GetProperty(name); if (p != null) v = p.GetValue(tag, null); }
                if (v is bool && (bool)v) return true;
            }
            return false;
        }
    }
}

namespace Runeskald.Sync
{
    /// <summary>Base of <see cref="SyncedValue{T}"/>.</summary>
    public abstract class SyncedValueBase
    {
        internal readonly ModConfig Owner;
        public readonly string Name;
        internal SyncedValueBase(ModConfig owner, string name) { Owner = owner; Name = name; }
        public abstract Type ValueType { get; }
        internal abstract string Serialize();
        internal abstract bool TryParse(string text, out object value);
        internal abstract void ApplyServer(object value);
        internal abstract void RestoreLocal();
        internal abstract bool HasServerValue { get; }
    }

    /// <summary>
    /// A value the server owns and every client receives. On single player and a host it is simply the local value.
    /// On a client, setting it is refused while the server's value is in force.
    /// </summary>
    public sealed class SyncedValue<T> : SyncedValueBase
    {
        private T _local;
        private T _server;
        private bool _hasServer;

        /// <summary>Fired when <see cref="Value"/> changes (set on the server, or a new value from the server on a client).</summary>
        public event Action<T> Changed;

        internal SyncedValue(ModConfig owner, string name, T defaultValue) : base(owner, name) { _local = defaultValue; }

        public override Type ValueType { get { return typeof(T); } }

        /// <summary>True on a client while the server's value is in force.</summary>
        public bool UsingServerValue { get { return _hasServer; } }

        public T Value
        {
            get { return _hasServer ? _server : _local; }
            set
            {
                if (_hasServer)
                {
                    Log.WarnOnce("svset:" + Owner.Id + ":" + Name, Owner.Id + ": synced value '" + Name + "' is set by the server; a client cannot change it.");
                    return;
                }
                if (Equals(_local, value)) return;
                _local = value;
                Owner.ValueChanged();
                SafeEvents.Invoke(Changed, value, "SyncedValue.Changed(" + Owner.Id + "/" + Name + ")");
            }
        }

        internal override string Serialize() { return TomlTypeConverter.ConvertToString(Value, typeof(T)); }

        internal override bool TryParse(string text, out object value)
        {
            try { value = TomlTypeConverter.ConvertToValue(text, typeof(T)); return true; }
            catch (Exception) { value = null; return false; }
        }

        internal override void ApplyServer(object value)
        {
            T v = (T)value;
            bool changed = !_hasServer ? !Equals(_local, v) : !Equals(_server, v);
            _server = v;
            _hasServer = true;
            if (changed) SafeEvents.Invoke(Changed, v, "SyncedValue.Changed(" + Owner.Id + "/" + Name + ")");
        }

        internal override bool HasServerValue { get { return _hasServer; } }

        internal override void RestoreLocal()
        {
            if (!_hasServer) return;
            bool changed = !Equals(_server, _local);
            _hasServer = false;
            _server = default(T);
            if (changed) SafeEvents.Invoke(Changed, _local, "SyncedValue.Changed(" + Owner.Id + "/" + Name + ")");
        }
    }
}

namespace Runeskald.Sync
{
    /// <summary>The server's answer to one config edit (see <see cref="ConfigSync.EditAnswered"/>).</summary>
    public sealed class ConfigEditAnswer
    {
        /// <summary>The config's sync id (usually the mod's GUID).</summary>
        public string ConfigId;
        /// <summary>The entry's section.</summary>
        public string Section;
        /// <summary>The entry's key.</summary>
        public string Key;
        /// <summary>The value in force on the server after the edit (empty when unknown).</summary>
        public string ValueInForce;
        /// <summary>What the server did.</summary>
        public ConfigEditResult Result;
    }

    /// <summary>One synced entry of a <see cref="ModConfig"/> (see <see cref="ModConfig.Entries"/>).</summary>
    public sealed class SyncedEntryInfo
    {
        /// <summary>The config entry.</summary>
        public ConfigEntryBase Entry;
        /// <summary>How the entry is synced.</summary>
        public SyncMode Mode;
        /// <summary>Client: the server's value as config text; null when no server value is applied.</summary>
        public string ServerValue;
        /// <summary>True for the config's lock entry (see <see cref="ModConfig.SetLockEntry"/>).</summary>
        public bool IsLockEntry;
    }

    /// <summary>Describes a BepInEx config entry for the admin panel: kind, options, range and texts.</summary>
    internal static class ConfigEntryView
    {
        internal static ConfigViewEntry Describe(ConfigEntryBase entry, bool serverOnly)
        {
            Type type = entry.SettingType;
            var e = new ConfigViewEntry
            {
                Section = entry.Definition.Section,
                Key = entry.Definition.Key,
                ServerOnly = serverOnly,
                Kind = KindOf(type),
                TypeName = type.Name,
                Value = Text(entry.BoxedValue, type),
                DefaultValue = Text(entry.DefaultValue, type),
            };
            var description = entry.Description;
            if (description != null)
            {
                e.Description = description.Description ?? "";
                var acceptable = description.AcceptableValues;
                if (acceptable != null)
                {
                    try { e.Acceptable = (acceptable.ToDescriptionString() ?? "").Trim(); } catch (Exception) { e.Acceptable = ""; }
                    Type at = acceptable.GetType();
                    if (at.IsGenericType && at.GetGenericTypeDefinition() == typeof(AcceptableValueRange<>))
                    {
                        e.Min = Invariant(at.GetProperty("MinValue").GetValue(acceptable, null));
                        e.Max = Invariant(at.GetProperty("MaxValue").GetValue(acceptable, null));
                    }
                    else if (at.IsGenericType && at.GetGenericTypeDefinition() == typeof(AcceptableValueList<>))
                    {
                        var values = at.GetProperty("AcceptableValues").GetValue(acceptable, null) as Array;
                        if (values != null)
                        {
                            e.Kind = ConfigValueKind.Choice;
                            e.Options.Clear();
                            foreach (var o in values) e.Options.Add(Text(o, type));
                        }
                    }
                }
            }
            if (e.Kind == ConfigValueKind.Choice && e.Options.Count == 0 && type.IsEnum) e.Options.AddRange(Enum.GetNames(type));
            return e;
        }

        internal static ConfigValueKind KindOf(Type type)
        {
            if (type == typeof(bool)) return ConfigValueKind.Bool;
            if (type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte)
                || type == typeof(uint) || type == typeof(ulong) || type == typeof(ushort) || type == typeof(sbyte)) return ConfigValueKind.Integer;
            if (type == typeof(float) || type == typeof(double) || type == typeof(decimal)) return ConfigValueKind.Decimal;
            if (type.IsEnum) return Attribute.IsDefined(type, typeof(FlagsAttribute)) ? ConfigValueKind.Other : ConfigValueKind.Choice;
            if (type == typeof(string)) return ConfigValueKind.Text;
            return ConfigValueKind.Other;
        }

        private static string Text(object value, Type type)
        {
            try { return TomlTypeConverter.ConvertToString(value, type) ?? ""; }
            catch (Exception) { return value == null ? "" : value.ToString(); }
        }

        private static string Invariant(object value)
        {
            return value == null ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
