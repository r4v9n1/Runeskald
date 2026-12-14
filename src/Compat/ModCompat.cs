using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using Runeskald.Content;
using Runeskald.Core;
using Runeskald.Net;
using Runeskald.Pure;
using Runeskald.UI;
using UnityEngine;

namespace Runeskald.Compat
{
    /// <summary>
    /// Put this on your BepInPlugin class to have Runeskald check, at join time, that server and client have compatible versions.
    /// Example: [RuneskaldMod(ModRequirement.EveryoneMustHave, VersionMatch.Minor)]
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class RuneskaldModAttribute : Attribute
    {
        public ModRequirement Requirement { get; private set; }
        public VersionMatch VersionRule { get; private set; }
        /// <summary>Optional lowest version of this mod accepted on the other side, e.g. "1.2.0".</summary>
        public string MinimumOtherVersion { get; set; }
        /// <summary>
        /// Optional package id "Namespace-Name" (e.g. "R4V9N1-InventoryLink"), used for download links when a join
        /// is refused. When unset, Runeskald reads it from the mod manager's install folder (&lt;Namespace&gt;-&lt;Name&gt;/manifest.json);
        /// an invalid value is logged and ignored.
        /// </summary>
        public string ThunderstorePackage { get; set; }

        public RuneskaldModAttribute(ModRequirement requirement, VersionMatch match)
        {
            Requirement = requirement;
            VersionRule = match;
        }
    }

    public enum ServerModState { Unknown, Present, Absent }

    /// <summary>Version handshake between client and server, and what the server has installed.</summary>
    public static class ModCompat
    {
        private const string HelloChannel = "runeskald/hello";
        private const string RejectChannel = "runeskald/reject";
        private const string ExtChannel = "runeskald/hello-ext";
        private const int ErrorVersion = 3;
        private const int RejectChannelBytes = 64 * 1024;
        private const int ExtChannelBytes = 256 * 1024;

        private static Channel _hello;
        private static Channel _reject;
        private static Channel _ext;
        private static List<ModInfo> _localMods;
        private static readonly Dictionary<NetPeer, Hello> ClientHellos = new Dictionary<NetPeer, Hello>();
        private static readonly Dictionary<NetPeer, HelloExt> ClientExts = new Dictionary<NetPeer, HelloExt>();
        private static readonly Dictionary<NetPeer, ContentState> ClientContents = new Dictionary<NetPeer, ContentState>();
        private static readonly Dictionary<NetPeer, ContentVerdict> AdmittedContents = new Dictionary<NetPeer, ContentVerdict>();
        private static JoinTerms _localTerms;
        private static Hello _serverHello;
        private static HelloExt _serverExt;
        private static bool _serverKnown;
        private static string _rejectText;
        private static List<CompatibilityProblem> _lastRefusal = new List<CompatibilityProblem>();
        private static string _lastRefusalText;
        private static ConfigEntry<ContentMismatchPolicy> _contentPolicy;
        private static ConfigEntry<RefusalDetail> _refusalReasons;
        private static ContentMismatchPolicy _contentPolicyFallback = ContentMismatchPolicy.Warn;
        private static ContentState _serverContent = ContentState.Unknown;
        private static string _contentMessage;
        private static List<string> _contentConsoleLines;
        private static FieldInfo _connectionStatus;
        private static readonly List<ModInfo> Capabilities = new List<ModInfo>();

        /// <summary>
        /// Fired once per session when the server's mod list is known: on a client after the join check passed (before the
        /// world loads); on single player, a host and a dedicated server at session start, where the local mods are the server's.
        /// </summary>
        public static event Action ServerModsKnown;

        /// <summary>True when <see cref="ServerModsKnown"/> fired in this session.</summary>
        public static bool IsServerModsKnown { get { return _serverKnown; } }

        /// <summary>Client: the server answered the handshake, so it runs Runeskald (valid once <see cref="IsServerModsKnown"/>).</summary>
        internal static bool ServerRunsRuneskald { get { return _serverHello != null; } }

        /// <summary>
        /// Fires when a join was allowed although the content differs (policy Warn). On a client the peer is the server; on the
        /// server it is the joining client.
        /// </summary>
        public static event Action<NetPeer, ContentReport> ContentDiffers;

        /// <summary>
        /// The server's rule for joins whose Runeskald-registered content differs, from r4v9n1.runeskald.cfg [Join]
        /// ContentMismatch (default Warn). Read on the server at each join; never synced; no effect on clients.
        /// </summary>
        public static ContentMismatchPolicy ContentPolicy
        {
            get { return _contentPolicy != null ? _contentPolicy.Value : _contentPolicyFallback; }
            set { if (_contentPolicy != null) _contentPolicy.Value = value; else _contentPolicyFallback = value; }
        }

        /// <summary>Client: whether the server's content matched at join. Same on single player, a host and a dedicated server.</summary>
        public static ContentState ServerContent
        {
            get { return Session.IsServer ? ContentState.Same : _serverContent; }
        }

        /// <summary>Server: whether a joined client's content matched (Same for the local peer, Unknown when not compared).</summary>
        public static ContentState ClientContent(NetPeer client)
        {
            if (client == null) return ContentState.Unknown;
            if (client.IsLocal) return ContentState.Same;
            ContentState s;
            return ClientContents.TryGetValue(client, out s) ? s : ContentState.Unknown;
        }

        /// <summary>The known package id of a local mod or a server mod, or null.</summary>
        public static string PackageId(string guid)
        {
            if (string.IsNullOrEmpty(guid)) return null;
            var local = Find(LocalMods, guid);
            if (local != null && !string.IsNullOrEmpty(local.PackageId)) return local.PackageId;
            string id;
            if (_serverExt != null && _serverExt.PackageIds != null && _serverExt.PackageIds.TryGetValue(guid, out id)) return id;
            return null;
        }

