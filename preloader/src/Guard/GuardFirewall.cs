using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using HarmonyLib.Public.Patching;
using RuneskaldPreloader.Shared;
using UnityEngine;
using HLogger = HarmonyLib.Tools.Logger;

namespace RuneskaldPreloader.Guard
{
    /// <summary>
    /// Error firewall (P4, patch doors). At the main menu every prefix, postfix and finalizer that a mod (not Runeskald, not
    /// this plugin) put on a game method is marked with HarmonyX's own wrapTryCatch and the method is rebuilt, a few per
    /// frame. A wrapped patch that throws no longer stops the game method: HarmonyX catches it and writes its
    /// "Error while running" line. Those lines are counted per door (one mod on one game method); a door that keeps failing
    /// is opened: that mod's patches are removed from that method until the game restarts. Proven in the game by spike PF1.
    /// </summary>
    public sealed partial class GuardPlugin
    {
        private const int WrapMethodsPerFrame = 8;
        private const int FirewallQueueCap = 2000;

        private sealed class PatchRef : FirewallCandidate
        {
            public MethodBase Original;
            public Assembly Assembly;
        }

        private sealed class DoorState
        {
            public readonly FirewallDoor Count = new FirewallDoor();
            public string Mod;
            public string Target;          // short "Type.Method", or "several game methods"
            public List<MethodBase> Originals;
            public Assembly Assembly;
            public bool Unpatched;
            /// <summary>Set when several mods carry the failing patch's name: counted, never switched off.</summary>
            public List<string> Unsure;
        }

        private Harmony _fwHarmony;
        private readonly ConcurrentQueue<KeyValuePair<double, string>> _fwQueue = new ConcurrentQueue<KeyValuePair<double, string>>();
        private readonly Stopwatch _fwClock = Stopwatch.StartNew();
        private readonly Dictionary<string, List<PatchRef>> _fwByName = new Dictionary<string, List<PatchRef>>(StringComparer.Ordinal);
        private readonly Dictionary<string, DoorState> _fwDoors = new Dictionary<string, DoorState>(StringComparer.Ordinal);
        private readonly HashSet<string> _fwMods = new HashSet<string>(StringComparer.Ordinal);
        private int _fwWrapped, _fwMethods, _fwFailed, _fwLateWrapped, _fwUnmapped, _fwDroppedLines;
        private double _fwPassMs;
        private int _fwPassFrames;
        private bool _fwPassRunning, _fwMenuPassDone, _fwBroken, _fwCannotCount;

        private void FirewallAwake()
        {
            if (!_contain.Value) return;
            try
            {
                _fwHarmony = new Harmony(Names.Guid + ".firewall");
                if ((HLogger.ChannelFilter & HLogger.LogChannel.Error) == 0)
                {
                    _fwCannotCount = true;
                    Logger.LogInfo("Firewall: Harmony's Error channel is filtered out in this setup, so failing patches are caught but not counted, and no patch is switched off.");
                }
                HLogger.MessageReceived += OnHarmonyMessage;
            }
            catch (Exception e) { _fwBroken = true; Logger.LogWarning("Firewall not available in this setup: " + e.Message); }
        }

        // Any thread: keep it to a queue add.
        private void OnHarmonyMessage(object sender, HLogger.LogEventArgs e)
        {
            if ((e.LogChannel & HLogger.LogChannel.Error) == 0 || e.Message == null || !e.Message.StartsWith(FirewallRules.ErrorPrefix, StringComparison.Ordinal)) return;
            if (_fwQueue.Count >= FirewallQueueCap) { _fwDroppedLines++; return; }
            _fwQueue.Enqueue(new KeyValuePair<double, string>(_fwClock.Elapsed.TotalSeconds, e.Message));
        }

        /// <summary>Called by the stage check: wraps at the main menu, and wraps again whatever mods patched later once the player is in the world.</summary>
        private void FirewallStage(string stage)
        {
            if (!_contain.Value || _fwBroken || _fwPassRunning) return;
            if (stage == "Main menu" && !_fwMenuPassDone) StartCoroutine(WrapPass(true));
            else if (stage == "In world" && _fwMenuPassDone) StartCoroutine(WrapPass(false));
        }

