using System;
using System.Reflection;
using Runeskald.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Runeskald.UI
{
    /// <summary>
    /// Finds the game control each builder of <see cref="GameUI"/> copies, in whichever scene is open: the inventory screen
    /// in a world, the start menu before it, and the settings window (a prefab both scenes hold) for sliders and dropdowns.
    /// </summary>
    internal static class UiTemplates
    {
        private static GameObject _holder;
        private static GameObject _settings;

        internal static GameObject Settings
        {
            get
            {
                if (_settings != null) return _settings;
                if (FejdStartup.instance != null) _settings = FejdStartup.instance.m_settingsPrefab;
                if (_settings == null && Menu.instance != null) _settings = Menu.instance.m_settingsPrefab;
                return _settings;
            }
        }

        /// <summary>The settings window's control of this type: the named one, or any of its kind after a game update renamed it.</summary>
        private static T FromSettings<T>(string name) where T : Component
        {
            if (Settings == null) return null;
            T any = null;
            foreach (var c in Settings.GetComponentsInChildren<T>(true))
            {
                if (c.name == name) return c;
                if (any == null) any = c;
            }
            return any;
        }

        internal static Slider Slider { get { return FromSettings<Slider>("MouseSensitivity"); } }
        internal static TMP_Dropdown Dropdown { get { return FromSettings<TMP_Dropdown>("Glyphs"); } }

        internal static Button Button
        {
            get
            {
                var gui = InventoryGui.instance;
                return gui != null && gui.m_craftButton != null ? gui.m_craftButton : FromSettings<Button>("ResetControls");
            }
        }

        internal static Toggle Toggle
        {
            get
            {
                var gui = InventoryGui.instance;
                return gui != null && gui.m_pvp != null ? gui.m_pvp : FromSettings<Toggle>("InvertMouse");
            }
        }

        internal static Scrollbar Scrollbar
        {
            get
            {
                var gui = InventoryGui.instance;
                if (gui != null && gui.m_recipeListScroll != null) return gui.m_recipeListScroll;
                var menu = FejdStartup.instance;
                return menu != null && menu.m_patchLogScroll != null ? menu.m_patchLogScroll : FromSettings<Scrollbar>("Scrollbar");
            }
        }

        internal static Image Background
        {
            get
            {
                var gui = InventoryGui.instance;
                if (gui != null && gui.m_player != null)
                {
                    var bkg = gui.m_player.Find("Bkg");
                    return bkg != null ? bkg.GetComponent<Image>() : gui.m_player.GetComponent<Image>();
                }
                var menu = FejdStartup.instance;
                if (menu == null || menu.m_startGamePanel == null) return null;
                foreach (var img in menu.m_startGamePanel.GetComponentsInChildren<Image>(true))
                    if (img.sprite != null && img.sprite.name.StartsWith("woodpanel", StringComparison.Ordinal)) return img;
                return null;
            }
        }

        // Read through reflection: the fields' type (GuiInputField, a TMP_InputField) lives in gui_framework.dll.
        private static readonly FieldInfo DialogField = typeof(TextInput).GetField("m_inputField", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo WorldNameField = typeof(FejdStartup).GetField("m_newWorldName", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        internal static TMP_InputField InputField
        {
            get
            {
                try
                {
                    TMP_InputField f = null;
                    if (TextInput.instance != null && DialogField != null) f = DialogField.GetValue(TextInput.instance) as TMP_InputField;
                    if (f == null && FejdStartup.instance != null && WorldNameField != null) f = WorldNameField.GetValue(FejdStartup.instance) as TMP_InputField;
                    return f;
                }
                catch (Exception) { return null; }
            }
        }

        internal static Component AnyGameUi
        {
            get
            {
                if (InventoryGui.instance != null) return InventoryGui.instance;
                return FejdStartup.instance != null ? FejdStartup.instance.m_menuList.transform : null;
            }
        }

        /// <summary>
        /// Copies a control while nothing of it runs, so its events can be emptied first: the copy never reaches the setting
        /// (or craft action) the original is wired to. <see cref="Place"/> puts it in its parent and wakes it.
        /// </summary>
        internal static GameObject Copy(GameObject source, string name)
        {
            if (_holder == null)
            {
                _holder = new GameObject("Runeskald.UiCopies");
                _holder.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(_holder);
            }
            var go = UnityEngine.Object.Instantiate(source, _holder.transform, false);
            go.name = name;
            go.SetActive(true);
            foreach (var c in go.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (c == null) continue;
                string ns = c.GetType().Namespace;
                // Parts of the settings window (its tooltips, its key bindings) look for that window around them.
                if (c is UIGamePad || (ns != null && ns.StartsWith("Valheim.SettingsGui", StringComparison.Ordinal))) UnityEngine.Object.DestroyImmediate(c);
            }
            foreach (var s in go.GetComponentsInChildren<Selectable>(true))
            {
                var nav = s.navigation;
                nav.mode = Navigation.Mode.Automatic; // the original's neighbours are not in this window
                nav.selectOnUp = nav.selectOnDown = nav.selectOnLeft = nav.selectOnRight = null;
                s.navigation = nav;
            }
            return go;
        }

        internal static void Place(GameObject copy, Transform parent, Vector2? size)
        {
            var rt = (RectTransform)copy.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            if (size.HasValue) rt.sizeDelta = size.Value;
        }

        /// <summary>
        /// The game's craft button fills its frame: copied as it is, it grows with the new parent and a size is added to the
        /// parent's. Ties such a copy to one point and gives it the size the original has on the screen.
        /// </summary>
        internal static void Unstretch(RectTransform rt, Vector2 size)
        {
            if (rt.anchorMin == rt.anchorMax) return;
            rt.anchorMin = rt.anchorMax = (rt.anchorMin + rt.anchorMax) / 2f;
            rt.sizeDelta = size;
        }

        internal static string Translated(string text)
        {
            if (text == null) return "";
            return text.IndexOf('$') >= 0 && global::Localization.instance != null ? global::Localization.instance.Localize(text) : text;
        }

        internal static void Guard(Action call, string what)
        {
            try { call(); }
            catch (Exception e) { Log.Error(what + " failed: " + e); }
        }
    }
}
