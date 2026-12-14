using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Runeskald.Core;
using Runeskald.Pure;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Runeskald.UI
{
    /// <summary>The game entry a mod's main menu entry stands behind.</summary>
    public enum MenuPlace { AfterStartGame = 0, AfterSettings = 1, AfterCredits = 2 }

    /// <summary>An entry of the start menu made with <see cref="MainMenu.AddButton"/>.</summary>
    public sealed class MenuEntry
    {
        internal readonly Assembly Mod;
        internal readonly MenuPlace Place;
        internal readonly int Order;
        internal readonly Action OnClick;
        internal bool Removed;
        private string _text;
        private bool _visible = true;

        internal MenuEntry(string text, Action onClick, MenuPlace place, int order, Assembly mod)
        {
            _text = text ?? ""; OnClick = onClick; Place = place; Order = order; Mod = mod;
        }

        /// <summary>The entry's text; "$key" text is translated, also after a language change.</summary>
        public string Text { get { return _text; } set { _text = value ?? ""; MainMenu.Changed(); } }
        public bool Visible { get { return _visible; } set { if (_visible == value) return; _visible = value; MainMenu.Changed(); } }
        /// <summary>The button in the open start menu; null in a world and before the menu exists.</summary>
        public Button Button { get; internal set; }
        public void Remove() { if (Removed) return; Removed = true; MainMenu.Changed(); }
    }

    /// <summary>
    /// Entries of mods in the game's start menu, made from the game's own entries, in an order that is the same on every
    /// start. Call <see cref="AddButton"/> once in Awake; the entry comes back every time the player returns to the menu.
    /// Keyboard and gamepad walk through it like through the game's own.
    /// </summary>
    public static class MainMenu
    {
        private static readonly List<MenuEntry> Entries = new List<MenuEntry>();
        private static readonly string[] Anchors = { "Start game", "Settings", "Credits" }; // by MenuPlace
        private static FieldInfo _menuButtons;
        private static bool _active;

        // The open menu as the game made it, so entries can come and go.
        private sealed class GameMenu
        {
            internal FejdStartup Menu;
            internal RectTransform List;
            internal VerticalLayoutGroup Layout;
            internal readonly List<Button> Buttons = new List<Button>();
            internal readonly List<Navigation> Links = new List<Navigation>();
            internal float Spacing, Height;
            internal Vector2 Position;
        }
        private static GameMenu _menu;

        internal static void Init()
        {
            if (Session.IsHeadless) return;
            var members = new List<MemberInfoCheck>
            {
                MemberInfoCheck.Module("UIMenu"),
                MemberInfoCheck.Field(typeof(FejdStartup), "m_menuButtons", out _menuButtons),
            };
            _active = Patches.Apply("MainMenu", new List<PatchSpec>(), members);
        }

        /// <summary>
        /// Adds an entry to the start menu, for good. <paramref name="order"/> sorts entries at the same place, smaller first;
        /// entries with the same order stand by the GUID of their mods, then by text. The rows move closer together when there
        /// are more than the game made room for. <paramref name="onClick"/> can open a window made with <see cref="GameUI.CreateWindow"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static MenuEntry AddButton(string text, Action onClick, MenuPlace place = MenuPlace.AfterSettings, int order = 0)
        {
            if (string.IsNullOrEmpty(text)) throw new ArgumentException("a menu entry needs a text", "text");
            if (onClick == null) throw new ArgumentNullException("onClick");
            if (!Enum.IsDefined(typeof(MenuPlace), place)) throw new ArgumentOutOfRangeException("place");
            var e = new MenuEntry(text, onClick, place, order, Assembly.GetCallingAssembly());
            Entries.Add(e);
            Changed();
            return e;
        }

        /// <summary>The game has set its start menu up; called by GameUI.</summary>
        internal static void MenuReady(FejdStartup menu)
        {
            _menu = null;
            if (!_active || menu.m_menuList == null) return;
            var buttons = _menuButtons.GetValue(menu) as Button[];
            if (buttons == null) return;
            var m = new GameMenu { Menu = menu, List = (RectTransform)menu.m_menuList.transform };
            foreach (var b in buttons)
            {
                if (b == null || !b.gameObject.activeSelf) continue;
                m.Buttons.Add(b);
                m.Links.Add(b.navigation);
            }
            if (m.Buttons.Count == 0) return;
            m.Layout = m.Buttons[0].transform.parent.GetComponent<VerticalLayoutGroup>();
            m.Spacing = m.Layout != null ? m.Layout.spacing : 0f;
            m.Height = ((RectTransform)m.Buttons[0].transform).rect.height;
            m.Position = m.List.anchoredPosition;
            _menu = m;
            Changed();
        }

        internal static void MenuGone()
        {
            _menu = null;
            foreach (var e in Entries) e.Button = null;
        }

        internal static void Changed()
        {
            if (_menu == null || _menu.Menu == null) { Entries.RemoveAll(e => e.Removed); return; }
            try { Build(); }
            catch (Exception ex) { Log.Error("The main menu entries of mods could not be shown: " + ex); }
        }

        private static void Build()
        {
            foreach (var e in Entries)
            {
                if (e.Button == null || (!e.Removed && e.Visible)) continue;
                e.Button.gameObject.SetActive(false); // Destroy waits for the end of the frame
                UnityEngine.Object.Destroy(e.Button.gameObject);
                e.Button = null;
            }
            Entries.RemoveAll(e => e.Removed);

            var shown = Entries.FindAll(e => e.Visible);
            var keys = new Dictionary<MenuEntry, MenuRules.Entry>();
            foreach (var e in shown)
                keys[e] = new MenuRules.Entry { Place = (int)e.Place, Order = e.Order, Owner = Content.ContentRegistry.OwnerGuid(e.Mod), Text = e.Text };
            // Equal in everything: the order they were added in.
            shown.Sort((a, b) => { int c = MenuRules.Compare(keys[a], keys[b]); return c != 0 ? c : Entries.IndexOf(a).CompareTo(Entries.IndexOf(b)); });

            var all = new List<Button>(_menu.Buttons);
            var template = Find("Settings") ?? _menu.Buttons[_menu.Buttons.Count - 1];
            for (int i = shown.Count - 1; i >= 0; i--)
            {
                var e = shown[i];
                if (e.Button == null) e.Button = Make(e, template);
                SetText(e.Button, e.Text);
                var anchor = Find(Anchors[(int)e.Place]);
                int at = anchor != null ? all.IndexOf(anchor) + 1 : _menu.Buttons.Count - 1; // renamed by a game update: above the last one, Exit
                all.Insert(at, e.Button);
            }
            // The list also holds entries the game switched off; only the order among the shown ones matters.
            foreach (var b in all) b.transform.SetAsLastSibling();

            Link(all);
            _menuButtons.SetValue(_menu.Menu, all.ToArray());
            float height, raise;
            MenuRules.Fit(_menu.Buttons.Count, all.Count, _menu.Height, out height, out raise);
            if (_menu.Layout != null) _menu.Layout.spacing = _menu.Spacing + height - _menu.Height;
            _menu.List.anchoredPosition = _menu.Position + new Vector2(0f, raise);
        }

        private static Button Find(string name)
        {
            foreach (var b in _menu.Buttons) if (b != null && b.name == name) return b;
            return null;
        }

        private static Button Make(MenuEntry e, Button template)
        {
            var go = UiTemplates.Copy(template.gameObject, "Runeskald: " + e.Text);
            var b = go.GetComponent<Button>();
            b.onClick = new Button.ButtonClickedEvent(); // the copied entry's own action
            b.onClick.AddListener(() => UiTemplates.Guard(e.OnClick, "The menu entry '" + e.Text + "' of " + e.Mod.GetName().Name));
            b.interactable = true;
            go.transform.SetParent(template.transform.parent, false);
            return b;
        }

        private static void SetText(Button b, string text)
        {
            var label = b.GetComponentInChildren<TMP_Text>(true);
            if (label == null || global::Localization.instance == null) return;
            // The game remembers the "$" text of a label it translated and writes it again after a language change.
            global::Localization.instance.RemoveTextFromCache(label);
            label.text = text;
            global::Localization.instance.Localize(b.transform);
        }

        private static void Link(List<Button> all)
        {
            Button first = _menu.Buttons[0], last = _menu.Buttons[_menu.Buttons.Count - 1];
            for (int i = 0; i < all.Count; i++)
            {
                int own = _menu.Buttons.IndexOf(all[i]);
                var nav = _menu.Links[Math.Max(own, 0)]; // a mod's entry takes the first one's neighbour on the right, the shop button
                nav.mode = Navigation.Mode.Explicit;
                nav.selectOnUp = i > 0 ? all[i - 1] : Outer(_menu.Links[0].selectOnUp, last, all[all.Count - 1]);
                nav.selectOnDown = i < all.Count - 1 ? all[i + 1] : Outer(_menu.Links[_menu.Links.Count - 1].selectOnDown, first, all[0]);
                all[i].navigation = nav;
            }
        }

        // Where the game wraps around at the end of the list, the new end is meant.
        private static Selectable Outer(Selectable was, Button gameEnd, Button newEnd) { return was == gameEnd ? newEnd : was; }

        internal static int Count { get { return Entries.Count; } }
    }
}
