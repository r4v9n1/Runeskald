using System;
using System.Collections.Generic;
using System.Globalization;

namespace RuneskaldPreloader.Shared
{
    /// <summary>One mod's start-up time: from BepInEx's "Loading [..]" line to the next one (its file load and Awake).</summary>
    internal sealed class ModLoadTime
    {
        public string Name;     // "Name version", as BepInEx prints it
        public string Guid;     // null when the line has no "(guid)"
        public double Ms;
    }

    /// <summary>
    /// Turns BepInEx's timed load lines into each mod's start-up time. BepInEx loads mods one by one on one thread
    /// (Chainloader.Start: "Loading [mod]", the file load, the mod's Awake, then the next mod; "Chainloader startup complete"
    /// after the last), so the gap between two lines is one mod's load.
    /// </summary>
    internal static class LoadTimes
    {
        public const string LoadingPrefix = "Loading [";
        public const string CompletePrefix = "Chainloader startup complete";

        public static bool IsMarker(string message)
        {
            return message != null && (message.StartsWith(LoadingPrefix, StringComparison.Ordinal) || message.StartsWith(CompletePrefix, StringComparison.Ordinal));
        }

        /// <summary>"Loading [Name 1.2.3] (guid)" gives Name 1.2.3 and guid; the guid is optional.</summary>
        public static bool TryParseLoading(string message, out string name, out string guid)
        {
            name = null; guid = null;
            if (message == null || !message.StartsWith(LoadingPrefix, StringComparison.Ordinal)) return false;
            int close = message.LastIndexOf("] (", StringComparison.Ordinal);
            if (close > 0 && message.EndsWith(")", StringComparison.Ordinal))
            {
                guid = message.Substring(close + 3, message.Length - close - 4).Trim();
                if (guid.Length == 0) guid = null;
            }
            else
            {
                close = message.LastIndexOf(']');
                if (close < 0) return false;
            }
            name = message.Substring(LoadingPrefix.Length, close - LoadingPrefix.Length).Trim();
            return name.Length > 0;
        }

        /// <summary>
        /// Timed lines (Stopwatch ticks, message) in the order they came, to load times in load order. A mod is timed only when a
        /// later line ends it; the last one before startup complete ends there. Lines after startup complete are ignored.
        /// </summary>
        public static List<ModLoadTime> Compute(IList<KeyValuePair<long, string>> lines, long ticksPerSecond)
        {
            var result = new List<ModLoadTime>();
            if (lines == null || ticksPerSecond <= 0) return result;
            ModLoadTime open = null;
            long openAt = 0;
            foreach (var line in lines)
            {
                if (open != null)
                {
                    open.Ms = (line.Key - openAt) * 1000.0 / ticksPerSecond;
                    if (open.Ms < 0) open.Ms = 0;
                    result.Add(open);
                    open = null;
                }
                if (line.Value != null && line.Value.StartsWith(CompletePrefix, StringComparison.Ordinal)) break;
                string name, guid;
                if (TryParseLoading(line.Value, out name, out guid))
                {
                    open = new ModLoadTime { Name = name, Guid = guid };
                    openAt = line.Key;
                }
            }
            return result;
        }

        public static string Seconds(double ms)
        {
            return ms >= 1000 ? (ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " s" : ((int)Math.Round(ms)).ToString(CultureInfo.InvariantCulture) + " ms";
        }

        /// <summary>The text added to the "Mods loaded" line: total and slowest mod, or null when nothing was timed.</summary>
        public static string Summary(IList<ModLoadTime> times)
        {
            if (times == null || times.Count == 0) return null;
            double total = 0; ModLoadTime slowest = null;
            foreach (var t in times)
            {
                total += t.Ms;
                if (slowest == null || t.Ms > slowest.Ms) slowest = t;
            }
            return "mods started in " + Seconds(total) + ", slowest " + slowest.Name + " " + Seconds(slowest.Ms);
        }

        /// <summary>activity.txt lines, in BepInEx's load order.</summary>
        public static List<string> Lines(IList<ModLoadTime> times)
        {
            var lines = new List<string>();
            if (times == null) return lines;
            for (int i = 0; i < times.Count; i++)
                lines.Add((i + 1).ToString(CultureInfo.InvariantCulture) + ". " + times[i].Name + ": " + Seconds(times[i].Ms));
            return lines;
        }
    }
}
