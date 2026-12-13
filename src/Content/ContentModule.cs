using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Runeskald.Core;
using Runeskald.Pure;
using UnityEngine;

namespace Runeskald.Content
{
    /// <summary>
    /// Content lifecycle. Register your content in <see cref="VanillaReady"/> (or any time before it); Runeskald puts it into
    /// every item table and prefab table the game builds (main menu and world), so nothing depends on start order.
    /// </summary>
    public static class ContentModule
    {
        private static bool _vanillaFired;
        private static int _inTableSetup;
        private static MethodInfo _updateRegisters;

        /// <summary>Once per game start, when the game's prefabs can be found and cloned. Register content here.</summary>
        public static event Action VanillaReady;
        /// <summary>Every time an item table (ObjectDB) is ready with all Runeskald content in it.</summary>
        public static event Action<ObjectDB> ObjectDBReady;
        /// <summary>Every time the world's prefab table (ZNetScene) is ready with all Runeskald content in it.</summary>
        public static event Action<ZNetScene> SceneReady;

        /// <summary>True after <see cref="VanillaReady"/> fired; registering later still works and is applied at once.</summary>
        public static bool IsVanillaReady { get { return _vanillaFired; } }

        internal static void Init()
        {
            var members = new List<MemberInfoCheck>
            {
                MemberInfoCheck.Method(typeof(ObjectDB), "UpdateRegisters", Type.EmptyTypes, out _updateRegisters),
                MemberInfoCheck.Field(typeof(ZNetScene), "m_namedPrefabs", out Prefabs.NamedPrefabsField),
            };
            var specs = new List<PatchSpec>
            {
                PatchSpec.Of(typeof(ObjectDB), "Awake", null, PatchKind.Postfix, typeof(ContentModule), nameof(ObjectDBPostfix)),
                PatchSpec.Of(typeof(ObjectDB), "CopyOtherDB", new[] { typeof(ObjectDB) }, PatchKind.Postfix, typeof(ContentModule), nameof(ObjectDBPostfix)),
                PatchSpec.Of(typeof(ZNetScene), "Awake", null, PatchKind.Prefix, typeof(ContentModule), nameof(ScenePrefix)),
                PatchSpec.Of(typeof(ZNetScene), "Awake", null, PatchKind.Postfix, typeof(ContentModule), nameof(ScenePostfix)),
            };
            Patches.Apply("Content", specs, members);
        }

        private static void ObjectDBPostfix(ObjectDB __instance)
        {
            if (__instance == null || __instance.m_items == null || __instance.m_items.Count == 0) return;
            Prefabs.ForgetLoadedIndex(); // a new item table: assets may have loaded since the last lookup
            _inTableSetup++;
            try
            {
                if (!_vanillaFired)
                {
                    _vanillaFired = true;
                    SafeEvents.Invoke(VanillaReady, "ContentModule.VanillaReady");
                }
            }
            finally { _inTableSetup--; }
            // Content registered in VanillaReady went in no table yet (ApplyLive waits while a table is set up): add it all now, once.
            Apply(__instance);
        }

        /// <summary>Puts all registered items, effects, recipes and pieces into one item table.</summary>
        internal static void Apply(ObjectDB db)
        {
            // Content registered by an ObjectDBReady handler calls ApplyLive, which would enter Apply again and fire
            // ObjectDBReady again (endless when the handler registers each time). It is put in once more instead.
            if (_applying > 0) { _applyAgain = true; return; }
            _applying++;
            try
            {
                InjectAll(db);
                SafeEvents.Invoke(ObjectDBReady, db, "ContentModule.ObjectDBReady");
                if (_applyAgain) { _applyAgain = false; InjectAll(db); }
            }
            finally { _applying--; _applyAgain = false; }
        }

        private static int _applying;
        private static bool _applyAgain;

        private static void InjectAll(ObjectDB db)
        {
            try
            {
                bool changed = Items.InjectInto(db);
                changed |= StatusEffects.InjectInto(db);
                if (changed) _updateRegisters.Invoke(db, null);
                Recipes.InjectInto(db);
                Pieces.InjectInto(db);
            }
            catch (Exception e) { Log.Error("Adding content to the item table failed: " + e); }
        }

