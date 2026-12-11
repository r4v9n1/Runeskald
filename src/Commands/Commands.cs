using System;
using System.Collections.Generic;
using Runeskald.Core;
using Runeskald.Net;
using Runeskald.Pure;

namespace Runeskald.Commands
{
    /// <summary>Where a command runs.</summary>
    public enum CommandTarget
    {
        /// <summary>On the player's own game (the console's process).</summary>
        Local = 0,
        /// <summary>
        /// On the server. A client forwards it over Runeskald's network and prints the server's replies; on single player
        /// and a host it simply runs locally. The server checks access against the sender's own connection.
        /// </summary>
        Server = 1,
    }

    /// <summary>A console (F5) and chat ("/name") command.</summary>
    public sealed class CommandDef
    {
        /// <summary>The command word, lower case, no spaces. Prefix it with your mod's short name to avoid clashes.</summary>
        public string Name;
        public string Description = "";
        public CommandAccess Access = CommandAccess.Anyone;
        public CommandTarget Target = CommandTarget.Local;
        /// <summary>The command body. Use <see cref="CommandContext.Reply"/> to answer.</summary>
        public Action<CommandContext> Run;
        /// <summary>Optional tab completion for the first argument.</summary>
        public Func<List<string>> Options;
        /// <summary>Hidden from the "help" list.</summary>
        public bool Secret;
    }

    /// <summary>One run of a command.</summary>
    public sealed class CommandContext
    {
        private readonly Action<string> _reply;

        internal CommandContext(string name, string argsAll, NetPeer sender, bool isAdmin, Action<string> reply)
        {
            Name = name;
            ArgsAll = argsAll ?? "";
            Args = CommandLine.Split(ArgsAll);
            Sender = sender;
            IsAdmin = isAdmin;
            _reply = reply;
        }

        public readonly string Name;
        /// <summary>The arguments, split on spaces; "double quotes" keep words together.</summary>
        public readonly string[] Args;
        /// <summary>The whole text after the command word.</summary>
        public readonly string ArgsAll;
        /// <summary>
        /// For a server command: who sent it (<see cref="RuneNet.LocalPeer"/> on single player and a host). Null for a local command.
        /// </summary>
        public readonly NetPeer Sender;
        /// <summary>Whether the sender is admin (checked by the server for server commands).</summary>
        public readonly bool IsAdmin;

        /// <summary>Prints a line in the sender's console (and chat, when run from chat).</summary>
        public void Reply(string text) { if (_reply != null && text != null) _reply(text); }

        public int Count { get { return Args.Length; } }
        public string Arg(int index, string fallback = "") { return index >= 0 && index < Args.Length ? Args[index] : fallback; }

