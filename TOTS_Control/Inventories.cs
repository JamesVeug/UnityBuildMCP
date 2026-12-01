using System;
using System.Collections.Generic;
using System.Linq;
using TotS;
using TotS.Inventory;
using TotS.Items;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// Read-only inventory reporting: every <see cref="InventoryManager"/> inventory with its items (localised name,
/// count, stacks, quality) and capacity in stacks, the player's money and the equipped tool.
/// <see cref="InventoryWatch"/> counts changes and remembers the latest additions and removals.
/// </summary>
internal static class Inventories
{
    internal static string ItemName(ItemType type)
    {
        if (type == null)
        {
            return null;
        }

        try
        {
            // A key with no translation comes back as the key itself (body-customisation "recipes" in the Wardrobe do)
            string name = type.DisplayName();
            return string.IsNullOrEmpty(name) || name == type.DisplayNameKey() ? null : name;
        }
        catch (Exception)
        {
            return type.name;
        }
    }

    internal static string ItemName(Item item) => item == null ? null : ItemName(item.ItemType);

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

    public static object Describe(HttpRequest request)
    {
        if (!Singleton<InventoryManager>.TryGetInstance(out InventoryManager manager))
        {
            throw new ApiException(409, "no inventory manager: load a world first");
        }

        string only = request.Str("inventory");
        bool empty = request.Bool("empty", false);
        bool full = request.Bool("full", false);
        bool ids = request.Bool("ids", false);

        List<Inventory> inventories = manager.m_Inventories.Values
            .Where(i => i != null)
            .OrderBy(i => Array.IndexOf(InventoryManager.WellKnownIDs, i.ID) is var index && index >= 0 ? index : int.MaxValue)
            .ThenBy(i => i.ID)
            .ToList();

        if (only != null)
        {
            inventories = inventories.Where(i => string.Equals(i.ID, only, StringComparison.OrdinalIgnoreCase)).ToList();
            if (inventories.Count == 0)
            {
                throw new ApiException(404, $"no inventory '{only}'. Known: " + string.Join(", ", manager.m_Inventories.Keys));
            }
        }
        else if (!empty)
        {
            inventories = inventories.Where(i => i.Items.Count > 0).ToList();
        }

        return new
        {
            money = manager.PlayerCurrency,
            tool = Tool(),
            changes = InventoryWatch.Instance.Describe(),
            inventories = inventories.Select(i => Describe(i, full || only != null || !Collection(i), ids)),
            hidden = only == null && !empty
                ? manager.m_Inventories.Values.Where(i => i != null && i.Items.Count == 0).Select(i => i.ID)
                : null,
            note = only != null ? null :
                "Recipes and Wardrobe (unlockables, not carried items) are summarised: pass inventory=<id> or full=true for their items. " +
                (empty ? "" : "Empty inventories are only named in 'hidden'; empty=true lists them."),
        };
    }

    /// <summary>Unlock collections rather than storage: what the player knows (recipes) or can wear, not what they carry.</summary>
    private static bool Collection(Inventory inventory) => inventory.ID == "Recipes" || inventory.ID == "Wardrobe";

    private static object Describe(Inventory inventory, bool withItems, bool withIds = false)
    {
        bool infinite = inventory.Capacity.IsInfinite;
        if (!withItems)
        {
            return new { id = inventory.ID, name = Quests.Localize(inventory.DisplayNameKey), itemCount = inventory.Items.Count, items = (object)null };
        }

        List<IndexItem> stacks = inventory.m_Index.Stacks.ToList();

        // One entry per item type and quality, as the inventory screen groups them (it shows one cell per stack)
        var items = stacks
            .Where(s => s != null && s.Count > 0)
            .GroupBy(s => (type: s.Top.ItemType, quality: Quality(s.Top)))
            .Select(g => new
            {
                name = ItemName(g.Key.type),
                type = g.Key.type != null ? g.Key.type.name : null,
                count = g.Sum(s => s.Count),
                stacks = g.Count(),
                quality = g.Key.quality,
                // Each item's ItemManager ID, lowest first (ids=true)
                ids = withIds ? g.SelectMany(s => s.Items).Where(i => i != null).Select(i => (ulong)i.ID).OrderBy(id => id).ToList() : null,
            })
            .ToList();