        /// <summary>The reasons of the last refused join on this client (empty when none). Kept until the next connect attempt.</summary>
        public static IList<CompatibilityProblem> LastRefusalProblems { get { return _lastRefusal.AsReadOnly(); } }

        /// <summary>The full list of the last refused join, grouped with download links, as copied by the Copy list button; null when none.</summary>
        public static string LastRefusalText { get { return _lastRefusalText; } }

        /// <summary>Copies <see cref="LastRefusalText"/> to the system clipboard; false when there is nothing to copy.</summary>
        public static bool CopyLastRefusal()
        {
            if (_lastRefusalText == null) return false;
            GUIUtility.systemCopyBuffer = _lastRefusalText;
            return true;
        }

        internal static void Init()
        {
            // Both cross before the game accepts a client. A hello holds about 100 bytes per mod, so 1 MiB fits any mod list
            // while keeping what an unaccepted connection can make the server hold small.
            _hello = RuneNet.Register(HelloChannel, OnHello, new ChannelOptions { MaxMessageBytes = 1024 * 1024, Handshake = true });
            _reject = RuneNet.Register(RejectChannel, OnReject, new ChannelOptions { Direction = ChannelDirection.ServerToClient, MaxMessageBytes = RejectChannelBytes, Handshake = true });
            // Content report: a server Offer and each side's Announce, both before the game accepts the client.
            _ext = RuneNet.Register(ExtChannel, OnExt, new ChannelOptions { MaxMessageBytes = ExtChannelBytes, Handshake = true });
            RuneNet.PeerOpened += OnPeerOpened;
            RuneNet.PeerDisconnected += p => { ClientHellos.Remove(p); ClientExts.Remove(p); ClientContents.Remove(p); AdmittedContents.Remove(p); };
            Session.LocalPlayerSpawned += ShowContentMessage;
            BindConfig();

            var members = new List<MemberInfoCheck> { MemberInfoCheck.Field(typeof(ZNet), "m_connectionStatus", out _connectionStatus) };
            var specs = new List<PatchSpec>
            {
                // Runeskald's join check runs first, also when Jotunn is installed (both use the first priority).
                PatchSpec.Of(typeof(ZNet), "RPC_PeerInfo", new[] { typeof(ZRpc), typeof(ZPackage) }, PatchKind.Prefix, typeof(ModCompat), nameof(PeerInfoPrefix), HarmonyLib.Priority.First)
                    .RunsBefore(JotunnInterop.Guid),
                // The client's first message: a refusal here comes before the game asks for the password.
                PatchSpec.Of(typeof(ZNet), "RPC_ServerHandshake", new[] { typeof(ZRpc), typeof(string) }, PatchKind.Prefix, typeof(ModCompat), nameof(ServerHandshakePrefix), HarmonyLib.Priority.First)
                    .RunsBefore(JotunnInterop.Guid),
                // The server's answer to an accepted client (ban list, password and player count passed): the first moment it may know our mods.
                PatchSpec.Of(typeof(ZNet), "SendPeerInfo", new[] { typeof(ZRpc), typeof(string) }, PatchKind.Prefix, typeof(ModCompat), nameof(SendPeerInfoPrefix), HarmonyLib.Priority.First),
                PatchSpec.Of(typeof(FejdStartup), "ShowConnectError", new[] { typeof(ZNet.ConnectionStatus) }, PatchKind.Postfix, typeof(ModCompat), nameof(ShowConnectErrorPostfix)),
                // After Jotunn's own postfix, which hides the game's panel for its window: Runeskald's list comes first.
                PatchSpec.Of(typeof(FejdStartup), "ShowConnectError", new[] { typeof(ZNet.ConnectionStatus) }, PatchKind.Postfix, typeof(ModCompat), nameof(ShowConnectErrorAfterJotunn), HarmonyLib.Priority.Last)
                    .RunsAfter(JotunnInterop.Guid),
                PatchSpec.Of(typeof(FejdStartup), "OnConnectionFailedOk", null, PatchKind.Postfix, typeof(ModCompat), nameof(ConnectionFailedOkPostfix)),
                PatchSpec.Of(typeof(ZNet), "OnDestroy", null, PatchKind.Postfix, typeof(ModCompat), nameof(ResetSession)),
            };
            Patches.Apply("Compat", specs, members);
        }

        private static void BindConfig()
        {
            var plugin = RuneskaldPlugin.Instance;
            if (plugin == null) return;
            try
            {
                _contentPolicy = plugin.Config.Bind("Join", "ContentMismatch", ContentMismatchPolicy.Warn,
                    "Refuse joins whose Runeskald-registered content (items, pieces, recipes, status effects, conversions, skills) differs from this server's. " +
                    "Only enable when all content mods register their content unconditionally at startup.");
            }
            catch (Exception e) { Log.Error("Config [Join] ContentMismatch could not be read; Warn is used: " + e.Message); }
            try
            {
                _refusalReasons = plugin.Config.Bind("Join", "RefusalReasons", RefusalDetail.Full,
                    "What a refused player is told. Full: every mod to install, change or remove, with download links (also to someone who does not know the password). " +
                    "Short: only how many mods do not match. This server's log always has the full list.");
            }
            catch (Exception e) { Log.Error("Config [Join] RefusalReasons could not be read; Full is used: " + e.Message); }
        }

