using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using Runeskald.Core;
using Runeskald.Pure;
using UnityEngine;

namespace Runeskald.Compat
{
    /// <summary>
    /// Runeskald's own support for mods built on Jotunn. Runeskald does not reference Jotunn: everything here
    /// reads Jotunn's public surface by name, only when Jotunn is loaded, and does nothing otherwise.
    /// <list type="bullet">
    /// <item>Lists Jotunn and the mods that depend on it, with the rule each one's NetworkCompatibility attribute asks Jotunn
    /// to enforce, for the hello (as NotChecked entries), the support report and the join log.</item>
    /// <item>Asks Jotunn's public ModCompatibility.IsModuleOnServer(string) when the server's Runeskald hello does not name a
    /// mod, so <see cref="ModCompat.ServerHas"/> also knows Jotunn mods on a server without Runeskald 1.2.0.</item>
    /// <item>On a join that Runeskald refused, shows Runeskald's own panel (its list and the Copy list button) first and
    /// Jotunn's compatibility window after the player presses OK; Jotunn's window is never lost and never changed.</item>
    /// </list>
    /// </summary>
    internal static class JotunnInterop
    {
        internal const string Guid = JotunnRules.JotunnGuid;
        private const string AttributeType = "Jotunn.Utils.NetworkCompatibilityAttribute";
        private const string CompatType = "Jotunn.Utils.ModCompatibility";
        private const string WindowType = "CompatibilityWindow";
        private const int MaxWaitFrames = 60;

        private static bool _resolved;
        private static PluginInfo _jotunn;
        private static MethodInfo _isModuleOnServer;
        private static Type _windowType;
        private static List<JotunnModFacts> _mods;
        private static GameObject _heldWindow;

        /// <summary>Whether Jotunn is loaded in this game.</summary>
        internal static bool Loaded { get { Resolve(); return _jotunn != null; } }

        /// <summary>Jotunn's version, null when it is not loaded.</summary>
        internal static SemVer? Version
        {
            get { Resolve(); return _jotunn == null ? (SemVer?)null : FromVersion(_jotunn.Metadata.Version); }
        }

