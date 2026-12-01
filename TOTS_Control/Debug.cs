using System;
using System.Collections.Generic;
using System.Linq;
using TotS;
using TotS.Character.NPCCharacter;
using TotS.Clubs;
using TotS.Cooking;
using TotS.DateTime;
using TotS.DateTime.Weather;
using TotS.Decoration;
using TotS.Garden;
using TotS.Inventory;
using TotS.Items;
using TotS.Scripts.Garden;
using TotS.SharedMeals;
using TotS.Unlock;
using TotS.World;
using UnityEngine;
using Inventory = TotS.Inventory.Inventory;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// Test aids: shortcuts that change the game (and so the next save) to reach later parts of the game quickly. Each one
/// calls what the game's own debug panels call (<c>InventoryDebugPanel</c>, <c>MiscDebugPanel</c>,
/// <c>ToolsDebugPanel</c>, <c>RelationshipDebugPanel</c>, <c>ClubDebugPanel</c>, <c>HomeProgressionDebugPanel</c>,
/// <c>GardeningDebugPanel</c>, <c>DateTimeDebugPanel</c>, <c>QuestDebugPanel</c>). <c>GET /debug</c> lists them all,
/// including the older aids that live with their own area (time, quests, tutorials, fishing, rewards, saves).
/// </summary>
internal static class DebugAids
{
    internal const string SaveWarning =
        "Every aid marked 'save' changes game state that the next save writes (a checkpoint, or the autosave at the end of every night). " +
        "Back up first (save_backup), then roll back with save_discard_new (game running), game_quit, save_restore.";

    private sealed class Aid
    {
        public string Name;
        public string Tool;
        public string[] Routes;
        public string Changes;
        public string What;
    }

