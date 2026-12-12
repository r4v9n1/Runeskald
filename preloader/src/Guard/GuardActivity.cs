using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using BepInEx;
using BepInEx.Bootstrap;
using RuneskaldPreloader.Shared;
using UnityEngine;

namespace RuneskaldPreloader.Guard
{
    /// <summary>
    /// The activity view: what each mod patches, its settings and keys, synced settings, console commands and game events
    /// it listens to, and duplicate registrations. Read only. Walks run at the first main menu and 10 s after each world entry;
    /// counts go to BepInEx/RuneskaldPreloader/activity.txt, runeskald.log gets only duplicate and sync lines.
    /// </summary>
    public sealed partial class GuardPlugin
    {
        private const float WalkDelayAfterSpawn = 10f;
        private const double SyncPatience = 15;

        /// <summary>Static game and Runeskald events whose handler lists are read: assembly, type, field.</summary>
        private static readonly string[][] WatchedEvents =
        {
            new[] { "assembly_valheim", "ZNet", "WorldSaveStarted" },
            new[] { "assembly_valheim", "ZNet", "WorldSaveFinished" },
            new[] { "assembly_valheim", "Game", "m_playerInitialSpawn" },
            new[] { "assembly_guiutils", "Localization", "OnLanguageChange" },
            new[] { "Runeskald", "Runeskald.Session", "Started" },
            new[] { "Runeskald", "Runeskald.Session", "LocalPlayerSpawned" },
            new[] { "Runeskald", "Runeskald.Session", "Ended" },
            new[] { "Runeskald", "Runeskald.Compat.ModCompat", "ServerModsKnown" },
        };

        private readonly Dictionary<string, string> _asmToMod = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<PluginFile> _pluginFiles = new List<PluginFile>();
        private readonly Dictionary<string, Finding> _findings = new Dictionary<string, Finding>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _solePatcher = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly SortedDictionary<string, string> _settingsLines = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, int> _menuPatchTotals;
        private float _walkAt;
        private int _worldVisits;
        private bool _activityBroken;

        private float _syncSince;
        private string _syncLine;
        private List<SyncRow> _syncRows = new List<SyncRow>();
        private bool _syncHost;
        private bool _syncChecked;
        private PropertyInfo _syncConfigs;
        private FieldInfo _syncId;
        private PropertyInfo _syncReady, _syncServer, _syncLocked;

        private void RegisterPlugin(PluginInfo info, ModState mod)
        {
            Assembly asm = info.Instance.GetType().Assembly;
            string asmName = asm.GetName().Name;
            string known;
            if (!_asmToMod.TryGetValue(asmName, out known)) _asmToMod[asmName] = mod.Name;
            else if (known != mod.Name) _asmToMod[asmName] = null; // several mods in one DLL: the type decides (ModOfCode)
            _index.AddAssembly(asmName, info.Metadata.GUID);
            if (_index.SolePatcherOf == null) _index.SolePatcherOf = SolePatcherOf;
            long length = 0;
            try { if (!string.IsNullOrEmpty(info.Location)) length = new FileInfo(info.Location).Length; } catch (Exception) { }
            _pluginFiles.Add(new PluginFile { Guid = info.Metadata.GUID, Name = mod.Name, TypeName = info.Instance.GetType().FullName, Location = info.Location, Length = length });
        }

        private string ModOfAssembly(string assemblyName)
        {
            string mod;
            return assemblyName != null && _asmToMod.TryGetValue(assemblyName, out mod) ? mod : null;
        }

        /// <summary>The mod that owns a piece of code: by its type's namespace first, then by its DLL.</summary>
        private string ModOfCode(string typeFullName, string assemblyName)
        {
            string guid = typeFullName != null ? _index.GuidOfType(typeFullName) : null;
            ModState mod;
            if (guid != null && _mods.TryGetValue(guid, out mod)) return mod.Name;
            return ModOfAssembly(assemblyName);
        }

