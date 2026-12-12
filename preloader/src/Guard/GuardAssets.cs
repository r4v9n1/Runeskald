using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using BepInEx;
using BepInEx.Bootstrap;
using RuneskaldPreloader.Shared;
using UnityEngine;

namespace RuneskaldPreloader.Guard
{
    /// <summary>An asset bundle that is open in the game, with the mod it belongs to.</summary>
    internal sealed class BundleEntry
    {
        public string Name;
        /// <summary>The mod that ships it, or null.</summary>
        public string Mod;
        /// <summary>"file plugins/X/y" or "embedded in X.dll", or null for the game's own bundles.</summary>
        public string Source;
        public long Size;
        public bool Game;
    }

    /// <summary>
    /// The asset view: bundles mods have open, content mods added, content problems, and a removed mod's objects and items.
    /// Read only, no patch: reads the game's public lists at the main menu and with the world walk, and the game's own log
    /// lines the patcher kept. One runeskald.log line per issue; the lists go to activity.txt.
    /// </summary>
    public sealed partial class GuardPlugin
    {
        private const string DumpTrigger = "dump-vanilla";
        private const int MaxFilesPerModFolder = 5000;

        private HashSet<string> _vanilla;
        private string _vanillaName;
        private bool _vanillaExact;
        private bool _vanillaLoaded;
        private Dictionary<int, SeenEntry> _seen;
        private List<BundleEntry> _bundles = new List<BundleEntry>();
        private List<ContentEntry> _added = new List<ContentEntry>();
        private readonly Dictionary<string, List<string>> _bundleStems = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        private readonly List<string> _assetIssues = new List<string>();
        private readonly List<string> _removedLines = new List<string>();
        private readonly List<string> _usageLines = new List<string>();
        private readonly List<string> _rpcLines = new List<string>();
        private readonly List<string> _playerDataLines = new List<string>();
        private string _assetsLine;
        private bool _assetsBroken;
        private bool _removedObjectNamed;

        // ---------- game log lines (removed mods) ----------

        private void OnGameLine(string key)
        {
            if (!_showAssets.Value) return;
            GameLine g = AssetRules.ParseGameLine(key);
            if (g == null) return;
            LoadSeen();
            Finding f = AssetRules.RemovedLine(g, _seen, IsHostSafe());
            if (f == null) return;
            if (f.Key == "removed:near" && _removedObjectNamed) return; // already said, with names, from the missing-prefab line
            if (f.Key.StartsWith("removed:obj:", StringComparison.Ordinal)) _removedObjectNamed = true;
            _removedLines.Add(f.Text);
            if (_log.WriteOnce(f.Key, RsTags.Alert, f.Text)) Logger.LogWarning(f.Text + " (game line: " + key + ")");
        }

        private static bool IsHostSafe()
        {
            try { return IsHost(); } catch (Exception) { return true; }
        }

        // ---------- main menu: bundles ----------

        private void AssetMenuWalk()
        {
            if (_assetsBroken || !_showAssets.Value) return;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                ReadBundles();
                WriteBundleLine();
                Logger.LogInfo("Asset view (main menu): " + _bundles.Count + " bundles open read in " + watch.ElapsedMilliseconds + " ms");
            }
            catch (Exception e)
            {
                _assetsBroken = true;
                Logger.LogWarning("Asset view stopped: " + e);
            }
        }

        private Dictionary<string, string> _modFiles;
        private List<KeyValuePair<string, string>> _modResources;
        private HashSet<string> _gameBundleFiles;

