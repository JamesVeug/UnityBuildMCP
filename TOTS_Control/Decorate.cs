using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TotS;
using TotS.Decoration;
using TotS.Input;
using TotS.Inventory;
using TotS.Items;
using TotS.Quests;
using TotS.UI;
using Object = UnityEngine.Object;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// Decorate mode (furniture, and planting seeds, which is the same mode with a seed as the moving placeable):
/// where the game aims, an override for that aim, and what the game says about each placement.
///
/// The game places what is being moved at the hit of one raycast per frame, <c>DecorateInput.Touching.FireDumbRaycast</c>:
/// along the camera's forward direction on a gamepad, through the cursor with a mouse. <see cref="DecorateAim"/> replaces
/// that ray while an aim point is set, and runs the hits through the game's own filter
/// (<c>FilterRaycastHitsTrueFirst</c>: boundary, colliders that do not count, the held placeable), so everything after it
/// (validity, the invalid-placement prompt, the place on <c>Decorate/Pick</c>) is the game's.
/// </summary>
internal static class DecorateAim
{
    /// <summary>The point to aim at, or null for the game's own aim.</summary>
    internal static Vector3? Target;

    /// <summary>"above": a ray straight down onto the point from <see cref="Height"/> above it. "camera": from the camera towards it.</summary>
    internal static string From = "above";

    internal static float Height = 1.5f;
    internal static float SetAt;

    // The last ray the override fired, and what it gave
    internal static Ray LastRay;
    internal static int LastFrame = -1;
    internal static int LastHitCount;
    internal static bool LastHasBestHit;
    internal static RaycastHit LastBestHit;
    internal static int Frames;

    internal static bool Active => Target.HasValue;

    /// <summary>With From = "origin": where the ray starts.</summary>
    internal static Vector3? Origin;

    internal static void Set(Vector3 point, string from, float height, Vector3? origin = null)
    {
        Target = point;
        From = (from ?? "above").ToLowerInvariant() switch
        {
            "camera" => "camera",
            "player" => "player",
            "origin" when origin.HasValue => "origin",
            _ => "above",
        };
        Origin = origin;
        Height = Mathf.Clamp(height, 0.3f, 10f);
        SetAt = Time.realtimeSinceStartup;
        Frames = 0;
        LastFrame = -1;
    }

    internal static void Clear()
    {
        Target = null;
        Frames = 0;
    }

    internal static Ray BuildRay(out float range)
    {
        Vector3 target = Target ?? Vector3.zero;
        Vector3? start = From switch
        {
            "camera" when CameraManager.Instance != null && CameraManager.Instance.MainCamera != null => CameraManager.Instance.MainCamera.transform.position,
            "player" when PlayerManager.TryGetActivePlayer(out Player player) && player != null => player.transform.position + Vector3.up * 1.2f,
            "origin" => Origin,
            _ => null,
        };
        if (start.HasValue)
        {
            Vector3 origin = start.Value;
            Vector3 to = target - origin;
            range = to.magnitude + 1.5f;
            return new Ray(origin, to.sqrMagnitude > 0.0001f ? to.normalized : Vector3.down);
        }

        range = Height + 1.5f;
        return new Ray(target + Vector3.up * Height, Vector3.down);
    }

    internal static object Describe() => new
    {
        active = Active,
        target = Target.HasValue ? Json.V(Target.Value) : null,
        from = Active ? From : null,
        origin = Active && From == "origin" && Origin.HasValue ? Json.V(Origin.Value) : null,
        height = Active && From == "above" ? Json.R(Height) : (float?)null,
        framesUsed = Active ? Frames : (int?)null,
        lastRay = LastFrame >= 0 ? new { origin = Json.V(LastRay.origin), direction = Json.V(LastRay.direction), framesAgo = Time.frameCount - LastFrame } : null,
        lastHits = LastFrame >= 0 ? LastHitCount : (int?)null,
        lastBestHit = LastFrame >= 0 && LastHasBestHit ? Decorate.DescribeHit(LastBestHit) : null,
    };
}

