using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Runeskald.Core;
using UnityEngine;

namespace Runeskald.Input
{
    /// <summary>
    /// What the player is doing with keyboard and mouse right now. Use it before acting on any key, so a mod never reacts
    /// while the player types in chat, the console, a sign or a map pin name, or has a game window open.
    /// </summary>
    public static class InputState
    {
        /// <summary>True while text is being typed: chat, console, a text box (signs, names), a map pin name, the build search, or a focused text field of a mod window.</summary>
        public static bool IsTyping
        {
            get
            {
                try
                {
                    if (Chat.instance != null && Chat.instance.HasFocus()) return true;
                    if (global::Console.IsVisible() || TextInput.IsVisible() || Minimap.InTextInput()) return true;
                    var hud = Hud.instance;
                    if (hud != null && hud.m_buildUi != null && hud.m_buildUi.SearchFieldFocused) return true;
                    // A text field in a mod window (the admin panel, GameUI.CreateInputField). Explicit null checks: a
                    // destroyed field is not C#-null.
                    var es = UnityEngine.EventSystems.EventSystem.current;
                    if (es != null)
                    {
                        var go = es.currentSelectedGameObject;
                        if (go != null)
                        {
                            var field = go.GetComponent<TMPro.TMP_InputField>();
                            if (field != null && field.isFocused) return true;
                        }
                    }
                    return false;
                }
                catch (Exception) { return false; }
            }
        }

        /// <summary>True while a game window takes the input: menu, inventory, trader, text viewer, large map, barber or free camera.</summary>
        public static bool IsMenuOpen
        {
            get
            {
                try
                {
                    return Menu.IsVisible() || InventoryGui.IsVisible() || StoreGui.IsVisible()
                        || (TextViewer.instance != null && TextViewer.instance.IsVisible()) || Minimap.IsOpen()
                        || PlayerCustomizaton.IsBarberGuiVisible() || GameCamera.InFreeFly();
                }
                catch (Exception) { return false; }
            }
        }

        /// <summary>True when the player should not act on keys: typing, a window open, or a Runeskald window that blocks input.</summary>
        public static bool IsBlocked { get { return IsTyping || IsMenuOpen || UI.GameUI.IsBlockingInput; } }

        /// <summary>True when the player uses a gamepad right now.</summary>
        public static bool GamepadActive { get { try { return ZInput.IsGamepadActive(); } catch (Exception) { return false; } } }
    }

    /// <summary>When a hotkey fires.</summary>
    public enum HotkeyTrigger { Pressed, Released, Held }

    public sealed class HotkeyOptions
    {
        public HotkeyTrigger Trigger = HotkeyTrigger.Pressed;
        /// <summary>Also fire while a game window (inventory, map, menu) is open. Never fires while typing.</summary>
        public bool AllowInMenus;
        /// <summary>Only fire while the local player exists (in the world, alive or not). Default true.</summary>
        public bool RequirePlayer = true;
        /// <summary>
        /// Optional gamepad button, by the game's button name ("JoyButtonY", "JoyLTrigger", "JoyDPadUp", ...), with an
        /// optional modifier button held ("JoyLBumper"). Leave empty for keyboard only.
        /// </summary>
        public string GamepadButton;
        public string GamepadModifier;
    }

    /// <summary>One registered hotkey. Remove it with <see cref="Remove"/>; switch it with <see cref="Enabled"/>.</summary>
    public sealed class Hotkey
    {
        internal readonly ConfigEntry<KeyboardShortcut> Entry;
        internal readonly Action Callback;
        internal readonly HotkeyOptions Options;
        internal readonly string Owner;
        internal bool Removed;

        public bool Enabled = true;

        internal Hotkey(ConfigEntry<KeyboardShortcut> entry, Action callback, HotkeyOptions options, string owner)
        {
            Entry = entry; Callback = callback; Options = options; Owner = owner;
        }

        /// <summary>The current key as the player set it in the config ("F7", "LeftControl + K").</summary>
        public string Describe() { return Entry.Value.ToString(); }

        public void Remove() { Removed = true; }
    }

    /// <summary>
    /// Mod hotkeys from BepInEx KeyboardShortcut config entries, so players rebind them in the config file or the
    /// configuration manager. Keys are read through the game's own input layer (which works with its new input system),
    /// and are ignored while the player types or has a window open. Optional gamepad button per hotkey.
    /// </summary>
    public static class Hotkeys
    {
        private static readonly List<Hotkey> List = new List<Hotkey>();
        private static Hotkey[] _snapshot = new Hotkey[0]; // what Tick walks: a callback may add or remove hotkeys
        private static bool _changed;
        private static bool _active;

