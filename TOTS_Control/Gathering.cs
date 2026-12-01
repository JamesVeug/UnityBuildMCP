using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TotS;
using TotS.DateTime;
using TotS.Foraging;
using TotS.Input;
using TotS.Inventory;
using TotS.Items;
using TotS.UI;
using UnityEngine;
using UnityEngine.AI;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// The forageables in the world (mushrooms, herbs, berries: <see cref="ForageableItem"/>) and pick-ups
/// (<see cref="CollectibleInteractionHandler"/>), with the game's own rules for whether Use picks one now:
/// <list type="bullet">
/// <item><c>InteractableItem.TouchPreTouch</c> makes the object untouchable (never highlighted) unless
/// <see cref="ForageableItem.CanShowAsInteractable"/>: the held tool meets its <see cref="InteractionConfig"/> and
/// <c>ForageableAspect.Instance.IsHarvestable()</c>.</item>
/// <item>A highlighted forageable whose item does not fit its inventory is drawn as invalid; Use then shows the
/// backpack-full prompt (<see cref="BackpackCapacityPrompt.BackpackFull"/>) and picks nothing.</item>
/// <item>Harvestable comes from the spawner (<see cref="ItemSpawner"/> under an <see cref="ItemSpawnerLocation"/>):
/// out of season it hides its items, or for bushes (random-activation spawners, whose items stay in the world) keeps
/// them all un-harvestable; a picked bush item stays un-harvestable until the spawner refreshes, every few days.</item>
/// </list>
/// </summary>
internal static class Forageables
{
    internal sealed class Entry
    {
        public string Kind; // forageable | collectible
        public Component Client;
        public Item Item; // the item lying in the world (the forageable itself)
        public ItemType Picks; // what Use adds to an inventory
        public Transform Root;
        public Vector3 Position;
        public float Distance;
        public bool Harvestable;
        public bool ToolOk;
        public bool ToolOkHandsFree;
        public List<string> Tools = new();
        public bool Hands;
        public bool CanStore;
        public string Inventory;
        public int? Quality;
        public ItemSpawner Spawner;

        public bool Usable => Harvestable && ToolOk && CanStore;
    }

