using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using RuneskaldPreloader.Shared;
using UnityEngine;

namespace RuneskaldPreloader.Guard
{
    /// <summary>
    /// The in-game half of Runeskald Preloader. It adds no Harmony patch of its own; the only change to other mods is the error firewall (GuardFirewall.cs). Once a second it reads the error
    /// and load events the patcher collected and the game's stage, and writes short status lines to runeskald.log.
    /// </summary>
    [BepInPlugin(Names.Guid, Names.DisplayName, Names.Version)]
    public sealed partial class GuardPlugin : BaseUnityPlugin
    {
        private sealed class ModState
        {
            public string Guid;
            public string Name;
            public string Version;
            public string Status = "OK";
            public string Detail;
            public int Errors;
            public int ErrorsAtLastSummary;
            public string Location;
            public string FirstBlame;
        }

        private const int EventsPerTick = 500;
        private const int CfgLinesPerMod = 5;

        private ConfigEntry<bool> _showWindow;
        private ConfigEntry<bool> _scanMods;
        private ConfigEntry<bool> _checkConfigs;
        private ConfigEntry<bool> _watchErrors;
        private ConfigEntry<bool> _showActivity;
        private ConfigEntry<bool> _showAssets;
        private ConfigEntry<bool> _contain;

        private RsLogWriter _log;
        private readonly List<KeyValuePair<long, string>> _loadLines = new List<KeyValuePair<long, string>>();
        private List<ModLoadTime> _loadTimes = new List<ModLoadTime>();
        private readonly Dictionary<string, ModState> _mods = new Dictionary<string, ModState>(StringComparer.Ordinal);
        private readonly PluginIndex _index = new PluginIndex();
        private readonly Dictionary<string, Attribution> _attributionCache = new Dictionary<string, Attribution>(StringComparer.Ordinal);
        private ConcurrentQueue<string[]> _events;
        private int[] _dropped;
        private int _otherErrors;
        private string _stage = "";
        private bool _stageBroken;
        private bool _menuWorkDone;
        private bool _scanDone;
        private float _scanGiveUpAt;
        private bool _quitWritten;
        private int _pid;

        private void Awake()
        {
            _showWindow = Config.Bind("Window", "ShowWindow", true, "Open the Runeskald Preloader window when the game starts (read by the preloader part at the next start).");
            _scanMods = Config.Bind("Checks", "ScanMods", true, "Check installed mod files against this game version when the game starts (done by the window, outside the game).");
            _checkConfigs = Config.Bind("Checks", "CheckConfigFiles", true, "Report settings in .cfg files that BepInEx ignores or changes without telling you.");
            _watchErrors = Config.Bind("Checks", "WatchErrors", true, "Count errors per mod and name the first error of each mod in runeskald.log.");
            _showAssets = Config.Bind("Checks", "ModContent", true, "Read the asset bundles mods have open at the main menu, and in the world the content mods added and its problems (missing icons, untranslated names, free recipes, duplicates), and name a removed mod's objects and items. Read only; lists in activity.txt.");
            _contain = Config.Bind("Firewall", "Contain", true, "Catch errors thrown by other mods' Harmony patches so the game method still runs, and switch a mod's patches on a game method off for this session when they keep failing (" + FirewallRules.BurstCount + " errors within " + (int)FirewallRules.BurstSeconds + " s, or " + FirewallRules.SessionCount + " in all). Runeskald's own patches are never touched. Off: errors are only reported, as before 0.4.0. Read at game start.");
            _showActivity = Config.Bind("Checks", "ModActivity", true, "Read what mods patch, their keys, synced settings, console commands and game events at the main menu and after entering a world; report duplicates (activity.txt, key A in the window).");

            _pid = System.Diagnostics.Process.GetCurrentProcess().Id;
            string logPath = Path.Combine(Paths.BepInExRootPath, Names.LogFile);
            _events = AppDomain.CurrentDomain.GetData(Names.SlotEvents) as ConcurrentQueue<string[]>;
            _dropped = AppDomain.CurrentDomain.GetData(Names.SlotDropped) as int[];
            if (_events == null)
            {
                // The patcher part is missing: start the session here, with less to report.
                RsLogWriter.Rotate(logPath);
                _log = new RsLogWriter(logPath);
                _log.Write(RsTags.Session, "Game started - " + Names.DisplayName + " " + Names.Version + " (the preloader part in BepInEx/patchers is missing: no window, load failures only from BepInEx's list)");
            }
            else
            {
                _log = new RsLogWriter(logPath);
            }
            Application.quitting += OnQuitting;
            FirewallAwake();
            LiveAwake();
        }

