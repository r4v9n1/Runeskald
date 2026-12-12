using System;
using System.Collections.Generic;
using System.Linq;
using RuneskaldPreloader.Shared;

namespace RuneskaldPreloader.Tests
{
    internal static partial class Program
    {
        private static void RegisterAssetTests()
        {
            Run("Assets: the game's own log lines are keyed once per prefab, time stamp ignored", GameLineKeys);
            Run("Assets: removed-mod lines name the mod from seen-content, host and client wording", RemovedLines);
            Run("Assets: vanilla list picks this version, else the newest older one", VanillaPick);
            Run("Assets: bundle owner by mod file or embedded resource; prefab owner by bundle asset name", Owners);
            Run("Assets: duplicates, shared item names and untranslated names", ContentChecks);
            Run("Assets: one line per mod and problem, alerts only for real faults", ProblemGrouping);
            Run("Assets: seen-content round trip keeps known owners", SeenRoundTrip);
        }

        private static void GameLineKeys()
        {
            const string stamp = "12/12/2026 10:00:01: ";
            Equal("Missing prefab hash: -12345", GameLines.Key(stamp + "Missing prefab hash: -12345\n"), "missing prefab");
            Equal("Destroyed invalid prefab ZDO:", GameLines.Key(stamp + "Destroyed invalid prefab ZDO:1234:56"), "near deletion has one key");
            Equal("Destroyed invalid predab ZDO:777", GameLines.Key(stamp + "Destroyed invalid predab ZDO:1:2  prefab hash:777"), "far deletion keyed by hash");
            Equal("Failed to find item prefab RS_Sword", GameLines.Key(stamp + "Failed to find item prefab RS_Sword"), "lost item by name");
            Equal<string>(null, GameLines.Key(stamp + "Loading world"), "other lines");
            Equal<string>(null, GameLines.Key(null), "null");

            GameLine g = AssetRules.ParseGameLine("Missing prefab hash: -12345");
            Equal("missing", g.Kind, "kind"); Equal(-12345, g.Hash, "hash");
            g = AssetRules.ParseGameLine("Destroyed invalid predab ZDO:777");
            Equal("destroyed", g.Kind, "far kind"); Equal(777, g.Hash, "far hash");
            g = AssetRules.ParseGameLine("Destroyed invalid prefab ZDO:");
            Equal("destroyed-near", g.Kind, "near kind");
            g = AssetRules.ParseGameLine("Failed to find item prefab 991");
            Equal("lost-item", g.Kind, "item kind"); Equal(991, g.Hash, "item hash");
            g = AssetRules.ParseGameLine("Failed to find item prefab RS_Sword");
            Equal("RS_Sword", g.Name, "item by name");
        }

        private static void RemovedLines()
        {
            var seen = new Dictionary<int, SeenEntry> { { 991, new SeenEntry { Hash = 991, Name = "RS_Sword", Mod = "Swords Plus", Version = "1.2.0" } } };
            Finding f = AssetRules.RemovedLine(AssetRules.ParseGameLine("Failed to find item prefab 991"), seen, true);
            True(f.Text.Contains("\"RS_Sword\"") && f.Text.Contains("mod \"Swords Plus\" 1.2.0") && f.Text.Contains("gone after your next save"), "lost item named: " + f.Text);
            Equal("removed:item:Swords Plus", f.Key, "one line per mod");
            f = AssetRules.RemovedLine(AssetRules.ParseGameLine("Missing prefab hash: 991"), seen, true);
            True(f.Text.Contains("deleted from this world") && f.Text.Contains("Swords Plus"), "host wording: " + f.Text);
            f = AssetRules.RemovedLine(AssetRules.ParseGameLine("Missing prefab hash: 991"), seen, false);
            True(f.Text.Contains("server uses a mod") && !f.Text.Contains("deleted"), "client wording: " + f.Text);
            f = AssetRules.RemovedLine(AssetRules.ParseGameLine("Missing prefab hash: 5"), seen, true);
            True(f.Text.Contains("no longer installed") && f.Key == "removed:obj:5", "unknown hash: " + f.Text);
            f = AssetRules.RemovedLine(AssetRules.ParseGameLine("Destroyed invalid prefab ZDO:"), seen, true);
            Equal("removed:near", f.Key, "near key");
            Equal<Finding>(null, AssetRules.RemovedLine(AssetRules.ParseGameLine("Failed to find item prefab RS_Sword"), seen, true), "typed item names are not save problems");
        }

