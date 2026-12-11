using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using Runeskald.Admin;
using Runeskald.Compat;
using Runeskald.Core;
using Runeskald.Input;
using Runeskald.Pure;
using Runeskald.Sync;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Runeskald.UI
{
    /// <summary>
    /// The in-game Runeskald panel (hotkey: Runeskald config "Admin panel / Hotkey", default Ctrl+F7). Lists every Runeskald
    /// mod on the server and each player, every synced config entry with its server value (admins edit ServerEnforced
    /// values live), and writes the support report. Mods add their own tabs with AddTab. Never shown on a dedicated server;
    /// in single player and on a host the local player is admin.
    /// </summary>
    public static class AdminPanel
    {
        internal const string ModsTabId = "runeskald.mods";
        internal const string PlayersTabId = "runeskald.players";
        internal const string ConfigTabId = "runeskald.config";
        internal const string ReportTabId = "runeskald.report";

        private static readonly Vector2 WindowSize = new Vector2(960, 640);
        private const float TabColumnWidth = 160f;
        private const float TabHeight = 30f;
        internal const float TextSize = 15f;
        internal const float RowHeight = 26f;

        private static readonly List<AdminTab> Tabs = new List<AdminTab>();
        private static RectTransform _window;
        private static RectTransform _tabColumn;
        private static TextMeshProUGUI _status;
        private static AdminTab _current;
        private static bool _visible;
        private static ConfigEntry<KeyboardShortcut> _hotkey;
        private static ConfigEntry<int> _keepReports;
        private static string _lastReport = "";

        /// <summary>True while the panel is shown.</summary>
        public static bool IsOpen { get { return _window != null && _window.gameObject.activeSelf; } }

        /// <summary>The panel was shown (true) or hidden (false).</summary>
        public static event Action<bool> VisibilityChanged;

        /// <summary>How many support reports are kept in BepInEx/Runeskald/reports.</summary>
        internal static int KeepReports { get { return _keepReports != null ? _keepReports.Value : 10; } }

        internal static void Init()
        {
            var config = RuneskaldPlugin.Instance != null ? RuneskaldPlugin.Instance.Config : null;
            if (config != null)
            {
                _hotkey = config.Bind("Admin panel", "Hotkey", new KeyboardShortcut(KeyCode.F7, KeyCode.LeftControl),
                    "Opens and closes the Runeskald panel (mods, players, synced configs, support report).");
                _keepReports = config.Bind("Report", "Keep files", 10,
                    new ConfigDescription("How many support reports (runeskald report) are kept in BepInEx/Runeskald/reports.", new AcceptableValueRange<int>(1, 100)));
            }
            AddBuiltIn(ModsTabId, "Mods", BuildModsTab, 0, false, null);
            AddBuiltIn(PlayersTabId, "Players", BuildPlayersTab, 1, true, () => AdminQueries.CurrentFeatures().ShowPlayers);
            AddBuiltIn(ConfigTabId, "Config", BuildConfigTab, 2, false, null);
            AddBuiltIn(ReportTabId, "Report", BuildReportTab, 3, false, null);
            Session.Ended += DestroyWindow;
            ConfigSync.EditAnswered += OnEditAnswered;
            if (!Session.IsHeadless && _hotkey != null)
                Hotkeys.Add(_hotkey, OnHotkey, new HotkeyOptions { AllowInMenus = true, RequirePlayer = false });
        }

        private static void AddBuiltIn(string id, string title, Action<AdminTabContext> build, int order, bool adminOnly, Func<bool> visible)
        {
            var tab = new AdminTab(id, title, build, new AdminTabOptions { AdminOnly = adminOnly, Order = order }, "Runeskald")
            {
                RefreshOnShow = true,
                ExtraVisible = visible,
            };
            Tabs.Add(tab);
            SortTabs();
        }

        private static void OnHotkey()
        {
            switch (AdminRules.HotkeyAction(IsOpen, InputState.IsMenuOpen, Session.IsActive))
            {
                case PanelHotkeyAction.Open: Open(); break;
                case PanelHotkeyAction.Close: Close(); break;
            }
        }

        /// <summary>Shows the panel (in a game session only; never on a dedicated server).</summary>
        public static void Open()
        {
            if (Session.IsHeadless || !AdminQueries.CurrentFeatures().ShowPanel) return;
            if (!EnsureWindow()) return;
            if (!_window.gameObject.activeSelf)
            {
                _window.gameObject.SetActive(true);
                _window.SetAsLastSibling();
            }
            RebuildTabList();
            var tab = _current != null && IsTabVisible(_current) ? _current : FirstVisible();
            if (tab != null) Select(tab, true);
        }

        /// <summary>Hides the panel.</summary>
        public static void Close()
        {
            if (_window != null && _window.gameObject.activeSelf) _window.gameObject.SetActive(false);
        }

        /// <summary>Opens the panel when closed, closes it when open.</summary>
        public static void Toggle()
        {
            if (IsOpen) Close(); else Open();
        }

        /// <summary>
        /// Adds a tab. <paramref name="build"/> runs when the tab is shown the first time in a panel's life, and again on
        /// Refresh or AdminTabContext.Rebuild. A duplicate id is refused: logged, returns null. Safe to call in Awake.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static AdminTab AddTab(string id, string title, Action<AdminTabContext> build, AdminTabOptions options = null)
        {
            return AddTab(id, title, build, options, CallerName(Assembly.GetCallingAssembly()));
        }

        /// <summary>Adds a tab whose id is the calling assembly's name + "/" + title.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static AdminTab AddTab(string title, Action<AdminTabContext> build)
        {
            string owner = CallerName(Assembly.GetCallingAssembly());
            return AddTab(owner + "/" + title, title, build, null, owner);
        }

        private static string CallerName(Assembly a)
        {
            try { return a.GetName().Name; } catch (Exception) { return "unknown"; }
        }

        private static AdminTab AddTab(string id, string title, Action<AdminTabContext> build, AdminTabOptions options, string owner)
        {
            if (string.IsNullOrEmpty(id)) { Log.Warn("AdminPanel.AddTab from " + owner + ": empty id; refused."); return null; }
            if (build == null) { Log.Warn("AdminPanel.AddTab '" + id + "' from " + owner + ": no build action; refused."); return null; }
            if (Find(id) != null) { Log.Warn("AdminPanel.AddTab: a tab with id '" + id + "' exists already; refused (" + owner + ")."); return null; }
            var tab = new AdminTab(id, string.IsNullOrEmpty(title) ? id : title, build, options ?? new AdminTabOptions(), owner);
            Tabs.Add(tab);
            SortTabs();
            if (IsOpen) RebuildTabList();
            return tab;
        }

        /// <summary>Removes a tab; false when no tab has that id. Removing the shown tab switches to Mods.</summary>
        public static bool RemoveTab(string id)
        {
            var tab = Find(id);
            if (tab == null) return false;
            Tabs.Remove(tab);
            bool wasCurrent = tab == _current;
            if (wasCurrent)
            {
                _current = null;
                RunHidden(tab);
            }
            tab.DestroyContent();
            if (IsOpen)
            {
                RebuildTabList();
                if (wasCurrent)
                {
                    var next = Find(ModsTabId) ?? FirstVisible();
                    if (next != null) Select(next, true);
                }
            }
            return true;
        }

        /// <summary>Opens the panel on the tab with that id.</summary>
        public static void ShowTab(string id)
        {
            var tab = Find(id);
            if (tab == null) { Log.Warn("AdminPanel.ShowTab: no tab '" + id + "'."); return; }
            Open();
            if (!IsOpen) return;
            if (!IsTabVisible(tab)) { SetStatus("The tab '" + tab.Title + "' is for admins only."); return; }
            Select(tab, true);
        }

        internal static AdminTab Find(string id)
        {
            foreach (var t in Tabs) if (string.Equals(t.Id, id, StringComparison.Ordinal)) return t;
            return null;
        }

        internal static bool IsCurrent(AdminTab tab) { return tab != null && tab == _current && IsOpen; }

        internal static void SetStatus(string text)
        {
            if (_status != null) _status.text = text ?? "";
        }

        private static void SortTabs()
        {
            Tabs.Sort((a, b) =>
            {
                int c = a.Options.Order.CompareTo(b.Options.Order);
                return c != 0 ? c : string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
            });
        }

        private static bool IsTabVisible(AdminTab t)
        {
            if (t.Options.AdminOnly && !Session.LocalIsAdmin) return false;
            if (t.ExtraVisible != null)
            {
                try { if (!t.ExtraVisible()) return false; }
                catch (Exception) { return false; }
            }
            return true;
        }

        private static AdminTab FirstVisible()
        {
            foreach (var t in Tabs) if (IsTabVisible(t)) return t;
            return null;
        }

        // ---------------- window ----------------

        private static bool EnsureWindow()
        {
            if (_window == null)
            {
                _window = GameUI.CreateWindow("Runeskald.AdminPanel", WindowSize, "Runeskald", true, true);
                _window.gameObject.AddComponent<AdminPanelWatcher>();
                GameUI.CloseOnEscape(_window.gameObject);

                _status = GameUI.CreateText(_window, "", TextSize);
                var srt = _status.rectTransform;
                srt.anchorMin = new Vector2(0, 0); srt.anchorMax = new Vector2(1, 0); srt.pivot = new Vector2(0.5f, 0);
                srt.sizeDelta = new Vector2(-40, 32); srt.anchoredPosition = new Vector2(0, 12);
                _status.textWrappingMode = TextWrappingModes.Normal;
                _status.color = new Color(0.9f, 0.85f, 0.7f);
            }
            // A window made before the inventory existed (Open from a Session.Started handler) gets its controls on the
            // next Open, instead of staying without tabs for the rest of the session.
            if (_tabColumn != null) return true;
            if (InventoryGui.instance == null)
            {
                SetStatus("Open the panel after the world has loaded.");
                return true;
            }
            SetStatus("");
            var close = GameUI.CreateButton(_window, "X", Close, new Vector2(34, 30));
            if (close != null)
            {
                var crt = (RectTransform)close.transform;
                crt.anchorMin = crt.anchorMax = crt.pivot = new Vector2(1, 1);
                crt.anchoredPosition = new Vector2(-14, -12);
            }
            var column = new GameObject("Tabs", typeof(RectTransform), typeof(VerticalLayoutGroup));
            _tabColumn = (RectTransform)column.transform;
            _tabColumn.SetParent(_window, false);
            _tabColumn.anchorMin = new Vector2(0, 0); _tabColumn.anchorMax = new Vector2(0, 1); _tabColumn.pivot = new Vector2(0, 1);
            _tabColumn.offsetMin = new Vector2(20, 56); _tabColumn.offsetMax = new Vector2(20 + TabColumnWidth, -60);
            var layout = column.GetComponent<VerticalLayoutGroup>();
            layout.spacing = 4f;
            layout.childAlignment = TextAnchor.UpperLeft;
            layout.childControlWidth = true; layout.childControlHeight = true;
            layout.childForceExpandWidth = true; layout.childForceExpandHeight = false;
            return true;
        }

        private static void RebuildTabList()
        {
            if (_tabColumn == null) return;
            foreach (Transform child in _tabColumn)
            {
                child.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(child.gameObject);
            }
            foreach (var t in Tabs)
            {
                if (!IsTabVisible(t)) continue;
                var tab = t;
                var b = GameUI.CreateButton(_tabColumn, t.Title, () => Select(tab, true), new Vector2(TabColumnWidth - 5f, TabHeight));
                if (b == null) continue;
                AdminTabContext.SetButtonText(b, 16f);
                var le = b.gameObject.AddComponent<LayoutElement>();
                le.preferredHeight = TabHeight; le.minHeight = TabHeight;
                b.interactable = t != _current;
                t.Button = b;
            }
        }

        private static void Select(AdminTab tab, bool refresh)
        {
            if (_window == null || InventoryGui.instance == null && tab.Content == null)
            {
                SetStatus("Open the panel after the world has loaded.");
                return;
            }
            if (_current != tab)
            {
                var old = _current;
                _current = tab;
                if (old != null)
                {
                    old.SetShown(false);
                    RunHidden(old);
                }
            }
            if (!tab.EnsureContent(_window, TabColumnWidth))
            {
                SetStatus("Open the panel after the world has loaded.");
                return;
            }
            tab.SetShown(true);
            foreach (var t in Tabs) if (t.Button != null) t.Button.interactable = t != _current;
            if (!tab.Built || (refresh && tab.RefreshOnShow)) Build(tab);
        }

        internal static void Build(AdminTab tab)
        {
            if (tab.Content == null) return;
            tab.Generation++;
            foreach (Transform child in tab.Content)
            {
                child.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(child.gameObject);
            }
            var ctx = new AdminTabContext(tab, tab.Generation);
            tab.Built = true;
            try { tab.BuildAction(ctx); }
            catch (Exception e)
            {
                ctx.Line("This tab failed: " + e.Message + " (see log)");
                Log.Error("Admin panel tab '" + tab.Id + "' of " + tab.Owner + " failed: " + e);
            }
        }

        private static void RunHidden(AdminTab tab)
        {
            var hidden = tab.Options.OnHidden;
            if (hidden == null) return;
            try { hidden(); }
            catch (Exception e) { Log.Error("Admin panel tab '" + tab.Id + "' of " + tab.Owner + ": OnHidden failed: " + e); }
        }

        private static void DestroyWindow()
        {
            if (_current != null && _visible) RunHidden(_current);
            foreach (var t in Tabs) t.ForgetContent();
            _current = null;
            if (_window != null) UnityEngine.Object.Destroy(_window.gameObject);
            _window = null;
            _tabColumn = null;
            _status = null;
        }

        internal static void OnWindowVisibility(bool visible)
        {
            if (_visible == visible) return;
            _visible = visible;
            if (!visible && _current != null) RunHidden(_current);
            SafeEvents.Invoke(VisibilityChanged, visible, "AdminPanel.VisibilityChanged");
        }

        private static void OnEditAnswered(ConfigEditAnswer a)
        {
            if (!IsOpen) return;
            SetStatus(a.ConfigId + " " + a.Section + "/" + a.Key + " = " + Short(a.ValueInForce) + ": " + a.Result);
            var config = Find(ConfigTabId);
            if (IsCurrent(config)) Build(config);
        }

        private static string Short(string s)
        {
            if (s == null) return "";
            return s.Length > 80 ? s.Substring(0, 77) + "..." : s;
        }

        // ---------------- built-in tabs ----------------

        private static void BuildModsTab(AdminTabContext c)
        {
            var f = AdminQueries.CurrentFeatures();
            if (f.QueryServer)
            {
                c.AddHeading("Mods on the server and each player");
                var wait = c.Line("Asking the server...");
                AdminQueries.RequestOverview(o =>
                {
                    if (!c.IsLive) return;
                    if (wait != null) wait.text = "Server Runeskald " + o.Runeskald + ", game " + o.GameVersion + ", " + (o.Peers.Count - 1) + " connected player(s).";
                    var serverMods = o.Peers.Count > 0 ? o.Peers[0].Mods : new List<ModInfo>();
                    var rows = ModMatrix.Build(serverMods, o.Peers);
                    if (rows.Count == 0) c.Line("No Runeskald mods announced.");
                    foreach (var row in rows) c.Line(row.Describe());
                }, reason => { if (c.IsLive && wait != null) wait.text = "The server's overview failed: " + reason; });
                c.AddButton("Refresh", c.Rebuild);
                return;
            }
            c.AddHeading("The server's mods compared with yours");
            if (!string.IsNullOrEmpty(f.Reason)) c.Line("Admin features: " + f.Reason);
            if (Session.IsClient && !ModCompat.IsServerModsKnown) c.Line("The server's mod list is not known yet.");
            else if (Session.IsClient && !ModCompat.ServerRunsRuneskald) c.Line("The server has no Runeskald.");
            else
            {
                var local = new Dictionary<string, ModInfo>(StringComparer.Ordinal);
                foreach (var m in ModCompat.LocalMods) local[m.Guid] = m;
                var server = ModCompat.ServerMods;
                foreach (var s in server)
                {
                    ModInfo mine;
                    string yours = local.TryGetValue(s.Guid, out mine) ? (mine.Version == s.Version ? "same" : "yours " + mine.Version) : "not installed here";
                    c.Line(s.Guid + " " + s.Name + ", server " + s.Version + ", " + yours);
                }
                var serverIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var s in server) serverIds.Add(s.Guid);
                foreach (var m in ModCompat.LocalMods)
                    if (!serverIds.Contains(m.Guid)) c.Line(m.Guid + " " + m.Name + " " + m.Version + ": not on the server");
                foreach (var p in Compatibility.Evaluate(server, ModCompat.LocalMods)) c.Line("Problem: " + p.Message);
            }
            c.AddHeading("Your mods");
            foreach (var m in ModCompat.LocalMods) c.Line(m.Guid + " " + m.Name + " " + m.Version + " (" + m.Requirement + ")");
            c.AddButton("Refresh", c.Rebuild);
        }

        private static void BuildPlayersTab(AdminTabContext c)
        {
            c.AddHeading("Players");
            var wait = c.Line("Asking the server...");
            AdminQueries.RequestOverview(o =>
            {
                if (!c.IsLive) return;
                if (wait != null) wait.text = (o.Peers.Count - 1) + " connected player(s); ping is the server's.";
                var serverMods = o.Peers.Count > 0 ? o.Peers[0].Mods : new List<ModInfo>();
                foreach (var p in o.Peers)
                {
                    string who = "#" + p.Number + " " + p.PlayerName + (p.IsServerProcess ? (p.IsLocalPlayerOfServer ? " (this game, the server)" : " (server)") : "")
                        + (p.IsAdmin ? " [admin]" : "");
                    string rune = p.HasRuneskald ? "Runeskald " + (p.RuneskaldVersion.HasValue ? p.RuneskaldVersion.Value.ToString() : "?") : "no Runeskald";
                    string ping = p.PingMs >= 0 ? ", ping " + p.PingMs + " ms" : "";
                    string mods = p.HasRuneskald && p.ModsShown ? ", " + p.Mods.Count + " mods" : "";
                    c.Line(who + " - " + rune + ping + mods, 16f);
                    if (p.IsServerProcess) continue;
                    foreach (var line in ModMatrix.PeerDifferences(serverMods, p)) c.Line("    " + line, 14f);
                }
            }, reason => { if (c.IsLive && wait != null) wait.text = "The player list failed: " + reason; });
            c.AddButton("Refresh", c.Rebuild);
        }

        private static void BuildConfigTab(AdminTabContext c)
        {
            var f = AdminQueries.CurrentFeatures();
            if (f.QueryServer)
            {
                c.AddHeading("Synced configs on the server");
                var wait = c.Line("Asking the server...");
                AdminQueries.RequestConfigView(view =>
                {
                    if (!c.IsLive) return;
                    if (wait != null) wait.text = f.Edit ? "Admins change ServerEnforced values here; the server checks and answers each change." : "Read-only.";
                    ShowConfigView(c, view, f.Edit, ConfigSync.BuildLocalView());
                }, reason => { if (c.IsLive && wait != null) wait.text = "The server's configs failed: " + reason; });
                c.AddButton("Refresh", c.Rebuild);
                return;
            }
            c.AddHeading("Synced configs (this game)");
            c.Line("Read-only" + (string.IsNullOrEmpty(f.Reason) ? "." : ": " + f.Reason));
            ShowConfigView(c, ConfigSync.BuildLocalView(), false, null);
            c.AddButton("Refresh", c.Rebuild);
        }

        private static void ShowConfigView(AdminTabContext c, ConfigView view, bool editable, ConfigView mine)
        {
            var own = new Dictionary<string, string>(StringComparer.Ordinal);
            if (mine != null && !RuneNetIsServer())
                foreach (var m in mine.Mods)
                    foreach (var e in m.Entries) own[m.Id + "\n" + e.Section + "\n" + e.Key] = e.LocalValue;
            if (view.Mods.Count == 0) c.Line("No synced configs.");
            foreach (var m in view.Mods)
            {
                string state = !m.SyncedByServer ? "the server does not sync this mod: your own values"
                    : (m.Locked ? "locked by server" : (m.HasLockEntry ? "players' own values" : "server values"));
                c.AddHeading(m.Id + ": " + state);
                if (!m.Shown) { c.Line("not shown: too large"); continue; }
                foreach (var e in m.Entries) AddConfigEntry(c, m, e, editable, own);
            }
        }

        private static bool RuneNetIsServer() { return Net.RuneNet.IsServer; }

        private static void AddConfigEntry(AdminTabContext c, ConfigViewMod m, ConfigViewEntry e, bool editable, Dictionary<string, string> own)
        {
            string name = e.SyncedValue ? e.Key : e.Section + " / " + e.Key;
            string tag = e.ValueCut ? "too long" : (e.SyncedValue ? "value" : (e.ServerOnly ? "server file only" : ""));
            string mineText = null;
            string mineValue;
            if (own.TryGetValue(m.Id + "\n" + e.Section + "\n" + e.Key, out mineValue) && mineValue != null && !string.Equals(mineValue, e.Value, StringComparison.Ordinal))
                mineText = "your value: " + Short(mineValue);
            string hint = !string.IsNullOrEmpty(e.Acceptable) ? " (" + Short(e.Acceptable) + ")" : "";
            bool readOnly = !editable || e.ValueCut || e.SyncedValue || e.ServerOnly;
            if (readOnly)
            {
                c.Line(name + " = " + Short(e.Value) + (tag.Length > 0 ? "  [" + tag + "]" : "") + (mineText != null ? "  - " + mineText : ""));
                return;
            }
            string configId = m.Id;
            Action<string> submit = text => SubmitEdit(c, configId, e, text);
            switch (e.Kind)
            {
                case ConfigValueKind.Bool:
                    c.AddToggle(name + (mineText != null ? "  - " + mineText : ""), string.Equals(e.Value, "true", StringComparison.OrdinalIgnoreCase),
                        v => submit(v ? "true" : "false"));
                    break;
                case ConfigValueKind.Choice:
                {
                    var row = c.AddRow(AdminPanel.RowHeight);
                    if (row == null) return;
                    c.AddLabel(row, name + hint + (mineText != null ? "  - " + mineText : ""));
                    c.AddButton(Short(e.Value), () =>
                    {
                        if (e.Options.Count == 0) return;
                        int at = e.Options.FindIndex(o => string.Equals(o, e.Value, StringComparison.OrdinalIgnoreCase));
                        submit(e.Options[(at + 1) % e.Options.Count]);
                    }, row);
                    break;
                }
                default:
                {
                    var row = c.AddRow(AdminPanel.RowHeight);
                    if (row == null) return;
                    c.AddLabel(row, name + hint + (mineText != null ? "  - " + mineText : ""));
                    var field = c.AddField(row, e.Value, null, 200f);
                    c.AddButton("Set", () => { if (field != null) submit(field.text); }, row);
                    break;
                }
            }
        }

        private static void SubmitEdit(AdminTabContext c, string configId, ConfigViewEntry e, string text)
        {
            string normalized, error;
            string label = configId + " " + e.Section + "/" + e.Key;
            if (!ConfigEditForm.Check(e.Kind, text, e.Min, e.Max, e.Options, out normalized, out error))
            {
                c.SetStatus(label + ": " + error);
                return;
            }
            c.SetStatus(label + " = " + Short(normalized) + ": sent, waiting for the server...");
            ConfigSync.RequestEdit(configId, e.Section, e.Key, normalized, (result, inForce) =>
            {
                // Server answers also come through EditAnswered (status and refresh there); local refusals only here.
                switch (result)
                {
                    case ConfigEditResult.NotAdmin:
                    case ConfigEditResult.NotConnected:
                    case ConfigEditResult.ServerTooOld:
                    case ConfigEditResult.NoAnswer:
                    case ConfigEditResult.Ended:
                        if (IsOpen) SetStatus(label + " = " + Short(normalized) + ": " + result);
                        if (c.IsLive && result == ConfigEditResult.NoAnswer) c.Rebuild();
                        break;
                }
            });
        }

        private static void BuildReportTab(AdminTabContext c)
        {
            c.AddHeading("Support report");
            c.Line("The report lists versions, mods, patch modules, synced configs, network and ownership state and recent warnings. "
                + "Player and world names, ids, addresses and paths are removed. Share it when you ask for help.");
            var row = c.AddRow(AdminPanel.RowHeight);
            c.AddButton("Write report", () =>
            {
                c.SetStatus("Building the report...");
                RuneskaldReport.Create(true, msg => { if (IsOpen) SetStatus(msg); }, (text, message) =>
                {
                    _lastReport = text ?? "";
                    if (IsOpen) SetStatus(message);
                    if (c.IsLive) c.Rebuild();
                });
            }, row);
            c.AddButton("Copy to clipboard", () =>
            {
                if (_lastReport.Length == 0) _lastReport = RuneskaldReport.Build();
                c.SetStatus(RuneskaldReport.CopyToClipboard(_lastReport) ? "The report is on the clipboard." : "The clipboard is not available here.");
                if (c.IsLive) c.Rebuild();
            }, row);
            if (_lastReport.Length == 0) { c.Line("No report built yet."); return; }
            var lines = _lastReport.Split('\n');
            int shown = Math.Min(lines.Length, 300);
            c.Line(string.Join("\n", lines, 0, shown) + (lines.Length > shown ? "\n... " + (lines.Length - shown) + " more lines in the file" : ""), 13f);
        }
    }

    /// <summary>Options of a tab added with <see cref="AdminPanel.AddTab(string, string, Action{AdminTabContext}, AdminTabOptions)"/>.</summary>
    public sealed class AdminTabOptions
    {
        /// <summary>Hidden when the local player is not admin (Session.LocalIsAdmin).</summary>
        public bool AdminOnly = true;
        /// <summary>Position in the tab column; the built-in tabs are 0 to 3; equal orders sort by title.</summary>
        public int Order = 100;
        /// <summary>Runs when the tab is hidden or the panel is closed.</summary>
        public Action OnHidden;
    }

    /// <summary>A tab of the admin panel.</summary>
    public sealed class AdminTab
    {
        private readonly string _id;
        private readonly string _title;
        internal readonly Action<AdminTabContext> BuildAction;
        internal readonly AdminTabOptions Options;
        internal readonly string Owner;
        internal bool RefreshOnShow;
        internal Func<bool> ExtraVisible;
        internal bool Built;
        internal int Generation;
        internal RectTransform Content;
        internal Button Button;
        private GameObject _root;

        internal AdminTab(string id, string title, Action<AdminTabContext> build, AdminTabOptions options, string owner)
        {
            _id = id; _title = title; BuildAction = build; Options = options; Owner = owner;
        }

        /// <summary>The tab's id.</summary>
        public string Id { get { return _id; } }
        /// <summary>The tab's title in the tab column.</summary>
        public string Title { get { return _title; } }
        /// <summary>True while the panel is open on this tab.</summary>
        public bool IsVisible { get { return AdminPanel.IsCurrent(this); } }

        /// <summary>Builds the tab again now when it is shown; otherwise the next time it is shown.</summary>
        public void Refresh()
        {
            if (IsVisible) AdminPanel.Build(this);
            else Built = false;
        }

        /// <summary>Removes the tab from the panel.</summary>
        public void Remove() { AdminPanel.RemoveTab(_id); }

        internal bool EnsureContent(RectTransform window, float columnWidth)
        {
            if (Content != null) return true;
            Built = false;
            var content = GameUI.CreateScrollList(window, new Vector2(100, 100));
            if (content == null) return false;
            _root = content.parent.parent.gameObject;
            _root.name = "Tab " + _id;
            var rt = (RectTransform)_root.transform;
            rt.anchorMin = new Vector2(0, 0); rt.anchorMax = new Vector2(1, 1); rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = new Vector2(20 + columnWidth + 15f, 56); rt.offsetMax = new Vector2(-20, -60);
            Content = content;
            return true;
        }

        internal void SetShown(bool shown)
        {
            if (_root != null) _root.SetActive(shown);
        }

        internal void DestroyContent()
        {
            if (_root != null) UnityEngine.Object.Destroy(_root);
            ForgetContent();
        }

        internal void ForgetContent()
        {
            _root = null;
            Content = null;
            Button = null;
            Built = false;
            Generation++;
        }
    }

    /// <summary>What a tab's build action gets: the content list and helpers that add game-styled controls to it.</summary>
    public sealed class AdminTabContext
    {
        private readonly AdminTab _tab;
        private readonly int _generation;

        internal AdminTabContext(AdminTab tab, int generation) { _tab = tab; _generation = generation; }

        /// <summary>The tab's id.</summary>
        public string TabId { get { return _tab.Id; } }
        /// <summary>True when the local player is admin (always in single player and on a host).</summary>
        public bool IsAdmin { get { return Session.LocalIsAdmin; } }
        /// <summary>The vertical list inside the tab's scroll view; children are laid out top to bottom.</summary>
        public RectTransform Content { get { return IsLive ? _tab.Content : null; } }

        /// <summary>False once the tab was rebuilt or the window was destroyed: late answers must not add to it.</summary>
        internal bool IsLive { get { return _tab.Generation == _generation && _tab.Content != null; } }

        // The built-in tabs' text line, at the panel's compact size (the public AddText keeps its 1.1.1 default).
        internal TextMeshProUGUI Line(string text, float size = AdminPanel.TextSize) { return AddText(text, size); }

        /// <summary>A heading line in the game's orange.</summary>
        public TextMeshProUGUI AddHeading(string text)
        {
            var t = AddText(text, 19f);
            if (t != null)
            {
                t.font = GameUI.Font(GameFont.Norse);
                t.color = new Color(1f, 0.63f, 0.24f);
            }
            return t;
        }

        /// <summary>A line of wrapped text.</summary>
        public TextMeshProUGUI AddText(string text, float size = 18f)
        {
            var parent = Content;
            if (parent == null) return null;
            var t = GameUI.CreateText(parent, text, size);
            t.textWrappingMode = TextWrappingModes.Normal;
            return t;
        }

        /// <summary>A horizontal row for custom controls (buttons, toggles, inputs) of the given height.</summary>
        public RectTransform AddRow(float height = 34f)
        {
            var parent = Content;
            if (parent == null) return null;
            var go = new GameObject("Row", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            var layout = go.GetComponent<HorizontalLayoutGroup>();
            layout.spacing = 6f;
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = true; layout.childControlHeight = true;
            layout.childForceExpandWidth = false; layout.childForceExpandHeight = false;
            var le = go.GetComponent<LayoutElement>();
            le.minHeight = height; le.preferredHeight = height;
            return rt;
        }

        /// <summary>A button; in a new row unless <paramref name="row"/> is given.</summary>
        public Button AddButton(string text, Action onClick, Transform row = null)
        {
            if (row == null) row = AddRow(AdminPanel.RowHeight);
            if (row == null) return null;
            float width = Mathf.Clamp(24f + 8.5f * (text ?? "").Length, 56f, 260f);
            float height = AdminPanel.RowHeight;
            var b = GameUI.CreateButton(row, text, onClick, new Vector2(width, height));
            if (b == null) return null;
            SetButtonText(b, AdminPanel.TextSize);
            var le = b.gameObject.AddComponent<LayoutElement>();
            le.preferredWidth = width; le.preferredHeight = height; le.minWidth = width; le.minHeight = height;
            return b;
        }

        // The craft button copy keeps the game's big menu text; set it to the panel's size.
        internal static void SetButtonText(Button b, float size)
        {
            var label = b != null ? b.GetComponentInChildren<TMP_Text>(true) : null;
            if (label == null) return;
            label.enableAutoSizing = false;
            label.fontSize = size;
        }

        /// <summary>A label with a toggle after it, in its own row (like the other setting rows: name left, control right).</summary>
        public Toggle AddToggle(string label, bool value, Action<bool> onChanged)
        {
            var row = AddRow(AdminPanel.RowHeight);
            if (row == null) return null;
            AddLabel(row, label);
            const float box = 20f;
            var t = GameUI.CreateToggle(row, value, onChanged, box);
            if (t != null)
            {
                var le = t.gameObject.GetComponent<LayoutElement>() ?? t.gameObject.AddComponent<LayoutElement>();
                le.preferredWidth = box; le.preferredHeight = box; le.minWidth = box; le.minHeight = box;
                le.flexibleWidth = 0f; le.flexibleHeight = 0f;
            }
            return t;
        }

        /// <summary>A labelled text field in its own row; <paramref name="onSubmit"/> runs on Enter or when a changed text loses focus.</summary>
        public TMP_InputField AddInput(string label, string text, Action<string> onSubmit)
        {
            var row = AddRow(AdminPanel.RowHeight);
            if (row == null) return null;
            AddLabel(row, label);
            return AddField(row, text, onSubmit, 240f);
        }

        // A text field in a row, at the panel's row height and text size (the copy keeps the sign dialog's big text).
        internal TMP_InputField AddField(Transform row, string text, Action<string> onSubmit, float width)
        {
            float height = AdminPanel.RowHeight;
            var field = GameUI.CreateInputField(row, text, onSubmit, new Vector2(width, height));
            if (field == null) return null;
            foreach (var shown in field.GetComponentsInChildren<TMP_Text>(true)) shown.enableAutoSizing = false;
            field.pointSize = AdminPanel.TextSize;
            var le = field.gameObject.GetComponent<LayoutElement>() ?? field.gameObject.AddComponent<LayoutElement>();
            le.preferredWidth = width; le.preferredHeight = height; le.minWidth = width; le.minHeight = height;
            return field;
        }

        /// <summary>Sets the panel's status line.</summary>
        public void SetStatus(string text) { AdminPanel.SetStatus(text); }

        /// <summary>Clears the content and runs the tab's build action again.</summary>
        public void Rebuild() { if (_tab.Content != null) AdminPanel.Build(_tab); }

        internal TextMeshProUGUI AddLabel(Transform row, string text)
        {
            if (row == null) return null;
            var t = GameUI.CreateText(row, text, AdminPanel.TextSize);
            t.textWrappingMode = TextWrappingModes.Normal;
            var le = t.gameObject.AddComponent<LayoutElement>();
            le.flexibleWidth = 1f; le.minWidth = 120f;
            return t;
        }
    }

    /// <summary>Reports the admin window's visibility (OnDisable also runs when it is destroyed).</summary>
    internal sealed class AdminPanelWatcher : MonoBehaviour
    {
        private void OnEnable() { AdminPanel.OnWindowVisibility(true); }
        private void OnDisable() { AdminPanel.OnWindowVisibility(false); }
    }
}