        /// <summary>
        /// The mods this game announces: every loaded plugin with [RuneskaldMod], Runeskald itself, and, when Jotunn is installed,
        /// Jotunn and the mods built on it as NotChecked entries (Jotunn checks those; Runeskald never refuses a join for them).
        /// </summary>
        public static IList<ModInfo> LocalMods
        {
            get
            {
                if (_localMods != null) return _localMods;
                var list = new List<ModInfo> { new ModInfo(RuneskaldPlugin.Guid, RuneskaldPlugin.Name, SemVer.Parse(RuneskaldPlugin.Version), ModRequirement.VersionCheckOnly, VersionMatch.Major) { PackageId = RuneskaldPlugin.ThunderstorePackage } };
                foreach (var info in Chainloader.PluginInfos.Values)
                {
                    if (info == null || info.Instance == null || info.Metadata == null) continue;
                    var attr = (RuneskaldModAttribute)Attribute.GetCustomAttribute(info.Instance.GetType(), typeof(RuneskaldModAttribute));
                    if (attr == null) continue;
                    SemVer min; SemVer? minOther = null;
                    if (!string.IsNullOrEmpty(attr.MinimumOtherVersion))
                    {
                        if (SemVer.TryParse(attr.MinimumOtherVersion, out min)) minOther = min;
                        else Log.Warn(info.Metadata.GUID + ": MinimumOtherVersion '" + attr.MinimumOtherVersion + "' is not a version; ignored.");
                    }
                    list.Add(new ModInfo(info.Metadata.GUID, info.Metadata.Name, new SemVer(info.Metadata.Version.Major, info.Metadata.Version.Minor, Math.Max(0, info.Metadata.Version.Build)),
                        attr.Requirement, attr.VersionRule, minOther) { PackageId = PackageIdLookup.For(info, attr) });
                }
                // Jotunn and the mods built on it, as unchecked entries: visible to ServerHas/ClientHas and the reports,
                // never a reason to refuse a join (Jotunn enforces its own rules).
                var listed = new HashSet<string>(StringComparer.Ordinal);
                foreach (var m in list) listed.Add(m.Guid);
                try { list.AddRange(JotunnInterop.HelloEntries(listed)); }
                catch (Exception e) { Log.WarnOnce("jotunn-hello", "Listing Jotunn mods for the join check failed: " + e.Message); }
                // Runeskald's own features, announced as unchecked entries: older Runeskald ignores them.
                list.AddRange(Capabilities);
                // Built after all plugins loaded (first connection), so late Awake order never hides a mod.
                if (Chainloader.PluginInfos.Count > 0)
                {
                    _localMods = list;
                    foreach (var m in list) Log.Info("Join check: " + m.Name + " " + m.Version + " (" + m.Guid + "), package " + (m.PackageId ?? "unknown (no download link)") + ".");
                }
                return list;
            }
        }

        /// <summary>
        /// Announces a Runeskald feature in the hello as a mod entry with ModRequirement.NotChecked, so the other side can
        /// tell whether this side has it without comparing versions. Sides without the entry are never refused for it.
        /// </summary>
        internal static void AddCapability(ModInfo capability)
        {
            if (capability == null) throw new ArgumentNullException("capability");
            Capabilities.Add(capability);
            _localMods = null;
        }

        /// <summary>Server: the mods a connected client announced (empty for a client without Runeskald; the local mods for the local peer).</summary>
        public static IList<ModInfo> ClientMods(NetPeer client)
        {
            if (client == null) return new List<ModInfo>();
            if (client.IsLocal) return LocalMods;
            Hello h;
            return ClientHellos.TryGetValue(client, out h) && h.Mods != null ? (IList<ModInfo>)h.Mods : new List<ModInfo>();
        }

        /// <summary>Server: whether a connected client has a mod.</summary>
        public static bool ClientHas(NetPeer client, string guid)
        {
            return Find(ClientMods(client), guid) != null;
        }

        /// <summary>
        /// Whether the server has a mod. On a host or single player game, the local game is the server. When Jotunn is installed
        /// and the server's Runeskald hello does not name the mod (an older Runeskald, or none), Jotunn's own list of the
        /// server's mods answers too, so mods built on Jotunn are found on any server that runs Jotunn.
        /// </summary>
        public static ServerModState ServerHas(string guid)
        {
            if (ZNet.instance != null && ZNet.instance.IsServer())
                return Find(LocalMods, guid) != null ? ServerModState.Present : ServerModState.Absent;
            bool inHello = _serverKnown && _serverHello != null && Find(_serverHello.Mods, guid) != null;
            // A server without Runeskald 1.2.0 does not name its Jotunn mods: Jotunn's own list answers for them.
            bool? jotunnSays = inHello ? null : JotunnInterop.IsModuleOnServer(guid);
            switch (JotunnRules.ServerAnswer(_serverKnown, inHello, jotunnSays))
            {
                case JotunnRules.Present: return ServerModState.Present;
                case JotunnRules.Absent: return ServerModState.Absent;
                default: return ServerModState.Unknown;
            }
        }

        /// <summary>The server's version of a mod, when known and present.</summary>
        public static SemVer? ServerVersion(string guid)
        {
            if (ZNet.instance != null && ZNet.instance.IsServer()) { var l = Find(LocalMods, guid); return l == null ? (SemVer?)null : l.Version; }
            var m = _serverHello == null ? null : Find(_serverHello.Mods, guid);
            return m == null ? (SemVer?)null : m.Version;
        }

