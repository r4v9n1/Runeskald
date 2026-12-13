using System.Collections.Generic;

namespace Runeskald.Pure
{
    /// <summary>
    /// What a client says about its game next to its mod list (record 5 of the content report, Runeskald 1.3.0 on), so the
    /// server can judge the join before the game asks for the password.
    /// </summary>
    internal sealed class JoinTerms
    {
        /// <summary>The game version shown to the player, e.g. "1.0.32".</summary>
        internal string GameVersion = "";
        /// <summary>The game's network version: both sides must have the same one.</summary>
        internal uint NetworkVersion;
    }

    /// <summary>How much a refused player is told about the server's mods ([Join] RefusalReasons).</summary>
    internal enum RefusalDetail
    {
        /// <summary>Every mod to install, change or remove, with download links.</summary>
        Full = 0,
        /// <summary>Only how many mods do not match; the server's log has the full list.</summary>
        Short = 1,
    }

    internal static class JoinOrder
    {
        /// <summary>The first Runeskald version that sends <see cref="JoinTerms"/> and takes the server's config before the world is built.</summary>
        internal static readonly SemVer SinceVersion = new SemVer(1, 3, 0);
        /// <summary>The mod id of a problem with the game itself.</summary>
        internal const string GameGuid = "valheim";

        /// <summary>
        /// Server: whether a client may get the config before the game's own PeerInfo. An older client would apply it before
        /// its own join check ran.
        /// </summary>
        internal static bool ConfigFirst(SemVer? clientRuneskald)
        {
            return clientRuneskald.HasValue && clientRuneskald.Value >= SinceVersion;
        }

        /// <summary>The problem when the two games cannot play together (the game compares the network version only), else null.</summary>
        internal static CompatibilityProblem GameProblem(JoinTerms server, JoinTerms client)
        {
            if (server == null || client == null || server.NetworkVersion == client.NetworkVersion) return null;
            string text = "Valheim: the server runs " + Show(server) + ", you have " + Show(client) + ". "
                + (client.NetworkVersion < server.NetworkVersion
                    ? "Update Valheim to join this server."
                    : "Your game is newer. Ask the server admin to update the server.");
            return new CompatibilityProblem(GameGuid, text, ProblemAction.GameVersion, "Valheim", null, null);
        }

        private static string Show(JoinTerms t)
        {
            return (string.IsNullOrEmpty(t.GameVersion) ? "an unknown version" : t.GameVersion) + " (network version " + t.NetworkVersion + ")";
        }

        /// <summary>The refusal text under <see cref="RefusalDetail.Short"/>: game version lines in full, mods only counted.</summary>
        internal static string ShortText(IList<CompatibilityProblem> problems)
        {
            var lines = new List<string>();
            int mods = 0;
            if (problems != null)
                foreach (var p in problems)
                {
                    if (p.Action == ProblemAction.GameVersion) lines.Add(p.Message);
                    else mods++;
                }
            if (mods > 0) lines.Add((mods == 1 ? "1 mod does" : mods + " mods do") + " not match this server. Ask the server admin which mods and versions it needs.");
            return string.Join("\n", lines.ToArray());
        }
    }
}
