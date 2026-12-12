using System.Collections.Generic;
using System.Linq;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace RspProbe
{
    /// <summary>
    /// Test-profile probe for the Preloader asset view (never shipped): adds content with known faults the way code-only
    /// mods do (clones of game prefabs), and with "spawn" in its folder puts its item in the inventory and on the ground so
    /// a later run without this probe shows a removed mod's objects and items.
    ///   RSP_ProbeSword: no icon, untranslated name; also registered a second time in ZNetScene (duplicate name)
    ///   RSP_ProbeAxe:   same item name token as the game's AxeBronze
    ///   Recipe_RSP_ProbeSword: one ingredient missing
    /// </summary>
    [BepInPlugin("r4v9n1.rspprobe.content", "RSP Content Probe", "0.0.1")]
    public sealed class ContentProbePlugin : BaseUnityPlugin
    {
        internal static bool Spawn;
        internal static GameObject Holder;
        internal static GameObject Sword, Axe, SwordTwin;

        private void Awake()
        {
            Spawn = System.IO.File.Exists(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Info.Location), "spawn"));
            Holder = new GameObject("RSP_ContentProbe_Holder");
            Holder.SetActive(false);
            DontDestroyOnLoad(Holder);
            var h = new Harmony("r4v9n1.rspprobe.content");
            h.Patch(AccessTools.Method(typeof(ObjectDB), "Awake"), postfix: new HarmonyMethod(typeof(ContentPatches), "DbAwake"));
            h.Patch(AccessTools.Method(typeof(ObjectDB), "CopyOtherDB"), postfix: new HarmonyMethod(typeof(ContentPatches), "DbCopy"));
            h.Patch(AccessTools.Method(typeof(ZNetScene), "Awake"), postfix: new HarmonyMethod(typeof(ContentPatches), "SceneAwake"));
            h.Patch(AccessTools.Method(typeof(Player), "OnSpawned"), postfix: new HarmonyMethod(typeof(ContentPatches), "Spawned"));
        }

        internal static GameObject Clone(GameObject template, string name)
        {
            GameObject c = Object.Instantiate(template, Holder.transform);
            c.name = name;
            return c;
        }

        internal static void MakeClones(System.Func<string, GameObject> find)
        {
            if (Sword != null) return;
            GameObject sword = find("SwordIron"), axe = find("AxeBronze");
            if (sword == null || axe == null) return;
            Sword = Clone(sword, "RSP_ProbeSword");
            var shared = Sword.GetComponent<ItemDrop>().m_itemData.m_shared;
            shared.m_icons = new Sprite[0];
            shared.m_name = "$rsp_probe_sword";
            Axe = Clone(axe, "RSP_ProbeAxe");
            SwordTwin = Clone(sword, "RSP_ProbeSword");
        }
    }

    internal static class ContentPatches
    {
        private static void DbAwake(ObjectDB __instance) { AddToDb(__instance); }

        private static void DbCopy(ObjectDB __instance) { AddToDb(__instance); }

        private static void AddToDb(ObjectDB db)
        {
            ContentProbePlugin.MakeClones(n => db.m_items.FirstOrDefault(i => i != null && i.name == n));
            if (ContentProbePlugin.Sword == null) return;
            if (!db.m_items.Contains(ContentProbePlugin.Sword)) db.m_items.Add(ContentProbePlugin.Sword);
            if (!db.m_items.Contains(ContentProbePlugin.Axe)) db.m_items.Add(ContentProbePlugin.Axe);
            if (!db.m_recipes.Any(r => r != null && r.name == "Recipe_RSP_ProbeSword"))
            {
                Recipe r = ScriptableObject.CreateInstance<Recipe>();
                r.name = "Recipe_RSP_ProbeSword";
                r.m_item = ContentProbePlugin.Sword.GetComponent<ItemDrop>();
                r.m_resources = new[] { new Piece.Requirement { m_resItem = null, m_amount = 2 } };
                db.m_recipes.Add(r);
            }
            AccessTools.Method(typeof(ObjectDB), "UpdateRegisters").Invoke(db, null);
        }

        private static void SceneAwake(ZNetScene __instance)
        {
            ContentProbePlugin.MakeClones(n => __instance.m_prefabs.FirstOrDefault(p => p != null && p.name == n));
            if (ContentProbePlugin.Sword == null) return;
            var named = (Dictionary<int, GameObject>)AccessTools.Field(typeof(ZNetScene), "m_namedPrefabs").GetValue(__instance);
            foreach (GameObject g in new[] { ContentProbePlugin.Sword, ContentProbePlugin.Axe })
            {
                __instance.m_prefabs.Add(g);
                named[g.name.GetStableHashCode()] = g;
            }
            __instance.m_prefabs.Add(ContentProbePlugin.SwordTwin); // a second registration under the same name
        }

        private static bool _spawned;

        private static void Spawned(Player __instance)
        {
            if (!ContentProbePlugin.Spawn || _spawned || __instance != Player.m_localPlayer || ContentProbePlugin.Sword == null) return;
            _spawned = true;
            __instance.GetInventory().AddItem(ContentProbePlugin.Sword, 1);
            Vector3 at = __instance.transform.position + __instance.transform.forward * 2f + Vector3.up;
            Object.Instantiate(ContentProbePlugin.Sword, at, Quaternion.identity);
            Debug.Log("RSP Content Probe: RSP_ProbeSword put in the inventory and on the ground");
        }
    }
}