        /// <summary>
        /// The GUID of the only mod whose patches sit on the game method "Type::Method" (all overloads), or null when none or
        /// several do. Read from Harmony once per method and kept, so an error repeated every frame costs one lookup.
        /// </summary>
        private string SolePatcherOf(string target)
        {
            string result;
            if (_solePatcher.TryGetValue(target, out result)) return result;
            result = null;
            try
            {
                int sep = target.IndexOf("::", StringComparison.Ordinal);
                string type = target.Substring(0, sep), name = target.Substring(sep + 2);
                var guids = new HashSet<string>(StringComparer.Ordinal);
                var who = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                bool unknown = false;
                foreach (MethodBase original in HarmonyLib.Harmony.GetAllPatchedMethods())
                {
                    Type dt = original != null ? original.DeclaringType : null;
                    if (dt == null || original.Name != name || (dt.FullName != type && dt.Name != type)) continue;
                    foreach (MethodInfo pm in PatchWalk.PatchMethodsOf(original))
                    {
                        Type pt = pm.DeclaringType;
                        string g = _index.GuidOfCode(pt != null ? pt.FullName : null, (pt != null ? pt.Assembly : pm.Module.Assembly).GetName().Name);
                        ModState owner;
                        if (g == null) { unknown = true; who.Add((pt != null ? pt.Assembly : pm.Module.Assembly).GetName().Name + " (no mod)"); }
                        else { guids.Add(g); who.Add(_mods.TryGetValue(g, out owner) ? owner.Name : g); }
                    }
                }
                if (guids.Count == 1 && !unknown) foreach (string g in guids) result = g;
                Logger.LogInfo("An error was thrown inside " + target.Replace("::", ".") + ", which Harmony patches; patches there come from: "
                    + (who.Count > 0 ? string.Join(", ", who.ToArray()) : "none found")
                    + (result != null ? " - the error is counted for that mod" : " - not counted for a single mod"));
            }
            catch (Exception e) { result = null; Logger.LogInfo("Could not read the patches on " + target + ": " + e.Message); }
            _solePatcher[target] = result;
            return result;
        }

        private string ModOf(PatchRecord p)
        {
            return ModOfCode(p.TypeName, p.Assembly);
        }

        private void AddFindings(IEnumerable<Finding> findings)
        {
            foreach (Finding f in findings)
            {
                if (_findings.ContainsKey(f.Key)) continue;
                _findings[f.Key] = f;
                _log.WriteOnce(f.Key, RsTags.Double, f.Text);
                Logger.LogWarning(f.Text);
            }
        }

        private void OnWorldEntered()
        {
            _worldVisits++;
            _walkAt = Time.realtimeSinceStartup + WalkDelayAfterSpawn;
        }

        private void ActivityTick()
        {
            if (_walkAt > 0 && Time.realtimeSinceStartup >= _walkAt)
            {
                _walkAt = 0;
                string when = _worldVisits == 1 ? "in the world" : "in the world (visit " + _worldVisits + ")";
                if (_showActivity.Value && !_activityBroken) RunWalk(when);
                else { AssetWorldWalk(); WriteActivity(when, new List<PatchRecord>(), new SortedDictionary<string, string>(), new Dictionary<string, int>(), new List<HandlerRecord>(), new SortedDictionary<string, List<string>>()); }
                SaveReport(false);
            }
            try { SyncTick(); } catch (Exception e) { _syncChecked = true; _syncConfigs = null; Logger.LogWarning("Synced settings read failed: " + e.Message); }
        }

        // ---------- the walk ----------

        private void RunWalk(string when)
        {
            if (_activityBroken) return;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                bool menu = _menuPatchTotals == null;
                if (menu) WalkSettingsAndFiles();
                List<PatchRecord> patches = PatchWalk.Read();
                Dictionary<string, int> totals;
                SortedDictionary<string, string> counts = ActivityRules.PatchCounts(patches, ModOf, out totals);
                if (menu) _menuPatchTotals = totals;
                AddFindings(ActivityRules.DuplicatePatches(patches, ModOf));
                List<HandlerRecord> handlers = ReadHandlers();
                AddFindings(ActivityRules.HandlerDoubles(handlers.Where(h => h.Mod != null)));
                SortedDictionary<string, List<string>> commands = ReadCommands();
                if (!menu) AssetWorldWalk();
                WriteActivity(when, patches, counts, totals, handlers, commands);
                Logger.LogInfo("Activity (" + when + "): " + patches.Count + " patches, " + handlers.Count + " event handlers, " + commands.Sum(c => c.Value.Count) + " mod commands read in " + watch.ElapsedMilliseconds + " ms");
            }
            catch (Exception e)
            {
                _activityBroken = true;
                Logger.LogWarning("Activity view stopped: " + e);
            }
        }