/// <summary>The aim override: replaces the decorate raycast while <see cref="DecorateAim.Target"/> is set.</summary>
[HarmonyPatch(typeof(DecorateInput.Touching), "FireDumbRaycast")]
internal static class DecorateTouching_FireDumbRaycast_Patch
{
    private static bool Prefix(DecorateInput.Touching __instance, DecorateInput.PreRaycastArgs preArgs, ref DecorateInput.RaycastResult __result)
    {
        if (!DecorateAim.Active || DecorationManager.Instance == null)
        {
            return true;
        }

        try
        {
            Ray ray = DecorateAim.BuildRay(out float range);
            __instance.PreviousNaturalRay = ray;
            RaycastHit[] hits = DecorationUtils.BiDirectionalRaycastAll(ray, range, DecorationManager.Instance.PlaceableLayerMask);
            __instance.Hits = hits;
            __result = __instance.FilterRaycastHitsTrueFirst(hits, preArgs);
            DecorateAim.LastRay = ray;
            DecorateAim.LastFrame = Time.frameCount;
            DecorateAim.LastHitCount = hits.Length;
            DecorateAim.LastHasBestHit = __result.HasBestHit;
            DecorateAim.LastBestHit = __result.BestHit;
            DecorateAim.Frames++;
            return false;
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogError("aim override failed, falling back to the game's aim: " + e);
            DecorateAim.Clear();
            return true;
        }
    }
}

/// <summary>Each frame's placement check of the placeable being moved: valid or not, and the game's reason.</summary>
[HarmonyPatch(typeof(Placeable), "CheckMoveValidity")]
internal static class Placeable_CheckMoveValidity_Patch
{
    private static void Postfix(Placeable __instance, Placeable.MovingArgs args, Placeable.MoveValidity __result)
    {
        try
        {
            PlacementWatch.Record(__instance, args, __result);
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogWarning("placement watch: " + e.Message);
        }
    }
}

[HarmonyPatch(typeof(DecorateInput), nameof(DecorateInput.DoOnInvalidPlacementAttempt))]
internal static class DecorateInput_DoOnInvalidPlacementAttempt_Patch
{
    private static void Postfix(Placeable placeable) => PlacementWatch.Event("invalidAttempt", placeable);
}

/// <summary>
/// A valid placement, with where the item came from (Unstashed: out of storage; Default: a placed item moved). Moving.Exit
/// also calls this after a stash from Moving, with the item already stashed: only items still in the placeable context count.
/// </summary>
[HarmonyPatch(typeof(DecorateInput), nameof(DecorateInput.DoOnValidPlacementWithOrigin))]
internal static class DecorateInput_DoOnValidPlacementWithOrigin_Patch
{
    private static void Postfix(Placeable placeable, Placeable.MovingStartReason movingStartReason)
    {
        bool placed = placeable != null && placeable.Item != null && Clock.Safe(() => placeable.Item.CurrentContext.Equals(PlaceableAspect.ContextId));
        if (placed)
        {
            PlacementWatch.Event("placed", placeable, movingStartReason == Placeable.MovingStartReason.Unstashed ? "storage" : "moved");
        }
    }
}

/// <summary>A placed item put away into an inventory (a stash).</summary>
[HarmonyPatch(typeof(InventoryManager), nameof(InventoryManager.DoStashedPlaceable))]
internal static class InventoryManager_DoStashedPlaceable_Patch
{
    private static void Postfix(Item item, Placeable instance) => PlacementWatch.Event("stashed", instance, item: item);
}

/// <summary>A move that ends without a placement (Decorate/Cancel, an invalid spot at exit, leaving decorate mode, the inventory opening).</summary>
[HarmonyPatch(typeof(DecorateInput.Moving), nameof(DecorateInput.Moving.Exit))]
internal static class DecorateInputMoving_Exit_Patch
{
    private static void Prefix(DecorateInput.Moving __instance, DecorateInput.StateExitReason reason)
    {
        try
        {
            if (reason == DecorateInput.StateExitReason.Failure && __instance.MovingPlaceable != null)
            {
                PlacementWatch.Event("moveCanceled", __instance.MovingPlaceable,
                    __instance.MoveStartReason == Placeable.MovingStartReason.Unstashed ? "storage" : "moved");
            }
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogWarning("placement watch (move end): " + e.Message);
        }
    }
}

/// <summary>What the game said about placements: the last check of the moving placeable, and placed / refused / stashed / canceled events.</summary>
internal static class PlacementWatch
{
    internal sealed class Check
    {
        public string Item;
        public bool Valid;
        public string MessageKey;
        public string Message;
        public Vector3 Position;
        public string Collider;
        public string ColliderType;
        public int Frame;
        public Placeable Placeable;
    }

    /// <summary>One event, as the game reported it (lower-case fields: this is what the routes return).</summary>
    internal sealed class PlaceEvent
    {
        public int n;
        public string kind;
        public string item;
        public string from;
        public object position;
        public float? rotationY;
        public string reason;
        public string message;
        public float time;
    }