    private static int? Quality(Item item)
    {
        try
        {
            QualityAspect.Instance quality = item?.GetAspect<QualityAspect.Instance>();
            return quality?.Quality;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static InputManager.IHoldable Held()
    {
        try
        {
            return InputManager.Instance?.Interaction?.GetHeldHoldable();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Which spawner owns each world item: spawners keep their items in a list, the items do not point back.</summary>
    private static Dictionary<Item, ItemSpawner> SpawnerMap(out List<ItemSpawner> spawners)
    {
        spawners = Object.FindObjectsOfType<ItemSpawner>().Where(s => s != null).ToList();
        Dictionary<Item, ItemSpawner> map = new();
        foreach (ItemSpawner spawner in spawners)
        {
            if (spawner.m_CurrentItems == null)
            {
                continue;
            }

            foreach (Item item in spawner.m_CurrentItems)
            {
                if (item != null)
                {
                    map[item] = spawner;
                }
            }
        }

        return map;
    }

    private static Inventory InventoryFor(ItemType type, out string id)
    {
        id = type?.GetAspect<StorageAspect>()?.DefaultInventory;
        return id != null && Singleton<InventoryManager>.TryGetInstance(out InventoryManager manager) ? manager.GetInventory(id) : null;
    }

    /// <summary>Every forageable and pick-up in the world, nearest first.</summary>
    public static List<Entry> Scan(Vector3 from, float radius, out List<ItemSpawner> spawners)
    {
        Dictionary<Item, ItemSpawner> owners = SpawnerMap(out spawners);
        InputManager.IHoldable held = Held();
        List<Entry> entries = new();

        foreach (ForageableItem forageable in Object.FindObjectsOfType<ForageableItem>())
        {
            Item item = forageable.ItemComponent != null ? forageable.ItemComponent.Item : null;
            if (item == null || item.CurrentContext == CommonContexts.Null)
            {
                continue;
            }

            Transform root = item.ContextGameObject != null ? item.ContextGameObject.transform : forageable.ItemComponent.transform;
            float distance = Autopilot.Flat(from, root.position);
            if (distance > radius)
            {
                continue;
            }

            ForageableAspect aspect = item.GetAspect<ForageableAspect>();
            ForageableAspect.Instance instance = item.GetAspect<ForageableAspect.Instance>();
            InteractionConfig config = forageable.m_InteractionConfig;
            Entry entry = new()
            {
                Kind = "forageable",
                Client = forageable,
                Item = item,
                Picks = aspect?.HarvestItemType,
                Root = root,
                Position = root.position,
                Distance = distance,
                Harvestable = instance != null && instance.IsHarvestable(),
                ToolOk = config == null || config.MeetsInteractionRequirements(held),
                ToolOkHandsFree = config == null || config.MeetsInteractionRequirements(null),
                Hands = config != null && config.IsHands,
                Quality = Quality(item),
                Spawner = owners.TryGetValue(item, out ItemSpawner spawner) ? spawner : null,
            };
            if (config?.m_ToolRequirements != null)
            {
                entry.Tools = config.m_ToolRequirements.Where(t => t != null).Select(t => Inventories.ItemName(t) ?? t.name).ToList();
            }

            try
            {
                entry.CanStore = aspect != null && forageable.CheckSpaceInInventory();
            }
            catch (Exception)
            {
                entry.CanStore = false;
            }

            InventoryFor(entry.Picks, out entry.Inventory);
            entries.Add(entry);
        }

        foreach (CollectibleInteractionHandler collectible in Object.FindObjectsOfType<CollectibleInteractionHandler>())
        {
            Item item = collectible.m_ItemComponent != null ? collectible.m_ItemComponent.Item : null;
            if (item == null || item.CurrentContext == CommonContexts.Null)
            {
                continue;
            }

            Transform root = item.ContextGameObject != null ? item.ContextGameObject.transform : collectible.transform;
            float distance = Autopilot.Flat(from, root.position);
            if (distance > radius)
            {
                continue;
            }

            StorageAspect storage = item.ItemType?.GetAspect<StorageAspect>();
            entries.Add(new Entry
            {
                Kind = "collectible",
                Client = collectible,
                Item = item,
                Picks = item.ItemType,
                Root = root,
                Position = root.position,
                Distance = distance,
                Harvestable = true,
                ToolOk = true,
                ToolOkHandsFree = true,
                Hands = true,
                CanStore = collectible.CanAdd(),
                Inventory = storage?.ValidInventories?.FirstOrDefault(),
                Quality = Quality(item),
            });
        }

        return entries.OrderBy(e => e.Distance).ToList();
    }

    private static string Seasons(ItemSpawnerLocation location) =>
        location?.DatabaseEntry?.Season?.Availabilities == null ? null
            : string.Join(", ", location.DatabaseEntry.Season.Availabilities.Where(a => a.IsAvailable).Select(a => a.Season.ToString()));

    private static ShireDateTimeConstants.Season? CurrentSeason() =>
        Singleton<DateTimeManager>.TryGetInstance(out DateTimeManager time) ? time.CurrentSeason : null;

    /// <summary>Days until the spawner refreshes (its items come back), or null when it waits for the season.</summary>
    private static long? RefreshInDays(ItemSpawnerLocation location)
    {
        if (location == null || location.m_DaysRemainingToRefresh == int.MinValue)
        {
            return null;
        }

        return Math.Max(0, location.m_DaysRemainingToRefresh - location.DaysSinceRefresh);
    }

    /// <summary>The chance that a refresh grows nothing (the spawn-count weighting's entry for 0).</summary>
    private static float? NoneChance(ItemSpawnerLocation location)
    {
        List<int> weights = location?.DatabaseEntry?.SpawnCountWeighting;
        if (weights == null || weights.Count == 0 || weights.Sum() <= 0)
        {
            return null;
        }

        return (float)weights[0] / weights.Sum();
    }

    private static string RefreshText(ItemSpawnerLocation location)
    {
        long? days = RefreshInDays(location);
        return days == null ? "at the next day change once in season" : days <= 0 ? "at the next day change" : $"in {days} day{(days == 1 ? "" : "s")}";
    }

    /// <summary>Why Use would not pick this now (null when it would), in the game's order: highlight first, then room.</summary>
    public static string WhyNot(Entry e)
    {
        List<string> reasons = new();
        if (!e.Harvestable)
        {
            ItemSpawnerLocation location = e.Spawner != null ? e.Spawner.m_Location : null;
            if (location == null)
            {
                reasons.Add("not harvestable (already picked; no spawner refreshes it)");
            }
            else if (!location.m_SpawnedItemsEnabled)
            {
                string tale = location.DatabaseEntry?.TaleID;
                reasons.Add("its spawner is switched off" + (!string.IsNullOrEmpty(tale) ? $" until the tale {tale}" : " (a quest turns it on)"));
            }
            else if (!location.IsInSeason())
            {
                reasons.Add($"out of season: it grows in {Seasons(location)}; it is {CurrentSeason()}");
            }
            else if (e.Spawner.m_Mode == ItemSpawner.Mode.RandomActivation && e.Spawner.m_PreventForageableActivation)
            {
                reasons.Add($"not grown yet: the spawner was out of season at its last refresh; it refreshes {RefreshText(location)}");
            }
            else if (e.Spawner.m_Mode == ItemSpawner.Mode.RandomActivation)
            {
                // A bush keeps all its berry clusters; each refresh activates a random number of them, which can be none
                float? none = NoneChance(location);
                reasons.Add($"not grown on this refresh, or already picked: {e.Spawner.RemainingHarvestableCount} of its spawner's {e.Spawner.m_CurrentItems?.Count ?? 0} are harvestable" +
                            (none is > 0f ? $" (a refresh grows none {none:P0} of the time)" : "") + $"; it refreshes {RefreshText(location)}");
            }
            else
            {
                reasons.Add($"already picked; the spawner refreshes {RefreshText(location)}");
            }
        }

        if (!e.ToolOk)
        {
            reasons.Add(e.ToolOkHandsFree
                ? "the tool in hand blocks it: put the tool away (tool_equip {stash: true})"
                : $"needs {(e.Tools.Count > 0 ? string.Join(" or ", e.Tools) : "a tool")} in hand");
        }
        else if (!e.Hands && e.Kind == "forageable")
        {
            reasons.Add("its interaction is not a hands one: Use does not pick it (a tool's own action does)");
        }

        if (!e.CanStore)
        {
            Inventory inventory = InventoryFor(e.Picks, out string id);
            reasons.Add($"no room: the {id ?? "inventory"} is full" +
                        (inventory != null && !inventory.Capacity.IsInfinite ? $" ({inventory.StackCount}/{(int)inventory.Capacity} stacks)" : "") +
                        "; Use shows the game's 'backpack full' prompt");
        }

        return reasons.Count > 0 ? string.Join("; ", reasons) : null;
    }

    /// <summary>The entry for one object (a forageable's root or anything under it), for the approach job's reports.</summary>
    public static Entry For(Transform target)
    {
        if (target == null)
        {
            return null;
        }

        ForageableItem forageable = target.GetComponentInChildren<ForageableItem>() ?? target.GetComponentInParent<ForageableItem>();
        CollectibleInteractionHandler collectible = forageable == null ? target.GetComponentInChildren<CollectibleInteractionHandler>() ?? target.GetComponentInParent<CollectibleInteractionHandler>() : null;
        Component client = (Component)forageable ?? collectible;
        if (client == null)
        {
            return null;
        }

        return Scan(target.position, 3f, out _).FirstOrDefault(e => e.Client == client);
    }

    internal static string Name(Entry e) => Inventories.ItemName(e.Picks) ?? e.Picks?.name ?? Inventories.ItemName(e.Item) ?? e.Root.name;

    /// <summary>Whether an entry matches a name: the item it gives, the forageable item, their type names, or the object.</summary>
    internal static bool Matches(Entry e, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return true;
        }

        bool Has(string s) => s != null && s.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
        return Has(Inventories.ItemName(e.Picks)) || Has(e.Picks?.name) || Has(Inventories.ItemName(e.Item)) || Has(e.Item?.ItemType?.name) || Has(e.Root?.name);
    }

    private static object Walkable(Vector3 position) =>
        NavMesh.SamplePosition(position, out NavMeshHit hit, 3f, NavMesh.AllAreas) ? Json.V(hit.position) : null;

    private static bool Highlighted(Entry e)
    {
        InputManager.IInteractable touched = InputManager.Instance?.Interaction?.TouchedInteractable;
        if (touched?.GameObject == null)
        {
            return false;
        }

        Transform t = touched.GameObject.transform;
        return t == e.Root || t.IsChildOf(e.Root) || e.Root.IsChildOf(t);
    }

    internal static object Describe(Entry e)
    {
        ItemSpawnerLocation location = e.Spawner != null ? e.Spawner.m_Location : null;
        string source = Inventories.ItemName(e.Item);
        return new
        {
            kind = e.Kind,
            name = Name(e),
            item = e.Picks?.name,
            source = source != Name(e) ? source ?? e.Item?.ItemType?.name : null,
            quality = e.Quality,
            position = Json.V(e.Position),
            distance = Json.R(e.Distance),
            walkTo = Walkable(e.Position),
            usable = e.Usable,
            harvestable = e.Harvestable,
            why = WhyNot(e),
            highlighted = Highlighted(e),
            tools = e.Tools.Count > 0 ? e.Tools : null,
            hands = e.Hands,
            canStore = e.CanStore,
            inventory = e.Inventory,
            spawner = location == null ? null : new
            {
                id = location.SpawnerLocationID,
                mode = e.Spawner.m_Mode.ToString(),
                enabled = location.m_SpawnedItemsEnabled,
                inSeason = location.IsInSeason(),
                seasons = Seasons(location),
                remaining = e.Spawner.RemainingHarvestableCount,
                refreshInDays = RefreshInDays(location),
            },
            path = Json.Path(e.Root),
        };
    }

    /// <summary>The spawners within the radius: what they grow, whether in season, and how many are left.</summary>
    private static object Spawners(IEnumerable<ItemSpawner> spawners, Vector3 from, float radius) =>
        spawners
            .Where(s => s.m_Location != null && Autopilot.Flat(from, s.transform.position) <= radius)
            .OrderBy(s => Autopilot.Flat(from, s.transform.position))
            .Select(s => new
            {
                id = s.m_Location.SpawnerLocationID,
                grows = Inventories.ItemName(s.m_Location.DatabaseEntry?.CollectedItemType) ?? s.m_Location.DatabaseEntry?.CollectedItemType?.name,
                mode = s.m_Mode.ToString(),
                distance = Json.R(Autopilot.Flat(from, s.transform.position)),
                enabled = s.m_Location.m_SpawnedItemsEnabled,
                inSeason = s.m_Location.DatabaseEntry != null ? s.m_Location.IsInSeason() : (bool?)null,
                seasons = Seasons(s.m_Location),
                harvestable = s.RemainingHarvestableCount,
                items = s.m_CurrentItems?.Count ?? 0,
                refreshInDays = RefreshInDays(s.m_Location),
                growsNoneChance = NoneChance(s.m_Location) is { } none ? Json.R(none) : (float?)null,
                tale = string.IsNullOrEmpty(s.m_Location.DatabaseEntry?.TaleID) ? null : s.m_Location.DatabaseEntry.TaleID,
            })
            .ToList();

    /// <summary>GET /forageables {name, radius: 40, limit: 30, all: false, spawners: false}.</summary>
    public static object List(HttpRequest request)
    {
        if (!PlayerManager.TryGetActivePlayer(out Player player) || player == null)
        {
            throw new ApiException(409, "no active player: load a world first");
        }

        Vector3 from = player.transform.position;
        float radius = request.Float("radius", 40f);
        string name = request.Str("name");
        bool all = request.Bool("all", false);
        int limit = request.Int("limit", 30);

        List<Entry> entries = Scan(from, radius, out List<ItemSpawner> spawners).Where(e => Matches(e, name)).ToList();
        List<Entry> shown = all ? entries : entries.Where(e => e.Usable).ToList();
        return new
        {
            count = shown.Count,
            usable = entries.Count(e => e.Usable),
            notUsable = entries.Count(e => !e.Usable),
            radius,
            season = CurrentSeason()?.ToString(),
            heldTool = Held()?.Item != null ? Inventories.ItemName(Held().Item) : null,
            backpack = Backpack(),
            forageables = shown.Take(limit).Select(Describe).ToList(),
            // Why the others cannot be picked, grouped
            notUsableReasons = all ? null : entries.Where(e => !e.Usable)
                .GroupBy(e => (Name(e), WhyNot(e)))
                .Select(g => new { name = g.Key.Item1, why = g.Key.Item2, count = g.Count(), nearest = Json.R(g.Min(e => e.Distance)) })
                .OrderBy(g => g.nearest)
                .Take(limit)
                .ToList(),
            spawners = request.Bool("spawners", false) ? Spawners(spawners, from, radius) : null,
            recent = ForageWatch.Instance.Describe(5),
        };
    }

    internal static object Backpack()
    {
        if (!Singleton<InventoryManager>.TryGetInstance(out InventoryManager manager) || manager.Backpack == null)
        {
            return null;
        }

        Inventory backpack = manager.Backpack;
        return new { stacksUsed = backpack.StackCount, capacity = backpack.Capacity.IsInfinite ? (int?)null : (int)backpack.Capacity, full = backpack.EmptyStacks == 0 };
    }
}

/// <summary>
/// Records every pick: <see cref="ForagingManager.NewForageablePickedEvent"/> (the game's ForageablePicked, raised only when
/// an item was added), pick-ups, uses that added nothing, and the game's backpack-full prompt.
/// </summary>
internal sealed class ForageWatch : MonoBehaviour
{
    private const int kKeep = 30;

    internal sealed class Pick
    {
        public int Version;
        public float Time;
        public string Kind; // picked | collected | refused | pending | backpackFull
        public string Item;
        public string Type;
        public int? Quality;
        public string Inventory;
        public string Source;
        public Vector3? Where;
        public string Note;

        public object Describe() => new
        {
            version = Version,
            time = Json.R(Time),
            kind = Kind,
            item = Item,
            type = Type,
            quality = Quality,
            inventory = Inventory,
            source = Source,
            where = Where.HasValue ? Json.V(Where.Value) : null,
            note = Note,
        };
    }

    public static ForageWatch Instance { get; private set; }

    public int Version { get; private set; }

    public int Picked { get; private set; }

    public int BackpackFullCount { get; private set; }

    private readonly List<Pick> m_Recent = new();

    // Set while ForageableItem.Interact / CollectibleInteractionHandler.Interact runs
    private static string s_Source;
    private static Vector3? s_SourceAt;
    private static int s_PicksBefore;
    private static bool s_CouldStore;

    private void Awake() => Instance = this;

    private void Record(Pick pick)
    {
        Version++;
        pick.Version = Version;
        pick.Time = UnityEngine.Time.realtimeSinceStartup;
        m_Recent.Insert(0, pick);
        if (m_Recent.Count > kKeep)
        {
            m_Recent.RemoveAt(m_Recent.Count - 1);
        }

        ControlPlugin.Log.LogInfo($"Forage: {pick.Kind} {pick.Item}" + (pick.Source != null ? $" from {pick.Source}" : "") + (pick.Note != null ? $" ({pick.Note})" : ""));
    }

    /// <summary>The picks recorded after <paramref name="version"/>, oldest first.</summary>
    public List<Pick> Since(int version) => m_Recent.Where(p => p.Version > version).OrderBy(p => p.Version).ToList();

    public object Describe(int limit = 10) => new
    {
        version = Version,
        picked = Picked,
        backpackFullPrompts = BackpackFullCount,
        recent = m_Recent.Take(limit).Select(p => p.Describe()).ToList(),
    };

    private static string Source(Item item, Component client) =>
        (Inventories.ItemName(item) ?? item?.ItemType?.name ?? client.name);

    [HarmonyPatch(typeof(ForageableItem), nameof(ForageableItem.Interact))]
    private static class ForageableInteract
    {
        private static void Prefix(ForageableItem __instance)
        {
            Item item = __instance.ItemComponent != null ? __instance.ItemComponent.Item : null;
            s_Source = Source(item, __instance);
            s_SourceAt = __instance.transform.position;
            s_PicksBefore = Instance != null ? Instance.Picked : 0;
            s_CouldStore = item != null && __instance.CheckSpaceInInventory();
        }

        private static void Postfix(ForageableItem __instance)
        {
            if (Instance != null && Instance.Picked == s_PicksBefore)
            {
                Item item = __instance != null && __instance.ItemComponent != null ? __instance.ItemComponent.Item : null;
                ItemType type = item?.GetAspect<ForageableAspect>()?.HarvestItemType;
                bool stillThere = item != null && item.GetAspect<ForageableAspect.Instance>()?.IsHarvestable() == true;
                if (s_CouldStore && stillThere)
                {
                    // The item would fit and the plant is still there, yet the game's pick added nothing: another mod
                    // stopped it (the Multiplayer mod asks the game that decides the area, and picks when it agrees)
                    Instance.Record(new Pick
                    {
                        Kind = "pending",
                        Item = Inventories.ItemName(type),
                        Type = type?.name,
                        Source = s_Source,
                        Where = s_SourceAt,
                        Inventory = type?.GetAspect<StorageAspect>()?.DefaultInventory,
                        Note = "Use reached the forageable and the item would fit, but nothing was added yet (in multiplayer: waiting for the game that decides the area)",
                    });
                    s_Source = null;
                    s_SourceAt = null;
                    return;
                }

                // Interact returns early when the item does not fit its inventory
                Instance.Record(new Pick
                {
                    Kind = "refused",
                    Item = Inventories.ItemName(type),
                    Type = type?.name,
                    Source = s_Source,
                    Where = s_SourceAt,
                    Inventory = type?.GetAspect<StorageAspect>()?.DefaultInventory,
                    Note = "Use reached the forageable but nothing was added (no room)",
                });
            }

            s_Source = null;
            s_SourceAt = null;
        }
    }

    [HarmonyPatch(typeof(ForagingManager), nameof(ForagingManager.NewForageablePickedEvent))]
    private static class ForageablePicked
    {
        // forageableItem is the item that was added to the inventory
        private static void Postfix(Item forageableItem)
        {
            if (Instance == null || forageableItem == null)
            {
                return;
            }

            Instance.Picked++;
            string inventory = Singleton<InventoryManager>.TryGetInstance(out InventoryManager manager) ? manager.Inventory(forageableItem)?.ID : null;
            Instance.Record(new Pick
            {
                Kind = "picked",
                Item = Inventories.ItemName(forageableItem),
                Type = forageableItem.ItemType?.name,
                Quality = forageableItem.GetAspect<QualityAspect.Instance>()?.Quality,
                Inventory = inventory,
                Source = s_Source,
                Where = s_SourceAt,
            });
        }
    }

    [HarmonyPatch(typeof(CollectibleInteractionHandler), nameof(CollectibleInteractionHandler.Interact))]
    private static class CollectibleInteract
    {
        private static void Prefix(CollectibleInteractionHandler __instance, out bool __state)
        {
            __state = __instance.CanAdd();
            s_Source = Source(__instance.m_ItemComponent?.Item, __instance);
            s_SourceAt = __instance.transform.position;
        }

        private static void Postfix(CollectibleInteractionHandler __instance, bool __state)
        {
            Item item = __instance.m_ItemComponent?.Item;
            if (Instance != null)
            {
                if (__state)
                {
                    Instance.Picked++;
                }

                Instance.Record(new Pick
                {
                    Kind = __state ? "collected" : "refused",
                    Item = Inventories.ItemName(item),
                    Type = item?.ItemType?.name,
                    Quality = item?.GetAspect<QualityAspect.Instance>()?.Quality,
                    Inventory = __instance.Storage()?.ValidInventories?.FirstOrDefault(),
                    Source = s_Source,
                    Where = s_SourceAt,
                });
            }

            s_Source = null;
            s_SourceAt = null;
        }
    }

    [HarmonyPatch(typeof(BackpackCapacityPrompt), nameof(BackpackCapacityPrompt.BackpackFull))]
    private static class BackpackFullPrompt
    {
        private static void Postfix()
        {
            if (Instance == null)
            {
                return;
            }

            Instance.BackpackFullCount++;
            InputManager.IInteractable touched = InputManager.Instance?.Interaction?.TouchedInteractable;
            Instance.Record(new Pick
            {
                Kind = "backpackFull",
                Source = touched?.GameObject != null ? touched.GameObject.name : null,
                Where = touched?.GameObject != null ? touched.GameObject.transform.position : null,
                Note = "the game showed its 'backpack full' prompt: Use found no room for the item",
            });
        }
    }
}

/// <summary>
/// POST /gather: find → walk → Use → confirm, repeated until {count} items were picked or nothing usable is left in
/// range. Each pick is the approach job (<see cref="Approach"/>) on the nearest usable forageable that matches {item}.
/// </summary>
internal sealed class GatherJob : MonoBehaviour
{
    private enum Phase
    {
        Idle,
        Choosing,
        Approaching,
        Confirming,
        Done,
        Failed,
    }

    public static GatherJob Instance { get; private set; }

    private Phase m_Phase = Phase.Idle;
    private string m_Item;
    private int m_Count;
    private float m_Radius;
    private bool m_Run;
    private int m_MaxFailures;
    private bool m_StashTool;
    private float m_StartTime;
    private float m_Deadline;
    private string m_Message = "";
    private string m_Error;
    private string m_Outcome;
    private readonly List<string> m_Steps = new();
    private readonly List<object> m_Picks = new();
    private readonly List<object> m_Skipped = new();
    private readonly HashSet<Transform> m_Skip = new();
    private int m_Gathered;
    private int m_Failures;
    private int m_Attempts;
    private int m_ForageVersion;
    private Forageables.Entry m_Current;
    private object m_LastApproach;
    private float m_ConfirmDeadline;

    /// <summary>How long a pick another game has to agree to (multiplayer) is waited for.</summary>
    private const float ConfirmSeconds = 12f;

    private void Awake() => Instance = this;

    public bool Running => m_Phase is Phase.Choosing or Phase.Approaching or Phase.Confirming;

    public object Start(HttpRequest request)
    {
        if (Running)
        {
            throw new ApiException(409, "a gather job is already running: POST /gather/stop first");
        }

        if (!PlayerManager.TryGetActivePlayer(out Player player) || player == null)
        {
            throw new ApiException(409, "no active player: load a world first");
        }

        if (Approach.Instance.Running)
        {
            throw new ApiException(409, "the approach job is running: POST /player/approach/stop first");
        }

        m_Item = request.Str("item");
        m_Count = Mathf.Max(1, request.Int("count", 1));
        m_Radius = request.Float("radius", 40f);
        m_Run = request.Bool("run", true);
        m_MaxFailures = Mathf.Max(1, request.Int("maxFailures", 3));
        m_StashTool = request.Bool("stashTool", true);
        m_StartTime = Time.realtimeSinceStartup;
        m_Deadline = m_StartTime + Mathf.Max(5f, request.Float("timeout", 60f + 45f * m_Count));
        m_Steps.Clear();
        m_Picks.Clear();
        m_Skipped.Clear();
        m_Skip.Clear();
        m_Gathered = 0;
        m_Failures = 0;
        m_Attempts = 0;
        m_Error = null;
        m_Outcome = null;
        m_Current = null;
        m_LastApproach = null;
        m_Phase = Phase.Choosing;
        Step($"gathering {m_Count} × {(m_Item ?? "anything")} within {m_Radius:0} m");
        return Describe();
    }

    public object Stop()
    {
        if (Running)
        {
            if (Approach.Instance.Running)
            {
                Approach.Instance.Stop();
            }

            Fail("stopped by request");
        }

        return Describe();
    }

    private void Step(string text)
    {
        m_Steps.Add($"{Time.realtimeSinceStartup - m_StartTime:0.0}s {text}");
        m_Message = text;
    }

    private void Fail(string error)
    {
        m_Error = error;
        m_Phase = Phase.Failed;
        Step("failed: " + error);
    }

    private void Finish(string outcome)
    {
        m_Outcome = outcome;
        m_Phase = Phase.Done;
        Step(outcome);
    }

    private void Update()
    {
        if (!Running)
        {
            return;
        }

        try
        {
            Tick();
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogError(e);
            if (Approach.Instance.Running)
            {
                Approach.Instance.Stop();
            }

            Fail(e.GetType().Name + ": " + e.Message);
        }
    }

    private void Tick()
    {
        if (!PlayerManager.TryGetActivePlayer(out Player player) || player == null)
        {
            Fail("the player went away (world unloaded?)");
            return;
        }

        // A cutscene holding the player does not count against the timeout (the approach job waits it out)
        if (Cutscenes.HoldsPlayer())
        {
            m_Deadline += Time.unscaledDeltaTime;
        }

        if (Time.realtimeSinceStartup >= m_Deadline)
        {
            if (Approach.Instance.Running)
            {
                Approach.Instance.Stop();
            }

            Fail($"timed out after {Time.realtimeSinceStartup - m_StartTime:0} s with {m_Gathered} of {m_Count} gathered");
            return;
        }

        switch (m_Phase)
        {
            case Phase.Choosing:
                Choose(player);
                return;
            case Phase.Approaching:
                if (!Approach.Instance.Running)
                {
                    Evaluate();
                }

                return;
            case Phase.Confirming:
                Confirm();
                return;
        }
    }

    private void Choose(Player player)
    {
        if (m_Gathered >= m_Count)
        {
            Finish($"gathered {m_Gathered} of {m_Count}");
            return;
        }

        List<Forageables.Entry> all = Forageables.Scan(player.transform.position, m_Radius, out List<ItemSpawner> _)
            .Where(e => Forageables.Matches(e, m_Item) && !m_Skip.Contains(e.Root))
            .ToList();

        // A tool in hand that blocks picking by hand: put it away, as the player would
        if (m_StashTool && all.Any(e => e.Harvestable && e.CanStore && !e.ToolOk && e.ToolOkHandsFree) &&
            Singleton<PlayerHandManager>.TryGetInstance(out PlayerHandManager hands) && hands.CurrentToolItem != null && !hands.Stashed)
        {
            Step($"putting away the {Inventories.ItemName(hands.CurrentToolItem)}: it blocks picking by hand");
            hands.UnEquipTool();
            return;
        }

        Forageables.Entry next = all.FirstOrDefault(e => e.Usable);
        if (next == null)
        {
            Forageables.Entry blocked = all.FirstOrDefault(e => e.Harvestable && e.ToolOk && !e.CanStore);
            string what = m_Item != null ? $"'{m_Item}'" : "forageable";
            string reasons = string.Join("; ", all.GroupBy(e => (Forageables.Name(e), Forageables.WhyNot(e)))
                .Take(6).Select(g => $"{g.Count()} × {g.Key.Item1}: {g.Key.Item2}"));
            string summary = all.Count == 0
                ? $"no {what} within {m_Radius:0} m" + (m_Skip.Count > 0 ? $" apart from {m_Skip.Count} skipped" : "")
                : $"nothing usable: {reasons}";
            if (blocked == null && !all.Any(e => e.Usable))
            {
                // Say how far the nearest usable one is, so the caller can widen the radius or walk
                Forageables.Entry further = Forageables.Scan(player.transform.position, 500f, out List<ItemSpawner> _)
                    .FirstOrDefault(e => e.Usable && Forageables.Matches(e, m_Item) && !m_Skip.Contains(e.Root));
                if (further != null)
                {
                    summary += $"; the nearest usable {Forageables.Name(further)} is {further.Distance:0} m away at {Autopilot.Fmt(further.Position)} (raise radius)";
                }
            }
            if (blocked != null)
            {
                Fail($"the backpack is full ({Forageables.WhyNot(blocked)}); gathered {m_Gathered} of {m_Count}");
            }
            else if (m_Gathered > 0)
            {
                Finish($"gathered {m_Gathered} of {m_Count}; nothing more in range: {summary}");
            }
            else
            {
                Fail(summary);
            }

            return;
        }

        m_Current = next;
        m_Attempts++;
        m_ForageVersion = ForageWatch.Instance.Version;
        Target target = new() { Kind = "object", Name = Forageables.Name(next), Transform = next.Root, Source = "gather" };
        float left = Mathf.Max(5f, m_Deadline - Time.realtimeSinceStartup);
        Step($"#{m_Attempts}: {Forageables.Name(next)} at {Autopilot.Fmt(next.Position)}, {next.Distance:0.#} m away");
        Approach.Instance.Begin(target, interact: true, tolerance: 0.7f, run: m_Run, stuckSeconds: 8f, timeout: Mathf.Min(left, 120f));
        m_Phase = Phase.Approaching;
    }

    private void Evaluate()
    {
        m_LastApproach = Approach.Instance.Summary();
        List<ForageWatch.Pick> picks = ForageWatch.Instance.Since(m_ForageVersion);
        List<ForageWatch.Pick> added = picks.Where(p => p.Kind is "picked" or "collected").ToList();
        foreach (ForageWatch.Pick pick in added)
        {
            m_Picks.Add(pick.Describe());
        }

        m_Gathered += added.Count;
        if (added.Count > 0)
        {
            m_Failures = 0;
            Step($"picked {string.Join(", ", added.Select(p => p.Item + (p.Quality != null ? $" ({p.Quality}*)" : "")))} → {added[0].Inventory}; {m_Gathered} of {m_Count}");
            m_Phase = Phase.Choosing;
            return;
        }

        if (picks.Any(p => p.Kind is "backpackFull" or "refused"))
        {
            Fail($"the backpack is full: Use on {Forageables.Name(m_Current)} showed the game's 'backpack full' prompt; gathered {m_Gathered} of {m_Count}");
            return;
        }

        if (picks.Any(p => p.Kind == "pending"))
        {
            // Multiplayer: the pick waits for the game that decides the area
            m_ConfirmDeadline = Time.realtimeSinceStartup + ConfirmSeconds;
            m_Phase = Phase.Confirming;
            Step($"Use on {Forageables.Name(m_Current)} added nothing yet: waiting for the pick to be confirmed (in multiplayer the game that decides the area answers)");
            return;
        }

        // Nothing added: skip this one and say why
        Forageables.Entry now = m_Current.Root != null ? Forageables.For(m_Current.Root) : null;
        string why = now != null ? Forageables.WhyNot(now) : "it is gone";
        string approach = Approach.Instance.Message;
        m_Skip.Add(m_Current.Root);
        m_Skipped.Add(new { name = Forageables.Name(m_Current), position = Json.V(m_Current.Position), approach, why });
        m_Failures++;
        Step($"nothing picked from {Forageables.Name(m_Current)}: {approach}" + (why != null ? $" ({why})" : "") + "; skipping it");
        if (m_Failures >= m_MaxFailures)
        {
            Fail($"{m_Failures} attempts in a row picked nothing; last: {approach}" + (why != null ? $" ({why})" : ""));
            return;
        }

        m_Phase = Phase.Choosing;
    }

    /// <summary>A pick that another game has to agree to: picked, taken by someone else, or no answer.</summary>
    private void Confirm()
    {
        List<ForageWatch.Pick> picks = ForageWatch.Instance.Since(m_ForageVersion);
        if (picks.Any(p => p.Kind is "picked" or "collected"))
        {
            Evaluate();
            return;
        }

        if (picks.Any(p => p.Kind == "backpackFull"))
        {
            Fail($"the backpack is full: the game showed its 'backpack full' prompt for {Forageables.Name(m_Current)}; gathered {m_Gathered} of {m_Count}");
            return;
        }

        Forageables.Entry now = m_Current.Root != null ? Forageables.For(m_Current.Root) : null;
        bool gone = now == null || !now.Harvestable;
        bool late = Time.realtimeSinceStartup >= m_ConfirmDeadline;
        if (!gone && !late)
        {
            return;
        }

        string why = gone ? "someone else picked it first: the pick was refused and the plant is gone" : $"no confirmation within {ConfirmSeconds:0} s";
        m_Skip.Add(m_Current.Root);
        m_Skipped.Add(new { name = Forageables.Name(m_Current), position = Json.V(m_Current.Position), approach = Approach.Instance.Message, why });
        Step($"nothing picked from {Forageables.Name(m_Current)}: {why}; skipping it");
        if (late)
        {
            m_Failures++;
            if (m_Failures >= m_MaxFailures)
            {
                Fail($"{m_Failures} attempts in a row picked nothing; last: {why}");
                return;
            }
        }

        m_Phase = Phase.Choosing;
    }

    public object Describe()
    {
        Vector3? from = PlayerManager.TryGetActivePlayer(out Player player) ? player.transform.position : (Vector3?)null;
        return new
        {
            running = Running,
            phase = m_Phase switch { Phase.Idle => "idle", Phase.Done => "done", Phase.Failed => "failed", _ => m_Phase.ToString().ToLowerInvariant() },
            message = m_Message,
            error = m_Error,
            outcome = m_Outcome,
            item = m_Item,
            count = m_Count,
            gathered = m_Gathered,
            attempts = m_Attempts,
            elapsed = m_Phase == Phase.Idle ? 0f : Json.R(Time.realtimeSinceStartup - m_StartTime),
            picks = m_Picks.ToList(),
            skipped = m_Skipped.ToList(),
            current = Running && m_Current != null ? new { name = Forageables.Name(m_Current), position = Json.V(m_Current.Position), distance = from.HasValue ? Json.R(Autopilot.Flat(from.Value, m_Current.Position)) : (float?)null } : null,
            approach = Running ? Approach.Instance.Summary() : m_LastApproach,
            backpack = Forageables.Backpack(),
            steps = m_Steps.ToList(),
        };
    }
}