        public int ArgInt(int index, int fallback)
        {
            int v;
            return int.TryParse(Arg(index), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        public float ArgFloat(int index, float fallback)
        {
            float v;
            return float.TryParse(Arg(index).Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : fallback;
        }
    }

    /// <summary>
    /// Console and chat commands with real access checks. Admin-only commands are checked on the server against the
    /// sender's own connection (never a flag the client sends); single player and the host are admin.
    /// </summary>
    public static class ModCommands
    {
        private const string ChannelName = "runeskald/command";
        private const int MaxReplyLines = 200;
        private static readonly Dictionary<string, CommandDef> Defs = new Dictionary<string, CommandDef>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<string> Pending = new List<string>();
        private static Channel _channel;
        private static bool _active;
        private static System.Reflection.FieldInfo _terminalInitialized;
        private static System.Reflection.FieldInfo _commandsField;

        internal static void Init()
        {
            _channel = RuneNet.RegisterRequests(ChannelName, OnServerCommand, new ChannelOptions { Direction = ChannelDirection.Both, MaxMessageBytes = 256 * 1024 });
            System.Reflection.MethodInfo m;
            var members = new List<MemberInfoCheck>
            {
                MemberInfoCheck.Method(typeof(Terminal), "AddString", new[] { typeof(string) }, out m),
                MemberInfoCheck.Field(typeof(Terminal), "m_terminalInitialized", out _terminalInitialized),
                MemberInfoCheck.Field(typeof(Terminal), "commands", out _commandsField),
            };
            var specs = new List<PatchSpec>
            {
                PatchSpec.Of(typeof(Terminal), "InitTerminal", Type.EmptyTypes, PatchKind.Postfix, typeof(ModCommands), nameof(InitTerminalPostfix)),
            };
            _active = Patches.Apply("Commands", specs, members);
        }

        /// <summary>
        /// Registers a command. A name another mod registered is refused (returns false). A name the game uses is refused
        /// too: at once when the game's command table exists, otherwise (registration in Awake) when the game fills it,
        /// with an error in the log.
        /// </summary>
        public static bool Add(CommandDef def)
        {
            if (def == null) throw new ArgumentNullException("def");
            if (string.IsNullOrEmpty(def.Name) || def.Name.IndexOf(' ') >= 0) throw new ArgumentException("A command needs a name without spaces");
            if (def.Run == null) throw new ArgumentException("Command '" + def.Name + "' has no Run");
            if (!_active) { Log.Error("Command '" + def.Name + "' not added: the Commands module is off."); return false; }
            string name = def.Name.ToLowerInvariant();
            switch (CommandAdmissionRules.Admit(name, Defs.ContainsKey(name), GameTableReady, VanillaHas))
            {
                case CommandAdmission.RefusedDuplicate:
                    Log.Error("Command '" + name + "' is already registered by another mod; " + Owner() + " must pick another name.");
                    return false;
                case CommandAdmission.RefusedGame:
                    Log.Error("Command '" + name + "' is a game command; " + Owner() + " must pick another name.");
                    return false;
                case CommandAdmission.Queued:
                    // The game fills its command table on the first Terminal.Awake, after plugins load: the name is
                    // checked against it then (InitTerminalPostfix), so a game command never silently replaces ours.
                    Defs[name] = def;
                    Pending.Add(name);
                    return true;
            }
            if (!CreateInGame(name, def)) return false;
            Defs[name] = def;
            return true;
        }

        /// <summary>True once the game filled its own command table (Terminal.InitTerminal ran).</summary>
        private static bool GameTableReady
        {
            get
            {
                try { return _terminalInitialized != null && (bool)_terminalInitialized.GetValue(null); }
                catch (Exception) { return false; }
            }
        }

        private static void InitTerminalPostfix()
        {
            if (Pending.Count == 0) return;
            var names = new List<string>(Pending);
            Pending.Clear();
            foreach (var name in names)
            {
                CommandDef def;
                if (!Defs.TryGetValue(name, out def)) continue;
                if (VanillaHas(name))
                {
                    Defs.Remove(name);
                    Log.Error("Command '" + name + "' is a game command; the mod's command was not added. Pick another name.");
                    continue;
                }
                if (!CreateInGame(name, def)) Defs.Remove(name);
            }
        }

        private static bool CreateInGame(string name, CommandDef def)
        {
            try
            {
                Terminal.ConsoleOptionsFetcher fetch = null;
                if (def.Options != null)
                {
                    var options = def.Options;
                    fetch = () => { try { return options() ?? new List<string>(); } catch (Exception) { return new List<string>(); } };
                }
                // The game's constructor adds the command to its table. Access is checked by Runeskald, not by the game flags.
                new Terminal.ConsoleCommand(name, def.Description ?? "", (Terminal.ConsoleEvent)(args => RunFromTerminal(def, args)),
                    isCheat: false, isNetwork: def.Target == CommandTarget.Server, onlyServer: false, isSecret: def.Secret,
                    allowInDevBuild: true, optionsFetcher: fetch, alwaysRefreshTabOptions: fetch != null); // options can change (players, items)
                return true;
            }
            catch (Exception e)
            {
                Log.Error("Command '" + name + "' could not be added to the game console: " + e.Message);
                return false;
            }
        }

        internal static int Count { get { return Defs.Count; } }

        private static bool VanillaHas(string name)
        {
            var dict = _commandsField != null ? _commandsField.GetValue(null) as System.Collections.IDictionary : null;
            return dict != null && dict.Contains(name);
        }

        private static string Owner()
        {
            var st = new System.Diagnostics.StackTrace();
            foreach (var frame in st.GetFrames() ?? new System.Diagnostics.StackFrame[0])
            {
                var t = frame.GetMethod() != null ? frame.GetMethod().DeclaringType : null;
                if (t != null && t.Assembly != typeof(ModCommands).Assembly) return t.Assembly.GetName().Name;
            }
            return "the mod";
        }

        private static void RunFromTerminal(CommandDef def, Terminal.ConsoleEventArgs args)
        {
            Terminal terminal = args.Context;
            Action<string> print = text => { if (terminal != null) terminal.AddString(text); };
            string argsAll = args.ArgsAll ?? "";

            if (def.Target == CommandTarget.Server && Session.IsClient)
            {
                if (RuneNet.ServerPeer == null) { print("Not connected to a server."); return; }
                if (Compat.ModCompat.ServerHas(RuneskaldPlugin.Guid) == Compat.ServerModState.Absent) { print("The server does not have Runeskald, so '" + def.Name + "' cannot run there."); return; }
                if (def.Access == CommandAccess.AdminOnly && !Session.LocalIsAdmin) { print("'" + def.Name + "' is for admins only."); return; }
                var pkg = new ZPackage();
                pkg.Write(def.Name.ToLowerInvariant());
                pkg.Write(argsAll);
                _channel.RequestFromServer(pkg, (from, reply) => PrintReply(reply, print), () => print("No answer from the server for '" + def.Name + "'."));
                return;
            }

            bool admin = Session.LocalIsAdmin || !Session.IsActive;
            if (!CommandRules.Allowed(def.Access, admin)) { print("'" + def.Name + "' is for admins only."); return; }
            NetPeer sender = def.Target == CommandTarget.Server ? RuneNet.LocalPeer : null;
            Execute(def, argsAll, sender, admin, print);
        }

        private static ZPackage OnServerCommand(NetPeer from, ZPackage request)
        {
            var lines = new List<string>();
            string name, argsAll;
            try { name = request.ReadString(); argsAll = request.ReadString(); }
            catch (Exception) { return null; }
            if (!Session.IsServer) return null;
            CommandDef def;
            if (!Defs.TryGetValue(name ?? "", out def) || def.Target != CommandTarget.Server)
                lines.Add("The server has no command '" + name + "'.");
            else if (!CommandRules.Allowed(def.Access, from.IsAdmin))
            {
                Log.Warn(from + " tried admin command '" + name + "'; refused.");
                lines.Add("'" + name + "' is for admins only.");
            }
            else
            {
                Log.Info(from + " ran server command: " + name + " " + argsAll);
                Execute(def, argsAll, from, from.IsAdmin, text => { if (lines.Count < MaxReplyLines) lines.Add(text); });
            }
            var reply = new ZPackage();
            reply.Write(lines.Count);
            foreach (var l in lines) reply.Write(l.Length > 2000 ? l.Substring(0, 2000) : l);
            return reply;
        }

        private static void PrintReply(ZPackage reply, Action<string> print)
        {
            try
            {
                int n = reply.ReadInt();
                if (n < 0 || n > MaxReplyLines) return;
                for (int i = 0; i < n; i++) print(reply.ReadString());
            }
            catch (Exception) { print("The server's answer could not be read."); }
        }

        private static void Execute(CommandDef def, string argsAll, NetPeer sender, bool admin, Action<string> reply)
        {
            var ctx = new CommandContext(def.Name.ToLowerInvariant(), argsAll, sender, admin, reply);
            try { def.Run(ctx); }
            catch (Exception e)
            {
                Log.Error("Command '" + def.Name + "' failed: " + e);
                reply("'" + def.Name + "' failed: " + e.Message);
            }
        }
    }
}
