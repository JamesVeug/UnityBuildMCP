using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TotS;
using TotS.Cooking;
using TotS.Inventory;
using TotS.Items;
using TotS.UI;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// The game's icon-only grids, listed by name and picked like a player would: select the cell through the
/// <see cref="EventSystem"/> (which runs its select handlers: highlight, details panel, preview), then pick it.
///
/// Kinds:
/// <list type="bullet">
/// <item><c>item</c>: any <see cref="IGridItem"/> (<see cref="GenericUIGridItem"/> and the shop cells derived from it).
/// Inventory, storage, cooking ingredients, reward choices, gifting and shops all use these. Picked with
/// <see cref="GenericUIGridItem.PickSlot"/>, which calls the grid's ItemPicked handler.</item>
/// <item><c>recipe</c>: the cooking recipe cards (<see cref="RecipeUIItem"/>, one category at a time); <see cref="RecipeUIItem.ConfirmRecipe"/>.</item>
/// <item><c>station</c>: the prep-and-cook station choices (<see cref="PrepAndCookStationSelectUI"/>); <c>OnPick</c>.</item>
/// <item><c>seasoning</c>: a seasoning station's choices (<see cref="CookingStationSeasoningUIItem"/>, "No seasoning" first when allowed); <c>OnPick</c>.</item>
/// <item><c>slot</c>: the ingredient slots of the recipe being made (<see cref="IngredientSelectUIItem"/>); <c>OnClick</c> moves to that slot.</item>
/// </list>
/// </summary>
internal static class Grids
{
    internal sealed class Entry
    {
        public string Kind;
        public string Name;
        public string Id;
        public int? Count;
        public int? Quality;
        public bool Pickable;
        public Button Button;
        public Component Cell;
        public string Grid;
        public string Screen;
        public string Note;
        public Action PickAction;
        public string PickVia;

        public bool Selected => Button != null && EventSystem.current != null && EventSystem.current.currentSelectedGameObject == Button.gameObject;
    }

    private static readonly string[] Kinds = ["item", "recipe", "station", "seasoning", "slot"];

    internal static int? Quality(Item item)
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

    internal static string ItemName(ItemType type) => type == null ? null : Inventories.ItemName(type) ?? type.name;

    private static string Localized(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        string text = Quests.Localize(key);
        return string.IsNullOrEmpty(text) || text == key ? null : text;
    }

    /// <summary>Why a recipe cannot be cooked, as the game decides it (CookingManager.PlayerCanCookRecipe).</summary>
    private static string Missing(ItemType recipe)
    {
        try
        {
            List<ItemType> items = new();
            List<Trait> traits = new();
            CookingManager.PlayerCanCookRecipe(recipe, in items, in traits);
            List<string> missing = items.Select(ItemName).Concat(traits.Select(t => "any " + (Localized(t.DisplayNameKey) ?? t.EditorName))).ToList();
            bool full = Singleton<InventoryManager>.Instance.Backpack.EmptyStacks == 0 && Singleton<InventoryManager>.Instance.Pantry.EmptyStacks == 0;
            return (missing.Count > 0 ? "missing: " + string.Join(", ", missing) : "cannot be cooked") + (full ? "; the backpack and pantry are full" : "");
        }
        catch (Exception e)
        {
            return "cannot be cooked (" + e.GetType().Name + ")";
        }
    }

    private static string GridName(Component cell)
    {
        Component grid = (Component)cell.GetComponentInParent<InventoryGrid>() ?? cell.GetComponentInParent<UIItemGrid>();
        return grid != null ? grid.name : null;
    }

    private static string ScreenName(Component cell)
    {
        GameStateUI screen = cell.GetComponentInParent<GameStateUI>();
        return screen != null ? screen.GetType().Name : cell.transform.root.name;
    }

    private static bool Visible(Component c) => c != null && c.gameObject.activeInHierarchy && (c is not Behaviour b || b.isActiveAndEnabled);

