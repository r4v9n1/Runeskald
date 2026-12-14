using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Runeskald.Core;
using Runeskald.Pure;
using Steamworks;

namespace Runeskald.Net
{
    /// <summary>
    /// Steam's question-and-answer text of a game server ("rules"). All use of the Steam library is in this class, so a game
    /// without it only loses this feature. Main thread only.
    /// </summary>
    internal static class SteamRules
    {
        private const int MaxAtOnce = 8;
        private const double TimeoutSeconds = 3;

        // Steam calls back into the response object: it must live until Steam is done with it or the query is cancelled.
        private sealed class Query
        {
            internal uint Ip;
            internal ushort Port;
            internal Action<Dictionary<string, string>> Done;
            internal readonly Dictionary<string, string> Got = new Dictionary<string, string>(StringComparer.Ordinal);
            internal ISteamMatchmakingRulesResponse Response;
            internal HServerQuery Handle;
            internal double Deadline;
            internal bool Ended, Answered;
        }

        private static readonly List<Query> Running = new List<Query>();
        private static readonly Queue<Query> Waiting = new Queue<Query>();

        /// <summary>Asks one server; <paramref name="done"/> runs on a later frame with the card's values, or null when it did not answer.</summary>
        internal static void Ask(uint ip, ushort queryPort, Action<Dictionary<string, string>> done)
        {
            Waiting.Enqueue(new Query { Ip = ip, Port = queryPort, Done = done });
        }

        internal static void Tick()
        {
            if (Running.Count == 0 && Waiting.Count == 0) return;
            for (int i = Running.Count - 1; i >= 0; i--)
            {
                var q = Running[i];
                if (!q.Ended)
                {
                    if (NetPeer.Now < q.Deadline) continue;
                    SteamMatchmakingServers.CancelServerQuery(q.Handle);
                }
                Running.RemoveAt(i);
                Finish(q);
            }
            while (Running.Count < MaxAtOnce && Waiting.Count > 0)
            {
                var q = Waiting.Dequeue();
                try { Start(q); Running.Add(q); }
                catch (Exception e)
                {
                    Log.WarnOnce("steam-rules", "Steam could not ask a server for its card: " + e.Message);
                    Finish(q);
                }
            }
        }

        private static void Start(Query q)
        {
            q.Response = new ISteamMatchmakingRulesResponse(
                (key, value) => { if (key != null && key.StartsWith(CardRules.Prefix, StringComparison.Ordinal) && q.Got.Count < CardRules.MaxValues) q.Got[key] = value; },
                () => q.Ended = true,
                () => { q.Answered = true; q.Ended = true; });
            q.Deadline = NetPeer.Now + TimeoutSeconds;
            q.Handle = SteamMatchmakingServers.ServerRules(q.Ip, q.Port, q.Response);
        }

        private static void Finish(Query q)
        {
            try { q.Done(q.Answered ? q.Got : null); }
            catch (Exception e) { Log.Error("A server card answer failed: " + e); }
        }

        /// <summary>Dedicated server: publishes the values and empties the ones left from a longer card. Other mods' values stay.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Publish(IList<string> values, int previousCount)
        {
            for (int i = 0; i < Math.Max(values.Count, previousCount); i++)
                SteamGameServer.SetKeyValue(CardRules.Key(i), i < values.Count ? values[i] : "");
        }
    }
}
