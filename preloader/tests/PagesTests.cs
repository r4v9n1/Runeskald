using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RuneskaldPreloader.Console;

namespace RuneskaldPreloader.Tests
{
    internal static partial class Program
    {
        private static void RegisterPagesTests()
        {
            Run("Pages: activity.txt sections parse, none lines count as empty", PagesActivityParse);
            Run("Pages: mods table joins activity facts and log counts per mod", PagesModTable);
            Run("Pages: log lines group by mod and text, numbers and item names aside", PagesLogGroups);
            Run("Pages: Player.log keeps only the game's own problem lines", PagesGameLog);
            Run("Pages: keys switch and scroll, render fills the window", PagesKeysAndRender);
            Run("Pages: log tail reads added lines and starts over on a new file", PagesTail);
            Run("Pages: shared game methods fold to one line per method", PagesSharedFold);
        }

        // Shortened from the owner's activity.txt of 2026-12-12 05:47:40.
        private static readonly string SampleActivity = string.Join("\n", new[]
        {
            "Runeskald Preloader 0.4.2 - what mods are doing",
            "Read 2026-12-12 05:47:40, in the world. Read again at the main menu and 10 s after each time you enter a world.",
            "",
            "== Duplicate registrations ==",
            "  none found",
            "",
            "== Harmony patches per mod ==",
            "  InventoryLink: 22 patches on 13 game methods (5 prefix, 13 postfix, 4 finalizer)",
            "  LightMyFire: 19 patches on 19 game methods (16 prefix, 3 postfix)",
            "  Server Devcommands: 137 patches on 107 game methods (52 prefix, 69 postfix, 9 transpiler, 7 finalizer)",
            "",
            "== Game methods several mods change (worth knowing when two mods misbehave together) ==",
            "  Inventory.AddItem: prefixes run Equipment Sheet, then LightMyFire",
            "  Chat.Update: TerraChat can stop the game's own code here; the prefixes and postfixes of Server Devcommands still run",
            "",
            "== Patch order requests that do nothing ==",
            "  none",
            "",
            "== Settings per mod ==",
            "  InventoryLink: 9 settings in r4v9n1.inventorylink.cfg",
            "  InventoryLink Auto Sort: 5 settings in r4v9n1.inventorylink.autosort.cfg; keys: [General] SortKey = LeftAlt + X",
            "",
            "== Synced settings (Runeskald) ==",
            "  InventoryLink: this PC's settings (host)",
            "",
            "== Console commands added by mods ==",
            "  Server Devcommands: addstatus, alias, bind",
            "",
            "== Content added by mods ==",
            "  LightMyFire: 4 pieces (R4V9N1_LightMyFireCoalBarrel, R4V9N1_LightMyFireOreChest, R4V9N1_LightMyFireResinBarrel, R4V9N1_LightMyFireWoodBarrel)",
            "",
            "== Start-up time per mod (BepInEx load order: loading the mod file and its Awake) ==",
            "  1. InventoryLink 1.2.1: 57 ms",
            "  2. LightMyFire 1.2.1: 187 ms",
            "  3. Server Devcommands 1.120: 549 ms",
            "",
            "== Errors by mod ==",
            "  none",
            "",
        });

        private static void PagesActivityParse()
        {
            ActivityDoc d = ActivityDoc.Parse(SampleActivity.Replace("\n", "\r\n"));
            Equal(10, d.Sections.Count, "sections");
            True(d.ReadLine.StartsWith("Read 2026-12-12 05:47:40", StringComparison.Ordinal), "read line");
            Equal(0, d.Items("Duplicate registrations").Count, "none found is empty");
            Equal(2, d.Items("Game methods several mods change").Count, "shared methods");
            Equal("22 patches on 13 game methods (5 prefix, 13 postfix, 4 finalizer)", d.ByMod("Harmony patches")["InventoryLink"], "by mod, CR removed");
            Equal(0, ActivityDoc.Parse(null).Sections.Count, "no file");
        }