        /// <summary>
        /// The server's announced mods: on a client once <see cref="ServerModsKnown"/> fired (empty when the server has no
        /// Runeskald); on single player, a host and a dedicated server, <see cref="LocalMods"/>.
        /// </summary>
        public static IList<ModInfo> ServerMods
        {
            get
            {
                if (ZNet.instance != null && ZNet.instance.IsServer()) return LocalMods;
                if (_serverHello == null || _serverHello.Mods == null) return new List<ModInfo>().AsReadOnly();
                return new List<ModInfo>(_serverHello.Mods).AsReadOnly();
            }
        }

        /// <summary>Server: the Runeskald version a client announced (this game's own for the local peer); null without a hello.</summary>
        internal static SemVer? ClientRuneskaldVersion(NetPeer client)
        {
            if (client == null) return null;
            if (client.IsLocal) return SemVer.Parse(RuneskaldPlugin.Version);
            Hello h;
            return ClientHellos.TryGetValue(client, out h) ? h.LibraryVersion : (SemVer?)null;
        }

        /// <summary>Server: whether a client sent a Runeskald hello (it runs Runeskald). The local peer always does.</summary>
        internal static bool ClientHasRuneskald(NetPeer client)
        {
            if (client == null) return false;
            return client.IsLocal || ClientHellos.ContainsKey(client);
        }

        /// <summary>Loaded plugins that depend on Runeskald but do not announce themselves with [RuneskaldMod] ("guid version").</summary>
        internal static List<string> RuneskaldDependents()
        {
            var list = new List<string>();
            var announced = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in LocalMods) announced.Add(m.Guid);
            foreach (var info in Chainloader.PluginInfos.Values)
            {
                if (info == null || info.Metadata == null || announced.Contains(info.Metadata.GUID)) continue;
                bool uses = false;
                if (info.Dependencies != null)
                    foreach (var d in info.Dependencies) if (d != null && string.Equals(d.DependencyGUID, RuneskaldPlugin.Guid, StringComparison.Ordinal)) { uses = true; break; }
                if (uses) list.Add(info.Metadata.GUID + " " + info.Metadata.Version);
            }
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        /// <summary>Loaded plugins that neither announce themselves nor depend on Runeskald ("guid version").</summary>
        internal static List<string> OtherPlugins()
        {
            var list = new List<string>();
            var skip = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in LocalMods) skip.Add(m.Guid);
            foreach (var d in RuneskaldDependents()) skip.Add(d.Split(' ')[0]);
            foreach (var info in Chainloader.PluginInfos.Values)
            {
                if (info == null || info.Metadata == null || skip.Contains(info.Metadata.GUID)) continue;
                list.Add(info.Metadata.GUID + " " + info.Metadata.Version);
            }
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        private static ModInfo Find(IEnumerable<ModInfo> mods, string guid)
        {
            foreach (var m in mods) if (string.Equals(m.Guid, guid, StringComparison.Ordinal)) return m;
            return null;
        }

        private static ZPackage HelloPackage()
        {
            var hello = new Hello { HandshakeProtocol = HelloCodec.CurrentProtocol, LibraryVersion = SemVer.Parse(RuneskaldPlugin.Version), Mods = new List<ModInfo>(LocalMods) };
            return new ZPackage(HelloCodec.Write(hello));
        }

        private static void OnPeerOpened(NetPeer peer)
        {
            if (!peer.IsServer)
            {
                // Server: ask a joining client for its content report. No records, so nothing leaks before the password; the
                // reply arrives before the client's PeerInfo on the same ordered connection. A 1.0.x client logs one line.
                if (RuneNet.IsServer && !peer.IsLocal) SendExt(peer, new HelloExt { Kind = HelloExtKind.Offer }, "content offer");
                return;
            }
            _rejectText = null; // a new attempt: an old reason must not be shown for it
            _lastRefusal = new List<CompatibilityProblem>();
            _lastRefusalText = null;
            _serverExt = null;
            // Client: the mods and the content report go out before the game's ServerHandshake, so a server with Runeskald 1.3.0
            // answers with its verdict instead of the password question. Older servers read the same messages at PeerInfo.
            _hello.Send(peer, HelloPackage(), immediate: true);
            SendExt(peer, ClientReport(), "content report");
        }

        /// <summary>The client's report: content fingerprints, package ids and the game version.</summary>
        private static HelloExt ClientReport()
        {
            return new HelloExt { Kind = HelloExtKind.Announce, Content = ContentRegistry.Hashes(), PackageIds = LocalPackageIds(), Terms = LocalTerms() };
        }

        /// <summary>This game's version, or null when the game no longer names its network version (the join is then judged at PeerInfo only).</summary>
        internal static JoinTerms LocalTerms()
        {
            if (_localTerms != null) return _localTerms;
            try
            {
                // Read at run time: as a constant it would be copied into this DLL and stay behind when the game updates.
                var field = typeof(global::Version).GetField("c_networkVersion", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (field == null) throw new MissingFieldException("Version", "c_networkVersion");
                object network = field.IsLiteral ? field.GetRawConstantValue() : field.GetValue(null);
                _localTerms = new JoinTerms { GameVersion = global::Version.CurrentVersion.ToString(), NetworkVersion = Convert.ToUInt32(network) };
            }
            catch (Exception e) { Log.WarnOnce("game-version", "The game's network version could not be read; joins are checked after the password: " + e.Message); }
            return _localTerms;
        }

        /// <summary>Sends a content report within the channel limit; never throws (an oversized report is logged and not sent).</summary>
        private static bool SendExt(NetPeer to, HelloExt ext, string what)
        {
            try
            {
                byte[] data; string error;
                if (!HelloExtCodec.TryWrite(ext, ExtChannelBytes, out data, out error))
                {
                    Log.Error("The " + what + " for " + to + " was not sent: " + error + ".");
                    return false;
                }
                _ext.Send(to, new ZPackage(data), immediate: true);
                return true;
            }
            catch (Exception e)
            {
                Log.Error("The " + what + " for " + to + " was not sent: " + e);
                return false;
            }
        }

        private static Dictionary<string, string> LocalPackageIds()
        {
            var ids = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var m in LocalMods) if (PackageIds.IsValid(m.PackageId)) ids[m.Guid] = m.PackageId;
            return ids;
        }