        return new
        {
            id = inventory.ID,
            name = Quests.Localize(inventory.DisplayNameKey),
            // Capacity is in stacks (cells), not items; null when unlimited
            capacity = infinite ? (int?)null : (int)inventory.Capacity,
            stacksUsed = inventory.StackCount,
            freeStacks = infinite ? (int?)null : inventory.EmptyStacks,
            itemCount = inventory.Items.Count,
            items,
        };
    }

    internal static object Tool()
    {
        if (!Singleton<PlayerHandManager>.TryGetInstance(out PlayerHandManager hands))
        {
            return null;
        }

        Item current = hands.CurrentToolItem;
        return new
        {
            equipped = ItemName(current),
            type = current?.ItemType != null ? current.ItemType.name : null,
            // Stashed: equipped but put away (not in the hobbit's hand)
            stashed = hands.Stashed,
            unlocked = hands.ToolsUnlocked?.Where(t => t != null).Select(ItemName),
            // The tool wheel's slots in order (null = empty slot)
            slots = hands.ToolsUnlocked?.Select(ItemName),
        };
    }
}

/// <summary>
/// Follows the world-scoped <see cref="InventoryManager"/>: counts its AddedItem / RemovedItem / TransferredItem events and
/// money changes in <see cref="Version"/>, and keeps the last few, so a client can see what a pickup or a catch added.
/// </summary>
internal sealed class InventoryWatch : MonoBehaviour
{
    private const int kRecentCount = 12;

    public static InventoryWatch Instance { get; private set; }

    public int Version { get; private set; }

    private InventoryManager m_Subscribed;
    private int m_Money = int.MinValue;
    private readonly List<object> m_Recent = new();

    private void Awake() => Instance = this;

    private void OnDestroy() => Unsubscribe();

    private void Unsubscribe()
    {
        if (!ReferenceEquals(m_Subscribed, null))
        {
            m_Subscribed.AddedItem -= OnAdded;
            m_Subscribed.RemovedItem -= OnRemoved;
            m_Subscribed.TransferredItem -= OnTransferred;
            m_Subscribed = null;
        }
    }

    private void Update()
    {
        Singleton<InventoryManager>.TryGetInstance(out InventoryManager manager);
        if (!ReferenceEquals(manager, m_Subscribed))
        {
            Unsubscribe();
            if (manager != null)
            {
                manager.AddedItem += OnAdded;
                manager.RemovedItem += OnRemoved;
                manager.TransferredItem += OnTransferred;
                m_Subscribed = manager;
                m_Money = manager.PlayerCurrency;
            }
        }

        if (manager != null && manager.PlayerCurrency != m_Money)
        {
            Record(new { kind = "money", from = m_Money, to = manager.PlayerCurrency });
            m_Money = manager.PlayerCurrency;
        }
    }

    private void Record(object change)
    {
        Version++;
        m_Recent.Insert(0, new { version = Version, frame = Time.frameCount, time = Json.R(Time.realtimeSinceStartup), change });
        if (m_Recent.Count > kRecentCount)
        {
            m_Recent.RemoveAt(m_Recent.Count - 1);
        }
    }

    private static object Names(IEnumerable<Item> items) =>
        items?.Where(i => i != null)
            .GroupBy(Inventories.ItemName)
            .Select(g => new { name = g.Key, count = g.Count() })
            .ToList();

    private void OnAdded(Item item, int quantity, string inventoryId) =>
        Record(new { kind = "added", item = Inventories.ItemName(item), count = quantity, inventory = inventoryId });

    // The game hands over pooled lists: read them now
    private void OnRemoved(Inventory inventory, IEnumerable<Item> items) =>
        Record(new { kind = "removed", items = Names(items), inventory = inventory?.ID });

    private void OnTransferred(IEnumerable<Item> items, string fromInventory, string toInventory) =>
        Record(new { kind = "transferred", items = Names(items), from = fromInventory, to = toInventory });

    public object Describe() => new { version = Version, recent = m_Recent.ToList() };

    /// <summary>The changes recorded after version <paramref name="version"/>, oldest first (at most the last few).</summary>
    public List<object> Since(int version)
    {
        List<object> changes = new();
        for (int i = Mathf.Min(Version - version, m_Recent.Count) - 1; i >= 0; i--)
        {
            changes.Add(m_Recent[i]);
        }

        return changes;
    }
}
