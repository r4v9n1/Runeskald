using System.Collections.Generic;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    internal static partial class Program
    {
        private static AssetAddress Parsed(string name)
        {
            AssetAddress a;
            return StandInRules.TryParse(name, out a) ? a : null;
        }

        private static void StandInNames()
        {
            var a = Parsed("rs~Ruby");
            Check(a != null && a.Root == "Ruby" && a.Child == "" && a.Slot == -1 && !a.InPrefab, "a plain name");
            a = Parsed("rs~SwordIron~attach~blade#1");
            Check(a != null && a.Root == "SwordIron" && a.Child == "attach/blade" && a.Slot == 1 && a.InPrefab, "child and slot");
            Check(Parsed("rs~SwordIron#0").InPrefab, "#0 means inside the prefab");
            Check(Parsed("rs~fire_pit (2)").Root == "fire_pit", "the number Unity adds to a second copy");
            Check(Parsed("rs~Wood_mat (Instance)").Root == "Wood_mat" && Parsed("rs~Wood(Clone) (1)").Root == "Wood", "copy suffixes");
            Check(Parsed("rs~Big Rock (old)").Root == "Big Rock (old)", "other brackets and blanks stay");
            foreach (string bad in new[] { null, "", "Ruby", "RS~Ruby", "rs~", "rs~ ", "rs~~x", "rs~x~", "rs~x~~y", "rs~x#", "rs~x#-1", "rs~x#a", "rs~#1" })
                Check(Parsed(bad) == null, "not a stand-in: '" + bad + "'");

            AssetAddress c;
            Check(StandInRules.TryParseExact("rs~SwordIron~attach~Viking_Sword (1)", out c) && c.Child == "attach/Viking_Sword (1)", "a game child that really ends in (1)");
            Check(!StandInRules.TryParseExact("rs~SwordIron~attach", out c) && !StandInRules.TryParseExact("Wood (1)", out c), "nothing else to try");
            Check(StandInRules.TryRead("Assets/World/Ruby.prefab#2", out c) && c.IsPath && c.Root == "Assets/World/Ruby.prefab" && c.Slot == 2, "a full path is one name");
            Check(StandInRules.TryRead("SwordIron/attach", out c) && c.Child == "attach", "code writes /");
            Check(StandInRules.NameFor(c) == "rs~SwordIron~attach" && Parsed(StandInRules.NameFor(c)).ToString() == "SwordIron/attach", "there and back");
        }

        private static void StandInFiles()
        {
            var paths = new[] { "Assets/a/SwordIron.png", "Assets/b/SwordIron.fbx", "Assets/c/SwordIron.prefab", "Assets/d/SwordIron.PNG", "Assets/e/SwordIron.obj" };
            Check(string.Join(",", StandInRules.Fitting("GameObject", paths).ToArray()) == "Assets/c/SwordIron.prefab,Assets/b/SwordIron.fbx,Assets/e/SwordIron.obj", "prefab before model file");
            Check(string.Join(",", StandInRules.Fitting("Sprite", paths).ToArray()) == "Assets/a/SwordIron.png,Assets/d/SwordIron.PNG", "icons, upper case too, in the game's order");
            Check(StandInRules.Fitting("Material", paths).Count == 0, "nothing fits");
            Check(StandInRules.Fitting("SomethingElse", paths).Count == 5, "an unknown kind is not filtered");
        }

        private static void StandInMessages()
        {
            var a = Parsed("rs~SwordCheet");
            string line = StandInRules.Missing("Axe/blade, MeshFilter", "Mesh", a, "SwordCheat", true);
            Check(line == "Axe/blade, MeshFilter: the game has no Mesh 'SwordCheet' that can be loaded (closest name: 'SwordCheat').", line);
            Check(StandInRules.Missing(null, "Mesh", a, null, false).EndsWith("GameAssets.IncludeAll() in the mod's Awake.", System.StringComparison.Ordinal), "the way out is named");
            Check(StandInRules.Summary("MyMod", 4, 1, 0) == "Game assets for MyMod: 4 filled in, 1 missing.", "summary");
            Check(StandInRules.Summary("MyMod", 4, 0, 2).EndsWith("2 not needed on a dedicated server.", System.StringComparison.Ordinal), "server summary");
            Check(StandInRules.OnlyForPlayers("Material") && !StandInRules.OnlyForPlayers("Mesh"), "a server still needs meshes for collisions");
            Check(ModelRules.Material("Box", "rs~Wood_mat", "Hidden/InternalErrorShader", false) == null, "the model checker leaves stand-ins alone");

            int built = 0;
            var index = new LookupIndex<string>(() => { built++; return new[] { new KeyValuePair<string, string>("a", "1") }; });
            Check(new List<string>(index.Names).Count == 0 && built == 0, "names do not list by themselves");
            string v;
            index.TryGet("b", out v);
            Check(new List<string>(index.Names)[0] == "a", "names of the last listing");
        }
    }
}