    internal static Check Last;
    internal static int Version;
    private static readonly List<PlaceEvent> s_Events = new();

    internal static void Record(Placeable placeable, Placeable.MovingArgs args, Placeable.MoveValidity result)
    {
        Last = new Check
        {
            Item = Decorate.ItemName(placeable),
            Valid = result == Placeable.MoveValidity.Valid,
            MessageKey = string.IsNullOrEmpty(args.InvalidityMessageKey) ? null : args.InvalidityMessageKey,
            Position = args.Position,
            Collider = args.Collider != null ? Json.Path(args.Collider.transform) : null,
            ColliderType = args.GameCollider != null ? args.GameCollider.GetType().Name : null,
            Frame = Time.frameCount,
            Placeable = placeable,
        };
        if (Last.MessageKey != null)
        {
            Last.Message = Decorate.Text(Last.MessageKey);
        }
    }

    internal static void Event(string kind, Placeable placeable, string from = null, Item item = null)
    {
        Version++;
        Check last = Last;
        bool refused = kind == "invalidAttempt" && last != null && !last.Valid;
        s_Events.Add(new PlaceEvent
        {
            n = Version,
            kind = kind,
            item = item != null ? Inventories.ItemName(item) : Decorate.ItemName(placeable),
            from = from,
            position = placeable != null ? Json.V(placeable.transform.position) : null,
            rotationY = placeable != null ? Json.R(placeable.transform.eulerAngles.y) : null,
            reason = refused ? last.MessageKey : null,
            message = refused ? last.Message : null,
            time = Json.R(Time.realtimeSinceStartup),
        });
        if (s_Events.Count > 40)
        {
            s_Events.RemoveAt(0);
        }
    }

    internal static List<PlaceEvent> Events => s_Events.ToList();

    /// <summary>The events after <paramref name="version"/>.</summary>
    internal static List<PlaceEvent> Since(int version) => s_Events.Where(e => e.n > version).ToList();

    /// <summary>The game's latest verdict on <paramref name="placeable"/>, if it was checked within the last few frames.</summary>
    internal static Check For(Placeable placeable, int frames = 10) =>
        Last != null && Last.Placeable == placeable && Time.frameCount - Last.Frame <= frames ? Last : null;

    internal static object DescribeLast() => Last == null ? null : new
    {
        item = Last.Item,
        valid = Last.Valid,
        reason = Last.MessageKey,
        message = Last.Message,
        position = Json.V(Last.Position),
        collider = Last.Collider,
        colliderType = Last.ColliderType,
        framesAgo = Time.frameCount - Last.Frame,
    };
}

/// <summary>GET /decorate, POST /decorate/aim, /decorate/pick, /decorate/leave.</summary>
internal static class Decorate
{
    internal static string ItemName(Placeable placeable)
    {
        Item item = placeable != null ? placeable.Item : null;
        return item == null ? null : Inventories.ItemName(item.ItemType) ?? item.ItemType?.name;
    }

    /// <summary>The game's text for a prompt key, or null when it has none.</summary>
    internal static string Text(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        string text = Clock.Safe(() => Quests.Localize(key));
        return string.IsNullOrEmpty(text) || text == key ? null : text;
    }

    internal static object DescribeHit(RaycastHit hit)
    {
        GameCollider gc = hit.collider != null ? hit.collider.GetComponent<GameCollider>() : null;
        Placeable placeable = gc != null ? Clock.Safe(() => gc.Placeable) : null;
        return new
        {
            point = Json.V(hit.point),
            normal = Json.V(hit.normal),
            collider = hit.collider != null ? Json.Path(hit.collider.transform) : null,
            colliderType = gc != null ? gc.GetType().Name : null,
            placeable = ItemName(placeable),
        };
    }

    internal static HomeDecorDecorateGameState GameState() =>
        Singleton<TotsGameStates>.TryGetInstance(out TotsGameStates states) ? states.DecorateGameState : null;

    /// <summary>The decorate state that is awake: home decor (furniture, planting) or a shared meal's table setting; null when neither is.</summary>
    internal static DecorateGameState ActiveState()
    {
        DecorateGameState input = Clock.Safe(() => Input()?.DecorateGameState);
        if (input != null && input.IsAwake)
        {
            return input;
        }

        HomeDecorDecorateGameState home = GameState();
        return home != null && home.IsAwake ? home : null;
    }

    internal static bool Awake() => ActiveState() != null;