        private IEnumerator WrapPass(bool menu)
        {
            _fwPassRunning = true;
            List<MethodBase> originals;
            try { originals = Harmony.GetAllPatchedMethods().ToList(); }
            catch (Exception e) { _fwBroken = true; _fwPassRunning = false; Logger.LogWarning("Firewall: patched methods cannot be read: " + e.Message); yield break; }
            var watch = new Stopwatch();
            int frames = 0, wrappedHere = 0;
            for (int i = 0; i < originals.Count; i++)
            {
                if (i > 0 && i % WrapMethodsPerFrame == 0)
                {
                    frames++;
                    yield return null;
                    while (ReadStageSafe() == "Joining a world") yield return null; // never rebuild while a world loads
                }
                watch.Start();
                try { wrappedHere += WrapOne(originals[i]); }
                catch (Exception e)
                {
                    _fwFailed++;
                    if (_fwFailed <= 3) Logger.LogWarning("Firewall: " + PatchWalk.Describe(originals[i]) + " could not be wrapped: " + e.Message);
                }
                watch.Stop();
            }
            if (menu)
            {
                _fwMenuPassDone = true;
                _fwPassMs = watch.Elapsed.TotalMilliseconds;
                _fwPassFrames = frames + 1;
                Logger.LogInfo("Firewall: " + _fwWrapped + " patches of " + _fwMods.Count + " mods wrapped on " + _fwMethods + " game methods in " + _fwPassMs.ToString("0") + " ms over " + _fwPassFrames + " frames"
                    + (_fwFailed > 0 ? "; " + _fwFailed + " methods could not be wrapped" : ""));
            }
            else
            {
                _fwLateWrapped += wrappedHere;
                if (wrappedHere > 0) Logger.LogInfo("Firewall: " + wrappedHere + " patches added after the main menu wrapped");
            }
            _fwPassRunning = false;
        }

        private static string ReadStageSafe()
        {
            try { return ReadStage(); } catch (Exception) { return ""; }
        }

        /// <summary>Marks the mod patches on one game method with wrapTryCatch and rebuilds it; returns how many were marked.</summary>
        private int WrapOne(MethodBase original)
        {
            PatchInfo info = PatchManager.ToPatchInfo(original);
            if (info == null) return 0;
            string originalName = original.DeclaringType != null ? original.DeclaringType.FullName + "::" + original.Name : original.Name;
            int changed = 0;
            info.prefixes = Rewrap(info.prefixes, original, originalName, ref changed);
            info.postfixes = Rewrap(info.postfixes, original, originalName, ref changed);
            info.finalizers = Rewrap(info.finalizers, original, originalName, ref changed);
            if (changed == 0) return 0;
            _fwHarmony.Unpatch(original, HarmonyPatchType.All, Names.Guid + ".firewall.none"); // removes nothing; rebuilds the method with the marked patches
            _fwWrapped += changed;
            _fwMethods++;
            return changed;
        }

        private Patch[] Rewrap(Patch[] list, MethodBase original, string originalName, ref int changed)
        {
            if (list == null || list.Length == 0) return list;
            Patch[] copy = null;
            for (int i = 0; i < list.Length; i++)
            {
                Patch p = list[i];
                if (p == null || p.wrapTryCatch) continue;
                MethodInfo m = p.PatchMethod;
                if (m == null) continue;
                Type dt = m.DeclaringType;
                Assembly asm = dt != null ? dt.Assembly : m.Module.Assembly;
                string mod = WrappableMod(asm, dt);
                if (mod == null) continue;
                if (copy == null) copy = (Patch[])list.Clone();
                copy[i] = new Patch(m, p.index, p.owner, p.priority, p.before, p.after, p.debug, true);
                changed++;
                _fwMods.Add(mod);
                var r = new PatchRef { Original = original, OriginalName = originalName, Assembly = asm, Mod = mod, TypeFullName = dt != null ? dt.FullName : null, Method = m.Name };
                foreach (string name in FirewallRules.NamesOf(dt != null ? dt.FullName : null, dt != null ? dt.Name : null, m.Name))
                {
                    List<PatchRef> refs;
                    if (!_fwByName.TryGetValue(name, out refs)) _fwByName[name] = refs = new List<PatchRef>();
                    refs.Add(r);
                }
            }
            return copy ?? list;
        }

        /// <summary>The mod a patch belongs to when the firewall may wrap it: a loaded mod's DLL, never Runeskald, never this plugin.</summary>
        private string WrappableMod(Assembly asm, Type declaring)
        {
            if (asm == null || asm == typeof(GuardPlugin).Assembly) return null;
            string asmName = asm.GetName().Name;
            if (string.Equals(asmName, "Runeskald", StringComparison.OrdinalIgnoreCase)) return null;
            if (!_asmToMod.ContainsKey(asmName)) return null; // not a mod's own DLL (BepInEx, a shared library)
            return ModOfCode(declaring != null ? declaring.FullName : null, asmName);
        }

