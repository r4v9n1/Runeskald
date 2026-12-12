using System;
using System.Collections.Generic;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    public interface IWalletContract { int Coins(string who); }
    public interface IExtendedWallet : IWalletContract { }
    internal sealed class TestWallet : IExtendedWallet { public int Coins(string who) { return 7; } }

    internal static partial class Program
    {
        private static List<KeyValuePair<Action<object>, string>> Ready() { return new List<KeyValuePair<Action<object>, string>>(); }

        private static void ServiceIdsAndProviders()
        {
            string guid;
            Check(ServiceTable.CheckId("a.guid/level", out guid) == null && guid == "a.guid", "good id");
            Check(ServiceTable.CheckId("", out guid) != null, "empty id refused");
            Check(ServiceTable.CheckId("noslash", out guid).Contains("<your plugin GUID>/<name>"), "id without slash refused");
            Check(ServiceTable.CheckId("/name", out guid) != null && ServiceTable.CheckId("guid/", out guid) != null, "empty part refused");
            Check(ServiceTable.CheckId("a.guid/le vel", out guid) != null, "space refused");
            Check(ServiceTable.CheckId("a/" + new string('x', ServiceTable.MaxIdLength), out guid) != null, "long id refused");

            var t = new ServiceTable();
            Func<string, int> level = s => 5;
            Check(t.Provide("a.guid/level", level, typeof(Func<string, int>), "1.2.0", "A", g => null, Ready()) == null, "provide accepted");
            string dup = t.Provide("a.guid/level", level, typeof(Func<string, int>), "1.3.0", "A2", g => null, Ready());
            Check(dup != null && dup.Contains("already provided by A") && dup.Contains("the first one stays"), "second provider refused: " + dup);
            string notMine = t.Provide("b.guid/x", level, typeof(Func<string, int>), "1.0.0", "B", g => "the id must start with your own plugin GUID", Ready());
            Check(notMine != null && notMine.Contains("own plugin GUID"), "owner check refusal passed through");
            Check(t.Provide("a.guid/v", level, typeof(Func<string, int>), "one", "A", g => null, Ready()).Contains("not a version"), "bad version refused");
            Check(t.Provide("a.guid/n", null, typeof(Func<string, int>), "1.0.0", "A", g => null, Ready()).Contains("is null"), "null service refused");
            Check(t.Count == 1, "only the accepted provider is registered");
        }

        private static void ServiceLookupReasons()
        {
            var t = new ServiceTable();
            Func<string, bool> installed = g => g == "a.guid" || g == "lazy.guid";
            object found;
            string why = t.Find("missing.guid/x", typeof(object), "1.0.0", installed, "C", out found);
            Check(why == "'missing.guid/x': missing.guid is not installed", "not installed: " + why);
            why = t.Find("lazy.guid/x", typeof(object), "1.0.0", installed, "C", out found);
            Check(why == "'lazy.guid/x': lazy.guid is installed but does not provide it (not yet, or not in this version)", "installed not providing: " + why);

            var wallet = new TestWallet();
            Check(t.Provide("a.guid/wallet", wallet, typeof(IExtendedWallet), "1.4.0", "A", g => null, Ready()) == null, "wallet provided");
            why = t.Find("a.guid/wallet", typeof(IWalletContract), "2.0.0", installed, "C", out found);
            Check(why != null && why.Contains("version 1.4.0 is older than the 2.0.0 you need (update A)") && found == null, "old version: " + why);
            why = t.Find("a.guid/wallet", typeof(IWalletContract), "1.0.0", installed, "C", out found);
            Check(why == null && ReferenceEquals(found, wallet), "base interface accepted");
            why = t.Find("a.guid/wallet", typeof(IExtendedWallet), "1.4.0", installed, "C", out found);
            Check(why == null && ReferenceEquals(found, wallet), "exact type and equal version accepted");
            why = t.Find("a.guid/wallet", typeof(Func<string, int>), "1.0.0", installed, "C", out found);
            Check(why != null && why.Contains("type mismatch: A provides IExtendedWallet, you asked for Func<String, Int32>") && found == null, "wrong type refused without a cast: " + why);
            Check(t.Find("a.guid/wallet", typeof(IWalletContract), "x", installed, "C", out found).Contains("not a version"), "bad minimum refused");

            // The same full type name from another assembly: compiled at run time so the names match and the types differ.
            Type foreign = ForeignWalletType();
            Check(foreign != null, "a second assembly with the same interface name was compiled");
            {
                why = t.Find("a.guid/wallet", foreign, "1.0.0", installed, "C", out found);
                Check(why != null && why.Contains("type mismatch") && why.Contains("same name from") && why.Contains("one contract DLL") && found == null, "same name, other DLL refused: " + why);
            }

            Check(t.WhyMissing("a.guid/wallet", installed) == null, "WhyMissing null when provided");
            Check(t.WhyMissing("lazy.guid/x", installed).Contains("installed but does not provide it"), "WhyMissing installed");
            string report = t.Describe();
            Check(report.Contains("a.guid/wallet 1.4.0, IExtendedWallet, by A; asked for by C") && report.Contains("lazy.guid/x: no provider; asked for by C"), "report: " + report);
            Check(new ServiceTable().Describe() == "No mod services.", "empty report");
        }

        private static void ServiceCallbacksFireOnce()
        {
            // Consumer first, provider later (a provider that loads after the consumer).
            var t = new ServiceTable();
            int fired = 0;
            object got = null;
            var ready = Ready();
            Check(t.WhenAvailable("p.guid/s", typeof(IWalletContract), "1.0.0", o => { fired++; got = o; }, "C", ready) == null && ready.Count == 0, "waiter queued");
            var oldOne = new TestWallet();
            var r1 = Ready();
            Check(t.Provide("p.guid/old", oldOne, typeof(IWalletContract), "1.0.0", "P", g => null, r1) == null && r1.Count == 0, "other id does not wake it");
            var wallet = new TestWallet();
            var r2 = Ready();
            Check(t.Provide("p.guid/s", wallet, typeof(IWalletContract), "1.1.0", "P", g => null, r2) == null && r2.Count == 1, "provider wakes the waiter");
            foreach (var r in r2) r.Key(wallet);
            Check(fired == 1 && ReferenceEquals(got, wallet), "fired once with the service");
            Check(t.Describe().IndexOf("callback", StringComparison.Ordinal) < 0, "no waiter left");

            // Provider first: ready at once, never queued.
            var r3 = Ready();
            Check(t.WhenAvailable("p.guid/s", typeof(IWalletContract), "1.0.0", o => fired++, "D", r3) == null && r3.Count == 1, "ready at once when provided");
            Check(t.Describe().IndexOf("callback", StringComparison.Ordinal) < 0, "an at-once callback is not kept");

            // A waiter for a newer version than the provider stays waiting and the provider is still accepted.
            var t2 = new ServiceTable();
            var r4 = Ready();
            t2.WhenAvailable("q.guid/s", typeof(IWalletContract), "2.0.0", o => fired++, "C", r4);
            var r5 = Ready();
            Check(t2.Provide("q.guid/s", wallet, typeof(IWalletContract), "1.0.0", "Q", g => null, r5) == null && r5.Count == 0, "too old: waiter not woken");
            Check(t2.Describe().Contains("1 callback waits"), "report shows the waiting callback: " + t2.Describe());
            Check(t2.WhenAvailable("q.guid/s", typeof(IWalletContract), "1.0.0", null, "C", Ready()).Contains("callback"), "null callback refused");
        }

        private static Type ForeignWalletType()
        {
            try
            {
                var provider = new Microsoft.CSharp.CSharpCodeProvider();
                var options = new System.CodeDom.Compiler.CompilerParameters { GenerateInMemory = true };
                var result = provider.CompileAssemblyFromSource(options, "namespace Runeskald.Tests { public interface IExtendedWallet { } }");
                if (result.Errors.HasErrors) return null;
                return result.CompiledAssembly.GetType("Runeskald.Tests.IExtendedWallet");
            }
            catch (Exception) { return null; }
        }
    }
}
