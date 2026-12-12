using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using Runeskald;
using Runeskald.Admin;
using Runeskald.Assets;
using Runeskald.Commands;
using Runeskald.Compat;
using Runeskald.Content;
using Runeskald.Data;
using Runeskald.Input;
using Runeskald.Localization;
using Runeskald.Map;
using Runeskald.Net;
using Runeskald.Pure;
using Runeskald.Shared;
using Runeskald.State;
using Runeskald.Sync;
using Runeskald.UI;
using UnityEngine;

namespace RuneskaldExample
{
    // One small mod that uses each main Runeskald module. Try it: F8 opens its window, "example_visits" asks the server
    // how often players joined this world, "example_pin" marks your position on the map, and the cauldron brews
    // "Example mead". "example_state" reads and changes the synced-state board. Each block below names the module it shows.
    [BepInPlugin(Guid, "RuneskaldExample", Version)]
    [BepInDependency(RuneskaldPlugin.Guid, "1.0.1")]
    // Compat: server and clients must run this mod with the same major and minor version.
    [RuneskaldMod(ModRequirement.EveryoneMustHave, VersionMatch.Minor)]
    public class ExamplePlugin : BaseUnityPlugin
    {
        public const string Guid = "r4v9n1.runeskald.example";
        public const string Version = "1.0.0";

        private ConfigEntry<int> honeyCost;
        private ConfigEntry<KeyboardShortcut> windowKey;
        private Channel visits;
        private Skills.SkillType brewing;
        private GameObject window;
        // Shared: the chests this mod wants while the inventory window is open (asked for in the background).
        private readonly OwnershipSet nearChests = new OwnershipSet(Guid);
        private float nextChestScan;
        private StateStore board;
        private StateStore adminBoard;