    private static readonly Aid[] Aids =
    {
        new() { Name = "list", Tool = "debug_list", Routes = new[] { "GET /debug" }, Changes = "nothing", What = "This list." },
        new() { Name = "time of day", Tool = "debug_time", Routes = new[] { "POST /time/set" }, Changes = "save (the clock)",
            What = "Set the time on the same date (DateTimeManager.OverrideTimeWithoutSleepSequence), e.g. 20:00 so beds work." },
        new() { Name = "clock speed", Tool = "debug_time", Routes = new[] { "POST /time/speed" }, Changes = "session",
            What = "Real seconds per game hour, or pause the clock (OverrideEnableTiming)." },
        new() { Name = "season", Tool = "debug_time", Routes = new[] { "POST /debug/season" }, Changes = "session (not saved; until the world reloads or a new day)",
            What = "Override the season without changing the date (DateTimeManager.SetSeasonOverride): forageables, fish and the world's look follow it. {off: true} removes it." },
        new() { Name = "weather", Tool = "debug_time", Routes = new[] { "POST /debug/weather" }, Changes = "session (not saved; until the world reloads)",
            What = "Override the weather: Dry, Rainy, Snowy (SetWeatherConditionOverride, the festival override). {off: true} removes it." },
        new() { Name = "next day / date", Tool = "debug_next_day", Routes = new[] { "POST /time/next-day", "GET /sleep" }, Changes = "save (autosaves)",
            What = "Skip to a later day, or to a season and day, with the game's debug night (DoDayTransition 'Debug'): the night's cutscenes, the day summary, the autosave; day-change logic runs." },
        new() { Name = "item types", Tool = "debug_items", Routes = new[] { "GET /debug/items" }, Changes = "nothing",
            What = "Search every item type the game knows (ItemManager's item type sets): name, id, kind, default inventory, stack size." },
        new() { Name = "give items", Tool = "debug_give", Routes = new[] { "POST /debug/items/give" }, Changes = "save",
            What = "Create items by name and count, with a quality and flavour, into an inventory (as InventoryDebugPanel's Give: ItemManager.CreateItem, Inventory.Add). Recipes and seeds go to their own inventory." },
        new() { Name = "remove items", Tool = "debug_remove", Routes = new[] { "POST /debug/items/remove" }, Changes = "save",
            What = "Destroy items by name and count from one inventory or every inventory that holds them." },
        new() { Name = "money", Tool = "debug_money", Routes = new[] { "POST /debug/money" }, Changes = "save",
            What = "Set or add money (InventoryManager.AddCurrency / SubtractCurrency, as the debug panel)." },
        new() { Name = "unlock list", Tool = "debug_unlocks", Routes = new[] { "GET /debug/unlocks" }, Changes = "nothing",
            What = "Every unlock the game knows, by category (tool, station, recipe, room, garden, sharedMeal, map, object, reward), locked or unlocked." },
        new() { Name = "unlock", Tool = "debug_unlock", Routes = new[] { "POST /debug/unlock", "POST /cooking/stations/unlock" }, Changes = "save",
            What = "Unlock by key or name: tools and upgrades (ToolsDebugPanel), kitchen stations, recipes (the recipe item), home rooms (DecorationAreaManager.UnlockArea), garden areas, shared-meal places, map places, chickens and other unlockables (UnlockManager.NotifyUnlockRequest)." },
        new() { Name = "progress", Tool = "debug_progress", Routes = new[] { "GET /debug/progress" }, Changes = "nothing",
            What = "Friendship with every NPC (level, XP), fellowship ('Become a Local': act, village points), club levels." },
        new() { Name = "friendship", Tool = "debug_relationship", Routes = new[] { "POST /debug/relationship" }, Changes = "save",
            What = "Set an NPC's friendship level or XP, or mark them met (RelationshipManager.RelationshipData.SetLevel / SetXp, as RelationshipDebugPanel)." },
        new() { Name = "fellowship", Tool = "debug_fellowship", Routes = new[] { "POST /debug/fellowship" }, Changes = "save",
            What = "Set or add village points ('Become a Local'; RelationshipManager.SetVillagePoints / AddVillagePoints). Acts are gated by them." },
        new() { Name = "clubs", Tool = "debug_club", Routes = new[] { "POST /debug/club" }, Changes = "save",
            What = "Set a club's level or XP (fishing, cooking, gardening, foraging; LevelingHandler.SetLevel / SetXp, as ClubDebugPanel). Fishing level 2-3 lets bigger fish bite." },
        new() { Name = "garden", Tool = "debug_garden", Routes = new[] { "POST /debug/garden" }, Changes = "save",
            What = "Water every plant (GardenManager.WaterAllPlantsToSaturation), water every bed, or grow every plant by days (GrowOneDay), as GardeningDebugPanel." },
        new() { Name = "shared meal", Tool = "debug_shared_meal", Routes = new[] { "POST /debug/shared-meal" }, Changes = "save",
            What = "Move the queued shared meal to today (QueueSharedMeal with today's date) so the bell rings now, or eat it without playing (SharedMealManager.SimulateQueuedSharedMeal, the quests' own skip). The player's way is shared_meal_invite and shared_meal." },
        new() { Name = "story list", Tool = "debug_story", Routes = new[] { "GET /debug/story" }, Changes = "nothing",
            What = "The main story's acts and tales in flow order (read from the Articy flow), with which are done, active or still to come." },
        new() { Name = "quest skip", Tool = "debug_quest_skip", Routes = new[] { "POST /quests/skip" }, Changes = "save",
            What = "Skip one active quest with the game's own skip (QuestManager.SkipQuest, the quest debug panel's 'simulate')." },
        new() { Name = "story skip-to", Tool = "debug_story_skip_to", Routes = new[] { "POST /debug/story/skip-to", "GET /debug/story/skip-to" }, Changes = "save",
            What = "Skip the tracked steps one at a time until a named quest or tale is active, with a safety limit; presses through tutorials and dialogue on the way." },
        new() { Name = "tutorials", Tool = "debug_tutorials_skip", Routes = new[] { "POST /tutorials/skip" }, Changes = "save",
            What = "The game's own Skip-tutorials setting (Lorebook), stored in the save; sticky re-applies it after loads." },
        new() { Name = "fish override", Tool = "debug_fish", Routes = new[] { "POST /fishing/debug-fish" }, Changes = "session",
            What = "Make fish shadows carry a named fish (FishDebugOverride)." },
        new() { Name = "item requests", Tool = "debug_handins", Routes = new[] { "GET /debug/handins" }, Changes = "nothing",
            What = "Where dialogue asks for items: the Articy cost hand-in, gifting and trading nodes (cost, NPC, tale) and each NPC's trade list. Use it to pick a skip-to target and what to give." },
        new() { Name = "reward list", Tool = "debug_rewards", Routes = new[] { "GET /debug/rewards" }, Changes = "nothing",
            What = "The rewards database: items, choice of item, unlocks. A choice reward queued with debug_reward_queue opens the ItemChoice screen." },
        new() { Name = "reward copy", Tool = "debug_reward_queue", Routes = new[] { "POST /rewards/queue" }, Changes = "save",
            What = "Queue a copy of a reward for an NPC (RewardsManager.QueueReward); their dialogue then hands it over." },
        new() { Name = "mail list", Tool = "debug_mail_list", Routes = new[] { "GET /debug/mail" }, Changes = "nothing",
            What = "The mail database: every letter's id, title, sender, category, whether it is instant, and its reward." },
        new() { Name = "mail", Tool = "debug_mail", Routes = new[] { "POST /debug/mail" }, Changes = "save",
            What = "Queue a letter by id (MailManager.QueueGenericMail, as InventoryDebugPanel), mail a reward copy in its giver's overflow letter, or deliver the queued letters now." },
        new() { Name = "cutscene replay", Tool = "debug_cutscene_play", Routes = new[] { "POST /cutscene/play" }, Changes = "session (a cutscene can move the clock)",
            What = "Play a loaded quest cutscene's timeline again through QuestCutSceneGameState.PlayDirector (its quest untouched; allowSkip lets the player skip it), or a cutscene manager scene by name." },
        new() { Name = "cutscene end", Tool = "cutscene_skip {method: direct, force: true}", Routes = new[] { "POST /cutscene/skip" }, Changes = "save (the quest step completes)",
            What = "End a cutscene the player cannot skip, or a quest timeline, with the game's own cancel; its quest step completes as if it had played. Skippable ones need no test aid." },
        new() { Name = "warp", Tool = "player_warp", Routes = new[] { "POST /player/warp", "GET /places" }, Changes = "save (the player's position)",
            What = "Teleport to {x, y, z} or a named map place ({place}, as QuestDebugPanel's teleport). The game has no fast travel." },
        new() { Name = "checkpoints", Tool = "save_checkpoint, save_load", Routes = new[] { "POST /saves/save", "POST /saves/load" }, Changes = "saves folder",
            What = "Save now and load any save; with the backups (save_backup, save_restore, save_discard_new) they make a run repeatable." },
    };

    public static object Catalogue(Router router) => new
    {
        warning = SaveWarning,
        aids = Aids.Select(a => new
        {
            aid = a.Name,
            tool = a.Tool,
            routes = a.Routes,
            changes = a.Changes,
            what = a.What,
        }),
        routes = router.Routes
            .Where(r => r.Path.StartsWith("/debug", StringComparison.OrdinalIgnoreCase) || (r.Description ?? "").StartsWith("TEST AID", StringComparison.Ordinal))
            .Select(r => new { method = r.Method, path = r.Path }),
    };

    internal static T Require<T>(string what) where T : Singleton<T>
    {
        return Singleton<T>.TryGetInstance(out T instance) && instance != null ? instance : throw new ApiException(409, $"no {what}: load a world first");
    }

    // ---------------------------------------------------------------- items and money

    private static List<ItemType> s_Types;
    private static int s_TypesFrom;

    internal static List<ItemType> AllTypes()
    {
        ItemManager manager = Require<ItemManager>("item manager");
        int sets = manager.ItemTypeSets?.Count ?? 0;
        if (s_Types == null || s_TypesFrom != sets)
        {
            s_Types = manager.ItemTypeSets.Where(s => s != null).SelectMany(s => s.ItemTypes).Where(t => t != null).Distinct().ToList();
            s_TypesFrom = sets;
        }

        return s_Types;
    }

    private static string StripItemType(string name) => name == null ? null : name.Replace("ItemType", "").Trim('_', ' ');

