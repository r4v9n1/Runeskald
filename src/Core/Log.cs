using System;
using System.Collections.Generic;
using BepInEx.Logging;
using Runeskald.Pure;

namespace Runeskald.Core
{
    /// <summary>Library logger. Repeated warnings with the same key are written once, so a bad peer cannot flood the log.</summary>
    internal static class Log
    {
        private static ManualLogSource _source;
        private static readonly HashSet<string> Once = new HashSet<string>();

        internal static void Init(ManualLogSource source) { _source = source; }

        internal static void Info(string message) { if (_source != null) _source.LogInfo(message); }
        internal static void Debug(string message) { if (_source != null) _source.LogDebug(message); }
        internal static void Warn(string message) { Remember("Warning", message); if (_source != null) _source.LogWarning(message); }
        internal static void Error(string message) { Remember("Error", message); if (_source != null) _source.LogError(message); }

        /// <summary>The last 50 Runeskald warnings and errors, with UTC time, oldest first (for the support report).</summary>
        internal static List<string> Recent { get { return RecentRing.ToList(); } }

        private static readonly RecentLines RecentRing = new RecentLines(50);

        private static void Remember(string level, string message)
        {
            string text = message ?? "";
            // One entry stays one line and short: an exception's stack trace is cut to its first line.
            int nl = text.IndexOf('\n');
            if (nl >= 0) text = text.Substring(0, nl).TrimEnd('\r');
            if (text.Length > 500) text = text.Substring(0, 500) + "...";
            RecentRing.Add(DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + " " + level + ": " + text);
        }

        internal static void WarnOnce(string key, string message)
        {
            if (Once.Count > 4096) Once.Clear();
            if (Once.Add(key)) Warn(message);
        }
    }

    /// <summary>Runs every subscriber of an event on its own, so one failing mod never stops the others.</summary>
    public static class SafeEvents
    {
        public static void Invoke(Action handlers, string eventName)
        {
            if (handlers == null) return;
            foreach (Delegate d in handlers.GetInvocationList())
            {
                try { ((Action)d)(); }
                catch (Exception e) { Report(d, eventName, e); }
            }
        }

        public static void Invoke<T>(Action<T> handlers, T arg, string eventName)
        {
            if (handlers == null) return;
            foreach (Delegate d in handlers.GetInvocationList())
            {
                try { ((Action<T>)d)(arg); }
                catch (Exception e) { Report(d, eventName, e); }
            }
        }

        internal static void Report(Delegate d, string eventName, Exception e)
        {
            string owner = d.Method != null && d.Method.DeclaringType != null ? d.Method.DeclaringType.Assembly.GetName().Name : "unknown";
            Log.Error("A handler of " + eventName + " from " + owner + " failed: " + e);
        }
    }
}