    /// <summary>Planting, HouseDecoration or SharedMeal.</summary>
    internal static string ModeName()
    {
        DecorateGameState state = ActiveState();
        return state switch
        {
            null => null,
            TotS.SharedMeals.SharedMealDecorateGameState => "SharedMeal",
            HomeDecorDecorateGameState home when home.InSharedMealDecoration => "SharedMeal",
            HomeDecorDecorateGameState home => home.m_DecorMode.ToString(),
            _ => state.GetType().Name,
        };
    }

    internal static DecorateInput Input() => InputManager.Instance != null ? InputManager.Instance.Decoration : null;

    internal static DecorateInput.Moving Moving() => Awake() ? Input()?.CurrentSubState as DecorateInput.Moving : null;

    internal static string SubStateName() => Awake() ? Input()?.CurrentSubState?.GetType().Name : null;

    /// <summary>Whether the Edit page is the active state (not the inventory pages over it).</summary>
    internal static bool EditActive()
    {
        DecorateGameState state = ActiveState();
        return state != null && Clock.Safe(() => state.States.TryGetValue(DecorateGameState.DecorateState.Edit, out DecorateGameState.DecorateSubState edit) && edit.IsActive);
    }

    internal static DecorateInput.Touching Touching() => Clock.Safe(() => Input()?.m_Touching);

    internal static Placeable Touched() => Awake() ? Clock.Safe(() => Touching()?.TouchedPlaceable) : null;

    /// <summary>The placeable's yaw (degrees around world up).</summary>
    internal static float Yaw(Placeable placeable) => placeable.transform.eulerAngles.y;

    /// <summary>The snap step for rotation in degrees, or 0 for free rotation (DecorationManager.SnappingEnabled).</summary>
    internal static int SnapDegrees() =>
        DecorationManager.Instance != null && Clock.Safe(() => DecorationManager.Instance.SnappingEnabled) ? Clock.Safe(() => DecorationManager.Instance.RotationDegreeClamp()) : 0;

    // ---- the storage screen ----

    internal static DecorationInventoryPageController PageController() =>
        Object.FindObjectsOfType<DecorationInventoryPageController>().FirstOrDefault(c => c.isActiveAndEnabled);

    internal static bool StoragePageOpen(DecorationInventoryPageController c) => c != null && Clock.Safe(() => c.m_StoragePage != null && c.m_StoragePage.IsOpen);

    internal static bool InventoryPageOpen(DecorationInventoryPageController c) => c != null && Clock.Safe(() => c.m_InventoryPage != null && c.m_InventoryPage.IsOpen);

    /// <summary>The storage category an item belongs in, by the category configs' traits (Furniture, Decorations, Food, Gardening).</summary>
    internal static DecorationStorageButtonID CategoryOf(ItemType type)
    {
        if (type == null)
        {
            return DecorationStorageButtonID.None;
        }

        if (type.HasAspect<MealAspect>())
        {
            return DecorationStorageButtonID.Food;
        }

        if (type.HasAspect<SeedAspect>())
        {
            return DecorationStorageButtonID.Gardening;
        }

        PlaceableAspect aspect = type.GetAspect<PlaceableAspect>();
        if (aspect == null)
        {
            return DecorationStorageButtonID.None;
        }

        DecorationInventoryPageController c = PageController() ??
                                              Resources.FindObjectsOfTypeAll<DecorationInventoryPageController>().FirstOrDefault();
        if (c != null)
        {
            foreach (DecorationStorageCategoryConfig config in new[] { c.m_Furniture, c.m_Decorations, c.m_Gardening, c.m_Food })
            {
                if (config != null && config.m_CategoryTrait != null && aspect.HasTrait(config.m_CategoryTrait))
                {
                    return config.m_ButtonID;
                }
            }
        }

        DecorationManager m = DecorationManager.Instance;
        if (m != null && (aspect.HasTrait(m.DecorationTrait) || aspect.HasTrait(m.WallDecorationTrait)))
        {
            return DecorationStorageButtonID.Decorations;
        }

        return DecorationStorageButtonID.Furniture;
    }

    internal static string TraitName(Trait t) => t == null ? null : Text(t.DisplayNameKey) ?? t.EditorName;