        private static List<ModRow> SampleMods()
        {
            return new List<ModRow>
            {
                new ModRow { Status = "OK", NameVersion = "InventoryLink 1.2.1" },
                new ModRow { Status = "OK", NameVersion = "LightMyFire 1.2.1" },
                new ModRow { Status = "OK", NameVersion = "Server Devcommands 1.120" },
                new ModRow { Status = "OK", NameVersion = "InventoryLink Auto Sort 0.1.3" },
            };
        }

        private static void PagesModTable()
        {
            var p = new Pages { Activity = ActivityDoc.Parse(SampleActivity) };
            p.BepInExLog.Add("[Warning:InventoryLink] InventoryLink could not pull 20x $item_silver after placement. The container contents may have changed.");
            p.BepInExLog.Add("[Error  :LightMyFire] NullReferenceException in Feed");
            List<Pages.ModLine> t = p.ModTable(SampleMods());
            Equal(4, t.Count, "one row per mod");
            Pages.ModLine il = t.First(r => r.Name == "InventoryLink");
            Equal("22", il.Patches, "patches");
            Equal("9", il.Settings, "settings");
            Equal("57 ms", il.Start, "start");
            Equal(1, il.Warn, "warnings of this mod only (not InventoryLink Auto Sort)");
            Pages.ModLine sort = t.First(r => r.Name == "InventoryLink Auto Sort");
            Equal(0, sort.Warn, "no warnings for the other mod");
            Equal("5", sort.Settings, "a name that starts like another mod's");
            Equal("3", t.First(r => r.Name == "Server Devcommands").Commands, "commands counted");
            Equal("4 pieces", t.First(r => r.Name == "LightMyFire").Adds, "content without the names");
            Equal(1, t.First(r => r.Name == "LightMyFire").Err, "error counted");
            Equal("Server Devcommands", Pages.BaseName("Server Devcommands 1.120"), "base name");
            Equal("Mod", Pages.BaseName("Mod 2"), "a last word that starts with a digit is the version");
        }

        private static void PagesLogGroups()
        {
            var d = new LogDigest(false);
            foreach (string item in new[] { "20x $item_silver", "20x $item_iron", "60x $item_wood", "6x $item_stone" })
                d.Add("[Warning:InventoryLink] InventoryLink could not pull " + item + " after placement. The container contents may have changed.");
            d.Add("[Info   :InventoryLink] InventoryLink 1.2.1 loaded.");
            d.Add("[Warning:  BepInEx] Skipping [x] because of y");
            d.Add("[Fatal  :Odd] it broke");
            Equal(5, d.Warnings, "warnings");
            Equal(1, d.Errors, "fatal is an error");
            var g = d.Groups.First(x => x.Source == "InventoryLink");
            Equal(4, g.Count, "one group for the same message");
            True(g.Text.Contains("6x $item_stone"), "newest text kept: " + g.Text);
            Equal(3, d.Groups.Count(), "groups");
            d.Clear();
            Equal(0, d.Groups.Count(), "clear");
        }

        private static void PagesGameLog()
        {
            var d = new LogDigest(true);
            d.Add("12/12/2026 05:46:32: Missing attach item: 371857150  ob:Player(Clone)  joint:Helmet_attach");
            d.Add("NullReferenceException: Object reference not set to an instance of an object");
            d.Add("  at Player.Update () [0x00000] in <x>:0");
            d.Add("[Warning:InventoryLink] InventoryLink could not pull 6x $item_stone after placement.");
            d.Add("12/12/2026 05:48:27: Placed piece_checkmystuff_barrel");
            Equal(1, d.Warnings, "missing line is a warning");
            Equal(1, d.Errors, "exception is an error");
            True(d.Groups.All(g => g.Source == "game"), "all from the game");
        }

