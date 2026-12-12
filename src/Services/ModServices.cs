using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Bootstrap;
using Runeskald.Core;
using Runeskald.Pure;

namespace Runeskald.Services
{
    /// <summary>
    /// Typed APIs between mods without a hard reference to each other's DLL. A mod offers a service under
    /// "&lt;its plugin GUID&gt;/&lt;name&gt;" with a version; other mods look it up by that id, with the lowest version they
    /// accept. The service can be a .NET delegate such as <c>Func&lt;Player, int&gt;</c> (no shared DLL needed) or an
    /// interface from a small contract DLL that both mods reference.
    /// <para>One provider per id; the first stays. A type mismatch is refused with a clear line, never cast. Local to this
    /// game process only: nothing is sent over the network, and a dedicated server has its own services.</para>
    /// <example><code>
    /// // provider, in Awake
    /// ModServices.Provide("my.guid/level", new Func&lt;Player, int&gt;(GetLevel), "1.2.0");
    /// // consumer, in Awake: runs now or as soon as the provider registers (mods load in any order)
    /// ModServices.WhenAvailable&lt;Func&lt;Player, int&gt;&gt;("my.guid/level", "1.0.0", f =&gt; _level = f);
    /// // later, if it never came
    /// if (_level == null) Logger.LogInfo(ModServices.WhyMissing("my.guid/level"));
    /// </code></example>
    /// </summary>
    public static class ModServices
    {
        private static readonly ServiceTable Table = new ServiceTable();
        private static bool _sectionAdded;

        /// <summary>
        /// Offers <paramref name="service"/> under <paramref name="id"/> ("&lt;your plugin GUID&gt;/&lt;name&gt;") with
        /// <paramref name="version"/> (like "1.2.0"). Consumers ask for type <typeparamref name="T"/> or a type it implements.
        /// Returns false, with one warning in the log naming the reason, when the id is not yours, is already provided, or
        /// the version is not a version. Waiting <see cref="WhenAvailable{T}"/> callbacks that match run before it returns.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool Provide<T>(string id, T service, string version) where T : class
        {
            Assembly caller = Assembly.GetCallingAssembly();
            var ready = new List<KeyValuePair<Action<object>, string>>();
            string refused = Table.Provide(id, service, typeof(T), version, OwnerName(id), guid => OwnerCheck(guid, caller), ready);
            EnsureSection();
            if (refused != null)
            {
                Log.Warn("ModServices: " + Name(caller) + " could not provide a service: " + refused + ".");
                return false;
            }
            Log.Debug("ModServices: " + id + " " + version + " provided by " + Name(caller) + ".");
            Run(ready, id);
            return true;
        }

        /// <summary>
        /// Gets the service <paramref name="id"/> when its provider is loaded, has at least <paramref name="minimumVersion"/>
        /// and offers <typeparamref name="T"/>. False otherwise; <see cref="WhyMissing{T}"/> says why. Logs nothing.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool TryGet<T>(string id, string minimumVersion, out T service) where T : class
        {
            Assembly caller = Assembly.GetCallingAssembly();
            object found;
            string why = Table.Find(id, typeof(T), minimumVersion, Installed, Name(caller), out found);
            EnsureSection();
            service = why == null ? found as T : null;
            return service != null;
        }

