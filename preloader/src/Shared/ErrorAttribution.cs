using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace RuneskaldPreloader.Shared
{
    internal enum LoaderOutcome
    {
        None,
        /// <summary>The mod did not load (error, missing or failed dependency, incompatible mod).</summary>
        Failed,
        /// <summary>A second copy of a mod that is loaded from another folder.</summary>
        Duplicate,
        /// <summary>The mod is made for another program (for example only the dedicated server).</summary>
        OtherProgram,
        /// <summary>The mod loads but was built for another BepInEx version.</summary>
        WrongBepInEx,
    }

    internal sealed class LoaderEvent
    {
        public LoaderOutcome Outcome;
        public string Name;
        public string Version;
        public string Guid;
        public string Reason;
    }

    /// <summary>Reads the BepInEx 5 chainloader's own load messages (Chainloader.Start) into a status per mod.</summary>
    internal static class LoaderMessages
    {
        private static readonly Regex Head = new Regex(@"^(?<verb>Error loading|Could not load|Skipping|Plugin) \[(?<nv>[^\]]+)\] \((?<guid>[^)]+)\)(?<rest>.*)$", RegexOptions.Singleline | RegexOptions.CultureInvariant);

        public static LoaderEvent Parse(string message)
        {
            if (string.IsNullOrEmpty(message)) return null;
            var m = Head.Match(message.Trim());
            if (!m.Success) return null;
            var e = new LoaderEvent { Guid = m.Groups["guid"].Value };
            string nv = m.Groups["nv"].Value;
            int space = nv.LastIndexOf(' ');
            e.Name = space > 0 ? nv.Substring(0, space) : nv;
            e.Version = space > 0 ? nv.Substring(space + 1) : "";
            string verb = m.Groups["verb"].Value;
            string rest = m.Groups["rest"].Value.Trim();
            if (verb == "Error loading")
            {
                e.Outcome = LoaderOutcome.Failed;
                e.Reason = "load error: " + rest.TrimStart(':', ' ');
            }
            else if (verb == "Could not load")
            {
                e.Outcome = LoaderOutcome.Failed;
                int i = rest.IndexOf("missing dependencies:", StringComparison.Ordinal);
                int j = rest.IndexOf("incompatible with:", StringComparison.Ordinal);
                if (i >= 0) e.Reason = "missing mod: " + rest.Substring(i + 21).Trim();
                else if (j >= 0) e.Reason = "cannot run together with: " + rest.Substring(j + 18).Trim();
                else e.Reason = rest;
            }
            else if (verb == "Skipping")
            {
                if (rest.Contains("duplicate of it was already loaded") || rest.Contains("newer version exists"))
                {
                    e.Outcome = LoaderOutcome.Duplicate;
                    e.Reason = rest.Contains("newer version") ? "an older second copy was skipped" : "a second copy was skipped";
                }
                else if (rest.Contains("process filters"))
                {
                    e.Outcome = LoaderOutcome.OtherProgram;
                    e.Reason = "made for another program";
                }
                else if (rest.Contains("dependency that was not loaded"))
                {
                    e.Outcome = LoaderOutcome.Failed;
                    e.Reason = "a mod it needs did not load";
                }
                else return null;
            }
            else if (verb == "Plugin" && rest.Contains("targets a wrong version of BepInEx"))
            {
                e.Outcome = LoaderOutcome.WrongBepInEx;
                e.Reason = "built for another BepInEx version";
            }
            else return null;
            return e;
        }
    }

    /// <summary>Which mod an error belongs to, the stack frame that showed it, and how it was found.</summary>
    internal struct Attribution
    {
        public string Guid;
        public string Where;
        /// <summary>"certain: ..." when the mod named itself or Runeskald named it, "likely: ..." when found from the stack.</summary>
        public string How;
    }

    /// <summary>
    /// Finds which mod an error belongs to. Order: Runeskald's "A handler of X from Assembly failed" line names the mod;
    /// then the mod's own log source; then the first stack frame in a mod's namespaces, where frames of shared libraries
    /// (Runeskald, Jotunn, ServerSync, BepInEx, Harmony) count only when no mod frame is found; then, when the error was
    /// thrown inside a Harmony-patched game method (a "DMD&lt;Type::Method&gt;" frame), the one mod that patches it.
    /// </summary>
    internal sealed class PluginIndex
    {
        private const string Ambiguous = "\0";
        private static readonly Regex HandlerFailed = new Regex(@"A handler of (?<event>\S+) from (?<asm>[^\s:]+) failed:", RegexOptions.CultureInvariant);
        private readonly Dictionary<string, string> _bySource = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _byNamespace = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _byAssembly = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Regex Dmd = new Regex(@"DMD<(?<target>[^>]+::[^>]+)>", RegexOptions.CultureInvariant);

        /// <summary>
        /// Given a patched method as "Type::Method", the GUID of the only mod that patches it, or null when none or several do.
        /// Set by the guard, which reads Harmony; the attribution itself never reads the game.
        /// </summary>
        public Func<string, string> SolePatcherOf;

        /// <summary>The mod that owns code of this type: by its namespace first, then by its DLL (when only one mod is in it).</summary>
        public string GuidOfCode(string typeFullName, string assemblyName)
        {
            string guid = GuidOfType(typeFullName);
            if (guid == null && assemblyName != null && _byAssembly.TryGetValue(assemblyName, out guid) && guid == Ambiguous) guid = null;
            return guid;
        }

        public void AddAssembly(string assemblyName, string guid)
        {
            if (string.IsNullOrEmpty(assemblyName)) return;
            Put(_byAssembly, assemblyName, guid);
        }

        public void AddSource(string sourceName, string guid)
        {
            if (string.IsNullOrEmpty(sourceName)) return;
            Put(_bySource, sourceName, guid);
        }

        /// <summary>Adds a namespace (or, for types without one, the type's full name) of a mod's assembly.</summary>
        public void AddNamespace(string ns, string guid)
        {
            if (string.IsNullOrEmpty(ns)) return;
            Put(_byNamespace, ns, guid);
        }

        private static void Put(Dictionary<string, string> map, string key, string guid)
        {
            string old;
            if (map.TryGetValue(key, out old)) { if (old != guid) map[key] = Ambiguous; }
            else map[key] = guid;
        }

        public string Attribute(string sourceName, string message, out string where)
        {
            Attribution a = Attribute(sourceName, message);
            where = a.Where;
            return a.Guid;
        }

        public Attribution Attribute(string sourceName, string message)
        {
            var a = new Attribution();
            string guid;
            if (!string.IsNullOrEmpty(message))
            {
                Match m = HandlerFailed.Match(message);
                if (m.Success && _byAssembly.TryGetValue(m.Groups["asm"].Value, out guid) && guid != Ambiguous && !ActivityRules.IsLibrary(m.Groups["asm"].Value))
                {
                    a.Guid = guid;
                    a.Where = FirstFrame(message, null, false);
                    a.How = "certain: Runeskald named its handler of " + m.Groups["event"].Value;
                    return a;
                }
            }
            bool librarySource = ActivityRules.IsLibrary(sourceName);
            if (sourceName != null && !librarySource && _bySource.TryGetValue(sourceName, out guid) && guid != Ambiguous)
            {
                a.Guid = guid;
                a.Where = FirstFrame(message, null, true);
                a.How = "certain: written by the mod itself";
                return a;
            }
            if (!string.IsNullOrEmpty(message))
            {
                foreach (bool allowLibraries in new[] { false, true })
                {
                    foreach (string frame in Frames(message))
                    {
                        if (!allowLibraries && ActivityRules.IsLibrary(frame)) continue;
                        string found = Lookup(frame);
                        if (found != null)
                        {
                            a.Guid = found;
                            a.Where = frame;
                            a.How = "likely: from the stack" + (allowLibraries ? ", inside a shared library" : "");
                            return a;
                        }
                    }
                }
            }
            if (!string.IsNullOrEmpty(message) && SolePatcherOf != null)
            {
                // A patch that throws can leave no frame of its own (the JIT folds it into the patched method's
                // replacement); the error then shows only the game method. One mod patching it is the likely cause.
                string target = PatchedFrame(message);
                if (target != null)
                {
                    string sole = SolePatcherOf(target);
                    if (sole != null)
                    {
                        string where = target.Replace("::", ".");
                        a.Guid = sole;
                        a.Where = where;
                        a.How = "likely: thrown inside " + where + ", which only this mod patches";
                        return a;
                    }
                }
            }
            if (sourceName != null && librarySource && _bySource.TryGetValue(sourceName, out guid) && guid != Ambiguous)
            {
                a.Guid = guid;
                a.Where = FirstFrame(message, null, true);
                a.How = "certain: written by the library itself";
            }
            return a;
        }

        /// <summary>The first Harmony-patched game method ("Type::Method") among the error's own frames, or null.</summary>
        public static string PatchedFrame(string message)
        {
            if (string.IsNullOrEmpty(message)) return null;
            bool hasOwn = HasOwnFrames(message);
            foreach (string raw in message.Split('\n'))
            {
                string line = raw.Trim();
                if (hasOwn && !IsOwnFrame(line)) continue;
                Match m = Dmd.Match(line);
                if (m.Success) return m.Groups["target"].Value;
            }
            return null;
        }

        /// <summary>
        /// True when the text holds an exception's own stack. Unity hands log listeners the exception's frames
        /// ("Ns.Type.Method () (at &lt;id&gt;:0)", "(wrapper dynamic-method) ...") followed by the frames of the code that logged
        /// it ("UnityEngine.DebugLogHandler:LogException(Exception, Object)", then any log handler a mod put in between),
        /// seen in game 2026-12-11; .NET's own text uses "at ..." lines. The logging frames belong to whoever logged the
        /// error, not to the fault. A Debug.LogError has only the logging frames, and they are the code that logged it.
        /// </summary>
        private static bool HasOwnFrames(string message)
        {
            foreach (string raw in message.Split('\n'))
                if (IsOwnFrame(raw.Trim())) return true;
            return false;
        }

        private static bool IsOwnFrame(string line)
        {
            return line.StartsWith("at ", StringComparison.Ordinal)
                || line.StartsWith("(wrapper", StringComparison.Ordinal)
                || line.IndexOf(") (at ", StringComparison.Ordinal) > 0;
        }

        /// <summary>The mod whose namespace holds this type ("Ns.Type" or "Ns.Outer+Inner"), or null.</summary>
        public string GuidOfType(string typeFullName)
        {
            return string.IsNullOrEmpty(typeFullName) ? null : Lookup(typeFullName + ".M");
        }

        private string Lookup(string frame)
        {
            // frame is "Namespace.Type.Method" (nested types joined with '+' or '/'): try the longest namespace first.
            string typeName = frame;
            int dot = typeName.LastIndexOf('.');
            if (dot <= 0) return null;
            typeName = typeName.Substring(0, dot);
            int nest = typeName.IndexOfAny(new[] { '+', '/' });
            if (nest > 0) typeName = typeName.Substring(0, nest);
            string probe = typeName;
            while (probe.Length > 0)
            {
                string guid;
                if (_byNamespace.TryGetValue(probe, out guid)) return guid == Ambiguous ? null : guid;
                int cut = probe.LastIndexOf('.');
                if (cut <= 0) break;
                probe = probe.Substring(0, cut);
            }
            return null;
        }

        private string FirstFrame(string message, string fallback, bool allowLibraries)
        {
            foreach (string frame in Frames(message)) if ((allowLibraries || !ActivityRules.IsLibrary(frame)) && Lookup(frame) != null) return frame;
            if (!allowLibraries) foreach (string frame in Frames(message)) if (Lookup(frame) != null) return frame;
            return fallback;
        }

        /// <summary>
        /// The "Namespace.Type.Method" part of each stack line, in Mono form ("at Ns.Type.Method () [0x0] in ...")
        /// and in Unity form ("Ns.Type.Method () (at ...)", "Ns.Type:Method ()"); dynamic-method and wrapper frames are skipped.
        /// </summary>
        public static IEnumerable<string> Frames(string message)
        {
            if (string.IsNullOrEmpty(message)) yield break;
            bool hasOwn = HasOwnFrames(message);
            foreach (string raw in message.Split('\n'))
            {
                string line = raw.Trim();
                if (hasOwn && !IsOwnFrame(line)) continue; // the logging call's stack, not the fault's
                bool mono = line.StartsWith("at ", StringComparison.Ordinal);
                if (mono) line = line.Substring(3).Trim();
                if (line.StartsWith("(wrapper", StringComparison.Ordinal)) continue;
                if (line.IndexOf("DMD<", StringComparison.Ordinal) >= 0) continue;
                int paren = line.IndexOf('(');
                if (paren < 0 && !mono) continue;
                if (paren > 0) line = line.Substring(0, paren).Trim();
                else if (paren == 0) continue;
                int generic = line.IndexOf('[');
                if (generic > 0) line = line.Substring(0, generic);
                if (line.Length == 0 || line.IndexOf(' ') >= 0) continue;
                line = line.Replace(':', '.');
                if (line.IndexOf('.') <= 0) continue;
                yield return line;
            }
        }

        /// <summary>"NullReferenceException in Mod.Type.Method" from an error message and the frame that named the mod.</summary>
        public static string Summary(string message, string where)
        {
            string first = message ?? "";
            int nl = first.IndexOf('\n');
            if (nl >= 0) first = first.Substring(0, nl);
            first = first.Trim();
            // A wrapped patch that threw (error firewall): "Error while running <patch>. Error: <Type>: <text>".
            bool caught = first.StartsWith(FirewallRules.ErrorPrefix, StringComparison.Ordinal);
            if (caught)
            {
                int err = first.IndexOf(". Error: ", StringComparison.Ordinal);
                if (err > 0) first = first.Substring(err + 9).Trim();
            }
            int colon = first.IndexOf(": ", StringComparison.Ordinal);
            string head = first;
            if (colon > 0 && first.Substring(0, colon).EndsWith("Exception", StringComparison.Ordinal))
            {
                string type = first.Substring(0, colon);
                int dot = type.LastIndexOf('.');
                head = dot >= 0 ? type.Substring(dot + 1) : type;
            }
            if (head.Length > 120) head = head.Substring(0, 117) + "...";
            string text = where != null ? head + " in " + where : head;
            return caught ? text + " (caught, the game kept running)" : text;
        }
    }
}