        private void Start()
        {
            // Every mod's Awake has run by now: the chainloader adds them all in one go before the first Start.
            try { BuildModList(); }
            catch (Exception e) { Logger.LogWarning("Mod list failed: " + e); }
            _scanGiveUpAt = Time.realtimeSinceStartup + 600f;
            StartCoroutine(Tick());
        }

        private IEnumerator Tick()
        {
            var wait = new WaitForSecondsRealtime(1f);
            while (true)
            {
                try { DrainEvents(); } catch (Exception e) { Logger.LogWarning("Event read failed: " + e.Message); }
                try { CheckStage(); } catch (Exception e) { Logger.LogWarning("Stage check failed: " + e.Message); }
                try { FirewallTick(); } catch (Exception e) { Logger.LogWarning("Firewall count failed: " + e.Message); }
                try { ActivityTick(); } catch (Exception e) { Logger.LogWarning("Activity read failed: " + e.Message); }
                try { LiveTick(); } catch (Exception e) { Logger.LogWarning("Live feed failed: " + e.Message); }
                if (!_scanDone) { try { PickUpScan(); } catch (Exception e) { _scanDone = true; Logger.LogWarning("Scan result read failed: " + e.Message); } }
                yield return wait;
            }
        }

        // ---------- mods ----------

        private void BuildModList()
        {
            // One DLL can hold several mods: then each one owns only its own namespace, so errors and patches find the right one.
            var pluginsPerAssembly = new Dictionary<Assembly, int>();
            foreach (var kv in Chainloader.PluginInfos)
            {
                if (kv.Value == null || kv.Value.Instance == null) continue;
                Assembly a = kv.Value.Instance.GetType().Assembly;
                int n;
                pluginsPerAssembly[a] = pluginsPerAssembly.TryGetValue(a, out n) ? n + 1 : 1;
            }
            foreach (var kv in Chainloader.PluginInfos)
            {
                PluginInfo info = kv.Value;
                if (info == null || info.Metadata == null) continue;
                var mod = GetMod(info.Metadata.GUID, info.Metadata.Name, info.Metadata.Version.ToString());
                mod.Location = info.Location;
                _index.AddSource(info.Metadata.Name, info.Metadata.GUID);
                if (info.Instance == null) continue;
                try { RegisterPlugin(info, mod); } catch (Exception e) { Logger.LogWarning("Mod file read failed for " + info.Metadata.Name + ": " + e.Message); }
                Type pluginType = info.Instance.GetType();
                bool shared = pluginsPerAssembly[pluginType.Assembly] > 1;
                string own = pluginType.Namespace;
                foreach (Type t in SafeTypes(pluginType.Assembly))
                {
                    if (t == null) continue;
                    string ns = string.IsNullOrEmpty(t.Namespace) ? t.FullName : t.Namespace;
                    if (shared && (string.IsNullOrEmpty(own) || !(ns == own || ns.StartsWith(own + ".", StringComparison.Ordinal)))) continue;
                    _index.AddNamespace(ns, info.Metadata.GUID);
                }
            }
            DrainEvents(); // load failures logged before this plugin started
            foreach (string err in Chainloader.DependencyErrors)
            {
                LoaderEvent e = LoaderMessages.Parse(err);
                if (e != null) ApplyLoader(e);
            }
            foreach (var mod in _mods.Values.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
                WriteModLine(mod);
            WriteSummary("Mods loaded");
        }

        private static IEnumerable<Type> SafeTypes(Assembly assembly)
        {
            try { return assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null); }
            catch (Exception) { return new Type[0]; }
        }

        private ModState GetMod(string guid, string name, string version)
        {
            ModState mod;
            if (!_mods.TryGetValue(guid, out mod))
            {
                mod = new ModState { Guid = guid, Name = name, Version = version };
                _mods[guid] = mod;
            }
            return mod;
        }

