using System;
using System.Collections.Generic;

namespace Runeskald.Pure
{
    /// <summary>Who must have a mod installed for a multiplayer session to be allowed.</summary>
    public enum ModRequirement
    {
        /// <summary>Server and every client must have it.</summary>
        EveryoneMustHave = 0,
        /// <summary>Every client must have it when the server has it; a server without it is fine.</summary>
        ClientMustHave = 1,
        /// <summary>The server must have it when a client has it; clients without it are fine.</summary>
        ServerMustHave = 2,
        /// <summary>Nobody must have it; when both have it, versions are still compared.</summary>
        VersionCheckOnly = 3,
        /// <summary>Not checked at all (client-side cosmetic mods).</summary>
        NotChecked = 4,
    }

    /// <summary>How close two installed versions must be.</summary>
    public enum VersionMatch
    {
        /// <summary>Major, minor and patch equal.</summary>
        Exact = 0,
        /// <summary>Major and minor equal.</summary>
        Minor = 1,
        /// <summary>Major equal.</summary>
        Major = 2,
        /// <summary>Any version.</summary>
        Any = 3,
    }

    /// <summary>One mod as announced in a handshake.</summary>
    public sealed class ModInfo
    {
        public string Guid;
        public string Name;
        public SemVer Version;
        public ModRequirement Requirement;
        public VersionMatch Match;
        /// <summary>Optional lowest version of this mod the announcing side accepts on the other side.</summary>
        public SemVer? MinimumOtherVersion;
        /// <summary>
        /// Package id ("Namespace-Name") of this mod, null when unknown. Filled locally and from the other side's
        /// content report; not part of the hello wire format v1.
        /// </summary>
        public string PackageId;

        public ModInfo(string guid, string name, SemVer version, ModRequirement requirement, VersionMatch match, SemVer? minimumOther = null)
        {
            Guid = guid ?? throw new ArgumentNullException("guid");
            Name = string.IsNullOrEmpty(name) ? guid : name;
            Version = version;
            Requirement = requirement;
            Match = match;
            MinimumOtherVersion = minimumOther;
        }
    }

    /// <summary>What the player (or the server admin) must do about one compatibility problem.</summary>
    public enum ProblemAction
    {
        /// <summary>Read the message.</summary>
        Other = 0,
        /// <summary>Install the mod (the server has it, the player does not).</summary>
        Install = 1,
        /// <summary>Remove or disable the mod (the player has it, the server does not).</summary>
        Remove = 2,
        /// <summary>Install the server's version of the mod.</summary>
        ChangeVersion = 3,
        /// <summary>Update the mod to at least the version the server needs.</summary>
        Update = 4,
        /// <summary>The server admin must update the mod.</summary>
        ServerUpdate = 5,
        /// <summary>Same mod and version, but the registered content (items, pieces, ...) differs from the server's.</summary>
        ContentDiffers = 6,
        /// <summary>The game itself has another network version than the server's (the message says which side must update).</summary>
        GameVersion = 7,
    }

    /// <summary>One reason a join is refused: which mod, the line shown to the player, and what to do.</summary>
    public sealed class CompatibilityProblem
    {
        /// <summary>The mod's GUID.</summary>
        public readonly string Guid;
        /// <summary>The full line shown to the player; names the mod, both versions and what to do.</summary>
        public readonly string Message;
        /// <summary>What the player (or admin) must do.</summary>
        public readonly ProblemAction Action;
        /// <summary>The mod's display name.</summary>
        public readonly string ModName;
        /// <summary>The version needed (the server's version, or the minimum), when there is one.</summary>
        public readonly SemVer? Needed;
        /// <summary>The version installed on the side that must change, when it has the mod.</summary>
        public readonly SemVer? Installed;
        /// <summary>Package id ("Namespace-Name") for a download link, null when unknown.</summary>
        public string PackageId;

        /// <summary>A problem with only a message (<see cref="Action"/> is <see cref="ProblemAction.Other"/>).</summary>
        public CompatibilityProblem(string guid, string message) { Guid = guid; Message = message; Action = ProblemAction.Other; ModName = guid; }

        /// <summary>A problem with what to do and both versions.</summary>
        public CompatibilityProblem(string guid, string message, ProblemAction action, string modName, SemVer? needed, SemVer? installed)
        {
            Guid = guid;
            Message = message;
            Action = action;
            ModName = string.IsNullOrEmpty(modName) ? guid : modName;
            Needed = needed;
            Installed = installed;
        }

        /// <summary>The message.</summary>
        public override string ToString() { return Message; }
    }

    /// <summary>
    /// Compares the mod lists of a server and a client. Pure and symmetric: both sides run it with the same
    /// two lists and reach the same verdict, so each can show the player the same reasons.
    /// </summary>
    public static class Compatibility
    {
        public static bool VersionsMatch(SemVer a, SemVer b, VersionMatch match)
        {
            switch (match)
            {
                case VersionMatch.Exact: return a.Equals(b);
                case VersionMatch.Minor: return a.Major == b.Major && a.Minor == b.Minor;
                case VersionMatch.Major: return a.Major == b.Major;
                default: return true;
            }
        }

        /// <summary>The stricter of two rules, so the side that asks for more wins.</summary>
        public static VersionMatch Stricter(VersionMatch a, VersionMatch b) { return (VersionMatch)Math.Min((int)a, (int)b); }