    /// <summary>Every visible grid cell, in hierarchy order within each kind.</summary>
    public static List<Entry> Scan()
    {
        List<Entry> entries = new();

        // Every IGridItem in the game is a GenericUIGridItem (shop cells derive from it); scanning all MonoBehaviours is slow
        foreach (GenericUIGridItem behaviour in Object.FindObjectsOfType<GenericUIGridItem>())
        {
            IGridItem cell = behaviour;
            if (!Visible(behaviour) || !cell.SlotActive || cell.IndexItem == null)
            {
                continue;
            }

            Item top = cell.IndexItem.Count > 0 ? cell.IndexItem.Top : null;
            GenericUIGridItem generic = behaviour;
            Button button = generic.m_Button;
            entries.Add(new Entry
            {
                Kind = "item",
                Name = ItemName(top?.ItemType),
                Id = top?.ItemType != null ? top.ItemType.name : null,
                Count = cell.IndexItem.Count,
                Quality = top != null ? Quality(top) : null,
                Pickable = cell.Pickable && button != null && button.interactable,
                Button = button,
                Cell = behaviour,
                Grid = GridName(behaviour),
                Screen = ScreenName(behaviour),
                PickAction = generic.PickSlot,
                PickVia = "GenericUIGridItem.PickSlot",
            });
        }

        foreach (RecipeUIItem recipe in Object.FindObjectsOfType<RecipeUIItem>().Where(Visible))
        {
            if (recipe.RecipeItem == null || recipe.m_ParentUIScreen == null)
            {
                continue; // the ingredient screen's card shows the recipe being made; it is not a choice
            }

            RecipeAspect aspect = recipe.RecipeItem.GetAspect<RecipeAspect>();
            entries.Add(new Entry
            {
                Kind = "recipe",
                Name = ItemName(aspect?.FinishedProduct) ?? ItemName(recipe.RecipeItem),
                Id = recipe.RecipeItem.name,
                Pickable = recipe.IsValid && recipe.Button != null && recipe.Button.interactable,
                Note = recipe.IsValid ? null : Missing(recipe.RecipeItem),
                Button = recipe.Button,
                Cell = recipe,
                Grid = aspect?.RecipeTrait != null ? Localized(aspect.RecipeTrait.DisplayNameKey) ?? aspect.RecipeTrait.EditorName : null,
                Screen = ScreenName(recipe),
                PickAction = recipe.ConfirmRecipe,
                PickVia = "RecipeUIItem.ConfirmRecipe",
            });
        }

        foreach (PrepAndCookStationSelectUI station in Object.FindObjectsOfType<PrepAndCookStationSelectUI>().Where(Visible))
        {
            CookingStationConfig config = station.m_StationConfig;
            entries.Add(new Entry
            {
                Kind = "station",
                Name = config != null ? Localized(config.DisplayNameKey) ?? station.InteractionType.ToString() : station.InteractionType.ToString(),
                Id = station.InteractionType.ToString(),
                Pickable = station.Button != null && station.Button.interactable,
                Note = config != null && config.SeasoningStation ? "seasoning station" : null,
                Button = station.Button,
                Cell = station,
                Screen = ScreenName(station),
                PickAction = station.OnPick,
                PickVia = "PrepAndCookStationSelectUI.OnPick",
            });
        }

        foreach (CookingStationSeasoningUIItem seasoning in Object.FindObjectsOfType<CookingStationSeasoningUIItem>().Where(Visible))
        {
            Item item = seasoning.SeasoningItem;
            entries.Add(new Entry
            {
                Kind = "seasoning",
                Name = item != null ? ItemName(item.ItemType) : "No seasoning",
                Id = item != null ? item.ItemType.name : "none",
                Quality = item != null ? Quality(item) : null,
                Pickable = seasoning.Button != null && seasoning.Button.interactable,
                Button = seasoning.Button,
                Cell = seasoning,
                Screen = ScreenName(seasoning),
                PickAction = seasoning.OnPick,
                PickVia = "CookingStationSeasoningUIItem.OnPick",
            });
        }

        foreach (IngredientSelectUIItem slot in Object.FindObjectsOfType<IngredientSelectUIItem>().Where(Visible))
        {
            Item chosen = slot.SelectedIngredient;
            string wants = slot.m_IngredientType != null
                ? ItemName(slot.m_IngredientType)
                : slot.m_IngredientCategory != null ? Localized(slot.m_IngredientCategory.DisplayNameKey) ?? slot.m_IngredientCategory.EditorName : null;
            Button button = slot.GetComponentInChildren<Button>();
            entries.Add(new Entry
            {
                Kind = "slot",
                Name = chosen != null ? ItemName(chosen.ItemType) : wants,
                Id = chosen != null ? chosen.ItemType.name : null,
                Quality = chosen != null ? Quality(chosen) : null,
                Pickable = button != null && button.interactable,
                Note = chosen != null ? "filled; wants " + wants : "empty; wants " + wants,
                Button = button,
                Cell = slot,
                Screen = ScreenName(slot),
                PickAction = slot.OnClick,
                PickVia = "IngredientSelectUIItem.OnClick",
            });
        }

        // Screen order within each kind and grid (FindObjectsOfType has no order); ingredient slots in recipe order
        return entries
            .Select((e, i) => (e, i))
            .OrderBy(x => Array.IndexOf(Kinds, x.e.Kind))
            .ThenBy(x => x.e.Grid ?? "")
            .ThenBy(x => x.e.Cell is IngredientSelectUIItem slot && slot.m_Screen != null ? slot.m_Screen.m_IngredientSelectUIItems.IndexOf(slot) : 0)
            // Pooled grids wrap each cell in its own container, so read the order off the screen: rows top-down, then left to right
            .ThenBy(x => -Mathf.Round(x.e.Cell.transform.position.y / 4f))
            .ThenBy(x => Mathf.Round(x.e.Cell.transform.position.x / 4f))
            .ThenBy(x => x.i)
            .Select(x => x.e)
            .ToList();
    }

