using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using BepInEx.Configuration;
using NetworkingUtils;
using Runeskald.Compat;
using Runeskald.Core;
using Runeskald.Pure;

namespace Runeskald.Net
{
    /// <summary>Where a card came from.</summary>
    public enum CardSource
    {
        /// <summary>No card: the server has none, did not answer, and was not visited before.</summary>
        None = 0,
        /// <summary>The server answered just now.</summary>
        Server = 1,
        /// <summary>The card the server gave this player at the last visit.</summary>
        LastVisit = 2,
    }

    /// <summary>The answer to <see cref="ServerCards.Request"/>.</summary>
    public sealed class ServerCardAnswer
    {
        public CardSource Source { get; internal set; }
        /// <summary>The card; null when <see cref="Source"/> is None.</summary>
        public ServerCard Card { get; internal set; }
        /// <summary>When the card was given, in UTC.</summary>
        public DateTime Utc { get; internal set; }
        /// <summary>Whether this game fits the server.</summary>
        public CardVerdict Verdict { get; internal set; }
        /// <summary>What would refuse the join, with what to install or change; empty when nothing is known to.</summary>
        public IList<CompatibilityProblem> Problems { get; internal set; }
        /// <summary>The verdict uses the mod list of the last visit, because the server does not publish one: it can be out of date.</summary>
        public bool ModsFromLastVisit { get; internal set; }
    }

    /// <summary>Who is given this server's card ([ServerCard] Show).</summary>
    internal enum CardAudience { Off = 0, Visitors = 1, Everyone = 2 }

    /// <summary>
    /// A server tells players about itself before they join: a message, a colour, an emblem, the day, the defeated bosses, lines of
    /// mods, and whether the player's mods fit. The server's owner writes it in r4v9n1.runeskald.cfg [ServerCard] and decides who sees
    /// it. Shown to everyone, it is read in the start menu without joining; that works for dedicated Steam servers on the public list.
    /// For all others (crossplay, unlisted, a player's own game) the menu has the card of the last visit.
    /// Runeskald draws nothing: a menu mod asks with <see cref="Request"/> and shows it its own way.
    /// </summary>
    public static class ServerCards
    {
        private const string ChannelName = "runeskald/card";
        private const double PublishEverySeconds = 30, AskAgainSeconds = 10;
        private static readonly SemVer Since = new SemVer(1, 6, 0); // older clients do not know the channel

        private static Channel _channel;
        private static bool _active;

        internal static void Init()
        {
            _channel = RuneNet.Register(ChannelName, OnCard, new ChannelOptions { Direction = ChannelDirection.ServerToClient, MaxMessageBytes = ServerCardCodec.MaxBytes });
            BindConfig();
            var specs = new List<PatchSpec>
            {
                PatchSpec.Of(typeof(ZNet), "RPC_PeerInfo", new[] { typeof(ZRpc), typeof(ZPackage) }, PatchKind.Postfix, typeof(ServerCards), nameof(PeerInfoPostfix)),
                PatchSpec.Of(typeof(ZSteamMatchmaking), "RegisterServer", null, PatchKind.Postfix, typeof(ServerCards), nameof(RegisterServerPostfix)),
                PatchSpec.Of(typeof(FejdStartup), "JoinServer", Type.EmptyTypes, PatchKind.Prefix, typeof(ServerCards), nameof(JoinServerPrefix)),
            };
            _active = Patches.Apply("ServerCards", specs, new List<MemberInfoCheck> { MemberInfoCheck.Module("Compat") });
            Session.Ended += () => { _registered = false; _published = null; _publishedCount = 0; SentTo.Clear(); };
            RuneNet.PeerDisconnected += p => SentTo.Remove(p);
        }

        internal static void Tick()
        {
            if (!_active) return;
            if (_registered && NetPeer.Now >= _nextPublish) Publish();
            if (Answers.Count > 0) ClientTick();
        }

        // ---- server ----

        private static ConfigEntry<CardAudience> _show;
        private static ConfigEntry<string> _message, _about, _color, _emblem;
        private static ConfigEntry<bool> _showMods, _showProgress;
        private static readonly Dictionary<KeyValuePair<Assembly, string>, string> Lines = new Dictionary<KeyValuePair<Assembly, string>, string>();
        private static readonly HashSet<NetPeer> SentTo = new HashSet<NetPeer>();
        private static bool _registered, _listed;
        private static double _nextPublish;
        private static string _published;
        private static int _publishedCount;

