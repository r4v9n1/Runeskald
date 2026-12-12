using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using BepInEx;
using BepInEx.Logging;
using Mono.Cecil;
using RuneskaldPreloader.Shared;

namespace RuneskaldPreloader.Patcher
{
    /// <summary>
    /// BepInEx 5 preloader patcher. It patches nothing (empty TargetDLLs); it only runs early, before any mod loads, to:
    /// start a fresh runeskald.log, read every .cfg as the user left it and catch BepInEx's mod-load messages.
    /// It starts no other program and never references the game or Unity.
    /// </summary>
    public static class PreloaderPatcher
    {
        private static readonly ManualLogSource Log = Logger.CreateLogSource(Names.DisplayName);

        public static IEnumerable<string> TargetDLLs { get { return new string[0]; } }

        public static void Patch(AssemblyDefinition assembly) { }

        public static void Initialize()
        {
            // Runeskald ships this preloader inside its own package; an older separate copy may still sit next to it.
            // The first copy BepInEx runs does the work; any other copy does nothing (no second log or error tap).
            if (AppDomain.CurrentDomain.GetData(Names.SlotEvents) != null)
            {
                Log.LogInfo("Another copy of " + Names.DisplayName + " already runs; this copy (" + Names.Version + ") does nothing. Remove the older copy from BepInEx/patchers and BepInEx/plugins.");
                return;
            }
            var watch = Stopwatch.StartNew();
            string logPath = System.IO.Path.Combine(Paths.BepInExRootPath, Names.LogFile);
            RsLogWriter.Rotate(logPath);
            using (var writer = new RsLogWriter(logPath))
            {
                writer.Write(RsTags.Session, "Game started - " + Names.DisplayName + " " + Names.Version + ", BepInEx " + typeof(Paths).Assembly.GetName().Version);
                try { SnapshotConfigs(writer); }
                catch (Exception e) { Log.LogWarning("Config snapshot failed: " + e.Message); }

                try { InstallLogTap(); }
                catch (Exception e) { Log.LogWarning("Error watch not started: " + e.Message); }

                writer.Write(RsTags.Stage, "Loading mods");
            }
            Log.LogInfo("Preloader ready in " + watch.ElapsedMilliseconds + " ms");
        }

        public static void Finish() { }

        /// <summary>
        /// Reads every BepInEx/config/*.cfg once, before any mod binds it (binding rewrites the file and hides what the user wrote).
        /// A file BepInEx cannot read at all is reported now: its mod will fail to load.
        /// </summary>
        private static Dictionary<string, string> SnapshotConfigs(RsLogWriter writer)
        {
            var snapshot = new Dictionary<string, string>(StringComparer.Ordinal);
            AppDomain.CurrentDomain.SetData(Names.SlotCfgSnapshot, snapshot);
            if (!Directory.Exists(Paths.ConfigPath)) return snapshot;
            int count = 0;
            foreach (string path in Directory.GetFiles(Paths.ConfigPath, "*.cfg", SearchOption.TopDirectoryOnly))
            {
                if (++count > 300) { Log.LogInfo("More than 300 .cfg files; the rest are not checked"); break; }
                string name = System.IO.Path.GetFileName(path);
                string text;
                try
                {
                    var info = new FileInfo(path);
                    if (info.Length > 1024 * 1024)
                    {
                        writer.WriteOnce("cfg-huge:" + name, RsTags.Cfg, name + " is " + (info.Length / (1024 * 1024)) + " MB - a settings file this large is unusual and slows loading");
                        continue;
                    }
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(stream, true))
                        text = reader.ReadToEnd();
                }
                catch (Exception e)
                {
                    writer.WriteOnce("cfg-io:" + name, RsTags.Cfg, name + " cannot be opened (" + e.GetType().Name + ") - the mod that owns it may not get its settings");
                    continue;
                }
                snapshot[path.ToLowerInvariant()] = text;
                if (text.IndexOf('\0') >= 0)
                {
                    writer.WriteOnce("cfg-bin:" + name, RsTags.Cfg, name + " is not a text file (it holds zero bytes) - it may be damaged");
                    continue;
                }
                CfgText parsed = CfgText.Parse(text);
                foreach (CfgProblem p in parsed.Problems)
                {
                    if (p.Kind != CfgProblemKind.Unreadable) continue;
                    writer.WriteOnce("cfg-fatal:" + name, RsTags.Cfg, name + " line " + p.Line + ": " + p.Detail + " - BepInEx cannot read this file, so its mod will not load. Fix the line or delete the file.");
                }
            }
            return snapshot;
        }