        private static void OnExt(NetPeer from, ZPackage pkg)
        {
            HelloExt ext; string error;
            if (!HelloExtCodec.TryRead(pkg.GetArray(), out ext, out error))
            {
                Log.Warn("Unreadable content report from " + from + ": " + error);
                return;
            }
            if (from.IsServer)
            {
                if (ext.Kind == HelloExtKind.Offer)
                {
                    // Client: answer at once, so the report reaches the server before this client's PeerInfo.
                    SendExt(from, ClientReport(), "content report");
                    return;
                }
                _serverExt = ext;
                return;
            }
            if (!RuneNet.IsServer || ext.Kind != HelloExtKind.Announce) return;
            ext.ContentNames = null; // a server never takes content names from a client
            ext.ContentNamesTruncated = false;
            ext.Policy = null;
            ClientExts[from] = ext;
        }

        private static void OnHello(NetPeer from, ZPackage pkg)
        {
            Hello hello; string error;
            if (!HelloCodec.TryRead(pkg.GetArray(), out hello, out error))
            {
                Log.Warn("Unreadable handshake from " + from + ": " + error);
                return;
            }
            if (from.IsServer) { _serverHello = hello; return; }
            if (RuneNet.IsServer) ClientHellos[from] = hello;
        }

        private static void OnReject(NetPeer from, ZPackage pkg)
        {
            _rejectText = pkg.ReadString();
            if (_rejectText != null && _rejectText.Length > 2000) _rejectText = _rejectText.Substring(0, 2000);
            if (pkg.GetPos() >= pkg.Size()) return; // a 1.0.x server, or a client that sent no report: the text is all there is
            try
            {
                RejectBlock block; string error;
                if (!RejectCodec.TryRead(pkg.ReadByteArray(), out block, out error)) { Log.Warn("Unreadable refusal list from the server: " + error); return; }
                var serverIds = block.Ext != null ? block.Ext.PackageIds : null;
                foreach (var p in block.Problems)
                {
                    if (!string.IsNullOrEmpty(p.PackageId)) continue;
                    string id;
                    if (serverIds != null && serverIds.TryGetValue(p.Guid, out id)) p.PackageId = id;
                    else p.PackageId = PackageId(p.Guid);
                }
                List<ContentDifference> content = null;
                bool namesTruncated = false;
                if (block.Ext != null && block.Ext.ContentNames != null)
                {
                    var owners = new List<string>();
                    foreach (var p in block.Problems) if (p.Action == ProblemAction.ContentDiffers) owners.Add(p.Guid);
                    if (owners.Count > 0)
                    {
                        content = ContentFingerprint.Diff(block.Ext.ContentNames, ContentRegistry.Snapshot(), owners);
                        namesTruncated = block.Ext.ContentNamesTruncated;
                    }
                }
                SetRefusal(block.Problems, content, block.ProblemsTruncated, namesTruncated);
            }
            catch (Exception e) { Log.Warn("Reading the refusal list from the server failed; the text is shown: " + e.Message); }
        }

        /// <summary>Client: keeps a refused join's report for the screen and the Copy list button, and logs the full list.</summary>
        private static void SetRefusal(List<CompatibilityProblem> problems, List<ContentDifference> content, bool problemsTruncated, bool namesTruncated)
        {
            _lastRefusal = problems ?? new List<CompatibilityProblem>();
            _lastRefusalText = _lastRefusal.Count > 0 ? JoinReport.ClipboardText(_lastRefusal, content, problemsTruncated, namesTruncated) : null;
            if (_lastRefusalText != null) Log.Warn(_lastRefusalText);
        }

        private static bool PeerInfoPrefix(ZNet __instance, ZRpc rpc)
        {
            bool join = true;
            try
            {
                NetPeer peer = RuneNet.Find(rpc);
                if (peer == null) return true;
                join = __instance.IsServer() ? ServerCheck(peer, rpc) : ClientCheck();
            }
            catch (Exception e) { Log.Error("Handshake check failed, letting the game decide: " + e); }
            // Client, join allowed: the server's config came first; it applies here, after ServerModsKnown and before the game builds the world.
            if (join && !__instance.IsServer()) Sync.ConfigSync.ApplyHeld();
            return join;
        }

        /// <summary>
        /// Server, at the client's first message: refuses a join that cannot work before the game asks for the password. A client
        /// without Runeskald 1.3.0 (no hello yet, or no game version in its report) is judged at PeerInfo, as before.
        /// </summary>
        private static bool ServerHandshakePrefix(ZNet __instance, ZRpc rpc)
        {
            try
            {
                NetPeer peer = RuneNet.Find(rpc);
                if (peer == null || !__instance.IsServer()) return true;
                Hello hello;
                HelloExt ext;
                if (!ClientHellos.TryGetValue(peer, out hello) || !ClientExts.TryGetValue(peer, out ext) || ext.Terms == null) return true;
                ContentVerdict content;
                var problems = Judge(peer, hello, ext, out content);
                var game = JoinOrder.GameProblem(LocalTerms(), ext.Terms);
                if (game != null) problems.Insert(0, game);
                return problems.Count == 0 || Refuse(peer, rpc, problems, true, true, content, "before the password");
            }
            catch (Exception e)
            {
                Log.Error("Early join check failed; the join is checked again at PeerInfo: " + e);
                return true;
            }
        }

