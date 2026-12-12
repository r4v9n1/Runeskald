using System.Collections.Generic;
using RuneskaldPreloader.Shared;

namespace RuneskaldPreloader.Tests
{
    internal static partial class Program
    {
        private static void RegisterLoadTimeTests()
        {
            Run("Load time: BepInEx Loading lines give name and GUID", LoadTimeParse);
            Run("Load time: gaps between timed lines give each mod's start-up time", LoadTimeGaps);
        }

        private static void LoadTimeParse()
        {
            string name, guid;
            // The line form in the owner's LogOutput.log (2026-12-12).
            True(LoadTimes.TryParseLoading("Loading [Equipment Sheet 2.0.15] (r4v9n1.equipmentsheet)", out name, out guid), "pack form parses");
            Equal("Equipment Sheet 2.0.15", name, "name and version");
            Equal("r4v9n1.equipmentsheet", guid, "guid");
            True(LoadTimes.TryParseLoading("Loading [Plain Mod 1.0.0]", out name, out guid), "BepInEx 5 form without guid");
            Equal("Plain Mod 1.0.0", name, "name without guid");
            Equal<string>(null, guid, "no guid");
            True(LoadTimes.TryParseLoading("Loading [Odd [x] Mod 1.0] (odd.guid)", out name, out guid) && name == "Odd [x] Mod 1.0" && guid == "odd.guid", "brackets inside the name");
            True(!LoadTimes.TryParseLoading("Loaded [x]", out name, out guid), "other lines are not load lines");
            True(LoadTimes.IsMarker("Chainloader startup complete (12 loaded, 0 skipped, 0 failed)"), "complete line is a marker");
            True(!LoadTimes.IsMarker("Chainloader started"), "started line is not a marker");
        }

        private static void LoadTimeGaps()
        {
            const long f = 1000000; // ticks per second
            var lines = new List<KeyValuePair<long, string>>
            {
                new KeyValuePair<long, string>(0, "Loading [A 1.0] (a)"),
                new KeyValuePair<long, string>(120000, "Loading [Slow 2.0] (slow)"),
                new KeyValuePair<long, string>(2135000, "Loading [C 3.0] (c)"),
                new KeyValuePair<long, string>(2140000, "Chainloader startup complete (3 loaded, 0 skipped, 0 failed)"),
                new KeyValuePair<long, string>(9000000, "Loading [Late 1.0] (late)"),
            };
            var t = LoadTimes.Compute(lines, f);
            Equal(3, t.Count, "three mods timed, nothing after startup complete");
            Equal("A 1.0", t[0].Name, "load order kept");
            Equal(120, (int)System.Math.Round(t[0].Ms), "A 120 ms");
            Equal(2015, (int)System.Math.Round(t[1].Ms), "Slow 2015 ms");
            Equal(5, (int)System.Math.Round(t[2].Ms), "last mod ends at startup complete");
            Equal("mods started in 2.1 s, slowest Slow 2.0 2.0 s", LoadTimes.Summary(t), "Mods loaded addition");
            Equal("2. Slow 2.0: 2.0 s", LoadTimes.Lines(t)[1], "activity line");
            Equal("3. C 3.0: 5 ms", LoadTimes.Lines(t)[2], "short times in ms");
            var open = LoadTimes.Compute(new List<KeyValuePair<long, string>> { new KeyValuePair<long, string>(0, "Loading [A 1.0] (a)") }, f);
            Equal(0, open.Count, "a mod with no later line is not given a time");
            Equal<string>(null, LoadTimes.Summary(open), "nothing timed, nothing added");
        }
    }
}