        private static void ScenePrefix(ZNetScene __instance)
        {
            Prefabs.ForgetLoadedIndex();
            try { Prefabs.InjectBeforeAwake(__instance); }
            catch (Exception e) { Log.Error("Adding prefabs to the world failed: " + e); }
        }

        private static void ScenePostfix(ZNetScene __instance)
        {
            try { Assets.GameAssets.WorldReady(false); }
            catch (Exception e) { Log.Error("Filling game assets failed: " + e); }
            try { Conversions.InjectInto(__instance); }
            catch (Exception e) { Log.Error("Adding station conversions failed: " + e); }
            SafeEvents.Invoke(SceneReady, __instance, "ContentModule.SceneReady");
        }

        /// <summary>Applies to the live tables at once (for content registered after the world loaded).</summary>
        internal static void ApplyLive()
        {
            if (!Patches.IsActive("Content")) return;
            if (_inTableSetup > 0) return; // the table being set up gets everything, with one ObjectDBReady, when setup ends
            if (ObjectDB.instance != null && ObjectDB.instance.m_items.Count > 0) Apply(ObjectDB.instance);
            if (ZNetScene.instance != null) Conversions.InjectInto(ZNetScene.instance);
        }

        internal static string Owner(Assembly a) { return a == null ? "unknown" : a.GetName().Name; }

        /// <summary>
        /// Every piece of content registered through Runeskald in this game (items, pieces, networked prefabs, recipes, status
        /// effects, conversions, skills), identity only, with the owning mod's plugin GUID. Compared with the server's at join.
        /// A read-only view: the join check's own list cannot be changed through it.
        /// </summary>
        public static IEnumerable<ContentEntry> Entries { get { return ContentRegistry.Snapshot().AsReadOnly(); } }

        /// <summary>
        /// Per-mod fingerprint of <see cref="Entries"/> (what the join content check compares). A new copy on each read:
        /// changing it changes nothing in the join check.
        /// </summary>
        public static ContentHashes Fingerprint { get { return ContentFingerprint.Copy(ContentRegistry.Hashes()); } }
    }

    /// <summary>Custom items.</summary>
    public static class Items
    {
        private static readonly List<GameObject> List = new List<GameObject>();

        /// <summary>Adds an item prefab (must have an ItemDrop), optionally with a recipe. Safe to call more than once.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool Add(GameObject itemPrefab, RecipeDef recipe = null)
        {
            return Add(itemPrefab, recipe, Assembly.GetCallingAssembly());
        }

        // The calling mod is owner; the prefab and the recipe are registered as its own.
        internal static bool Add(GameObject itemPrefab, RecipeDef recipe, Assembly owner)
        {
            if (itemPrefab == null) throw new ArgumentNullException("itemPrefab");
            if (itemPrefab.GetComponent<ItemDrop>() == null) { Log.Error("'" + itemPrefab.name + "' has no ItemDrop; not an item."); return false; }
            if (!List.Contains(itemPrefab))
            {
                if (!Prefabs.Register(itemPrefab, owner, ContentKind.Item)) return false;
                List.Add(itemPrefab);
            }
            if (recipe != null) { if (string.IsNullOrEmpty(recipe.Item)) recipe.Item = itemPrefab.name; Recipes.Add(recipe, owner); }
            ContentModule.ApplyLive();
            return true;
        }

        private static string SharedName(GameObject item)
        {
            var drop = item.GetComponent<ItemDrop>();
            string n = drop != null && drop.m_itemData != null && drop.m_itemData.m_shared != null ? drop.m_itemData.m_shared.m_name : null;
            return string.IsNullOrEmpty(n) ? null : n;
        }

