using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using Runeskald.Core;
using Runeskald.Pure;
using UnityEngine;

namespace Runeskald.Input
{
    /// <summary>
    /// What the player is doing with keyboard and mouse right now. Use it before acting on any key, so a mod never reacts
    /// while the player types in chat, the console, a sign or a map pin name, or has a game window open.
    /// </summary>
    public static class InputState
    {
        /// <summary>True while text is being typed: chat, console, a text box (signs, names), a map pin name, the build search, a focused text field of a mod window, or a key field waiting for a key.</summary>
        public static bool IsTyping
        {
            get
            {
                if (UI.KeyField.IsCapturing) return true;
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
        /// <summary>The gamepad binding as a config entry, so the player can change it. Used instead of <see cref="GamepadButton"/>.</summary>
        public ConfigEntry<GamepadChord> Gamepad;
        /// <summary>
        /// Only fire when no other modifier key is held: without it (the default) a hotkey on K also fires on Ctrl+K. For the
        /// gamepad, a single button then stays quiet while it completes another hotkey's two-button binding.
        /// </summary>
        public bool ExactModifiers;
    }

    /// <summary>One registered hotkey. Remove it with <see cref="Remove"/>; switch it with <see cref="Enabled"/>.</summary>
    public sealed class Hotkey
    {
        internal readonly ConfigEntry<KeyboardShortcut> Entry;
        internal readonly Action Callback;
        internal readonly HotkeyOptions Options;
        internal readonly string Owner;
        internal readonly System.Reflection.Assembly Mod;
        internal bool Removed;

        public bool Enabled = true;

        internal Hotkey(ConfigEntry<KeyboardShortcut> entry, Action callback, HotkeyOptions options, System.Reflection.Assembly mod)
        {
            Entry = entry; Callback = callback; Options = options; Mod = mod; Owner = mod.GetName().Name;
            Entry.SettingChanged += Changed;
            if (Options.Gamepad != null) Options.Gamepad.SettingChanged += Changed;
        }

        private static void Changed(object sender, EventArgs e) { Hotkeys.BindingsChanged(); }

        internal string GamepadButton { get { return Options.Gamepad != null ? (Options.Gamepad.Value ?? GamepadChord.None).Button : Options.GamepadButton ?? ""; } }
        internal string GamepadModifier { get { return Options.Gamepad != null ? (Options.Gamepad.Value ?? GamepadChord.None).Modifier : Options.GamepadModifier ?? ""; } }

        /// <summary>The current key as the player set it in the config ("F7", "LeftControl + K").</summary>
        public string Describe() { return Entry.Value.ToString(); }

        /// <summary>The gamepad binding in force ("JoyLBumper + JoyButtonY"), or empty.</summary>
        public string DescribeGamepad() { return ChordRules.Write(GamepadModifier, GamepadButton); }

        public void Remove()
        {
            if (Removed) return;
            Removed = true;
            Entry.SettingChanged -= Changed;
            if (Options.Gamepad != null) Options.Gamepad.SettingChanged -= Changed;
            Hotkeys.BindingsChanged();
        }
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
        private static float _checkAt;    // when the shared keys are looked at again; 0 = nothing changed
        private static System.Reflection.MethodInfo _keyPath; // KeyCode -> the game's binding path; only the check against the game's keys needs it

        /// <summary>A hotkey was added or removed, or the player changed a binding (key hints and mod windows show the new one).</summary>
        internal static event Action Changed;

        internal static void BindingsChanged()
        {
            _checkAt = -1f;
            SafeEvents.Invoke(Changed, "Hotkeys.Changed");
        }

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
            _keyPath = HarmonyLib.AccessTools.Method(typeof(ZInput), "KeyCodeToPath", new[] { typeof(KeyCode), typeof(bool) });
        }

        /// <summary>Registers a hotkey. <paramref name="onTrigger"/> runs on the main thread; one failing hotkey never stops the others.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static Hotkey Add(ConfigEntry<KeyboardShortcut> entry, Action onTrigger, HotkeyOptions options = null)
        {
            if (entry == null) throw new ArgumentNullException("entry");
            if (onTrigger == null) throw new ArgumentNullException("onTrigger");
            var caller = System.Reflection.Assembly.GetCallingAssembly();
            var h = new Hotkey(entry, onTrigger, options ?? new HotkeyOptions(), caller);
            List.Add(h);
            _changed = true;
            BindingsChanged();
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

        private static bool CheckGamepad(Hotkey h)
        {
            string button = h.GamepadButton, modifier = h.GamepadModifier;
            if (string.IsNullOrEmpty(button) || !InputState.GamepadActive) return false;
            if (!string.IsNullOrEmpty(modifier) && !ZInput.GetButton(modifier)) return false;
            bool fire;
            switch (h.Options.Trigger)
            {
                case HotkeyTrigger.Released: fire = ZInput.GetButtonUp(button); break;
                case HotkeyTrigger.Held: fire = ZInput.GetButton(button); break;
                default: fire = ZInput.GetButtonDown(button); break;
            }
            if (!fire || !h.Options.ExactModifiers || !string.IsNullOrEmpty(modifier)) return fire;
            foreach (var other in _snapshot)
                if (!other.Removed && other.Enabled && other.GamepadButton == button && !string.IsNullOrEmpty(other.GamepadModifier) && ZInput.GetButton(other.GamepadModifier)) return false;
            return true;
        }

        private static readonly List<KeyCode> HeldModifiers = new List<KeyCode>();

        /// <summary>Asked only after a hotkey fired, so it costs nothing on the other frames.</summary>
        private static bool HoldsOtherModifier(KeyboardShortcut s)
        {
            HeldModifiers.Clear();
            foreach (var k in KeyNames.Modifiers) if (k != s.MainKey && ZInput.GetKey(k, false)) HeldModifiers.Add(k);
            if (HeldModifiers.Count == 0) return false;
            foreach (var m in s.Modifiers) HeldModifiers.Remove(m);
            return HeldModifiers.Count > 0;
        }

        internal static void Tick()
        {
            if (!_active || List.Count == 0) return;
            if (_checkAt != 0f && Player.m_localPlayer != null) CheckShared();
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
                try { fire = (Check(h.Entry.Value, o.Trigger) && !(o.ExactModifiers && HoldsOtherModifier(h.Entry.Value))) || CheckGamepad(h); }
                catch (Exception e) { Log.WarnOnce("hk:" + h.Owner + h.Entry.Definition, "Hotkey " + h.Entry.Definition + " of " + h.Owner + " could not be read: " + e.Message); continue; }
                if (!fire) continue;
                try { h.Callback(); }
                catch (Exception e) { Log.Error("Hotkey " + h.Entry.Definition + " of " + h.Owner + " failed: " + e); }
            }
        }

        internal static int Count { get { return List.Count; } }

        // ---------------- Shared keys ----------------

        // The game's own buttons a player can bind on the keyboard; a name a game update drops is skipped.
        private static readonly string[] GameButtons =
        {
            "Attack", "SecondaryAttack", "Block", "Use", "Hide", "Jump", "Crouch", "AltDodge", "Run", "ToggleWalk", "AutoRun", "Sit", "GP",
            "AltPlace", "CamZoomIn", "CamZoomOut", "Forward", "Left", "Backward", "Right", "Inventory", "Map", "MapZoomOut", "MapZoomIn",
            "TabLeft", "TabRight", "BuildMenu", "Remove", "AutoPickup", "Console", "OpenRadial", "OpenEmote", "Chat",
            "Hotbar1", "Hotbar2", "Hotbar3", "Hotbar4", "Hotbar5", "Hotbar6", "Hotbar7", "Hotbar8",
        };

        /// <summary>
        /// The keys that two mods, or a mod and the game, react to at the same time, one line each, empty when there are none
        /// ("F7: some.mod (Keys / Open) and other.mod (General / Menu)"). The player also sees them with "runeskald keys", and
        /// keys shared by two mods are logged once. Gamepad buttons are compared between mods only: the game uses all of them.
        /// </summary>
        public static List<string> SharedKeys()
        {
            var lines = new List<string>();
            foreach (var c in Shared()) lines.Add(HotkeyRules.Describe(c));
            return lines;
        }

        private static List<KeyValuePair<BoundKey, BoundKey>> Shared()
        {
            var keys = new List<BoundKey>();
            var pads = new List<BoundKey>();
            foreach (var h in List)
            {
                if (h.Removed || !h.Enabled) continue;
                string owner = Content.ContentRegistry.OwnerGuid(h.Mod);
                var s = h.Entry.Value;
                if (s.MainKey != KeyCode.None)
                {
                    var mods = new List<string>();
                    foreach (var m in s.Modifiers) mods.Add(m.ToString());
                    keys.Add(new BoundKey { Owner = owner, Name = Name(h.Entry), Main = s.MainKey.ToString(), Modifiers = mods.ToArray() });
                }
                if (!string.IsNullOrEmpty(h.GamepadButton))
                    pads.Add(new BoundKey
                    {
                        Owner = owner, Name = h.Options.Gamepad != null ? Name(h.Options.Gamepad) : Name(h.Entry), Main = h.GamepadButton,
                        Modifiers = string.IsNullOrEmpty(h.GamepadModifier) ? new string[0] : new[] { h.GamepadModifier },
                    });
            }
            AddGameKeys(keys);
            var found = HotkeyRules.Conflicts(keys);
            found.AddRange(HotkeyRules.Conflicts(pads));
            return found;
        }

        private static string Name(ConfigEntryBase e) { return e.Definition.Section + " / " + e.Definition.Key; }

        private static void AddGameKeys(List<BoundKey> keys)
        {
            if (_keyPath == null || ZInput.instance == null) return;
            try
            {
                var byPath = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var k in keys)
                    byPath[(string)_keyPath.Invoke(null, new object[] { Enum.Parse(typeof(KeyCode), k.Main), false })] = k.Main;
                foreach (var name in GameButtons)
                {
                    var def = ZInput.instance.GetButtonDef(name);
                    string path = def != null ? def.GetActionPath() : null, main;
                    if (!string.IsNullOrEmpty(path) && byPath.TryGetValue(path, out main)) keys.Add(new BoundKey { ByGame = true, Name = name, Main = main });
                }
            }
            catch (Exception e) { Log.WarnOnce("hk-game", "The game's own keys could not be compared with the mods' keys: " + e.Message); }
        }