        private static void Resolve()
        {
            if (_resolved) return;
            if (Chainloader.PluginInfos == null || Chainloader.PluginInfos.Count == 0) return; // too early: try again later
            _resolved = true;
            PluginInfo info;
            if (!Chainloader.PluginInfos.TryGetValue(Guid, out info) || info == null || info.Instance == null || info.Metadata == null) return;
            _jotunn = info;
            try
            {
                Assembly asm = info.Instance.GetType().Assembly;
                var compat = asm.GetType(CompatType, false);
                if (compat != null) _isModuleOnServer = compat.GetMethod("IsModuleOnServer", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
                _windowType = asm.GetType(WindowType, false);
                if (_isModuleOnServer == null || _isModuleOnServer.ReturnType != typeof(bool))
                {
                    _isModuleOnServer = null;
                    Log.Warn("Jotunn " + info.Metadata.Version + " found, but its ModCompatibility.IsModuleOnServer(string) was not: ServerHas answers from Runeskald's hello only.");
                }
                if (_windowType == null || !typeof(Component).IsAssignableFrom(_windowType))
                {
                    _windowType = null;
                    Log.Info("Jotunn " + info.Metadata.Version + ": its compatibility window type was not found; a refused join shows the screens as they come.");
                }
            }
            catch (Exception e) { Log.Warn("Reading Jotunn " + info.Metadata.Version + " failed: " + e.Message + ". Runeskald works on without its Jotunn support."); }
            Log.Info("Jotunn " + info.Metadata.Version + " found: Runeskald lists its mods, asks it about the server's mods, and shows its own join report first.");
        }

        /// <summary>The loaded mods that depend on Jotunn, with their NetworkCompatibility rule (empty when Jotunn is not loaded).</summary>
        internal static List<JotunnModFacts> Mods()
        {
            Resolve();
            if (_mods != null) return _mods;
            var list = new List<JotunnModFacts>();
            if (_jotunn == null) return list;
            foreach (var info in Chainloader.PluginInfos.Values)
            {
                if (info == null || info.Metadata == null || info.Instance == null || info == _jotunn || !DependsOnJotunn(info)) continue;
                var facts = new JotunnModFacts { Guid = info.Metadata.GUID, Name = info.Metadata.Name, Version = FromVersion(info.Metadata.Version) };
                ReadRule(info.Instance.GetType(), facts);
                list.Add(facts);
            }
            list.Sort((a, b) => string.CompareOrdinal(a.Guid, b.Guid));
            _mods = list;
            return list;
        }

        private static bool DependsOnJotunn(PluginInfo info)
        {
            if (info.Dependencies == null) return false;
            foreach (var d in info.Dependencies)
                if (d != null && string.Equals(d.DependencyGUID, Guid, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>Reads the mod's NetworkCompatibility attribute by its type name and property names.</summary>
        private static void ReadRule(Type pluginType, JotunnModFacts facts)
        {
            try
            {
                foreach (var a in pluginType.GetCustomAttributes(false))
                {
                    if (a == null || a.GetType().FullName != AttributeType) continue;
                    facts.Level = ReadEnum(a, "EnforceModOnClients");
                    facts.Strictness = ReadEnum(a, "EnforceSameVersion");
                    return;
                }
            }
            catch (Exception e) { Log.WarnOnce("jotunn-attr-" + facts.Guid, facts.Guid + ": its NetworkCompatibility attribute could not be read: " + e.Message); }
        }

        private static int? ReadEnum(object attribute, string property)
        {
            var p = attribute.GetType().GetProperty(property, BindingFlags.Public | BindingFlags.Instance);
            if (p == null) return null;
            var v = p.GetValue(attribute, null);
            return v == null ? (int?)null : Convert.ToInt32(v);
        }

        /// <summary>Hello entries for Jotunn and its mods, skipping ids already listed.</summary>
        internal static List<ModInfo> HelloEntries(ICollection<string> alreadyListed)
        {
            if (!Loaded) return new List<ModInfo>();
            return JotunnRules.HelloEntries(Version, Mods(), alreadyListed);
        }

        /// <summary>Jotunn's own answer whether the server has a mod; null when Jotunn or its method is not there.</summary>
        internal static bool? IsModuleOnServer(string guid)
        {
            Resolve();
            if (_isModuleOnServer == null || string.IsNullOrEmpty(guid)) return null;
            try { return (bool)_isModuleOnServer.Invoke(null, new object[] { guid }); }
            catch (Exception e)
            {
                Log.WarnOnce("jotunn-ismodule", "Jotunn's IsModuleOnServer failed: " + (e.InnerException ?? e).Message + ". ServerHas answers from Runeskald's hello only.");
                _isModuleOnServer = null;
                return null;
            }
        }

        /// <summary>
        /// After Jotunn's connect-error postfix: when Runeskald refused this join and Jotunn hid the game's panel for its own
        /// window, show the panel again (Runeskald's list and Copy list) and hold Jotunn's window until the player presses OK.
        /// </summary>
        internal static void PutRuneskaldReportFirst(FejdStartup screen)
        {
            if (screen == null || screen.m_connectionFailedPanel == null || !Loaded || _windowType == null) return;
            if (screen.m_connectionFailedPanel.activeSelf) return; // Jotunn did not take over: nothing to do
            var window = FindWindow();
            if (window == null) return;
            screen.m_connectionFailedPanel.SetActive(true);
            try { JoinErrorScreen.Update(screen, true); }
            catch (Exception e) { Log.WarnOnce("copy-button-error", "Copy list button failed: " + e.Message); }
            screen.StartCoroutine(HoldWindow(screen, window));
            Log.Info("Join refused: Runeskald's list is shown first; Jotunn's compatibility window follows when you press OK.");
        }

        private static GameObject FindWindow()
        {
            try
            {
                var all = UnityEngine.Object.FindObjectsByType(_windowType, FindObjectsSortMode.None);
                for (int i = all.Length - 1; i >= 0; i--)
                {
                    var c = all[i] as Component;
                    if (c != null && c.gameObject.activeInHierarchy) return c.gameObject;
                }
            }
            catch (Exception e) { Log.WarnOnce("jotunn-window", "Finding Jotunn's compatibility window failed: " + e.Message); }
            return null;
        }

        /// <summary>Waits until Jotunn finished laying out its window (it grows from scale zero), then hides it until OK.</summary>
        private static IEnumerator HoldWindow(FejdStartup screen, GameObject window)
        {
            for (int frame = 0; frame < MaxWaitFrames && window != null && window.transform.localScale == Vector3.zero; frame++)
                yield return null;
            if (window == null) yield break;
            // The player already closed Runeskald's panel: leave Jotunn's window showing.
            if (screen == null || screen.m_connectionFailedPanel == null || !screen.m_connectionFailedPanel.activeSelf) yield break;
            window.SetActive(false);
            _heldWindow = window;
        }

        /// <summary>Postfix of FejdStartup.OnConnectionFailedOk: shows Jotunn's held window once the player closed Runeskald's panel.</summary>
        internal static void ShowHeldWindow()
        {
            var w = _heldWindow;
            _heldWindow = null;
            if (w != null) w.SetActive(true);
        }

        private static SemVer FromVersion(System.Version v)
        {
            return v == null ? new SemVer(0, 0, 0) : new SemVer(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));
        }
    }
}