        private static void PagesKeysAndRender()
        {
            var p = new Pages { Activity = ActivityDoc.Parse(SampleActivity) };
            Equal(Pages.Status, p.Page, "starts on status");
            True(p.Key(ConsoleKey.D4, 10) && p.Page == Pages.Clashes, "4 = clashes");
            True(p.Key(ConsoleKey.Tab, 10) && p.Page == Pages.Logs, "tab = next");
            p.Key(ConsoleKey.D6, 10);
            p.Key(ConsoleKey.Tab, 10);
            Equal(Pages.Status, p.Page, "tab wraps to status");
            True(!p.Key(ConsoleKey.R, 10), "R is not a page key");
            True(p.TabLine().Contains("[4] Clashes (2)"), "clash badge: " + p.TabLine());
            foreach (int page in new[] { Pages.Live, Pages.Mods, Pages.Clashes, Pages.Logs, Pages.Details })
            {
                p.Page = page;
                List<ScreenLine> s = p.Render(100, 20, " HEAD", SampleMods(), null);
                Equal(20, s.Count, "height of page " + page);
                True(s.All(l => l.Text.Length == 99), "width of page " + page);
                True(s[1].Text.Contains(">[" + page + "] "), "current page marked: " + s[1].Text);
            }
            p.Page = Pages.Details;
            p.Key(ConsoleKey.End, 10);
            List<ScreenLine> end = p.Render(100, 20, " HEAD", SampleMods(), null);
            True(end[end.Count - 2].Text.Contains(" of "), "scroll position shown: " + end[end.Count - 2].Text);
            True(p.Scroll > 0, "scrolled to the end and clamped: " + p.Scroll);
            p.Key(ConsoleKey.Home, 10);
            Equal(0, p.Scroll, "home");
            p.Page = Pages.Mods;
            string mods = string.Join("\n", p.Render(130, 30, " HEAD", SampleMods(), null).Select(l => l.Text).ToArray());
            True(mods.Contains("LeftAlt + X") && mods.Contains("549 ms*"), "keys and slowest mod shown:\n" + mods);
        }

        private static void PagesSharedFold()
        {
            var items = new List<string>
            {
                "Inventory.AddItem: prefixes run Equipment Sheet, then LightMyFire (Equipment Sheet and LightMyFire have the same priority, so the one whose patch was added first runs first; that follows load order)",
                "Inventory.AddItem: Equipment Sheet can stop the game's own code here; the prefixes and postfixes of LightMyFire still run",
                "Inventory.AddItem: LightMyFire can stop the game's own code here; the prefixes and postfixes of Equipment Sheet still run",
                "Chat.Update: TerraChat can stop the game's own code here; the prefixes and postfixes of Server Devcommands still run",
                "Player.CreateTombStone: prefixes run BrennivinProtection, then Equipment Sheet",
                "Some.Method: a line in a form this window does not know",
            };
            List<string> f = Pages.SharedMethods(items);
            Equal(4, f.Count, "one line per method plus the unknown line");
            Equal("Inventory.AddItem - runs Equipment Sheet > LightMyFire (same priority: load order decides); can skip the game's code: Equipment Sheet, LightMyFire", f[0], "folded");
            Equal("Chat.Update - can skip the game's code: TerraChat", f[1], "stop only");
            Equal("Player.CreateTombStone - runs BrennivinProtection > Equipment Sheet", f[2], "order only");
            Equal(items[5], f[3], "unknown form kept as written");
        }

        private static void PagesTail()
        {
            string path = Path.Combine(_temp, "tail.log");
            File.WriteAllText(path, "one\ntwo\nhalf");
            var t = new LineTail(path, 1024);
            bool restarted;
            List<string> lines = t.Read(out restarted);
            Equal(2, lines.Count, "whole lines only");
            True(!restarted, "first read is not a restart");
            Equal<List<string>>(null, t.Read(out restarted), "nothing new");
            File.AppendAllText(path, " done\n");
            Equal("half done", t.Read(out restarted)[0], "line finished later");
            File.WriteAllText(path, "new\n");
            lines = t.Read(out restarted);
            True(restarted && lines.Count == 1 && lines[0] == "new", "new file starts over");
            File.WriteAllText(path, new string('x', 3000) + "\nlast\n");
            var big = new LineTail(path, 100);
            lines = big.Read(out restarted);
            True(big.SkippedStart && lines.Last() == "last", "long file: only its end is read");
        }
    }
}