        private static readonly HashSet<string> Logged = new HashSet<string>(StringComparer.Ordinal);

        // A few seconds after the last change, so a mod that binds its keys late and a player who is still choosing are seen once.
        private static void CheckShared()
        {
            if (_checkAt < 0f) { _checkAt = Time.unscaledTime + 5f; return; }
            if (Time.unscaledTime < _checkAt) return;
            _checkAt = 0f;
            foreach (var c in Shared())
            {
                if (c.Value.ByGame) continue;
                string line = HotkeyRules.Describe(c);
                if (Logged.Add(line)) Log.Warn("Two mods use the same key, both will react. " + line + ". Change one of them in its config file.");
            }
        }

        internal static List<string> DescribeAll()
        {
            var lines = new List<string>();
            foreach (var h in List)
            {
                if (h.Removed) continue;
                string pad = h.DescribeGamepad();
                lines.Add(Content.ContentRegistry.OwnerGuid(h.Mod) + " - " + Name(h.Entry) + ": " + (h.Entry.Value.MainKey == KeyCode.None ? "no key" : h.Describe())
                    + (pad.Length > 0 ? ", gamepad " + pad : "") + (h.Enabled ? "" : " (off)"));
            }
            lines.Sort(StringComparer.Ordinal);
            return lines;
        }
    }
}