        private void IndexModFiles()
        {
            if (_modFiles != null) return;
            _modFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            _modResources = new List<KeyValuePair<string, string>>();
            string pluginRoot = Path.GetFullPath(Paths.PluginPath).TrimEnd('\\', '/');
            var doneFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var doneAssemblies = new HashSet<Assembly>();
            foreach (var kv in Chainloader.PluginInfos)
            {
                PluginInfo info = kv.Value;
                if (info == null || info.Metadata == null) continue;
                string name = info.Metadata.Name;
                if (info.Instance != null && doneAssemblies.Add(info.Instance.GetType().Assembly))
                {
                    try { foreach (string r in info.Instance.GetType().Assembly.GetManifestResourceNames()) _modResources.Add(new KeyValuePair<string, string>(r, name)); }
                    catch (Exception) { }
                }
                // Files in the mod's own folder; a DLL straight in plugins/ has no folder of its own to claim.
                string dir;
                try { dir = string.IsNullOrEmpty(info.Location) ? null : Path.GetFullPath(Path.GetDirectoryName(info.Location)).TrimEnd('\\', '/'); }
                catch (Exception) { dir = null; }
                if (dir == null || string.Equals(dir, pluginRoot, StringComparison.OrdinalIgnoreCase) || !doneFolders.Add(dir)) continue;
                try
                {
                    int n = 0;
                    foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        if (++n > MaxFilesPerModFolder) break;
                        string fn = Path.GetFileName(f).ToLowerInvariant();
                        if (fn.EndsWith(".dll") || fn.EndsWith(".pdb") || fn.EndsWith(".xml") || fn.EndsWith(".md") || fn.EndsWith(".json") || fn.EndsWith(".png") || fn.EndsWith(".txt")) continue;
                        if (!_modFiles.ContainsKey(fn)) _modFiles[fn] = name + "\t" + f;
                    }
                }
                catch (Exception) { }
            }
            _gameBundleFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (string f in Directory.GetFiles(Application.streamingAssetsPath, "*", SearchOption.AllDirectories))
                    _gameBundleFiles.Add(Path.GetFileName(f));
            }
            catch (Exception) { }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ReadBundles()
        {
            IndexModFiles();
            var modFileOwner = _modFiles.ToDictionary(kv => kv.Key, kv => kv.Value.Substring(0, kv.Value.IndexOf('\t')), StringComparer.Ordinal);
            var list = new List<BundleEntry>();
            foreach (AssetBundle b in AssetBundle.GetAllLoadedAssetBundles())
            {
                if (b == null) continue;
                string name = b.name;
                var e = new BundleEntry { Name = name };
                string how;
                e.Mod = AssetRules.BundleOwner(name, modFileOwner, _modResources, out how);
                if (e.Mod != null && how == "file")
                {
                    string path = _modFiles[name.ToLowerInvariant()];
                    path = path.Substring(path.IndexOf('\t') + 1);
                    e.Source = "file " + MakeRelative(path);
                    try { e.Size = new FileInfo(path).Length; } catch (Exception) { }
                }
                else if (e.Mod != null)
                {
                    e.Source = "embedded in " + e.Mod;
                    e.Size = EmbeddedSize(name);
                }
                else e.Game = _gameBundleFiles.Contains(name);
                list.Add(e);
                if (e.Mod != null && !_bundleStems.ContainsKey(name))
                {
                    try { _bundleStems[name] = b.GetAllAssetNames().Select(AssetRules.AssetStem).Where(s => s != null).Distinct().ToList(); }
                    catch (Exception) { _bundleStems[name] = new List<string>(); }
                }
            }
            _bundles = list;
        }

        private long EmbeddedSize(string bundleName)
        {
            string lower = bundleName.ToLowerInvariant();
            foreach (var kv in Chainloader.PluginInfos)
            {
                if (kv.Value == null || kv.Value.Instance == null) continue;
                Assembly a = kv.Value.Instance.GetType().Assembly;
                try
                {
                    foreach (string r in a.GetManifestResourceNames())
                    {
                        string rl = r.ToLowerInvariant();
                        if (rl != lower && !rl.EndsWith("." + lower, StringComparison.Ordinal)) continue;
                        using (Stream s = a.GetManifestResourceStream(r)) return s != null ? s.Length : 0;
                    }
                }
                catch (Exception) { }
            }
            return 0;
        }

        private static string MakeRelative(string path)
        {
            try
            {
                string root = Path.GetFullPath(Paths.BepInExRootPath).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                string full = Path.GetFullPath(path);
                return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full.Substring(root.Length).Replace('\\', '/') : Path.GetFileName(path);
            }
            catch (Exception) { return Path.GetFileName(path); }
        }

        private void WriteBundleLine()
        {
            var mod = _bundles.Where(b => b.Mod != null).ToList();
            int unknown = _bundles.Count(b => b.Mod == null && !b.Game);
            string text = mod.Count == 0 ? "No asset bundles from mods are open"
                : AssetRules.Plural(mod.Count, "asset bundle", "asset bundles") + " from " + AssetRules.Plural(mod.Select(b => b.Mod).Distinct().Count(), "mod", "mods")
                  + " open (" + AssetRules.Size(mod.Sum(b => b.Size)) + " on disk)";
            if (unknown > 0) text += "; " + unknown + " more not from any mod folder (owner unknown)";
            WriteAssetsLine(text);
        }

        private void WriteAssetsLine(string text)
        {
            if (text == _assetsLine) return;
            _assetsLine = text;
            _log.Write(RsTags.Assets, text);
        }

        // ---------- in the world: content ----------

        private void AssetWorldWalk()
        {
            if (_assetsBroken || !_showAssets.Value) return;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                ReadBundles();
                LoadVanilla();
                if (DumpWanted()) { DumpVanilla(); return; }
                if (_vanilla == null)
                {
                    _log.WriteOnce("assets:novanilla", RsTags.Info, "Content check is off: there is no list of the game's own content for Valheim " + SafeVersion() + " in this version of " + Names.DisplayName);
                    WriteBundleLine();
                    return;
                }
                ReadContent();
                AssetRules.OwnByRegistry(_added, RuneskaldOwners());
                AssetRules.OwnByBundles(_added, _bundleStems.SelectMany(kv => kv.Value.Select(s => new KeyValuePair<string, string>(s, BundleMod(kv.Key)))));
                WriteContentLines();
                ReadUsage();
                ReadRpcs();
                ReadPlayerData();
                SaveSeen();
                Logger.LogInfo("Asset view (world): " + _bundles.Count + " bundles, " + _added.Count + " content entries added by mods, read in " + watch.ElapsedMilliseconds + " ms");
            }
            catch (Exception e)
            {
                _assetsBroken = true;
                Logger.LogWarning("Asset view stopped: " + e);
            }
        }

        private string BundleMod(string bundleName)
        {
            BundleEntry b = _bundles.FirstOrDefault(x => x.Name == bundleName);
            return b != null ? b.Mod : null;
        }

        private static string SafeVersion()
        {
            try { return ReadGameVersion(); } catch (Exception) { return "?"; }
        }

        private void LoadVanilla()
        {
            if (_vanillaLoaded) return;
            _vanillaLoaded = true;
            Assembly me = typeof(GuardPlugin).Assembly;
            _vanillaName = AssetRules.PickVanilla(me.GetManifestResourceNames(), SafeVersion(), out _vanillaExact);
            if (_vanillaName == null) return;
            using (Stream s = me.GetManifestResourceStream(_vanillaName))
            using (var r = new StreamReader(s, Encoding.UTF8))
                _vanilla = AssetRules.ParseVanilla(r.ReadToEnd());
            if (!_vanillaExact)
                _log.WriteOnce("assets:vanillaold", RsTags.Info, "The game's own content list is for " + _vanillaName.Substring(8, _vanillaName.Length - 12)
                    + ", the game is " + SafeVersion() + ": content new in this game version may be counted as added by mods");
        }

        private bool IsVanilla(string kind, string name)
        {
            return _vanilla.Contains(AssetRules.VanillaKey(kind, name));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ReadContent()
        {
            var added = new List<ContentEntry>();
            var itemTokens = new List<KeyValuePair<string, string>>();
            var modItems = new HashSet<string>(StringComparer.Ordinal);
            ZNetScene scene = ZNetScene.instance;
            ObjectDB db = ObjectDB.instance;
            Localization loc = Localization.instance;
            var itemNames = new HashSet<string>(StringComparer.Ordinal);
            var issues = new List<Finding>();

            if (db != null)
            {
                foreach (GameObject go in db.m_items)
                {
                    if (go == null) continue;
                    itemNames.Add(go.name);
                    ItemDrop drop = go.GetComponent<ItemDrop>();
                    string token = drop != null && drop.m_itemData != null && drop.m_itemData.m_shared != null ? drop.m_itemData.m_shared.m_name : null;
                    itemTokens.Add(new KeyValuePair<string, string>(go.name, token));
                    if (IsVanilla("item", go.name)) continue;
                    modItems.Add(go.name);
                    var e = new ContentEntry { Kind = "item", Name = go.name, Hash = go.name.GetStableHashCode() };
                    if (drop != null && drop.m_itemData != null && drop.m_itemData.m_shared != null)
                    {
                        Sprite[] icons = drop.m_itemData.m_shared.m_icons;
                        if (icons == null || icons.Length == 0 || icons.Any(i => i == null)) e.Problems.Add("no icon");
                        if (loc != null && AssetRules.Untranslated(token, loc.Localize(token))) e.Problems.Add("untranslated");
                    }
                    added.Add(e);
                }
                foreach (Recipe r in db.m_recipes)
                {
                    if (r == null) continue;
                    bool vanilla = IsVanilla("recipe", r.name);
                    bool missing = r.m_resources != null && r.m_resources.Any(q => q == null || q.m_resItem == null);
                    if (vanilla && !(missing && !IsVanilla("badrecipe", r.name))) continue;
                    var e = new ContentEntry { Kind = "recipe", Name = r.name };
                    if (missing) e.Problems.Add("missing ingredient");
                    if (!vanilla && r.m_item == null) e.Problems.Add("makes nothing");
                    if (vanilla) e.Kind = "game recipe";
                    added.Add(e);
                }
                foreach (StatusEffect se in db.m_StatusEffects)
                {
                    if (se == null || IsVanilla("effect", se.name)) continue;
                    added.Add(new ContentEntry { Kind = "effect", Name = se.name });
                }
            }
            if (scene != null)
            {
                foreach (GameObject go in scene.m_prefabs.Concat(scene.m_nonNetViewPrefabs))
                {
                    if (go == null || IsVanilla("prefab", go.name) || itemNames.Contains(go.name)) continue;
                    Piece piece = go.GetComponent<Piece>();
                    var e = new ContentEntry { Kind = piece != null ? "piece" : "prefab", Name = go.name, Hash = go.name.GetStableHashCode() };
                    if (piece != null)
                    {
                        if (piece.m_icon == null) e.Problems.Add("no icon");
                        if (loc != null && AssetRules.Untranslated(piece.m_name, loc.Localize(piece.m_name))) e.Problems.Add("untranslated");
                        if (piece.m_resources != null && piece.m_resources.Any(q => q == null || q.m_resItem == null)) e.Problems.Add("missing ingredient");
                    }
                    added.Add(e);
                }
                foreach (string dup in AssetRules.DuplicateNames(scene.m_prefabs.Where(g => g != null).Select(g => g.name)))
                    issues.Add(new Finding { Key = "dupprefab:" + dup, Text = "Duplicate registration: the prefab name \"" + dup + "\" is added twice (two mods, or a mod and the game); the game uses only one of them" });
            }
            if (db != null)
                foreach (string dup in AssetRules.DuplicateNames(db.m_items.Where(g => g != null).Select(g => g.name)))
                    issues.Add(new Finding { Key = "dupitem:" + dup, Text = "Duplicate registration: the item \"" + dup + "\" is added twice (two mods, or a mod and the game); the game uses only one of them" });
            AddFindings(issues);
            _added = added;
            _tokenClashes = AssetRules.SharedTokens(itemTokens, modItems);
        }

        private List<KeyValuePair<string, List<string>>> _tokenClashes = new List<KeyValuePair<string, List<string>>>();

        // Runeskald's public, read-only list of the content registered through it, with the owning plugin GUID (Runeskald 1.1.4).
        // Found by type lookup (no dependency); without it, or when its members are not there, owners come from bundles only.
        private List<KeyValuePair<string, string>> RuneskaldOwners()
        {
            var list = new List<KeyValuePair<string, string>>();
            try
            {
                Assembly rs = FindAssembly("Runeskald");
                Type t = rs != null ? rs.GetType("Runeskald.Content.ContentModule", false) : null;
                PropertyInfo p = t != null ? t.GetProperty("Entries", BindingFlags.Public | BindingFlags.Static) : null;
                if (p == null) { if (rs != null) Logger.LogInfo("Runeskald content owners: this Runeskald has no ContentModule.Entries; owners come from bundles only"); return list; }
                FieldInfo owner = null, name = null;
                foreach (object o in (IEnumerable)p.GetValue(null, null))
                {
                    if (owner == null) { owner = o.GetType().GetField("Owner"); name = o.GetType().GetField("Name"); }
                    PluginInfo info;
                    string guid = owner.GetValue(o) as string, mod = guid != null && Chainloader.PluginInfos.TryGetValue(guid, out info) && info != null && info.Metadata != null ? info.Metadata.Name
                        : guid != null && guid.StartsWith("asm:", StringComparison.Ordinal) && guid != "asm:unknown" ? guid.Substring(4) : null;
                    list.Add(new KeyValuePair<string, string>(name.GetValue(o) as string, mod));
                }
            }
            catch (Exception ex) { Logger.LogInfo("Runeskald content owners not read (" + ex.GetType().Name + "); owners come from bundles only"); list.Clear(); }
            return list;
        }

        private void WriteContentLines()
        {
            int total = _added.Count(e => e.Kind != "game recipe"), known = _added.Count(e => e.Mod != null && e.Kind != "game recipe");
            string text;
            if (total == 0) text = "No content added by mods";
            else text = "Content added by mods: " + string.Join(", ", AssetRules.KindCounts(_added).ToArray())
                    + (known > 0 ? " - " + AssetRules.OwnerSummary(_added, 4) : "")
                    + (known == total ? "" : known == 0 ? "; which mod added it is not known (see activity.txt)" : "; " + (total - known) + " not named to a mod (see activity.txt)");
            WriteAssetsLine(text);
            _assetIssues.Clear();
            List<Finding> info;
            foreach (Finding f in AssetRules.ProblemLines(_added, out info))
            {
                _assetIssues.Add(f.Text);
                if (_log.WriteOnce(f.Key, RsTags.Alert, f.Text)) Logger.LogWarning(f.Text);
            }
            foreach (Finding f in info)
            {
                _assetIssues.Add(f.Text);
                if (_log.WriteOnce(f.Key, RsTags.Info, f.Text)) Logger.LogInfo(f.Text);
            }
            foreach (var t in _tokenClashes)
            {
                var mine = _added.Where(e => e.Kind == "item" && t.Value.Contains(e.Name)).ToList();
                var others = t.Value.Where(n => !mine.Any(e => e.Name == n)).ToList();
                string line = AssetRules.OwnerText(mine.Select(e => e.Mod).FirstOrDefault(m => m != null)) + ": " + string.Join(", ", mine.Select(e => e.Name).ToArray())
                    + (mine.Count == 1 ? " has" : " have") + " the same item name (\"" + t.Key + "\") as " + (others.Count > 0 ? string.Join(", ", others.ToArray()) : "each other")
                    + " - crafting and stacking can take the wrong item";
                _assetIssues.Add(line);
                if (_log.WriteOnce("token:" + t.Key, RsTags.Alert, line)) Logger.LogWarning(line);
            }
        }

        // ---------- in use, network, player data (activity.txt only) ----------

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ReadUsage()
        {
            _usageLines.Clear();
            var byName = _added.Where(e => e.Hash != 0).GroupBy(e => e.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var byHash = _added.Where(e => e.Hash != 0).GroupBy(e => e.Hash).ToDictionary(g => g.Key, g => g.First());
            var carried = new Dictionary<string, int>(StringComparer.Ordinal);
            var loaded = new Dictionary<string, int>(StringComparer.Ordinal);
            Player p = Player.m_localPlayer;
            if (p != null && p.GetInventory() != null)
            {
                foreach (ItemDrop.ItemData item in p.GetInventory().GetAllItems())
                {
                    string n = item != null && item.m_dropPrefab != null ? item.m_dropPrefab.name : null;
                    if (n != null && byName.ContainsKey(n)) { int c; carried[n] = (carried.TryGetValue(n, out c) ? c : 0) + 1; }
                }
            }
            ZNetScene scene = ZNetScene.instance;
            FieldInfo fi = scene != null ? typeof(ZNetScene).GetField("m_instances", BindingFlags.Instance | BindingFlags.NonPublic) : null;
            var instances = fi != null ? fi.GetValue(scene) as IDictionary : null;
            if (instances != null)
            {
                foreach (object key in instances.Keys)
                {
                    var zdo = key as ZDO;
                    ContentEntry e;
                    if (zdo == null || !byHash.TryGetValue(zdo.GetPrefab(), out e)) continue;
                    int c; loaded[e.Name] = (loaded.TryGetValue(e.Name, out c) ? c : 0) + 1;
                }
            }
            foreach (string n in carried.Keys.Concat(loaded.Keys).Distinct().OrderBy(n => n, StringComparer.Ordinal))
            {
                int c, l;
                carried.TryGetValue(n, out c);
                loaded.TryGetValue(n, out l);
                _usageLines.Add(n + " (" + AssetRules.OwnerText(byName[n].Mod) + "): " + c + " carried, " + l + " loaded around you");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ReadRpcs()
        {
            _rpcLines.Clear();
            ZRoutedRpc rpc = ZRoutedRpc.instance;
            FieldInfo fi = rpc != null ? typeof(ZRoutedRpc).GetField("m_functions", BindingFlags.Instance | BindingFlags.NonPublic) : null;
            var map = fi != null ? fi.GetValue(rpc) as IDictionary : null;
            if (map == null) return;
            var perMod = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (object method in map.Values)
            {
                Delegate d = FirstDelegate(method);
                if (d == null || d.Method == null) continue;
                Type dt = d.Method.DeclaringType;
                string mod = ModOfCode(dt != null ? dt.FullName : null, (dt != null ? dt.Assembly : d.Method.Module.Assembly).GetName().Name);
                if (mod == null) continue; // the game's own
                int c; perMod[mod] = (perMod.TryGetValue(mod, out c) ? c : 0) + 1;
            }
            foreach (var kv in perMod) _rpcLines.Add(kv.Key + ": " + AssetRules.Plural(kv.Value, "network message", "network messages"));
        }

        private static Delegate FirstDelegate(object o)
        {
            if (o == null) return null;
            for (Type t = o.GetType(); t != null && t != typeof(object); t = t.BaseType)
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (typeof(Delegate).IsAssignableFrom(f.FieldType)) return f.GetValue(o) as Delegate;
            return null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ReadPlayerData()
        {
            _playerDataLines.Clear();
            Player p = Player.m_localPlayer;
            if (p == null || p.m_customData == null) return;
            foreach (var g in p.m_customData.Keys.Where(k => k != null && k.IndexOf('/') > 0).GroupBy(k => k.Substring(0, k.IndexOf('/'))).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                _playerDataLines.Add(g.Key + ": " + AssetRules.Plural(g.Count(), "value", "values"));
        }

        // ---------- seen-content.txt ----------

        private string SeenPath()
        {
            return Path.Combine(Path.Combine(Paths.BepInExRootPath, Names.DataFolder), Names.SeenContentFile);
        }

        private void LoadSeen()
        {
            if (_seen != null) return;
            try { _seen = File.Exists(SeenPath()) ? AssetRules.ParseSeen(File.ReadAllText(SeenPath(), Encoding.UTF8)) : new Dictionary<int, SeenEntry>(); }
            catch (Exception) { _seen = new Dictionary<int, SeenEntry>(); }
        }

        private void SaveSeen()
        {
            LoadSeen();
            var versions = _mods.Values.GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.First().Version, StringComparer.Ordinal);
            string date = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!AssetRules.MergeSeen(_seen, _added.Where(e => e.Kind == "item" || e.Kind == "piece" || e.Kind == "prefab"), m => { string v; return versions.TryGetValue(m, out v) ? v : null; }, date)) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SeenPath()));
                File.WriteAllText(SeenPath(), AssetRules.FormatSeen(_seen.Values), new UTF8Encoding(false));
            }
            catch (Exception e) { Logger.LogWarning(Names.SeenContentFile + " not written: " + e.Message); }
        }

        // ---------- the game's own content list (made once per game version in a clean profile) ----------

        private bool DumpWanted()
        {
            return File.Exists(Path.Combine(Path.Combine(Paths.BepInExRootPath, Names.DataFolder), DumpTrigger));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void DumpVanilla()
        {
            var lines = new SortedSet<string>(StringComparer.Ordinal);
            ObjectDB db = ObjectDB.instance;
            ZNetScene scene = ZNetScene.instance;
            if (db == null || scene == null) return;
            foreach (GameObject go in db.m_items) if (go != null) lines.Add(AssetRules.VanillaKey("item", go.name));
            foreach (Recipe r in db.m_recipes)
            {
                if (r == null) continue;
                lines.Add(AssetRules.VanillaKey("recipe", r.name));
                if (r.m_resources != null && r.m_resources.Any(q => q == null || q.m_resItem == null)) lines.Add(AssetRules.VanillaKey("badrecipe", r.name));
            }
            foreach (StatusEffect se in db.m_StatusEffects) if (se != null) lines.Add(AssetRules.VanillaKey("effect", se.name));
            foreach (GameObject go in scene.m_prefabs.Concat(scene.m_nonNetViewPrefabs)) if (go != null) lines.Add(AssetRules.VanillaKey("prefab", go.name));
            var plugins = Chainloader.PluginInfos.Values.Where(i => i != null && i.Metadata != null).Select(i => i.Metadata.GUID).OrderBy(g => g, StringComparer.Ordinal).ToArray();
            string text = "# Valheim " + SafeVersion() + " own content, made " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                + " in a profile with only these plugins: " + string.Join(", ", plugins) + "\n" + string.Join("\n", lines.ToArray()) + "\n";
            string path = Path.Combine(Path.Combine(Paths.BepInExRootPath, Names.DataFolder), AssetRules.VanillaResource(SafeVersion()));
            File.WriteAllText(path, text, new UTF8Encoding(false));
            _log.Write(RsTags.Info, "Game content list written: " + lines.Count + " names to " + MakeRelative(path));
        }

        // ---------- activity.txt sections ----------

        private void AppendAssetSections(StringBuilder sb)
        {
            if (!_showAssets.Value) return;
            ActivityRules.Section(sb, "Asset bundles open", _bundles.Where(b => !b.Game).OrderBy(b => b.Mod ?? "~", StringComparer.OrdinalIgnoreCase).ThenBy(b => b.Name, StringComparer.Ordinal)
                .Select(b => (b.Mod ?? "owner unknown") + ": " + b.Name + (b.Source != null ? " (" + b.Source + ", " + AssetRules.Size(b.Size) + ")" : "")),
                "none from mods (" + _bundles.Count(b => b.Game) + " of the game's own)");
            ActivityRules.Section(sb, "Content added by mods" + (_vanillaName != null && !_vanillaExact ? " (game list " + _vanillaName + ")" : ""),
                _added.Where(e => e.Kind != "game recipe").GroupBy(e => AssetRules.OwnerText(e.Mod)).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.Key + ": " + string.Join(", ", g.GroupBy(e => e.Kind).OrderBy(k => k.Key, StringComparer.Ordinal)
                    .Select(k => AssetRules.Plural(k.Count(), k.Key, k.Key + "s") + " (" + string.Join(", ", k.Select(e => e.Name).OrderBy(n => n, StringComparer.Ordinal).Take(12).ToArray()) + (k.Count() > 12 ? ", ..." : "") + ")").ToArray())),
                _vanilla == null ? "not read yet (read 10 s after you enter a world)" : "none");
            ActivityRules.Section(sb, "Content problems", _assetIssues, "none found");
            ActivityRules.Section(sb, "Mod content in use (carried, loaded around you)", _usageLines, "none");
            ActivityRules.Section(sb, "Objects and items of removed mods", _removedLines, "none seen this session");
            ActivityRules.Section(sb, "Network messages added by mods", _rpcLines, "none read yet, or none");
            ActivityRules.Section(sb, "Values mods keep on your character (mod/key)", _playerDataLines, "none");
        }
    }
}
