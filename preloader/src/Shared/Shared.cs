using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

// The file and product version of every part, so a package can check it ships the version it says (Runeskald's).
[assembly: System.Reflection.AssemblyFileVersion(RuneskaldPreloader.Shared.Names.Version + ".0")]
[assembly: System.Reflection.AssemblyInformationalVersion(RuneskaldPreloader.Shared.Names.Version)]

namespace RuneskaldPreloader.Shared
{
    /// <summary>Names, paths and the hand-over slots between the patcher, the guard plugin and the window.</summary>
    internal static class Names
    {
        public const string Version = "1.2.2";
        public const string Guid = "r4v9n1.runeskaldpreloader";
        public const string DisplayName = "Runeskald Preloader";
        public const string LogFile = "runeskald.log";
        public const string DataFolder = "RuneskaldPreloader";
        public const string ScanResultFile = "scan-result.txt";
        public const string ActivityFile = "activity.txt";
        public const string SeenContentFile = "seen-content.txt";
        public const string ConsoleExe = "RuneskaldConsole.exe";
        /// <summary>A window whose game closed writes its pid here; the next game hands itself to that window.</summary>
        public const string WindowFile = "window.txt";
        public const string HandoffFile = "window-handoff.txt";
        public const string CfgFile = Guid + ".cfg";

        // AppDomain data slots: the patcher fills them before any mod loads; the guard plugin reads them.
        /// <summary>Dictionary&lt;string, string&gt;: full .cfg path (lower case) to its text before any mod loaded.</summary>
        public const string SlotCfgSnapshot = "RuneskaldPreloader.CfgSnapshot";
        /// <summary>ConcurrentQueue&lt;string[]&gt;: { level, source, message } of error and loader events.</summary>
        public const string SlotEvents = "RuneskaldPreloader.Events";
        /// <summary>int[1]: events not queued because the queue was full.</summary>
        public const string SlotDropped = "RuneskaldPreloader.Dropped";

        public const int EventQueueCap = 5000;
    }

    /// <summary>Reads the preloader's own two settings straight from the .cfg text (the guard plugin binds them properly).</summary>
    internal static class OwnSettings
    {
        public static bool Get(CfgText cfg, string section, string key, bool fallback)
        {
            if (cfg == null) return fallback;
            CfgRawEntry e;
            if (!cfg.Last.TryGetValue(CfgText.KeyOf(section, key), out e)) return fallback;
            bool v;
            return bool.TryParse(e.Value, out v) ? v : fallback;
        }
    }
}