        private void ApplyLoader(LoaderEvent e)
        {
            var mod = GetMod(e.Guid, e.Name, e.Version);
            string status;
            switch (e.Outcome)
            {
                case LoaderOutcome.Failed: status = "FAILED"; break;
                case LoaderOutcome.Duplicate: status = "DOUBLE"; break;
                case LoaderOutcome.OtherProgram: status = "SKIPPED"; break;
                case LoaderOutcome.WrongBepInEx: status = "WARN"; break;
                default: return;
            }
            // A failed load outranks a second-copy note for the same mod.
            if (mod.Status == "FAILED" && status != "FAILED") return;
            bool changed = mod.Status != status || mod.Detail != e.Reason;
            mod.Status = status;
            mod.Detail = e.Reason;
            if (changed && _summaryWritten) WriteModLine(mod);
        }

        private bool _summaryWritten;

        private void WriteModLine(ModState mod)
        {
            string text = mod.Status.PadRight(7) + " " + mod.Name + " " + mod.Version;
            if (mod.Status == "ERRORS") text += " - " + mod.Errors + (mod.Errors == 1 ? " error" : " errors") + (mod.Detail != null ? ", first: " + mod.Detail : "");
            else if (mod.Detail != null) text += " - " + mod.Detail;
            _log.Write(RsTags.Mod, text);
        }

        private void WriteSummary(string when)
        {
            _summaryWritten = true;
            int ok = 0, errors = 0, failed = 0, other = 0;
            foreach (var m in _mods.Values)
            {
                if (m.Status == "OK") ok++;
                else if (m.Status == "ERRORS") errors++;
                else if (m.Status == "FAILED") failed++;
                else other++;
            }
            var parts = new List<string> { ok + " OK" };
            if (errors > 0) parts.Add(errors + " with errors");
            if (failed > 0) parts.Add(failed + " failed");
            if (other > 0) parts.Add(other + " other");
            string text = when + ": " + _mods.Count + " mods - " + string.Join(", ", parts.ToArray());
            int dropped = _dropped != null ? _dropped[0] : 0;
            if (_otherErrors > 0) text += "; " + _otherErrors + (_otherErrors == 1 ? " error" : " errors") + " from the game or no single mod";
            if (dropped > 0) text += "; " + dropped + " errors not counted (too many at once)";
            if (when == "Mods loaded")
            {
                _loadTimes = LoadTimes.Compute(_loadLines, System.Diagnostics.Stopwatch.Frequency);
                string load = LoadTimes.Summary(_loadTimes);
                if (load != null) text += "; " + load;
            }
            _log.Write(RsTags.Mods, text);
            foreach (var m in _mods.Values)
            {
                if (m.Status == "ERRORS" && m.Errors != m.ErrorsAtLastSummary)
                {
                    m.ErrorsAtLastSummary = m.Errors;
                    WriteModLine(m);
                }
            }
        }

        // ---------- errors ----------

        private void DrainEvents()
        {
            if (_events == null) return;
            string[] ev;
            int n = 0;
            while (n++ < EventsPerTick && _events.TryDequeue(out ev))
            {
                string level = ev[0], source = ev[1], message = ev[2];
                if (level == "L")
                {
                    // BepInEx load line with its time (source holds the Stopwatch ticks), see LoadTimes.
                    long ticks;
                    if (_loadLines.Count < 2000 && long.TryParse(source, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out ticks))
                        _loadLines.Add(new KeyValuePair<long, string>(ticks, message));
                    continue;
                }
                if (source == "BepInEx")
                {
                    LoaderEvent le = LoaderMessages.Parse(message);
                    if (le != null) { ApplyLoader(le); continue; }
                }
                if (level == "G") { try { OnGameLine(message); } catch (Exception e) { Logger.LogWarning("Game line read failed: " + e.Message); } continue; }
                if (level != "E" || !_watchErrors.Value) continue;
                Attribution hit;
                string key = source + "\n" + message;
                if (!_attributionCache.TryGetValue(key, out hit))
                {
                    hit = _index.Attribute(source, message);
                    if (_attributionCache.Count < 1000) _attributionCache[key] = hit;
                }
                ModState mod;
                if (hit.Guid == null || !_mods.TryGetValue(hit.Guid, out mod)) mod = null;
                if (ActivityRules.IsRoutedRpcClash(message))
                    AddFindings(new[] { ActivityRules.RoutedRpcClash(mod != null ? mod.Name : null) });
                if (mod == null) { _otherErrors++; continue; }
                mod.Errors++;
                if (mod.Status == "OK")
                {
                    mod.Status = "ERRORS";
                    mod.Detail = PluginIndex.Summary(message, hit.Where);
                    mod.FirstBlame = hit.How;
                    _log.Write(RsTags.Error, mod.Name + " " + mod.Version + ": " + mod.Detail + " (details in " + DetailsLog(source) + ")");
                    mod.ErrorsAtLastSummary = mod.Errors;
                    if (_summaryWritten) WriteModLine(mod);
                }
            }
        }

