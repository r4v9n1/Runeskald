using System.Collections.Generic;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    internal static partial class Program
    {
        private static void LookupMissDoesNotRelist()
        {
            var items = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("Wood", "wood") };
            var index = new LookupIndex<string>(() => items);
            string v;
            Check(index.TryGet("Wood", out v) && v == "wood" && index.Builds == 1, "first lookup lists once and finds");
            for (int i = 0; i < 600; i++) index.TryGet("Missing", out v); // ten seconds of asking every frame at 60 fps
            Check(v == null && index.Builds == 1, "600 misses in a row list nothing again (was 600 full listings)");
            items.Add(new KeyValuePair<string, string>("Missing", "loaded later"));
            Check(!index.TryGet("Missing", out v), "a new asset is not seen before anything says assets changed");
            index.Invalidate();
            Check(index.TryGet("Missing", out v) && v == "loaded later" && index.Builds == 2, "after Invalidate one listing finds it");
            Check(index.TryGet("Wood", out v) && index.Builds == 2, "hits never list");
        }

        private static void LookupDestroyedEntryRelistsOnce()
        {
            var alive = new HashSet<string> { "a1" };
            var items = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("A", "a1") };
            var index = new LookupIndex<string>(() => items, x => alive.Contains(x));
            string v;
            index.TryGet("A", out v);
            alive.Clear(); alive.Add("a2");
            items[0] = new KeyValuePair<string, string>("A", "a2");
            index.Invalidate();
            Check(index.TryGet("A", out v) && v == "a2" && index.Builds == 2, "a destroyed entry is replaced after Invalidate");
        }

        private static void TranslationResourceNames()
        {
            Check(TranslationNames.LanguageFromResource("MyMod.Translations.English.json") == "English", "plain language file");
            Check(TranslationNames.LanguageFromResource("MyMod.Assets.Translations.German.words.json") == "German", "language with more parts");
            Check(TranslationNames.LanguageFromResource("MyMod.Translations.json") == null, "X.Translations.json has no language (threw before)");
            Check(TranslationNames.LanguageFromResource("MyMod.translations.Swedish.JSON") == "Swedish", "case ignored");
            Check(TranslationNames.LanguageFromResource("MyMod.Translations.English.txt") == null, "not json");
            Check(TranslationNames.LanguageFromResource("MyMod.Translations..json") == null, "empty language");
            Check(TranslationNames.LanguageFromResource(null) == null, "null name");
        }
    }
}