        private static void BindConfig()
        {
            var plugin = RuneskaldPlugin.Instance;
            if (plugin == null) return;
            const string s = "ServerCard";
            _show = plugin.Config.Bind(s, "Show", CardAudience.Visitors,
                "Who is given this server's card. Off: nobody. Visitors: players who joined; their start menu remembers it. " +
                "Everyone: anyone can read it without joining or knowing the password (dedicated Steam servers on the public list, without crossplay).");
            _message = plugin.Config.Bind(s, "Message", "", "One line for players in the start menu, at most " + CardText.MessageChars + " characters.");
            _about = plugin.Config.Bind(s, "About", "", "A longer text, for example the rules, at most " + CardText.AboutChars + " characters. Write \\n for a new line.");
            _color = plugin.Config.Bind(s, "Color", "", "The card's colour as #RRGGBB. Empty: the menu's own.");
            _emblem = plugin.Config.Bind(s, "Emblem", "", "Prefab name of an item of the game whose icon stands for this server, for example TrophyEikthyr.");
            _showMods = plugin.Config.Bind(s, "ShowMods", false,
                "Show = Everyone only: also publish the mods the join check needs, with versions, so players see before joining whether they fit and what to install.");
            _showProgress = plugin.Config.Bind(s, "ShowProgress", true, "Show = Everyone only: also publish the world's day and the defeated bosses.");
        }

        /// <summary>
        /// Server: a line of this mod on the server's card ("Season: winter"), at most 100 characters; an empty text removes it.
        /// <paramref name="name"/> names the line within the mod. Call it whenever the value changes; a server has room for 16 lines,
        /// and a card shown to everyone for fewer. Does nothing for players.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void SetLine(string name, string text)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("The line needs a name.", "name");
            var key = new KeyValuePair<Assembly, string>(Assembly.GetCallingAssembly(), name);
            if (string.IsNullOrEmpty(text)) Lines.Remove(key); else Lines[key] = text;
        }

        private static ServerCard Build(bool forEveryone)
        {
            var card = new ServerCard
            {
                Message = Value(_message), About = Value(_about).Replace("\\n", "\n"), Color = Value(_color), Emblem = Value(_emblem),
                Runeskald = SemVer.Parse(RuneskaldPlugin.Version), Game = ModCompat.LocalTerms(),
            };
            // The mod's GUID is looked up here: while a mod's Awake runs, the plugin list does not know it yet.
            card.Lines.AddRange(Lines.Select(p => new CardLine(Content.ContentRegistry.OwnerGuid(p.Key.Key) + "/" + p.Key.Value, p.Value)).OrderBy(l => l.Key, StringComparer.Ordinal));
            if (!forEveryone || (_showProgress != null && _showProgress.Value))
            {
                if (EnvMan.instance != null && ZNet.instance != null) card.Day = EnvMan.instance.GetDay();
                if (ZoneSystem.instance != null) card.Bosses = BossKeys.Where(b => ZoneSystem.instance.GetGlobalKey(BossPrefix + b)).ToList();
            }
            if (!forEveryone || (_showMods != null && _showMods.Value)) card.Mods = new List<ModInfo>(ModCompat.LocalMods);
            return card;
        }

        private static string Value(ConfigEntry<string> e) { return e == null || e.Value == null ? "" : e.Value; }

        private const string BossPrefix = "defeated_";
        // The game's own list, so a boss a later game version adds is told too.
        private static readonly string[] BossKeys = Enum.GetNames(typeof(GlobalKeys)).Where(n => n.StartsWith(BossPrefix, StringComparison.Ordinal)).Select(n => n.Substring(BossPrefix.Length)).ToArray();

        /// <summary>The bosses the game knows, as used in <see cref="ServerCard.Bosses"/>, to show "3 of 8".</summary>
        public static IList<string> KnownBosses { get { return Array.AsReadOnly(BossKeys); } }

        // Accepted by the game: ban list, password and the join check passed.
        private static void PeerInfoPostfix(ZNet __instance, ZRpc rpc)
        {
            if (!__instance.IsServer() || _show == null || _show.Value == CardAudience.Off) return;
            NetPeer peer = RuneNet.Find(rpc);
            if (peer == null || !peer.Peer.IsReady() || SentTo.Contains(peer)) return;
            SemVer? theirs = ModCompat.ClientRuneskaldVersion(peer);
            if (!theirs.HasValue || theirs.Value < Since) return;
            SentTo.Add(peer);
            try { _channel.Send(peer, new ZPackage(ServerCardCodec.Write(Build(false)))); }
            catch (Exception e) { Log.WarnOnce("card-send", "The server card could not be sent to a visitor: " + e.Message); }
        }

        private static void RegisterServerPostfix(bool publicServer)
        {
            if (!Session.IsHeadless) return; // a player's own game has no Steam server that could answer
            _registered = true;
            _listed = publicServer;
            _nextPublish = 0;
            if (_show != null && _show.Value == CardAudience.Everyone && !publicServer)
                Log.Warn("[ServerCard] Show = Everyone, but this server is not on the public list (-public 0): Steam answers nobody, so only visitors get the card.");
        }

