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

        private static string Show(TranslationFile f)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var w in f.Words) sb.Append(w.Language).Append('/').Append(w.Key).Append('=').Append(w.Text.Replace("\n", "~")).Append(';');
            foreach (var p in f.Problems) sb.Append('!').Append(p.Substring(0, p.IndexOf(':'))).Append(';');
            return sb.ToString();
        }

        private static void TranslationSheets()
        {
            string s = Show(TranslationFormats.ReadSheet("\uFEFFkey,English,\"German\"\r\n// note,x,y\r\n$a,\"Mead, \"\"sweet\"\"\",Met\r\n\r\nb,\"two\r\nlines\",\r\nc,1,2,3\r\nd,5\" long,x", ','));
            Check(s == "English/a=Mead, \"sweet\";German/a=Met;English/b=two~lines;English/d=5\" long;German/d=x;!line 7;", "csv: " + s);
            s = Show(TranslationFormats.ReadSheet("key;English;French\na;Axe, big;Hache\n", ','));
            Check(s == "English/a=Axe, big;French/a=Hache;", "semicolons: " + s);
            s = Show(TranslationFormats.ReadSheet("key\tEnglish\na\tx, y; z\n", '\t'));
            Check(s == "English/a=x, y; z;", "tsv: " + s);
            s = Show(TranslationFormats.ReadSheet("key,English\na,fine\nb,\"never closed\nc,lost\n", ','));
            Check(s == "English/a=fine;!line 3;", "open quote: " + s);
            s = Show(TranslationFormats.ReadSheet("only\na\n", ','));
            Check(s == "!line 1;", "no language column: " + s);
            s = Show(TranslationFormats.ReadSheet("key,English\n,text\n", ','));
            Check(s == "!line 2;", "no key: " + s);
            Check(Show(TranslationFormats.ReadSheet("", ',')) == "" && Show(TranslationFormats.ReadSheet(null, ',')) == "", "empty");
            Check(string.Join("|", TranslationFormats.Header(" ,\"English\",Swedish\r\nx,y,z").ToArray()) == "|English|Swedish", "game header");
        }

        private static void TranslationYaml()
        {
            string s = Show(TranslationFormats.ReadYaml("# words\r\n---\r\n$a: Mead of: kings # old\r\n\"b\": \"x # \\\"y\\\"\\n\\u00e6\"\r\n'c': 'it''s'\r\nempty:\r\n"));
            Check(s == "/a=Mead of: kings;/b=x # \"y\"~\u00e6;/c=it's;/empty=;", "flat: " + s);
            s = Show(TranslationFormats.ReadYaml("a: |\n  one\n\n    two\nb: >-\n  one\n  two\nc: z"));
            Check(s == "/a=one~~  two;/b=one two;/c=z;", "blocks: " + s);
            s = Show(TranslationFormats.ReadYaml("a: ok\nEnglish:\n  x: 1\n  y: 2\nlist:\n- one\n- two\nno colon\nb: [x]\nc: \"open\nd: \"x\" y\ne: \"\\q\"\nf: ok"));
            Check(s == "/a=ok;/list=;/f=ok;!line 2;!line 6;!line 7;!line 8;!line 9;!line 10;!line 11;!line 12;", "refused: " + s);
            Check(Show(TranslationFormats.ReadYaml(null)) == "" && Show(TranslationFormats.ReadYaml("   \n\t\n")) == "", "empty");
        }

        private static void TranslationOwners()
        {
            var t = new TranslationTable();
            string text, owner;
            Check(t.Set("A", "English", "k", "a") == null && t.Set("A", "English", "k", "a2") == null, "a mod may change its own word");
            Check(t.Set("B", "english", "k", "a2") == null, "the same text is no conflict");
            Check(t.Set("B", "English", "k", "b") == "A", "another text names the other mod");
            Check(t.TryGet("ENGLISH", "k", out text, out owner) && text == "b" && owner == "B", "the last one wins");
            Check(t.Set(TranslationTable.Players, "English", "k", "mine") == null && t.Set("C", "English", "k", "c") == "B", "corrections are no conflict, later mods still are");
            Check(t.TryGet("English", "k", out text, out owner) && text == "mine" && owner == TranslationTable.Players, "a correction stays on top");
            t.Set("A", "German", "g", "x");
            Check(string.Join(",", t.RemoveOwner(TranslationTable.Players).ToArray()) == "k" && t.TryGet("English", "k", out text, out owner) && text == "c", "without the correction");
            Check(t.RemoveOwner("B").Count == 1 && t.TryGet("English", "k", out text, out owner) && text == "c", "a covered word goes unseen");
            Check(t.RemoveOwner("C").Count == 1 && t.TryGet("English", "k", out text, out owner) && text == "a2" && owner == "A", "the first text is back");
            Check(t.CountByOwner()["A"] == 2 && t.RemoveOwner("A").Count == 2 && t.Languages.Count == 0 && !t.TryGet("English", "k", out text, out owner), "nothing left");
            Check(t.RemoveOwner("nobody").Count == 0 && !t.TryGet(null, null, out text, out owner), "unknown");
        }

        private static void TranslationLanguageRules()
        {
            var known = new[] { "English", "German", "Portuguese_Brazilian", "Danish", "Finnish" };
            Check(LanguageRules.Nearest("Germna", known) == "German" && LanguageRules.Nearest("danis", known) == "Danish", "typos");
            Check(LanguageRules.Nearest("Esperanto", known) == null && LanguageRules.Nearest("", known) == null && LanguageRules.Nearest(null, known) == null, "a new language is no typo");
            Check(LanguageRules.IsValidName("Norsk_2") && !LanguageRules.IsValidName("Old Norse") && !LanguageRules.IsValidName("") && !LanguageRules.IsValidName("a-b"), "names");
            Check(TranslationFormats.Of("x/German.YML") == TranslationFormats.Format.Yaml && TranslationFormats.Of("a.yml~") == TranslationFormats.Format.None
                && TranslationFormats.Of("a.csvx") == TranslationFormats.Format.None && TranslationFormats.Of(null) == TranslationFormats.Format.None, "exact extensions");
        }

        private static void TranslationResourceNames()
        {
            Check(TranslationNames.LanguageFromResource("MyMod.Translations.Danish.yaml") == "Danish" && TranslationNames.LanguageFromResource("MyMod.Translations.words.csv") == null, "yaml has a language, a sheet does not need one");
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
