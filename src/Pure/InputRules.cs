using System;
using System.Collections.Generic;

namespace Runeskald.Pure
{
    /// <summary>The gamepad button names a player may write in a config file, and how "JoyLBumper + JoyButtonY" is read.</summary>
    internal static class ChordRules
    {
        /// <summary>The physical gamepad buttons, by the game's own names. The sticks' directions come last (see <see cref="Capturable"/>).</summary>
        internal static readonly string[] Buttons =
        {
            "JoyButtonA", "JoyButtonB", "JoyButtonX", "JoyButtonY", "JoyLBumper", "JoyRBumper", "JoyLTrigger", "JoyRTrigger",
            "JoyLStick", "JoyRStick", "JoyDPadUp", "JoyDPadDown", "JoyDPadLeft", "JoyDPadRight", "JoyBack", "JoyStart",
            "JoyLStickUp", "JoyLStickDown", "JoyLStickLeft", "JoyLStickRight",
            "JoyRStickUp", "JoyRStickDown", "JoyRStickLeft", "JoyRStickRight",
        };

        /// <summary>How many of <see cref="Buttons"/> a key field listens to: a resting stick that drifts must not become a binding.</summary>
        internal const int Capturable = 16;

        /// <summary>Reads "", "JoyButtonY" or "JoyLBumper + JoyButtonY"; case and the Joy in front do not matter. Null error when it fits.</summary>
        internal static string Read(string text, out string modifier, out string button)
        {
            modifier = ""; button = "";
            if (string.IsNullOrWhiteSpace(text)) return null;
            var parts = text.Split('+');
            if (parts.Length > 2) return "a gamepad binding has at most two buttons, \"" + text.Trim() + "\" has " + parts.Length;
            var names = new string[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                names[i] = Known(part);
                if (names[i] == null)
                {
                    string near = LanguageRules.Nearest(part.StartsWith("Joy", StringComparison.OrdinalIgnoreCase) ? part : "Joy" + part, Buttons);
                    return "\"" + part + "\" is not a gamepad button" + (near != null ? " (did you mean " + near + "?)" : "; the names are " + string.Join(", ", Buttons));
                }
            }
            if (names.Length == 2 && names[0] == names[1]) return "\"" + text.Trim() + "\" names the same button twice";
            button = names[names.Length - 1];
            if (names.Length == 2) modifier = names[0];
            return null;
        }

        private static string Known(string name)
        {
            foreach (var b in Buttons)
                if (string.Equals(b, name, StringComparison.OrdinalIgnoreCase) || string.Equals(b.Substring(3), name, StringComparison.OrdinalIgnoreCase)) return b;
            return null;
        }

        internal static string Write(string modifier, string button)
        {
            if (string.IsNullOrEmpty(button)) return "";
            return string.IsNullOrEmpty(modifier) ? button : modifier + " + " + button;
        }
    }

    internal enum CaptureResult { Waiting, Done, Cleared, Cancelled }

    /// <summary>
    /// Turns the keys held each frame into one binding. Keyboard: the first ordinary key with the modifiers held, or a
    /// modifier alone once it is released. Gamepad: two buttons pressed one while the other is held, or one once released.
    /// Keys already held when it starts (the click or Enter that opened it) do not count until they were released.
    /// </summary>
    internal sealed class KeyCapture
    {
        private readonly bool _gamepad;
        private readonly Func<string, bool> _isModifier;
        private HashSet<string> _ignored;
        private readonly List<string> _down = new List<string>(); // in the order they went down

        internal string Main = "";
        internal readonly List<string> Modifiers = new List<string>();

        internal KeyCapture(bool gamepad, Func<string, bool> isModifier = null)
        {
            _gamepad = gamepad;
            _isModifier = isModifier ?? (k => false);
        }