    // ---- describe ----

    private static IEnumerable<string> Persistent(UnityEventBase e)
    {
        if (e == null)
        {
            yield break;
        }

        for (int i = 0; i < e.GetPersistentEventCount(); i++)
        {
            Object target = e.GetPersistentTarget(i);
            yield return (target != null ? target.GetType().Name : "null") + "." + e.GetPersistentMethodName(i);
        }
    }

    /// <summary>What a cell's button does when clicked or submitted, and what its EventTrigger runs on select/submit: set in the prefab.</summary>
    internal static object Wiring(Entry e)
    {
        if (e.Button == null)
        {
            return new { button = (string)null };
        }

        EventTrigger trigger = e.Button.GetComponent<EventTrigger>();
        return new
        {
            onClick = Persistent(e.Button.onClick).ToList(),
            eventTrigger = trigger?.triggers?.Select(t => new { eventId = t.eventID.ToString(), calls = Persistent(t.callback).ToList() }).ToList(),
            selectHandlers = e.Button.GetComponents<MonoBehaviour>().Where(m => m is ISelectHandler || m is ISubmitHandler).Select(m => m.GetType().Name).ToList(),
            pickedBy = e.PickVia,
        };
    }

    private static object Describe(Entry e, int index) => new
    {
        index,
        kind = e.Kind,
        name = e.Name,
        id = e.Id,
        count = e.Count,
        quality = e.Quality,
        pickable = e.Pickable,
        selected = e.Selected,
        grid = e.Grid,
        screen = e.Screen,
        note = e.Note,
    };

    private static List<Entry> Filter(HttpRequest request, List<Entry> all)
    {
        string kind = request.Str("kind");
        if (kind != null && !Kinds.Contains(kind, StringComparer.OrdinalIgnoreCase))
        {
            throw new ApiException(400, $"kind is one of {string.Join(", ", Kinds)}");
        }

        string grid = request.Str("grid");
        string screen = request.Str("screen");
        return all.Where(e => (kind == null || string.Equals(e.Kind, kind, StringComparison.OrdinalIgnoreCase)) &&
                              (grid == null || (e.Grid ?? "").IndexOf(grid, StringComparison.OrdinalIgnoreCase) >= 0) &&
                              (screen == null || (e.Screen ?? "").IndexOf(screen, StringComparison.OrdinalIgnoreCase) >= 0))
            .ToList();
    }

    public static object Describe(HttpRequest request)
    {
        List<Entry> entries = Filter(request, Scan());
        GameObject selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
        return new
        {
            count = entries.Count,
            cells = entries.Select(Describe).ToList(),
            // One sample per kind is enough: the cells of a grid share a prefab
            wiring = entries.GroupBy(e => e.Kind).ToDictionary(g => g.Key, g => Wiring(g.First())),
            recipeCategory = RecipeCategory(),
            eventSystemSelected = selected != null ? Json.Path(selected.transform) : null,
            gameState = Modals.StateChain().LastOrDefault()?.DebugName,
        };
    }

    private static object RecipeCategory()
    {
        RecipeSelectNavBar bar = Object.FindObjectsOfType<RecipeSelectNavBar>().FirstOrDefault(Visible);
        if (bar == null || bar.m_DisplayTraits == null || bar.m_DisplayTraits.Count == 0)
        {
            return null;
        }

        // The "All" tab's trait is shared with storage, whose name is "All Decorations"; the nav bar labels it with its own key
        string Name(Trait t) => t == bar.m_AllTrait ? Localized("StorageCategory_All.DisplayName") is { } all && !all.Contains("Decoration") ? all : "All"
            : Localized(t.DisplayNameKey) ?? t.EditorName;
        return new
        {
            index = bar.m_NavIndex,
            name = Name(bar.m_DisplayTraits[bar.m_NavIndex]),
            categories = bar.m_DisplayTraits.Select(Name).ToList(),
        };
    }

    // ---- pick ----