        private void Awake()
        {
            // Sync: the server decides the recipe cost; clients use its value for the session.
            honeyCost = Config.Bind("Recipe", "HoneyCost", 3, "Honey needed for Example mead (the server's value is used)");
            ModConfig sync = ConfigSync.For(this);
            sync.Add(honeyCost);

            // Localization: words for every text the mod shows (English is the fallback for other languages).
            Translations.Add("English", new Dictionary<string, string>
            {
                { "example_mead", "Example mead" },
                { "example_welcome", "Runeskald example is running" },
                { "example_window", "Runeskald example" },
            });

            // Skills: a custom skill that is kept in the character file.
            brewing = CustomSkills.Add(new SkillDefinition { Identifier = Guid + ".Brewing", Name = "Brewing", Description = "Raised by the example_brew command" });

            // Content: a new item cloned from a game item, with a cauldron recipe whose cost comes from the synced setting.
            ContentModule.VanillaReady += () => sync.WhenReady(AddMead);

            // Session and Data: a counter in the character file, shown when the player spawns.
            Session.LocalPlayerSpawned += () =>
            {
                ModPlayerData data = PlayerData.For(Guid);
                int spawns = data.GetInt("spawns", 0) + 1;
                data.Set("spawns", spawns);
                GameMessages.Center(Translations.Localize("$example_welcome") + " (" + spawns + ")");
                AskVisits();
            };

            // Net and Data: the server counts joins in the world save and answers a request with the count.
            visits = RuneNet.RegisterRequests(Guid + ".visits", (from, request) =>
            {
                ModWorldData world = WorldData.For(Guid);
                int count = world.GetInt("visits", 0) + 1;
                world.Set("visits", count);
                var reply = new ZPackage();
                reply.Write(count);
                return reply;
            });

            // Input and UI: F8 opens a small window that blocks player input while it is open.
            windowKey = Config.Bind("Keys", "Window", new KeyboardShortcut(KeyCode.F8), "Opens the example window");
            Hotkeys.Add(windowKey, ToggleWindow);

            // Commands: one runs on the server, two run where they are typed.
            AddStateStores();

            ModCommands.Add(new CommandDef { Name = "example_visits", Description = "Asks the server how often players joined this world", Access = CommandAccess.Anyone, Target = CommandTarget.Local, Run = c => AskVisits() });
            ModCommands.Add(new CommandDef
            {
                Name = "example_pin", Description = "Pins your position on the map", Access = CommandAccess.Anyone, Target = CommandTarget.Local,
                Run = c =>
                {
                    // Map: a pin with a name.
                    if (Player.m_localPlayer == null) { c.Reply("No player"); return; }
                    MapPins.Add(Player.m_localPlayer.transform.position, c.Arg(0, "Example pin"));
                    c.Reply("Pinned");
                },
            });
            ModCommands.Add(new CommandDef
            {
                Name = "example_brew", Description = "Raises the Brewing skill a little", Access = CommandAccess.AdminOnly, Target = CommandTarget.Local,
                Run = c =>
                {
                    if (Player.m_localPlayer == null) { c.Reply("No player"); return; }
                    CustomSkills.Raise(Player.m_localPlayer, brewing, c.ArgFloat(0, 1f));
                    c.Reply("Brewing level " + CustomSkills.GetLevel(Player.m_localPlayer, brewing).ToString("0.0"));
                },
            });
            ModCommands.Add(new CommandDef
            {
                Name = "example_take", Description = "Takes one item from the nearest chest, safely in multiplayer", Access = CommandAccess.Anyone, Target = CommandTarget.Local,
                Run = c =>
                {
                    // Shared: ask the chest's owner for it, change it only once it is ours (never ClaimOwnership).
                    var player = Player.m_localPlayer;
                    Container chest = player == null ? null : NearestChest(player.transform.position, 5f);
                    if (chest == null) { c.Reply("No chest within 5 m"); return; }
                    var view = chest.GetComponent<ZNetView>();
                    SharedObjects.RequestOwnership(view,
                        () =>
                        {
                            if (chest == null || !SharedObjects.IsMine(view) || player == null) return;
                            var items = chest.GetInventory().GetAllItems();
                            if (items.Count == 0) { GameMessages.Center("The chest is empty"); return; }
                            ItemDrop.ItemData item = items[0];
                            ItemDrop.ItemData one = item.Clone();
                            one.m_stack = 1;
                            if (!player.GetInventory().CanAddItem(one)) { GameMessages.Center("Your bag is full"); return; }
                            chest.GetInventory().RemoveItem(item, 1);
                            player.GetInventory().AddItem(one);
                            nearChests.MarkUsed(view); // while the set is active, other games wait up to 10 s for this chest
                            GameMessages.Center("Took one " + one.m_shared.m_name);
                        },
                        why => GameMessages.Center("The chest is not free: " + why));
                },
            });

            // Admin panel (Ctrl+F7): a tab of this mod, and a line in the support report ("runeskald report").
            AdminPanel.AddTab("Example", c =>
            {
                c.AddHeading("Visits");
                c.AddButton("Ask server", AskVisits);
                c.AddText(AdminQueries.CanQueryServer ? "Admin queries to the server work here." : "Admin queries: " + AdminQueries.WhyNot);
            });
            Runeskald.Core.RuneskaldReport.AddSection("Example", () => "Honey cost: " + honeyCost.Value);
        }

        // State: a board every player may write (checked by the validator) and one only admins may write.
        private void AddStateStores()
        {
            board = SyncedState.For(Guid + ".board", new StoreOptions
            {
                ClientWrites = StateWriteAccess.Anyone,
                Persist = true,
                MaxEntries = 64,
                Validator = (from, c) => c.NewValue != null && c.NewValue.Length > 80 ? StateVerdict.Refuse("80 characters at most") : StateVerdict.Accept(),
            });
            adminBoard = SyncedState.For(Guid + ".admin", new StoreOptions { ClientWrites = StateWriteAccess.AdminOnly });
            board.Changed += PrintChange;
            adminBoard.Changed += PrintChange;
            ModCommands.Add(new CommandDef
            {
                Name = "example_state",
                Description = "Synced state: example_state get [key] | req <key> <value> | set <key> <value> | admin <key> <value> | count",
                Access = CommandAccess.Anyone,
                Target = CommandTarget.Local,
                Run = c =>
                {
                    string what = c.Arg(0, "get");
                    string key = c.Arg(1, "");
                    string value = c.Arg(2, "");
                    if (what == "get")
                    {
                        c.Reply("board: ready " + board.IsReady + ", live " + board.IsLive + ", revision " + board.Revision + ", " + board.Count + " keys");
                        foreach (string k in key == "" ? board.Keys : new List<string> { key }) c.Reply("  " + k + " = " + board.Get(k, "(none)"));
                    }
                    else if (what == "req") board.Request(key, value, (result, reason) => c.Reply("Request: " + result + " " + reason));
                    else if (what == "set") c.Reply("Set: " + board.Set(key, value));
                    else if (what == "admin") adminBoard.Request(key, value, (result, reason) => c.Reply("Admin store: " + result + " " + reason));
                    else if (what == "count") Count(c);
                    else c.Reply("Unknown: " + what);
                },
            });
        }

