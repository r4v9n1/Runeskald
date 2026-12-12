using System;
using System.Collections.Generic;
using System.Linq;
using RuneskaldPreloader.Console;
using RuneskaldPreloader.Shared;

namespace RuneskaldPreloader.Tests
{
    internal static partial class Program
    {
        private static void RegisterLiveTests()
        {
            Run("Live: built, removed and owner moves of mod objects; objects coming into range are not new", LiveObjects);
            Run("Live: removals are not reported while the player travels", LiveTravel);
            Run("Live: mod items in the inventory and values on the character", LiveItemsAndData);
            Run("Live: a patch added during play on a method another mod changes is a clash", LivePatches);
            Run("Live: many lines of one kind are capped", LiveCap);
            Run("Live: file lines round trip; the page merges, collapses and filters", LivePage);
        }

        private static LiveObject Obj(string name, string kind, long owner, float x, bool here)
        {
            return new LiveObject { Name = name, Mod = "LightMyFire", Kind = kind, Owner = owner, X = x, Z = 0, CreatedHere = here };
        }

        private static void LiveObjects()
        {
            const long me = 111, other = 222;
            var before = new Dictionary<string, LiveObject> { { "a", Obj("Chest", "piece", me, 5, false) }, { "b", Obj("Barrel", "piece", me, 10, false) } };
            var after = new Dictionary<string, LiveObject>
            {
                { "a", Obj("Chest", "piece", other, 5, false) },
                { "c", Obj("OreChest", "piece", me, 3, true) },
                { "d", Obj("Loaded", "piece", other, 30, false) },
                { "e", Obj("Brennivin", "item", me, 2, true) },
            };
            List<LiveEvent> ev = LiveRules.Objects(before, after, 0, 0, 0, me);
            Equal(4, ev.Count, "events: " + string.Join(" | ", ev.Select(e => e.Kind + " " + e.Text).ToArray()));
            True(ev.Any(e => e.Kind == "NEW" && e.Text == "built OreChest, 3 m away"), "built");
            True(ev.Any(e => e.Kind == "NEW" && e.Text.StartsWith("Brennivin is on the ground")), "item on the ground");
            True(ev.Any(e => e.Kind == "GONE" && e.Text == "removed Barrel, 10 m away"), "removed");
            True(ev.Any(e => e.Kind == "OWNER" && e.Text.StartsWith("Chest: owner is now another player or the server (was this PC)")), "owner");
            True(!ev.Any(e => e.Text.Contains("Loaded")), "an old object coming into range is not new");
        }

        private static void LiveTravel()
        {
            var before = new Dictionary<string, LiveObject> { { "b", Obj("Barrel", "piece", 1, 10, false) } };
            Equal(0, LiveRules.Objects(before, new Dictionary<string, LiveObject>(), 0, 0, 25, 1).Count, "moving: unloads are not removals");
            var far = new Dictionary<string, LiveObject> { { "b", Obj("Barrel", "piece", 1, 60, false) } };
            Equal(0, LiveRules.Objects(far, new Dictionary<string, LiveObject>(), 0, 0, 0, 1).Count, "far away: out of range, not removed");
        }

        private static void LiveItemsAndData()
        {
            List<LiveEvent> items = LiveRules.Items(new Dictionary<string, int> { { "Mead", 3 }, { "Old", 1 } }, new Dictionary<string, int> { { "Mead", 5 }, { "New", 2 } }, n => "Brennivin");
            Equal(3, items.Count, "three changes");
            True(items.Any(e => e.Text == "+2 Mead in your inventory (now 5)" && e.Mod == "Brennivin"), "gain");
            True(items.Any(e => e.Text == "-1 Old in your inventory (now 0)"), "loss");
            List<LiveEvent> data = LiveRules.Data(
                new Dictionary<string, string> { { "EqSheet/slot", "1" }, { "EqSheet/old", "x" }, { "Same/k", "v" } },
                new Dictionary<string, string> { { "EqSheet/slot", "2" }, { "EqSheet/new", "y" }, { "Same/k", "v" }, { "noslash", "z" } });
            Equal(1, data.Count, "one line per mod prefix");
            Equal("EqSheet", data[0].Mod, "prefix");
            Equal("3 values on your character: new set, old removed, slot changed", data[0].Text, "data text");
        }

