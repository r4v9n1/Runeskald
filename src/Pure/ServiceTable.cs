using System;
using System.Collections.Generic;
using System.Text;

namespace Runeskald.Pure
{
    /// <summary>
    /// The rules of ModServices, free of the game and BepInEx so they are tested offline: service ids, one provider per id,
    /// version and type checks, the "why missing" texts and the callbacks that wait for a provider.
    /// </summary>
    internal sealed class ServiceTable
    {
        /// <summary>Longest id accepted, in characters.</summary>
        internal const int MaxIdLength = 200;

        internal sealed class Entry
        {
            public string Id;
            public object Service;
            public Type DeclaredType;
            public SemVer Version;
            public string Owner;
        }

        private sealed class Waiter
        {
            public string Id;
            public Type Wanted;
            public SemVer Minimum;
            public Action<object> Callback;
            public string Consumer;
        }

        private readonly object _lock = new object();
        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly List<Waiter> _waiters = new List<Waiter>();
        private readonly Dictionary<string, HashSet<string>> _consumers = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        /// <summary>
        /// Null when the id is well formed ("&lt;plugin GUID&gt;/&lt;name&gt;"), else the reason. The GUID part is returned in
        /// <paramref name="guid"/>.
        /// </summary>
        internal static string CheckId(string id, out string guid)
        {
            guid = null;
            if (string.IsNullOrEmpty(id)) return "the service id is empty";
            if (id.Length > MaxIdLength) return "the service id is longer than " + MaxIdLength + " characters";
            int slash = id.IndexOf('/');
            if (slash <= 0 || slash == id.Length - 1) return "the service id '" + id + "' must be '<your plugin GUID>/<name>'";
            for (int i = 0; i < id.Length; i++)
                if (char.IsWhiteSpace(id[i]) || char.IsControl(id[i])) return "the service id '" + id + "' contains a space or control character";
            guid = id.Substring(0, slash);
            return null;
        }

        /// <summary>
        /// Registers a provider. Returns null when accepted, else the reason it was refused (nothing is registered then).
        /// <paramref name="ownerCheck"/> is the caller's check that the GUID part belongs to the calling mod: null when it
        /// does, else the reason. Callbacks waiting for this id that now match are returned in <paramref name="ready"/>,
        /// to be run by the caller outside any lock.
        /// </summary>
        internal string Provide(string id, object service, Type declaredType, string version, string owner, Func<string, string> ownerCheck, List<KeyValuePair<Action<object>, string>> ready)
        {
            string guid;
            string bad = CheckId(id, out guid);
            if (bad != null) return bad;
            if (service == null) return "the service object for '" + id + "' is null";
            if (declaredType == null) declaredType = service.GetType();
            SemVer v;
            if (!SemVer.TryParse(version, out v)) return "the version '" + (version ?? "") + "' of '" + id + "' is not a version like 1.2.0";
            string notOwner = ownerCheck != null ? ownerCheck(guid) : null;
            if (notOwner != null) return notOwner;
            lock (_lock)
            {
                Entry existing;
                if (_entries.TryGetValue(id, out existing))
                    return "'" + id + "' is already provided by " + existing.Owner + " (one provider per id; the first one stays)";
                _entries[id] = new Entry { Id = id, Service = service, DeclaredType = declaredType, Version = v, Owner = owner ?? guid };
                for (int i = 0; i < _waiters.Count; i++)
                {
                    var w = _waiters[i];
                    if (!string.Equals(w.Id, id, StringComparison.Ordinal)) continue;
                    if (Mismatch(_entries[id], w.Wanted, w.Minimum) != null) continue;
                    if (ready != null) ready.Add(new KeyValuePair<Action<object>, string>(w.Callback, w.Consumer));
                    _waiters.RemoveAt(i);
                    i--;
                }
            }
            return null;
        }

        /// <summary>
        /// Looks a service up. Returns null and the service when the provider exists, has at least
        /// <paramref name="minimumVersion"/> and offers <paramref name="wanted"/>; else the reason, and
        /// <paramref name="installed"/> decides between "not installed" and "installed but not providing".
        /// </summary>
        internal string Find(string id, Type wanted, string minimumVersion, Func<string, bool> installed, string consumer, out object service)
        {
            service = null;
            string guid;
            string bad = CheckId(id, out guid);
            if (bad != null) return bad;
            SemVer min;
            if (!SemVer.TryParse(minimumVersion, out min)) return "the minimum version '" + (minimumVersion ?? "") + "' is not a version like 1.2.0";
            lock (_lock)
            {
                Note(id, consumer);
                Entry e;
                if (!_entries.TryGetValue(id, out e)) return Absent(id, guid, installed);
                string mismatch = Mismatch(e, wanted, min);
                if (mismatch != null) return mismatch;
                service = e.Service;
                return null;
            }
        }