        internal CaptureResult Feed(ICollection<string> held)
        {
            if (_ignored == null) { _ignored = new HashSet<string>(held, StringComparer.Ordinal); return CaptureResult.Waiting; }
            _ignored.RemoveWhere(k => !held.Contains(k));

            foreach (var k in held)
            {
                if (_ignored.Contains(k) || _down.Contains(k)) continue;
                if (!_gamepad)
                {
                    if (k == "Escape") return CaptureResult.Cancelled;
                    if ((k == "Backspace" || k == "Delete") && _down.Count == 0) return CaptureResult.Cleared;
                    if (!_isModifier(k)) { Finish(k, _down); return CaptureResult.Done; }
                }
                else if (_down.Count > 0) { Finish(k, new List<string> { _down[0] }); return CaptureResult.Done; }
                _down.Add(k);
            }
            if (_down.Count == 0) return CaptureResult.Waiting;
            foreach (var k in _down)
            {
                if (held.Contains(k)) continue;
                // A modifier (or the only gamepad button) was let go without a second key: it is the binding itself.
                string last = _down[_down.Count - 1];
                _down.Remove(last);
                Finish(last, _down);
                return CaptureResult.Done;
            }
            return CaptureResult.Waiting;
        }

        private void Finish(string main, List<string> modifiers)
        {
            Main = main;
            Modifiers.Clear();
            Modifiers.AddRange(modifiers);
        }
    }

    /// <summary>One binding as the conflict check sees it.</summary>
    internal sealed class BoundKey
    {
        internal string Owner = "";
        internal string Name = "";
        internal string Main = "";
        internal string[] Modifiers = new string[0];
        internal bool ByGame;
    }

    internal static class HotkeyRules
    {
        /// <summary>
        /// Every pair of bindings of different owners that react to the same press: two mods on the same key with the same
        /// modifiers, and a mod on a key of the game (which ignores modifiers). Two keys of one mod are that mod's own choice.
        /// </summary>
        internal static List<KeyValuePair<BoundKey, BoundKey>> Conflicts(IList<BoundKey> keys)
        {
            var found = new List<KeyValuePair<BoundKey, BoundKey>>();
            for (int i = 0; i < keys.Count; i++)
                for (int j = i + 1; j < keys.Count; j++)
                {
                    BoundKey a = keys[i], b = keys[j];
                    if (a.Main.Length == 0 || !string.Equals(a.Main, b.Main, StringComparison.Ordinal)) continue;
                    if (a.ByGame && b.ByGame) continue;
                    if (a.ByGame || b.ByGame) { found.Add(a.ByGame ? Pair(b, a) : Pair(a, b)); continue; }
                    if (string.Equals(a.Owner, b.Owner, StringComparison.Ordinal) || !SameSet(a.Modifiers, b.Modifiers)) continue;
                    found.Add(string.CompareOrdinal(a.Owner, b.Owner) <= 0 ? Pair(a, b) : Pair(b, a));
                }
            return found;
        }

        internal static string Describe(KeyValuePair<BoundKey, BoundKey> c)
        {
            string key = (c.Key.Modifiers.Length > 0 ? string.Join(" + ", c.Key.Modifiers) + " + " : "") + c.Key.Main;
            return key + ": " + c.Key.Owner + " (" + c.Key.Name + ") and " + (c.Value.ByGame ? "the game (" : c.Value.Owner + " (") + c.Value.Name + ")";
        }

        private static KeyValuePair<BoundKey, BoundKey> Pair(BoundKey a, BoundKey b) { return new KeyValuePair<BoundKey, BoundKey>(a, b); }

        private static bool SameSet(string[] a, string[] b)
        {
            if (a.Length != b.Length) return false;
            foreach (var k in a) if (Array.IndexOf(b, k) < 0) return false;
            return true;
        }

        /// <summary>
        /// For a binding that wants its modifiers exactly: true when a modifier is held that the binding does not name.
        /// </summary>
        internal static bool HasExtra(IList<string> held, IList<string> wanted)
        {
            foreach (var h in held) if (!wanted.Contains(h)) return true;
            return false;
        }
    }
}
