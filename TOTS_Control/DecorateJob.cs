using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TotS;
using TotS.Decoration;
using TotS.Input;
using TotS.Inventory;
using TotS.Items;
using TotS.Quests;
using TotS.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// Decorate mode played the player's way, as steps the decorate and shared-meal jobs share: enter (hold Select), take an
/// item out of storage through the storage screen, aim (the aim override), rotate (the triggers), place (Decorate/Pick),
/// pick up a placed item, stash (hold Decorate/Stash), cancel (tap Decorate/Cancel). Each step reports the game's verdict.
/// </summary>
internal abstract class DecorateJobBase : JobBase
{
    protected override void Cleanup()
    {
        VirtualGamepad pad = VirtualGamepad.Instance;
        pad.ReleaseButton("Interaction/GamePadOpenDecorationMode");
        pad.ReleaseButton("Decorate/Stash");
        pad.SetTrigger(true, 0f);
        pad.SetTrigger(false, 0f);
        DecorateAim.Clear();
    }

    private static float LongPress() => Mathf.Max(0.33f, Clock.Safe(() => DecorationManager.Instance.LongPressDuration));

    protected static string Where()
    {
        Player p = Player();
        return $"the player is at {Autopilot.Fmt(p.transform.position)}";
    }

    /// <summary>Enter decorate mode the player's way: hold Select (Interaction/GamePadOpenDecorationMode) past the long press; a tap opens the map.</summary>
    protected IEnumerator EnterDecorate()
    {
        if (Decorate.Awake())
        {
            Step($"decorate mode is on already ({Decorate.ModeName()}, {Decorate.SubStateName()})");
            yield return ClearModals();
            yield break;
        }

        yield return ClearModals();
        DecorationManager manager = DecorationManager.Instance ?? throw new ApiException(409, "no DecorationManager: load a world first");
        bool meal = Singleton<TotsGameStates>.Instance.SharedMealState.Enabled;
        if (!meal && !Clock.Safe(() => Singleton<QuestManager>.Instance.IsFTUEComplete))
        {
            throw new ApiException(409, "the game opens decorate mode only once its first-time tutorial tales are done (QuestManager.IsFTUEComplete is false): holding Select does nothing until then");
        }

        if (!manager.CanEnterDecor)
        {
            throw new ApiException(409, "decorate mode is not available here (DecorationManager.CanEnterDecor is false): it opens inside the homestead (the home and its garden) " +
                                        $"or at an unlocked shared-meal venue; {Where()}");
        }

        string state = Modals.StateChain().LastOrDefault()?.DebugName;
        if (!meal && state != "Default")
        {
            throw new ApiException(409, $"the player is busy (game state {state}): decorate mode opens from free roaming (state Default)");
        }

        float hold = LongPress() + 0.15f;
        float start = Now;
        VirtualGamepad.Instance.HoldDown("Interaction/GamePadOpenDecorationMode");
        while (!Decorate.Awake() && Now < start + hold + 1.5f)
        {
            yield return null;
        }

        VirtualGamepad.Instance.ReleaseButton("Interaction/GamePadOpenDecorationMode");
        if (!Decorate.Awake())
        {
            throw new ApiException(409, $"holding Select (Interaction/GamePadOpenDecorationMode) {Now - start:0.00} s did not open decorate mode; game state {Modals.StateChain().LastOrDefault()?.DebugName}");
        }

        Step($"entered decorate mode ({Decorate.ModeName()}): held Select (Interaction/GamePadOpenDecorationMode) {Now - start:0.00} s, past the game's long press {LongPress():0.00} s");
        // Reset waits for every Decorate action to be idle, then the idle state; a first-time tutorial can open
        yield return WaitFor(() => Decorate.SubStateName() is "DecorationIdleState" or "Moving" || Blocked(), 3f);
        yield return ClearModals();
        yield return WaitFor(() => Decorate.SubStateName() is "DecorationIdleState" or "Moving", 3f);
    }

    protected void RequireDecorate()
    {
        if (!Decorate.Awake())
        {
            throw new ApiException(409, "decorate mode is not on (decorate_enter)");
        }
    }

    // ---- items ----