        private static void VanillaPick()
        {
            bool exact;
            var lists = new[] { "vanilla-0.220.5.txt", "vanilla-1.0.32.txt", "other.txt" };
            Equal("vanilla-1.0.32.txt", AssetRules.PickVanilla(lists, "1.0.32", out exact), "same version"); True(exact, "exact");
            Equal("vanilla-1.0.32.txt", AssetRules.PickVanilla(lists, "1.0.33", out exact), "newer game"); True(!exact, "not exact");
            Equal("vanilla-0.220.5.txt", AssetRules.PickVanilla(lists, "0.221.1", out exact), "between");
            Equal("vanilla-1.0.32.txt", AssetRules.PickVanilla(lists, "0.100", out exact), "older than all: newest");
            Equal<string>(null, AssetRules.PickVanilla(new[] { "x.txt" }, "1.0.32", out exact), "none");
            HashSet<string> v = AssetRules.ParseVanilla("# header\r\nitem\tSwordIron\r\nprefab\tBeech1\n\n");
            Equal(2, v.Count, "parsed"); True(v.Contains(AssetRules.VanillaKey("item", "SwordIron")), "CRLF trimmed");
        }

        private static void Owners()
        {
            var files = new Dictionary<string, string> { { "swordsplus_assets", "Swords Plus" } };
            var res = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("Builder.Assets.builderbundle", "Builder") };
            string how;
            Equal("Swords Plus", AssetRules.BundleOwner("SwordsPlus_Assets", files, res, out how), "by file"); Equal("file", how, "how file");
            Equal("Builder", AssetRules.BundleOwner("builderbundle", files, res, out how), "by resource"); Equal("embedded", how, "how embedded");
            Equal<string>(null, AssetRules.BundleOwner("bundle", files, res, out how), "no partial-name match");
            Equal("rs_sword", AssetRules.AssetStem("Assets/Mods/Sword/RS_Sword.prefab"), "stem");

            var added = new List<ContentEntry> { new ContentEntry { Name = "RS_Sword" }, new ContentEntry { Name = "Shared" }, new ContentEntry { Name = "Lone" } };
            AssetRules.OwnByBundles(added, new[]
            {
                new KeyValuePair<string, string>("rs_sword", "Swords Plus"),
                new KeyValuePair<string, string>("shared", "Swords Plus"),
                new KeyValuePair<string, string>("shared", "Builder"),
            });
            Equal("Swords Plus", added[0].Mod, "owned"); Equal<string>(null, added[1].Mod, "two mods: unknown"); Equal<string>(null, added[2].Mod, "no bundle: unknown");
            added = new List<ContentEntry> { new ContentEntry { Name = "Lone" }, new ContentEntry { Name = "RS_Sword", Mod = "Swords Plus" }, new ContentEntry { Name = "Shared" } };
            AssetRules.OwnByRegistry(added, new[] { new KeyValuePair<string, string>("Lone", "Lone Mod"), new KeyValuePair<string, string>("RS_Sword", "Other"),
                new KeyValuePair<string, string>("Shared", "A"), new KeyValuePair<string, string>("Shared", "B") });
            Equal("Lone Mod", added[0].Mod, "registry owner"); Equal("Swords Plus", added[1].Mod, "known owner kept"); Equal<string>(null, added[2].Mod, "registry: two mods, unknown");
            var mix = new List<ContentEntry> { new ContentEntry { Kind = "piece", Mod = "LightMyFire" }, new ContentEntry { Kind = "piece", Mod = "LightMyFire" },
                new ContentEntry { Kind = "item", Mod = "Brennivin" }, new ContentEntry { Kind = "effect", Mod = "Brennivin" }, new ContentEntry { Kind = "game recipe", Mod = "X" } };
            Equal("Brennivin: 1 item, 1 effect; LightMyFire: 2 build pieces", AssetRules.OwnerSummary(mix, 4), "summary");
            Equal("Brennivin: 1 item, 1 effect; and 1 more mod", AssetRules.OwnerSummary(mix, 1), "summary capped");
        }

