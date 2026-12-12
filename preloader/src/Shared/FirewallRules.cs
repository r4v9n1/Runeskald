using System;
using System.Collections.Generic;

namespace RuneskaldPreloader.Shared
{
    /// <summary>One wrapped patch that an "Error while running" line may mean.</summary>
    internal class FirewallCandidate
    {
        /// <summary>Full name of the patch's type, with '+' for nested types; null when the method has no type.</summary>
        public string TypeFullName;
        public string Method;
        /// <summary>The patched game method, "Ns.Type::Method".</summary>
        public string OriginalName;
        public string Mod;
    }

    /// <summary>
    /// Rules of the error firewall that need no game: reading HarmonyX's "Error while running" line and the breaker count.
    /// HarmonyX writes that line once for each call of a wrapped patch that threw (wrapTryCatch).
    /// </summary>
    internal static class FirewallRules
    {
        public const string ErrorPrefix = "Error while running ";
        /// <summary>A door opens after this many errors within <see cref="BurstSeconds"/>...</summary>
        public const int BurstCount = 5;
        public const double BurstSeconds = 10.0;
        /// <summary>...or after this many in the whole session.</summary>
        public const int SessionCount = 20;

        /// <summary>
        /// The patch method named in "Error while running static void Ns.Type::Method(args). Error: ...", as "Ns.Type::Method";
        /// null when the line is not HarmonyX's patch error line.
        /// </summary>
        public static string PatchOf(string message)
        {
            if (message == null || !message.StartsWith(ErrorPrefix, StringComparison.Ordinal)) return null;
            int end = message.IndexOf('(', ErrorPrefix.Length);
            if (end < 0) return null;
            string head = message.Substring(ErrorPrefix.Length, end - ErrorPrefix.Length).Trim();
            int space = head.LastIndexOf(' ');
            string name = space >= 0 ? head.Substring(space + 1) : head;
            return name.IndexOf("::", StringComparison.Ordinal) > 0 ? name : null;
        }

        /// <summary>
        /// The patched game method from the stack frame "DMD&lt;Ns.Type::Method&gt;" Harmony gives its rebuilt method, when the
        /// error's stack reaches it; null otherwise.
        /// </summary>
        public static string OriginalOf(string message)
        {
            if (message == null) return null;
            int at = message.IndexOf("DMD<", StringComparison.Ordinal);
            if (at < 0) return null;
            int start = at + 4, depth = 1, i = start;
            for (; i < message.Length && depth > 0; i++)
            {
                if (message[i] == '<') depth++;
                else if (message[i] == '>') depth--;
            }
            if (depth != 0) return null;
            string name = message.Substring(start, i - 1 - start);
            return name.IndexOf("::", StringComparison.Ordinal) > 0 ? name : null;
        }

        /// <summary>The names a patch method can carry in HarmonyX's line ("Ns.Outer+Inner::M", "Ns.Outer.Inner::M", "Inner::M").</summary>
        public static IEnumerable<string> NamesOf(string typeFullName, string typeName, string method)
        {
            if (!string.IsNullOrEmpty(typeFullName))
            {
                yield return typeFullName + "::" + method;
                if (typeFullName.IndexOf('+') >= 0) yield return typeFullName.Replace('+', '.') + "::" + method;
            }
            if (!string.IsNullOrEmpty(typeName) && typeName != typeFullName) yield return typeName + "::" + method;
        }

        /// <summary>
        /// The patches a line can mean, from all that answer to its patch name: those whose full name is the one in the line
        /// come before those that only share the short name, then those on the game method the stack names.
        /// </summary>
        public static List<T> Pick<T>(List<T> candidates, string patch, string original) where T : FirewallCandidate
        {
            List<T> pick = candidates.FindAll(c => c.TypeFullName != null
                && (patch == c.TypeFullName + "::" + c.Method || patch == c.TypeFullName.Replace('+', '.') + "::" + c.Method));
            if (pick.Count == 0) pick = candidates;
            if (original != null)
            {
                List<T> there = pick.FindAll(c => c.OriginalName == original);
                if (there.Count > 0) pick = there;
            }
            return pick;
        }

        /// <summary>
        /// The mods the picked patches belong to. More than one (a helper class built into several mods): the line does not say
        /// which of them failed, so nothing may be switched off.
        /// </summary>
        public static List<string> ModsOf<T>(List<T> picked) where T : FirewallCandidate
        {
            var mods = new List<string>();
            foreach (T c in picked) if (!mods.Contains(c.Mod)) mods.Add(c.Mod);
            mods.Sort(StringComparer.OrdinalIgnoreCase);
            return mods;
        }

        /// <summary>"Ns.Type::Method" to the short form used in runeskald.log ("Type.Method").</summary>
        public static string Short(string typeAndMethod)
        {
            if (typeAndMethod == null) return "?";
            int sep = typeAndMethod.IndexOf("::", StringComparison.Ordinal);
            if (sep < 0) return typeAndMethod;
            string type = typeAndMethod.Substring(0, sep);
            int dot = Math.Max(type.LastIndexOf('.'), type.LastIndexOf('+'));
            return (dot >= 0 ? type.Substring(dot + 1) : type) + "." + typeAndMethod.Substring(sep + 2);
        }

        public static string UnsureLine(IList<string> mods, string target, int errors)
        {
            return string.Join(" or ", new List<string>(mods).ToArray()) + ": a patch on " + target + " failed " + errors
                + " times; these mods carry the same code and the error does not say whose copy failed, so nothing is switched off";
        }

        public static string BreakerLine(string mod, string target, int errors, bool burst)
        {
            return mod + ": its patch on " + target + " failed " + errors + " times" + (burst ? " (" + BurstCount + " within " + (int)BurstSeconds + " s)" : "")
                + " and is switched off until the game restarts; that part of the game now runs as if " + mod + " were not installed";
        }
    }

    /// <summary>One door: one mod's patches on one game method. Counts the errors HarmonyX caught there.</summary>
    internal sealed class FirewallDoor
    {
        private readonly Queue<double> _recent = new Queue<double>();
        public int Errors;
        public bool Open;
        /// <summary>True when the door opened through the burst rule (several errors close together), false for the session total.</summary>
        public bool OpenedByBurst;

        /// <summary>Counts one error at <paramref name="seconds"/>; true exactly once, when the door opens.</summary>
        public bool Add(double seconds)
        {
            Errors++;
            _recent.Enqueue(seconds);
            while (_recent.Count > 0 && seconds - _recent.Peek() > FirewallRules.BurstSeconds) _recent.Dequeue();
            if (Open) return false;
            bool burst = _recent.Count >= FirewallRules.BurstCount;
            if (!burst && Errors < FirewallRules.SessionCount) return false;
            Open = true;
            OpenedByBurst = burst;
            return true;
        }
    }
}
