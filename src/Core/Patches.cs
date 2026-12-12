using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;

namespace Runeskald.Core
{
    public enum PatchKind { Prefix, Postfix, Finalizer }

    /// <summary>One Harmony patch, described by names so a missing target is found and reported instead of throwing.</summary>
    internal sealed class PatchSpec
    {
        public Type Target;
        public string Method;
        public Type[] Args;
        public PatchKind Kind;
        public MethodInfo Patch;
        public int Priority = HarmonyLib.Priority.Normal;
        /// <summary>Harmony ids whose patches on the same method this patch runs before (null: none).</summary>
        public string[] Before;
        /// <summary>Harmony ids whose patches on the same method this patch runs after (null: none).</summary>
        public string[] After;

        /// <summary>Orders this patch before another mod's patches on the same method, whatever their priority.</summary>
        internal PatchSpec RunsBefore(params string[] ids) { Before = ids; return this; }

        /// <summary>Orders this patch after another mod's patches on the same method, whatever their priority.</summary>
        internal PatchSpec RunsAfter(params string[] ids) { After = ids; return this; }

        internal static PatchSpec Of(Type target, string method, Type[] args, PatchKind kind, Type patchClass, string patchMethod, int priority = HarmonyLib.Priority.Normal)
        {
            var m = AccessTools.Method(patchClass, patchMethod);
            if (m == null) throw new MissingMethodException(patchClass.FullName, patchMethod); // our own bug: fail loudly at startup
            return new PatchSpec { Target = target, Method = method, Args = args, Kind = kind, Patch = m, Priority = priority };
        }

        public string Describe() { return Target.Name + "." + Method + (Args == null ? "" : "(" + string.Join(",", Array.ConvertAll(Args, a => a.Name)) + ")"); }
    }

    /// <summary>
    /// Applies the patches of one module all-or-nothing, after resolving every target and every private member the module uses.
    /// A game update that renames something switches that module off with one clear line, and the rest of the library keeps working.
    /// No IL transpilers: every patch is a prefix, postfix or finalizer, which other mods can stack with.
    /// </summary>
    public static class Patches
    {
        private sealed class ModuleState
        {
            public string Name;
            public bool Active;
            public int PatchCount;
            public List<string> Missing = new List<string>();
            public Harmony Harmony;
        }

        private static readonly Dictionary<string, ModuleState> Modules = new Dictionary<string, ModuleState>(StringComparer.Ordinal);

        /// <summary>True when the named module resolved and applied every patch it needs.</summary>
        public static bool IsActive(string module)
        {
            ModuleState s;
            return Modules.TryGetValue(module, out s) && s.Active;
        }

        internal static bool Apply(string module, IList<PatchSpec> specs, IList<MemberInfoCheck> members = null)
        {
            var state = new ModuleState { Name = module, Harmony = new Harmony(RuneskaldPlugin.Guid + "." + module) };
            Modules[module] = state;

            var resolved = new List<KeyValuePair<MethodBase, PatchSpec>>();
            foreach (var spec in specs)
            {
                MethodBase target = null;
                string why = "";
                try { target = spec.Target == null ? null : AccessTools.Method(spec.Target, spec.Method, spec.Args); }
                catch (AmbiguousMatchException) { why = " (now overloaded: give argument types)"; }
                if (target == null) state.Missing.Add("method " + spec.Describe() + why);
                else resolved.Add(new KeyValuePair<MethodBase, PatchSpec>(target, spec));
            }
            if (members != null)
                foreach (var m in members) if (!m.Found) state.Missing.Add(m.Description);

            if (state.Missing.Count > 0)
            {
                Log.Error("Module " + module + " is OFF: the game no longer has " + string.Join("; ", state.Missing.ToArray())
                    + ". Mods that use this module will report it; update Runeskald.");
                return false;
            }

            try
            {
                foreach (var kv in resolved)
                {
                    var hm = new HarmonyMethod(kv.Value.Patch) { priority = kv.Value.Priority };
                    if (kv.Value.Before != null) hm.before = kv.Value.Before;
                    if (kv.Value.After != null) hm.after = kv.Value.After;
                    switch (kv.Value.Kind)
                    {
                        case PatchKind.Prefix: state.Harmony.Patch(kv.Key, prefix: hm); break;
                        case PatchKind.Postfix: state.Harmony.Patch(kv.Key, postfix: hm); break;
                        default: state.Harmony.Patch(kv.Key, finalizer: hm); break;
                    }
                    state.PatchCount++;
                }
            }
            catch (Exception e)
            {
                Log.Error("Module " + module + " is OFF: applying its patches failed: " + e);
                state.Harmony.UnpatchSelf();
                state.PatchCount = 0;
                return false;
            }
            state.Active = true;
            return true;
        }

        internal static string Report()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Runeskald " + RuneskaldPlugin.Version + " startup self-test:");
            foreach (var s in Modules.Values)
                sb.AppendLine(string.Format("  {0,-14} {1,-4} {2,3} patches{3}", s.Name, s.Active ? "ON" : "OFF", s.PatchCount,
                    s.Missing.Count > 0 ? "  missing: " + string.Join("; ", s.Missing.ToArray()) : ""));
            return sb.ToString().TrimEnd();
        }
    }

    /// <summary>A private game field or method a module reads; checked before the module is switched on.</summary>
    internal sealed class MemberInfoCheck
    {
        public string Description;
        public bool Found;

        internal static MemberInfoCheck Field(Type type, string name, out FieldInfo field)
        {
            field = AccessTools.Field(type, name);
            return new MemberInfoCheck { Description = "field " + type.Name + "." + name, Found = field != null };
        }

        /// <summary>Another Runeskald module this one needs; checked like a game member, so the start-up table names it.</summary>
        internal static MemberInfoCheck Module(string name)
        {
            return new MemberInfoCheck { Description = "module " + name + " (it is OFF)", Found = Patches.IsActive(name) };
        }

        internal static MemberInfoCheck Method(Type type, string name, Type[] args, out MethodInfo method)
        {
            method = AccessTools.Method(type, name, args);
            return new MemberInfoCheck { Description = "method " + type.Name + "." + name, Found = method != null };
        }
    }
}
