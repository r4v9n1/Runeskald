using System;
using System.Collections.Generic;
using System.Linq;

namespace RuneskaldPreloader.Shared
{
    /// <summary>
    /// The order HarmonyX runs the patches of one kind on one game method, worked out the way HarmonyX's own PatchSorter
    /// does it (0Harmony 2.9 in BepInExPack_Valheim): first by priority (higher first), then by index (the order they were
    /// added); then "before" and "after" (Harmony IDs) as hard rules that can move a patch past others of higher priority;
    /// an ID with no patch of that kind on the method is ignored; when the rules loop, the last waiting patch drops one rule.
    /// Patches are the same patch when their MethodId is the same, as HarmonyX compares the patch method.
    /// </summary>
    internal static class PatchOrder
    {
        private sealed class Node
        {
            public PatchRecord Patch;
            public readonly List<Node> After = new List<Node>();   // must run after these
            public readonly List<Node> Before = new List<Node>();  // must run before these
        }

        public static List<PatchRecord> Sort(IList<PatchRecord> patches)
        {
            var byId = new Dictionary<string, Node>(StringComparer.Ordinal);
            var nodes = new List<Node>();
            foreach (var p in patches)
            {
                Node n;
                if (byId.TryGetValue(p.MethodId ?? "", out n)) continue; // HarmonyX's wrapper set keeps one node per patch method
                n = new Node { Patch = p };
                byId[p.MethodId ?? ""] = n;
                nodes.Add(n);
            }
            foreach (var node in nodes)
            {
                foreach (var other in nodes.Where(x => Has(node.Patch.Before, x.Patch.Owner))) Link(node, other);
                foreach (var other in nodes.Where(x => Has(node.Patch.After, x.Patch.Owner))) Link(other, node);
            }
            nodes.Sort((a, b) => a.Patch.Priority != b.Patch.Priority ? b.Patch.Priority.CompareTo(a.Patch.Priority) : a.Patch.Index.CompareTo(b.Patch.Index));

            var handled = new HashSet<Node>();
            var result = new List<Node>(nodes.Count);
            var waiting = new List<Node>();
            var queue = new List<Node>(nodes);
            while (queue.Count != 0)
            {
                foreach (var item in queue)
                {
                    if (item.After.All(handled.Contains))
                    {
                        result.Add(item); handled.Add(item);
                        if (item.Before.Count != 0) ProcessWaiting(waiting, handled, result);
                    }
                    else waiting.Add(item);
                }
                Cull(waiting, handled);
                queue = new List<Node>(waiting);
                waiting.Clear();
            }
            return result.Select(n => n.Patch).ToList();
        }

        private static bool Has(string[] ids, string owner)
        {
            return ids != null && owner != null && Array.IndexOf(ids, owner) >= 0;
        }

        // first runs before second
        private static void Link(Node first, Node second)
        {
            if (!first.Before.Contains(second)) first.Before.Add(second);
            if (!second.After.Contains(first)) second.After.Add(first);
        }

        private static void ProcessWaiting(List<Node> waiting, HashSet<Node> handled, List<Node> result)
        {
            int count = waiting.Count, i = 0;
            while (i < count)
            {
                Node n = waiting[i];
                if (n.After.All(handled.Contains))
                {
                    waiting.Remove(n);
                    result.Add(n); handled.Add(n);
                    count--; i = 0;
                }
                else i++;
            }
        }

        private static void Cull(List<Node> waiting, HashSet<Node> handled)
        {
            for (int i = waiting.Count - 1; i >= 0; i--)
            {
                foreach (Node afterNode in waiting[i].After)
                {
                    if (handled.Contains(afterNode)) continue;
                    waiting[i].After.Remove(afterNode);
                    afterNode.Before.Remove(waiting[i]);
                    return;
                }
            }
        }
    }
}
