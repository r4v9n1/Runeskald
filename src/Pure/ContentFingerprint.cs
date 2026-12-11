using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Runeskald.Pure
{
    /// <summary>The kind of a registered piece of content (part of its identity).</summary>
    public enum ContentKind : byte
    {
        /// <summary>A networked prefab registered on its own (Prefabs.Register).</summary>
        Prefab = 0,
        /// <summary>An item (Items.Add).</summary>
        Item = 1,
        /// <summary>A build piece (Pieces.Add).</summary>
        Piece = 2,
        /// <summary>A recipe, by recipe name.</summary>
        Recipe = 3,
        /// <summary>A status effect, by name.</summary>
        StatusEffect = 4,
        /// <summary>A station conversion, "station:from&gt;to".</summary>
        Conversion = 5,
        /// <summary>A custom skill, by identifier.</summary>
        Skill = 6,
    }

    /// <summary>One registered piece of content, identity only (never values): who added it, what kind, and its name.</summary>
    public struct ContentEntry : IEquatable<ContentEntry>
    {
        /// <summary>The owning mod's plugin GUID ("asm:Name" for an assembly without a plugin).</summary>
        public string Owner;
        /// <summary>What kind of content.</summary>
        public ContentKind Kind;
        /// <summary>The content's name.</summary>
        public string Name;

        /// <summary>An entry.</summary>
        public ContentEntry(string owner, ContentKind kind, string name) { Owner = owner; Kind = kind; Name = name; }

        /// <summary>Same owner, kind and name (ordinal).</summary>
        public bool Equals(ContentEntry other)
        {
            return Kind == other.Kind && string.Equals(Owner, other.Owner, StringComparison.Ordinal) && string.Equals(Name, other.Name, StringComparison.Ordinal);
        }

        /// <summary>Same owner, kind and name (ordinal).</summary>
        public override bool Equals(object obj) { return obj is ContentEntry && Equals((ContentEntry)obj); }

        /// <summary>Hash of owner, kind and name.</summary>
        public override int GetHashCode()
        {
            unchecked
            {
                int h = Owner == null ? 0 : StringComparer.Ordinal.GetHashCode(Owner);
                h = h * 31 + (int)Kind;
                return h * 31 + (Name == null ? 0 : StringComparer.Ordinal.GetHashCode(Name));
            }
        }

        /// <summary>"Kind Name".</summary>
        public override string ToString() { return Kind + " " + Name; }
    }

    /// <summary>The fingerprint of one owner's content: 64 bits of SHA-256 and the number of distinct entries.</summary>
    public struct OwnerHash
    {
        /// <summary>First 8 bytes of the SHA-256, little-endian.</summary>
        public ulong Hash;
        /// <summary>Distinct entries hashed.</summary>
        public int Count;
    }

    /// <summary>Content fingerprints by owner GUID.</summary>
    public sealed class ContentHashes
    {
        /// <summary>Owner GUID to its fingerprint.</summary>
        public Dictionary<string, OwnerHash> Owners = new Dictionary<string, OwnerHash>(StringComparer.Ordinal);
    }

    /// <summary>What one owner's content lacks on each side.</summary>
    public sealed class ContentDifference
    {
        /// <summary>The owner's GUID.</summary>
        public string Owner;
        /// <summary>Entries the server has and the client lacks.</summary>
        public List<ContentEntry> OnlyOnServer = new List<ContentEntry>();
        /// <summary>Entries the client has and the server lacks.</summary>
        public List<ContentEntry> OnlyOnClient = new List<ContentEntry>();
        /// <summary>Distinct entries of this owner on the server.</summary>
        public int ServerCount;
        /// <summary>Distinct entries of this owner on the client.</summary>
        public int ClientCount;
    }

    /// <summary>Per-owner content fingerprint: order and duplicates do not matter, one changed name or kind does.</summary>
    public static class ContentFingerprint
    {
        /// <summary>Hashes each owner's entries: sorted by (kind, name) ordinal, duplicates removed, SHA-256, first 8 bytes little-endian.</summary>
        public static ContentHashes Compute(IEnumerable<ContentEntry> entries)
        {
            var result = new ContentHashes();
            foreach (var kv in Group(entries))
            {
                var list = kv.Value;
                using (var sha = SHA256.Create())
                {
                    var buffer = new List<byte>();
                    foreach (var e in list)
                    {
                        buffer.Add((byte)e.Kind);
                        buffer.AddRange(Encoding.UTF8.GetBytes(e.Name));
                        buffer.Add(0);
                    }
                    byte[] digest = sha.ComputeHash(buffer.ToArray());
                    ulong h = 0;
                    for (int i = 7; i >= 0; i--) h = (h << 8) | digest[i];
                    result.Owners[kv.Key] = new OwnerHash { Hash = h, Count = list.Count };
                }
            }
            return result;
        }

        /// <summary>A separate copy of <paramref name="hashes"/> (an empty set for null), so a caller cannot change the original.</summary>
        internal static ContentHashes Copy(ContentHashes hashes)
        {
            var copy = new ContentHashes();
            if (hashes != null && hashes.Owners != null)
                foreach (var kv in hashes.Owners) if (kv.Key != null) copy.Owners[kv.Key] = kv.Value;
            return copy;
        }

        /// <summary>Owners present on both sides whose fingerprints differ, sorted ordinal. Owners on one side only are left to the mod check.</summary>
        public static List<string> DifferingOwners(ContentHashes a, ContentHashes b)
        {
            var result = new List<string>();
            if (a == null || b == null || a.Owners == null || b.Owners == null) return result;
            foreach (var kv in a.Owners)
            {
                OwnerHash other;
                if (!b.Owners.TryGetValue(kv.Key, out other)) continue;
                if (other.Hash != kv.Value.Hash || other.Count != kv.Value.Count) result.Add(kv.Key);
            }
            result.Sort(StringComparer.Ordinal);
            return result;
        }

        /// <summary>For each named owner (sorted ordinal), the entries only the server has and only the client has.</summary>
        public static List<ContentDifference> Diff(IEnumerable<ContentEntry> server, IEnumerable<ContentEntry> client, ICollection<string> owners)
        {
            var s = Group(server);
            var c = Group(client);
            var names = new List<string>();
            if (owners != null) foreach (var o in owners) if (o != null && !names.Contains(o)) names.Add(o);
            names.Sort(StringComparer.Ordinal);
            var result = new List<ContentDifference>();
            foreach (var owner in names)
            {
                List<ContentEntry> sl, cl;
                if (!s.TryGetValue(owner, out sl)) sl = new List<ContentEntry>();
                if (!c.TryGetValue(owner, out cl)) cl = new List<ContentEntry>();
                var sSet = new HashSet<ContentEntry>(sl);
                var cSet = new HashSet<ContentEntry>(cl);
                var d = new ContentDifference { Owner = owner, ServerCount = sl.Count, ClientCount = cl.Count };
                foreach (var e in sl) if (!cSet.Contains(e)) d.OnlyOnServer.Add(e);
                foreach (var e in cl) if (!sSet.Contains(e)) d.OnlyOnClient.Add(e);
                result.Add(d);
            }
            return result;
        }

        /// <summary>Entries by owner, each list sorted by (kind, name) ordinal without duplicates. Null owners or names are skipped.</summary>
        private static Dictionary<string, List<ContentEntry>> Group(IEnumerable<ContentEntry> entries)
        {
            var byOwner = new Dictionary<string, List<ContentEntry>>(StringComparer.Ordinal);
            if (entries == null) return byOwner;
            foreach (var e in entries)
            {
                if (e.Owner == null || e.Name == null) continue;
                List<ContentEntry> list;
                if (!byOwner.TryGetValue(e.Owner, out list)) byOwner[e.Owner] = list = new List<ContentEntry>();
                list.Add(e);
            }
            foreach (var owner in new List<string>(byOwner.Keys))
            {
                var list = byOwner[owner];
                list.Sort(CompareKindName);
                var unique = new List<ContentEntry>(list.Count);
                foreach (var e in list) if (unique.Count == 0 || CompareKindName(unique[unique.Count - 1], e) != 0) unique.Add(e);
                byOwner[owner] = unique;
            }
            return byOwner;
        }

        private static int CompareKindName(ContentEntry a, ContentEntry b)
        {
            int k = ((byte)a.Kind).CompareTo((byte)b.Kind);
            return k != 0 ? k : string.CompareOrdinal(a.Name, b.Name);
        }
    }

    /// <summary>The server's rule for joins whose content differs.</summary>
    public enum ContentMismatchPolicy
    {
        /// <summary>Let them join; log and tell the player.</summary>
        Warn = 0,
        /// <summary>Refuse the join with the exact list.</summary>
        Refuse = 1,
    }

    /// <summary>Whether two sides' content matched.</summary>
    public enum ContentState
    {
        /// <summary>Not compared (no report from the other side).</summary>
        Unknown = 0,
        /// <summary>Same on every mod both sides have.</summary>
        Same = 1,
        /// <summary>At least one mod's content differs.</summary>
        Different = 2,
    }

    /// <summary>The outcome of a content comparison at join.</summary>
    public sealed class ContentReport
    {
        /// <summary>Whether the content matched.</summary>
        public ContentState State;
        /// <summary>One entry per differing owner (lists are empty when only counts are known).</summary>
        public List<ContentDifference> Differences = new List<ContentDifference>();
    }

    /// <summary>The server's decision about a joining client's content.</summary>
    public sealed class ContentVerdict
    {
        /// <summary>Whether the content matched.</summary>
        public ContentState State;
        /// <summary>True when the join must be refused.</summary>
        public bool Refuse;
        /// <summary>True when a Runeskald 1.1+ client sent no content report before PeerInfo (the join protocol broke).</summary>
        public bool ProtocolError;
        /// <summary>One line saying why, for the log.</summary>
        public string Reason;
        /// <summary>The refusal reasons (empty when the join is allowed).</summary>
        public List<CompatibilityProblem> Problems = new List<CompatibilityProblem>();
        /// <summary>Owners on both sides whose content differs, sorted ordinal.</summary>
        public List<string> DifferingOwners = new List<string>();
    }

    /// <summary>The server's content decision for every client state and policy.</summary>
    public static class ContentCheck
    {
        /// <summary>
        /// Decides from the server's and client's fingerprints. <paramref name="client"/> is null when the client sent none.
        /// <paramref name="ownerName"/> turns an owner GUID into a display name (identity when null).
        /// </summary>
        public static ContentVerdict Decide(ContentHashes server, ContentHashes client, bool clientSentHello, SemVer clientLibrary, ContentMismatchPolicy policy, Func<string, string> ownerName = null)
        {
            var v = new ContentVerdict();
            bool refuse = policy == ContentMismatchPolicy.Refuse;
            if (!clientSentHello)
            {
                v.State = ContentState.Unknown;
                v.Reason = "the client has no Runeskald; the mod rules decide";
                return v;
            }
            if (client == null)
            {
                v.State = ContentState.Unknown;
                v.Refuse = refuse;
                if (clientLibrary < HelloExt.SinceVersion)
                {
                    v.Reason = "the client's Runeskald " + clientLibrary + " sends no content report (older than " + HelloExt.SinceVersion + ")";
                    if (refuse) v.Problems.Add(OldRuneskaldProblem(clientLibrary));
                }
                else
                {
                    v.ProtocolError = true;
                    v.Reason = "content report not received before PeerInfo";
                    if (refuse) v.Problems.Add(ProtocolErrorProblem());
                }
                return v;
            }
            v.DifferingOwners = ContentFingerprint.DifferingOwners(server ?? new ContentHashes(), client);
            if (v.DifferingOwners.Count == 0)
            {
                v.State = ContentState.Same;
                v.Reason = "content is the same";
                return v;
            }
            v.State = ContentState.Different;
            v.Refuse = refuse;
            v.Reason = "content differs for " + string.Join(", ", v.DifferingOwners.ToArray());
            if (refuse)
            {
                foreach (var owner in v.DifferingOwners)
                {
                    OwnerHash s, c;
                    if (server == null || !server.Owners.TryGetValue(owner, out s)) s = default(OwnerHash);
                    client.Owners.TryGetValue(owner, out c);
                    v.Problems.Add(ContentProblem(owner, Name(ownerName, owner), s.Count, c.Count));
                }
            }
            return v;
        }

        /// <summary>The refusal used when the content check itself failed under Refuse (fail closed).</summary>
        internal static ContentVerdict Failed(string why)
        {
            var v = new ContentVerdict { State = ContentState.Unknown, Refuse = true, ProtocolError = true, Reason = "content check failed: " + why };
            v.Problems.Add(ProtocolErrorProblem());
            return v;
        }

        internal static CompatibilityProblem ContentProblem(string owner, string name, int serverCount, int clientCount)
        {
            return new CompatibilityProblem(owner, name + ": the server's content differs from yours (server " + serverCount + " entries, you " + clientCount
                + "). Same mod version but different items/pieces; check both sides' config.", ProblemAction.ContentDiffers, name, null, null);
        }

        internal static CompatibilityProblem OldRuneskaldProblem(SemVer clientLibrary)
        {
            return new CompatibilityProblem(Compatibility.RuneskaldGuid, "Install Runeskald " + HelloExt.SinceVersion + " or newer: this server checks mod content",
                ProblemAction.ChangeVersion, "Runeskald", HelloExt.SinceVersion, clientLibrary) { PackageId = Compatibility.RuneskaldPackage };
        }

        internal static CompatibilityProblem ProtocolErrorProblem()
        {
            return new CompatibilityProblem(Compatibility.RuneskaldGuid, "Runeskald: the server did not get your content report before the join (join protocol error). Try again; if it repeats, send both logs to the server admin.");
        }

        private static string Name(Func<string, string> ownerName, string owner)
        {
            if (ownerName == null) return owner;
            try { string n = ownerName(owner); return string.IsNullOrEmpty(n) ? owner : n; }
            catch (Exception) { return owner; }
        }
    }
}
