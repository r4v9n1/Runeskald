using System.Collections.Generic;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    internal static partial class Program
    {
        private static void ItemKeyRulesWork()
        {
            Check(ItemKeyRules.CheckModId("my.guid") == null, "good mod id");
            Check(ItemKeyRules.CheckModId("") != null && ItemKeyRules.CheckModId("a/b") != null, "bad mod ids refused");

            var data = new Dictionary<string, string>();
            Check(ItemKeyRules.CheckWrite("a", "enchant", "3", data) == null, "small write allowed");
            Check(ItemKeyRules.CheckWrite("a", "", "3", data) == "the key is empty", "empty key refused");
            Check(ItemKeyRules.CheckWrite("a", new string('k', 64), "1", data) == null, "64-byte key allowed");
            string longKey = ItemKeyRules.CheckWrite("a", new string('k', 65), "1", data);
            Check(longKey != null && longKey.Contains("65 bytes, more than 64"), "65-byte key refused: " + longKey);
            Check(ItemKeyRules.CheckWrite("a", "ææ", "1", data) == null && ItemKeyRules.CheckWrite("a", new string('æ', 33), "1", data).Contains("66 bytes"), "key limit counts UTF-8 bytes");
            Check(ItemKeyRules.CheckWrite("a", "v", new string('x', 1024), data) == null, "1 KiB value allowed");
            Check(ItemKeyRules.CheckWrite("a", "v", new string('x', 1025), data).Contains("1025 bytes, more than 1024"), "1025-byte value refused");
            Check(ItemKeyRules.CheckWrite("a", "v", null, data) == null, "removal always allowed");

            // Per mod per item: 2 KiB over this mod's own keys and values only.
            data["a/one"] = new string('x', 1000);   // 3 + 1000 = 1003 bytes
            data["b/big"] = new string('y', 1024);   // another mod: not counted for a
            data["a"] = "no slash: not a's";
            Check(ItemKeyRules.ModBytes("a", data, null) == 1003, "mod bytes count only a/ keys: " + ItemKeyRules.ModBytes("a", data, null));
            Check(ItemKeyRules.CheckWrite("a", "two", new string('x', 1000), data) == null, "1003 + 1003 = 2006 allowed");
            data["a/three"] = new string('x', 40);    // 5 + 40 = 45 bytes: a now keeps 1048
            string over = ItemKeyRules.CheckWrite("a", "two", new string('x', 1000), data);
            Check(over != null && over.Contains("would be 2051 bytes, more than 2048"), "over 2 KiB refused: " + over);
            Check(ItemKeyRules.CheckWrite("a", "one", new string('x', 1024), data) == null, "replacing a key does not count the old value");
            Check(ItemKeyRules.CheckWrite("b", "small", "1", data) == null, "other mod has its own budget");

            var keys = ItemKeyRules.Keys("a", data);
            Check(keys.Count == 2 && keys.Contains("one") && keys.Contains("three"), "keys of a only");
            Check(ItemKeyRules.Keys("a", null).Count == 0 && ItemKeyRules.ModBytes("a", null, null) == 0, "null dictionary");

            string warn = ItemKeyRules.StackWarning("my.guid", "$item_wood", 50);
            Check(warn.StartsWith("ItemValues: my.guid wrote a value on '$item_wood', which stacks up to 50;", System.StringComparison.Ordinal) && warn.Contains("values of a merged stack are lost"), "stack warning: " + warn);
        }
    }
}
