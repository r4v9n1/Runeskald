using System;
using BepInEx.Configuration;
using Runeskald.Core;
using Runeskald.Pure;
using UnityEngine;

namespace Runeskald.Input
{
    /// <summary>
    /// One gamepad button, or two pressed together, as a config value the player can change:
    /// <c>Config.Bind("Keys", "Open (gamepad)", new GamepadChord("JoyButtonY", "JoyLBumper"), "...")</c> is written to the
    /// file as "JoyLBumper + JoyButtonY". Give the entry to <see cref="HotkeyOptions.Gamepad"/>. A name that is no gamepad
    /// button is refused when the file is read, with the closest real name in the log, and the old value stays.
    /// </summary>
    public sealed class GamepadChord : IEquatable<GamepadChord>
    {
        /// <summary>No button.</summary>
        public static readonly GamepadChord None = new GamepadChord("");

        static GamepadChord()
        {
            // Runs before the first GamepadChord exists, so before any Config.Bind with one.
            if (!TomlTypeConverter.CanConvert(typeof(GamepadChord)))
                TomlTypeConverter.AddConverter(typeof(GamepadChord), new TypeConverter
                {
                    ConvertToString = (o, t) => o == null ? "" : o.ToString(),
                    ConvertToObject = (s, t) => Parse(s),
                });
        }

        /// <summary>The button that fires, by the game's name ("JoyButtonY"); empty for no binding.</summary>
        public string Button { get; private set; }
        /// <summary>The button held with it ("JoyLBumper"), or empty.</summary>
        public string Modifier { get; private set; }

        public bool IsSet { get { return Button.Length > 0; } }

        /// <exception cref="ArgumentException">A name is not a gamepad button.</exception>
        public GamepadChord(string button, string modifier = "")
        {
            string m, b;
            string error = ChordRules.Read(ChordRules.Write((modifier ?? "").Trim(), (button ?? "").Trim()), out m, out b);
            if (error != null) throw new ArgumentException(error);
            Button = b; Modifier = m;
        }

        /// <summary>Reads "JoyButtonY" or "JoyLBumper + JoyButtonY"; upper and lower case and the Joy in front do not matter.</summary>
        /// <exception cref="FormatException">The text is not a gamepad binding; the message names the closest button.</exception>
        public static GamepadChord Parse(string text)
        {
            string m, b;
            string error = ChordRules.Read(text, out m, out b);
            if (error != null) throw new FormatException(error);
            return b.Length == 0 ? None : new GamepadChord(b, m);
        }

        public static bool TryParse(string text, out GamepadChord chord)
        {
            string m, b;
            chord = ChordRules.Read(text, out m, out b) != null ? None : b.Length == 0 ? None : new GamepadChord(b, m);
            return chord.IsSet || string.IsNullOrWhiteSpace(text);
        }

        public override string ToString() { return ChordRules.Write(Modifier, Button); }
        public bool Equals(GamepadChord other) { return !ReferenceEquals(other, null) && Button == other.Button && Modifier == other.Modifier; }
        public override bool Equals(object obj) { return Equals(obj as GamepadChord); }
        public override int GetHashCode() { return ToString().GetHashCode(); }
    }

    /// <summary>How keys and buttons are written for the player.</summary>
    internal static class KeyNames
    {
        internal static bool IsModifier(KeyCode k)
        {
            switch (k)
            {
                case KeyCode.LeftControl: case KeyCode.RightControl: case KeyCode.LeftShift: case KeyCode.RightShift:
                case KeyCode.LeftAlt: case KeyCode.RightAlt: case KeyCode.LeftCommand: case KeyCode.RightCommand:
                    return true;
                default: return false;
            }
        }

        internal static readonly KeyCode[] Modifiers =
        {
            KeyCode.LeftControl, KeyCode.RightControl, KeyCode.LeftShift, KeyCode.RightShift,
            KeyCode.LeftAlt, KeyCode.RightAlt, KeyCode.LeftCommand, KeyCode.RightCommand,
        };

        /// <summary>A key as the game writes it in its own hints ("Mouse-1", "E", "F7").</summary>
        internal static string Show(KeyCode k)
        {
            if (k == KeyCode.None) return "";
            if (k >= KeyCode.Mouse0 && k <= KeyCode.Mouse6) return "Mouse-" + (k - KeyCode.Mouse0 + 1);
            switch (k)
            {
                case KeyCode.LeftControl: case KeyCode.RightControl: return "Ctrl";
                case KeyCode.LeftShift: case KeyCode.RightShift: return "Shift";
                case KeyCode.LeftAlt: return "Alt";
                case KeyCode.RightAlt: return "AltGr";
            }
            try
            {
                // The layout's own letter, so a Z on a German keyboard reads Z.
                string name = ZInput.KeyCodeToDisplayName(k);
                if (!string.IsNullOrEmpty(name) && name[0] != '$') return name;
            }
            catch (Exception) { }
            return k.ToString();
        }

        internal static string Show(KeyboardShortcut s)
        {
            if (s.MainKey == KeyCode.None) return "";
            string text = "";
            foreach (var m in s.Modifiers) text += Show(m) + " + ";
            return text + Show(s.MainKey);
        }

        /// <summary>The picture of a gamepad button for the controller in use, as rich text; its name where there is none.</summary>
        internal static string ShowButton(string button)
        {
            if (string.IsNullOrEmpty(button)) return "";
            try
            {
                string text = ZInput.instance != null ? ZInput.instance.GetBoundKeyString(button, true) : null;
                if (!string.IsNullOrEmpty(text)) return text[0] == '$' && Localization() != null ? Localization().Localize(text) : text;
            }
            catch (Exception) { }
            return button.StartsWith("Joy", StringComparison.Ordinal) ? button.Substring(3) : button;
        }

        internal static string Show(GamepadChord c)
        {
            if (c == null || !c.IsSet) return "";
            return c.Modifier.Length > 0 ? ShowButton(c.Modifier) + " + " + ShowButton(c.Button) : ShowButton(c.Button);
        }

        /// <summary>A button of the game ("Attack", "JoyUse") as the player bound it; the name itself when the game has none such.</summary>
        internal static string GameButton(string button)
        {
            try
            {
                if (ZInput.instance != null && (ZInput.instance.GetButtonDef(button) != null || ZInput.instance.GetButtonDef("Joy" + button) != null) && Localization() != null)
                    return Localization().Localize("$KEY_" + button);
            }
            catch (Exception) { }
            return button;
        }

        private static global::Localization Localization() { return global::Localization.instance; }
    }
}