        internal static void Init()
        {
            // No patches; the game members this module reads are checked so a game change switches it off cleanly.
            System.Reflection.MethodInfo m;
            var members = new List<MemberInfoCheck>
            {
                MemberInfoCheck.Method(typeof(ZInput), "GetKeyDown", new[] { typeof(KeyCode), typeof(bool) }, out m),
                MemberInfoCheck.Method(typeof(ZInput), "GetKey", new[] { typeof(KeyCode), typeof(bool) }, out m),
                MemberInfoCheck.Method(typeof(ZInput), "GetKeyUp", new[] { typeof(KeyCode), typeof(bool) }, out m),
                MemberInfoCheck.Method(typeof(ZInput), "GetButtonDown", new[] { typeof(string) }, out m),
                MemberInfoCheck.Method(typeof(Chat), "HasFocus", Type.EmptyTypes, out m),
                MemberInfoCheck.Method(typeof(Minimap), "InTextInput", Type.EmptyTypes, out m),
                MemberInfoCheck.Method(typeof(TextInput), "IsVisible", Type.EmptyTypes, out m),
            };
            _active = Patches.Apply("Input", new List<PatchSpec>(), members);
        }

        /// <summary>Registers a hotkey. <paramref name="onTrigger"/> runs on the main thread; one failing hotkey never stops the others.</summary>
        public static Hotkey Add(ConfigEntry<KeyboardShortcut> entry, Action onTrigger, HotkeyOptions options = null)
        {
            if (entry == null) throw new ArgumentNullException("entry");
            if (onTrigger == null) throw new ArgumentNullException("onTrigger");
            var caller = System.Reflection.Assembly.GetCallingAssembly();
            var h = new Hotkey(entry, onTrigger, options ?? new HotkeyOptions(), caller.GetName().Name);
            List.Add(h);
            _changed = true;
            return h;
        }

        /// <summary>True on the frame the shortcut went down (main key pressed with its modifiers held). For your own polling.</summary>
        public static bool IsDown(KeyboardShortcut shortcut) { return Check(shortcut, HotkeyTrigger.Pressed); }

        /// <summary>True while the shortcut is held.</summary>
        public static bool IsHeld(KeyboardShortcut shortcut) { return Check(shortcut, HotkeyTrigger.Held); }

        private static bool Check(KeyboardShortcut s, HotkeyTrigger trigger)
        {
            if (!_active || s.MainKey == KeyCode.None) return false;
            bool main;
            switch (trigger)
            {
                case HotkeyTrigger.Released: main = ZInput.GetKeyUp(s.MainKey, false); break;
                case HotkeyTrigger.Held: main = ZInput.GetKey(s.MainKey, false); break;
                default: main = ZInput.GetKeyDown(s.MainKey, false); break;
            }
            // Modifiers are read only when the main key fired (as BepInEx's own KeyboardShortcut does): reading them
            // builds a new enumerator, which would otherwise be garbage every frame for every hotkey.
            if (!main) return false;
            foreach (var mod in s.Modifiers) if (!ZInput.GetKey(mod, false)) return false;
            return true;
        }

        private static bool CheckGamepad(HotkeyOptions o)
        {
            if (string.IsNullOrEmpty(o.GamepadButton) || !InputState.GamepadActive) return false;
            if (!string.IsNullOrEmpty(o.GamepadModifier) && !ZInput.GetButton(o.GamepadModifier)) return false;
            switch (o.Trigger)
            {
                case HotkeyTrigger.Released: return ZInput.GetButtonUp(o.GamepadButton);
                case HotkeyTrigger.Held: return ZInput.GetButton(o.GamepadButton);
                default: return ZInput.GetButtonDown(o.GamepadButton);
            }
        }

        internal static void Tick()
        {
            if (!_active || List.Count == 0) return;
            bool typing = InputState.IsTyping;
            if (typing) return;
            bool menu = InputState.IsMenuOpen || UI.GameUI.IsBlockingInput;
            bool player = Player.m_localPlayer != null;
            for (int i = List.Count - 1; i >= 0; i--) if (List[i].Removed) { List.RemoveAt(i); _changed = true; }
            if (_changed) { _snapshot = List.ToArray(); _changed = false; }
            foreach (var h in _snapshot)
            {
                if (h.Removed || !h.Enabled) continue;
                var o = h.Options;
                if (menu && !o.AllowInMenus) continue;
                if (o.RequirePlayer && !player) continue;
                bool fire;
                try { fire = Check(h.Entry.Value, o.Trigger) || CheckGamepad(o); }
                catch (Exception e) { Log.WarnOnce("hk:" + h.Owner + h.Entry.Definition, "Hotkey " + h.Entry.Definition + " of " + h.Owner + " could not be read: " + e.Message); continue; }
                if (!fire) continue;
                try { h.Callback(); }
                catch (Exception e) { Log.Error("Hotkey " + h.Entry.Definition + " of " + h.Owner + " failed: " + e); }
            }
        }

        internal static int Count { get { return List.Count; } }
    }
}