        public static List<CompatibilityProblem> Evaluate(IEnumerable<ModInfo> serverMods, IEnumerable<ModInfo> clientMods)
        {
            var problems = new List<CompatibilityProblem>();
            var server = Index(serverMods);
            var client = Index(clientMods);

            foreach (var s in server.Values)
            {
                ModInfo c;
                bool clientHas = client.TryGetValue(s.Guid, out c);
                if (!clientHas)
                {
                    if (s.Requirement == ModRequirement.EveryoneMustHave || s.Requirement == ModRequirement.ClientMustHave)
                        problems.Add(new CompatibilityProblem(s.Guid, s.Name + " " + s.Version + " is required by the server but is not installed. Install " + s.Name + " " + s.Version + " to join.",
                            ProblemAction.Install, s.Name, s.Version, null) { PackageId = s.PackageId });
                    continue;
                }
                CheckPair(s, c, problems);
            }

            foreach (var c in client.Values)
            {
                if (server.ContainsKey(c.Guid)) continue;
                if (c.Requirement == ModRequirement.EveryoneMustHave || c.Requirement == ModRequirement.ServerMustHave)
                    problems.Add(new CompatibilityProblem(c.Guid, c.Name + " " + c.Version + " is installed but the server does not have it. Disable " + c.Name + " to join this server, or ask the server admin to install it.",
                        ProblemAction.Remove, c.Name, null, c.Version) { PackageId = c.PackageId });
            }
            return problems;
        }

        private static void CheckPair(ModInfo s, ModInfo c, List<CompatibilityProblem> problems)
        {
            if (s.Requirement == ModRequirement.NotChecked && c.Requirement == ModRequirement.NotChecked) return;
            VersionMatch rule = Stricter(s.Match, c.Match);
            // The server's id first; a server without ids (vanilla Runeskald 1.0.x) still gets the player's own (same mod).
            string id = !string.IsNullOrEmpty(s.PackageId) ? s.PackageId : c.PackageId;
            if (!VersionsMatch(s.Version, c.Version, rule))
            {
                problems.Add(new CompatibilityProblem(s.Guid, s.Name + ": server has " + s.Version + ", you have " + c.Version
                    + " (" + RuleText(rule) + " must match). Install " + s.Name + " " + s.Version + " to join this server.",
                    ProblemAction.ChangeVersion, s.Name, s.Version, c.Version) { PackageId = id });
                return;
            }
            if (s.MinimumOtherVersion.HasValue && c.Version < s.MinimumOtherVersion.Value)
                problems.Add(new CompatibilityProblem(s.Guid, s.Name + ": the server needs at least " + s.MinimumOtherVersion.Value + ", you have " + c.Version + ". Update " + s.Name + " to " + s.MinimumOtherVersion.Value + " or newer.",
                    ProblemAction.Update, s.Name, s.MinimumOtherVersion.Value, c.Version) { PackageId = id });
            if (c.MinimumOtherVersion.HasValue && s.Version < c.MinimumOtherVersion.Value)
                problems.Add(new CompatibilityProblem(s.Guid, s.Name + ": your version needs a server with at least " + c.MinimumOtherVersion.Value + ", the server has " + s.Version + ". Ask the server admin to update " + s.Name + " to " + c.MinimumOtherVersion.Value + " or newer.",
                    ProblemAction.ServerUpdate, s.Name, c.MinimumOtherVersion.Value, s.Version) { PackageId = id });
        }

        /// <summary>Runeskald's own GUID and Thunderstore id (the Pure code cannot see RuneskaldPlugin).</summary>
        internal const string RuneskaldGuid = "r4v9n1.runeskald";
        internal const string RuneskaldPackage = "R4V9N1-Runeskald";

        /// <summary>The handshake mismatch as a structured problem: the player must install the server's Runeskald.</summary>
        internal static CompatibilityProblem HandshakeMismatchProblem(SemVer serverRuneskald, SemVer clientRuneskald)
        {
            return new CompatibilityProblem(RuneskaldGuid, HandshakeMismatch(serverRuneskald, clientRuneskald), ProblemAction.ChangeVersion, "Runeskald", serverRuneskald, clientRuneskald)
            { PackageId = RuneskaldPackage };
        }

        /// <summary>The line shown when the two sides' Runeskald use different handshakes: both sides build the same text.</summary>
        internal static string HandshakeMismatch(SemVer serverRuneskald, SemVer clientRuneskald)
        {
            return "Runeskald: the server has " + serverRuneskald + ", you have " + clientRuneskald + " (they use different join handshakes). Install Runeskald "
                + serverRuneskald + " to join this server.";
        }

        private static string RuleText(VersionMatch rule)
        {
            switch (rule)
            {
                case VersionMatch.Exact: return "the full version";
                case VersionMatch.Minor: return "major and minor version";
                case VersionMatch.Major: return "the major version";
                default: return "any version";
            }
        }

        private static Dictionary<string, ModInfo> Index(IEnumerable<ModInfo> mods)
        {
            var d = new Dictionary<string, ModInfo>(StringComparer.Ordinal);
            if (mods == null) return d;
            foreach (var m in mods) if (m != null && !string.IsNullOrEmpty(m.Guid)) d[m.Guid] = m;
            return d;
        }
    }
}