        private static bool ServerCheck(NetPeer peer, ZRpc rpc)
        {
            Hello clientHello;
            ClientHellos.TryGetValue(peer, out clientHello);
            HelloExt clientExt;
            ClientExts.TryGetValue(peer, out clientExt);
            ContentVerdict content;
            var problems = Judge(peer, clientHello, clientExt, out content);
            if (problems.Count > 0) return Refuse(peer, rpc, problems, clientHello != null, clientExt != null, content, "at the join check");
            AdmittedContents[peer] = content; // reported once the game's own checks (ban list, password) passed too
            return true;
        }

        /// <summary>
        /// Server: the game accepted the client. Our mods and the content report go out right before the game's PeerInfo answer,
        /// so the client has them when it runs its own check, and nobody gets them without the password.
        /// </summary>
        private static void SendPeerInfoPrefix(ZNet __instance, ZRpc rpc)
        {
            if (!__instance.IsServer()) return;
            try
            {
                NetPeer peer = RuneNet.Find(rpc);
                if (peer == null) return;
                ContentVerdict content;
                AdmittedContents.TryGetValue(peer, out content);
                AdmittedContents.Remove(peer);
                Hello hello;
                ClientHellos.TryGetValue(peer, out hello);
                HelloExt ext;
                ClientExts.TryGetValue(peer, out ext);
                _hello.Send(peer, HelloPackage(), immediate: true);
                AdmitContent(peer, hello, ext, content);
            }
            catch (Exception e) { Log.Error("Announcing this server's mods to a client failed (the join stands): " + e); }
        }

        /// <summary>Server: the reasons this client cannot join; empty when it can. Changes nothing but the client mods' package ids.</summary>
        private static List<CompatibilityProblem> Judge(NetPeer peer, Hello clientHello, HelloExt clientExt, out ContentVerdict content)
        {
            content = null;
            if (clientHello != null && clientExt != null && clientExt.PackageIds != null)
            {
                string id;
                foreach (var m in clientHello.Mods) if (clientExt.PackageIds.TryGetValue(m.Guid, out id)) m.PackageId = id;
            }
            List<CompatibilityProblem> problems = new List<CompatibilityProblem>();
            if (clientHello != null && clientHello.HandshakeProtocol != HelloCodec.CurrentProtocol)
                problems.Add(Compatibility.HandshakeMismatchProblem(SemVer.Parse(RuneskaldPlugin.Version), clientHello.LibraryVersion));
            else
                problems = Compatibility.Evaluate(LocalMods, clientHello != null ? clientHello.Mods : new List<ModInfo>());

            if (problems.Count == 0)
            {
                // Its own try: under Refuse a failing check refuses (fail closed) instead of falling through to an admission.
                ContentMismatchPolicy policy = ContentMismatchPolicy.Warn;
                try
                {
                    policy = ContentPolicy;
                    content = ContentCheck.Decide(ContentRegistry.Hashes(), clientExt != null ? clientExt.Content : null, clientHello != null,
                        clientHello != null ? clientHello.LibraryVersion : default(SemVer), policy, OwnerName);
                }
                catch (Exception e)
                {
                    Log.Error("Content check of " + peer + " failed: " + e);
                    content = policy == ContentMismatchPolicy.Refuse ? ContentCheck.Failed(e.Message) : null;
                }
                if (content != null && content.Refuse) problems = new List<CompatibilityProblem>(content.Problems);
            }
            return problems;
        }

        /// <summary>Server, join allowed: logs the content state, tells mods, and sends a 1.1+ client the server's report.</summary>
        private static void AdmitContent(NetPeer peer, Hello clientHello, HelloExt clientExt, ContentVerdict content)
        {
            try
            {
                ClientContents[peer] = content != null ? content.State : ContentState.Unknown;
                if (content != null && clientHello != null)
                {
                    if (content.ProtocolError) Log.Error("Content of " + peer + " not compared: " + content.Reason + " (join protocol broken; policy " + ContentPolicy + ").");
                    else if (content.State == ContentState.Unknown) Log.Info("Content of " + peer + " not compared: " + content.Reason + ".");
                    else if (content.State == ContentState.Different && clientExt != null && clientExt.Content != null)
                    {
                        var report = new ContentReport { State = ContentState.Different };
                        var server = ContentRegistry.Hashes();
                        foreach (var owner in content.DifferingOwners)
                        {
                            OwnerHash s, c;
                            server.Owners.TryGetValue(owner, out s);
                            clientExt.Content.Owners.TryGetValue(owner, out c);
                            Log.Warn("Content of " + OwnerName(owner) + " differs from " + peer + "'s (server " + s.Count + " entries, client " + c.Count + "); allowed by policy Warn.");
                            report.Differences.Add(new ContentDifference { Owner = owner, ServerCount = s.Count, ClientCount = c.Count });
                        }
                        FireContentDiffers(peer, report);
                    }
                }
                if (clientExt == null) return; // 1.0.x clients and clients without Runeskald get nothing they cannot read
                var announce = ServerAnnounce(content != null ? content.DifferingOwners : null);
                SendExt(peer, announce, "server content report");
            }
            catch (Exception e) { Log.Error("Content follow-up for " + peer + " failed (the join stands): " + e); }
        }

        /// <summary>The server's report: package ids, fingerprints, the names of differing owners' content, and the policy.</summary>
        private static HelloExt ServerAnnounce(ICollection<string> differingOwners)
        {
            var ext = new HelloExt { Kind = HelloExtKind.Announce, Content = ContentRegistry.Hashes(), PackageIds = LocalPackageIds(), Policy = ContentPolicy };
            AddContentNames(ext, differingOwners);
            return ext;
        }

