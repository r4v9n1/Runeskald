using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace RuneskaldPreloader.Console
{
    internal sealed class ScanProblem
    {
        public string File;
        public string Text;
    }

    internal sealed class ScanResult
    {
        public readonly List<ScanProblem> Problems = new List<ScanProblem>();
        public int FilesRead;
        public int GameRefs;
        public int HarmonyTargets;
        public int NameLookups;
        public long Milliseconds;
        public bool FromCache;

        public string Summary()
        {
            string head = FilesRead + " mod files checked against this game version";
            if (Problems.Count == 0) return head + ": nothing missing";
            int mods = Problems.Select(p => p.File).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            return head + ": " + Problems.Count + (Problems.Count == 1 ? " missing game part" : " missing game parts") + " in " + mods + (mods == 1 ? " mod" : " mods");
        }
    }

    /// <summary>
    /// Read-only check of mod DLLs against the game's own assemblies with Mono.Cecil, outside the game process:
    /// every reference to a game or Unity type or member must exist, every [HarmonyPatch] target must exist,
    /// and name lookups with a fixed game type and a fixed name (AccessTools / Type.GetX) must find that name.
    /// Lookups it cannot pin to a game type (other mods, names built at run time) are not reported.
    /// </summary>
    internal sealed class Scanner
    {
        private const string ScannerVersion = "1";
        private readonly Dictionary<string, TypeDefinition> _gameTypes = new Dictionary<string, TypeDefinition>(StringComparer.Ordinal);

        private static readonly HashSet<string> NameApis = new HashSet<string>(StringComparer.Ordinal) {
            "Method", "DeclaredMethod", "Field", "DeclaredField", "Property", "DeclaredProperty", "PropertyGetter", "PropertySetter",
            "DeclaredPropertyGetter", "DeclaredPropertySetter", "FieldRefAccess", "StaticFieldRefAccess",
            "GetMethod", "GetField", "GetProperty", "GetNestedType", "GetEvent" };

        public static ScanResult RunCached(string managedDir, string coreDir, string pluginDir, string cachePath)
        {
            List<string> files = PluginFiles(pluginDir);
            string fingerprint = Fingerprint(managedDir, files);
            ScanResult cached = ReadCache(cachePath, fingerprint);
            if (cached != null) return cached;
            ScanResult result = new Scanner().Run(managedDir, coreDir, pluginDir, files);
            WriteCache(cachePath, fingerprint, result);
            return result;
        }

        public static List<string> PluginFiles(string pluginDir)
        {
            if (!Directory.Exists(pluginDir)) return new List<string>();
            return Directory.GetFiles(pluginDir, "*.dll", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string Fingerprint(string managedDir, List<string> files)
        {
            var sb = new StringBuilder("v" + ScannerVersion);
            foreach (string f in new[] { Path.Combine(managedDir, "assembly_valheim.dll") }.Concat(files))
            {
                var info = new FileInfo(f);
                if (info.Exists) sb.Append('|').Append(Path.GetFileName(f)).Append(':').Append(info.Length).Append(':').Append(info.LastWriteTimeUtc.Ticks);
            }
            return sb.ToString();
        }

        private static ScanResult ReadCache(string cachePath, string fingerprint)
        {
            try
            {
                if (!File.Exists(cachePath)) return null;
                string[] lines = File.ReadAllLines(cachePath);
                if (lines.Length < 2 || lines[0] != fingerprint) return null;
                var r = new ScanResult { FromCache = true };
                string[] counts = lines[1].Split('\t');
                if (counts.Length != 4) return null;
                r.FilesRead = int.Parse(counts[0]); r.GameRefs = int.Parse(counts[1]); r.HarmonyTargets = int.Parse(counts[2]); r.NameLookups = int.Parse(counts[3]);
                for (int i = 2; i < lines.Length; i++)
                {
                    string[] p = lines[i].Split('\t');
                    if (p.Length == 2) r.Problems.Add(new ScanProblem { File = p[0], Text = p[1] });
                }
                return r;
            }
            catch (Exception) { return null; }
        }

        private static void WriteCache(string cachePath, string fingerprint, ScanResult r)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cachePath));
                var lines = new List<string> { fingerprint, r.FilesRead + "\t" + r.GameRefs + "\t" + r.HarmonyTargets + "\t" + r.NameLookups };
                lines.AddRange(r.Problems.Select(p => p.File + "\t" + p.Text));
                File.WriteAllLines(cachePath, lines.ToArray(), new UTF8Encoding(false));
            }
            catch (Exception) { }
        }

        public ScanResult Run(string managedDir, string coreDir, string pluginDir, List<string> files)
        {
            var watch = Stopwatch.StartNew();
            var result = new ScanResult();
            var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            if (Directory.Exists(coreDir)) resolver.AddSearchDirectory(coreDir);
            if (Directory.Exists(pluginDir))
            {
                resolver.AddSearchDirectory(pluginDir);
                foreach (string d in Directory.GetDirectories(pluginDir, "*", SearchOption.AllDirectories)) resolver.AddSearchDirectory(d);
            }
            var readerParameters = new ReaderParameters { AssemblyResolver = resolver };
            try
            {
                foreach (string g in Directory.GetFiles(managedDir, "assembly_*.dll"))
                {
                    try { AddTypes(resolver.Resolve(AssemblyNameReference.Parse(Path.GetFileNameWithoutExtension(g))).MainModule.Types); }
                    catch (Exception) { }
                }
                foreach (string f in files)
                {
                    AssemblyDefinition assembly;
                    try { assembly = AssemblyDefinition.ReadAssembly(f, readerParameters); }
                    catch (Exception) { continue; } // not a .NET file
                    using (assembly)
                    {
                        result.FilesRead++;
                        var seen = new HashSet<string>(StringComparer.Ordinal);
                        try
                        {
                            foreach (string text in ScanModule(assembly.MainModule, result))
                                if (seen.Add(text) && seen.Count <= 50) result.Problems.Add(new ScanProblem { File = Path.GetFileName(f), Text = text });
                        }
                        catch (Exception e)
                        {
                            // Code is read as the scan reaches it, so a damaged or scrambled file can open and still fail here.
                            result.Problems.Add(new ScanProblem { File = Path.GetFileName(f), Text = "could not be read to its end (" + e.GetType().Name + "), so it is only partly checked" });
                        }
                    }
                }
            }
            finally
            {
                resolver.Dispose();
            }
            result.Milliseconds = watch.ElapsedMilliseconds;
            return result;
        }

        private void AddTypes(IEnumerable<TypeDefinition> types)
        {
            foreach (var t in types)
            {
                _gameTypes[t.FullName] = t;
                if (t.HasNestedTypes) AddTypes(t.NestedTypes);
            }
        }

        private static bool IsGame(IMetadataScope s)
        {
            if (s == null) return false;
            string n = s.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? s.Name.Substring(0, s.Name.Length - 4) : s.Name;
            return n.StartsWith("assembly_", StringComparison.OrdinalIgnoreCase) || n.Equals("Assembly-CSharp", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsUnity(IMetadataScope s)
        {
            return s != null && s.Name.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase);
        }

        private static TypeDefinition TryResolve(TypeReference tr)
        {
            if (tr == null) return null;
            try { return tr.Resolve(); } catch (Exception) { return null; }
        }

        private static bool HasMember(TypeDefinition td, string name)
        {
            var cur = td;
            for (int guard = 0; cur != null && guard < 30; guard++)
            {
                if (cur.Methods.Any(m => m.Name == name) || cur.Fields.Any(f => f.Name == name) || cur.Properties.Any(p => p.Name == name)
                    || cur.Events.Any(e => e.Name == name) || cur.NestedTypes.Any(n => n.Name == name)) return true;
                cur = cur.BaseType == null ? null : TryResolve(cur.BaseType);
            }
            return false;
        }

        private static string Pretty(MemberReference mr)
        {
            string type = mr.DeclaringType != null ? mr.DeclaringType.Name : "?";
            return type + "." + mr.Name;
        }

        private IEnumerable<string> ScanModule(ModuleDefinition module, ScanResult result)
        {
            foreach (var mr in module.GetMemberReferences())
            {
                var scope = mr.DeclaringType == null ? null : mr.DeclaringType.Scope;
                bool game = IsGame(scope), unity = IsUnity(scope);
                if (!game && !unity) continue;
                object resolved = null;
                try { resolved = mr.Resolve(); } catch (Exception) { }
                if (game) result.GameRefs++;
                if (resolved == null)
                    yield return "uses " + (game ? "game" : "Unity") + " part '" + Pretty(mr) + "', which this " + (game ? "game" : "Unity") + " version does not have";
            }
            foreach (var tr in module.GetTypeReferences())
            {
                bool game = IsGame(tr.Scope), unity = IsUnity(tr.Scope);
                if (!game && !unity) continue;
                if (game) result.GameRefs++;
                if (TryResolve(tr) == null)
                    yield return "uses " + (game ? "game" : "Unity") + " type '" + tr.FullName + "', which this " + (game ? "game" : "Unity") + " version does not have";
            }
            foreach (var type in module.GetTypes())
            {
                foreach (string p in HarmonyTargets(type, result)) yield return p;
                foreach (var method in type.Methods)
                    foreach (string p in NameLookups(method, result)) yield return p;
            }
        }

        private IEnumerable<string> HarmonyTargets(TypeDefinition type, ScanResult result)
        {
            bool anyPatch = type.CustomAttributes.Any(c => c.AttributeType.Name == "HarmonyPatch") || type.Methods.Any(m => m.CustomAttributes.Any(c => c.AttributeType.Name == "HarmonyPatch"));
            if (!anyPatch) yield break;
            bool dynamicTarget = type.Methods.Any(m => m.Name == "TargetMethod" || m.Name == "TargetMethods"
                || m.CustomAttributes.Any(c => c.AttributeType.Name == "HarmonyTargetMethod" || c.AttributeType.Name == "HarmonyTargetMethods"));
            if (dynamicTarget) yield break;
            TypeReference classType = null; string className = null;
            foreach (var ca in type.CustomAttributes.Where(c => c.AttributeType.Name == "HarmonyPatch"))
                foreach (var arg in ca.ConstructorArguments)
                {
                    if (arg.Value is TypeReference) classType = (TypeReference)arg.Value;
                    else if (arg.Value is string) className = (string)arg.Value;
                }
            var targets = new List<KeyValuePair<TypeReference, string>>();
            foreach (var m in type.Methods)
                foreach (var ca in m.CustomAttributes.Where(c => c.AttributeType.Name == "HarmonyPatch"))
                {
                    TypeReference t = classType; string n = className;
                    foreach (var arg in ca.ConstructorArguments)
                    {
                        if (arg.Value is TypeReference) t = (TypeReference)arg.Value;
                        else if (arg.Value is string) n = (string)arg.Value;
                    }
                    targets.Add(new KeyValuePair<TypeReference, string>(t, n));
                }
            if (targets.Count == 0) targets.Add(new KeyValuePair<TypeReference, string>(classType, className));
            foreach (var kv in targets)
            {
                if (kv.Key == null || kv.Value == null || !IsGame(kv.Key.Scope)) continue;
                result.HarmonyTargets++;
                var td = TryResolve(kv.Key);
                if (td == null) { yield return "patches game type '" + kv.Key.FullName + "', which this game version does not have - that patch will fail"; continue; }
                if (!HasMember(td, kv.Value)) yield return "patches '" + td.Name + "." + kv.Value + "', which this game version does not have - that patch will fail";
            }
        }

        private static bool IsArgumentSetup(Instruction ins)
        {
            var c = ins.OpCode;
            return c == OpCodes.Ldnull || c.Code.ToString().StartsWith("Ldc_", StringComparison.Ordinal) || c == OpCodes.Newarr || c == OpCodes.Dup || c == OpCodes.Stelem_Ref;
        }

        private static bool IsGetTypeFromHandle(Instruction ins)
        {
            var m = ins.Operand as MethodReference;
            return ins.OpCode == OpCodes.Call && m != null && m.Name == "GetTypeFromHandle";
        }

        private IEnumerable<string> NameLookups(MethodDefinition method, ScanResult result)
        {
            if (!method.HasBody) yield break;
            var ins = method.Body.Instructions;
            for (int i = 0; i < ins.Count; i++)
            {
                var op = ins[i].OpCode;
                if (op != OpCodes.Call && op != OpCodes.Callvirt) continue;
                var called = ins[i].Operand as MethodReference;
                if (called == null || called.DeclaringType == null) continue;
                string declaring = called.DeclaringType.FullName;
                bool accessTools = declaring == "HarmonyLib.AccessTools", systemType = declaring == "System.Type";
                if (!(accessTools || systemType) || !NameApis.Contains(called.Name)) continue;
                // Strict shape only: [ldtoken T; call GetTypeFromHandle;] ldstr "name"; then constant argument setup up to the call.
                int j = i - 1;
                while (j >= 0)
                {
                    if (IsArgumentSetup(ins[j])) { j--; continue; }
                    // typeof(X) stored into a parameter-type array: ldc/dup; ldtoken X; call GetTypeFromHandle; stelem.ref
                    if (j >= 2 && IsGetTypeFromHandle(ins[j]) && ins[j - 1].OpCode == OpCodes.Ldtoken
                        && (ins[j - 2].OpCode == OpCodes.Dup || ins[j - 2].OpCode.Code.ToString().StartsWith("Ldc_", StringComparison.Ordinal))) { j -= 2; continue; }
                    break;
                }
                if (j < 0 || ins[j].OpCode != OpCodes.Ldstr) continue;
                string name = (string)ins[j].Operand;
                TypeReference token = null;
                if (j >= 2 && ins[j - 1].OpCode == OpCodes.Call && ins[j - 1].Operand is MethodReference && ((MethodReference)ins[j - 1].Operand).Name == "GetTypeFromHandle" && ins[j - 2].OpCode == OpCodes.Ldtoken)
                    token = ins[j - 2].Operand as TypeReference;
                if (token == null && (called.Name == "FieldRefAccess" || called.Name == "StaticFieldRefAccess"))
                {
                    var generic = called as GenericInstanceMethod;
                    if (generic != null && generic.GenericArguments.Count >= 1) token = generic.GenericArguments[0];
                }
                TypeDefinition td = null;
                if (accessTools && name.IndexOf(':') > 0)
                {
                    string[] parts = name.Split(':');
                    if (!_gameTypes.TryGetValue(parts[0], out td)) continue; // another mod's type: not checkable here
                    name = parts[1];
                }
                else
                {
                    if (token == null || !IsGame(token.Scope)) continue;
                    td = TryResolve(token);
                    if (td == null) continue;
                }
                result.NameLookups++;
                if (!HasMember(td, name)) yield return "looks up '" + td.Name + "." + name + "' by name, which this game version does not have";
            }
        }
    }
}