    /// <summary>What kind of placeable this is, as the game's Placeable.AssignType ranks the traits.</summary>
    internal static string PlacementType(ItemType type)
    {
        PlaceableAspect aspect = type != null ? type.GetAspect<PlaceableAspect>() : null;
        DecorationManager m = DecorationManager.Instance;
        if (aspect == null || m == null)
        {
            return type != null && type.HasAspect<SeedAspect>() ? "seed" : null;
        }

        return Clock.Safe(() =>
            aspect.HasTrait(m.WallDecorationTrait) ? "wall" :
            m.GardenBedTrait != null && aspect.HasTrait(m.GardenBedTrait) ? "gardenBed" :
            aspect.HasTrait(m.MealDecorationTrait) ? "meal" :
            m.RugTrait != null && aspect.HasTrait(m.RugTrait) ? "rug" :
            m.FurnitureTrait != null && aspect.HasTrait(m.FurnitureTrait) ? "furniture" :
            aspect.HasTrait(m.DecorationTrait) ? "decoration" : "other");
    }

    /// <summary>The inventories decorate mode takes items from: Storage and Pantry (furniture, decorations), Backpack and Pantry (meals), the Seed Bag.</summary>
    internal static List<TotS.Inventory.Inventory> SourceInventories()
    {
        InventoryManager m = Singleton<InventoryManager>.Instance;
        List<TotS.Inventory.Inventory> list = new() { m.Storage, m.Pantry, m.Backpack, m.SeedBag };
        return list.Where(i => i != null).ToList();
    }

    /// <summary>Placeable items in storage (and meals in the backpack and pantry), grouped by type.</summary>
    internal static List<object> Stored(bool meals)
    {
        InventoryManager m = Singleton<InventoryManager>.Instance;
        List<object> list = new();
        foreach ((string inventory, TotS.Inventory.Inventory inv) in new[] { ("Storage", m.Storage), ("Pantry", m.Pantry), ("Backpack", m.Backpack) })
        {
            if (inv == null)
            {
                continue;
            }

            foreach (IGrouping<ItemType, Item> g in inv.Items.Where(i => i?.ItemType != null).GroupBy(i => i.ItemType))
            {
                bool meal = g.Key.HasAspect<MealAspect>();
                if ((!meal && !g.Key.HasAspect<PlaceableAspect>()) || (meal && !meals) || (!meal && inventory == "Backpack"))
                {
                    continue;
                }

                list.Add(new
                {
                    name = Inventories.ItemName(g.Key) ?? g.Key.name,
                    id = g.Key.name,
                    count = g.Count(),
                    inventory,
                    category = CategoryOf(g.Key).ToString(),
                    type = PlacementType(g.Key),
                    quality = meal ? g.Select(Grids.Quality).Where(q => q.HasValue).Select(q => q.Value).DefaultIfEmpty().Max() : (int?)null,
                });
            }
        }

        return list;
    }

    /// <summary>Placed items (in the placeable context) that are active in the world, nearest to <paramref name="from"/> first.</summary>
    internal static List<Placeable> Placed(Vector3 from, float radius)
    {
        Placeable moving = Moving()?.MovingPlaceable;
        return Object.FindObjectsOfType<Placeable>()
            .Where(p => p != null && p != moving && p.Item != null && Clock.Safe(() => p.Item.CurrentContext.Equals(PlaceableAspect.ContextId)))
            .Where(p => Vector3.Distance(from, p.transform.position) <= radius)
            .OrderBy(p => Vector3.Distance(from, p.transform.position))
            .ToList();
    }

    internal static bool BlockedByQuests(Placeable p) =>
        Clock.Safe(() => p.GetComponent<PlaceableBlockDecorationTillQuestsComplete>() is { } block && block.m_Quests != null &&
                         block.m_Quests.Any(q => q != null && q.State != TotS.Quests.QuestState.Complete));

    internal static object DescribePlaced(Placeable p, Vector3 from) => new
    {
        name = ItemName(p),
        id = p.Item?.ItemType?.name,
        position = Json.V(p.transform.position),
        rotationY = Json.R(Yaw(p)),
        distance = Json.R(Vector3.Distance(from, p.transform.position)),
        type = PlacementType(p.Item?.ItemType),
        locked = p.Locked ? true : (bool?)null,
        questBlocked = BlockedByQuests(p) ? true : (bool?)null,
        on = p.transform.parent != null ? ItemName(p.transform.parent.GetComponentInParent<Placeable>()) : null,
        path = Json.Path(p.transform),
    };