        /// <summary>
        /// What a refused client gets: the content names of the mods that differ, nothing about the server's other mods (each
        /// problem carries its own package id). Null when no content differs.
        /// </summary>
        private static HelloExt RefusalReport(ICollection<string> differingOwners)
        {
            if (differingOwners == null || differingOwners.Count == 0) return null;
            var ext = new HelloExt { Kind = HelloExtKind.Announce, Policy = ContentPolicy };
            AddContentNames(ext, differingOwners);
            return ext;
        }

        private static void AddContentNames(HelloExt ext, ICollection<string> differingOwners)
        {
            if (differingOwners != null && differingOwners.Count > 0)
            {
                var owners = new HashSet<string>(differingOwners, StringComparer.Ordinal);
                ext.ContentNames = new List<ContentEntry>();
                foreach (var e in ContentRegistry.Snapshot())
                {
                    if (!owners.Contains(e.Owner)) continue;
                    if (ext.ContentNames.Count >= HelloExtCodec.MaxContentNames) { ext.ContentNamesTruncated = true; break; }
                    ext.ContentNames.Add(e);
                }
            }
        }

        /// <summary>
        /// Server: refuses a join. The game's Error always goes out and the join is always refused, whatever building or sending
        /// the reasons does; the reasons only reach a client that sent a hello, the structured list only one that sent a report.
        /// </summary>
        private static bool Refuse(NetPeer peer, ZRpc rpc, List<CompatibilityProblem> problems, bool sentHello, bool sentExt, ContentVerdict content, string when)
        {
            try
            {
                string text = JoinReport.RejectText(problems);
                Log.Warn("Refused " + peer + " " + when + ": " + text.Replace("\n", " "));
                if (_refusalReasons != null && _refusalReasons.Value == RefusalDetail.Short)
                {
                    text = JoinOrder.ShortText(problems);
                    sentExt = false; // no list
                }
                if (sentHello)
                {
                    var p = new ZPackage();
                    p.Write(text);
                    if (sentExt)
                    {
                        var block = new RejectBlock { Problems = problems, Ext = RefusalReport(content != null ? content.DifferingOwners : null) };
                        byte[] bytes = RejectCodec.Write(block, RejectCodec.BudgetFor(text, RejectChannelBytes));
                        if (bytes != null) p.Write(bytes);
                        else Log.Error("The refusal list for " + peer + " did not fit its message; only the text is sent.");
                    }
                    _reject.Send(peer, p, immediate: true);
                }
                Log.Warn(JoinReport.ClipboardText(problems, null));
            }
            catch (Exception e) { Log.Error("Sending the refusal reasons to " + peer + " failed (the join is still refused): " + e); }
            finally
            {
                try { rpc.Invoke("Error", ErrorVersion); }
                catch (Exception e) { Log.Error("Telling " + peer + " it was refused failed (the join is still refused): " + e); }
            }
            return false;
        }

        /// <summary>A content owner's display name: the plugin name, else the GUID.</summary>
        private static string OwnerName(string guid)
        {
            PluginInfo info;
            if (guid != null && Chainloader.PluginInfos != null && Chainloader.PluginInfos.TryGetValue(guid, out info) && info != null && info.Metadata != null && !string.IsNullOrEmpty(info.Metadata.Name))
                return info.Metadata.Name;
            return guid;
        }

        private static void FireContentDiffers(NetPeer peer, ContentReport report)
        {
            var handlers = ContentDiffers;
            if (handlers == null) return;
            foreach (Delegate d in handlers.GetInvocationList())
            {
                try { ((Action<NetPeer, ContentReport>)d)(peer, report); }
                catch (Exception e) { SafeEvents.Report(d, "ModCompat.ContentDiffers", e); }
            }
        }

        private static bool ClientCheck()
        {
            _serverKnown = true;
            var serverMods = _serverHello != null ? _serverHello.Mods : new List<ModInfo>();
            if (_serverExt != null && _serverExt.PackageIds != null)
            {
                string id;
                foreach (var m in serverMods) if (_serverExt.PackageIds.TryGetValue(m.Guid, out id)) m.PackageId = id;
            }
            List<CompatibilityProblem> problems = _serverHello != null && _serverHello.HandshakeProtocol != HelloCodec.CurrentProtocol
                ? new List<CompatibilityProblem> { Compatibility.HandshakeMismatchProblem(_serverHello.LibraryVersion, SemVer.Parse(RuneskaldPlugin.Version)) }
                : Compatibility.Evaluate(serverMods, LocalMods);
            if (problems.Count == 0)
            {
                CompareServerContent();
                LogJotunnDifferences(serverMods);
                SafeEvents.Invoke(ServerModsKnown, "ModCompat.ServerModsKnown");
                return true;
            }
            _rejectText = JoinReport.RejectText(problems);
            Log.Warn("Not joining: " + _rejectText.Replace("\n", " "));
            SetRefusal(problems, null, false, false);
            _connectionStatus.SetValue(null, ZNet.ConnectionStatus.ErrorVersion);
            return false;
        }