    /// <summary>Matches a name to an item type: exact display or internal name first, then a substring.</summary>
    internal static ItemType FindStoredType(string name, IEnumerable<TotS.Inventory.Inventory> inventories, Func<ItemType, bool> filter = null)
    {
        List<ItemType> types = inventories.Where(i => i != null).SelectMany(i => i.Items).Where(i => i?.ItemType != null).Select(i => i.ItemType).Distinct()
            .Where(t => filter == null || filter(t)).ToList();
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        return types.FirstOrDefault(t => string.Equals(Inventories.ItemName(t), name, StringComparison.OrdinalIgnoreCase) || string.Equals(t.name, name, StringComparison.OrdinalIgnoreCase))
               ?? types.FirstOrDefault(t => (Inventories.ItemName(t) ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 || t.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    protected static bool IsPlaceable(ItemType t) => t.HasAspect<PlaceableAspect>() || t.HasAspect<MealAspect>() || t.HasAspect<SeedAspect>();

    protected static int CountOf(ItemType type, IEnumerable<TotS.Inventory.Inventory> inventories) =>
        inventories.Where(i => i != null).Sum(i => i.Items.Count(it => it != null && it.ItemType == type));

    protected static DecorationStorageButtonID ParseCategory(string text, DecorationStorageButtonID fallback)
    {
        if (string.IsNullOrEmpty(text))
        {
            return fallback;
        }

        string t = text.ToLowerInvariant();
        return t.StartsWith("furn") ? DecorationStorageButtonID.Furniture
            : t.StartsWith("deco") ? DecorationStorageButtonID.Decorations
            : t.StartsWith("food") || t.StartsWith("meal") ? DecorationStorageButtonID.Food
            : t.StartsWith("gard") || t.StartsWith("seed") ? DecorationStorageButtonID.Gardening
            : throw new ApiException(400, "category: furniture, decorations, meals or garden");
    }

    /// <summary>The item in hand while moving (the one being placed).</summary>
    protected Placeable m_Holding;

    /// <summary>
    /// Take an item out of storage as a player: the storage screen (pad Y), its category, the tab that shows it, the cell
    /// (EventSystem select and the cell's own pick, as A does); the game unstashes it (DecorationUtils.UnstashAndDecorate)
    /// and the Edit page comes back with the item in hand (Moving, Unstashed).
    /// </summary>
    protected IEnumerator TakeFromStorage(ItemType type, DecorationStorageButtonID category)
    {
        RequireDecorate();
        string label = Inventories.ItemName(type) ?? type.name;
        DecorateInput.Moving moving = Decorate.Moving();
        if (moving != null)
        {
            if (moving.MovingPlaceable?.Item?.ItemType == type)
            {
                m_Holding = moving.MovingPlaceable;
                Step($"already holding {label} (the game took the next one out after a placement)");
                yield break;
            }

            throw new ApiException(409, $"already moving {Decorate.ItemName(moving.MovingPlaceable)}: place, cancel or stash it first (opening storage would cancel it)");
        }

        yield return WaitFor(() => Decorate.SubStateName() == "DecorationIdleState" || Decorate.InventoryPageOpen(Decorate.PageController()) || Decorate.StoragePageOpen(Decorate.PageController()), 3f);
        DecorationInventoryPageController c = Decorate.PageController();
        if (!Decorate.StoragePageOpen(c) && !Decorate.InventoryPageOpen(c))
        {
            VirtualGamepad.Instance.Tap("DecorationUI/Inventory", 0.05f);
            yield return WaitFor(() => Decorate.StoragePageOpen(Decorate.PageController()) || Decorate.InventoryPageOpen(Decorate.PageController()), 3f);
            if (!m_WaitOk)
            {
                throw new ApiException(409, $"the storage screen did not open (pad Y, DecorationUI/Inventory; sub-state {Decorate.SubStateName()})");
            }

            Step("opened storage (pad Y, DecorationUI/Inventory)");
            yield return ClearModals();
            c = Decorate.PageController();
        }

        if (Decorate.InventoryPageOpen(c) && Clock.Safe(() => c.SessionState.PreviousStorageID) != category)
        {
            VirtualGamepad.Instance.Tap("DecorationUI/BackClose", 0.05f);
            yield return WaitFor(() => Decorate.StoragePageOpen(Decorate.PageController()), 2f);
            Step($"back to the storage categories (pad B) from {Clock.Safe(() => c.SessionState.PreviousStorageID)}");
            c = Decorate.PageController();
        }

        if (Decorate.StoragePageOpen(c))
        {
            List<DecorationStorageButton> buttons = c.m_StoragePage.m_StorageCategoryButtons.Where(b => b != null && b.isActiveAndEnabled).ToList();
            DecorationStorageButton button = buttons.FirstOrDefault(b => b.ButtonID == category)
                                             ?? throw new ApiException(409, $"the storage screen shows no {category} category here (it shows: {string.Join(", ", buttons.Select(b => b.ButtonID))})");
            if (button.m_Button == null || !button.m_Button.interactable)
            {
                throw new ApiException(409, $"the {category} category is switched off here (the game disables Decorations until its first-time tutorial tales are done, and Meals outside a shared meal)");
            }

            yield return Press(button.m_Button, $"the {category} category");
            yield return WaitFor(() => Decorate.InventoryPageOpen(Decorate.PageController()), 1.5f);
            if (!m_WaitOk)
            {
                c.m_StoragePage.OnStorageButtonClicked(category);
                yield return WaitFor(() => Decorate.InventoryPageOpen(Decorate.PageController()), 1.5f);
            }

            if (!m_WaitOk)
            {
                throw new ApiException(409, $"the {category} category did not open");
            }

            Step($"picked the {category} category");
            yield return ClearModals();
            c = Decorate.PageController();
        }

        DecorationInventoryPage page = c.m_InventoryPage;
        PooledInventoryGrid grid = page.m_Grid;
        InventoryFilter filter = page.m_Filter;
        yield return Frames(2);

        // The tab: keep the one shown if it has the item, else the first tab whose index holds it
        if (!IndexHolds(grid.m_Index, type))
        {
            InventoryFilterButton tab = Clock.Safe(() => filter.m_CategoryFilterButtons.FirstOrDefault(b => b != null && b.isActiveAndEnabled && IndexHolds(b.Index, type)));
            if (tab == null)
            {
                string shown = string.Join(", ", Grids.Scan().Where(e => e.Cell != null && e.Cell.transform.IsChildOf(page.transform)).Select(e => $"{e.Name} ×{e.Count}"));
                throw new ApiException(404, $"no {label} in the {category} storage (it shows: {(shown.Length > 0 ? shown : "nothing")})");
            }

            filter.SelectButton(tab);
            Step($"switched to the storage tab that holds it ('{tab.DisplayName}', the filter's own tab select)");
            yield return Frames(3);
        }

        int index = IndexOf(grid.m_Index, type);
        if (index < 0)
        {
            throw new ApiException(404, $"no {label} cell in the {category} tab");
        }

        Grids.Entry cell = FindCell(page, type);
        if (cell == null)
        {
            grid.Select(index); // scrolls the pooled grid to the item
            yield return Frames(3);
            cell = FindCell(page, type);
        }

        int unstashed = PlacementWatch.Version;
        if (cell != null)
        {
            Grids.Select(cell);
            yield return Frames(2);
            int count = cell.Count ?? 0;
            try
            {
                cell.PickAction?.Invoke();
                Step($"picked {label} ×{count} in storage (EventSystem select, the cell's own pick: GenericUIGridItem.PickSlot)");
            }
            catch (Exception e)
            {
                // The game's DecorationInventoryPage.OnGridItemPicked reads the cell's stack after unstashing its last item and
                // throws; with a real A press Unity's event system swallows that the same way
                Step($"picked {label} ×{count} in storage; the game's pick handler threw {e.GetType().Name} after unstashing it (as it does on the pad)");
            }
        }
        else
        {
            Item top = grid.m_Index[index].Top;
            DecorationUtils.UnstashAndDecorate(top, Singleton<InventoryManager>.Instance.Inventory(top), out _);
            c.OnInventoryItemSelected();
            Step($"the {label} cell is not drawn; picked it with the grid's own handler (DecorationUtils.UnstashAndDecorate)");
        }

        yield return WaitFor(() => Decorate.Moving()?.MovingPlaceable?.Item?.ItemType == type, 3f);
        if (!m_WaitOk)
        {
            throw new ApiException(409, $"{label} did not come out of storage (the game refuses unstashing where decorating is not available; sub-state {Decorate.SubStateName()})");
        }

        m_Holding = Decorate.Moving().MovingPlaceable;
        Step($"holding {label} (Moving, from storage) at {Autopilot.Fmt(m_Holding.transform.position)}, rotation {Decorate.Yaw(m_Holding):0}°");
    }

    private static bool IndexHolds(ItemIndex index, ItemType type) => IndexOf(index, type) >= 0;

    private static int IndexOf(ItemIndex index, ItemType type)
    {
        if (index == null)
        {
            return -1;
        }

        for (int i = 0; i < index.StackCount; i++)
        {
            IndexItem entry = index[i];
            if (entry != null && entry.Count > 0 && entry.Top?.ItemType == type)
            {
                return i;
            }
        }

        return -1;
    }

    private static Grids.Entry FindCell(DecorationInventoryPage page, ItemType type) =>
        Grids.Scan().FirstOrDefault(e => e.Cell is IGridItem g && e.Cell.transform.IsChildOf(page.transform) && g.IndexItem != null && g.IndexItem.Count > 0 && g.IndexItem.Top.ItemType == type);

    // ---- aim, rotate, place ----

    /// <summary>The surface under x, z near the player's height: the first floor, terrain or placed item a ray down from just above the player meets.</summary>
    internal static float Ground(float x, float z, Placeable ignore = null)
    {
        Player player = Player();
        LayerMask mask = DecorationManager.Instance != null ? DecorationManager.Instance.PlaceableLayerMask : (LayerMask)Physics.DefaultRaycastLayers;
        foreach (float above in new[] { 2.2f, 6f, 40f })
        {
            Vector3 origin = new(x, player.transform.position.y + above, z);
            foreach (RaycastHit hit in Physics.RaycastAll(origin, Vector3.down, above + 15f, mask, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance))
            {
                GameCollider gc = hit.collider.GetComponent<GameCollider>();
                if (gc == null)
                {
                    continue;
                }

                Placeable p = Clock.Safe(() => gc.Placeable);
                if (p != null && (p == ignore || (ignore != null && p.transform.IsChildOf(ignore.transform))))
                {
                    continue;
                }

                if (gc.WorldCollider is TotS.TerrainCollider or HomeInteriorFloorCollider || p != null || gc is TotS.SharedMeals.SharedMealTableCollider)
                {
                    return hit.point.y;
                }
            }
        }

        return player.transform.position.y;
    }

    protected Vector3 RequestPoint(Placeable ignore)
    {
        if (!m_Request.Has("x") || !m_Request.Has("z"))
        {
            throw new ApiException(400, "give the point to place at: {x, y, z} (y defaults to the floor or ground under x, z)");
        }

        float x = m_Request.Float("x", 0f);
        float z = m_Request.Float("z", 0f);
        return new Vector3(x, m_Request.Has("y") ? m_Request.Float("y", 0f) : Ground(x, z, ignore), z);
    }

    protected PlacementWatch.Check m_Verdict;

    /// <summary>Aim the decorate ray at a point and wait for the game's checks (its normal lerps over a few frames).</summary>
    protected IEnumerator Aim(Vector3 point, string from = null, float? height = null, Vector3? origin = null)
    {
        DecorateAim.Set(point, from ?? m_Request.Str("from") ?? "above", height ?? m_Request.Float("height", 1.5f), origin);
        yield return Frames(8);
        yield return Wait(0.1f);
        Placeable holding = Decorate.Moving()?.MovingPlaceable;
        m_Verdict = holding != null ? PlacementWatch.For(holding) : null;
    }

    protected static string Verdict(PlacementWatch.Check check) =>
        check == null ? "no check yet" : check.Valid ? "valid" : $"{check.Message ?? check.MessageKey ?? "invalid"}{(check.MessageKey != null ? $" ({check.MessageKey})" : "")}";

    /// <summary>
    /// Rotate the item in hand to a yaw with the triggers (Decorate/GamepadRotateLeft/Right: the game turns it smoothly,
    /// and snaps to its rotation step when snapping is on), watching the item and letting go when it is there.
    /// </summary>
    protected IEnumerator RotateTo(float target)
    {
        Placeable p = Decorate.Moving()?.MovingPlaceable ?? throw new ApiException(409, "nothing is in hand to rotate");
        int snap = Decorate.SnapDegrees();
        float tolerance = snap > 0 ? snap / 2f + 0.5f : 2f;
        float before = Decorate.Yaw(p);
        float Error() => Mathf.DeltaAngle(Decorate.Yaw(p), target);
        if (Mathf.Abs(Error()) <= tolerance)
        {
            Step($"rotation {before:0}° is already {target:0}° (±{tolerance:0.#})");
            yield break;
        }

        VirtualGamepad pad = VirtualGamepad.Instance;
        float until = Now + 8f;
        float max = 1f;
        int sign = 1; // the right trigger turns the item's yaw up
        float lastError = Error();
        float pressedAt = Now;
        bool flipped = false;
        while (Now < until)
        {
            float e = Error();
            if (Mathf.Abs(e) <= tolerance)
            {
                break;
            }

            // Pressing the wrong way: the error grew after a third of a second of pressing
            if (!flipped && Now - pressedAt > 0.3f && Mathf.Abs(e) > Mathf.Abs(lastError) + 3f && Mathf.Sign(e) == Mathf.Sign(lastError))
            {
                sign = -sign;
                flipped = true;
            }

            if (Mathf.Sign(e) != Mathf.Sign(lastError))
            {
                max = Mathf.Max(0.3f, max * 0.5f); // overshot: slower
            }

            lastError = e;
            bool right = e * sign > 0f;
            float value = Mathf.Clamp(Mathf.Abs(e) / 50f, 0.3f, max);
            pad.SetTrigger(left: !right, value);
            pad.SetTrigger(left: right, 0f);
            yield return null;
        }

        pad.SetTrigger(true, 0f);
        pad.SetTrigger(false, 0f);
        yield return Frames(4);
        float after = Decorate.Yaw(p);
        Step($"rotated {before:0}° → {after:0}° (target {target:0}°{(snap > 0 ? $", snapping to {snap}° steps" : ", free rotation")}) with the triggers");
        if (Mathf.Abs(Mathf.DeltaAngle(after, target)) > tolerance + 1f)
        {
            throw new ApiException(409, $"could not rotate to {target:0}°: it is at {after:0}°");
        }
    }

    protected IEnumerator RotateFromRequest()
    {
        Placeable p = Decorate.Moving()?.MovingPlaceable;
        if (p == null)
        {
            yield break;
        }

        if (m_Request.Has("rotation"))
        {
            yield return RotateTo(m_Request.Float("rotation", 0f));
        }
        else if (m_Request.Has("rotateBy"))
        {
            yield return RotateTo(Decorate.Yaw(p) + m_Request.Float("rotateBy", 0f));
        }
    }

    protected object m_Placement;

    /// <summary>
    /// Place the item in hand where the ray points: tap Decorate/Pick (on the pad it places on the press) and report the
    /// game's placed or refused event. Without force, a spot the game marks invalid is not tried: m_Placement says why.
    /// Returns through m_Placement; true placement is m_Placed.
    /// </summary>
    protected bool m_Placed;

    /// <summary>What the game said about the last placement: "placed", or its refusal in its own words.</summary>
    protected string m_Says;

    protected IEnumerator PlaceHere(bool force, string what)
    {
        m_Placed = false;
        Placeable p = Decorate.Moving()?.MovingPlaceable ?? throw new ApiException(409, "nothing is in hand to place");
        string label = Decorate.ItemName(p);
        PlacementWatch.Check check = PlacementWatch.For(p) ?? m_Verdict;
        if ((check == null || !check.Valid) && !force)
        {
            m_Says = Verdict(check);
            m_Placement = new { item = label, placed = false, at = what, gameSays = m_Says, verdict = PlacementWatch.DescribeLast() };
            Step($"the game will not place {label} {what}: {Verdict(check)}");
            yield break;
        }

        if (check == null || !check.Valid)
        {
            Step($"the game marks {what} invalid ({Verdict(check)}); pressing Pick anyway (force)");
        }

        int version = PlacementWatch.Version;
        VirtualGamepad.Instance.Tap("Decorate/Pick", 0.05f);
        yield return WaitFor(() => PlacementWatch.Version != version, 2.5f);
        yield return Frames(3);
        List<PlacementWatch.PlaceEvent> events = PlacementWatch.Since(version);
        PlacementWatch.PlaceEvent placed = events.FirstOrDefault(e => e.kind == "placed");
        PlacementWatch.PlaceEvent refused = events.FirstOrDefault(e => e.kind == "invalidAttempt");
        m_Placed = placed != null;
        m_Says = placed != null ? "placed" : refused != null ? refused.message ?? refused.reason ?? "invalid" : "no placement event";
        m_Placement = new
        {
            item = label,
            placed = m_Placed,
            at = what,
            position = placed?.position,
            rotationY = placed?.rotationY,
            from = placed?.from,
            gameSays = m_Says,
            reason = refused?.reason,
            surface = check?.ColliderType,
            surfaceObject = check?.Collider,
            events,
        };
        Step(placed != null
            ? $"placed {label} at {Autopilot.Fmt(p.transform.position)} rotation {placed.rotationY:0}° (the game's placed event, from {placed.from})"
            : refused != null ? $"the game refused {label} {what}: {refused.message ?? refused.reason}" : $"Pick gave no placement event for {label}");
    }

    /// <summary>After a placement from storage the game takes the next item of the type out (chain placement): put it back with Decorate/Cancel.</summary>
    protected IEnumerator PutBackChained(ItemType type)
    {
        yield return Frames(4);
        DecorateInput.Moving moving = Decorate.Moving();
        if (moving?.MovingPlaceable?.Item?.ItemType == type && moving.MoveStartReason == Placeable.MovingStartReason.Unstashed)
        {
            Step("the game took the next one out of storage (chain placement); putting it back (Decorate/Cancel)");
            yield return Cancel();
        }
    }

    /// <summary>Tap Decorate/Cancel (pad B) while moving: an item from storage goes back to it, a placed item back where it was.</summary>
    protected IEnumerator Cancel()
    {
        DecorateInput.Moving moving = Decorate.Moving();
        if (moving == null)
        {
            Step("nothing in hand to cancel");
            yield break;
        }

        string label = Decorate.ItemName(moving.MovingPlaceable);
        string from = moving.MoveStartReason == Placeable.MovingStartReason.Unstashed ? "storage" : "its place";
        VirtualGamepad.Instance.Tap("Decorate/Cancel", 0.05f);
        yield return WaitFor(() => Decorate.Moving() == null, 2f);
        if (!m_WaitOk)
        {
            throw new ApiException(409, $"Decorate/Cancel did not end the move of {label}");
        }

        Step($"canceled the move of {label} (pad B, Decorate/Cancel): back to {from}");
    }

    // ---- placed items ----

    /// <summary>A placed item by name, nearest to {nearX, nearZ} or else to the player.</summary>
    protected Placeable FindPlaced(string name)
    {
        Player player = Player();
        Vector3 near = m_Request.Has("nearX") && m_Request.Has("nearZ")
            ? new Vector3(m_Request.Float("nearX", 0f), player.transform.position.y, m_Request.Float("nearZ", 0f))
            : player.transform.position;
        List<Placeable> placed = Decorate.Placed(near, m_Request.Float("radius", 30f));
        List<Placeable> named = string.IsNullOrEmpty(name)
            ? placed
            : placed.Where(p => string.Equals(Decorate.ItemName(p), name, StringComparison.OrdinalIgnoreCase) || string.Equals(p.Item.ItemType.name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count == 0 && !string.IsNullOrEmpty(name))
        {
            named = placed.Where(p => (Decorate.ItemName(p) ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        }

        return named.FirstOrDefault() ?? throw new ApiException(404, $"no placed {(name ?? "item")} within {m_Request.Float("radius", 30f):0} m of {Autopilot.Fmt(near)} " +
                                                                     $"(placed nearby: {string.Join(", ", placed.Take(12).Select(p => Decorate.ItemName(p)))})");
    }

    /// <summary>Aim the decorate ray at a placed item until the game touches it (the item the next Pick or Stash acts on).</summary>
    protected IEnumerator Touch(Placeable target)
    {
        Bounds bounds = new(target.transform.position, Vector3.zero);
        foreach (Collider c in target.GetComponentsInChildren<Collider>().Where(c => c.enabled && !c.isTrigger))
        {
            bounds.Encapsulate(c.bounds);
        }

        List<(Vector3 point, string from, Vector3? origin)> tries = new()
        {
            (new Vector3(bounds.center.x, bounds.max.y, bounds.center.z), "above", null),
            (bounds.center, "camera", null),
            (new Vector3(target.transform.position.x, bounds.max.y, target.transform.position.z), "above", null),
            (bounds.center, "player", null),
        };

        // Under or behind something (a bench under a table): from the side, level with its middle
        float reach = Mathf.Max(bounds.extents.x, bounds.extents.z) + 0.8f;
        for (int i = 0; i < 8; i++)
        {
            float a = i * Mathf.PI / 4f;
            tries.Add((bounds.center, "origin", bounds.center + new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a)) * reach));
        }

        foreach ((Vector3 point, string from, Vector3? origin) in tries)
        {
            DecorateAim.Set(point, from, Mathf.Max(1f, bounds.size.y + 0.5f), origin);
            yield return Frames(4);
            if (Decorate.Touched() == target)
            {
                Step($"the decorate ray touches {Decorate.ItemName(target)} (aimed {from}{(origin.HasValue ? " " + Autopilot.Fmt(origin.Value) : "")} at {Autopilot.Fmt(point)})");
                yield break;
            }
        }

        throw new ApiException(409, $"could not aim the decorate ray at {Decorate.ItemName(target)} at {Autopilot.Fmt(target.transform.position)}: the game touches " +
                                    $"{Decorate.ItemName(Decorate.Touched()) ?? "nothing"} (outside the decorate boundary, or behind something?)");
    }

    /// <summary>Pick up a placed item: touch it, tap Decorate/Pick (Moving, Default).</summary>
    protected IEnumerator PickUp(Placeable target)
    {
        string label = Decorate.ItemName(target);
        if (Decorate.BlockedByQuests(target))
        {
            throw new ApiException(409, $"{label} cannot be moved until its quests are done (PlaceableBlockDecorationTillQuestsComplete)");
        }

        yield return WaitFor(() => Decorate.SubStateName() == "DecorationIdleState", 3f);
        yield return Touch(target);
        VirtualGamepad.Instance.Tap("Decorate/Pick", 0.05f);
        yield return WaitFor(() => Decorate.Moving()?.MovingPlaceable == target, 2f);
        if (!m_WaitOk)
        {
            throw new ApiException(409, $"Pick did not pick up {label} (sub-state {Decorate.SubStateName()})");
        }

        m_Holding = target;
        Step($"picked up {label} (pad A, Decorate/Pick) from {Autopilot.Fmt(target.transform.position)}, rotation {Decorate.Yaw(target):0}°");
    }

    /// <summary>Stash a placed item (or the one in hand): hold Decorate/Stash (dpad down) for the game's stash time.</summary>
    protected IEnumerator Stash(Placeable target)
    {
        bool inHand = Decorate.Moving()?.MovingPlaceable == target;
        string label = Decorate.ItemName(target);
        if (target.Locked)
        {
            throw new ApiException(409, $"{label} is locked in place: the game does not stash it");
        }

        if (!inHand)
        {
            yield return WaitFor(() => Decorate.SubStateName() == "DecorationIdleState", 3f);
            yield return Touch(target);
        }

        float duration = inHand ? Clock.Safe(() => DecorationManager.Instance.MoveStashDuration) : Clock.Safe(() => DecorationManager.Instance.HoverStashDuration);
        int version = PlacementWatch.Version;
        float start = Now;
        VirtualGamepad.Instance.HoldDown("Decorate/Stash");
        bool multiple = false;
        while (Now < start + duration + 2f)
        {
            if (PlacementWatch.Since(version).Any(e => e.kind == "stashed"))
            {
                break;
            }

            if (Blocked())
            {
                multiple = true;
                break;
            }

            yield return null;
        }

        VirtualGamepad.Instance.ReleaseButton("Decorate/Stash");
        if (multiple)
        {
            bool all = m_Request.Bool("all", false);
            Step($"{label} has items on it: the game asks whether to stash them all; answering {(all ? "yes" : "no")} ({{all}})");
            Decorate.Input().StashMultipleConfirmationChoice(all);
            yield return WaitFor(() => PlacementWatch.Since(version).Any(e => e.kind == "stashed"), 3f);
        }

        yield return Frames(3);
        List<PlacementWatch.PlaceEvent> events = PlacementWatch.Since(version);
        bool stashed = events.Any(e => e.kind == "stashed");
        m_Results.Add(new { item = label, stashed, held = Json.R(Now - start), stashSeconds = Json.R(duration), events });
        if (!stashed)
        {
            throw new ApiException(409, $"holding Decorate/Stash {Now - start:0.0} s did not stash {label} (the game's stash time is {duration:0.0} s)");
        }

        Step($"stashed {label} (held dpad down, Decorate/Stash, {Now - start:0.00} s; the game's time {duration:0.00} s)");
    }
}

/// <summary>
/// POST /decorate/enter|place|move|stash|rotate|cancel: decorate mode as a player, one coroutine per call; poll GET /decorate/job.
/// </summary>
internal sealed class DecorateJob : DecorateJobBase
{
    public static DecorateJob Instance { get; private set; }

    private void Awake() => Instance = this;

    protected override string JobName => "decorate";

    protected override string[] Modes => ["enter", "place", "move", "stash", "rotate", "cancel"];

    public object Start(string mode, HttpRequest request)
    {
        if (GardenJob.Running)
        {
            throw new ApiException(409, "the garden job is running (it uses decorate mode): stop it first");
        }

        return Begin(mode, request, 90f);
    }

    protected override object Extra() => new { storageNow = m_Mode is "place" or "stash" or "cancel" ? m_StorageNow : null };

    private object m_StorageNow;

    protected override IEnumerator Body(string mode) => mode switch
    {
        "enter" => Enter(),
        "place" => PlaceFromStorage(),
        "move" => MovePlaced(),
        "stash" => StashPlaced(),
        "rotate" => RotateInHand(),
        "cancel" => CancelInHand(),
        _ => throw new ApiException(400, "mode"),
    };

    private IEnumerator Enter()
    {
        yield return EnterDecorate();
        m_Outcome = $"decorate mode is on ({Decorate.ModeName()}, {Decorate.SubStateName()})";
    }

    private IEnumerator PlaceFromStorage()
    {
        string name = m_Request.Str("item") ?? throw new ApiException(400, "give the {item} to place (decorate_status lists storage)");
        List<TotS.Inventory.Inventory> sources = Decorate.SourceInventories();
        ItemType type = FindStoredType(name, sources, IsPlaceable)
                        ?? throw new ApiException(404, $"no '{name}' in storage to place (storage: {string.Join(", ", Decorate.Stored(false).Select(o => Newtonsoft.Json.Linq.JObject.FromObject(o)["name"]))})");
        string label = Inventories.ItemName(type) ?? type.name;
        int before = CountOf(type, sources);
        yield return EnterDecorate();
        Vector3 point = RequestPoint(null);
        yield return TakeFromStorage(type, ParseCategory(m_Request.Str("category"), Decorate.CategoryOf(type)));
        yield return Aim(point);
        Step($"aimed at {Autopilot.Fmt(point)} ({DecorateAim.From}): the game says {Verdict(m_Verdict)}");
        yield return RotateFromRequest();
        yield return Aim(point);
        yield return PlaceHere(m_Request.Bool("force", false), $"at {Autopilot.Fmt(point)}");
        m_Results.Add(m_Placement);
        if (!m_Placed)
        {
            if (Decorate.Moving()?.MovingPlaceable?.Item?.ItemType == type)
            {
                yield return Cancel();
            }
        }
        else
        {
            yield return PutBackChained(type);
        }

        DecorateAim.Clear();
        yield return LeaveIfAsked();
        int after = CountOf(type, sources);
        m_StorageNow = new { item = label, before, after };
        m_Outcome = m_Placed ? $"placed {label} (storage {before} → {after})" : $"did not place {label}: the game says {m_Says}";
        if (!m_Placed)
        {
            throw new ApiException(409, m_Outcome);
        }
    }

    private IEnumerator MovePlaced()
    {
        yield return EnterDecorate();
        Placeable target;
        DecorateInput.Moving moving = Decorate.Moving();
        string name = m_Request.Str("item");
        if (moving != null && (name == null || string.Equals(Decorate.ItemName(moving.MovingPlaceable), name, StringComparison.OrdinalIgnoreCase)))
        {
            target = moving.MovingPlaceable;
            Step($"{Decorate.ItemName(target)} is in hand already");
        }
        else
        {
            target = FindPlaced(name);
            yield return PickUp(target);
        }

        Vector3 from = target.transform.position;
        float fromYaw = Decorate.Yaw(target);
        Vector3 point = m_Request.Has("x") ? RequestPoint(target) : from;
        yield return Aim(point);
        Step($"aimed at {Autopilot.Fmt(point)}: the game says {Verdict(m_Verdict)}");
        yield return RotateFromRequest();
        yield return Aim(point);
        yield return PlaceHere(m_Request.Bool("force", false), $"at {Autopilot.Fmt(point)}");
        m_Results.Add(new { moved = m_Placed, from = Json.V(from), fromRotationY = Json.R(fromYaw), placement = m_Placement });
        if (!m_Placed && Decorate.Moving()?.MovingPlaceable == target)
        {
            yield return Cancel();
        }

        DecorateAim.Clear();
        yield return LeaveIfAsked();
        string label = Decorate.ItemName(target);
        m_Outcome = m_Placed ? $"moved {label} from {Autopilot.Fmt(from)} ({fromYaw:0}°) to {Autopilot.Fmt(target.transform.position)} ({Decorate.Yaw(target):0}°)"
            : $"did not move {label}: the game says {m_Says}; it went back where it was";
        if (!m_Placed)
        {
            throw new ApiException(409, m_Outcome);
        }
    }

    private IEnumerator StashPlaced()
    {
        yield return EnterDecorate();
        string name = m_Request.Str("item");
        DecorateInput.Moving moving = Decorate.Moving();
        Placeable target = moving != null && (name == null || string.Equals(Decorate.ItemName(moving.MovingPlaceable), name, StringComparison.OrdinalIgnoreCase))
            ? moving.MovingPlaceable
            : FindPlaced(name);
        ItemType type = target.Item.ItemType;
        List<TotS.Inventory.Inventory> sources = Decorate.SourceInventories();
        int before = CountOf(type, sources);
        yield return Stash(target);
        DecorateAim.Clear();
        yield return LeaveIfAsked();
        int after = CountOf(type, sources);
        m_StorageNow = new { item = Inventories.ItemName(type), before, after };
        m_Outcome = $"stashed {Inventories.ItemName(type)} (storage {before} → {after})";
    }

    private IEnumerator RotateInHand()
    {
        RequireDecorate();
        if (Decorate.Moving() == null)
        {
            throw new ApiException(409, "nothing is in hand: the triggers rotate only the item being moved (decorate_place / decorate_move)");
        }

        if (!m_Request.Has("rotation") && !m_Request.Has("rotateBy"))
        {
            throw new ApiException(400, "give {rotation: degrees} (world yaw) or {rotateBy: degrees}");
        }

        yield return RotateFromRequest();
        Placeable p = Decorate.Moving()?.MovingPlaceable;
        m_Outcome = p != null ? $"{Decorate.ItemName(p)} at {Decorate.Yaw(p):0}°; the game says {Verdict(PlacementWatch.For(p))}" : "rotated";
    }

    private IEnumerator CancelInHand()
    {
        RequireDecorate();
        Placeable p = Decorate.Moving()?.MovingPlaceable;
        ItemType type = p?.Item?.ItemType;
        int before = type != null ? CountOf(type, Decorate.SourceInventories()) : 0;
        yield return Cancel();
        DecorateAim.Clear();
        if (type != null)
        {
            m_StorageNow = new { item = Inventories.ItemName(type), before, after = CountOf(type, Decorate.SourceInventories()) };
        }

        m_Outcome = p != null ? $"canceled the move of {Inventories.ItemName(type)}" : "nothing was in hand";
    }

    private IEnumerator LeaveIfAsked()
    {
        if (!m_Request.Bool("leave", false))
        {
            yield break;
        }

        List<string> steps = new();
        yield return Decorate.LeaveRoutine(steps);
        foreach (string s in steps)
        {
            Step(s);
        }
    }
}