    /// <summary>Quest steps that count placements from storage (QuestBehaviourPlaceDecoration) in the loaded world.</summary>
    internal static List<object> QuestSteps()
    {
        List<object> list = new();
        QuestCostsManager costs = Singleton<QuestCostsManager>.TryGetInstance(out QuestCostsManager c) ? c : null;
        foreach (QuestBehaviourPlaceDecoration step in Resources.FindObjectsOfTypeAll<QuestBehaviourPlaceDecoration>().Where(b => b != null && b.gameObject.scene.IsValid()))
        {
            string id = step.m_QuestBehaviourPlaceDecoID;
            list.Add(new
            {
                path = Json.Path(step.transform),
                state = Clock.Safe(() => step.Quest != null ? step.Quest.State.ToString() : null),
                costId = id,
                placed = Clock.Safe(() => step.m_PlacedCounter != null ? step.m_PlacedCounter.GetCount() : (int?)null),
                needed = costs != null ? Clock.Safe(() => (int?)costs.GetQuestCostItemCount(id)) : null,
                item = costs != null ? Clock.Safe(() => Inventories.ItemName(costs.GetQuestCostItemBySeason(id, Singleton<TotS.DateTime.DateTimeManager>.Instance.CurrentSeason))) : null,
                trait = costs != null ? Clock.Safe(() => TraitName(costs.GetQuestCostItemTrait(id))) : null,
            });
        }

        return list;
    }

    /// <summary>The quest-cost entries of some kinds (the story's requirements: Place_Deco, Shared_Meal, Send_Invite...), from the game's QuestCostsDatabase.</summary>
    internal static List<object> QuestCosts(params TotS.Data.QuestCostsDatabase.QuestCostBehaviourType[] types)
    {
        QuestCostsManager costs = Singleton<QuestCostsManager>.TryGetInstance(out QuestCostsManager c) ? c : null;
        if (costs == null || costs.m_Database == null)
        {
            return null;
        }

        return costs.m_Database.Entries.Where(e => e != null && types.Contains(e.BehaviorType)).Select(e => (object)new
        {
            id = e.QuestBehaviourID,
            kind = e.BehaviorType.ToString(),
            location = string.IsNullOrEmpty(e.LocationID) ? null : e.LocationID,
            count = e.ItemCount,
            items = new[] { e.ItemForSpring, e.ItemForSummer, e.ItemForAutumn, e.ItemForWinter }.Where(t => t != null).Select(t => Inventories.ItemName(t) ?? t.name).Distinct().ToList(),
            trait = TraitName(e.ItemTrait),
            guests = new[] { e.NPCKey1, e.NPCKey2, e.NPCKey3, e.NPCKey4 }.Where(k => !string.IsNullOrEmpty(k)).Select(SharedMeals.NpcName).ToList(),
            attendees = e.MealAttendeesRequiredCount > 0 ? e.MealAttendeesRequiredCount : (int?)null,
            satisfactionMin = e.BehaviorType == TotS.Data.QuestCostsDatabase.QuestCostBehaviourType.Shared_Meal ? e.MealSatisfactionMin.ToString() : null,
            qualityMin = e.ItemQualityMin > 0 ? e.ItemQualityMin : (int?)null,
            mealTrait = TraitName(e.ConditionalMealTrait),
        }).ToList();
    }

    /// <summary>The storage screen: which page is open, the categories, the tabs and the cells shown.</summary>
    internal static object DescribePages()
    {
        DecorationInventoryPageController c = PageController();
        if (c == null)
        {
            return null;
        }

        bool storage = StoragePageOpen(c);
        bool inventory = InventoryPageOpen(c);
        return new
        {
            storagePage = storage,
            inventoryPage = inventory,
            categories = storage ? Clock.Safe(() => c.m_StoragePage.m_StorageCategoryButtons.Where(b => b != null && b.isActiveAndEnabled)
                .Select(b => (object)new { id = b.ButtonID.ToString(), enabled = b.m_Button != null && b.m_Button.interactable, highlighted = b.Highlighted }).ToList()) : null,
            category = inventory ? Clock.Safe(() => c.SessionState.PreviousStorageID.ToString()) : null,
            tabs = inventory ? Clock.Safe(() => c.m_InventoryPage.m_Filter.m_CategoryFilterButtons.Where(b => b != null && b.isActiveAndEnabled)
                .Select(b => (object)new { name = b.DisplayName, selected = b == c.m_InventoryPage.m_Filter.SelectedButton }).ToList()) : null,
            cells = inventory ? Grids.Scan().Where(e => e.Cell != null && e.Cell.transform.IsChildOf(c.transform))
                .Select(e => (object)new { name = e.Name, count = e.Count, quality = e.Quality, pickable = e.Pickable, selected = e.Selected }).ToList() : null,
        };
    }

