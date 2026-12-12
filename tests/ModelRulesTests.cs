using Runeskald.Pure;

namespace Runeskald.Tests
{
    internal static partial class Program
    {
        private static void ModelRulesWork()
        {
            Check(ModelRules.Material("Box", "Wood", "Standard", true) == null, "supported shader: no line");
            Check(ModelRules.Material("Box", null, null, false) == null, "empty slot: not reported (the game fills some at run time)");
            string none = ModelRules.Material("Box/lid", "Wood", null, false);
            Check(none != null && none.StartsWith("Box/lid: material 'Wood' has no shader and will draw pink", System.StringComparison.Ordinal), "no shader: " + none);
            string err = ModelRules.Material("Box", "Wood", "Hidden/InternalErrorShader", false);
            Check(err != null && err.Contains("will draw pink: its shader was not found when the bundle loaded"), "error shader: " + err);
            string uns = ModelRules.Material("Box", "Wood", "My/MetalOnly", false);
            Check(uns != null && uns.Contains("will draw pink: shader 'My/MetalOnly' cannot run on this graphics card"), "unsupported: " + uns);
            string mock = ModelRules.Material("Box", "Wood", "JVLmock_Custom/Piece", true);
            Check(mock != null && mock.Contains("placeholder shader 'JVLmock_Custom/Piece' (note:") && !mock.Contains("pink"), "mock note: " + mock);
            Check(ModelRules.Material("Box", "Wood", "JVLmock_Custom/Piece", false).Contains("placeholder"), "mock wins over unsupported");
            Check(ModelRules.Material("Box", "Wood", "jvlmock_x", true) == null, "mock prefix is case-sensitive like Jotunn");

            Check(ModelRules.Network("Box", false, false, false) == null, "plain model: no network line");
            Check(ModelRules.Network("Box", true, false, true) == null, "piece with ZNetView: fine");
            string piece = ModelRules.Network("Box", true, false, false);
            Check(piece == "Box: build piece has no ZNetView, so it is not saved with the world and other players do not see it (add a ZNetView to the prefab root)", "piece line: " + piece);
            Check(ModelRules.Network("Axe", false, true, false).StartsWith("Axe: item has no ZNetView", System.StringComparison.Ordinal), "item line");
        }
    }
}
