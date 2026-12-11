using System.Collections.Generic;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    internal static partial class Program
    {
        private static List<string> Texts(List<KeyValuePair<MessageSlot, string>> due)
        {
            var t = new List<string>();
            foreach (var d in due) t.Add(d.Value);
            return t;
        }

        private static void MessagesWaitForLoadingScreen()
        {
            var p = new MessagePacer<string>();
            p.Add(MessageSlot.Center, "greeting");
            p.Add(MessageSlot.TopLeft, "joins");
            // The old code showed both at once, under the loading screen, where they faded unseen.
            Check(p.Due(10f, false).Count == 0 && p.WaitingCount == 2, "nothing is shown while the screen is covered");
            Check(p.Due(12f, false).Count == 0, "still covered: still waiting");
            var due = Texts(p.Due(13f, true));
            Check(due.Count == 2 && due[0] == "greeting" && due[1] == "joins", "screen clear: both shown, in order");
            Check(p.WaitingCount == 0, "nothing left waiting");
        }

        private static void CenterMessagesDoNotReplaceEachOther()
        {
            var p = new MessagePacer<string>();
            p.Add(MessageSlot.Center, "first");
            p.Add(MessageSlot.Center, "second");
            p.Add(MessageSlot.TopLeft, "after second");
            // The old code set the one center text twice in the same frame: only "second" could ever be seen.
            var now = Texts(p.Due(100f, true));
            Check(now.Count == 1 && now[0] == "first", "one center message at a time");
            Check(p.Due(100f + MessagePacer<string>.CenterSeconds - 0.1f, true).Count == 0, "the next waits for the game's 4 s fade");
            var next = Texts(p.Due(100f + MessagePacer<string>.CenterSeconds, true));
            Check(next.Count == 2 && next[0] == "second" && next[1] == "after second", "then the next center, and the top-left sent after it");
        }

        private static void TopLeftMessagesGoAtOnce()
        {
            var p = new MessagePacer<string>();
            p.Add(MessageSlot.TopLeft, "a");
            p.Add(MessageSlot.TopLeft, "b");
            Check(Texts(p.Due(0f, true)).Count == 2, "top-left messages are queued by the game itself, so all go at once");
            p.Add(MessageSlot.Center, "c");
            Check(Texts(p.Due(1f, true)).Count == 1, "a center message on a clear screen shows at once");
        }

        private static void MessageLimitAndSessionEnd()
        {
            var p = new MessagePacer<string>();
            bool allKept = true;
            for (int i = 0; i <= MessagePacer<string>.MaxWaiting; i++) allKept &= p.Add(MessageSlot.TopLeft, "m" + i);
            Check(!allKept && p.WaitingCount == MessagePacer<string>.MaxWaiting, "over the limit the oldest is dropped");
            Check(Texts(p.Due(0f, true))[0] == "m1", "m0 was the one dropped");
            p.Add(MessageSlot.Center, "x");
            p.Due(5f, true);
            p.Add(MessageSlot.Center, "y");
            p.Clear();
            Check(p.WaitingCount == 0, "session end drops waiting messages");
            p.Add(MessageSlot.Center, "z");
            Check(Texts(p.Due(5.5f, true)).Count == 1, "after a session end the next center message is not held by the old one");
        }
    }
}