        internal static bool InjectInto(ObjectDB db)
        {
            bool changed = false;
            HashSet<string> names = null;
            Dictionary<string, string> shared = null; // shared (display and stacking) name -> prefab name
            foreach (var item in List)
            {
                if (item == null || db.m_items.Contains(item)) continue;
                if (names == null)
                {
                    names = new HashSet<string>(StringComparer.Ordinal);
                    shared = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var i in db.m_items)
                    {
                        if (i == null) continue;
                        names.Add(i.name);
                        string sn = SharedName(i);
                        if (sn != null && !shared.ContainsKey(sn)) shared[sn] = i.name;
                    }
                }
                if (names.Contains(item.name)) { Log.WarnOnce("dupitem:" + item.name, "Item '" + item.name + "' already exists in the item table; the other one is kept."); continue; }
                string mine = SharedName(item);
                string other;
                if (mine != null && shared.TryGetValue(mine, out other))
                {
                    // The game stacks, counts and pays recipe costs by this name: the two items would merge in inventories.
                    Log.WarnOnce("dupshared:" + item.name, "Item '" + item.name + "' has the same item name '" + mine + "' as '" + other +
                        "' (a clone keeps its source's name); not added. Set ItemDrop.m_itemData.m_shared.m_name to a name of its own.");
                    continue;
                }
                names.Add(item.name);
                if (mine != null) shared[mine] = item.name;
                db.m_items.Add(item);
                changed = true;
            }
            return changed;
        }
    }

    /// <summary>Custom status effects.</summary>
    public static class StatusEffects
    {
        private static readonly List<StatusEffect> List = new List<StatusEffect>();

        /// <summary>Adds a status effect to every item table. Safe to call more than once.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Add(StatusEffect effect)
        {
            if (effect == null) throw new ArgumentNullException("effect");
            ContentRegistry.Record(Assembly.GetCallingAssembly(), ContentKind.StatusEffect, effect.name);
            if (!List.Contains(effect)) List.Add(effect);
            ContentModule.ApplyLive();
        }

        internal static bool InjectInto(ObjectDB db)
        {
            bool changed = false;
            foreach (var se in List)
            {
                if (se == null || db.m_StatusEffects.Contains(se)) continue;
                if (db.GetStatusEffect(se.NameHash()) != null) { Log.WarnOnce("dupse:" + se.name, "Status effect '" + se.name + "' already exists; the other one is kept."); continue; }
                db.m_StatusEffects.Add(se);
                changed = true;
            }
            return changed;
        }
    }

    /// <summary>Recipes: add new ones, disable or change existing ones (by recipe name).</summary>
    public static class Recipes
    {
        private static readonly Dictionary<string, RecipeDef> Defs = new Dictionary<string, RecipeDef>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Recipe> Built = new Dictionary<string, Recipe>(StringComparer.Ordinal);
        private static readonly Dictionary<string, List<Action<Recipe>>> Edits = new Dictionary<string, List<Action<Recipe>>>(StringComparer.Ordinal);

        /// <summary>Adds (or replaces, by recipe name) a recipe. The name defaults to "Recipe_" + item.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Add(RecipeDef def)
        {
            Add(def, Assembly.GetCallingAssembly());
        }

        // The calling mod is owner (Items.Add passes its own caller).
        internal static void Add(RecipeDef def, Assembly owner)
        {
            if (def == null) throw new ArgumentNullException("def");
            if (string.IsNullOrEmpty(def.Item)) throw new ArgumentException("RecipeDef.Item is empty");
            if (string.IsNullOrEmpty(def.Name)) def.Name = "Recipe_" + def.Item;
            Defs[def.Name] = def;
            ContentRegistry.Record(owner, ContentKind.Recipe, def.Name);
            ContentModule.ApplyLive();
        }

        /// <summary>Turns off a recipe (vanilla or modded) by its name, e.g. "Recipe_Club".</summary>
        public static void Disable(string recipeName) { Edit(recipeName, r => r.m_enabled = false); }

        /// <summary>Changes a recipe each time the item table is built. The action must be safe to run more than once.</summary>
        public static void Edit(string recipeName, Action<Recipe> edit)
        {
            if (string.IsNullOrEmpty(recipeName) || edit == null) throw new ArgumentException("recipe name and edit are required");
            List<Action<Recipe>> list;
            if (!Edits.TryGetValue(recipeName, out list)) Edits[recipeName] = list = new List<Action<Recipe>>();
            list.Add(edit);
            ContentModule.ApplyLive();
        }

        internal static void InjectInto(ObjectDB db)
        {
            foreach (var def in Defs.Values)
            {
                var recipe = Build(def, db);
                if (recipe == null) continue;
                if (!db.m_recipes.Contains(recipe))
                {
                    bool clash = false;
                    foreach (var r in db.m_recipes) if (r != null && r.name == recipe.name) { clash = true; break; }
                    if (clash) { Log.WarnOnce("duprecipe:" + recipe.name, "Recipe '" + recipe.name + "' already exists; the other one is kept."); continue; }
                    db.m_recipes.Add(recipe);
                }
            }
            if (Edits.Count == 0) return;
            foreach (var r in db.m_recipes)
            {
                List<Action<Recipe>> list;
                if (r == null || !Edits.TryGetValue(r.name, out list)) continue;
                foreach (var edit in list)
                {
                    try { edit(r); } catch (Exception e) { Log.Error("Edit of recipe '" + r.name + "' failed: " + e); }
                }
            }
        }

        private static Recipe Build(RecipeDef def, ObjectDB db)
        {
            var itemGo = db.GetItemPrefab(def.Item);
            var item = itemGo != null ? itemGo.GetComponent<ItemDrop>() : null;
            if (item == null) { Log.WarnOnce("recipeitem:" + def.Name, "Recipe '" + def.Name + "': item '" + def.Item + "' does not exist; recipe skipped."); return null; }
            Piece.Requirement[] reqs;
            if (!Requirements.Resolve(def.Requirements, db, "recipe '" + def.Name + "'", out reqs)) return null;
            CraftingStation station = null, repair = null;
            if (!string.IsNullOrEmpty(def.CraftingStation) && (station = Prefabs.Find<CraftingStation>(def.CraftingStation)) == null)
            { Log.WarnOnce("recipestation:" + def.Name, "Recipe '" + def.Name + "': crafting station '" + def.CraftingStation + "' does not exist; recipe skipped."); return null; }
            if (!string.IsNullOrEmpty(def.RepairStation)) repair = Prefabs.Find<CraftingStation>(def.RepairStation);

            Recipe recipe;
            if (!Built.TryGetValue(def.Name, out recipe) || recipe == null)
            {
                recipe = ScriptableObject.CreateInstance<Recipe>();
                recipe.name = def.Name;
                Built[def.Name] = recipe;
            }
            recipe.m_item = item;
            recipe.m_amount = Math.Max(1, def.Amount);
            recipe.m_enabled = def.Enabled;
            recipe.m_craftingStation = station;
            recipe.m_repairStation = repair;
            recipe.m_minStationLevel = Math.Max(1, def.MinStationLevel);
            recipe.m_requireOnlyOneIngredient = def.RequireOnlyOneIngredient;
            recipe.m_qualityResultAmountMultiplier = def.QualityResultAmountMultiplier;
            recipe.m_listSortWeight = def.ListSortWeight;
            recipe.m_resources = reqs;
            return recipe;
        }
    }

    internal static class Requirements
    {
        internal static bool Resolve(List<RequirementDef> defs, ObjectDB db, string what, out Piece.Requirement[] result)
        {
            result = new Piece.Requirement[defs == null ? 0 : defs.Count];
            for (int i = 0; i < result.Length; i++)
            {
                var d = defs[i];
                var go = d == null ? null : db.GetItemPrefab(d.Item);
                var drop = go != null ? go.GetComponent<ItemDrop>() : null;
                if (drop == null)
                {
                    Log.WarnOnce("req:" + what + ":" + (d == null ? "" : d.Item), what + ": cost item '" + (d == null ? "(null)" : d.Item) + "' does not exist; skipped.");
                    return false;
                }
                result[i] = new Piece.Requirement { m_resItem = drop, m_amount = d.Amount, m_amountPerLevel = d.AmountPerLevel, m_recover = d.Recover };
            }
            return true;
        }
    }

    /// <summary>Build pieces in a tool's build menu.</summary>
    public static class Pieces
    {
        private sealed class Entry { public GameObject Prefab; public PieceDef Def; }
        private static readonly List<Entry> List = new List<Entry>();

        /// <summary>Adds a piece prefab (must have a Piece) to a build menu. Safe to call more than once.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool Add(GameObject piecePrefab, PieceDef def = null)
        {
            return Add(piecePrefab, def, Assembly.GetCallingAssembly());
        }

        // The calling mod is owner; the prefab is registered as its own.
        internal static bool Add(GameObject piecePrefab, PieceDef def, Assembly owner)
        {
            if (piecePrefab == null) throw new ArgumentNullException("piecePrefab");
            if (piecePrefab.GetComponent<Piece>() == null) { Log.Error("'" + piecePrefab.name + "' has no Piece; not a build piece."); return false; }
            foreach (var e in List) if (e.Prefab == piecePrefab) { e.Def = def ?? e.Def; ContentModule.ApplyLive(); return true; }
            if (!Prefabs.Register(piecePrefab, owner, ContentKind.Piece)) return false;
            List.Add(new Entry { Prefab = piecePrefab, Def = def ?? new PieceDef() });
            ContentModule.ApplyLive();
            return true;
        }

        /// <summary>The piece prefab registered under this name, or null.</summary>
        public static GameObject Get(string name)
        {
            foreach (var e in List) if (e.Prefab != null && e.Prefab.name == name) return e.Prefab;
            return null;
        }

        internal static void InjectInto(ObjectDB db)
        {
            foreach (var e in List)
            {
                if (e.Prefab == null) continue;
                var piece = e.Prefab.GetComponent<Piece>();
                var def = e.Def;
                var toolGo = db.GetItemPrefab(def.Table);
                var tool = toolGo != null ? toolGo.GetComponent<ItemDrop>() : null;
                var table = tool != null ? tool.m_itemData.m_shared.m_buildPieces : null;
                if (table == null) { Log.WarnOnce("piecetable:" + e.Prefab.name, "Piece '" + e.Prefab.name + "': '" + def.Table + "' has no build menu; skipped."); continue; }

                if (def.Requirements != null && def.Requirements.Count > 0)
                {
                    Piece.Requirement[] reqs;
                    if (!Requirements.Resolve(def.Requirements, db, "piece '" + e.Prefab.name + "'", out reqs)) continue;
                    piece.m_resources = reqs;
                }
                if (!string.IsNullOrEmpty(def.CraftingStation))
                {
                    var station = Prefabs.Find<CraftingStation>(def.CraftingStation);
                    if (station == null) { Log.WarnOnce("piecestation:" + e.Prefab.name, "Piece '" + e.Prefab.name + "': station '" + def.CraftingStation + "' does not exist; skipped."); continue; }
                    piece.m_craftingStation = station;
                }
                if (def.Category.HasValue) piece.m_category = def.Category.Value;
                if (!string.IsNullOrEmpty(def.Name)) piece.m_name = def.Name;
                if (def.Description != null) piece.m_description = def.Description;
                if (!table.m_pieces.Contains(e.Prefab)) table.m_pieces.Add(e.Prefab);
            }
        }
    }

    /// <summary>Fermenter, smelter-type and cooking station conversions, by prefab names. Duplicates are never added twice.</summary>
    public static class Conversions
    {
        private enum Kind { Fermenter, Smelter, Cooking }
        private sealed class Def { public Kind Kind; public string Station, From, To; public int Produced; public float CookTime; }
        private static readonly List<Def> List = new List<Def>();

        /// <summary>Fermenter conversion: <paramref name="from"/> becomes <paramref name="producedItems"/> of <paramref name="to"/>.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void AddFermenter(string from, string to, int producedItems = 6, string station = "fermenter")
        { Add(new Def { Kind = Kind.Fermenter, Station = station, From = from, To = to, Produced = Math.Max(1, producedItems) }, Assembly.GetCallingAssembly()); }

        /// <summary>Smelter-type stations: "smelter", "blastfurnace", "charcoal_kiln", "windmill", "piece_spinningwheel", "eitrrefinery".</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void AddSmelter(string from, string to, string station = "smelter")
        { Add(new Def { Kind = Kind.Smelter, Station = station, From = from, To = to }, Assembly.GetCallingAssembly()); }

        /// <summary>Cooking stations: "piece_cookingstation", "piece_cookingstation_iron", "piece_oven".</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void AddCooking(string from, string to, float cookTime = 25f, string station = "piece_cookingstation")
        { Add(new Def { Kind = Kind.Cooking, Station = station, From = from, To = to, CookTime = Math.Max(0.1f, cookTime) }, Assembly.GetCallingAssembly()); }

        private static void Add(Def d, Assembly owner)
        {
            if (string.IsNullOrEmpty(d.Station) || string.IsNullOrEmpty(d.From) || string.IsNullOrEmpty(d.To)) throw new ArgumentException("station, from and to are required");
            ContentRegistry.Record(owner, ContentKind.Conversion, d.Station + ":" + d.From + ">" + d.To);
            foreach (var x in List) if (x.Kind == d.Kind && x.Station == d.Station && x.From == d.From && x.To == d.To) return;
            List.Add(d);
            ContentModule.ApplyLive();
        }

        internal static void InjectInto(ZNetScene scene)
        {
            foreach (var d in List)
            {
                var stationGo = scene.GetPrefab(d.Station);
                var from = Item(d.From);
                var to = Item(d.To);
                if (stationGo == null || from == null || to == null)
                {
                    Log.WarnOnce("conv:" + d.Station + d.From + d.To, "Conversion " + d.From + " -> " + d.To + " at " + d.Station + ": " +
                        (stationGo == null ? "station" : from == null ? "input item" : "output item") + " not found; skipped.");
                    continue;
                }
                switch (d.Kind)
                {
                    case Kind.Fermenter:
                    {
                        var f = stationGo.GetComponent<Fermenter>();
                        if (f == null) { NotAStation(d, "fermenter"); break; }
                        if (AlreadyConverts(d, to, f.m_conversion.Find(c => c.m_from != null && c.m_from.name == from.name), c => c.m_to)) break;
                        f.m_conversion.Add(new Fermenter.ItemConversion { m_from = from, m_to = to, m_producedItems = d.Produced });
                        break;
                    }
                    case Kind.Smelter:
                    {
                        var s = stationGo.GetComponent<Smelter>();
                        if (s == null) { NotAStation(d, "smelter-type station"); break; }
                        if (AlreadyConverts(d, to, s.m_conversion.Find(c => c.m_from != null && c.m_from.name == from.name), c => c.m_to)) break;
                        s.m_conversion.Add(new Smelter.ItemConversion { m_from = from, m_to = to });
                        break;
                    }
                    default:
                    {
                        var c2 = stationGo.GetComponent<CookingStation>();
                        if (c2 == null) { NotAStation(d, "cooking station"); break; }
                        if (AlreadyConverts(d, to, c2.m_conversion.Find(c => c.m_from != null && c.m_from.name == from.name), c => c.m_to)) break;
                        c2.m_conversion.Add(new CookingStation.ItemConversion { m_from = from, m_to = to, m_cookTime = d.CookTime });
                        break;
                    }
                }
            }
        }

        private static void NotAStation(Def d, string kind)
        {
            Log.WarnOnce("conv-kind:" + d.Station + ":" + d.From, "Conversion " + d.From + " -> " + d.To + ": '" + d.Station + "' is not a " + kind + "; skipped.");
        }

        /// <summary>
        /// True when the station already converts this input. Silent when it already makes the same output (added by us
        /// earlier: station prefabs keep their lists between worlds); logged once when it makes something else, which wins.
        /// </summary>
        private static bool AlreadyConverts<T>(Def d, ItemDrop to, T existing, Func<T, ItemDrop> output) where T : class
        {
            if (existing == null) return false;
            var current = output(existing);
            if (current == null || current.name != to.name)
                Log.WarnOnce("conv-taken:" + d.Station + ":" + d.From, "Conversion " + d.From + " -> " + d.To + " at " + d.Station + ": " + d.From +
                    " already converts to " + (current != null ? current.name : "nothing") + " there (the game or another mod); that one is kept.");
            return true;
        }

        private static ItemDrop Item(string name)
        {
            var go = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(name) : null;
            if (go == null) go = Prefabs.Find(name);
            return go != null ? go.GetComponent<ItemDrop>() : null;
        }
    }
}