        /// <summary>
        /// Runs <paramref name="callback"/> once when a matching provider exists: now (returned in <paramref name="ready"/>)
        /// or later from <see cref="Provide"/>. Returns null when accepted, else the reason (bad id or version).
        /// </summary>
        internal string WhenAvailable(string id, Type wanted, string minimumVersion, Action<object> callback, string consumer, List<KeyValuePair<Action<object>, string>> ready)
        {
            string guid;
            string bad = CheckId(id, out guid);
            if (bad != null) return bad;
            if (callback == null) return "the callback for '" + id + "' is null";
            SemVer min;
            if (!SemVer.TryParse(minimumVersion, out min)) return "the minimum version '" + (minimumVersion ?? "") + "' is not a version like 1.2.0";
            lock (_lock)
            {
                Note(id, consumer);
                Entry e;
                if (_entries.TryGetValue(id, out e) && Mismatch(e, wanted, min) == null)
                {
                    if (ready != null) ready.Add(new KeyValuePair<Action<object>, string>(callback, consumer));
                    return null;
                }
                _waiters.Add(new Waiter { Id = id, Wanted = wanted, Minimum = min, Callback = callback, Consumer = consumer });
            }
            return null;
        }

        /// <summary>Null when a provider exists for the id, else why not ("not installed", "installed but not providing").</summary>
        internal string WhyMissing(string id, Func<string, bool> installed)
        {
            string guid;
            string bad = CheckId(id, out guid);
            if (bad != null) return bad;
            lock (_lock) return _entries.ContainsKey(id) ? null : Absent(id, guid, installed);
        }

        /// <summary>The report text: providers with version, type and owner, then the mods that asked for each id.</summary>
        internal string Describe()
        {
            var sb = new StringBuilder();
            lock (_lock)
            {
                var ids = new List<string>(_entries.Keys);
                foreach (var id in _consumers.Keys) if (!_entries.ContainsKey(id)) ids.Add(id);
                ids.Sort(StringComparer.Ordinal);
                foreach (var id in ids)
                {
                    Entry e;
                    if (_entries.TryGetValue(id, out e))
                        sb.Append(id).Append(' ').Append(e.Version.ToString()).Append(", ").Append(TypeName(e.DeclaredType)).Append(", by ").Append(e.Owner);
                    else
                        sb.Append(id).Append(": no provider");
                    HashSet<string> users;
                    if (_consumers.TryGetValue(id, out users) && users.Count > 0)
                    {
                        var list = new List<string>(users);
                        list.Sort(StringComparer.Ordinal);
                        sb.Append("; asked for by ").Append(string.Join(", ", list.ToArray()));
                    }
                    int waiting = 0;
                    foreach (var w in _waiters) if (string.Equals(w.Id, id, StringComparison.Ordinal)) waiting++;
                    if (waiting > 0) sb.Append("; ").Append(waiting).Append(waiting == 1 ? " callback waits" : " callbacks wait");
                    sb.Append('\n');
                }
            }
            return sb.Length == 0 ? "No mod services." : sb.ToString().TrimEnd('\n');
        }

        internal int Count { get { lock (_lock) return _entries.Count; } }

        private void Note(string id, string consumer)
        {
            if (string.IsNullOrEmpty(consumer)) return;
            HashSet<string> set;
            if (!_consumers.TryGetValue(id, out set)) _consumers[id] = set = new HashSet<string>(StringComparer.Ordinal);
            if (set.Count < 64) set.Add(consumer);
        }

        private static string Absent(string id, string guid, Func<string, bool> installed)
        {
            bool isInstalled = installed != null && installed(guid);
            return isInstalled
                ? "'" + id + "': " + guid + " is installed but does not provide it (not yet, or not in this version)"
                : "'" + id + "': " + guid + " is not installed";
        }

        /// <summary>Null when the entry satisfies the request, else the reason.</summary>
        internal static string Mismatch(Entry e, Type wanted, SemVer minimum)
        {
            if (e.Version < minimum)
                return "'" + e.Id + "': version " + e.Version + " is older than the " + minimum + " you need (update " + e.Owner + ")";
            if (wanted == null || wanted == typeof(object) || wanted.IsAssignableFrom(e.DeclaredType)) return null;
            if (string.Equals(wanted.FullName, e.DeclaredType.FullName, StringComparison.Ordinal))
                return "'" + e.Id + "': type mismatch: " + e.Owner + " provides " + e.DeclaredType.FullName + " from " + AssemblyName(e.DeclaredType)
                    + ", you asked for the same name from " + AssemblyName(wanted) + " (both mods must use one contract DLL)";
            return "'" + e.Id + "': type mismatch: " + e.Owner + " provides " + TypeName(e.DeclaredType) + ", you asked for " + TypeName(wanted);
        }

        private static string AssemblyName(Type t)
        {
            return t.Assembly.GetName().Name;
        }

        /// <summary>A short readable type name: generic arguments shown by name, namespaces dropped.</summary>
        internal static string TypeName(Type t)
        {
            if (t == null) return "?";
            if (!t.IsGenericType) return t.Name;
            string name = t.Name;
            int tick = name.IndexOf('`');
            if (tick >= 0) name = name.Substring(0, tick);
            var args = t.GetGenericArguments();
            var parts = new string[args.Length];
            for (int i = 0; i < args.Length; i++) parts[i] = TypeName(args[i]);
            return name + "<" + string.Join(", ", parts) + ">";
        }
    }
}
