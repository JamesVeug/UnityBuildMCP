using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TotS;
using TotS.Data;
using TotS.Fishing;
using TotS.Inventory;
using TotS.Items;
using TotS.UI;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// Storage furniture (the kitchen pantry, the chicken trough): <see cref="PhysicalStorage"/>. Use on one enters the game
/// state "Pantry" and opens its <see cref="StorageUIScreen"/>: the backpack grid on the left, the storage grid (pooled,
/// one category at a time) on the right. Picking a cell moves its stack across; a stack of more than one opens the
/// quantity picker first. Moves here go through the screen's own handlers: select the cell through the EventSystem,
/// <see cref="GenericUIGridItem.PickSlot"/>, then the picker's own increment and confirm.
/// </summary>
internal static class Storage
{
    internal static StorageUIScreen Screen() =>
        Object.FindObjectsOfType<StorageUIScreen>().FirstOrDefault(s => s != null && s.isActiveAndEnabled);

    private static int? Quality(Item item)
    {
        try
        {
            Variation variation = Variation.Current(item);
            return variation.HasQuality ? variation.Quality : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string InventoryId(PhysicalStorage storage)
    {
        try
        {
            return storage.StorageInventory != null ? storage.StorageInventory.GetInventory()?.ID ?? storage.StorageInventory.m_InventoryName : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static object Stacks(IEnumerable<IndexItem> stacks, Inventory target) =>
        stacks.Where(s => s != null && s.Count > 0)
            .Select(s => new
            {
                name = Inventories.ItemName(s.Top.ItemType) ?? s.Top.ItemType?.name,
                type = s.Top.ItemType?.name,
                count = s.Count,
                quality = Quality(s.Top),
                // Whether the screen would move it (StorageAspect.ValidInventories, and room)
                movable = target != null && CanMove(s.Top, target),
            })
            .ToList();

    private static bool CanMove(Item item, Inventory target)
    {
        StorageAspect aspect = item.GetAspect<StorageAspect>();
        return aspect != null && aspect.ValidInventories.Contains(target.EditorName) && target.CanAdd(item);
    }

    private static object Capacity(Inventory inventory) => inventory == null ? null : new
    {
        id = inventory.ID,
        stacksUsed = inventory.StackCount,
        capacity = inventory.Capacity.IsInfinite ? (int?)null : (int)inventory.Capacity,
        items = inventory.Items.Count,
    };

    /// <summary>GET /storage: the open storage screen, and the storage furniture loaded nearby.</summary>
    public static object Describe(HttpRequest request)
    {
        Vector3? from = PlayerManager.TryGetActivePlayer(out Player player) ? player.transform.position : (Vector3?)null;
        StorageUIScreen screen = Screen();
        InventoryManager manager = Singleton<InventoryManager>.TryGetInstance(out InventoryManager m) ? m : null;
        return new
        {
            open = screen != null ? OpenScreen(screen, manager) : null,
            gameState = Modals.StateChain().LastOrDefault()?.DebugName,
            nearby = Object.FindObjectsOfType<PhysicalStorage>()
                .Where(s => s != null && s.isActiveAndEnabled)
                .OrderBy(s => from.HasValue ? Autopilot.Flat(from.Value, s.transform.position) : 0f)
                .Take(request.Int("limit", 10))
                .Select(s =>
                {
                    Inventory inventory = s.StorageInventory != null ? s.StorageInventory.GetInventory() : null;
                    return new
                    {
                        name = s.name,
                        inventory = InventoryId(s),
                        contents = Capacity(inventory),
                        position = Json.V(s.transform.position),
                        distance = from.HasValue ? Json.R(Autopilot.Flat(from.Value, s.transform.position)) : (float?)null,
                        walkTo = NavMesh.SamplePosition(s.transform.position, out NavMeshHit hit, 3f, NavMesh.AllAreas) ? Json.V(hit.position) : null,
                        path = Json.Path(s.transform),
                        blocked = Targets.InteractableProblem(s.transform),
                        interactable = request.Bool("debug", false) ? Targets.InteractableState(s.transform) : null,
                    };
                })
                .ToList(),
        };
    }

    private static object OpenScreen(StorageUIScreen screen, InventoryManager manager)
    {
        Inventory storage = screen.m_StorageInventory;
        QuantityPickerUI picker = screen.m_QuantityPicker;
        StorageNavBar bar = screen.m_NavBar;
        string Category(IInventoryDisplayFilter f) => f == null ? null : Quests.Localize(f.FilterDisplayNameKey) is { } text && text != f.FilterDisplayNameKey ? text : f.FilterTrait?.EditorName ?? f.FilterDisplayNameKey;
        return new
        {
            inventory = storage?.ID,
            pantry = screen.m_IsPantry,
            side = screen.m_SelectedSide.ToString(),
            category = bar != null ? Category(bar.SelectedFilter) : null,
            categories = bar?.m_NavButtons?.Select(b => Category(b.DisplayFilter)).ToList(),
            storageCapacity = Capacity(storage),
            backpackCapacity = Capacity(manager?.Backpack),
            quantityPicker = picker != null && picker.gameObject.activeInHierarchy
                ? new { value = picker.m_CurrentQuantitySelected, max = picker.m_MaxValue }
                : null,
            backpack = screen.m_BackpackIndex != null ? Stacks(screen.m_BackpackIndex.Stacks, storage) : null,
            // Every stack in storage, whatever category the screen shows
            storage = storage != null ? Stacks(storage.m_Index.Stacks, manager?.Backpack) : null,
            trashAllowed = Singleton<TotS.Quests.QuestManager>.TryGetInstance(out TotS.Quests.QuestManager quests) && quests.IsFTUEComplete,
        };
    }

    /// <summary>POST /storage/open {name}: walk up to the nearest storage (by object or inventory name) and press Use; poll /player/approach.</summary>
    public static object Open(HttpRequest request)
    {
        if (Screen() != null)
        {
            return new { alreadyOpen = true, storage = Describe(request) };
        }

        if (!PlayerManager.TryGetActivePlayer(out Player player) || player == null)
        {
            throw new ApiException(409, "no active player: load a world first");
        }

        string name = request.Str("name");
        PhysicalStorage storage = Object.FindObjectsOfType<PhysicalStorage>()
            .Where(s => s != null && s.isActiveAndEnabled)
            .Where(s => name == null || s.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (InventoryId(s) ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        Json.Path(s.transform).IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
            .OrderBy(s => Autopilot.Flat(player.transform.position, s.transform.position))
            .FirstOrDefault();
        if (storage == null)
        {
            throw new ApiException(404, $"no storage furniture {(name != null ? $"matching '{name}' " : "")}is loaded (it is furniture in the player's home: walk or warp there first)");
        }

        if (Approach.Instance.Running)
        {
            throw new ApiException(409, "the approach job is running: POST /player/approach/stop first");
        }

        string blocked = Targets.InteractableProblem(storage.transform);
        if (blocked != null && !request.Bool("force", false))
        {
            throw new ApiException(409, $"{storage.name} ({InventoryId(storage)}) cannot be used now: {blocked}. {{force: true}} walks up and tries anyway");
        }

        Target target = new() { Kind = "object", Name = $"{storage.name} ({InventoryId(storage)})", Transform = storage.transform, Source = "storage" };
        Approach.Instance.Begin(target, interact: true, tolerance: 0.7f, run: request.Bool("run", true), stuckSeconds: 8f, timeout: request.Float("timeout", 120f));
        return Approach.Instance.Describe();
    }

    /// <summary>POST /storage/close: the screen's own Close (closes the quantity picker first, as Back does).</summary>
    public static IEnumerator Close(HttpRequest request, Action<HttpResponse> respond)
    {
        for (int i = 0; i < 3; i++)
        {
            StorageUIScreen screen = Screen();
            if (screen == null)
            {
                break;
            }

            screen.OnClose();
            yield return null;
            yield return null;
        }

        for (int i = 0; i < 30 && Modals.StateChain().Any(s => s.DebugName == "Pantry"); i++)
        {
            yield return null;
        }

        respond(HttpResponse.Json(new { closed = Screen() == null, gameState = Modals.StateChain().LastOrDefault()?.DebugName }));
    }

    private static bool Under(Component cell, Component root) => cell != null && root != null && cell.transform.IsChildOf(root.transform);

    private static int Count(Inventory inventory, ItemType type, int? quality) =>
        inventory.m_Index.Stacks.Where(s => s != null && s.Count > 0 && s.Top.ItemType == type && (quality == null || Quality(s.Top) == quality)).Sum(s => s.Count);

    /// <summary>The quantity picker is open on the screen: choose {count} with its own increment, then its confirm.</summary>
    private static IEnumerator Quantity(QuantityPickerUI picker, int count, List<string> steps)
    {
        int want = Mathf.Clamp(count, 1, Mathf.Max(1, picker.m_MaxValue));
        if (want >= picker.m_MaxValue)
        {
            picker.OnIncrementValueMax();
        }
        else
        {
            for (int i = picker.m_CurrentQuantitySelected; i < want; i++)
            {
                picker.OnIncrementValue();
                picker.OnEndIncrementValue();
            }
        }

        yield return null;
        steps.Add($"quantity picker: {picker.m_CurrentQuantitySelected} of at most {picker.m_MaxValue}");
        picker.ConfirmAndCloseQuantityPicker();
        yield return null;
    }

    /// <summary>
    /// POST /storage/move {item, count: 1, to: storage|backpack, quality, direct}: move items between the backpack and the
    /// open storage screen with its own handlers. {count: "all"} moves every matching item. {direct: true} uses
    /// InventoryManager.Transfer instead (no screen needed; {inventory: "Pantry"} names the storage).
    /// </summary>
    public static IEnumerator Move(HttpRequest request, Action<HttpResponse> respond)
    {
        string name = request.Str("item") ?? request.Str("name");
        if (name == null)
        {
            respond(HttpResponse.Error(400, "give {item}: the item's name or type"));
            yield break;
        }

        string to = (request.Str("to") ?? "storage").ToLowerInvariant();
        if (to != "storage" && to != "backpack")
        {
            respond(HttpResponse.Error(400, "to is storage or backpack"));
            yield break;
        }

        int? quality = request.Has("quality") ? request.Int("quality", 0) : null;
        bool all = string.Equals(request.Str("count"), "all", StringComparison.OrdinalIgnoreCase);
        int count = all ? int.MaxValue : Mathf.Max(1, request.Int("count", 1));
        float wait = Mathf.Clamp(request.Float("wait", 3f), 0f, 20f);
        bool pending = false;
        if (!Singleton<InventoryManager>.TryGetInstance(out InventoryManager manager))
        {
            respond(HttpResponse.Error(409, "no inventory manager: load a world first"));
            yield break;
        }

        if (request.Bool("direct", false))
        {
            respond(Direct(manager, name, quality, count, to, request.Str("inventory") ?? Screen()?.m_StorageInventory?.ID ?? "Pantry"));
            yield break;
        }

        StorageUIScreen screen = Screen();
        if (screen == null)
        {
            respond(HttpResponse.Error(409, "no storage screen is open: POST /storage/open first (or {direct: true} for InventoryManager.Transfer)"));
            yield break;
        }

        Inventory storage = screen.m_StorageInventory;
        Inventory source = to == "storage" ? manager.Backpack : storage;
        Inventory target = to == "storage" ? storage : manager.Backpack;
        List<string> steps = new();
        int moved = 0;
        string stopped = null;
        ItemType movedType = null;

        for (int round = 0; round < 40 && moved < count; round++)
        {
            // Find the cell on the side it comes from
            if (to == "backpack" && screen.m_SelectedSide.ToString() != "Storage")
            {
                screen.OnStorageSideRight();
                yield return null;
            }

            Component grid = to == "storage" ? screen.m_BackpackGrid : screen.m_StorageGrid;
            List<Grids.Entry> cells = Grids.Scan().Where(e => e.Kind == "item" && Under(e.Cell, grid)).ToList();
            List<Grids.Entry> matches = Grids.Match(cells, name, quality);

            // A storage item in another category: cycle the categories, as the bumpers do
            if (matches.Count == 0 && to == "backpack" && screen.m_NavBar?.m_NavButtons != null)
            {
                for (int i = 0; i < screen.m_NavBar.m_NavButtons.Count && matches.Count == 0; i++)
                {
                    screen.OnNextCategory();
                    yield return null;
                    yield return null;
                    cells = Grids.Scan().Where(e => e.Kind == "item" && Under(e.Cell, grid)).ToList();
                    matches = Grids.Match(cells, name, quality);
                }
            }

            if (matches.Count == 0)
            {
                stopped = moved > 0
                    ? $"no more '{name}' on the {(to == "storage" ? "backpack" : "storage")} side"
                    : $"no '{name}' cell on the {(to == "storage" ? "backpack" : "storage")} side. Visible: " + string.Join(", ", cells.Select(c => c.Name + (c.Count > 1 ? $" x{c.Count}" : "")));
                break;
            }

            Grids.Entry cell = matches[0];
            IndexItem stack = ((IGridItem)cell.Cell).IndexItem;
            Item top = stack?.Count > 0 ? stack.Top : null;
            if (top == null)
            {
                stopped = "the cell has no item";
                break;
            }

            if (!CanMove(top, target))
            {
                StorageAspect aspect = top.GetAspect<StorageAspect>();
                stopped = aspect == null || !aspect.ValidInventories.Contains(target.EditorName)
                    ? $"{cell.Name} cannot go in the {target.ID} (it belongs in {string.Join(", ", aspect?.ValidInventories ?? Array.Empty<string>())})"
                    : $"the {target.ID} is full ({target.StackCount}/{(int)target.Capacity} stacks)";
                break;
            }

            movedType = top.ItemType;
            int before = Count(target, top.ItemType, quality);
            Grids.Select(cell);
            yield return null;
            cell.PickAction?.Invoke();
            yield return null;
            steps.Add($"picked {cell.Name} x{cell.Count} on the {(to == "storage" ? "backpack" : "storage")} side");

            QuantityPickerUI picker = screen.m_QuantityPicker;
            if (picker != null && picker.gameObject.activeInHierarchy)
            {
                yield return Quantity(picker, count - moved, steps);
            }

            yield return null;
            int now = Count(target, top.ItemType, quality);
            if (now <= before)
            {
                // In a shared world (the Multiplayer mod, G-15) a client's move into or out of the household waits for the
                // host's answer: give it a moment before calling it nothing
                float waitUntil = Time.realtimeSinceStartup + wait;
                while (now <= before && Time.realtimeSinceStartup < waitUntil)
                {
                    yield return null;
                    now = Count(target, top.ItemType, quality);
                }

                if (now > before)
                {
                    pending = true;
                    steps.Add($"moved {Mathf.RoundToInt((wait - (waitUntil - Time.realtimeSinceStartup)) * 1000f)} ms after the pick (another game confirmed it: pending)");
                }
            }

            if (now <= before)
            {
                stopped = $"the screen moved nothing (waited {wait:0.#} s)";
                break;
            }

            moved += now - before;
            if (all)
            {
                continue;
            }
        }

        respond(HttpResponse.Json(new
        {
            moved,
            requested = all ? (int?)null : count,
            to = target?.ID,
            item = Inventories.ItemName(movedType) ?? name,
            stopped,
            pending,
            steps,
            via = "StorageUIScreen: EventSystem select, GenericUIGridItem.PickSlot, QuantityPickerUI increment + ConfirmAndCloseQuantityPicker",
            storage = OpenScreen(screen, manager),
        }, moved > 0 ? 200 : 409));
    }

    /// <summary>
    /// POST /storage/trash {item, count: 1, from: storage|backpack, quality, wait: 3}: throw items away with the open screen's
    /// own trash (select the cell, the screen's Trash action, then the quantity picker it always opens), as the X button does.
    /// </summary>
    public static IEnumerator Trash(HttpRequest request, Action<HttpResponse> respond)
    {
        string name = request.Str("item") ?? request.Str("name");
        if (name == null)
        {
            respond(HttpResponse.Error(400, "give {item}: the item's name or type"));
            yield break;
        }

        string from = (request.Str("from") ?? "storage").ToLowerInvariant();
        if (from != "storage" && from != "backpack")
        {
            respond(HttpResponse.Error(400, "from is storage or backpack"));
            yield break;
        }

        int? quality = request.Has("quality") ? request.Int("quality", 0) : null;
        bool all = string.Equals(request.Str("count"), "all", StringComparison.OrdinalIgnoreCase);
        int count = all ? int.MaxValue : Mathf.Max(1, request.Int("count", 1));
        float wait = Mathf.Clamp(request.Float("wait", 3f), 0f, 20f);
        StorageUIScreen screen = Screen();
        if (screen == null || !Singleton<InventoryManager>.TryGetInstance(out InventoryManager manager))
        {
            respond(HttpResponse.Error(409, "no storage screen is open: POST /storage/open first"));
            yield break;
        }

        if (!(Singleton<TotS.Quests.QuestManager>.TryGetInstance(out TotS.Quests.QuestManager quests) && quests.IsFTUEComplete))
        {
            respond(HttpResponse.Error(409, "the game does not offer Trash yet (the first-steps quests are not done)"));
            yield break;
        }

        Inventory source = from == "storage" ? screen.m_StorageInventory : manager.Backpack;
        List<string> steps = new();
        if (from == "storage" && screen.m_SelectedSide.ToString() != "Storage")
        {
            screen.OnStorageSideRight();
            yield return null;
        }
        else if (from == "backpack" && screen.m_SelectedSide.ToString() != "Backpack")
        {
            screen.OnStorageSideLeft();
            yield return null;
        }

        Component grid = from == "storage" ? screen.m_StorageGrid : screen.m_BackpackGrid;
        List<Grids.Entry> cells = Grids.Scan().Where(e => e.Kind == "item" && Under(e.Cell, grid)).ToList();
        List<Grids.Entry> matches = Grids.Match(cells, name, quality);
        for (int i = 0; matches.Count == 0 && from == "storage" && screen.m_NavBar?.m_NavButtons != null && i < screen.m_NavBar.m_NavButtons.Count; i++)
        {
            screen.OnNextCategory();
            yield return null;
            yield return null;
            cells = Grids.Scan().Where(e => e.Kind == "item" && Under(e.Cell, grid)).ToList();
            matches = Grids.Match(cells, name, quality);
        }

        if (matches.Count == 0)
        {
            respond(HttpResponse.Error(404, $"no '{name}' cell on the {from} side. Visible: " + string.Join(", ", cells.Select(c => c.Name + (c.Count > 1 ? $" x{c.Count}" : "")))));
            yield break;
        }

        Grids.Entry cell = matches[0];
        ItemType type = ((IGridItem)cell.Cell).IndexItem?.Top?.ItemType;
        int before = type != null ? Count(source, type, quality) : 0;
        Grids.Select(cell);
        yield return null;
        screen.OnTrash();
        yield return null;
        steps.Add($"selected {cell.Name} x{cell.Count} on the {from} side and pressed Trash");
        QuantityPickerUI picker = screen.m_QuantityPicker;
        if (picker == null || !picker.gameObject.activeInHierarchy)
        {
            respond(HttpResponse.Error(409, $"Trash did nothing for {cell.Name} (the game cannot throw it away)"));
            yield break;
        }

        yield return Quantity(picker, count, steps);
        int now = type != null ? Count(source, type, quality) : before;
        bool pending = false;
        float waitUntil = Time.realtimeSinceStartup + wait;
        while (now >= before && Time.realtimeSinceStartup < waitUntil)
        {
            yield return null;
            now = Count(source, type, quality);
            pending = now < before;
        }

        respond(HttpResponse.Json(new
        {
            trashed = before - now,
            from = source.ID,
            item = Inventories.ItemName(type) ?? name,
            pending,
            stopped = now >= before ? $"nothing was thrown away (waited {wait:0.#} s)" : null,
            steps,
            storage = OpenScreen(screen, manager),
        }, now < before ? 200 : 409));
    }

    /// <summary>The fallback: InventoryManager.Transfer, with the screen's rules (valid inventories, room).</summary>
    private static HttpResponse Direct(InventoryManager manager, string name, int? quality, int count, string to, string storageId)
    {
        Inventory storage = manager.GetInventory(storageId);
        if (storage == null)
        {
            return HttpResponse.Error(404, $"no inventory '{storageId}'");
        }

        Inventory source = to == "storage" ? manager.Backpack : storage;
        Inventory target = to == "storage" ? storage : manager.Backpack;
        List<Item> items = source.Items
            .Where(i => i != null && (string.Equals(Inventories.ItemName(i), name, StringComparison.OrdinalIgnoreCase) ||
                                      string.Equals(i.ItemType?.name, name, StringComparison.OrdinalIgnoreCase) ||
                                      (Inventories.ItemName(i) ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) &&
                        (quality == null || Quality(i) == quality))
            .ToList();
        if (items.Count == 0)
        {
            return HttpResponse.Error(404, $"no '{name}' in the {source.ID}");
        }

        List<Item> move = new();
        foreach (Item item in items.Take(count))
        {
            if (!CanMove(item, target))
            {
                break;
            }

            move.Add(item);
        }

        if (move.Count == 0)
        {
            return HttpResponse.Error(409, $"{Inventories.ItemName(items[0])} cannot go in the {target.ID} (wrong inventory, or full)");
        }

        manager.Transfer(move, target);
        return HttpResponse.Json(new { moved = move.Count, to = target.ID, item = Inventories.ItemName(move[0]), via = "InventoryManager.Transfer (fallback, no screen)", target = Capacity(target) });
    }
}

/// <summary>
/// The screens that ask the player to pick items when something does not fit, and the reward choice:
/// <list type="bullet">
/// <item><c>RewardItemTrashing</c> (<see cref="ItemTrashingPanel"/>): a reward does not fit; pick stacks to throw away, then
/// confirm (or cancel: the reward stays unclaimed).</item>
/// <item><c>ItemChoice</c> (<see cref="ItemChoicePanel"/>): pick one of the offered rewards, then confirm.</item>
/// <item>The fishing catch card's backpack (<see cref="FishingInventoryScreen"/>): Keep with a full backpack; picking a stack
/// throws it away and keeps the fish.</item>
/// </list>
/// </summary>
internal static class ItemChoices
{
    private static T Active<T>() where T : Behaviour => Object.FindObjectsOfType<T>().FirstOrDefault(c => c != null && c.isActiveAndEnabled);

    internal static FishingCaughtUI FullCatchCard()
    {
        FishingCaughtUI card = Active<FishingCaughtUI>();
        return card != null && !card.m_CanStore && card.m_BaseFishableCaughtLayout != null && card.m_BaseFishableCaughtLayout.activeInHierarchy ? card : null;
    }

    private static List<string> Names(HttpRequest request)
    {
        List<string> names = new();
        if (request.Json["items"] is JArray array)
        {
            names.AddRange(array.Select(t => t.ToString()));
        }

        if (request.Has("item"))
        {
            names.Add(request.Str("item"));
        }

        return names;
    }

    private static object Cells(Component grid) =>
        Grids.Scan().Where(e => e.Kind == "item" && e.Cell.transform.IsChildOf(grid.transform))
            .Select(e => new { name = e.Name, count = e.Count, quality = e.Quality })
            .ToList();

    // ---- the reward choice's game state (RewardGameState.ItemChoiceRewardGameState) ----

    internal static RewardGameState.ItemChoiceRewardGameState ChoiceState() =>
        Modals.StateChain().OfType<RewardGameState.ItemChoiceRewardGameState>().LastOrDefault();

    /// <summary>
    /// Whether the choice panel was set up: the state only fills it when the reward sequence's item stage (a character's
    /// <see cref="TotS.Gifting.CharacterItemStage"/>, where the items are shown) is registered. Without it the panel stays
    /// empty, its Confirm does nothing and it has no cancel: the player is stuck.
    /// </summary>
    internal static bool Initialised(ItemChoicePanel panel) => panel != null && panel.m_ItemStage != null && panel.m_SelectedStacks != null;

    /// <summary>The item stage the choice wants, and the stages registered now.</summary>
    internal static object Stage(RewardGameState.ItemChoiceRewardGameState state)
    {
        TotS.Gifting.ItemStageLookup lookup = null;
        if (Singleton<TotS.Data.LookUpManager>.TryGetInstance(out TotS.Data.LookUpManager lookups))
        {
            lookups.TryGetLookUpTableOfType(out lookup);
        }

        ulong id = state.m_ItemStageID;
        Articy.Unity.ArticyObject wanted = Clock.Safe(() => Articy.Unity.ArticyDatabase.GetObject(id));
        return new
        {
            wanted = Quests.Hex(id),
            wantedName = wanted != null ? wanted.TechnicalName : null,
            found = lookup != null && lookup.GetItemStage(id) != null,
            registered = lookup?.m_ItemStages?.Select(s => s is Component c ? c.name + " (" + Clock.Safe(() => Quests.Hex(s.Identifier.ArticyRef.id)) + ")" : s?.ToString()).ToList(),
        };
    }

    /// <summary>
    /// Completes a reward choice whose panel never initialised, through the state's own SelectionCompleted (what the
    /// panel's Confirm calls with the chosen stack): the chosen item is created from the reward's variation, as the panel
    /// creates its cells.
    /// </summary>
    internal static string CompleteThroughState(RewardGameState.ItemChoiceRewardGameState state, string name)
    {
        KeyValuePair<Variation, int>[] offered = state.m_ItemChoices?.ToArray() ?? new KeyValuePair<Variation, int>[0];
        KeyValuePair<Variation, int>[] matches = offered.Where(kv => string.Equals(Inventories.ItemName(kv.Key.ItemType), name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 0)
        {
            matches = offered.Where(kv => (Inventories.ItemName(kv.Key.ItemType) ?? kv.Key.ItemType.name).IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
        }

        if (matches.Length == 0)
        {
            throw new ApiException(404, $"no '{name}' among the reward's items: " + string.Join(", ", offered.Select(kv => Inventories.ItemName(kv.Key.ItemType))));
        }

        KeyValuePair<Variation, int> chosen = matches[0];
        state.SelectionCompleted(chosen.Key.CreateItems(chosen.Value));
        return $"chose {Inventories.ItemName(chosen.Key.ItemType)} x{chosen.Value} through ItemChoiceRewardGameState.SelectionCompleted (the game's panel was empty: its item stage is not registered)";
    }

    /// <summary>GET /backpack/choose: which item screen is open, what it wants and offers.</summary>
    public static object Describe()
    {
        ItemTrashingPanel trashing = Active<ItemTrashingPanel>();
        if (trashing != null)
        {
            return new
            {
                screen = "rewardItemTrashing",
                wants = trashing.m_TotalNumberOfItemStacksToTrash,
                selected = trashing.m_SelectedStacks?.SelectMany(kv => kv.Value).Select(s => Inventories.ItemName(s.Top)).ToList(),
                ready = trashing.SelectionRequirementMet(),
                stacksToTrash = trashing.m_ItemStacksToTrashByInventory?.Select(kv => new { inventory = kv.Key?.ID, stacks = kv.Value }).ToList(),
                cells = Cells(trashing.m_Grid),
                text = trashing.m_FullBackpackText != null && trashing.m_FullBackpackText.isActiveAndEnabled ? trashing.m_FullBackpackText.Text?.text : null,
            };
        }

        ItemChoicePanel choice = Active<ItemChoicePanel>();
        if (choice != null)
        {
            RewardGameState.ItemChoiceRewardGameState state = ChoiceState();
            bool initialised = Initialised(choice);
            return new
            {
                screen = "rewardItemChoice",
                wants = choice.m_NumberOfItemStacksToPick,
                offered = state?.m_ItemChoices?.Select(kv => new { name = Inventories.ItemName(kv.Key.ItemType), count = kv.Value }).ToList(),
                selected = choice.m_SelectedStacks?.Select(s => Inventories.ItemName(s.Top)).ToList(),
                ready = initialised && choice.SelectionRequirementMet(),
                initialised,
                stage = state != null ? Stage(state) : null,
                note = initialised ? null : "the game's panel is empty (its item stage is not registered), so the player is stuck; {item} chooses through the game state, {cancel: true} cancels the reward",
                cells = Cells(choice.m_Grid),
            };
        }

        FishingInventoryScreen swap = Active<FishingInventoryScreen>();
        if (swap != null)
        {
            return new { screen = "fishingBackpackSwap", wants = 1, note = "picking a stack throws it away and keeps the fish", cells = Cells(swap.m_Grid) };
        }

        FishingCaughtUI card = FullCatchCard();
        if (card != null)
        {
            return new { screen = "fishingCatchCardFull", note = "the backpack is full: choosing an item presses Keep, which opens the backpack to swap one stack for the fish" };
        }

        return new { screen = (string)null, note = "no item choice is open" };
    }

    /// <summary>
    /// POST /backpack/choose {items: [names] | item, quality, confirm: true, cancel}: pick the named cells on whichever
    /// item screen is open (each pick through the EventSystem and PickSlot, as a click), then press its confirm button.
    /// </summary>
    public static IEnumerator Choose(HttpRequest request, Action<HttpResponse> respond)
    {
        List<string> names = Names(request);
        int? quality = request.Has("quality") ? request.Int("quality", 0) : null;
        bool confirm = request.Bool("confirm", true);
        bool cancel = request.Bool("cancel", false);
        List<string> steps = new();
        string before = Modals.StateChain().LastOrDefault()?.DebugName;

        // The fishing catch card with a full backpack: Keep opens the swap screen
        FishingCaughtUI card = FullCatchCard();
        if (card != null && !cancel && names.Count > 0)
        {
            card.OnConfirmKeepFish();
            steps.Add("pressed Keep on the catch card (the backpack is full: the swap screen opens)");
            for (int i = 0; i < 10 && Active<FishingInventoryScreen>() == null; i++)
            {
                yield return null;
            }
        }

        ItemTrashingPanel trashing = Active<ItemTrashingPanel>();
        ItemChoicePanel choice = trashing == null ? Active<ItemChoicePanel>() : null;
        FishingInventoryScreen swap = trashing == null && choice == null ? Active<FishingInventoryScreen>() : null;
        if (trashing == null && choice == null && swap == null)
        {
            respond(HttpResponse.Error(409, "no item screen is open (reward trashing, reward choice, or the fishing backpack swap)"));
            yield break;
        }

        string screen = trashing != null ? "rewardItemTrashing" : choice != null ? "rewardItemChoice" : "fishingBackpackSwap";
        RewardGameState.ItemChoiceRewardGameState choiceState = choice != null ? ChoiceState() : null;
        if (choice != null && !Initialised(choice) && choiceState != null)
        {
            string done;
            if (cancel)
            {
                choiceState.SelectionCancelled(null);
                done = "cancelled the reward through ItemChoiceRewardGameState.SelectionCancelled (the reward stays unclaimed)";
            }
            else if (names.Count == 1)
            {
                try
                {
                    done = CompleteThroughState(choiceState, names[0]);
                }
                catch (ApiException e)
                {
                    respond(HttpResponse.Error(e.Status, e.Message));
                    yield break;
                }
            }
            else
            {
                respond(HttpResponse.Error(400, "give one {item} (or {cancel: true}): " + Newtonsoft.Json.JsonConvert.SerializeObject(Describe())));
                yield break;
            }

            steps.Add(done);
            for (int i = 0; i < 10; i++)
            {
                yield return null;
            }

            respond(HttpResponse.Json(new
            {
                screen,
                picked = cancel ? new List<string>() : names,
                confirmed = !cancel,
                cancelled = cancel,
                steps,
                gameStateBefore = before,
                gameState = Modals.StateChain().LastOrDefault()?.DebugName,
                inventoryChanges = InventoryWatch.Instance.Describe(),
            }));
            yield break;
        }

        if (cancel)
        {
            if (trashing != null)
            {
                // Close undoes the picks one by one, then cancels: the reward stays unclaimed
                for (int i = 0; i < 12 && trashing != null && trashing.isActiveAndEnabled; i++)
                {
                    trashing.DoClose();
                    yield return null;
                }

                steps.Add("cancelled the trashing (the reward stays unclaimed)");
            }
            else if (swap != null && card == null && Active<FishingCaughtUI>() is { } caught)
            {
                caught.m_BackpackInventory.SetActive(false);
                caught.m_BaseFishableCaughtLayout.SetActive(true);
                steps.Add("back to the catch card (as the cancel button does)");
            }
            else
            {
                respond(HttpResponse.Error(409, $"{screen} cannot be cancelled: pick an item"));
                yield break;
            }

            yield return null;
            respond(HttpResponse.Json(new { screen, cancelled = true, steps, gameStateBefore = before, gameState = Modals.StateChain().LastOrDefault()?.DebugName }));
            yield break;
        }

        if (names.Count == 0)
        {
            respond(HttpResponse.Error(400, "give {item} or {items: [...]}: " + Newtonsoft.Json.JsonConvert.SerializeObject(Describe())));
            yield break;
        }

        Component grid = trashing != null ? trashing.m_Grid : choice != null ? choice.m_Grid : swap.m_Grid;
        // A screen that just opened fills its grid a few frames later
        for (int i = 0; i < 90 && !Grids.Scan().Any(e => e.Kind == "item" && e.Cell.transform.IsChildOf(grid.transform)); i++)
        {
            yield return null;
        }

        List<string> picked = new();
        foreach (string name in names)
        {
            List<Grids.Entry> cells = Grids.Scan().Where(e => e.Kind == "item" && e.Cell.transform.IsChildOf(grid.transform)).ToList();
            // A stack already picked on the trashing screen is skipped, so the same name twice picks two stacks
            if (trashing != null)
            {
                HashSet<IndexItem> selected = new(trashing.m_SelectedStacks.SelectMany(kv => kv.Value));
                cells = cells.Where(c => !selected.Contains(((IGridItem)c.Cell).IndexItem)).ToList();
            }

            List<Grids.Entry> matches = Grids.Match(cells, name, quality);
            if (matches.Count == 0)
            {
                respond(HttpResponse.Error(404, $"no '{name}' cell on {screen}" + (picked.Count > 0 ? $" (picked so far: {string.Join(", ", picked)})" : "") +
                                                ". Cells: " + string.Join(", ", cells.Select(c => c.Name + (c.Count > 1 ? $" x{c.Count}" : "")))));
                yield break;
            }

            Grids.Entry cell = matches[0];
            Grids.Select(cell);
            yield return null;
            cell.PickAction?.Invoke();
            picked.Add(cell.Name);
            steps.Add($"picked {cell.Name} x{cell.Count}");
            yield return null;
            if (swap != null)
            {
                break; // one pick swaps the stack for the fish and closes the screen
            }
        }

        bool confirmed = false;
        if (confirm && swap == null)
        {
            Button button = trashing != null ? trashing.m_ConfimButton : choice.m_ConfimButton;
            bool ready = trashing != null ? trashing.SelectionRequirementMet() : choice.SelectionRequirementMet();
            if (!ready || button == null || !button.IsInteractable())
            {
                respond(HttpResponse.Json(new
                {
                    screen,
                    picked,
                    confirmed = false,
                    note = trashing != null ? $"not enough stacks picked yet: it wants {trashing.m_TotalNumberOfItemStacksToTrash}" : "the choice is not complete",
                    state = Describe(),
                    steps,
                }, 409));
                yield break;
            }

            button.onClick.Invoke();
            confirmed = true;
            steps.Add($"pressed {UiButtons.Label(button)}");
            yield return null;
            yield return null;
        }

        for (int i = 0; i < 10; i++)
        {
            yield return null;
        }

        respond(HttpResponse.Json(new
        {
            screen,
            picked,
            confirmed,
            steps,
            gameStateBefore = before,
            gameState = Modals.StateChain().LastOrDefault()?.DebugName,
            inventoryChanges = InventoryWatch.Instance.Describe(),
            next = Describe(),
        }));
    }
}

/// <summary>GET /rewards: the unclaimed rewards (RewardsManager), what they give, and whether they fit.</summary>
internal static class Rewards
{
    public static object Describe()
    {
        if (!Singleton<RewardsManager>.TryGetInstance(out RewardsManager rewards))
        {
            throw new ApiException(409, "no rewards manager: load a world first");
        }

        return new
        {
            unclaimed = (rewards.m_UnclaimedRewards ?? new List<RewardsManager.UnclaimedReward>()).Select(r =>
            {
                Dictionary<Inventory, int> trash = null;
                bool? fits = null;
                try
                {
                    trash = r.GetNumberOfItemStacksToTrash();
                    fits = r.CanAwardEverything();
                }
                catch (Exception)
                {
                    // a reward with no database entry
                }

                return new
                {
                    giver = r.RewardGiverRelationshipKey,
                    reward = r.RewardKey,
                    choiceOfItem = r.ChoiceOfItem,
                    mailed = r.RewardMailed,
                    pointsAwarded = r.PointsAwarded,
                    items = r.RewardVariations?.Select(kv => new
                    {
                        name = Inventories.ItemName(kv.Key.ItemType) ?? kv.Key.ItemType?.name,
                        count = kv.Value,
                        inventory = SafeTarget(kv.Key.ItemType),
                    }).ToList(),
                    fits,
                    stacksToTrash = trash?.Select(kv => new { inventory = kv.Key?.ID, stacks = kv.Value }).ToList(),
                };
            }).ToList(),
            note = "A reward with items is given in its giver's dialogue (a reward sequence). If it does not fit, the game first asks which stacks to throw away (RewardItemTrashing); a choice reward asks which item to take (ItemChoice). POST /backpack/choose answers both.",
        };
    }

    /// <summary>
    /// POST /rewards/queue {reward, giver}: TEST AID. Queue a copy of a reward for an NPC (RewardsManager.QueueReward, as the
    /// game's quest rewards and its debug panel do). The NPC's dialogue then offers it (a prompted reward response that runs
    /// their reward dialogue and its reward sequence). Changes the save.
    /// </summary>
    public static object Queue(HttpRequest request)
    {
        if (!Singleton<RewardsManager>.TryGetInstance(out RewardsManager rewards))
        {
            throw new ApiException(409, "no rewards manager: load a world first");
        }

        string key = request.Str("reward") ?? throw new ApiException(400, "give {reward}: a reward key, e.g. Reward_LST_Completion (GET /rewards lists the unclaimed ones)");
        string giver = request.Str("giver") ?? throw new ApiException(400, "give {giver}: the NPC's relationship key, e.g. Old_Noakes");
        if (rewards.GetReward(key) == null)
        {
            throw new ApiException(404, $"no reward '{key}' in the rewards database");
        }

        rewards.QueueReward(key, giver, allowOverrideShowPrompt: true, showPrompt: true, out RewardsManager.UnclaimedReward queued);
        bool choice = request.Bool("choice", false);
        if (choice && queued != null)
        {
            // No reward in the game's data offers a choice of item, so the ItemChoice screen never opens in normal play. This
            // makes this one copy a choice (the readonly flag the reward sequence reads); the database is untouched, and the
            // flag is not saved: after a load the copy is an ordinary reward again
            HarmonyLib.AccessTools.Field(typeof(RewardsManager.UnclaimedReward), nameof(RewardsManager.UnclaimedReward.ChoiceOfItem)).SetValue(queued, true);
        }

        return new
        {
            queued = new { giver, reward = key, copy = queued?.RewardInstanceIndex, choiceOfItem = queued?.ChoiceOfItem },
            note = choice ? "this copy offers a choice of item (session only): its reward dialogue opens the ItemChoice screen" : null,
            rewards = Describe(),
        };
    }

    private static string SafeTarget(ItemType type)
    {
        try
        {
            return RewardsDatabase.RewardsLevel.GetTargetInventory(type);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
