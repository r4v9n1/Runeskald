using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Runeskald.Core;
using Runeskald.Input;
using Runeskald.Pure;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Runeskald.UI
{
    /// <summary>
    /// A button that shows a binding and changes it: click it, press the new key (with Ctrl, Shift or Alt held if wanted).
    /// Escape or a click elsewhere leaves it as it was, Delete or Backspace removes it. Made with
    /// <see cref="GameUI.CreateKeyField"/> and <see cref="GameUI.CreateGamepadField"/>; the config entry is written at once.
    /// </summary>
    public sealed class KeyField : MonoBehaviour
    {
        private static KeyField _active;
        private static int _endedFrame = -1;
        private static List<KeyCode> _keys;

        private ConfigEntry<KeyboardShortcut> _key;
        private ConfigEntry<GamepadChord> _pad;
        private Button _button;
        private TMP_Text _label;
        private KeyCapture _capture;
        private readonly HashSet<string> _held = new HashSet<string>(StringComparer.Ordinal);
        private bool _reselect;

        /// <summary>True while any key field waits for a key, and in the frame it got one; hotkeys stay quiet then.</summary>
        public static bool IsCapturing { get { return _active != null || _endedFrame == Time.frameCount; } }

        public bool IsListening { get { return _active == this; } }
        public Button Button { get { return _button; } }

        internal static void Init()
        {
            // The private methods: the public Update and FixedUpdate around them are small enough to be inlined past a patch.
            Patches.Apply("KeyFields", new List<PatchSpec>
            {
                PatchSpec.Of(typeof(ZInput), "InternalUpdate", new[] { typeof(float) }, PatchKind.Postfix, typeof(KeyField), nameof(InputPostfix)),
                PatchSpec.Of(typeof(ZInput), "InternalUpdateFixed", new[] { typeof(float) }, PatchKind.Postfix, typeof(KeyField), nameof(InputPostfix)),
            });
        }

        // The key being bound is for the field alone: without this, Tab or the gamepad's Y would also open the inventory.
        private static void InputPostfix() { if (IsCapturing) ZInput.ResetAllButtonStates(); }

        internal void Setup(Button button, ConfigEntry<KeyboardShortcut> key, ConfigEntry<GamepadChord> pad)
        {
            _button = button; _key = key; _pad = pad;
            _label = button.GetComponentInChildren<TMP_Text>(true);
            button.onClick.AddListener(Listen);
            if (isActiveAndEnabled) Subscribe();
            Show();
        }

        private void OnEnable() { if (_key != null || _pad != null) { Subscribe(); Show(); } }
        private void OnDisable() { Unsubscribe(); Stop(); }

        private void Subscribe()
        {
            Unsubscribe();
            if (_key != null) _key.SettingChanged += OnChanged;
            if (_pad != null) _pad.SettingChanged += OnChanged;
        }

        private void Unsubscribe()
        {
            if (_key != null) _key.SettingChanged -= OnChanged;
            if (_pad != null) _pad.SettingChanged -= OnChanged;
        }

        private void OnChanged(object sender, EventArgs e) { Show(); }

        private void Show()
        {
            if (_label == null) return;
            string text;
            if (IsListening) text = _key != null ? "Press a key" : "Press a button";
            else text = _key != null ? KeyNames.Show(_key.Value) : KeyNames.Show(_pad.Value);
            _label.text = text.Length > 0 ? text : "-";
        }

        /// <summary>Starts waiting for the new key, as a click does.</summary>
        public void Listen()
        {
            if (IsListening || !isActiveAndEnabled || _endedFrame == Time.frameCount) return;
            if (_active != null) _active.Stop();
            _active = this;
            _capture = new KeyCapture(_pad != null, IsModifierName);
            // Not selected while waiting, or the Enter or A that is being bound would press this button again.
            if (EventSystem.current != null && !EventSystem.current.alreadySelecting) EventSystem.current.SetSelectedGameObject(null);
            Show();
        }

        /// <summary>Stops waiting and keeps the old key.</summary>
        public void Cancel() { if (IsListening) Stop(); }

        private void Stop()
        {
            if (_active != this) return;
            _active = null;
            _endedFrame = Time.frameCount;
            _capture = null;
            _reselect = InputState.GamepadActive;
            Show();
        }

        private static bool IsModifierName(string name)
        {
            foreach (var m in KeyNames.Modifiers) if (m.ToString() == name) return true;
            return false;
        }

        private void Update()
        {
            if (!IsListening)
            {
                if (_reselect && Held(true).Count == 0)
                {
                    _reselect = false;
                    if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject == null) EventSystem.current.SetSelectedGameObject(gameObject);
                }
                return;
            }
            if (_pad != null && ZInput.GetKeyDown(KeyCode.Escape, false)) { Stop(); return; }
            if (ZInput.GetKeyDown(KeyCode.Mouse0, false)) { Stop(); return; }
            Take(_capture.Feed(Held(_pad != null)));
        }

        private void Take(CaptureResult result)
        {
            if (result == CaptureResult.Waiting) return;
            var c = _capture;
            Stop();
            if (result == CaptureResult.Cancelled) return;
            bool clear = result == CaptureResult.Cleared;
            if (_pad != null) _pad.Value = clear ? GamepadChord.None : new GamepadChord(c.Main, c.Modifiers.Count > 0 ? c.Modifiers[0] : "");
            else if (clear) _key.Value = KeyboardShortcut.Empty;
            else _key.Value = new KeyboardShortcut(Code(c.Main), c.Modifiers.ConvertAll(Code).ToArray());
            Show(); // also when the value is the same as before
        }

        private static KeyCode Code(string name) { return (KeyCode)Enum.Parse(typeof(KeyCode), name); }

        private HashSet<string> Held(bool gamepad)
        {
            _held.Clear();
            if (gamepad)
            {
                for (int i = 0; i < ChordRules.Capturable; i++) if (PadHeld(ChordRules.Buttons[i])) _held.Add(ChordRules.Buttons[i]);
                return _held;
            }
            foreach (var k in Keys()) if (ZInput.GetKey(k, false)) _held.Add(k.ToString());
            return _held;
        }

        // The button itself, not the game's record of it, which is empty while a field waits.
        private static bool PadHeld(string name)
        {
            var def = ZInput.instance != null ? ZInput.instance.GetButtonDef(name) : null;
            return def != null && def.ButtonAction.IsPressed();
        }

        // Every keyboard key and the extra mouse buttons the game's input layer can read. The left mouse button is how the
        // player leaves the field.
        private static List<KeyCode> Keys()
        {
            if (_keys != null) return _keys;
            _keys = new List<KeyCode>();
            foreach (KeyCode k in Enum.GetValues(typeof(KeyCode)))
            {
                if (k == KeyCode.None || k == KeyCode.Mouse0 || k > KeyCode.Mouse6 || _keys.Contains(k)) continue;
                try { if (ZInput.IsKeyCodeValid(k)) { ZInput.GetKey(k, false); _keys.Add(k); } }
                catch (Exception) { } // a key this keyboard or the input layer does not have
            }
            return _keys;
        }
    }
}