        /// <summary>
        /// Runs <paramref name="callback"/> once with the service: at once when a matching provider is already there, else
        /// as soon as one registers (a provider that loads after you). It never runs when no matching provider comes; use
        /// <see cref="WhyMissing{T}"/> to tell the player why. A callback that throws is logged with your mod's name and
        /// stops nothing else. Returns false (with one warning) when the id, version or callback is not valid.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool WhenAvailable<T>(string id, string minimumVersion, Action<T> callback) where T : class
        {
            Assembly caller = Assembly.GetCallingAssembly();
            if (callback == null)
            {
                Log.Warn("ModServices: " + Name(caller) + " asked for '" + id + "' with no callback.");
                return false;
            }
            Action<T> original = callback;
            Action<object> wrapped = o =>
            {
                try { original(o as T); }
                catch (Exception e) { SafeEvents.Report(original, "ModServices.WhenAvailable(" + id + ")", e); }
            };
            var ready = new List<KeyValuePair<Action<object>, string>>();
            string refused = Table.WhenAvailable(id, typeof(T), minimumVersion, wrapped, Name(caller), ready);
            EnsureSection();
            if (refused != null)
            {
                Log.Warn("ModServices: " + Name(caller) + " asked for a service: " + refused + ".");
                return false;
            }
            if (ready.Count > 0)
            {
                object found;
                Table.Find(id, typeof(T), minimumVersion, Installed, null, out found);
                foreach (var r in ready) r.Key(found);
            }
            return true;
        }

        /// <summary>
        /// Null when a provider of <paramref name="id"/> is loaded; else one line: "... is not installed" or "... is installed
        /// but does not provide it". It does not check versions or types: <see cref="WhyMissing{T}"/> does.
        /// </summary>
        public static string WhyMissing(string id)
        {
            return Table.WhyMissing(id, Installed);
        }

        /// <summary>
        /// Null when <see cref="TryGet{T}"/> with the same arguments would succeed; else one line with the reason: not
        /// installed, installed but not providing, a version older than <paramref name="minimumVersion"/>, or a type
        /// mismatch (the same interface name from two different DLLs included).
        /// </summary>
        public static string WhyMissing<T>(string id, string minimumVersion) where T : class
        {
            object found;
            return Table.Find(id, typeof(T), minimumVersion, Installed, null, out found);
        }

        private static void Run(List<KeyValuePair<Action<object>, string>> ready, string id)
        {
            if (ready.Count == 0) return;
            object service;
            // Each waiter's own type and version were checked by the table; it hands the one service object to all.
            Table.Find(id, null, "0.0.0", Installed, null, out service);
            foreach (var r in ready) r.Key(service);
        }

        private static bool Installed(string guid)
        {
            var infos = Chainloader.PluginInfos;
            return infos != null && infos.ContainsKey(guid);
        }

        /// <summary>Null when the GUID is the calling mod's own plugin, else the reason.</summary>
        private static string OwnerCheck(string guid, Assembly caller)
        {
            var infos = Chainloader.PluginInfos;
            PluginInfo info;
            if (infos == null || !infos.TryGetValue(guid, out info) || info == null)
                return "the id must start with your own plugin GUID, and no plugin '" + guid + "' is loaded";
            string mine = SafeLocation(caller);
            string theirs = info.Location;
            if (!string.IsNullOrEmpty(mine) && !string.IsNullOrEmpty(theirs) && !SamePath(mine, theirs))
                return "the id must start with your own plugin GUID; '" + guid + "' is another mod (" + Path.GetFileName(theirs) + ")";
            return null;
        }

        private static string OwnerName(string id)
        {
            string guid;
            if (ServiceTable.CheckId(id, out guid) != null) return id ?? "";
            var infos = Chainloader.PluginInfos;
            PluginInfo info;
            if (infos != null && infos.TryGetValue(guid, out info) && info != null && info.Metadata != null && !string.IsNullOrEmpty(info.Metadata.Name))
                return info.Metadata.Name + " (" + guid + ")";
            return guid;
        }

        private static string SafeLocation(Assembly a)
        {
            try { return a == null ? null : a.Location; }
            catch (Exception) { return null; }
        }

        private static bool SamePath(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        }

        private static string Name(Assembly a)
        {
            return a == null ? "unknown" : a.GetName().Name;
        }

        /// <summary>The "Mod services" report section exists only once a mod has used ModServices.</summary>
        private static void EnsureSection()
        {
            if (_sectionAdded) return;
            _sectionAdded = true;
            RuneskaldReport.AddSection("Mod services", Table.Describe);
        }
    }
}