    public static object Describe(HttpRequest request)
    {
        DecorationManager manager = DecorationManager.Instance;
        DecorateInput input = Input();
        bool awake = Awake();
        DecorateInput.DecorateSubState sub = awake ? input?.CurrentSubState : null;
        DecorateInput.Moving moving = sub as DecorateInput.Moving;
        DecorateInput.Touching touching = Touching();
        bool playerIn = manager != null && manager.HomesteadBoundary != null && Clock.Safe(() => manager.HomesteadBoundary.ContainsPlayer());
        Vector3 at = PlayerManager.TryGetActivePlayer(out Player player) && player != null ? player.transform.position : Vector3.zero;
        float radius = request.Float("radius", 12f);
        int limit = request.Int("limit", 25);
        List<Placeable> placed = Clock.Safe(() => Placed(at, radius)) ?? new List<Placeable>();
        return new
        {
            awake,
            mode = ModeName(),
            subState = sub?.GetType().Name,
            editActive = awake ? EditActive() : (bool?)null,
            canEnterDecor = manager != null && manager.CanEnterDecor,
            ftueComplete = Clock.Safe(() => Singleton<QuestManager>.Instance.IsFTUEComplete),
            canPlant = manager != null && manager.CanPlantDecorate,
            inHomestead = playerIn,
            moving = moving == null ? null : new
            {
                item = ItemName(moving.MovingPlaceable),
                seed = Clock.Safe(() => moving.IsPlacingSeed),
                startReason = moving.MoveStartReason.ToString(),
                from = moving.MoveStartReason == Placeable.MovingStartReason.Unstashed ? "storage" : "moved",
                type = PlacementType(moving.MovingPlaceable?.Item?.ItemType),
                position = moving.MovingPlaceable != null ? Json.V(moving.MovingPlaceable.transform.position) : null,
                rotationY = moving.MovingPlaceable != null ? Json.R(Yaw(moving.MovingPlaceable)) : (float?)null,
            },
            rotationSnap = SnapDegrees(),
            raycastValid = touching != null && awake ? touching.RaycastValid : (bool?)null,
            bestHit = touching != null && awake && touching.RaycastValid ? DescribeHit(touching.BestHit) : null,
            touched = touching != null && awake ? ItemName(touching.TouchedPlaceable) : null,
            placement = moving != null ? PlacementWatch.DescribeLast() : null,
            pages = awake ? DescribePages() : null,
            aim = DecorateAim.Describe(),
            storage = request.Bool("storage", true) ? Clock.Safe(() => Stored(meals: request.Bool("meals", false) || ModeName() == "SharedMeal")) : null,
            placed = new { radius, count = placed.Count, items = placed.Take(limit).Select(p => DescribePlaced(p, at)).ToList() },
            questSteps = Clock.Safe(QuestSteps),
            questCosts = request.Bool("quests", true) ? Clock.Safe(() => QuestCosts(TotS.Data.QuestCostsDatabase.QuestCostBehaviourType.Place_Deco)) : null,
            job = DecorateJob.Instance != null && DecorateJob.Instance.IsRunning ? DecorateJob.Instance.Summary() : null,
            events = PlacementWatch.Events,
            states = Modals.StateChain().Select(s => s.DebugName).ToList(),
        };
    }

    /// <summary>
    /// POST /decorate/aim {x, y, z, from: above|camera, height: 1.5} or {clear: true}: aim the decorate raycast at a
    /// point (the override stays until cleared or decorate mode ends). Answers after {frames: 3} frames with the hit and
    /// the game's verdict on the moving placeable.
    /// </summary>
    public static IEnumerator Aim(HttpRequest request, Action<HttpResponse> respond)
    {
        if (request.Bool("clear", false))
        {
            DecorateAim.Clear();
            respond(HttpResponse.Json(new { cleared = true, aim = DecorateAim.Describe() }));
            yield break;
        }

        if (!request.Has("x") || !request.Has("z"))
        {
            respond(HttpResponse.Error(400, "give {x, y, z} (y defaults to the ground under x, z) or {clear: true}"));
            yield break;
        }

        Vector3 point = new(request.Float("x", 0f), request.Float("y", float.NaN), request.Float("z", 0f));
        if (float.IsNaN(point.y))
        {
            point.y = Physics.Raycast(new Vector3(point.x, 500f, point.z), Vector3.down, out RaycastHit ground, 1000f) ? ground.point.y : 0f;
        }

        Vector3? origin = request.Has("ox") && request.Has("oz") ? new Vector3(request.Float("ox", 0f), request.Float("oy", point.y + 1.5f), request.Float("oz", 0f)) : null;
        DecorateAim.Set(point, request.Str("from") ?? (origin.HasValue ? "origin" : "above"), request.Float("height", 1.5f), origin);
        int frames = Mathf.Clamp(request.Int("frames", 3), 1, 60);
        for (int i = 0; i < frames; i++)
        {
            yield return null;
        }

        respond(HttpResponse.Json(new
        {
            aim = DecorateAim.Describe(),
            note = Awake() ? null : "decorate mode is not on: the override waits until it is (and is cleared when it ends)",
            decorate = Describe(new HttpRequest { Body = "{\"storage\": false, \"limit\": 5}" }),
        }));
    }

