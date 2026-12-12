using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using RuneskaldPreloader.Shared;
using UnityEngine;

namespace RuneskaldPreloader.Guard
{
    /// <summary>
    /// The live feed: every 2 s in the world it compares what mods have around the player, in the inventory, on the
    /// character and in Harmony with the look before, and writes the differences to live.txt for the window's Live page.
    /// Read only, no patches; it reads the same game lists as activity.txt. Nothing goes to runeskald.log.
    /// </summary>
    public sealed partial class GuardPlugin
    {
        private const float LiveEvery = 2f;
        private const float LivePatchEvery = 10f;

        private ConfigEntry<bool> _liveFeed;
        private string _livePath;
        private bool _liveBroken, _liveReady;
        private float _liveAt, _livePatchAt;
        private Dictionary<string, LiveObject> _liveObjects;
        private Dictionary<string, int> _liveItems;
        private Dictionary<string, string> _liveData;
        private HashSet<string> _livePatches;
        private int _livePatchedCount = -1;
        private float _livePx, _livePz;
        private FieldInfo _liveInstances;

        private void LiveAwake()
        {
            _liveFeed = Config.Bind("Checks", "LiveFeed", true, "While you play, note what mods do around you every 2 s: mod objects built, removed or changing owner, mod items gained or used, values mods set on your character, patches added during play and new clashes. Read only; written to " + Names.DataFolder + "/" + LiveRules.File + " for the window's Live page (key 2), never to runeskald.log.");
            try
            {
                string folder = Path.Combine(Paths.BepInExRootPath, Names.DataFolder);
                Directory.CreateDirectory(folder);
                _livePath = Path.Combine(folder, LiveRules.File);
                File.WriteAllText(_livePath, "", new UTF8Encoding(false)); // a new session starts an empty feed
            }
            catch (Exception e) { _liveBroken = true; Logger.LogWarning("Live feed off: " + e.Message); }
        }

        private void LiveTick()
        {
            if (_liveBroken || _liveFeed == null || !_liveFeed.Value) return;
            if (_stage != "In world")
            {
                if (_liveReady)
                {
                    _liveReady = false;
                    LiveWrite(new List<LiveEvent> { new LiveEvent { Kind = "INFO", Mod = "", Text = "left the world" } });
                }
                return;
            }
            float now = Time.realtimeSinceStartup;
            // Start after the world walk (10 s after spawning) has listed the mods' content, so the first look is complete.
            if (now < _liveAt || ((_showAssets.Value || _showActivity.Value) && now < _walkAt + 1f)) return;
            _liveAt = now + LiveEvery;
            try { LiveRead(now); }
            catch (Exception e) { _liveBroken = true; Logger.LogWarning("Live feed stopped: " + e.Message); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void LiveRead(float now)
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            Vector3 pos = p.transform.position;
            var byName = _added.Where(e => e.Hash != 0).GroupBy(e => e.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var byHash = _added.Where(e => e.Hash != 0).GroupBy(e => e.Hash).ToDictionary(g => g.Key, g => g.First());
            long me = ZDOMan.GetSessionID();

            var objects = new Dictionary<string, LiveObject>(StringComparer.Ordinal);
            if (byHash.Count > 0)
            {
                if (_liveInstances == null) _liveInstances = typeof(ZNetScene).GetField("m_instances", BindingFlags.Instance | BindingFlags.NonPublic);
                var instances = ZNetScene.instance != null && _liveInstances != null ? _liveInstances.GetValue(ZNetScene.instance) as IDictionary : null;
                if (instances != null)
                {
                    foreach (object key in instances.Keys)
                    {
                        var zdo = key as ZDO;
                        ContentEntry e;
                        if (zdo == null || !byHash.TryGetValue(zdo.GetPrefab(), out e)) continue;
                        Vector3 at = zdo.GetPosition();
                        objects[zdo.m_uid.UserID + ":" + zdo.m_uid.ID] = new LiveObject
                        {
                            Name = e.Name, Mod = AssetRules.OwnerText(e.Mod), Kind = e.Kind == "piece" || e.Kind == "item" ? e.Kind : "prefab",
                            Owner = zdo.GetOwner(), X = at.x, Z = at.z, CreatedHere = zdo.m_uid.UserID == me,
                        };
                    }
                }
            }

            var items = new Dictionary<string, int>(StringComparer.Ordinal);
            if (p.GetInventory() != null)
                foreach (ItemDrop.ItemData item in p.GetInventory().GetAllItems())
                {
                    string n = item != null && item.m_dropPrefab != null ? item.m_dropPrefab.name : null;
                    if (n == null || !byName.ContainsKey(n)) continue;
                    int c; items[n] = (items.TryGetValue(n, out c) ? c : 0) + item.m_stack;
                }

            var data = new Dictionary<string, string>(StringComparer.Ordinal);
            if (p.m_customData != null)
                foreach (var kv in p.m_customData) if (kv.Key != null && kv.Key.IndexOf('/') > 0) data[kv.Key] = kv.Value;

            HashSet<string> patches = _livePatches;
            if (now >= _livePatchAt || patches == null)
            {
                _livePatchAt = now + LivePatchEvery;
                int count = Harmony.GetAllPatchedMethods().Count();
                if (count != _livePatchedCount || patches == null)
                {
                    _livePatchedCount = count;
                    patches = new HashSet<string>(StringComparer.Ordinal);
                    foreach (PatchRecord r in PatchWalk.Read())
                    {
                        if (r.Owner != null && r.Owner.StartsWith(Names.Guid, StringComparison.Ordinal)) continue; // the firewall's own wrappers
                        string mod = ModOf(r);
                        if (mod != null) patches.Add(r.Target + "|" + mod);
                    }
                }
            }

            float moved = (float)Math.Sqrt((pos.x - _livePx) * (pos.x - _livePx) + (pos.z - _livePz) * (pos.z - _livePz));
            if (!_liveReady)
            {
                _liveReady = true;
                LiveWrite(new List<LiveEvent> { new LiveEvent { Kind = "INFO", Mod = "", Text = "in the world: watching " + LiveRules.Plural(objects.Count, "mod object", "mod objects") + " around you, " + LiveRules.Plural(items.Values.Sum(), "mod item", "mod items") + " you carry, " + LiveRules.Plural(data.Count, "mod value", "mod values") + " on your character" } });
            }
            else
            {
                Func<string, string> modOf = n => { ContentEntry e; return byName.TryGetValue(n, out e) ? AssetRules.OwnerText(e.Mod) : ""; };
                var events = new List<LiveEvent>();
                events.AddRange(LiveRules.Objects(_liveObjects, objects, pos.x, pos.z, moved, me));
                events.AddRange(LiveRules.Items(_liveItems, items, modOf));
                events.AddRange(LiveRules.Data(_liveData, data));
                if (!ReferenceEquals(patches, _livePatches)) events.AddRange(LiveRules.Patches(_livePatches, patches));
                if (events.Count > 0) LiveWrite(events);
            }
            _liveObjects = objects;
            _liveItems = items;
            _liveData = data;
            _livePatches = patches;
            _livePx = pos.x;
            _livePz = pos.z;
        }

        private void LiveWrite(List<LiveEvent> events)
        {
            try
            {
                var sb = new StringBuilder();
                DateTime time = DateTime.Now;
                foreach (LiveEvent e in events) sb.Append(LiveRules.Line(time, e)).Append('\n');
                var info = new FileInfo(_livePath);
                if (info.Exists && info.Length > LiveRules.MaxFileBytes) File.WriteAllText(_livePath, "", new UTF8Encoding(false));
                File.AppendAllText(_livePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