        private bool? _unityOnDisk;

        /// <summary>
        /// Where the full error is: Unity's errors reach LogOutput.log only when BepInEx.cfg [Logging.Disk] WriteUnityLog
        /// is true (the Valheim pack ships it false); otherwise they are in the game's Player.log. Read once.
        /// </summary>
        private string DetailsLog(string source)
        {
            if (source != "Unity Log") return "the BepInEx log";
            if (_unityOnDisk == null)
            {
                bool onDisk = false;
                try
                {
                    string section = null;
                    foreach (string raw in File.ReadAllLines(Paths.BepInExConfigPath))
                    {
                        string line = raw.Trim();
                        if (line.StartsWith("[", StringComparison.Ordinal)) { section = line; continue; }
                        if (section == "[Logging.Disk]" && line.StartsWith("WriteUnityLog", StringComparison.Ordinal))
                            onDisk = line.EndsWith("true", StringComparison.OrdinalIgnoreCase);
                    }
                }
                catch (Exception) { onDisk = false; }
                _unityOnDisk = onDisk;
            }
            return _unityOnDisk.Value ? "the BepInEx log" : "Player.log";
        }

        // ---------- stages ----------

        private void CheckStage()
        {
            if (_stageBroken) return;
            string stage;
            try { stage = ReadStage(); }
            catch (Exception e)
            {
                _stageBroken = true;
                Logger.LogWarning("Game stage cannot be read in this game version: " + e.Message);
                return;
            }
            if (stage == _stage) return;
            string before = _stage;
            _stage = stage;
            if (stage.Length == 0) return;
            _log.Write(RsTags.Stage, stage);
            try { FirewallStage(stage); } catch (Exception e) { Logger.LogWarning("Firewall start failed: " + e.Message); }
            if (stage == "Main menu" && !_menuWorkDone)
            {
                _menuWorkDone = true;
                try { _log.Write(RsTags.Info, "Valheim " + ReadGameVersion()); } catch (Exception) { }
                if (_checkConfigs.Value)
                {
                    try { CheckConfigs(); } catch (Exception e) { Logger.LogWarning("Settings check failed: " + e); }
                }
                if (_showActivity.Value) RunWalk("at the main menu");
                AssetMenuWalk();
            }
            if (stage == "In world" && (_showActivity.Value || _showAssets.Value)) OnWorldEntered();
            if (stage == "In world" || (stage == "Main menu" && before == "In world")) WriteSummary(stage);
        }