    /// <summary>POST /decorate/pick: tap Decorate/Pick on the virtual pad (places on the press) and report what the game did.</summary>
    public static IEnumerator Pick(HttpRequest request, Action<HttpResponse> respond)
    {
        if (!Awake())
        {
            respond(HttpResponse.Error(409, "decorate mode is not on"));
            yield break;
        }

        int version = PlacementWatch.Version;
        object before = PlacementWatch.DescribeLast();
        VirtualGamepad.Instance.Tap("Decorate/Pick", 0.05f);
        float until = Time.realtimeSinceStartup + Mathf.Clamp(request.Float("timeout", 2f), 0.3f, 10f);
        while (PlacementWatch.Version == version && Time.realtimeSinceStartup < until)
        {
            yield return null;
        }

        respond(HttpResponse.Json(new
        {
            pressed = "Decorate/Pick",
            events = PlacementWatch.Since(version),
            placementBefore = before,
            note = PlacementWatch.Version == version ? "the game reported neither a placement nor a refused one" : null,
            decorate = Describe(new HttpRequest { Body = "{\"storage\": false, \"limit\": 5}" }),
        }));
    }

    /// <summary>
    /// Leave decorate mode as a player does: hold Decorate/ExitDecorateMode past the game's long-press time
    /// (InputButtonDownOrHeld); if the state is still on after that, the state's own switch (Enabled = false).
    /// </summary>
    internal static IEnumerator LeaveRoutine(List<string> steps)
    {
        if (!Awake())
        {
            yield break;
        }

        DecorateAim.Clear();
        float hold = Mathf.Max(0.35f, Clock.Safe(() => Input().GamePad.DecorateLongPressDuration) + 0.25f);
        VirtualGamepad.Instance.HoldDown("Decorate/ExitDecorateMode");
        float until = Time.realtimeSinceStartup + hold + 1.5f;
        float release = Time.realtimeSinceStartup + hold;
        while (Awake() && Time.realtimeSinceStartup < until)
        {
            if (Time.realtimeSinceStartup >= release)
            {
                VirtualGamepad.Instance.ReleaseButton("Decorate/ExitDecorateMode");
            }

            yield return null;
        }

        VirtualGamepad.Instance.ReleaseButton("Decorate/ExitDecorateMode");
        if (Awake())
        {
            steps?.Add($"holding Decorate/ExitDecorateMode {hold:0.00} s did not leave decorate mode; DecorateGameState.Enabled = false");
            GameState().Enabled = false;
            for (int i = 0; i < 10 && Awake(); i++)
            {
                yield return null;
            }
        }
        else
        {
            steps?.Add($"left decorate mode (held Decorate/ExitDecorateMode {hold:0.00} s)");
        }
    }

    public static IEnumerator Leave(HttpRequest request, Action<HttpResponse> respond)
    {
        List<string> steps = new();
        yield return LeaveRoutine(steps);
        respond(HttpResponse.Json(new { left = !Awake(), steps, states = Modals.StateChain().Select(s => s.DebugName).ToList() }));
    }
}

/// <summary>Clears the aim override once decorate mode has been off for a second, so it never leaks into a player's later session.</summary>
internal sealed class DecorateWatch : MonoBehaviour
{
    private float m_OffSince = -1f;

    private void Update()
    {
        if (!DecorateAim.Active)
        {
            m_OffSince = -1f;
            return;
        }

        if (Decorate.Awake())
        {
            m_OffSince = -1f;
            return;
        }

        if (m_OffSince < 0f)
        {
            m_OffSince = Time.realtimeSinceStartup;
        }
        else if (Time.realtimeSinceStartup - m_OffSince > 1f && Time.realtimeSinceStartup - DecorateAim.SetAt > 1f && !GardenJob.Running)
        {
            DecorateAim.Clear();
        }
    }
}