        /// <summary>Client, join allowed: compares this game's content with the server's report, when the server sent one.</summary>
        private static void CompareServerContent()
        {
            try
            {
                _serverContent = ContentState.Unknown;
                if (_serverHello == null) return; // no Runeskald on the server: nothing to compare
                if (_serverExt == null || _serverExt.Content == null)
                {
                    Log.Info("The server sent no content report (Runeskald older than " + HelloExt.SinceVersion + "); content not compared.");
                    return;
                }
                var local = ContentRegistry.Hashes();
                var owners = ContentFingerprint.DifferingOwners(_serverExt.Content, local);
                if (owners.Count == 0) { _serverContent = ContentState.Same; return; }
                _serverContent = ContentState.Different;
                var report = new ContentReport { State = ContentState.Different };
                if (_serverExt.ContentNames != null) report.Differences = ContentFingerprint.Diff(_serverExt.ContentNames, ContentRegistry.Snapshot(), owners);
                else
                {
                    foreach (var owner in owners)
                    {
                        OwnerHash s, c;
                        _serverExt.Content.Owners.TryGetValue(owner, out s);
                        local.Owners.TryGetValue(owner, out c);
                        report.Differences.Add(new ContentDifference { Owner = owner, ServerCount = s.Count, ClientCount = c.Count });
                    }
                }
                // Counts come from the fingerprints (the names the server sent may be cut to fit its message).
                foreach (var d in report.Differences)
                {
                    OwnerHash s, c;
                    if (_serverExt.Content.Owners.TryGetValue(d.Owner, out s)) d.ServerCount = s.Count;
                    if (local.Owners.TryGetValue(d.Owner, out c)) d.ClientCount = c.Count;
                }
                int count = 0;
                var lines = new List<string> { "Runeskald: your mods' content differs from the server's:" };
                foreach (var d in report.Differences)
                {
                    count += Math.Max(1, d.OnlyOnServer.Count + d.OnlyOnClient.Count);
                    lines.Add("- " + OwnerName(d.Owner) + ": server " + d.ServerCount + " entries, you " + d.ClientCount);
                    foreach (var e in d.OnlyOnServer) lines.Add("    only on the server: " + e.Kind + " " + e.Name);
                    foreach (var e in d.OnlyOnClient) lines.Add("    only on your side: " + e.Kind + " " + e.Name);
                }
                if (_serverExt.ContentNamesTruncated) lines.Add("(The server cut the content names to fit its message; the list is not complete.)");
                foreach (var l in lines) Log.Warn(l);
                _contentMessage = "Your mods' content differs from the server's (" + count + " differences). Details: console (F5) and log.";
                _contentConsoleLines = lines;
                FireContentDiffers(RuneNet.ServerPeer, report);
            }
            catch (Exception e) { Log.Error("Comparing content with the server failed: " + e); }
        }

        private static void ShowContentMessage()
        {
            if (_contentMessage == null) return;
            GameMessages.Center(_contentMessage);
            if (_contentConsoleLines != null) foreach (var l in _contentConsoleLines) GameMessages.Console(l);
            _contentMessage = null;
            _contentConsoleLines = null;
        }

        private static void ShowConnectErrorPostfix(FejdStartup __instance)
        {
            bool refused = ZNet.GetConnectionStatus() == ZNet.ConnectionStatus.ErrorVersion;
            // Same condition as the text below: a refused join (ErrorVersion) with a report. Any other error hides the button.
            try { JoinErrorScreen.Update(__instance, refused && _lastRefusalText != null); }
            catch (Exception e) { Log.WarnOnce("copy-button-error", "Copy list button failed: " + e.Message); }
            if (!refused || __instance.m_connectionFailedError == null) return;
            string extra = _lastRefusal.Count > 0 ? JoinReport.ScreenText(_lastRefusal) : _rejectText;
            if (string.IsNullOrEmpty(extra)) return;
            __instance.m_connectionFailedError.text = __instance.m_connectionFailedError.text + "\n\n" + extra;
            _rejectText = null;
        }

        /// <summary>Client: names each local Jotunn mod the server lacks or has in another version (Jotunn decides on them).</summary>
        private static void LogJotunnDifferences(IList<ModInfo> serverMods)
        {
            try
            {
                if (!JotunnInterop.Loaded) return;
                foreach (var line in JotunnRules.ServerDifferences(JotunnInterop.Mods(), serverMods)) Log.Info(line);
            }
            catch (Exception e) { Log.WarnOnce("jotunn-diff", "Comparing Jotunn mods with the server failed: " + e.Message); }
        }

        /// <summary>Runs after Jotunn's connect-error postfix: a join Runeskald refused shows Runeskald's list first.</summary>
        private static void ShowConnectErrorAfterJotunn(FejdStartup __instance)
        {
            if (ZNet.GetConnectionStatus() != ZNet.ConnectionStatus.ErrorVersion || _lastRefusalText == null) return;
            try { JotunnInterop.PutRuneskaldReportFirst(__instance); }
            catch (Exception e) { Log.WarnOnce("jotunn-screen", "Showing Runeskald's join report before Jotunn's window failed: " + e.Message); }
        }

        private static void ConnectionFailedOkPostfix()
        {
            try { JotunnInterop.ShowHeldWindow(); }
            catch (Exception e) { Log.WarnOnce("jotunn-screen-ok", "Showing Jotunn's window after OK failed: " + e.Message); }
        }

        internal static void OnSessionStarted()
        {
            ResetSession();
            if (!Session.IsServer) return;
            _serverKnown = true;
            SafeEvents.Invoke(ServerModsKnown, "ModCompat.ServerModsKnown");
        }

        private static void ResetSession()
        {
            ClientHellos.Clear();
            ClientExts.Clear();
            ClientContents.Clear();
            AdmittedContents.Clear();
            _serverHello = null;
            _serverExt = null;
            _serverKnown = false;
            _serverContent = ContentState.Unknown;
            _contentMessage = null;
            _contentConsoleLines = null;
            // The refusal report stays: the menu shows it after ZNet is gone; the next connect attempt clears it.
        }
    }
}
