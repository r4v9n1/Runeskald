using System.Collections.Generic;

namespace Runeskald.Content
{
    /// <summary>One crafting or building cost, by item prefab name (resolved when the game's item table is ready).</summary>
    public sealed class RequirementDef
    {
        public string Item;
        public int Amount = 1;
        public int AmountPerLevel;
        public bool Recover = true;

        public RequirementDef() { }
        public RequirementDef(string item, int amount, int amountPerLevel = 0, bool recover = true)
        {
            Item = item; Amount = amount; AmountPerLevel = amountPerLevel; Recover = recover;
        }
    }

    /// <summary>A crafting recipe for an item, by names.</summary>
    public sealed class RecipeDef
    {
        /// <summary>Unique recipe name, e.g. "Recipe_MyMead". Defaults to "Recipe_" + Item.</summary>
        public string Name;
        /// <summary>Prefab name of the crafted item.</summary>
        public string Item;
        public int Amount = 1;
        /// <summary>Crafting station piece name (e.g. "piece_workbench", "forge", "piece_cauldron"); empty = craftable by hand.</summary>
        public string CraftingStation;
        public string RepairStation;
        public int MinStationLevel = 1;
        public bool Enabled = true;
        public bool RequireOnlyOneIngredient;
        public float QualityResultAmountMultiplier = 1f;
        public int ListSortWeight = 100;
        public List<RequirementDef> Requirements = new List<RequirementDef>();
    }

    /// <summary>Where and how a build piece appears.</summary>
    public sealed class PieceDef
    {
        /// <summary>Item prefab whose build menu gets the piece: "Hammer", "Hoe", "Cultivator", "Feaster" or a mod's tool.</summary>
        public string Table = "Hammer";
        public Piece.PieceCategory? Category;
        /// <summary>Station needed nearby to build (e.g. "piece_workbench"); empty keeps the prefab's own.</summary>
        public string CraftingStation;
        /// <summary>Build costs; when empty the prefab's own costs stay.</summary>
        public List<RequirementDef> Requirements = new List<RequirementDef>();
        /// <summary>Optional new display name or token ("$piece_mychest").</summary>
        public string Name;
        public string Description;
    }
}