        private void WalkSettingsAndFiles()
        {
            var keys = new List<KeySetting>();
            var paths = new List<KeyValuePair<string, string>>();
            foreach (var kv in Chainloader.PluginInfos)
            {
                PluginInfo info = kv.Value;
                if (info == null || info.Instance == null || info.Instance.Config == null) continue;
                string name = info.Metadata.Name;
                ConfigWalk.Result r;
                try { r = ConfigWalk.Read(info.Instance.Config, name); } catch (Exception) { continue; }
                keys.AddRange(r.Keys);
                paths.Add(new KeyValuePair<string, string>(name, r.Path));
                string line = r.Settings + (r.Settings == 1 ? " setting" : " settings") + " in " + Path.GetFileName(r.Path ?? "?");
                if (r.Keys.Count > 0) line += "; keys: " + string.Join(", ", r.Keys.Select(k => k.Setting + " = " + k.Combo).ToArray());
                _settingsLines[name] = line;
            }
            AddFindings(ActivityRules.KeyClashes(keys));
            AddFindings(ActivityRules.SharedSettingsFiles(paths));
            foreach (PluginFile p in ActivityRules.HashCandidates(_pluginFiles))
            {
                try
                {
                    using (var sha = SHA256.Create())
                    using (var s = File.OpenRead(p.Location))
                        p.Hash = BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "");
                }
                catch (Exception) { }
            }
            AddFindings(ActivityRules.SameModTwice(_pluginFiles));
        }

        // ---------- event handlers ----------

        private static Assembly FindAssembly(string name)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                try { if (a.GetName().Name == name) return a; } catch (Exception) { }
            }
            return null;
        }

        private List<HandlerRecord> ReadHandlers()
        {
            var list = new List<HandlerRecord>();
            var targets = new List<object>();
            foreach (string[] w in WatchedEvents)
            {
                Assembly asm = FindAssembly(w[0]);
                Type type = asm != null ? asm.GetType(w[1], false) : null;
                FieldInfo field = type != null ? type.GetField(w[2], BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) : null;
                var d = field != null ? field.GetValue(null) as Delegate : null;
                if (d == null) continue;
                string eventName = type.Name + "." + w[2];
                foreach (Delegate h in d.GetInvocationList())
                {
                    MethodInfo m = h.Method;
                    if (m == null) continue;
                    int targetId = 0;
                    if (h.Target != null)
                    {
                        int i = targets.FindIndex(t => ReferenceEquals(t, h.Target));
                        if (i < 0) { targets.Add(h.Target); i = targets.Count - 1; }
                        targetId = i + 1;
                    }
                    Type dt = m.DeclaringType;
                    list.Add(new HandlerRecord
                    {
                        Event = eventName,
                        MethodId = m.Module.ModuleVersionId + ":" + m.MetadataToken,
                        MethodName = (dt != null ? dt.Name + "." : "") + m.Name,
                        TargetId = targetId,
                        Mod = ModOfCode(dt != null ? dt.FullName : null, (dt != null ? dt.Assembly : m.Module.Assembly).GetName().Name),
                    });
                }
            }
            return list;
        }

        // ---------- console commands ----------

        private SortedDictionary<string, List<string>> ReadCommands()
        {
            var result = new SortedDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            Type terminal = typeof(Terminal);
            var all = terminal.GetField("commands", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            var dict = all != null ? all.GetValue(null) as IDictionary : null;
            if (dict == null) return result;
            Type cmdType = null;
            FieldInfo action = null, failable = null;
            foreach (DictionaryEntry e in dict)
            {
                object cmd = e.Value;
                if (cmd == null) continue;
                if (cmdType != cmd.GetType())
                {
                    cmdType = cmd.GetType();
                    action = cmdType.GetField("action", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    failable = cmdType.GetField("actionFailable", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                }
                var d = (action != null ? action.GetValue(cmd) as Delegate : null) ?? (failable != null ? failable.GetValue(cmd) as Delegate : null);
                if (d == null || d.Method == null) continue;
                Type dt = d.Method.DeclaringType;
                string mod = ModOfCode(dt != null ? dt.FullName : null, (dt != null ? dt.Assembly : d.Method.Module.Assembly).GetName().Name);
                if (mod == null) continue; // the game's own commands
                List<string> names;
                if (!result.TryGetValue(mod, out names)) result[mod] = names = new List<string>();
                names.Add(Convert.ToString(e.Key));
            }
            foreach (var kv in result) kv.Value.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        // ---------- synced settings (Runeskald) ----------

        private void SyncTick()
        {
            if (!_syncChecked)
            {
                _syncChecked = true;
                Assembly rs = FindAssembly("Runeskald");
                Type cs = rs != null ? rs.GetType("Runeskald.Sync.ConfigSync", false) : null;
                Type mc = rs != null ? rs.GetType("Runeskald.Sync.ModConfig", false) : null;
                if (cs == null || mc == null) return;
                _syncConfigs = cs.GetProperty("Configs", BindingFlags.Static | BindingFlags.Public);
                _syncId = mc.GetField("Id");
                _syncReady = mc.GetProperty("IsReady");
                _syncServer = mc.GetProperty("UsingServerValues");
                _syncLocked = mc.GetProperty("IsLocked");
                if (_syncId == null || _syncReady == null || _syncServer == null || _syncLocked == null) _syncConfigs = null;
            }
            if (_syncConfigs == null) return;
            bool inSession = _stage == "Joining a world" || _stage == "In world";
            if (!inSession)
            {
                _syncSince = 0;
                _syncLine = null;
                return;
            }
            if (_syncSince == 0) _syncSince = Time.realtimeSinceStartup;
            var configs = _syncConfigs.GetValue(null, null) as IEnumerable;
            if (configs == null) return;
            var rows = new List<SyncRow>();
            foreach (object c in configs)
            {
                if (c == null) continue;
                string guid = Convert.ToString(_syncId.GetValue(c));
                ModState mod;
                rows.Add(new SyncRow
                {
                    Mod = guid != null && _mods.TryGetValue(guid, out mod) ? mod.Name : guid,
                    Ready = (bool)_syncReady.GetValue(c, null),
                    ServerValues = (bool)_syncServer.GetValue(c, null),
                    Locked = (bool)_syncLocked.GetValue(c, null),
                });
            }
            _syncRows = rows;
            _syncHost = IsHost();
            string line = ActivityRules.SyncLine(rows, _syncHost, Time.realtimeSinceStartup - _syncSince, SyncPatience);
            if (line == null || line == _syncLine) return;
            _syncLine = line;
            _log.Write(RsTags.Sync, line);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsHost()
        {
            return ZNet.instance != null && ZNet.instance.IsServer();
        }

        // ---------- activity.txt ----------

        private void WriteActivity(string when, List<PatchRecord> patches, SortedDictionary<string, string> counts, Dictionary<string, int> totals,
            List<HandlerRecord> handlers, SortedDictionary<string, List<string>> commands)
        {
            var sb = new StringBuilder();
            sb.AppendLine(Names.DisplayName + " " + Names.Version + " - what mods are doing");
            sb.AppendLine("Read " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + ", " + when + ". Read again at the main menu and " + (int)WalkDelayAfterSpawn + " s after each time you enter a world.");
            sb.AppendLine();
            ActivityRules.Section(sb, "Duplicate registrations", _findings.Values.Select(f => f.Text), "none found");
            ActivityRules.Section(sb, "Harmony patches per mod", counts.Select(kv =>
            {
                int before;
                int late = _menuPatchTotals != null && totals.ContainsKey(kv.Key) && _menuPatchTotals != totals
                    ? totals[kv.Key] - (_menuPatchTotals.TryGetValue(kv.Key, out before) ? before : 0) : 0;
                return kv.Key + ": " + kv.Value + (late > 0 ? "; " + late + " of them added after the main menu" : "");
            }), "no patches");
            ActivityRules.Section(sb, "Game methods several mods change (worth knowing when two mods misbehave together)", ActivityRules.SharedTargets(patches, ModOf), "none");
            ActivityRules.Section(sb, "Patch order requests that do nothing", ActivityRules.OrderRequestsWithoutEffect(patches, ModOf), "none");
            ActivityRules.Section(sb, "Settings per mod", _settingsLines.Select(kv => kv.Key + ": " + kv.Value), "no settings files");
            ActivityRules.Section(sb, "Synced settings (Runeskald)", _syncRows.OrderBy(r => r.Mod, StringComparer.OrdinalIgnoreCase).Select(r => r.Mod + ": " + ActivityRules.SyncState(r, _syncHost)),
                _syncConfigs == null ? "Runeskald is not installed, or no mod uses its synced settings" : "not in a world yet");
            ActivityRules.Section(sb, "Console commands added by mods", commands.Select(kv => kv.Key + ": " + string.Join(", ", kv.Value.ToArray())), "none (the game's own commands are not listed)");
            ActivityRules.Section(sb, "Game events mods listen to", handlers.Where(h => h.Mod != null).GroupBy(h => h.Event).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => g.Key + ": " + string.Join(", ", g.GroupBy(h => h.Mod).Select(m => m.Key + (m.Count() > 1 ? " x" + m.Count() : "")).ToArray())), "none");
            AppendAssetSections(sb);
            ActivityRules.Section(sb, "Start-up time per mod (BepInEx load order: loading the mod file and its Awake)", LoadTimes.Lines(_loadTimes), "not measured (the preloader part in BepInEx/patchers is missing)");
            ActivityRules.Section(sb, "Firewall (errors in other mods' Harmony patches are caught)", FirewallLines(), "nothing to report");
            ActivityRules.Section(sb, "Errors by mod", _mods.Values.Where(m => m.Errors > 0).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .Select(m => m.Name + ": " + m.Errors + (m.Errors == 1 ? " error" : " errors") + (m.Detail != null ? ", first: " + m.Detail : "") + (m.FirstBlame != null ? " (" + m.FirstBlame + ")" : "")), "none");
            try
            {
                string folder = Path.Combine(Paths.BepInExRootPath, Names.DataFolder);
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, Names.ActivityFile), sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception e) { Logger.LogWarning("activity.txt not written: " + e.Message); }
        }
    }
}
