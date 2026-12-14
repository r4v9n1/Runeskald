using System;
using System.Collections.Generic;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    internal static partial class Program
    {
        private static void ChordReading()
        {
            string mod, button;
            Check(ChordRules.Read("", out mod, out button) == null && button == "", "empty is no binding");
            Check(ChordRules.Read("JoyButtonY", out mod, out button) == null && button == "JoyButtonY" && mod == "", "one button");
            Check(ChordRules.Read(" joylbumper+buttony ", out mod, out button) == null && mod == "JoyLBumper" && button == "JoyButtonY", "case, blanks and a missing Joy do not matter");
            Check(ChordRules.Read("JoyLBumper + JoyLBumper", out mod, out button) != null && button == "", "the same button twice is refused");
            Check(ChordRules.Read("JoyA + JoyB + JoyX", out mod, out button).Contains("at most two"), "three buttons are refused");
            string error = ChordRules.Read("JoyLBumber + JoyButtonY", out mod, out button);
            Check(error.Contains("JoyLBumber") && error.Contains("JoyLBumper"), "a typo names the closest button: " + error);
            Check(ChordRules.Read("Banana", out mod, out button).Contains("JoyDPadUp"), "with nothing close the names are listed");
            foreach (var b in ChordRules.Buttons)
            {
                Check(ChordRules.Read(ChordRules.Write("", b), out mod, out button) == null && button == b && mod == "", b + " round trip");
                if (b != "JoyLTrigger") Check(ChordRules.Read(ChordRules.Write("JoyLTrigger", b), out mod, out button) == null && button == b && mod == "JoyLTrigger", b + " with a modifier round trip");
            }
            for (int i = 0; i < ChordRules.Capturable; i++) Check(!ChordRules.Buttons[i].Contains("Stick") || ChordRules.Buttons[i].EndsWith("Stick"), "no stick direction can be captured: " + ChordRules.Buttons[i]);
        }

        private static string Capture(bool gamepad, params string[] frames)
        {
            var c = new KeyCapture(gamepad, k => k.StartsWith("Left") || k.StartsWith("Right"));
            foreach (var f in frames)
            {
                var r = c.Feed(f.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
                if (r == CaptureResult.Done) return string.Join("+", c.Modifiers.ToArray()) + ">" + c.Main;
                if (r != CaptureResult.Waiting) return r.ToString();
            }
            return "Waiting";
        }

        private static void KeyCaptureWorks()
        {
            Check(Capture(false, "", "K") == ">K", "one key");
            Check(Capture(false, "", "LeftControl", "LeftControl K") == "LeftControl>K", "a key with a modifier");
            Check(Capture(false, "", "LeftControl", "LeftControl LeftShift", "LeftControl LeftShift K") == "LeftControl+LeftShift>K", "two modifiers");
            Check(Capture(false, "", "LeftControl", "") == ">LeftControl", "a modifier alone, on release");
            Check(Capture(false, "", "LeftControl", "LeftControl") == "Waiting", "a held modifier waits");
            Check(Capture(false, "Return", "Return", "", "K") == ">K", "the Enter that opened the field does not count");
            Check(Capture(false, "Return", "Return", "", "Return") == ">Return", "pressed again it does");
            Check(Capture(false, "", "Escape") == "Cancelled", "Escape cancels");
            Check(Capture(false, "", "Delete") == "Cleared" && Capture(false, "", "Backspace") == "Cleared", "Delete and Backspace clear");
            Check(Capture(false, "", "LeftControl", "LeftControl Delete") == "LeftControl>Delete", "Ctrl+Delete is a binding");
            Check(Capture(true, "JoyButtonA", "JoyButtonA", "", "JoyLBumper", "JoyLBumper JoyButtonY") == "JoyLBumper>JoyButtonY", "two gamepad buttons, the opening press ignored");
            Check(Capture(true, "", "JoyButtonY", "") == ">JoyButtonY", "one gamepad button, on release");
        }

        private static BoundKey Bound(string owner, string main, params string[] mods) { return new BoundKey { Owner = owner, Name = owner + "-key", Main = main, Modifiers = mods }; }

        private static void HotkeyConflicts()
        {
            var game = Bound("", "K"); game.ByGame = true; game.Name = "AutoRun";
            var game2 = Bound("", "K"); game2.ByGame = true;
            var found = HotkeyRules.Conflicts(new List<BoundKey> { Bound("b", "F7"), Bound("a", "F7"), Bound("a", "F7"), Bound("c", "F7", "LeftControl"), Bound("d", ""), Bound("e", "") });
            Check(found.Count == 2, "two pairs on F7: a and b, twice; not a with itself, not Ctrl+F7, not unbound keys (" + found.Count + ")");
            Check(HotkeyRules.Describe(found[0]) == "F7: a (a-key) and b (b-key)", "named in a fixed order: " + HotkeyRules.Describe(found[0]));
            found = HotkeyRules.Conflicts(new List<BoundKey> { game, Bound("m", "K", "LeftControl"), game2 });
            Check(found.Count == 2 && HotkeyRules.Describe(found[0]) == "LeftControl + K: m (m-key) and the game (AutoRun)", "the game ignores modifiers: " + (found.Count > 0 ? HotkeyRules.Describe(found[0]) : "none"));
            Check(HotkeyRules.Conflicts(new List<BoundKey> { Bound("a", "K", "LeftShift", "LeftControl"), Bound("b", "K", "LeftControl", "LeftShift") }).Count == 1, "the order of modifiers does not matter");
            Check(HotkeyRules.HasExtra(new[] { "LeftControl" }, new string[0]) && !HotkeyRules.HasExtra(new[] { "LeftControl" }, new[] { "LeftControl" }), "an extra modifier is seen");
        }

        private static void MenuOrderAndRoom()
        {
            var list = new List<MenuRules.Entry>
            {
                new MenuRules.Entry { Place = 1, Order = 0, Owner = "z", Text = "Z" }, new MenuRules.Entry { Place = 1, Order = 0, Owner = "a", Text = "B" },
                new MenuRules.Entry { Place = 1, Order = 0, Owner = "a", Text = "A" }, new MenuRules.Entry { Place = 1, Order = -1, Owner = "z", Text = "first" },
                new MenuRules.Entry { Place = 0, Order = 9, Owner = "z", Text = "top" },
            };
            list.Sort(MenuRules.Compare);
            Check(string.Join(" ", list.ConvertAll(e => e.Text).ToArray()) == "top first A B Z", "place, order, owner, text");
            float h, raise;
            MenuRules.Fit(5, 5, 46f, out h, out raise); Check(h == 46f && raise == 0f, "the game's own menu is not touched");
            MenuRules.Fit(5, 6, 46f, out h, out raise); Check(h > 38f && h < 39f && raise == 0f, "one more: closer rows, same room (" + h + ")");
            MenuRules.Fit(5, 10, 46f, out h, out raise); Check(h == 36f && raise == 130f, "ten: least height, the list is raised (" + raise + ")");
        }

        private static void HintChoice()
        {
            var ranks = new List<HintRules.Rank>
            {
                new HintRules.Rank { Kind = HintKind.Condition, Priority = 100, Owner = "a", Sequence = 0 }, new HintRules.Rank { Kind = HintKind.Item, Priority = 0, Owner = "b", Sequence = 1 },
                new HintRules.Rank { Kind = HintKind.Item, Priority = 5, Owner = "c", Sequence = 2 }, new HintRules.Rank { Kind = HintKind.Piece, Priority = 0, Owner = "d", Sequence = 3 },
                new HintRules.Rank { Kind = HintKind.Item, Priority = 0, Owner = "a", Sequence = 4 },
            };
            ranks.Sort(HintRules.Compare);
            Check(string.Join(" ", ranks.ConvertAll(r => r.Sequence.ToString()).ToArray()) == "3 2 4 1 0", "piece, item by priority then owner, condition");
            var show = new bool[4];
            Check(!HintRules.Choose(new[] { true, false, true, false }, new[] { false, false, false, true }, show) && show[0] && !show[1] && show[2] && !show[3], "adding hints all show");
            Check(HintRules.Choose(new[] { true, true, true, false }, new[] { false, true, true, false }, show) && show[0] && show[1] && !show[2], "only the first replacing hint shows");
        }
    }
}