    /// <summary>0 = exact name or id, 1 = id without "ItemType", 2 = substring; -1 = no match.</summary>
    private static int ItemScore(ItemType type, string text)
    {
        string display = Inventories.ItemName(type);
        if (string.Equals(display, text, StringComparison.OrdinalIgnoreCase) || string.Equals(type.name, text, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (string.Equals(StripItemType(type.name), StripItemType(text), StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        if ((display ?? "").IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 || type.name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return 2;
        }

        return -1;
    }

    internal static ItemType FindType(string text, string kind = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ApiException(400, "give {item}: an item's name or id (GET /debug/items?name=... searches)");
        }

        // "Goblin-Eye Stew Recipe": the recipe, which shares its name with the meal
        if (kind == null && text.EndsWith(" recipe", StringComparison.OrdinalIgnoreCase) && !AllTypes().Any(t => ItemScore(t, text) == 0))
        {
            text = text.Substring(0, text.Length - " recipe".Length).Trim();
            kind = "recipe";
        }

        List<(ItemType type, int score)> matches = AllTypes()
            .Where(t => kind == null || (Kind(t) ?? "other").IndexOf(kind, StringComparison.OrdinalIgnoreCase) >= 0)
            .Select(t => (type: t, score: ItemScore(t, text)))
            .Where(m => m.score >= 0)
            .ToList();
        if (matches.Count == 0)
        {
            throw new ApiException(404, $"no item type matches '{text}' (GET /debug/items searches)");
        }

        int best = matches.Min(m => m.score);
        List<ItemType> top = matches.Where(m => m.score == best).Select(m => m.type).ToList();
        if (top.Count > 1 && kind == null && top.Count(t => Kind(t) != "recipe") == 1)
        {
            // A meal and its recipe share a name: the meal, unless the recipe is asked for
            top = top.Where(t => Kind(t) != "recipe").ToList();
        }

        if (top.Count > 1)
        {
            throw new ApiException(409, $"'{text}' matches {top.Count} item types: " +
                                        string.Join(", ", top.Take(25).Select(t => $"{Inventories.ItemName(t) ?? "?"} ({t.name})")) +
                                        "; give the id, the exact name, or {kind: recipe}");
        }

        return top[0];
    }

    private static string Kind(ItemType type)
    {
        if (type.HasAspect<RecipeAspect>())
        {
            return "recipe";
        }

        if (type.HasAspect<SeedAspect>())
        {
            return "seed";
        }

        if (type.HasAspect<ToolAspect>())
        {
            return "tool";
        }

        return type.HasAspect<FlavourAspect>() ? "food" : null;
    }

    private static string DefaultInventory(ItemType type)
    {
        StorageAspect storage = type.GetAspect<StorageAspect>();
        return storage != null ? storage.DefaultInventory : null;
    }

    internal static object DescribeType(ItemType type)
    {
        StorageAspect storage = type.GetAspect<StorageAspect>();
        return new
        {
            name = Inventories.ItemName(type),
            id = type.name,
            kind = Kind(type),
            inventory = storage != null ? storage.DefaultInventory : null,
            validInventories = storage?.ValidInventories,
            stackSize = Clock.Safe(() => type.StackSize()),
            hasQuality = type.HasAspect<QualityAspect>(),
            recipe = Recipe(type),
        };
    }

    /// <summary>A recipe's meal, ingredients and the stations its fixed ingredients can use (mandatory and optional).</summary>
    private static object Recipe(ItemType type)
    {
        if (!type.TryGetAspect(out RecipeAspect recipe))
        {
            return null;
        }

        return new
        {
            meal = recipe.FinishedProduct != null ? Inventories.ItemName(recipe.FinishedProduct) ?? recipe.FinishedProduct.name : null,
            fixedIngredients = recipe.FixedIngredients?.Where(i => i != null).Select(i => Inventories.ItemName(i) ?? i.name),
            variableIngredients = recipe.VariableIngredients?.Where(t => t != null).Select(t => t.name),
            stations = Stations(recipe),
            seasons = recipe.ValidSeasons?.Select(x => x.ToString()),
        };
    }

    internal static List<string> Stations(RecipeAspect recipe)
    {
        HashSet<string> stations = new();
        foreach (ItemType ingredient in recipe.FixedIngredients ?? Array.Empty<ItemType>())
        {
            if (ingredient != null && ingredient.TryGetAspect(out CookingAspect cooking) && cooking.CookingData != null)
            {
                foreach (var station in Clock.Safe(() => cooking.CookingData.GetMandatoryStations()) ?? new())
                {
                    stations.Add(station.ToString());
                }

                foreach (var station in Clock.Safe(() => cooking.CookingData.GetOptionalStations()) ?? new())
                {
                    stations.Add(station.ToString());
                }
            }
        }

        return stations.OrderBy(x => x).ToList();
    }

    /// <summary>GET /debug/items {name, kind, limit: 40}: the item types, best match first.</summary>
    public static object ListItems(HttpRequest request)
    {
        string text = request.Str("name");
        string kind = request.Str("kind");
        string station = request.Str("station");
        int limit = Mathf.Clamp(request.Int("limit", 40), 1, 2000);
        var list = AllTypes()
            .Select(t => (type: t, score: text == null ? 0 : ItemScore(t, text)))
            .Where(m => m.score >= 0)
            .Where(m => kind == null || (Kind(m.type) ?? "other").IndexOf(kind, StringComparison.OrdinalIgnoreCase) >= 0)
            .Where(m => station == null || (m.type.TryGetAspect(out RecipeAspect r) && Stations(r).Any(x => string.Equals(x, station, StringComparison.OrdinalIgnoreCase))))
            .OrderBy(m => m.score)
            .ThenBy(m => Inventories.ItemName(m.type) ?? "~" + m.type.name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new
        {
            total = list.Count,
            known = AllTypes().Count,
            types = list.Take(limit).Select(m => DescribeType(m.type)),
            note = "names are the game's localised names; null when untranslated (use the id)",
        };
    }

    private static Inventory InventoryByName(InventoryManager manager, string name)
    {
        Inventory inventory = manager.GetInventory(name) ??
                              manager.m_Inventories.Values.FirstOrDefault(i => i != null && string.Equals(i.ID, name, StringComparison.OrdinalIgnoreCase));
        return inventory ?? throw new ApiException(404, $"no inventory '{name}': " + string.Join(", ", manager.m_Inventories.Values.Where(i => i != null).Select(i => i.ID)));
    }

    /// <summary>
    /// POST /debug/items/give {item, count: 1, quality, flavour, inventory}: InventoryDebugPanel._OnPressedGivePantryItem —
    /// ItemManager.CreateItem, quality and flavour aspects set, Inventory.Add. Recipes and seeds always go to their own
    /// inventory; anything else to {inventory}, else its default one. Items that do not fit are destroyed and counted.
    /// </summary>
    public static object Give(HttpRequest request)
    {
        InventoryManager manager = Require<InventoryManager>("inventory manager");
        ItemType type = FindType(request.Str("item"), request.Str("kind"));
        int count = request.Int("count", 1);
        if (count < 1 || count > 999)
        {
            throw new ApiException(400, "count must be 1..999");
        }

        int? quality = request.Has("quality") ? request.Int("quality", 1) : null;
        if (quality is < 1 or > 5)
        {
            throw new ApiException(400, "quality must be 1..5 (stars)");
        }

        FlavourProfile.FlavourType? flavour = null;
        if (request.Has("flavour"))
        {
            if (!Enum.TryParse(request.Str("flavour"), true, out FlavourProfile.FlavourType parsed))
            {
                throw new ApiException(400, "flavour must be one of " + string.Join(", ", Enum.GetNames(typeof(FlavourProfile.FlavourType))));
            }

            flavour = parsed;
        }

        Inventory target;
        bool own = type.HasAspect<RecipeAspect>() || type.HasAspect<SeedAspect>();
        if (own && DefaultInventory(type) != null)
        {
            target = InventoryByName(manager, DefaultInventory(type));
        }
        else if (request.Has("inventory"))
        {
            target = InventoryByName(manager, request.Str("inventory"));
        }
        else
        {
            target = DefaultInventory(type) != null ? manager.GetInventory(DefaultInventory(type)) ?? manager.Backpack : manager.Backpack;
        }

        if (type.HasAspect<RecipeAspect>() && target.Contains(type))
        {
            return new { item = DescribeType(type), added = 0, inventory = target.ID, note = "the player already knows this recipe" };
        }

        int added = 0;
        int refused = 0;
        List<ulong> ids = new List<ulong>();
        for (int i = 0; i < count; i++)
        {
            Item item = Singleton<ItemManager>.Instance.CreateItem(type);
            if (quality.HasValue && item.GetAspect<QualityAspect.Instance>() is { } q)
            {
                q.Quality = quality.Value;
            }

            if (flavour.HasValue && flavour.Value != FlavourProfile.FlavourType.None && item.GetAspect<FlavourAspect.Instance>() is { } f)
            {
                f.Flavour = flavour.Value;
            }

            if (target.Add(item))
            {
                added++;
                ids.Add(item.ID);
            }
            else
            {
                Singleton<ItemManager>.Instance.DestroyItem(item);
                refused++;
            }
        }

        return new
        {
            item = DescribeType(type),
            added,
            // The new items' ItemManager IDs
            ids,
            notAdded = refused,
            inventory = target.ID,
            stacks = $"{target.StackCount}/{(target.Capacity.IsInfinite ? "∞" : ((int)target.Capacity).ToString())}",
            have = target.Count(i => i != null && i.ItemType == type),
            note = refused > 0 ? $"{refused} did not fit ({target.ID} full); free a stack or give to another inventory" : "TEST AID: written into the next save",
        };
    }

    /// <summary>POST /debug/items/remove {item, count: 1 | "all", inventory, quality}: destroys matching items.</summary>
    public static object Remove(HttpRequest request)
    {
        InventoryManager manager = Require<InventoryManager>("inventory manager");
        ItemType type = FindType(request.Str("item"), request.Str("kind"));
        bool all = string.Equals(request.Str("count"), "all", StringComparison.OrdinalIgnoreCase);
        int count = all ? int.MaxValue : request.Int("count", 1);
        int? quality = request.Has("quality") ? request.Int("quality", 1) : null;
        bool Matches(Item i) => i != null && i.ItemType == type && (!quality.HasValue || i.GetAspect<QualityAspect.Instance>()?.Quality == quality.Value);

        List<Inventory> inventories = request.Has("inventory")
            ? new List<Inventory> { InventoryByName(manager, request.Str("inventory")) }
            : manager.m_Inventories.Values.Where(i => i != null).OrderBy(i => i == manager.Backpack ? 0 : 1).ToList();

        List<object> removed = new();
        int left = count;
        foreach (Inventory inventory in inventories)
        {
            if (left <= 0)
            {
                break;
            }

            List<Item> items = inventory.FindAll(Matches, left);
            if (items.Count == 0)
            {
                continue;
            }

            int n = inventory.Remove(items, destroyItem: true);
            left -= n;
            removed.Add(new { inventory = inventory.ID, removed = n, left = inventory.Count(Matches) });
        }

        if (removed.Count == 0)
        {
            throw new ApiException(404, $"no {Inventories.ItemName(type) ?? type.name} to remove" + (request.Has("inventory") ? $" in {request.Str("inventory")}" : ""));
        }

        return new { item = DescribeType(type), removed, note = "TEST AID: written into the next save" };
    }

    /// <summary>POST /debug/money {set | add}: InventoryManager.AddCurrency / SubtractCurrency.</summary>
    public static object Money(HttpRequest request)
    {
        InventoryManager manager = Require<InventoryManager>("inventory manager");
        int before = manager.PlayerCurrency;
        int delta;
        if (request.Has("set"))
        {
            int set = request.Int("set", 0);
            if (set < 0)
            {
                throw new ApiException(400, "set must be 0 or more");
            }

            delta = set - before;
        }
        else if (request.Has("add"))
        {
            delta = request.Int("add", 0);
        }
        else
        {
            return new { money = before, note = "give {set} or {add} to change it" };
        }

        if (delta > 0)
        {
            manager.AddCurrency(delta);
        }
        else if (delta < 0)
        {
            manager.SubtractCurrency(Mathf.Min(-delta, before));
        }

        return new { before, after = manager.PlayerCurrency, note = "TEST AID: written into the next save" };
    }

    // ---------------------------------------------------------------- unlocks

    private sealed class Unlock
    {
        public string Category;
        public string Key;
        public string Name;
        public Func<bool> IsUnlocked;
        public Action<bool> Do;
        public string How;
    }

    private static readonly string[] Categories = { "tool", "station", "recipe", "room", "garden", "sharedMeal", "map", "object", "reward" };

    private static bool Has(string key) => !string.IsNullOrEmpty(key) && Singleton<UnlockManager>.Instance.ContainsUnlockString(key);

    private static bool HandlerSays(string key)
    {
        try
        {
            return Singleton<UnlockManager>.Instance.Dangerous_DO_NOT_USE_IsUnlocked(key).IsUnlocked;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void Notify(string key, bool prompt) => Singleton<UnlockManager>.Instance.NotifyUnlockRequest(key, prompt);

    private static List<Unlock> AllUnlocks()
    {
        Require<UnlockManager>("unlock manager");
        List<Unlock> list = new();
        HashSet<string> keys = new(StringComparer.Ordinal);

        void Add(Unlock u)
        {
            if (u.Category == "recipe" || (!string.IsNullOrEmpty(u.Key) && keys.Add(u.Key)))
            {
                list.Add(u);
            }
        }

        void Try(Action add)
        {
            try
            {
                add();
            }
            catch (Exception e)
            {
                ControlPlugin.Log.LogWarning("debug unlocks: " + e.Message);
            }
        }

        Try(() =>
        {
            foreach (ToolUpgrade upgrade in Singleton<InventoryManager>.Instance.ToolUpgrades.Upgrades.Where(u => u != null))
            {
                string key = upgrade.UnlockKey;
                Add(new Unlock
                {
                    Category = "tool", Key = key,
                    Name = (Inventories.ItemName(upgrade.NewToolItem) ?? StripItemType(upgrade.NewToolItem != null ? upgrade.NewToolItem.name : key)) + (upgrade.StartingTool ? " (starting tool)" : ""),
                    IsUnlocked = () => Has(key), Do = p => Notify(key, p), How = "UnlockManager.NotifyUnlockRequest (ToolsDebugPanel); the tool is added to the Tools inventory",
                });
            }
        });
        Try(() =>
        {
            foreach (CookingStationConfig config in CookingManager.Instance.CookingStationConfigs.Where(c => c != null))
            {
                CookingStationConfig c = config;
                Add(new Unlock
                {
                    Category = "station", Key = c.StationUnlockKey, Name = c.CookingInteraction.ToString(),
                    IsUnlocked = () => c.IsUnlocked, Do = p => Notify(c.StationUnlockKey, p), How = "NotifyUnlockRequest (MiscDebugPanel.UnlockAllCookingStations)",
                });
            }
        });
        Try(() =>
        {
            Inventory recipes = Singleton<InventoryManager>.Instance.Recipes;
            foreach (ItemType type in CookingManager.Instance.RecipesItemTypeSet.ItemTypes.Where(t => t != null))
            {
                ItemType t = type;
                Add(new Unlock
                {
                    Category = "recipe", Key = t.name, Name = Inventories.ItemName(t) ?? t.name,
                    IsUnlocked = () => recipes.Contains(t),
                    Do = _ => recipes.Add(Singleton<ItemManager>.Instance.CreateItem(t)),
                    How = "the recipe item added to the Recipes inventory (InventoryDebugPanel.GiveAllRecipes)",
                });
            }
        });
        Try(() =>
        {
            DecorationAreaManager rooms = Singleton<DecorationAreaManager>.Instance;
            foreach (DecorationAreaProgressionData area in rooms.AreaProgressionData.Where(a => a != null && !string.IsNullOrEmpty(a.AreaID)))
            {
                DecorationAreaProgressionData a = area;
                Add(new Unlock
                {
                    Category = "room", Key = a.AreaID, Name = a.AreaID,
                    IsUnlocked = () => a.Unlocked, Do = _ => rooms.UnlockArea(a.AreaID), How = "DecorationAreaManager.UnlockArea (HomeProgressionDebugPanel)",
                });
            }
        });
        Try(() =>
        {
            GardenAreaUnlockController garden = Singleton<GardenManager>.Instance.GardenAreaUnlockController;
            foreach (GardenAreaData area in garden.AreaData.Where(a => a != null))
            {
                GardenAreaData a = area;
                Add(new Unlock
                {
                    Category = "garden", Key = a.UnlockID, Name = a.AreaID.ToString(),
                    IsUnlocked = () => a.IsUnlocked(), Do = p => Notify(a.UnlockID, p), How = "NotifyUnlockRequest with the area's unlock id (HomeProgressionDebugPanel)",
                });
            }
        });
        Try(() =>
        {
            foreach (SharedMealLocationConfig config in Singleton<SharedMealManager>.Instance.LocationConfigs.Where(c => c != null && !string.IsNullOrEmpty(c.UnlockString)))
            {
                string key = config.UnlockString;
                Add(new Unlock
                {
                    Category = "sharedMeal", Key = key, Name = config.name,
                    IsUnlocked = () => Has(key), Do = p => Notify(key, p), How = "NotifyUnlockRequest (SharedMealManager adds the place)",
                });
            }
        });
        Try(() =>
        {
            foreach (MapLocation location in Object.FindObjectsByType<MapLocation>(FindObjectsInactive.Include, FindObjectsSortMode.None).Where(l => l != null && !string.IsNullOrEmpty(l.UnlockID)))
            {
                MapLocation l = location;
                string key = l.UnlockID;
                Add(new Unlock
                {
                    Category = "map", Key = key, Name = l.Identifier != null ? l.Identifier.name : l.name,
                    IsUnlocked = () => Has(key) || (l != null && l.IsUnlocked), Do = p => Notify(key, p), How = "NotifyUnlockRequest (MiscDebugPanel: Unlock All Map Locations)",
                });
            }
        });
        Try(() =>
        {
            foreach (Unlockable unlockable in Object.FindObjectsByType<Unlockable>(FindObjectsInactive.Include, FindObjectsSortMode.None).Where(u => u != null && !string.IsNullOrEmpty(u.UnlockKey)))
            {
                Unlockable u = unlockable;
                string key = u.UnlockKey;
                Add(new Unlock
                {
                    Category = "object", Key = key, Name = Json.Path(u.transform),
                    IsUnlocked = () => Has(key) || (u != null && u.IsUnlocked().IsUnlocked), Do = p => Notify(key, p), How = "NotifyUnlockRequest (the Unlockable in the world unlocks itself)",
                });
            }
        });
        Try(() =>
        {
            foreach (string key in Singleton<RewardsManager>.Instance.m_Database.GetUnlockKeys().Distinct())
            {
                string k = key;
                Add(new Unlock
                {
                    Category = "reward", Key = k, Name = k,
                    IsUnlocked = () => Has(k) || HandlerSays(k), Do = p => Notify(k, p), How = "NotifyUnlockRequest (MiscDebugPanel's unlock dropdown: the rewards database's unlock keys)",
                });
            }
        });

        return list;
    }

    private static bool SafeUnlocked(Unlock u)
    {
        try
        {
            return u.IsUnlocked();
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool Matches(Unlock u, string text) =>
        text == null ||
        u.Key.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
        (u.Name ?? "").IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>GET /debug/unlocks {category, name, locked, limit: 200}.</summary>
    public static object ListUnlocks(HttpRequest request)
    {
        string category = request.Str("category");
        string name = request.Str("name");
        bool? locked = request.Has("locked") ? request.Bool("locked", true) : null;
        int limit = Mathf.Clamp(request.Int("limit", 200), 1, 5000);
        List<Unlock> all = AllUnlocks();
        var rows = all
            .Where(u => category == null || string.Equals(u.Category, category, StringComparison.OrdinalIgnoreCase))
            .Where(u => Matches(u, name))
            .Select(u => (u, unlocked: SafeUnlocked(u)))
            .Where(r => !locked.HasValue || r.unlocked != locked.Value)
            .ToList();
        return new
        {
            categories = Categories.Select(c => new
            {
                category = c,
                total = all.Count(u => u.Category == c),
                unlocked = all.Count(u => u.Category == c && SafeUnlocked(u)),
            }),
            unlockedStrings = Singleton<UnlockManager>.Instance.m_UnlockedStrings.Count,
            total = rows.Count,
            unlocks = rows.Take(limit).Select(r => new { category = r.u.Category, key = r.u.Key, name = r.u.Name, unlocked = r.unlocked }),
            note = "map and object unlocks come from the scenes loaded now; recipes are the recipe items in the Recipes inventory",
        };
    }

    /// <summary>POST /debug/unlock {key | name, category, all, prompt: false}.</summary>
    public static object DoUnlock(HttpRequest request)
    {
        string key = request.Str("key");
        string name = request.Str("name");
        string category = request.Str("category");
        bool all = request.Bool("all", false);
        bool prompt = request.Bool("prompt", false);
        if (key == null && name == null && !(all && category != null))
        {
            throw new ApiException(400, "give {key}, or {name} (with {category} to narrow it), or {category, all: true}. Categories: " + string.Join(", ", Categories));
        }

        List<Unlock> candidates = AllUnlocks()
            .Where(u => category == null || string.Equals(u.Category, category, StringComparison.OrdinalIgnoreCase))
            .ToList();
        List<Unlock> matches;
        if (key != null)
        {
            matches = candidates.Where(u => string.Equals(u.Key, key, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        else if (name != null)
        {
            matches = candidates.Where(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(u.Key, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0)
            {
                matches = candidates.Where(u => Matches(u, name)).ToList();
            }
        }
        else
        {
            matches = candidates;
        }

        if (matches.Count == 0)
        {
            if (key != null && category == null)
            {
                // A key the lists do not know (a scene not loaded): send it anyway, as the debug panel's dropdown would
                bool before = Has(key);
                Notify(key, prompt);
                return new { unlocked = new[] { new { category = "unknown", key, name = key, before, after = Has(key) || HandlerSays(key) } }, note = "the key is not in any list: sent to UnlockManager.NotifyUnlockRequest anyway" };
            }

            throw new ApiException(404, $"no unlock matches {key ?? name}" + (category != null ? $" in {category}" : "") + " (GET /debug/unlocks lists them)");
        }

        if (matches.Count > 1 && !all)
        {
            throw new ApiException(409, $"{matches.Count} unlocks match: " + string.Join(", ", matches.Take(30).Select(u => $"{u.Category}:{u.Name} [{u.Key}]")) + "; give {key}, narrow with {category}, or {all: true}");
        }

        List<object> results = new();
        foreach (Unlock u in matches)
        {
            bool before = SafeUnlocked(u);
            string error = null;
            if (!before)
            {
                try
                {
                    u.Do(prompt);
                }
                catch (Exception e)
                {
                    error = e.GetType().Name + ": " + e.Message;
                }
            }

            results.Add(new { category = u.Category, key = u.Key, name = u.Name, before, after = SafeUnlocked(u), how = u.How, error });
        }

        return new
        {
            unlocked = results,
            note = "TEST AID: written into the next save. Some unlocks apply when their object or scene is next enabled; GET /debug/unlocks shows the state",
        };
    }

    // ---------------------------------------------------------------- season, weather

    private static object ClockSummary(DateTimeManager m) => new
    {
        date = Clock.Safe(() => m.CurrentDateTime.Date.ToStringLong()),
        season = m.CurrentSeason.ToString(),
        seasonOfDate = Clock.Safe(() => m.CurrentDateTime.Date.GetSeason().ToString()),
        seasonOverridden = m.IsSeasonOverriden,
        weather = m.CurrentWeatherCondition.ToString(),
        weatherOverridden = m.IsWeatherConditionOverriden,
    };

    /// <summary>POST /debug/season {season | off: true}: DateTimeDebugPanel's season override.</summary>
    public static object Season(HttpRequest request)
    {
        DateTimeManager m = Require<DateTimeManager>("clock");
        if (request.Bool("off", false))
        {
            m.RemoveSeasonOverride();
        }
        else
        {
            string text = request.Str("season") ?? throw new ApiException(400, "give {season}: " + string.Join(", ", Enum.GetNames(typeof(ShireDateTimeConstants.Season))) + ", or {off: true}");
            if (!Enum.TryParse(text, true, out ShireDateTimeConstants.Season season))
            {
                throw new ApiException(400, "season must be one of " + string.Join(", ", Enum.GetNames(typeof(ShireDateTimeConstants.Season))));
            }

            m.SetSeasonOverride(season);
        }

        return new { clock = ClockSummary(m), note = "TEST AID: an override for this session (not saved): a load or the next day's date sets the season again" };
    }

    /// <summary>POST /debug/weather {weather | off: true}: DateTimeDebugPanel's weather override.</summary>
    public static object Weather(HttpRequest request)
    {
        DateTimeManager m = Require<DateTimeManager>("clock");
        if (request.Bool("off", false))
        {
            m.RemoveWeatherOverride();
        }
        else
        {
            string text = request.Str("weather") ?? throw new ApiException(400, "give {weather}: Dry, Rainy, Snowy, or {off: true}");
            if (!Enum.TryParse(text, true, out WeatherCondition weather) || weather == WeatherCondition.None)
            {
                throw new ApiException(400, "weather must be Dry, Rainy or Snowy");
            }

            m.SetWeatherConditionOverride(weather);
        }

        return new { clock = ClockSummary(m), note = "TEST AID: an override for this session (not saved); {off: true} returns to the date's own weather" };
    }

    // ---------------------------------------------------------------- relationships, fellowship, clubs

    /// <summary>Relationship keys are NPC ids (NPCConfig.ID, e.g. Old_Noakes): their localised names.</summary>
    private static Dictionary<string, string> NpcNames()
    {
        Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
        if (Singleton<NPCManager>.TryGetInstance(out NPCManager npcs))
        {
            foreach (NPCConfig config in Clock.Safe(() => npcs.GetIDsOfAllNPCs()) ?? Enumerable.Empty<NPCConfig>())
            {
                if (config != null && !string.IsNullOrEmpty(config.ID))
                {
                    names[config.ID] = Clock.Safe(() => config.DisplayNameLocalized);
                }
            }
        }

        return names;
    }

    private static string NpcName(Dictionary<string, string> names, RelationshipManager.RelationshipData d) =>
        names.TryGetValue(d.Key, out string name) && name != null ? name : d.RelationshipTargetName;

    private static object Relationship(RelationshipManager.RelationshipData d, Dictionary<string, string> names) => new
    {
        key = d.Key,
        name = NpcName(names, d),
        category = d.RelationshipCategory != null ? d.RelationshipCategory.name : null,
        level = d.CurrentRelationshipLevel,
        maxLevel = d.MaxLevel,
        xp = d.CurrentXP,
        maxXp = d.MaxXP,
        met = d.HasMetPlayer,
    };

    private static object Club(ClubManager.Club club, ClubManager.ClubSessionData d) => new
    {
        club = club.ToString().Replace("_Club", ""),
        level = d.CurrentLevel,
        maxLevel = d.LevelingHandler.MaxLevel,
        xp = d.CurrentXP,
        maxXp = d.LevelingHandler.MaxXp,
        levelXp = d.LevelingHandler.LevelXpThresholds,
    };

    /// <summary>GET /debug/progress {name}.</summary>
    public static object Progress(HttpRequest request)
    {
        RelationshipManager relationships = Require<RelationshipManager>("relationship manager");
        string name = request.Str("name");
        Dictionary<string, string> names = NpcNames();
        object fellowship;
        try
        {
            RelationshipManager.VillagePointGate gate = relationships.CurrentActGate;
            fellowship = new
            {
                act = gate.Act,
                title = Quests.Localize(gate.ActTitleKey),
                progressPercent = Mathf.Round(relationships.GetCurrentActProgress() * 100f),
                villagePoints = relationships.VillagePoints,
                pointsToCompleteAct = gate.VillagePointsToCompleteAct,
                actGates = new[] { relationships.m_Act1Gate, relationships.m_Act2Gate, relationships.m_Act3Gate }
                    .Select(g => new { act = g.Act, points = g.VillagePointsToCompleteAct }),
            };
        }
        catch (Exception e)
        {
            fellowship = new { error = e.Message };
        }

        object clubs = null;
        if (Singleton<ClubManager>.TryGetInstance(out ClubManager clubManager))
        {
            clubs = new
            {
                featureUnlocked = clubManager.IsFeatureUnlocked,
                clubs = clubManager.Clubs.Select(p => Club(p.Key, p.Value)),
            };
        }

        return new
        {
            fellowship,
            clubs,
            relationships = relationships.AllRelationshipData.Values
                .Where(d => d != null)
                .Where(d => name == null || d.Key.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            (NpcName(names, d) ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(d => d.Key)
                .Select(d => Relationship(d, names)),
        };
    }

    private static List<RelationshipManager.RelationshipData> FindRelationships(RelationshipManager manager, string text, Dictionary<string, string> names)
    {
        List<RelationshipManager.RelationshipData> all = manager.AllRelationshipData.Values.Where(d => d != null).ToList();
        List<RelationshipManager.RelationshipData> exact = all.Where(d => string.Equals(d.Key, text, StringComparison.OrdinalIgnoreCase) ||
                                                                          string.Equals(NpcName(names, d), text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count > 0)
        {
            return exact;
        }

        return all.Where(d => d.Key.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                              (NpcName(names, d) ?? "").IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
    }

    /// <summary>POST /debug/relationship {npc | all: true, level | xp | addXp, met, prompt: false}.</summary>
    public static object SetRelationship(HttpRequest request)
    {
        RelationshipManager manager = Require<RelationshipManager>("relationship manager");
        bool prompt = request.Bool("prompt", false);
        Dictionary<string, string> names = NpcNames();
        List<RelationshipManager.RelationshipData> targets;
        if (request.Bool("all", false))
        {
            string category = request.Str("category");
            targets = manager.AllRelationshipData.Values
                .Where(d => d != null && (category == null || (d.RelationshipCategory != null && string.Equals(d.RelationshipCategory.name, category, StringComparison.OrdinalIgnoreCase))))
                .ToList();
        }
        else
        {
            string npc = request.Str("npc") ?? throw new ApiException(400, "give {npc} (key such as Old_Noakes, or name), or {all: true}");
            targets = FindRelationships(manager, npc, names);
            if (targets.Count == 0)
            {
                throw new ApiException(404, $"no relationship matches '{npc}' (GET /debug/progress lists them)");
            }

            if (targets.Count > 1)
            {
                throw new ApiException(409, $"'{npc}' matches {targets.Count}: " + string.Join(", ", targets.Take(20).Select(d => d.Key)));
            }
        }

        List<object> changed = new();
        foreach (RelationshipManager.RelationshipData d in targets)
        {
            object before = Relationship(d, names);
            if (request.Bool("met", false) && !d.HasMetPlayer)
            {
                manager.SetPlayerMetTarget(d.Key);
            }

            if (request.Has("level"))
            {
                d.SetLevel(request.Int("level", 1), prompt);
            }
            else if (request.Has("xp"))
            {
                d.SetXp(request.Int("xp", 0), prompt);
            }
            else if (request.Has("addXp"))
            {
                d.AddXp(request.Int("addXp", 0), prompt);
            }

            changed.Add(new { before, after = Relationship(d, names) });
        }

        return new { changed, note = "TEST AID: written into the next save. Friendship levels unlock rewards and relationship tales" };
    }

    /// <summary>POST /debug/fellowship {villagePoints | add}.</summary>
    public static object Fellowship(HttpRequest request)
    {
        RelationshipManager manager = Require<RelationshipManager>("relationship manager");
        int before = manager.VillagePoints;
        if (request.Has("villagePoints"))
        {
            manager.SetVillagePoints(request.Int("villagePoints", 0), "DEBUG");
        }
        else if (request.Has("add"))
        {
            manager.AddVillagePoints(request.Int("add", 0), "DEBUG");
        }

        RelationshipManager.VillagePointGate gate = manager.CurrentActGate;
        return new
        {
            before,
            after = manager.VillagePoints,
            act = gate.Act,
            title = Quests.Localize(gate.ActTitleKey),
            progressPercent = Mathf.Round(manager.GetCurrentActProgress() * 100f),
            pointsToCompleteAct = gate.VillagePointsToCompleteAct,
            note = "TEST AID: written into the next save. An act ends when its points are reached and its gate quest completes",
        };
    }

    /// <summary>POST /debug/club {club, level | xp | addXp, prompt: false}.</summary>
    public static object SetClub(HttpRequest request)
    {
        ClubManager manager = Require<ClubManager>("club manager");
        string text = request.Str("club") ?? throw new ApiException(400, "give {club}: fishing, cooking, gardening or foraging");
        KeyValuePair<ClubManager.Club, ClubManager.ClubSessionData> pair = manager.Clubs
            .FirstOrDefault(p => p.Key.ToString().IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
        if (pair.Value == null)
        {
            throw new ApiException(404, $"no club '{text}': " + string.Join(", ", manager.Clubs.Keys));
        }

        bool prompt = request.Bool("prompt", false);
        object before = Club(pair.Key, pair.Value);
        if (request.Has("level"))
        {
            pair.Value.LevelingHandler.SetLevel(request.Int("level", 1), prompt);
        }
        else if (request.Has("xp"))
        {
            pair.Value.LevelingHandler.SetXp(request.Int("xp", 0), prompt);
        }
        else if (request.Has("addXp"))
        {
            pair.Value.LevelingHandler.AddXp(request.Int("addXp", 0), prompt);
        }

        return new
        {
            before,
            after = Club(pair.Key, pair.Value),
            featureUnlocked = manager.IsFeatureUnlocked,
            note = "TEST AID: written into the next save" + (manager.IsFeatureUnlocked ? "" : ". The clubs feature is not unlocked on this save yet: the game awards no club XP until it is"),
        };
    }

    // ---------------------------------------------------------------- garden

    /// <summary>POST /debug/garden {water: true, beds: true, dry: true, grow: days}: GardeningDebugPanel.</summary>
    public static object Garden(HttpRequest request)
    {
        GardenManager garden = Require<GardenManager>("garden manager");
        List<string> done = new();
        List<Gardenable> gardenables = garden.Gardenables?.Where(g => g != null).ToList() ?? new List<Gardenable>();
        if (request.Bool("water", false))
        {
            // GardenManager.WaterAllPlantsToSaturation, which throws while no plant is registered (its list is still null)
            List<GrowthMediumAspect.Instance> media = gardenables
                .Select(g => Clock.Safe(() => g.GardenableAspectInstance.GrowthMedium))
                .Where(m => m != null)
                .Distinct()
                .ToList();
            foreach (GrowthMediumAspect.Instance medium in media)
            {
                medium.Saturate();
            }

            done.Add($"watered {media.Count} beds with plants in them to saturation (as WaterAllPlantsToSaturation)");
        }

        if (request.Bool("beds", false))
        {
            GrowthMedium[] beds = Object.FindObjectsByType<GrowthMedium>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (GrowthMedium bed in beds)
            {
                bed.AddWater(69420f);
            }

            done.Add($"watered {beds.Length} garden beds");
        }

        int grow = Mathf.Clamp(request.Int("grow", 0), 0, 30);
        if (grow > 0)
        {
            int plants = 0;
            foreach (Gardenable g in gardenables)
            {
                GardenableAspect.Instance aspect = g.GardenableAspectInstance;
                if (aspect?.GrowthMedium == null)
                {
                    continue;
                }

                for (int i = 0; i < grow; i++)
                {
                    aspect.GrowOneDay();
                }

                plants++;
            }

            done.Add($"grew {plants} planted plants by {grow} day(s) (GrowOneDay)");
        }

        return new
        {
            done,
            plants = gardenables.Select(g =>
            {
                GardenableAspect.Instance a = Clock.Safe(() => g.GardenableAspectInstance);
                return new
                {
                    name = Inventories.ItemName(g.ItemType) ?? (g.ItemType != null ? g.ItemType.name : g.name),
                    planted = a?.IsPlanted,
                    stage = Clock.Safe(() => a.CurrentStage.StageType.ToString()),
                    harvestable = a?.IsHarvestable,
                    watered = a?.IsWatered,
                    position = Json.V(g.transform.position),
                };
            }).Take(60),
            note = (gardenables.Count == 0 ? "no plants are registered (nothing planted, or the garden is not loaded). " : "") +
                   (done.Count == 0 ? "give {water: true}, {beds: true} or {grow: days}" : "TEST AID: written into the next save"),
        };
    }
}