        private static void InstallLogTap()
        {
            var queue = new ConcurrentQueue<string[]>();
            var dropped = new int[1];
            AppDomain.CurrentDomain.SetData(Names.SlotEvents, queue);
            AppDomain.CurrentDomain.SetData(Names.SlotDropped, dropped);
            Logger.Listeners.Add(new LogTap(queue, dropped));
        }

    }

    /// <summary>
    /// Keeps errors, fatal lines and the chainloader's own load warnings for the guard plugin.
    /// Costs one level check per log line; the queue is capped, so a mod that spams errors cannot grow it without end.
    /// </summary>
    internal sealed class LogTap : ILogListener
    {
        private readonly ConcurrentQueue<string[]> _queue;
        private readonly int[] _dropped;

        public LogTap(ConcurrentQueue<string[]> queue, int[] dropped)
        {
            _queue = queue;
            _dropped = dropped;
        }

        public void LogEvent(object sender, LogEventArgs eventArgs)
        {
            try
            {
                LogLevel level = eventArgs.Level;
                bool error = (level & (LogLevel.Error | LogLevel.Fatal)) != 0;
                string source = eventArgs.Source != null ? eventArgs.Source.SourceName : null;
                if (!error)
                {
                    if (source == "Unity Log") { KeepGameLine(eventArgs.Data as string); return; }
                    if (source == "BepInEx" && (level & (LogLevel.Info | LogLevel.Message)) != 0) { KeepLoadLine(eventArgs.Data as string); return; }
                    if ((level & LogLevel.Warning) == 0 || source != "BepInEx") return;
                }
                if (_queue.Count >= Names.EventQueueCap) { Interlocked.Increment(ref _dropped[0]); return; }
                string message = eventArgs.Data != null ? eventArgs.Data.ToString() : "";
                if (!error && !message.StartsWith("Skipping [", StringComparison.Ordinal) && !message.StartsWith("Plugin [", StringComparison.Ordinal)) return;
                _queue.Enqueue(new[] { error ? "E" : "W", source ?? "", message });
            }
            catch (Exception)
            {
                // Never throw into BepInEx's logger.
            }
        }

        /// <summary>
        /// The game's own lines about a removed mod's objects and items ("Missing prefab hash", "Destroyed invalid prefab ZDO",
        /// "Failed to find item prefab"): kept once per prefab, so a client that repeats one every frame adds nothing.
        /// Costs four substring checks per game log line.
        /// </summary>
        private void KeepGameLine(string message)
        {
            string key = GameLines.Key(message);
            if (key == null) return;
            lock (_gameLines)
            {
                if (_gameLines.Count >= GameLinesCap || !_gameLines.Add(key)) return;
            }
            if (_queue.Count >= Names.EventQueueCap) { Interlocked.Increment(ref _dropped[0]); return; }
            _queue.Enqueue(new[] { "G", "Unity Log", key });
        }

        /// <summary>
        /// BepInEx's "Loading [mod]" and "Chainloader startup complete" lines, with the time they were sent: the gap between two
        /// of them is one mod's load (BepInEx loads mods one by one). Two prefix tests per BepInEx Info or Message line.
        /// </summary>
        private void KeepLoadLine(string message)
        {
            if (message == null || !LoadTimes.IsMarker(message)) return;
            if (_queue.Count >= Names.EventQueueCap) return;
            _queue.Enqueue(new[] { "L", Stopwatch.GetTimestamp().ToString(CultureInfo.InvariantCulture), message });
        }

        private const int GameLinesCap = 2000;
        private readonly HashSet<string> _gameLines = new HashSet<string>(StringComparer.Ordinal);

        public void Dispose() { }
    }
}
