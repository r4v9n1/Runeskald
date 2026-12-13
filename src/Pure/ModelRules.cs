namespace Runeskald.Pure
{
    /// <summary>
    /// The rules of <c>Runeskald.Assets.ModelCheck</c>, free of the game so the tests can run them. Only rules that flagged none
    /// of the game's 4645 prefabs and caught every broken test model are here: a material that will draw pink
    /// (no shader, Unity's error shader, a shader this graphics card or API cannot run) and a build piece or item that is not
    /// networked. A Jotunn mock shader (name starting with JVLmock_) is a placeholder, reported as a note.
    /// </summary>
    internal static class ModelRules
    {
        internal const string ErrorShader = "Hidden/InternalErrorShader";
        internal const string MockPrefix = "JVLmock_";

        /// <summary>The line for one material slot, or null when it is fine. <paramref name="shader"/> is null when the material has none.</summary>
        internal static string Material(string where, string material, string shader, bool supported)
        {
            if (material == null) return null; // an empty slot is often filled by the game's own code (ragdolls): not reported
            if (StandInRules.IsStandIn(material) || StandInRules.IsStandIn(shader)) return null; // filled with the game's own when the prefab is added
            string m = where + ": material '" + material + "' ";
            if (shader == null) return m + "has no shader and will draw pink (is its shader in another asset bundle that is not loaded?)";
            if (shader == ErrorShader) return m + "will draw pink: its shader was not found when the bundle loaded (put the shader in the same bundle, or load the bundle that holds it first)";
            if (shader.StartsWith(MockPrefix, System.StringComparison.Ordinal)) return m + "uses the placeholder shader '" + shader + "' (note: it only draws right when a framework replaces it; Runeskald does not)";
            if (!supported) return m + "will draw pink: shader '" + shader + "' cannot run on this graphics card or graphics API (was it built for another platform or render pipeline?)";
            return null;
        }

        /// <summary>The line for a prefab that is a build piece or an item but has no ZNetView, or null.</summary>
        internal static string Network(string prefab, bool piece, bool item, bool zNetView)
        {
            if ((!piece && !item) || zNetView) return null;
            return prefab + ": " + (piece ? "build piece" : "item") + " has no ZNetView, so it is not saved with the world and other players do not see it (add a ZNetView to the prefab root)";
        }
    }
}