        // Compare-and-set: read the value, ask for +1, and on Conflict try again with the newer value.
        private void Count(CommandContext c)
        {
            string current = board.Get("count", null);
            int next = (current == null ? 0 : int.Parse(current)) + 1;
            board.RequestCompareAndSet("count", current, next.ToString(), (result, reason) =>
            {
                if (result == StateResult.Conflict) Count(c);
                else c.Reply("count: " + result + (result == StateResult.Applied ? " -> " + next : " " + reason));
            });
        }

        private void PrintChange(StateChange change)
        {
            string line = "[state] " + change.Key + ": " + (change.OldValue ?? "(none)") + " -> " + (change.NewValue ?? "(none)") + (change.FromSnapshot ? " (snapshot)" : "");
            Logger.LogInfo(line);
            if (Console.instance != null) Console.instance.Print(line);
        }

        private void AddMead()
        {
            GameObject mead = Prefabs.Clone("MeadTasty", "ExampleMead");
            if (mead == null) return;
            mead.GetComponent<ItemDrop>().m_itemData.m_shared.m_name = "$example_mead";
            // Assets: check a model before registering it (pink materials, a missing ZNetView). With your own bundle:
            // foreach (string p in ModelCheck.CheckBundle(ModAssets.LoadBundle("mymodels"))) Logger.LogWarning(p);
            foreach (string problem in ModelCheck.Check(mead)) Logger.LogWarning(problem);
            Items.Add(mead, new RecipeDef
            {
                CraftingStation = "piece_cauldron",
                Requirements = { new RequirementDef("Honey", honeyCost.Value), new RequirementDef("Raspberry", 2) },
            });
        }

        private void AskVisits()
        {
            var request = new ZPackage();
            visits.RequestFromServer(request,
                (server, reply) => GameMessages.TopLeft("Joins in this world: " + reply.ReadInt()),
                () => GameMessages.TopLeft("The server did not answer (does it run the example?)"));
        }

        private void Update()
        {
            // Shared: while the inventory window is open, ask in the background for the chests within 10 m, so a change
            // finds them already ours (IsMine). A set never claims a chest another game owns and never gives one away.
            Player player = Player.m_localPlayer;
            if (player == null || !InventoryGui.IsVisible())
            {
                if (nearChests.Active) nearChests.Stop();
                return;
            }
            if (Time.unscaledTime < nextChestScan) return;
            nextChestScan = Time.unscaledTime + 0.5f;
            var views = new List<ZNetView>();
            foreach (var chest in Object.FindObjectsByType<Container>(FindObjectsSortMode.None))
            {
                var view = chest.GetComponent<ZNetView>();
                if (view != null && Vector3.Distance(player.transform.position, chest.transform.position) <= 10f) views.Add(view);
            }
            nearChests.SetWanted(views);
        }

        private void ToggleWindow()
        {
            if (window != null) { Destroy(window); window = null; return; }
            RectTransform root = GameUI.CreateWindow("RuneskaldExampleWindow", new Vector2(360f, 200f), Translations.Localize("$example_window"));
            window = root.gameObject;
            GameUI.CreateText(root, "Session: " + Session.Kind + "\nHoney cost (server's value): " + honeyCost.Value);
            GameUI.CreateButton(root, "Close", ToggleWindow);
        }

        private static Container NearestChest(Vector3 at, float range)
        {
            Container best = null;
            float bestDist = range;
            foreach (var chest in Object.FindObjectsByType<Container>(FindObjectsSortMode.None))
            {
                float d = Vector3.Distance(at, chest.transform.position);
                if (d <= bestDist && chest.GetComponent<ZNetView>() != null) { best = chest; bestDist = d; }
            }
            return best;
        }
    }
}