        private static int _worldEntered; // the ZNet object of the world the player has been in; 0 outside a world

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string ReadStage()
        {
            ZNet net = ZNet.instance;
            int world = net != null ? net.GetInstanceID() : 0;
            if (Player.m_localPlayer != null)
            {
                _worldEntered = world;
                return "In world";
            }
            // The game removes the player object at death and makes a new one at the respawn: still the same world.
            if (net != null) return world == _worldEntered ? "In world" : "Joining a world";
            _worldEntered = 0;
            if (FejdStartup.instance != null) return "Main menu";
            return "";
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string ReadGameVersion()
        {
            return global::Version.GetVersionString();
        }

        private void OnQuitting()
        {
            if (_quitWritten) return;
            _quitWritten = true;
            try
            {
                DrainEvents();
                WriteSummary("At quit");
                _log.Write(RsTags.End, "Game closed normally");
                _log.Dispose();
            }
            catch (Exception) { }
        }

        // ---------- settings files ----------

        private void CheckConfigs()
        {
            var snapshot = AppDomain.CurrentDomain.GetData(Names.SlotCfgSnapshot) as Dictionary<string, string>;
            if (snapshot == null) return;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            int findings = 0, unusedTotal = 0;
            foreach (var kv in Chainloader.PluginInfos)
            {
                PluginInfo info = kv.Value;
                if (info == null || info.Instance == null || info.Instance.Config == null) continue;
                CheckOneConfig(info.Metadata.Name, info.Instance.Config, snapshot, ref findings, ref unusedTotal);
            }
            try
            {
                var core = typeof(ConfigFile).GetProperty("CoreConfig", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                var coreConfig = core != null ? core.GetValue(null, null) as ConfigFile : null;
                if (coreConfig != null) CheckOneConfig("BepInEx", coreConfig, snapshot, ref findings, ref unusedTotal);
            }
            catch (Exception) { }
            Logger.LogInfo("Settings check: " + findings + " findings, " + unusedTotal + " settings no mod reads, " + watch.ElapsedMilliseconds + " ms");
        }

        private void CheckOneConfig(string owner, ConfigFile config, Dictionary<string, string> snapshot, ref int findings, ref int unusedTotal)
        {
            string text;
            if (string.IsNullOrEmpty(config.ConfigFilePath) || !snapshot.TryGetValue(config.ConfigFilePath.ToLowerInvariant(), out text)) return;
            string file = Path.GetFileName(config.ConfigFilePath);
            CfgText raw = CfgText.Parse(text);
            if (raw.Fatal) return; // reported by the patcher before the mod loaded
            int unused;
            List<string> lines = CfgValues.Lines(file, raw, CfgBinding.Read(config), out unused);
            unusedTotal += unused;
            findings += lines.Count;
            for (int i = 0; i < lines.Count; i++)
            {
                if (i == CfgLinesPerMod)
                {
                    _log.Write(RsTags.Cfg, owner + ": " + (lines.Count - CfgLinesPerMod) + " more odd settings in " + file + " - listed in the BepInEx log");
                    for (int j = i; j < lines.Count; j++) Logger.LogWarning(owner + " " + file + ": " + lines[j]);
                    break;
                }
                _log.Write(RsTags.Cfg, owner + ": " + lines[i]);
            }
            if (unused > 0) Logger.LogInfo(file + ": " + unused + " settings that " + owner + " does not read (left from older versions)");
        }

        // ---------- scan result from the window ----------

        private void PickUpScan()
        {
            if (!_scanMods.Value || Time.realtimeSinceStartup > _scanGiveUpAt) { _scanDone = true; return; }
            string path = Path.Combine(Path.Combine(Paths.BepInExRootPath, Names.DataFolder), Names.ScanResultFile);
            if (!File.Exists(path)) return;
            string[] lines;
            try { lines = File.ReadAllLines(path); } catch (IOException) { return; }
            if (lines.Length == 0 || lines[0] != "pid=" + _pid) return; // still the last session's file
            if (lines[lines.Length - 1] != "end") return; // being written
            _scanDone = true;
            var byFile = new Dictionary<string, ModState>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in _mods.Values) if (!string.IsNullOrEmpty(m.Location)) byFile[Path.GetFileName(m.Location)] = m;
            int problems = 0;
            foreach (string line in lines)
            {
                string[] parts = line.Split('\t');
                if (parts.Length == 3 && parts[0] == "problem")
                {
                    problems++;
                    ModState m;
                    string who = byFile.TryGetValue(parts[1], out m) ? m.Name + " " + m.Version : parts[1];
                    if (problems <= 20) _log.WriteOnce("scan:" + line, RsTags.Scan, who + ": " + parts[2]);
                }
                else if (parts.Length == 2 && parts[0] == "summary")
                {
                    _log.Write(RsTags.Scan, parts[1]);
                }
            }
            if (problems > 20) _log.Write(RsTags.Scan, (problems - 20) + " more problems - press R in the window for the full report");
        }
    }
}
