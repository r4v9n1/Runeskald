namespace Runeskald.Pure
{
    /// <summary>What a synced entry writes into the player's config file.</summary>
    public static class ConfigSaveRules
    {
        /// <summary>
        /// The text saved for one entry. While server values are applied, the file keeps the player's own value
        /// (<paramref name="localText"/>), whatever is in force in memory; otherwise the value in force.
        /// </summary>
        public static string TextToSave(string inForceText, bool serverValuesApplied, bool hasLocal, string localText)
        {
            if (serverValuesApplied && hasLocal && localText != null) return localText;
            return inForceText;
        }
    }
}
