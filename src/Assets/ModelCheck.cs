using System.Collections.Generic;
using Runeskald.Pure;
using UnityEngine;

namespace Runeskald.Assets
{
    /// <summary>
    /// Checks your own models before you register them, for problems that are easy to miss in the Unity editor: materials
    /// that will draw pink in the game (the shader is in another bundle that is not loaded, or cannot run on this graphics
    /// card) and build pieces or items without a <c>ZNetView</c>. It only reads (shared materials and components), changes
    /// nothing and logs nothing: log the lines yourself, for example during development. An empty list means no problem was found.
    /// </summary>
    /// <example>
    /// <code>
    /// var bundle = ModAssets.LoadBundle("mymodels");
    /// foreach (string problem in ModelCheck.CheckBundle(bundle)) Logger.LogWarning(problem);
    /// </code>
    /// </example>
    public static class ModelCheck
    {
        /// <summary>The problems of one prefab and its children (inactive ones too), one line each, starting with the prefab's name.</summary>
        public static IList<string> Check(GameObject prefab)
        {
            var lines = new List<string>();
            if (prefab == null) { lines.Add("ModelCheck.Check: the prefab is null (was it found in the bundle?)"); return lines; }
            foreach (var r in prefab.GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer) continue;
                string where = prefab.name + PathOf(prefab.transform, r.transform);
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    if (m == null) continue;
                    var s = m.shader;
                    string line = ModelRules.Material(where, m.name, s == null ? null : s.name, s != null && s.isSupported);
                    if (line != null) lines.Add(line);
                }
            }
            string net = ModelRules.Network(prefab.name, prefab.GetComponent<Piece>() != null, prefab.GetComponent<ItemDrop>() != null, prefab.GetComponent<ZNetView>() != null);
            if (net != null) lines.Add(net);
            return lines;
        }

        /// <summary>
        /// The problems of every prefab in a bundle (named apart from Check so a mod that checks single prefabs needs no
    /// reference to Unity's AssetBundle module). This loads all of the bundle's prefabs at once (Unity's LoadAllAssets),
        /// so call it while developing or behind a setting, not on every start of a large bundle.
        /// </summary>
        public static IList<string> CheckBundle(AssetBundle bundle)
        {
            var lines = new List<string>();
            if (bundle == null) { lines.Add("ModelCheck.CheckBundle: the bundle is null (see the Runeskald log for why it did not load)"); return lines; }
            foreach (var go in bundle.LoadAllAssets<GameObject>()) lines.AddRange(Check(go));
            return lines;
        }

        private static string PathOf(Transform root, Transform t)
        {
            if (t == root) return "";
            string p = t.name;
            while (t.parent != null && t.parent != root) { t = t.parent; p = t.name + "/" + p; }
            return "/" + p;
        }
    }
}