        private static void Publish()
        {
            _nextPublish = NetPeer.Now + PublishEverySeconds;
            try
            {
                var values = _show != null && _show.Value == CardAudience.Everyone ? CardRules.Pack(Build(true)) : new List<string>();
                string all = string.Join("\n", values.ToArray());
                if (all == (_published ?? "")) return;
                SteamRules.Publish(values, _publishedCount);
                bool first = string.IsNullOrEmpty(_published);
                _published = all;
                _publishedCount = values.Count;
                if (!_listed || (!first && values.Count > 0)) return; // unlisted: warned at the start; the day changed: not worth a line
                ServerCard check;
                Log.Info(values.Count == 0 ? "Server card: no longer shown to everyone."
                    : "Server card: shown to everyone, " + all.Length + " characters" + (CardRules.TryUnpack(Keyed(values), out check) && check.IsCut ? "; it was too large, so parts were left out (mod lines first, then the long text, then the mod list)." : "."));
            }
            catch (Exception e)
            {
                _registered = false;
                Log.Warn("The server card cannot be shown to everyone in this session: " + e.Message);
            }
        }

        private static Dictionary<string, string> Keyed(IList<string> values)
        {
            var d = new Dictionary<string, string>();
            for (int i = 0; i < values.Count; i++) d[CardRules.Key(i)] = values[i];
            return d;
        }

        // ---- client ----

        private sealed class Asked
        {
            internal readonly List<Action<ServerCardAnswer>> Waiting = new List<Action<ServerCardAnswer>>();
            internal ServerCard Card;
            internal DateTime Utc;
            internal double Until;
            internal bool Ready, Resolved;
            internal uint Ip;
            internal bool Resolving;
            internal ushort Port;
        }

        private static readonly Dictionary<string, Asked> Answers = new Dictionary<string, Asked>(StringComparer.Ordinal);
        private static CardMemory _memory;
        private static string _joining;

        /// <summary>
        /// Start menu: asks a server for its card. <paramref name="done"/> is always called, on a later frame, within about three
        /// seconds (longer when many are asked: eight at a time). Ask only for what the player looks at, not for whole server lists.
        /// The same server is asked at most once in 10 seconds; in between the last answer is given. The callback may come after the
        /// player left the screen: check that yours still exists.
        /// </summary>
        public static void Request(ServerJoinData server, Action<ServerCardAnswer> done)
        {
            if (done == null) throw new ArgumentNullException("done");
            string key = KeyOf(server);
            Asked a;
            if (Answers.TryGetValue(key, out a) && (!a.Ready || NetPeer.Now < a.Until)) { a.Waiting.Add(done); return; }
            a = new Asked();
            a.Waiting.Add(done);
            Answers[key] = a;
            if (!_active || !server.IsValid || server.m_type != ServerJoinDataType.Dedicated) { a.Ready = true; return; }
            a.Port = (ushort)(server.Dedicated.m_port + 1); // the game opens its Steam query port one above the game port
            a.Resolving = true;
            try
            {
                MultiBackendMatchmaking.GetServerIPAsync(server.Dedicated, (ok, address) =>
                {
                    // May come from another thread: only these two fields are set here.
                    if (ok && address.HasValue && address.Value.AddressRange == IPv6AddressRange.IPv4Mapped) a.Ip = address.Value.IPv4.m_value;
                    System.Threading.Volatile.Write(ref a.Resolved, true);
                });
            }
            catch (Exception e) { Log.WarnOnce("card-address", "A server's address could not be looked up: " + e.Message); a.Resolving = false; a.Ready = true; }
            a.Until = NetPeer.Now + 3; // for the name lookup; set again when the answer is here
        }