        /// <summary>Main thread, once a second: count the caught errors per door and open a door that keeps failing.</summary>
        private void FirewallTick()
        {
            if (_fwHarmony == null) return;
            KeyValuePair<double, string> item;
            int n = 0;
            while (n++ < EventsPerTick && _fwQueue.TryDequeue(out item))
            {
                DoorState door = DoorFor(item.Value);
                if (door == null) { _fwUnmapped++; continue; }
                if (door.Count.Add(item.Key) && _fwCannotCount == false)
                    _log.Write(RsTags.Breaker, door.Unsure != null
                        ? FirewallRules.UnsureLine(door.Unsure, door.Target, door.Count.Errors)
                        : FirewallRules.BreakerLine(ModLabel(door.Mod), door.Target, door.Count.Errors, door.Count.OpenedByBurst));
            }
            if (ReadStageSafe() == "Joining a world") return; // removing patches waits until the world has loaded
            foreach (DoorState d in _fwDoors.Values)
            {
                if (!d.Count.Open || d.Unpatched || d.Unsure != null) continue;
                d.Unpatched = true;
                int removed = 0;
                foreach (MethodBase original in d.Originals)
                {
                    foreach (MethodInfo pm in PatchWalk.PatchMethodsOf(original).Distinct().ToList())
                    {
                        Type dt = pm.DeclaringType;
                        if ((dt != null ? dt.Assembly : pm.Module.Assembly) != d.Assembly) continue;
                        try { _fwHarmony.Unpatch(original, pm); removed++; }
                        catch (Exception e) { Logger.LogWarning("Firewall: " + d.Mod + "'s patch " + pm.Name + " on " + PatchWalk.Describe(original) + " could not be removed: " + e.Message); }
                    }
                }
                Logger.LogInfo("Firewall: " + removed + " patch(es) of " + d.Mod + " removed from " + d.Target + " after " + d.Count.Errors + " caught errors");
            }
        }

        private DoorState DoorFor(string message)
        {
            string patch = FirewallRules.PatchOf(message);
            List<PatchRef> refs;
            if (patch == null || !_fwByName.TryGetValue(patch, out refs) || refs.Count == 0) return null;
            string originalName = FirewallRules.OriginalOf(message);
            List<PatchRef> pick = FirewallRules.Pick(refs, patch, originalName);
            PatchRef first = pick[0];
            List<string> mods = FirewallRules.ModsOf(pick);
            bool unsure = mods.Count > 1 || pick.Any(r => r.Assembly != first.Assembly);
            List<MethodBase> originals = pick.Select(r => r.Original).Distinct().ToList();
            string key = (unsure ? string.Join(" or ", mods.ToArray()) : first.Assembly.FullName) + "|" + string.Join("|", originals.Select(o => o.DeclaringType + "::" + o.Name).OrderBy(s => s, StringComparer.Ordinal).ToArray());
            DoorState door;
            if (!_fwDoors.TryGetValue(key, out door))
            {
                door = new DoorState
                {
                    Mod = unsure ? string.Join(" or ", mods.ToArray()) : first.Mod,
                    Assembly = first.Assembly,
                    Unsure = unsure ? mods : null,
                    Originals = originals,
                    Target = originals.Count == 1 ? FirewallRules.Short(first.OriginalName) : originals.Count + " game methods"
                };
                _fwDoors[key] = door;
            }
            return door;
        }

        private string ModLabel(string modName)
        {
            ModState m = _mods.Values.FirstOrDefault(x => x.Name == modName);
            return m != null ? m.Name + " " + m.Version : modName;
        }

        /// <summary>Lines for activity.txt.</summary>
        private IEnumerable<string> FirewallLines()
        {
            if (!_contain.Value) { yield return "off ([Firewall] Contain = false): errors are reported only"; yield break; }
            if (_fwBroken) { yield return "not available in this setup (see the BepInEx log)"; yield break; }
            if (!_fwMenuPassDone) { yield return "not started yet (it starts at the main menu)"; yield break; }
            yield return _fwWrapped + " patches of " + _fwMods.Count + " mods are wrapped on " + _fwMethods + " game methods (" + _fwPassMs.ToString("0") + " ms at the main menu, spread over "
                + _fwPassFrames + " frames)" + (_fwLateWrapped > 0 ? "; " + _fwLateWrapped + " added later were wrapped in the world" : "") + (_fwFailed > 0 ? "; " + _fwFailed + " game methods could not be wrapped" : "");
            if (_fwCannotCount) yield return "Harmony's Error channel is filtered out here: failing patches are caught but not counted or switched off";
            foreach (DoorState d in _fwDoors.Values.OrderBy(x => x.Mod, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Target, StringComparer.Ordinal))
                yield return d.Mod + " on " + d.Target + ": " + d.Count.Errors + (d.Count.Errors == 1 ? " error caught" : " errors caught")
                    + (d.Unsure != null ? ", still on: several mods carry this patch and the error does not say whose copy failed" : d.Count.Open ? (d.Unpatched ? ", switched off until restart" : ", to be switched off once the world has loaded") : ", still on");
            if (_fwUnmapped > 0) yield return _fwUnmapped + " caught errors could not be matched to a mod's patch (patches not wrapped by the firewall)";
            if (_fwDroppedLines > 0) yield return _fwDroppedLines + " error lines were not counted (more than " + FirewallQueueCap + " waiting at once)";
        }
    }
}
