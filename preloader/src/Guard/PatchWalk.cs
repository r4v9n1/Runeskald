using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RuneskaldPreloader.Shared;

namespace RuneskaldPreloader.Guard
{
    /// <summary>
    /// Reads every mod's Harmony patches through Harmony's public read calls (GetAllPatchedMethods, GetPatchInfo).
    /// Read only: it patches nothing. Each call takes a copy under Harmony's own lock.
    /// </summary>
    internal static class PatchWalk
    {
        public static List<PatchRecord> Read()
        {
            var list = new List<PatchRecord>();
            List<MethodBase> originals;
            try { originals = Harmony.GetAllPatchedMethods().ToList(); }
            catch (Exception) { return list; }
            for (int i = 0; i < originals.Count; i++)
            {
                MethodBase original = originals[i];
                if (original == null) continue;
                Patches info;
                try { info = Harmony.GetPatchInfo(original); } catch (Exception) { continue; }
                if (info == null) continue;
                string key = i.ToString();
                string target = Describe(original);
                Add(list, key, target, "prefix", info.Prefixes);
                Add(list, key, target, "postfix", info.Postfixes);
                Add(list, key, target, "transpiler", info.Transpilers);
                Add(list, key, target, "finalizer", info.Finalizers);
            }
            return list;
        }

        /// <summary>The patch methods (every kind) on one patched game method.</summary>
        public static IEnumerable<MethodInfo> PatchMethodsOf(MethodBase original)
        {
            Patches info = null;
            try { info = Harmony.GetPatchInfo(original); } catch (Exception) { }
            if (info == null) yield break;
            foreach (ReadOnlyCollection<Patch> kind in new[] { info.Prefixes, info.Postfixes, info.Transpilers, info.Finalizers })
            {
                if (kind == null) continue;
                foreach (Patch p in kind)
                {
                    MethodInfo m = null;
                    try { m = p != null ? p.PatchMethod : null; } catch (Exception) { }
                    if (m != null) yield return m;
                }
            }
        }

        public static string Describe(MethodBase m)
        {
            string type = m.DeclaringType != null ? m.DeclaringType.Name : "";
            return (type.Length > 0 ? type + "." : "") + m.Name;
        }

        private static void Add(List<PatchRecord> list, string key, string target, string kind, ReadOnlyCollection<Patch> patches)
        {
            if (patches == null) return;
            foreach (Patch p in patches)
            {
                if (p == null) continue;
                MethodInfo m = null;
                try { m = p.PatchMethod; } catch (Exception) { }
                var rec = new PatchRecord { TargetKey = key, Target = target, Kind = kind, Owner = p.owner, Priority = p.priority, Index = p.index, Before = p.before, After = p.after };
                if (m == null)
                {
                    rec.MethodId = "owner:" + p.owner + "#" + p.index;
                    rec.MethodName = "?";
                }
                else
                {
                    Type dt = m.DeclaringType;
                    rec.MethodId = m.Module.ModuleVersionId + ":" + m.MetadataToken;
                    rec.TypeName = dt != null ? dt.FullName : null;
                    rec.MethodName = (dt != null ? dt.FullName + "." : "") + m.Name;
                    rec.Assembly = (dt != null ? dt.Assembly : m.Module.Assembly).GetName().Name;
                    rec.BoolPrefix = kind == "prefix" && m.ReturnType == typeof(bool);
                }
                list.Add(rec);
            }
        }
    }
}