        private static void LivePatches()
        {
            var before = new HashSet<string> { "Inventory.AddItem|Equipment Sheet", "Player.Update|Gone Mod" };
            var after = new HashSet<string> { "Inventory.AddItem|Equipment Sheet", "Inventory.AddItem|LateMod", "Chat.Update|LateMod" };
            List<LiveEvent> ev = LiveRules.Patches(before, after);
            True(ev.Any(e => e.Kind == "PATCH" && e.Mod == "LateMod" && e.Text == "patched Chat.Update during play"), "late patch");
            True(ev.Any(e => e.Kind == "CLASH" && e.Text == "Inventory.AddItem is now changed by LateMod and Equipment Sheet"), "clash");
            True(!ev.Any(e => e.Kind == "CLASH" && e.Text.StartsWith("Chat.Update")), "no clash on a method only one mod changes");
            True(ev.Any(e => e.Kind == "PATCH" && e.Mod == "Gone Mod" && e.Text.Contains("removed")), "removed patches");
        }

        private static void LiveCap()
        {
            var list = Enumerable.Range(0, 20).Select(i => new LiveEvent { Kind = "NEW", Mod = "M", Text = "built x" + i }).ToList();
            List<LiveEvent> capped = LiveRules.Cap(list);
            Equal(LiveRules.MaxLinesPerKind, capped.Count, "capped");
            Equal("and 13 more like this", capped.Last().Text, "rest counted");
        }

        private static void LivePage()
        {
            string line = LiveRules.Line(new DateTime(2026, 12, 12, 6, 12, 4), new LiveEvent { Kind = "NEW", Mod = "LightMyFire", Text = "built\tOreChest\n, 3 m away" });
            LiveEvent back = LiveRules.Parse(line);
            True(back != null && back.Time == "06:12:04" && back.Text == "built OreChest , 3 m away", "round trip without tabs or breaks: " + line);
            True(LiveRules.Parse("garbage") == null, "bad lines skipped");

            var p = new Pages();
            p.LiveLog.FromRuneskald("05:47:30 [STAGE  ] In world");
            p.LiveLog.FromRuneskald("05:47:30 [MODS   ] In world: 12 mods - 12 OK");
            p.LiveLog.FromLiveFile(line);
            p.LiveLog.FromBepInEx("[Warning:InventoryLink] InventoryLink could not pull 20x $item_silver after placement.", "06:12:05");
            p.LiveLog.FromBepInEx("[Warning:InventoryLink] InventoryLink could not pull 6x $item_stone after placement.", "06:12:09");
            p.LiveLog.FromBepInEx("[Info   :   BepInEx] Loading [x]", "06:12:09");
            p.LiveLog.FromBepInEx("[Info   :LightMyFire] Refilled 3 fires", "06:12:10");
            Equal(4, p.LiveLog.Rows.Count, "stage, built, warnings (one row), info; MODS and BepInEx's own lines left out");
            Equal(2, p.LiveLog.Rows[2].Count, "repeat collapsed");
            True(p.TabLine().Contains("[2] Live (5 new)"), "unseen badge: " + p.TabLine());
            p.Page = Pages.Live;
            string page = string.Join("\n", p.Render(110, 20, " HEAD", new List<ModRow>(), null).Select(l => l.Text).ToArray());
            True(page.Contains("06:12:10 LOG") && page.IndexOf("06:12:10 LOG", StringComparison.Ordinal) < page.IndexOf("05:47:30 STAGE", StringComparison.Ordinal), "newest first:\n" + page);
            True(page.Contains("(x2)") && page.Contains("[F] filter"), "count and filter key:\n" + page);
            True(!p.TabLine().Contains("new)"), "seen after showing");
            True(p.Key(ConsoleKey.F, 10) && p.LiveFilter == 1, "F changes the filter");
            page = string.Join("\n", p.Render(110, 20, " HEAD", new List<ModRow>(), null).Select(l => l.Text).ToArray());
            True(page.Contains("built OreChest") && !page.Contains("Refilled"), "mod actions only:\n" + page);
            p.Key(ConsoleKey.F, 10);
            page = string.Join("\n", p.Render(110, 20, " HEAD", new List<ModRow>(), null).Select(l => l.Text).ToArray());
            True(page.Contains("could not pull") && !page.Contains("built OreChest"), "problems only:\n" + page);
            p.Page = Pages.Mods;
            True(!p.Key(ConsoleKey.F, 10), "F does nothing on other pages");
        }
    }
}