        private static void ClientTick()
        {
            foreach (var pair in Answers.ToArray())
            {
                var a = pair.Value;
                if (a.Resolving)
                {
                    bool resolved = System.Threading.Volatile.Read(ref a.Resolved);
                    if (!resolved && NetPeer.Now < a.Until) continue;
                    a.Resolving = false;
                    if (resolved && a.Ip != 0) AskSteam(a); else a.Ready = true;
                }
                if (!a.Ready) continue;
                if (a.Waiting.Count > 0)
                {
                    if (a.Until < NetPeer.Now) a.Until = NetPeer.Now + AskAgainSeconds;
                    var waiting = a.Waiting.ToArray();
                    a.Waiting.Clear();
                    var answer = Answer(pair.Key, a);
                    foreach (var w in waiting)
                    {
                        try { w(answer); }
                        catch (Exception e) { Log.Error("A mod's server card callback failed: " + e); }
                    }
                }
                else if (NetPeer.Now >= a.Until) Answers.Remove(pair.Key);
            }
            CallSteamTick();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void AskSteam(Asked a)
        {
            SteamRules.Ask(a.Ip, a.Port, values =>
            {
                ServerCard card;
                if (values != null && CardRules.TryUnpack(values, out card)) { a.Card = card; a.Utc = DateTime.UtcNow; }
                a.Until = 0;
                a.Ready = true;
            });
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CallSteamTick() { SteamRules.Tick(); }

        private static ServerCardAnswer Answer(string key, Asked a)
        {
            DateTime visitedUtc;
            ServerCard visited = Remembered(key, out visitedUtc);
            var r = new ServerCardAnswer { Card = a.Card ?? visited, Source = a.Card != null ? CardSource.Server : visited != null ? CardSource.LastVisit : CardSource.None, Utc = a.Card != null ? a.Utc : visitedUtc };
            List<CompatibilityProblem> problems;
            r.Verdict = Judge(r.Card, out problems);
            // A public card without mods, but this player was here before: judge on what the server said then.
            if (r.Verdict == CardVerdict.Unknown && a.Card != null && visited != null && visited.Mods != null)
            {
                visited.Game = a.Card.Game; // the game version is known from today
                r.Verdict = Judge(visited, out problems);
                r.ModsFromLastVisit = true;
            }
            else r.ModsFromLastVisit = r.Source == CardSource.LastVisit && visited.Mods != null;
            r.Problems = problems.AsReadOnly();
            return r;
        }

        private static CardVerdict Judge(ServerCard card, out List<CompatibilityProblem> problems)
        {
            return CardJudge.Judge(card, ModCompat.LocalTerms(), SemVer.Parse(RuneskaldPlugin.Version), HelloCodec.CurrentProtocol, ModCompat.LocalMods, out problems);
        }

        /// <summary>The card of the last visit without asking the server; null when there is none.</summary>
        public static ServerCard Remembered(ServerJoinData server, out DateTime visitedUtc) { return Remembered(KeyOf(server), out visitedUtc); }

        private static ServerCard Remembered(string key, out DateTime utc)
        {
            utc = default(DateTime);
            var e = Memory.Find(key);
            ServerCard card;
            if (e == null || !ServerCardCodec.TryRead(e.Data, out card)) return null;
            utc = e.SavedUtc;
            return card;
        }

        /// <summary>Deletes the remembered card of a server on this PC.</summary>
        public static void Forget(ServerJoinData server) { if (Memory.Remove(KeyOf(server))) SaveMemory(); }

        private static string KeyOf(ServerJoinData server)
        {
            return server.IsValid ? CardText.Clean(server.m_type + ":" + server, 300, false) : "";
        }

        private static void JoinServerPrefix(FejdStartup __instance) { _joining = KeyOf(__instance.GetServerToJoin()); }

        private static void OnCard(NetPeer from, ZPackage message)
        {
            if (Session.IsServer || string.IsNullOrEmpty(_joining)) return;
            byte[] data = message.GetArray();
            ServerCard card;
            if (!ServerCardCodec.TryRead(data, out card)) { Log.WarnOnce("card-read", "The server's card could not be read and was left out."); return; }
            Memory.Put(_joining, DateTime.UtcNow, data);
            SaveMemory();
        }

        // Not in the config folder: mod managers copy that one along when a player shares a profile, and this file names servers.
        private static string MemoryPath { get { return Path.Combine(Path.Combine(BepInEx.Paths.BepInExRootPath, "Runeskald"), "visited-servers.txt"); } }

        private static CardMemory Memory
        {
            get
            {
                if (_memory != null) return _memory;
                string text = "";
                try { if (File.Exists(MemoryPath)) text = File.ReadAllText(MemoryPath, Encoding.UTF8); }
                catch (Exception e) { Log.Warn("The cards of visited servers could not be read: " + e.Message); }
                return _memory = CardMemory.Read(text);
            }
        }

        private static void SaveMemory()
        {
            try
            {
                string path = MemoryPath, tmp = path + ".tmp";
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(tmp, Memory.Write(), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
            }
            catch (Exception e) { Log.WarnOnce("card-save", "The card of this server could not be saved: " + e.Message); }
        }

        /// <summary>For the console: this server's card, or how many servers are remembered.</summary>
        internal static IEnumerable<string> Describe()
        {
            yield return "Server card: " + (_active ? "on" : "OFF") + ", given to " + (_show == null ? "nobody" : _show.Value.ToString()) + (_publishedCount > 0 ? " (public, " + _published.Length + " characters)" : "")
                + ", lines of mods " + Lines.Count + ", remembered servers " + Memory.Entries.Count;
        }
    }
}
