using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Runeskald.Pure
{
    /// <summary>What the admin panel and the admin queries may do in the current session.</summary>
    internal sealed class AdminFeatures
    {
        public bool ShowPanel;
        public bool QueryServer;
        public bool Edit;
        public bool ShowPlayers;
        /// <summary>Why QueryServer is false (empty when it is true).</summary>
        public string Reason = "";
        /// <summary>The answer RequestEdit gives at once when Edit is false.</summary>
        public ConfigEditResult EditRefusal = ConfigEditResult.NotConnected;
    }

    internal enum PanelHotkeyAction { None, Open, Close }

    /// <summary>Which admin features a session has, and what the panel hotkey does.</summary>
    internal static class AdminRules
    {
        /// <summary>
        /// Whether the admin list the server sent holds this player, read the way the server reads its adminlist.txt
        /// (ZNet.ListContainsId): the full id ("Steam_7656...") or, for Steam, the bare number. The game's own client check
        /// (ZNet.LocalPlayerIsAdminOrHost) knows only the full id, so on a server whose list holds bare numbers the server
        /// treats the player as admin while the client did not.
        /// </summary>
        public static bool AdminListHas(IList<string> list, string platform, string userId, string fullId)
        {
            if (list == null || string.IsNullOrEmpty(userId)) return false;
            if (!string.IsNullOrEmpty(fullId) && list.Contains(fullId)) return true;
            return platform == "Steam" && list.Contains(userId);
        }

        /// <summary>The first Runeskald version whose server answers admin queries and edit results.</summary>
        public static readonly SemVer FirstServerVersionWithAdmin = new SemVer(1, 1, 0);

        /// <param name="kind">This process's session kind.</param>
        /// <param name="localIsAdmin">Whether the local player is on the server's admin list.</param>
        /// <param name="serverHasRuneskald">Client: whether the server runs Runeskald; null while unknown.</param>
        /// <param name="serverRuneskald">Client: the server's Runeskald version, when known.</param>
        public static AdminFeatures Features(SessionKind kind, bool localIsAdmin, bool? serverHasRuneskald, SemVer? serverRuneskald)
        {
            var f = new AdminFeatures();
            switch (kind)
            {
                case SessionKind.None:
                    f.Reason = "not in a game";
                    f.EditRefusal = ConfigEditResult.NotConnected;
                    return f;
                case SessionKind.DedicatedServer:
                    // The server answers queries; it has no panel and no one to ask.
                    f.Reason = "this is the server";
                    f.EditRefusal = ConfigEditResult.NotConnected;
                    return f;
                case SessionKind.SinglePlayer:
                case SessionKind.Host:
                    f.ShowPanel = f.QueryServer = f.Edit = f.ShowPlayers = true;
                    return f;
            }
            // A client.
            f.ShowPanel = true;
            if (!serverHasRuneskald.HasValue)
            {
                f.Reason = "the server's mods are not known yet";
                f.EditRefusal = ConfigEditResult.NotConnected;
                return f;
            }
            if (!serverHasRuneskald.Value)
            {
                f.Reason = "the server has no Runeskald";
                f.EditRefusal = ConfigEditResult.NotConnected;
                return f;
            }
            if (!serverRuneskald.HasValue || serverRuneskald.Value < FirstServerVersionWithAdmin)
            {
                f.Reason = "server Runeskald " + (serverRuneskald.HasValue ? serverRuneskald.Value.ToString() : "version unknown")
                    + ": update it to " + FirstServerVersionWithAdmin + " or newer for admin features";
                f.EditRefusal = ConfigEditResult.ServerTooOld;
                return f;
            }
            if (!localIsAdmin)
            {
                f.Reason = "you are not on the server's admin list";
                f.EditRefusal = ConfigEditResult.NotAdmin;
                return f;
            }
            f.QueryServer = f.Edit = f.ShowPlayers = true;
            return f;
        }

        /// <summary>The panel hotkey always closes an open panel, and opens it only inside a session with no game window open.</summary>
        public static PanelHotkeyAction HotkeyAction(bool panelOpen, bool gameMenuOpen, bool inSession)
        {
            if (panelOpen) return PanelHotkeyAction.Close;
            if (inSession && !gameMenuOpen) return PanelHotkeyAction.Open;
            return PanelHotkeyAction.None;
        }
    }

    /// <summary>Whether the server sends an edit result to the client that sent the edit.</summary>
    internal static class EditResultRules
    {
        /// <summary>
        /// Only to the local player and to clients whose Runeskald knows the result channel (1.1.0 or newer): an older
        /// client would refuse the unknown channel and stop logging the server's later refusals.
        /// </summary>
        public static bool ShouldSend(bool senderIsLocal, SemVer? senderRuneskald)
        {
            if (senderIsLocal) return true;
            return senderRuneskald.HasValue && senderRuneskald.Value >= AdminRules.FirstServerVersionWithAdmin;
        }
    }

    /// <summary>The server's verdict on one admin edit.</summary>
    internal static class ConfigEditRules
    {
        public static ConfigEditResult Decide(bool entryKnown, bool serverOnly, bool parsed, bool inRange, bool equalsCurrent)
        {
            if (!entryKnown) return ConfigEditResult.UnknownEntry;
            if (serverOnly) return ConfigEditResult.ServerOnly;
            if (!parsed) return ConfigEditResult.BadValue;
            if (!inRange) return ConfigEditResult.OutOfRange;
            if (equalsCurrent) return ConfigEditResult.Unchanged;
            return ConfigEditResult.Applied;
        }
    }

    /// <summary>The client's own check of an edit before it is sent, so an obvious mistake never travels.</summary>
    internal static class ConfigEditForm
    {
        public const int MaxTextBytes = 64 * 1024;

        public static bool Check(ConfigValueKind kind, string text, string min, string max, IList<string> options, out string normalized, out string error)
        {
            normalized = null; error = null;
            text = text ?? "";
            switch (kind)
            {
                case ConfigValueKind.Bool:
                {
                    string t = text.Trim();
                    if (string.Equals(t, "true", StringComparison.OrdinalIgnoreCase)) { normalized = "true"; return true; }
                    if (string.Equals(t, "false", StringComparison.OrdinalIgnoreCase)) { normalized = "false"; return true; }
                    error = "'" + Short(text) + "' is not true or false";
                    return false;
                }
                case ConfigValueKind.Integer:
                {
                    decimal v;
                    if (!decimal.TryParse(text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out v))
                    {
                        error = "'" + Short(text) + "' is not a whole number";
                        return false;
                    }
                    if (!InRange(v, min, max, out error)) return false;
                    normalized = v.ToString(CultureInfo.InvariantCulture);
                    return true;
                }
                case ConfigValueKind.Decimal:
                {
                    string t = text.Trim().Replace(',', '.');
                    double d;
                    if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out d) || double.IsNaN(d) || double.IsInfinity(d))
                    {
                        error = "'" + Short(text) + "' is not a number";
                        return false;
                    }
                    if (!InRange(d, min, max, out error)) return false;
                    normalized = t;
                    return true;
                }
                case ConfigValueKind.Choice:
                {
                    string t = text.Trim();
                    if (options != null)
                        foreach (var o in options)
                            if (string.Equals(o, t, StringComparison.OrdinalIgnoreCase)) { normalized = o; return true; }
                    error = "'" + Short(text) + "' is not one of: " + (options == null ? "" : string.Join(", ", new List<string>(options).ToArray()));
                    return false;
                }
                default:
                    if (Encoding.UTF8.GetByteCount(text) > MaxTextBytes) { error = "text longer than 64 KiB"; return false; }
                    normalized = text;
                    return true;
            }
        }

        private static bool InRange(decimal v, string min, string max, out string error)
        {
            error = null;
            decimal lo, hi;
            if (!string.IsNullOrEmpty(min) && decimal.TryParse(min, NumberStyles.Float, CultureInfo.InvariantCulture, out lo) && v < lo) { error = v.ToString(CultureInfo.InvariantCulture) + " is below the lowest allowed value " + min; return false; }
            if (!string.IsNullOrEmpty(max) && decimal.TryParse(max, NumberStyles.Float, CultureInfo.InvariantCulture, out hi) && v > hi) { error = v.ToString(CultureInfo.InvariantCulture) + " is above the highest allowed value " + max; return false; }
            return true;
        }

        private static bool InRange(double v, string min, string max, out string error)
        {
            error = null;
            double lo, hi;
            if (!string.IsNullOrEmpty(min) && double.TryParse(min, NumberStyles.Float, CultureInfo.InvariantCulture, out lo) && v < lo) { error = v.ToString(CultureInfo.InvariantCulture) + " is below the lowest allowed value " + min; return false; }
            if (!string.IsNullOrEmpty(max) && double.TryParse(max, NumberStyles.Float, CultureInfo.InvariantCulture, out hi) && v > hi) { error = v.ToString(CultureInfo.InvariantCulture) + " is above the highest allowed value " + max; return false; }
            return true;
        }

        private static string Short(string s) { return s.Length > 40 ? s.Substring(0, 40) + "..." : s; }
    }

    /// <summary>
    /// Client: the edits waiting for the server's answer, from both edit paths (the panel's RequestEdit and a change made
    /// in ConfigurationManager while admin). The server answers in receive order, so an answer belongs to the oldest
    /// waiting edit of the same entry.
    /// </summary>
    internal sealed class EditTracker
    {
        private sealed class Pending
        {
            public string Key;
            public double Deadline;
            public Action<ConfigEditResult, string> Callback;
        }

        private readonly List<Pending> _pending = new List<Pending>();

        /// <summary>A callback threw; the tracker keeps going.</summary>
        public Action<Exception> CallbackError;

        public int PendingCount { get { return _pending.Count; } }

        public static string Key(string configId, string section, string key) { return (configId ?? "") + "\n" + (section ?? "") + "\n" + (key ?? ""); }

        /// <summary>Adds a waiting edit. <paramref name="callback"/> may be null (an edit made outside the panel).</summary>
        public void Add(string key, double now, double timeoutSeconds, Action<ConfigEditResult, string> callback)
        {
            _pending.Add(new Pending { Key = key, Deadline = now + Math.Max(1.0, timeoutSeconds), Callback = callback });
        }

        /// <summary>
        /// Gives an answer to the oldest waiting edit of <paramref name="key"/>. Returns 0 when none waited (a late answer),
        /// 1 when it matched an edit without a callback, 2 when a callback got it.
        /// </summary>
        public int Answer(string key, ConfigEditResult result, string valueInForce)
        {
            for (int i = 0; i < _pending.Count; i++)
            {
                if (!string.Equals(_pending[i].Key, key, StringComparison.Ordinal)) continue;
                var p = _pending[i];
                _pending.RemoveAt(i);
                if (p.Callback == null) return 1;
                Invoke(p, result, valueInForce);
                return 2;
            }
            return 0;
        }

        /// <summary>Ends every edit whose time ran out with NoAnswer.</summary>
        public void Tick(double now)
        {
            if (_pending.Count == 0) return;
            List<Pending> late = null;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                if (now < _pending[i].Deadline) continue;
                (late ?? (late = new List<Pending>())).Insert(0, _pending[i]);
                _pending.RemoveAt(i);
            }
            if (late != null) foreach (var p in late) Invoke(p, ConfigEditResult.NoAnswer, null);
        }

        /// <summary>Ends every waiting edit with <paramref name="result"/> (session end).</summary>
        public void Reset(ConfigEditResult result)
        {
            var all = new List<Pending>(_pending);
            _pending.Clear();
            foreach (var p in all) Invoke(p, result, null);
        }

        private void Invoke(Pending p, ConfigEditResult result, string value)
        {
            if (p.Callback == null) return;
            try { p.Callback(result, value); }
            catch (Exception e) { if (CallbackError != null) CallbackError(e); }
        }
    }

    /// <summary>One mod across the server and its players.</summary>
    internal sealed class ModMatrixRow
    {
        public string Guid = "";
        public string Name = "";
        /// <summary>Null when the server does not have the mod (only players do).</summary>
        public SemVer? ServerVersion;
        /// <summary>Players whose mods are known.</summary>
        public int PlayersKnown;
        /// <summary>Players with the server's version.</summary>
        public int PlayersSame;
        /// <summary>Players without Runeskald or whose list was not shown.</summary>
        public int PlayersUnknown;
        public List<string> Different = new List<string>();
        public List<string> Missing = new List<string>();
        public List<string> ExtraOn = new List<string>();

        public string Describe()
        {
            var sb = new StringBuilder();
            sb.Append(Guid);
            if (!string.Equals(Name, Guid, StringComparison.Ordinal)) sb.Append(' ').Append(Name);
            if (ServerVersion.HasValue)
            {
                sb.Append(", server ").Append(ServerVersion.Value).Append(", ").Append(PlayersSame).Append(" of ").Append(PlayersKnown).Append(" players same");
                if (Different.Count > 0) sb.Append(", different: ").Append(string.Join(", ", Different.ToArray()));
                if (Missing.Count > 0) sb.Append(", missing: ").Append(string.Join(", ", Missing.ToArray()));
            }
            else sb.Append(", not on the server, installed on: ").Append(string.Join(", ", ExtraOn.ToArray()));
            if (PlayersUnknown > 0) sb.Append(", unknown: ").Append(PlayersUnknown);
            return sb.ToString();
        }
    }

    /// <summary>Compares the server's mods with every player's mods.</summary>
    internal static class ModMatrix
    {
        /// <param name="serverMods">The server process's mods.</param>
        /// <param name="peers">The players (the server process row, if passed, is skipped).</param>
        public static List<ModMatrixRow> Build(IList<ModInfo> serverMods, IList<PeerSummary> peers)
        {
            var rows = new List<ModMatrixRow>();
            var byGuid = new Dictionary<string, ModMatrixRow>(StringComparer.Ordinal);
            if (serverMods != null)
                foreach (var m in serverMods)
                {
                    if (m == null || byGuid.ContainsKey(m.Guid)) continue;
                    var row = new ModMatrixRow { Guid = m.Guid, Name = m.Name ?? m.Guid, ServerVersion = m.Version };
                    byGuid[m.Guid] = row;
                    rows.Add(row);
                }
            var players = new List<PeerSummary>();
            if (peers != null) foreach (var p in peers) if (p != null && !p.IsServerProcess) players.Add(p);
            foreach (var p in players)
            {
                bool known = p.HasRuneskald && p.ModsShown;
                var have = new Dictionary<string, ModInfo>(StringComparer.Ordinal);
                if (known && p.Mods != null) foreach (var m in p.Mods) if (m != null) have[m.Guid] = m;
                foreach (var row in rows)
                {
                    if (!row.ServerVersion.HasValue) continue;
                    if (!known) { row.PlayersUnknown++; continue; }
                    row.PlayersKnown++;
                    ModInfo pm;
                    if (!have.TryGetValue(row.Guid, out pm)) row.Missing.Add("#" + p.Number);
                    else if (pm.Version == row.ServerVersion.Value) row.PlayersSame++;
                    else row.Different.Add("#" + p.Number + " " + p.PlayerName + " " + pm.Version);
                }
                if (!known) continue;
                foreach (var m in have.Values)
                {
                    if (byGuid.ContainsKey(m.Guid) && byGuid[m.Guid].ServerVersion.HasValue) continue;
                    ModMatrixRow extra;
                    if (!byGuid.TryGetValue(m.Guid, out extra))
                    {
                        extra = new ModMatrixRow { Guid = m.Guid, Name = m.Name ?? m.Guid };
                        byGuid[m.Guid] = extra;
                        rows.Add(extra);
                    }
                    extra.ExtraOn.Add("#" + p.Number + " " + m.Version);
                }
            }
            return rows;
        }

        /// <summary>One player's differences against the server's mods, one line each.</summary>
        public static List<string> PeerDifferences(IList<ModInfo> serverMods, PeerSummary peer)
        {
            var lines = new List<string>();
            if (peer == null) return lines;
            if (!peer.HasRuneskald) { lines.Add("no Runeskald: mods unknown"); return lines; }
            if (!peer.ModsShown) { lines.Add("mods not shown (the answer was too large)"); return lines; }
            var server = new Dictionary<string, ModInfo>(StringComparer.Ordinal);
            if (serverMods != null) foreach (var m in serverMods) if (m != null) server[m.Guid] = m;
            var have = new Dictionary<string, ModInfo>(StringComparer.Ordinal);
            if (peer.Mods != null) foreach (var m in peer.Mods) if (m != null) have[m.Guid] = m;
            foreach (var s in server.Values)
            {
                ModInfo m;
                if (!have.TryGetValue(s.Guid, out m)) lines.Add("missing: " + s.Guid + " " + s.Version);
                else if (m.Version != s.Version) lines.Add("different: " + s.Guid + " " + m.Version + " (server " + s.Version + ")");
            }
            foreach (var m in have.Values) if (!server.ContainsKey(m.Guid)) lines.Add("not on the server: " + m.Guid + " " + m.Version);
            return lines;
        }
    }
}
