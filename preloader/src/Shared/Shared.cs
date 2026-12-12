using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

// The file and product version of every part, so a package can check it ships the version it says (Runeskald's).
[assembly: System.Reflection.AssemblyFileVersion(RuneskaldPreloader.Shared.Names.Version + ".0")]
[assembly: System.Reflection.AssemblyInformationalVersion(RuneskaldPreloader.Shared.Names.Version)]

namespace RuneskaldPreloader.Shared
{
    /// <summary>Names, paths and the hand-over slots between the patcher and the guard plugin.</summary>
    internal static class Names
    {
        public const string Version = "1.2.3";
        public const string Guid = "r4v9n1.runeskaldpreloader";
        public const string DisplayName = "Runeskald Preloader";
        public const string LogFile = "runeskald.log";
        public const string DataFolder = "RuneskaldPreloader";
        public const string ActivityFile = "activity.txt";
        public const string SeenContentFile = "seen-content.txt";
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
}
