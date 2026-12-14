using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using Runeskald.Core;
using Runeskald.Input;
using Runeskald.Pure;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Runeskald.UI
{
    /// <summary>One line of a key hint: what it does and the key that does it, always the one that is bound right now.</summary>
    public sealed class HintLine
    {
        internal readonly string Text;
        internal Hotkey Hotkey;
        internal ConfigEntry<KeyboardShortcut> Key;
        internal ConfigEntry<GamepadChord> Pad;
        internal string[] KeyButtons, PadButtons;

        private HintLine(string text)
        {
            if (string.IsNullOrEmpty(text)) throw new ArgumentException("a hint line needs a text", "text");
            Text = text;
        }

        /// <summary>A line for a mod's hotkey, with its keyboard and gamepad binding. "$key" text is translated.</summary>
        public static HintLine For(string text, Hotkey hotkey)
        {
            if (hotkey == null) throw new ArgumentNullException("hotkey");
            return new HintLine(text) { Hotkey = hotkey };
        }

        /// <summary>A line for bindings of a mod's config; without a gamepad entry the line is not shown to gamepad players.</summary>
        public static HintLine For(string text, ConfigEntry<KeyboardShortcut> key, ConfigEntry<GamepadChord> gamepad = null)
        {
            if (key == null && gamepad == null) throw new ArgumentNullException("key");
            return new HintLine(text) { Key = key, Pad = gamepad };
        }

        /// <summary>
        /// A line for a button of the game as the player bound it: "Attack", "Use", or two together, "AltPlace + Attack".
        /// <paramref name="gamepad"/> names other buttons for gamepad players ("JoyLTrigger + JoyButtonX"); left out, it is
        /// the same button there.
        /// </summary>
        public static HintLine ForGameButton(string text, string button, string gamepad = null)
        {
            if (string.IsNullOrEmpty(button)) throw new ArgumentException("name a button of the game", "button");
            return new HintLine(text) { KeyButtons = Split(button), PadButtons = Split(string.IsNullOrEmpty(gamepad) ? button : gamepad) };
        }

        private static string[] Split(string names)
        {
            var parts = names.Split('+');
            for (int i = 0; i < parts.Length; i++) parts[i] = parts[i].Trim();
            return parts;
        }

        /// <summary>The caps of the keyboard line, empty when nothing is bound.</summary>
        internal void Keys(List<string> into)
        {
            into.Clear();
            if (KeyButtons != null) { foreach (var b in KeyButtons) into.Add(KeyNames.GameButton(b)); return; }
            var entry = Hotkey != null ? Hotkey.Entry : Key;
            if (entry == null || entry.Value.MainKey == KeyCode.None) return;
            foreach (var m in entry.Value.Modifiers) into.Add(KeyNames.Show(m));
            into.Add(KeyNames.Show(entry.Value.MainKey));
        }

        internal string PadText()
        {
            if (PadButtons != null) return string.Join(" + ", Array.ConvertAll(PadButtons, KeyNames.GameButton));
            string text = Hotkey != null ? Hotkey.DescribeGamepad() : Pad != null && Pad.Value != null ? Pad.Value.ToString() : "";
            GamepadChord c;
            return GamepadChord.TryParse(text, out c) ? KeyNames.Show(c) : text;
        }
    }

    /// <summary>Key hints of one mod for one moment, from <see cref="ModKeyHints"/>.</summary>
    public sealed class KeyHint
    {
        internal readonly HintKind Kind;
        internal readonly string Name; // prefab name of the item or piece
        internal readonly Func<bool> Condition;
        internal readonly HintLine[] Lines;
        internal readonly Assembly Mod;
        internal readonly int Sequence;
        internal readonly List<GameObject> KeyRows = new List<GameObject>(), PadRows = new List<GameObject>();
        internal bool Removed, Broken;
        private int _priority;
        private bool _replace, _enabled = true;

        internal KeyHint(HintKind kind, string name, Func<bool> condition, HintLine[] lines, Assembly mod, int sequence)
        {
            if (lines == null || lines.Length == 0) throw new ArgumentException("a key hint needs at least one line", "lines");
            foreach (var l in lines) if (l == null) throw new ArgumentNullException("lines");
            Kind = kind; Name = name; Condition = condition; Lines = (HintLine[])lines.Clone(); Mod = mod; Sequence = sequence;
        }

        public bool Enabled { get { return _enabled; } set { if (_enabled != value) { _enabled = value; ModKeyHints.Changed(); } } }
        /// <summary>
        /// Hide the game's lines and show only those of mods. When several such hints fit, the more exact one wins (selected
        /// piece, then item, then condition), then the higher <see cref="Priority"/>.
        /// </summary>
        public bool ReplaceGameHints { get { return _replace; } set { if (_replace != value) { _replace = value; ModKeyHints.Changed(); } } }
        public int Priority { get { return _priority; } set { if (_priority != value) { _priority = value; ModKeyHints.Changed(); } } }
        /// <summary>Writes the texts again. New bindings and languages show by themselves; this is for anything else a text depends on.</summary>
        public void Refresh() { ModKeyHints.TextChanged(); }
        public void Remove() { if (Removed) return; Removed = true; ModKeyHints.Changed(); }
    }

    /// <summary>
    /// Key hints of mods in the game's own hint bar at the bottom of the screen: for an item in hand, for a selected build
    /// piece, or while a condition holds. They are shown where the game shows its weapon or building hints, look like them,
    /// follow the player's bindings and the controller in use, and stay away when the player switched key hints off.
    /// </summary>
    public static class ModKeyHints
    {
        private static readonly List<KeyHint> All = new List<KeyHint>();
        private static int _sequence;
        private static bool _active, _listDirty = true, _textDirty = true, _matched;

        private static KeyHints _bar;
        private static readonly Dictionary<GameObject, GameObject> OwnGroups = new Dictionary<GameObject, GameObject>(); // game's group -> ours
        private static GameObject _group; // the game's group on screen
        private static bool _replaced, _gamepad;
        private static ItemDrop.ItemData _right, _left;
        private static Piece _piece;
        private static bool[] _match = new bool[0], _fits = new bool[0], _replaces = new bool[0], _show = new bool[0], _shown = new bool[0];

        internal static void Init()
        {
            if (Session.IsHeadless) return;
            _active = Patches.Apply("KeyHints", new List<PatchSpec>
            {
                PatchSpec.Of(typeof(KeyHints), "UpdateHints", Type.EmptyTypes, PatchKind.Postfix, typeof(ModKeyHints), nameof(UpdatePostfix)),
            });
            if (!_active) return;
            Hotkeys.Changed += TextChanged;
            global::Localization.OnLanguageChange += TextChanged;
        }

        /// <summary>Hints while this item is in the player's hands (prefab name, "SwordIron"), also for a tool while building with it.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static KeyHint ForItem(string itemPrefab, params HintLine[] lines)
        {
            if (string.IsNullOrEmpty(itemPrefab)) throw new ArgumentException("the prefab name of an item is needed", "itemPrefab");
            return Add(HintKind.Item, itemPrefab, null, lines, Assembly.GetCallingAssembly());
        }

        /// <summary>Hints while this build piece is selected (prefab name, "piece_workbench").</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static KeyHint ForPiece(string piecePrefab, params HintLine[] lines)
        {
            if (string.IsNullOrEmpty(piecePrefab)) throw new ArgumentException("the prefab name of a piece is needed", "piecePrefab");
            return Add(HintKind.Piece, piecePrefab, null, lines, Assembly.GetCallingAssembly());
        }

        /// <summary>
        /// Hints while <paramref name="condition"/> is true. It is asked every frame while weapon or building hints are on
        /// screen, so keep it cheap.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static KeyHint When(Func<bool> condition, params HintLine[] lines)
        {
            if (condition == null) throw new ArgumentNullException("condition");
            return Add(HintKind.Condition, "", condition, lines, Assembly.GetCallingAssembly());
        }

        private static KeyHint Add(HintKind kind, string name, Func<bool> condition, HintLine[] lines, Assembly mod)
        {
            var h = new KeyHint(kind, name, condition, lines, mod, _sequence++);
            All.Add(h);
            Changed();
            return h;
        }

        internal static int Count { get { return All.Count; } }
        internal static void Changed() { _listDirty = true; }
        internal static void TextChanged() { _textDirty = true; }

        // ---------------- Every frame ----------------

        private static void UpdatePostfix(KeyHints __instance)
        {
            if (!_active || All.Count == 0) return;
            try { Update(__instance); }
            catch (Exception e)
            {
                _active = false;
                Log.Error("Key hints of mods are OFF until the game restarts: " + e);
                try { Hide(); } catch (Exception) { }
            }
        }

        private static void Update(KeyHints bar)
        {
            if (_bar != bar) { _bar = bar; OwnGroups.Clear(); _group = null; _replaced = false; _listDirty = true; }
            if (_listDirty) Sort();

            GameObject group = bar.m_buildHints.activeSelf ? bar.m_buildHints : bar.m_combatHints.activeSelf ? bar.m_combatHints : null;
            var player = Player.m_localPlayer;
            if (group == null || player == null)
            {
                if (_group != null) Hide();
                return;
            }

            Match(player, group == bar.m_buildHints);
            for (int i = 0; i < All.Count; i++) _fits[i] = All[i].Kind == HintKind.Condition ? Asked(All[i]) : _match[i];
            bool replaced = HintRules.Choose(_fits, _replaces, _show);
            bool gamepad = InputState.GamepadActive;
            bool changed = group != _group || replaced != _replaced || gamepad != _gamepad || _textDirty;
            for (int i = 0; i < _show.Length && !changed; i++) changed = _show[i] != _shown[i];
            if (!changed) return;

            if (group != _group && _group != null) Hide();
            _group = group; _replaced = replaced; _gamepad = gamepad;
            Array.Copy(_show, _shown, _show.Length);
            Show();
        }

        private static void Match(Player player, bool building)
        {
            var piece = building ? player.GetSelectedPiece() : null;
            if (_matched && player.RightItem == _right && player.LeftItem == _left && ReferenceEquals(piece, _piece)) return;
            _matched = true;
            _right = player.RightItem; _left = player.LeftItem; _piece = piece;
            string right = ItemName(_right), left = ItemName(_left), selected = piece != null ? Utils.GetPrefabName(piece.gameObject) : "";
            for (int i = 0; i < All.Count; i++)
            {
                var h = All[i];
                _match[i] = h.Enabled && (h.Kind == HintKind.Item ? h.Name == right || h.Name == left : h.Kind == HintKind.Piece && h.Name == selected);
            }
        }

        private static string ItemName(ItemDrop.ItemData item) { return item != null && item.m_dropPrefab != null ? item.m_dropPrefab.name : ""; }

        private static bool Asked(KeyHint h)
        {
            if (!h.Enabled || h.Broken) return false;
            try { return h.Condition(); }
            catch (Exception e)
            {
                h.Broken = true;
                Log.Error("The condition of a key hint of " + h.Mod.GetName().Name + " failed, the hint is off: " + e);
                return false;
            }
        }

        private static void Sort()
        {
            _listDirty = false;
            for (int i = All.Count - 1; i >= 0; i--)
                if (All[i].Removed) { Destroy(All[i]); All.RemoveAt(i); }
            All.Sort((a, b) => HintRules.Compare(Rank(a), Rank(b)));
            int n = All.Count;
            _match = new bool[n]; _fits = new bool[n]; _replaces = new bool[n]; _show = new bool[n]; _shown = new bool[n];
            for (int i = 0; i < n; i++) _replaces[i] = All[i].ReplaceGameHints;
            _matched = false;
            _textDirty = true;
            if (n == 0 && _group != null) Hide(); // the last hint went: nothing looks here again
        }

        private static HintRules.Rank Rank(KeyHint h)
        {
            return new HintRules.Rank { Kind = h.Kind, Priority = h.Priority, Owner = Content.ContentRegistry.OwnerGuid(h.Mod), Sequence = h.Sequence };
        }

        // ---------------- On a change ----------------

        private static void Show()
        {
            _textDirty = false;
            var target = _replaced ? OwnGroup(_group) : _group;
            // Hidden by alpha: the game switches its group on every frame, and a group that goes off and on lays itself out anew.
            SetAlpha(_group, _replaced ? 0f : 1f);
            GameObject own;
            if (OwnGroups.TryGetValue(_group, out own) && own != null) own.SetActive(_replaced);

            Transform keys = Side(target, false), pads = Side(target, true);
            for (int i = All.Count - 1; i >= 0; i--)
            {
                var h = All[i];
                if (!_shown[i]) { Off(h); continue; }
                if (h.KeyRows.Count == 0 || h.KeyRows[0] == null) Make(h); // new, or gone with the last world
                for (int l = h.Lines.Length - 1; l >= 0; l--)
                {
                    Write(h, l);
                    // In front of the game's lines: the bar is aligned to the right, so those keep their place.
                    Put(h.KeyRows[l], keys);
                    Put(h.PadRows[l], pads);
                }
            }
            LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)(_gamepad ? pads : keys));
        }

        private static void Put(GameObject row, Transform side)
        {
            if (row.transform.parent != side) row.transform.SetParent(side, false);
            row.transform.SetAsFirstSibling();
        }

        private static void Off(KeyHint h)
        {
            foreach (var r in h.KeyRows) if (r != null) r.SetActive(false);
            foreach (var r in h.PadRows) if (r != null) r.SetActive(false);
        }

        private static void Hide()
        {
            SetAlpha(_group, 1f);
            foreach (var own in OwnGroups.Values) if (own != null) own.SetActive(false);
            foreach (var h in All) Off(h);
            Array.Clear(_shown, 0, _shown.Length);
            _replaced = false;
            _group = null;
        }

        private static void Destroy(KeyHint h)
        {
            foreach (var r in h.KeyRows) if (r != null) { r.SetActive(false); UnityEngine.Object.Destroy(r); }
            foreach (var r in h.PadRows) if (r != null) { r.SetActive(false); UnityEngine.Object.Destroy(r); }
            h.KeyRows.Clear(); h.PadRows.Clear();
        }

        private static void SetAlpha(GameObject group, float alpha)
        {
            if (group == null) return;
            var cg = group.GetComponent<CanvasGroup>();
            if (cg == null)
            {
                if (alpha == 1f) return;
                cg = group.AddComponent<CanvasGroup>();
                cg.blocksRaycasts = false;
            }
            cg.alpha = alpha;
        }

        private static Transform Side(GameObject group, bool gamepad)
        {
            var hint = group.GetComponent<UIInputHint>();
            return (gamepad ? hint.m_gamepadHint : hint.m_mouseKeyboardHint).transform;
        }

        // A second group next to the game's, with its layout and none of its lines.
        private static GameObject OwnGroup(GameObject group)
        {
            GameObject own;
            if (OwnGroups.TryGetValue(group, out own) && own != null) return own;
            own = UiTemplates.Copy(group, "Runeskald." + group.name);
            own.SetActive(false);
            foreach (bool pad in new[] { false, true })
            {
                var side = Side(own, pad);
                for (int i = side.childCount - 1; i >= 0; i--) UnityEngine.Object.DestroyImmediate(side.GetChild(i).gameObject);
            }
            own.GetComponent<UIInputHint>().m_inputLayoutSettings.Clear(); // named the lines just removed
            var cg = own.GetComponent<CanvasGroup>();
            if (cg != null) cg.alpha = 1f;
            own.transform.SetParent(group.transform.parent, false);
            OwnGroups[group] = own;
            return own;
        }

        // ---------------- Rows ----------------

        private static void Make(KeyHint h)
        {
            h.KeyRows.Clear(); h.PadRows.Clear();
            foreach (var line in h.Lines)
            {
                var key = UiTemplates.Copy(_bar.m_primaryAttackKB, "Runeskald: " + line.Text);
                // The text and one key; plus signs and more keys are added when a binding needs them.
                for (int i = key.transform.childCount - 1; i >= 2; i--) UnityEngine.Object.DestroyImmediate(key.transform.GetChild(i).gameObject);
                h.KeyRows.Add(key);
                h.PadRows.Add(UiTemplates.Copy(_bar.m_primaryAttackGP, "Runeskald: " + line.Text));
            }
        }

        private static readonly List<string> Caps = new List<string>();

        private static void Write(KeyHint h, int l)
        {
            var line = h.Lines[l];
            string text = UiTemplates.Translated(line.Text);

            var row = h.KeyRows[l].transform;
            line.Keys(Caps);
            h.KeyRows[l].SetActive(Caps.Count > 0);
            if (Caps.Count > 0)
            {
                // Children: text, key, then plus and key for every further one.
                while (row.childCount < Caps.Count * 2)
                {
                    var plus = UnityEngine.Object.Instantiate(row.GetChild(0).gameObject, row, false);
                    plus.name = "plus";
                    plus.GetComponent<TMP_Text>().text = "+";
                    UnityEngine.Object.Instantiate(row.GetChild(1).gameObject, row, false).name = "key_bkg";
                }
                row.GetChild(0).GetComponent<TMP_Text>().text = text;
                for (int i = 1; i < row.childCount; i++)
                {
                    bool used = i < Caps.Count * 2;
                    var c = row.GetChild(i);
                    c.gameObject.SetActive(used);
                    if (used && i % 2 == 1) c.GetComponentInChildren<TMP_Text>(true).text = Caps[i / 2];
                }
            }

            string pad = line.PadText();
            h.PadRows[l].SetActive(pad.Length > 0);
            if (pad.Length > 0) h.PadRows[l].GetComponentInChildren<TMP_Text>(true).text = text + " <mspace=0.6em> " + pad + "</mspace>";
        }
    }
}