    /// <summary>The cells that match {name} (exact, then substring; id too) and {quality}, among the filtered ones.</summary>
    internal static List<Entry> Match(List<Entry> entries, string name, int? quality)
    {
        IEnumerable<Entry> pool = entries.Where(e => quality == null || e.Quality == quality);
        if (string.IsNullOrEmpty(name))
        {
            return pool.ToList();
        }

        List<Entry> exact = pool.Where(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase) ||
                                            string.Equals(e.Id, name, StringComparison.OrdinalIgnoreCase)).ToList();
        return exact.Count > 0
            ? exact
            : pool.Where(e => (e.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                              (e.Id ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
    }

    /// <summary>Selects the cell through the EventSystem, as gamepad navigation or the mouse would.</summary>
    internal static void Select(Entry e)
    {
        if (e.Button == null || EventSystem.current == null)
        {
            return;
        }

        if (EventSystem.current.currentSelectedGameObject == e.Button.gameObject)
        {
            return;
        }

        // Clear first: some cells only run their select handlers on a change (GenericUIGridItem.SelectButton does the same)
        EventSystem.current.SetSelectedGameObject(null);
        EventSystem.current.SetSelectedGameObject(e.Button.gameObject);
    }

    /// <summary>
    /// POST /grid/pick: select the cell matching {name} ({kind}, {grid}, {screen}, {quality}; {index} among the
    /// matches), wait a frame, then pick it. Recipes in another category are found by cycling categories first.
    /// {select: true} only selects. Answers two frames after the pick with the cell and the game state.
    /// </summary>
    public static IEnumerator Pick(HttpRequest request, Action<HttpResponse> respond)
    {
        string name = request.Str("name");
        int index = request.Int("index", 0);
        int? quality = request.Has("quality") ? request.Int("quality", 0) : null;
        bool selectOnly = request.Bool("select", false);
        bool force = request.Bool("force", false);

        List<Entry> matches = Match(Filter(request, Scan()), name, quality);

        // A recipe in another category: cycle categories as CycleLeft/CycleRight would, until it shows
        if (matches.Count == 0 && name != null && (request.Str("kind") ?? "recipe").Equals("recipe", StringComparison.OrdinalIgnoreCase))
        {
            RecipeSelectNavBar bar = Object.FindObjectsOfType<RecipeSelectNavBar>().FirstOrDefault(Visible);
            int categories = bar != null && bar.m_DisplayTraits != null ? bar.m_DisplayTraits.Count : 0;
            for (int i = 0; i < categories && matches.Count == 0; i++)
            {
                bar.MoveNavRight();
                yield return null;
                yield return null; // the old cards are destroyed at the end of the frame
                matches = Match(Filter(request, Scan()), name, quality);
            }
        }

        if (matches.Count == 0)
        {
            List<Entry> all = Filter(request, Scan());
            respond(HttpResponse.Error(404, $"no grid cell matches '{name}'" + (quality != null ? $" with quality {quality}" : "") +
                                            ". Visible: " + string.Join(", ", all.Take(40).Select(e => $"{e.Kind}:{e.Name ?? e.Id}" + (e.Quality != null ? $"({e.Quality}*)" : "")))));
            yield break;
        }

        if (index < 0 || index >= matches.Count)
        {
            respond(HttpResponse.Error(400, $"index {index} is out of range: {matches.Count} cells match"));
            yield break;
        }

        Entry entry = matches[index];
        if (!entry.Pickable && !force && !selectOnly)
        {
            respond(HttpResponse.Error(409, $"{entry.Kind} '{entry.Name}' is not pickable now" + (entry.Note != null ? $" ({entry.Note})" : "") + "; {force: true} picks anyway"));
            yield break;
        }

        string stateBefore = Modals.StateChain().LastOrDefault()?.DebugName;
        Select(entry);
        yield return null;

        bool selected = entry.Selected;
        if (!selectOnly)
        {
            if (entry.Cell == null)
            {
                respond(HttpResponse.Error(409, "the cell went away after it was selected"));
                yield break;
            }

            try
            {
                entry.PickAction?.Invoke();
            }
            catch (Exception e)
            {
                ControlPlugin.Log.LogError(e);
                respond(HttpResponse.Error(500, $"picking {entry.Kind} '{entry.Name}' threw: {e.Message}"));
                yield break;
            }

            yield return null;
            yield return null;
        }

        respond(HttpResponse.Json(new
        {
            picked = !selectOnly,
            cell = Describe(entry, index),
            matches = matches.Count,
            selectedThroughEventSystem = selected,
            via = selectOnly ? null : entry.PickVia,
            wiring = Wiring(entry),
            gameStateBefore = stateBefore,
            gameState = Modals.StateChain().LastOrDefault()?.DebugName,
        }));
    }
}
