using System;
using System.Collections.Generic;
using System.Text;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    internal static partial class Program
    {
        private static ServerCard SampleCard(int mods)
        {
            var c = new ServerCard
            {
                Message = "Welcome to \u00DEing \u16B1", About = "No griefing.\nBe kind.", Color = "#aa3300", Emblem = "TrophyEikthyr", Day = 312,
                Bosses = new List<string> { "eikthyr", "gdking" }, Runeskald = SemVer.Parse("1.6.0"), Game = new JoinTerms { GameVersion = "1.0.32", NetworkVersion = 42 },
                Mods = new List<ModInfo>(),
            };
            c.Lines.Add(new CardLine("my.seasons/now", "Season: winter"));
            for (int i = 0; i < mods; i++)
                c.Mods.Add(new ModInfo("author" + i * 7919 % 1000 + ".mod" + i, "Some Mod " + i * 104729 % 10007, new SemVer(1, i % 9, i * 31 % 17), ModRequirement.EveryoneMustHave, VersionMatch.Minor) { PackageId = "Author" + i * 7919 % 1000 + "-SomeMod" + i });
            return c;
        }

        private static Dictionary<string, string> CardKeys(IList<string> values)
        {
            var d = new Dictionary<string, string>();
            for (int i = 0; i < values.Count; i++) d[CardRules.Key(i)] = values[i];
            return d;
        }

        private static void CardTexts()
        {
            Check(CardText.Clean("<size=900><color=red>Hi</color>", 160, false)== "Hi", "text tags go whole");
            Check(CardText.Clean("a < b > c, <<b>b>x, <b", 160, false) == "a b > c, b>x, b", "other brackets: " + CardText.Clean("a < b > c, <<b>b>x, <b", 160, false));
            Check(CardText.Clean("a\u202Eb\u200Bc\0d\te", 160, false) == "abc d e", "direction marks, invisible and control characters");
            Check(CardText.Clean("  a \n\n\n\n  b  ", 160, true) == "a\n\nb", "breaks and blanks: " + CardText.Clean("  a \n\n\n\n  b  ", 160, true).Replace("\n", "|"));
            Check(CardText.Clean("a\nb", 160, false) == "a b", "one line stays one line");
            Check(CardText.Clean(new string('x', 500), 160, false).Length == 160, "cut to length");
            Check(CardText.Clean("ab\uD83D\uDE00", 3, false) == "ab" && CardText.Clean("a\uD83Db", 9, false) == "ab", "a character of two parts is never split");
            Check(CardText.Clean("\u00DE\u00E6\u00F6 \u16B1", 160, false) == "\u00DE\u00E6\u00F6 \u16B1", "other alphabets stay");
            Check(CardText.Color("aa3300") == "#AA3300" && CardText.Color("#AA33") == "" && CardText.Color("red") == "", "colours");
            Check(CardText.Id("TrophyEikthyr") == "TrophyEikthyr" && CardText.Id("../x") == "" && CardText.Id(new string('a', 41)) == "", "ids");
        }

        private static void CardBytes()
        {
            byte[] b = ServerCardCodec.Write(SampleCard(3));
            ServerCard c;
            Check(ServerCardCodec.TryRead(b, out c), "reads back");
            Check(c.Message == "Welcome to \u00DEing \u16B1" && c.About == "No griefing.\nBe kind." && c.Color == "#AA3300" && c.Emblem == "TrophyEikthyr", "texts");
            Check(c.Day == 312 && c.Bosses.Count == 2 && c.Bosses[1] == "gdking" && c.Lines.Count == 1 && c.Lines[0].Key == "my.seasons/now" && c.Lines[0].Text == "Season: winter", "world and lines");
            Check(c.Mods.Count == 3 && c.Mods[2].PackageId == "Author838-SomeMod2" && c.Game.NetworkVersion == 42 && c.Runeskald.ToString() == "1.6.0" && !c.IsCut, "mods and versions: " + c.Mods[2].PackageId);
            var told = SampleCard(0); told.Mods = null; told.Bosses = null; told.Day = null;
            Check(ServerCardCodec.TryRead(ServerCardCodec.Write(told), out c) && c.Mods == null && c.Bosses == null && !c.Day.HasValue && c.Runeskald.ToString() == "1.6.0", "not told is not the same as none");
            var quiet = SampleCard(1); quiet.Mods[0].Requirement = ModRequirement.NotChecked;
            Check(ServerCardCodec.TryRead(ServerCardCodec.Write(quiet), out c) && c.Mods != null && c.Mods.Count == 0, "mods nobody checks are left out");
            var longer = new byte[b.Length + 7];
            Buffer.BlockCopy(b, 0, longer, 0, b.Length);
            longer[b.Length] = 200; longer[b.Length + 1] = 2;
            Check(ServerCardCodec.TryRead(longer, out c) && c.Mods.Count == 3, "a record of a later version is skipped");
            for (int n = 0; n < b.Length; n++)
            {
                var cut = new byte[n];
                Buffer.BlockCopy(b, 0, cut, 0, n);
                ServerCardCodec.TryRead(cut, out c); // must not throw
            }
            var rnd = new Random(5);
            for (int n = 0; n < 4000; n++)
            {
                var bad = (byte[])b.Clone();
                for (int k = 0; k < 3; k++) bad[rnd.Next(bad.Length)] = (byte)rnd.Next(256);
                if (ServerCardCodec.TryRead(bad, out c)) Check(c.Message.Length <= 160 && c.Message.IndexOf('<') < 0 && c.About.Length <= 600, "a damaged card keeps the limits");
            }
        }

        private static void CardValues()
        {
            ServerCard c;
            foreach (int mods in new[] { 0, 3, 12, 25, 40, 300 })
            {
                var card = SampleCard(mods);
                var values = CardRules.Pack(card);
                int total = 0;
                for (int i = 0; i < values.Count; i++) { total += CardRules.Key(i).Length + values[i].Length + 2; Check(values[i].Length <= CardRules.ValueChars, "value length"); }
                Check(values.Count > 0 && total <= 1100, mods + " mods: " + total + " bytes");
                Check(CardRules.TryUnpack(CardKeys(values), out c) && c.Message == card.Message, mods + " mods: readable");
                Check(c.Mods == null ? c.IsCut : c.Mods.Count == mods, mods + " mods: the whole list or none");
                Console.WriteLine("    card with " + mods + " mods: " + total + " bytes, mods " + (c.Mods == null ? "left out" : "told") + (c.IsCut ? ", cut" : ""));
            }
            var rnd = new Random(3);
            var sb = new StringBuilder();
            for (int i = 0; i < 2000; i++) sb.Append((char)(0x4E00 + rnd.Next(20000)));
            var worst = SampleCard(300); worst.Message = sb.ToString(); worst.About = sb.ToString();
            for (int i = 0; i < 40; i++) worst.Lines.Add(new CardLine("m/" + i, sb.ToString(i * 40, 100)));
            Check(CardRules.TryUnpack(CardKeys(CardRules.Pack(worst)), out c) && c.Message.Length == 160 && c.IsCut && c.Mods == null, "the largest texts still give a card");
            var good = CardKeys(CardRules.Pack(SampleCard(12)));
            var bad = new Dictionary<string, string>(good); bad.Remove(CardRules.Key(1));
            Check(!CardRules.TryUnpack(bad, out c), "a missing value");
            bad = new Dictionary<string, string>(good); bad[CardRules.Key(1)] = CardKeys(CardRules.Pack(SampleCard(13)))[CardRules.Key(1)];
            Check(!CardRules.TryUnpack(bad, out c), "a value of another card");
            bad = new Dictionary<string, string>(good); bad[CardRules.Key(9)] = ""; bad[CardRules.Key(15)] = "old"; bad["other"] = "x";
            Check(CardRules.TryUnpack(bad, out c), "emptied, left over and foreign values do not matter");
            foreach (string s in new[] { "", "1", "1.1.0.5.", "2.1.00000000.5.AAAA", "1.99.00000000.5.AAAA", "1.1.zzzzzzzz.5.AAAA", "1.1.00000000.99999999.AAAA", "1.1.00000000.-5.AAAA", "1.1.00000000.5.!!!!" })
                Check(!CardRules.TryUnpack(new Dictionary<string, string> { { CardRules.Key(0), s } }, out c), "refused: " + s);
            Check(!CardRules.TryUnpack(null, out c), "no values");
        }

        private static void CardVerdicts()
        {
            var card = SampleCard(2);
            var game = new JoinTerms { GameVersion = "1.0.32", NetworkVersion = 42 };
            SemVer me = SemVer.Parse("1.6.0");
            List<CompatibilityProblem> p;
            var mine = SampleCard(2).Mods;
            Check(CardJudge.Judge(card, game, me, HelloCodec.CurrentProtocol, mine, out p) == CardVerdict.Fits && p.Count == 0, "same mods fit");
            Check(CardJudge.Judge(card, game, me, HelloCodec.CurrentProtocol, new List<ModInfo> { mine[0] }, out p) == CardVerdict.Problems && p.Count == 1 && p[0].Action == ProblemAction.Install && p[0].PackageId == mine[1].PackageId, "a missing mod is named with its package");
            Check(CardJudge.Judge(card, new JoinTerms { GameVersion = "1.0.31", NetworkVersion = 41 }, me, HelloCodec.CurrentProtocol, mine, out p) == CardVerdict.Problems && p[0].Action == ProblemAction.GameVersion, "another game version");
            Check(CardJudge.Judge(card, game, me, HelloCodec.CurrentProtocol + 1, mine, out p) == CardVerdict.Problems && p.Count == 1, "another handshake: only that is told");
            card.Mods = null;
            Check(CardJudge.Judge(card, game, me, HelloCodec.CurrentProtocol, mine, out p) == CardVerdict.Unknown && p.Count == 0, "no mod list: unknown, never fits");
            Check(CardJudge.Judge(null, game, me, HelloCodec.CurrentProtocol, mine, out p) == CardVerdict.Unknown, "no card");
        }

        private static void CardMemoryFile()
        {
            var m = new CardMemory();
            var t = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < CardMemory.Max + 5; i++) m.Put("Dedicated:10.0.0." + i + ":2456", t.AddMinutes(i), ServerCardCodec.Write(SampleCard(1)));
            m.Put("Dedicated:10.0.0.50:2456", t.AddDays(1), ServerCardCodec.Write(SampleCard(2)));
            Check(m.Entries.Count == CardMemory.Max && m.Entries[0].Server == "Dedicated:10.0.0.50:2456" && m.Find("Dedicated:10.0.0.0:2456") == null, "newest first, the oldest go");
            var r = CardMemory.Read(m.Write());
            ServerCard c;
            Check(r.Entries.Count == m.Entries.Count && r.Entries[0].SavedUtc == t.AddDays(1) && ServerCardCodec.TryRead(r.Entries[0].Data, out c) && c.Mods.Count == 2, "file round trip");
            Check(CardMemory.Read("rubbish\n\t\t\t\n2026-12-14T12:00:00Z\tx\t!!\t5\n2026-12-14T12:00:00Z\tx\tAAAA\t999999999\n").Entries.Count == 0 && CardMemory.Read(null).Entries.Count == 0, "broken lines are left out");
            Check(r.Remove("Dedicated:10.0.0.50:2456") && r.Find("Dedicated:10.0.0.50:2456") == null, "forget");
        }
    }
}