        private static void ContentChecks()
        {
            Equal("A", string.Join(",", AssetRules.DuplicateNames(new[] { "A", "B", "A", null }).ToArray()), "duplicates");
            var tokens = new[]
            {
                new KeyValuePair<string, string>("SwordIron", "$item_sword_iron"),
                new KeyValuePair<string, string>("RS_Sword", "$item_sword_iron"),
                new KeyValuePair<string, string>("Bow", "$item_bow"),
                new KeyValuePair<string, string>("BowHuntsman", "$item_bow"),
            };
            var clash = AssetRules.SharedTokens(tokens, new HashSet<string> { "RS_Sword" });
            Equal(1, clash.Count, "only groups with a mod item");
            Equal("RS_Sword,SwordIron", string.Join(",", clash[0].Value.ToArray()), "names");
            True(AssetRules.Untranslated("$rs_x", "[rs_x]"), "bracketed");
            True(!AssetRules.Untranslated("$rs_x", "Sword"), "translated");
            True(!AssetRules.Untranslated("Plain name", "[Plain name]"), "not a token");
        }

        private static void ProblemGrouping()
        {
            var a = new ContentEntry { Kind = "recipe", Name = "Recipe_RS_Sword", Mod = "Swords Plus" }; a.Problems.Add("missing ingredient");
            var b = new ContentEntry { Kind = "recipe", Name = "Recipe_RS_Axe", Mod = "Swords Plus" }; b.Problems.Add("missing ingredient");
            var c = new ContentEntry { Kind = "item", Name = "RS_Sword", Mod = "Swords Plus" }; c.Problems.Add("no icon"); c.Problems.Add("untranslated");
            var d = new ContentEntry { Kind = "item", Name = "X1" }; d.Problems.Add("no icon");
            List<Finding> info;
            List<Finding> alerts = AssetRules.ProblemLines(new[] { a, b, c, d }, out info);
            Equal(1, alerts.Count, "one alert for two recipes");
            True(alerts[0].Text.StartsWith("Swords Plus: 2 recipes with a missing ingredient") && alerts[0].Text.Contains("Recipe_RS_Axe, Recipe_RS_Sword"), alerts[0].Text);
            Equal(3, info.Count, "icon and name lines are info");
            True(info.Any(f => f.Text == "a mod (owner unknown): 1 item without an icon: X1"), string.Join(" | ", info.Select(f => f.Text).ToArray()));
            Equal("212 MB", AssetRules.Size(212L * 1024 * 1024), "size MB");
            Equal("1.5 MB", AssetRules.Size(1536L * 1024), "size small MB");
        }

        private static void SeenRoundTrip()
        {
            var seen = new Dictionary<int, SeenEntry>();
            var added = new[] { new ContentEntry { Kind = "item", Name = "RS_Sword", Hash = 991, Mod = "Swords Plus" } };
            True(AssetRules.MergeSeen(seen, added, m => "1.2.0", "2026-12-12"), "first merge changes");
            True(!AssetRules.MergeSeen(seen, added, m => "1.2.0", "2026-12-12"), "same day no change");
            var unknown = new[] { new ContentEntry { Kind = "item", Name = "RS_Sword", Hash = 991 } };
            AssetRules.MergeSeen(seen, unknown, m => null, "2026-12-13");
            Equal("Swords Plus", seen[991].Mod, "unknown owner never wipes a known one");
            Dictionary<int, SeenEntry> back = AssetRules.ParseSeen(AssetRules.FormatSeen(seen.Values));
            Equal("RS_Sword", back[991].Name, "name"); Equal("Swords Plus", back[991].Mod, "mod"); Equal("1.2.0", back[991].Version, "version"); Equal("2026-12-13", back[991].Date, "date");
        }
    }
}
