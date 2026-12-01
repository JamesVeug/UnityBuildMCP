using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Eremite;
using Eremite.Buildings;
using Eremite.Buildings.UI;
using Eremite.Model;
using Eremite.Services;

namespace UnityMcp.Control;

/// <summary>
/// B-19: what a building makes and how much, as its panel's recipe slots set it: a recipe switched on or off (the slot's toggle: the
/// building's own SwitchProductionOf), its priority (the slot's plus and minus, 0 to 3, workshops and gatherers' huts), a workshop
/// recipe's limit (local, or back to the global one: the limit panel's lock) and its ingredients (the ingredients menu: allowed and
/// priority); the recipes popup's global limit for a good; a camp's cutting mode; a building put to sleep or woken (its shortcut).
/// </summary>
internal static class ProductionTools
{
    private static Settings Settings => Eremite.Controller.MainController.Instance.Settings;

    private static Building Find(IGameServices game, HttpRequest request)
    {
        int id = request.Has("id") ? request.Int("id", 0) : throw new ApiException(400, "give {id} (buildings_list)");
        return game.BuildingsService.Buildings.Values.Concat(game.BuildingsService.Constructions.Values).FirstOrDefault(b => b != null && b.Id == id)
               ?? throw new ApiException(404, $"no building with id {id} (buildings_list)");
    }

    /// <summary>A building's recipe states, as its panel lists them (a workshop's, or the state's recipes of a camp, hut, farm, mine...).</summary>
    private static List<RecipeState> States(Building b)
    {
        if (b is IWorkshop workshop)
        {
            return workshop.Recipes.Cast<RecipeState>().ToList();
        }

        FieldInfo field = b.BuildingState?.GetType().GetField("recipes", BindingFlags.Public | BindingFlags.Instance);
        return (field?.GetValue(b.BuildingState) as IEnumerable)?.OfType<RecipeState>().ToList() ?? new List<RecipeState>();
    }

    private static string Produced(RecipeState s)
    {
        try
        {
            return Settings.GetRecipe(s.model)?.GetProducedGood();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The recipe a request names: its model name, or the good it makes (model or display name, or part of one).</summary>
    private static RecipeState Recipe(Building b, string name)
    {
        List<RecipeState> states = States(b);
        if (states.Count == 0)
        {
            throw new ApiException(409, $"{b.ModelName} (id {b.Id}) has no recipes");
        }

        if (name == null)
        {
            return states.Count == 1 ? states[0] : throw new ApiException(400, "give {recipe}: " + string.Join(", ", states.Select(s => $"{s.model} ({Produced(s)})")));
        }

        List<RecipeState> found = states.Where(s => string.Equals(s.model, name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count == 0)
        {
            found = states.Where(s => Produced(s) is { } good && (good.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                                  (Settings.GetGood(good).displayName.Text ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
        }

        if (found.Count == 0)
        {
            found = states.Where(s => s.model.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        }

        return found.Count == 1 ? found[0] : throw new ApiException(found.Count == 0 ? 404 : 409,
            $"{(found.Count == 0 ? "no" : found.Count.ToString())} recipe of {b.ModelName} matches '{name}': " + string.Join(", ", (found.Count == 0 ? states : found).Select(s => $"{s.model} ({Produced(s)})")));
    }

    /// <summary>The building's own SwitchProductionOf (each kind has one; the recipe slot's toggle calls it).</summary>
    private static void Switch(Building b, RecipeState s)
    {
        MethodInfo method = b.GetType().GetMethod("SwitchProductionOf", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(RecipeState) }, null)
                            ?? throw new ApiException(409, $"{b.ModelName} has no recipe toggle");
        method.Invoke(b, new object[] { s });
    }

    // The panels with a priority on their recipe slots: the workshop's and the gatherers' hut's
    private static bool HasPriority(Building b) => b is IWorkshop || b is GathererHut;

    private static object Describe(Building b, RecipeState s) => new
    {
        recipe = s.model,
        makes = Produced(s),
        on = s.active,
        priority = HasPriority(b) ? s.prio : (int?)null,
        limit = s is WorkshopRecipeState w ? w.limit : (int?)null,
        limitLocal = s is WorkshopRecipeState w2 ? w2.isLimitLocal : (bool?)null,
        ingredients = s is WorkshopRecipeState w3 && w3.ingredients != null
            ? w3.ingredients.Select((set, i) => new
            {
                slot = i,
                goods = set.Select(g => new { good = g.good.name, amount = g.good.amount, allowed = g.allowed, priority = g.priority > 0 ? g.priority : (int?)null }).ToList(),
            }).ToList()
            : null,
    };

    /// <summary>
    /// POST /recipe/set: building {id}'s {recipe}: {on}, {priority} (0 to 3), {limit} (a workshop's: 0 is none; set as a local limit) or
    /// {global_limit: true} (the lock back to the global limit), {ingredient} (a good in its slots) with {allowed} and/or {ingredient_priority} (0 to 3).
    /// The priority and an ingredient's allowed go through the building's panel as a player's clicks do (the recipe slot's plus and minus,
    /// the slot's ingredients menu): the panel is opened the game's way (the building picked) and closed again after, so code that hooks
    /// those clicks (the multiplayer mod's guest) sees them. Answers once the panel has been closed.
    /// </summary>
    public static IEnumerator Set(HttpRequest request, Action<HttpResponse> respond)
    {
        IGameServices game = null;
        Building b = null;
        RecipeState s = null;
        List<string> done = new();
        int? priority = null;
        IngredientState toggle = null;
        HttpResponse error = null;
        try
        {
            game = State.RequireGame();
            Profiles.RequireTestProfile(request, "changing a recipe");
            ConstructionTools.RequireInput();
            b = Find(game, request);
            s = Recipe(b, request.Str("recipe"));
            SetAtOnce(game, request, b, s, done, out priority, out toggle);
        }
        catch (ApiException e)
        {
            error = HttpResponse.Error(e.Status, e.Message);
        }

        if (error != null)
        {
            respond(error);
            yield break;
        }

        if (priority != null || toggle != null)
        {
            // The building's panel, as a click on the building opens it (picked; the camera stays where it is)
            IMapObject before = game.GameInputService.PickedObject.Value;
            bool opened = !ReferenceEquals(before, b);
            if (opened)
            {
                game.GameInputService.Pick(b);
            }

            // Its recipe slots are set up as it shows
            for (int i = 0; i < 10; i++)
            {
                yield return null;
            }

            try
            {
                if (priority != null)
                {
                    PressPriority(s, priority.Value, done);
                }

                if (toggle != null)
                {
                    ClickIngredient(toggle, done);
                }
            }
            catch (ApiException e)
            {
                error = HttpResponse.Error(e.Status, e.Message + (done.Count > 0 ? " (done before: " + string.Join(", ", done) + ")" : ""));
            }

            for (int i = 0; i < 3; i++)
            {
                yield return null;
            }

            if (opened && game.GameInputService != null)
            {
                game.GameInputService.Pick(before is { Destroyed: false } ? before : null);
            }

            if (error != null)
            {
                respond(error);
                yield break;
            }
        }

        try
        {
            respond(HttpResponse.Json(new { id = b.Id, building = b.ModelName, done, recipe = Describe(b, s), recipes = States(b).Select(r => Describe(b, r)).ToList() }));
        }
        catch (Exception e)
        {
            respond(HttpResponse.Error(500, e.Message));
        }
    }

    /// <summary>
    /// The parts of /recipe/set that go through a method of the building or the service (the toggle, the limits) or have no click of their
    /// own the harness can make (an ingredient's priority needs the modifier key held: written as the menu's click writes it). The priority
    /// and an ingredient's allowed that need changing are handed back for the panel's clicks.
    /// </summary>
    private static void SetAtOnce(IGameServices game, HttpRequest request, Building b, RecipeState s, List<string> done, out int? priority, out IngredientState toggle)
    {
        priority = null;
        toggle = null;
        if (request.Has("on") && request.Bool("on", true) != s.active)
        {
            Switch(b, s);
            done.Add(s.active ? "switched on" : "switched off");
        }

        if (request.Has("priority"))
        {
            if (!HasPriority(b))
            {
                throw new ApiException(409, $"{b.ModelName}'s panel has no recipe priority");
            }

            int prio = Math.Max(0, Math.Min(3, request.Int("priority", 0)));
            if (prio == s.prio)
            {
                done.Add($"priority {prio} already");
            }
            else
            {
                priority = prio;
            }
        }

        if (request.Has("limit") || request.Bool("global_limit", false))
        {
            if (s is not WorkshopRecipeState w || b is not IWorkshop workshop)
            {
                throw new ApiException(409, $"{b.ModelName}'s recipes have no limit (workshops only)");
            }

            if (MainControllerTutorial.IsFirstTutorial(game))
            {
                throw new ApiException(409, "the first tutorial hides the limit panel (WorkshopRecipeLimitPanel.CheckForTutorial)");
            }

            if (request.Bool("global_limit", false))
            {
                w.isLimitLocal = false;
                workshop.ChangeLimitFor(w, game.WorkshopsService.GetGlobalLimitFor(Settings.GetWorkshopRecipe(w.model)), isLocalChange: false);
                done.Add($"global limit ({w.limit})");
            }
            else
            {
                int limit = Math.Max(0, Math.Min(Settings.maxProductionLimit, request.Int("limit", 0)));
                workshop.ChangeLimitFor(w, limit, isLocalChange: true);
                done.Add(limit == 0 ? "no limit" : $"limit {limit}");
            }
        }

        if (request.Has("ingredient"))
        {
            if (s is not WorkshopRecipeState w)
            {
                throw new ApiException(409, $"{b.ModelName}'s recipes have no ingredient choices (workshops only)");
            }

            string name = request.Str("ingredient");
            IngredientState ing = w.ingredients.SelectMany(set => set).FirstOrDefault(i => string.Equals(i.good.name, name, StringComparison.OrdinalIgnoreCase) ||
                                                                                      string.Equals(Settings.GetGood(i.good.name).displayName.Text, name, StringComparison.OrdinalIgnoreCase))
                                  ?? w.ingredients.SelectMany(set => set).FirstOrDefault(i => i.good.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                                  ?? throw new ApiException(404, $"{w.model} takes no '{name}': " + string.Join(", ", w.ingredients.SelectMany(set => set).Select(i => i.good.name)));
            if (request.Has("ingredient_priority"))
            {
                // The ingredients menu's click with the modifier held: the priority steps 0..3 and the good is allowed. The harness cannot
                // hold the key, so this is written as that click writes it (code hooking the click does not see it)
                ing.priority = Math.Max(0, Math.Min(3, request.Int("ingredient_priority", 0)));
                ing.allowed = true;
                done.Add($"{ing.good.name} priority {ing.priority}");
            }

            if (request.Has("allowed") && request.Bool("allowed", true) != ing.allowed)
            {
                toggle = ing;
            }
        }
    }

    /// <summary>The open panel's priority control for this recipe (a workshop's or a gatherers' hut's), pressed plus or minus once per step.</summary>
    private static void PressPriority(RecipeState s, int target, List<string> done)
    {
        int steps = target - s.prio;
        WorkshopRecipePrioPanel workshopPanel = UnityEngine.Object.FindObjectsOfType<WorkshopRecipePrioPanel>().FirstOrDefault(p => ReferenceEquals(p.state, s));
        RecipePrioPanel hutPanel = workshopPanel == null ? UnityEngine.Object.FindObjectsOfType<RecipePrioPanel>().FirstOrDefault(p => ReferenceEquals(p.state, s)) : null;
        if (workshopPanel == null && hutPanel == null)
        {
            throw new ApiException(409, "the building's panel did not show a priority for that recipe");
        }

        for (int i = 0; i < Math.Abs(steps); i++)
        {
            if (workshopPanel != null)
            {
                if (steps > 0) workshopPanel.OnPlusClicked(); else workshopPanel.OnMinusClicked();
            }
            else
            {
                if (steps > 0) hutPanel.OnPlusClicked(); else hutPanel.OnMinusClicked();
            }
        }

        done.Add($"priority {target}: {(steps > 0 ? "plus" : "minus")} pressed {Math.Abs(steps)} time(s)");
    }

    /// <summary>
    /// The recipe slot's ingredient button for the set holding this good (it opens the ingredients menu with the slot's own callback), then
    /// the good's click in that menu (allowed switches; the slot then returns a good no recipe uses to storage when the player's option
    /// says so), then the menu closed as a click beside it closes it.
    /// </summary>
    private static void ClickIngredient(IngredientState ing, List<string> done)
    {
        Eremite.View.HUD.IngredientSlot slot = UnityEngine.Object.FindObjectsOfType<Eremite.View.HUD.IngredientSlot>()
                                                   .FirstOrDefault(x => x.state != null && x.state.Contains(ing))
                                               ?? throw new ApiException(409, "the building's panel did not show an ingredient button for " + ing.good.name);
        bool before = ing.allowed;
        slot.OnClick();
        Eremite.View.HUD.IngredientsMenu menu = MB.TooltipsService.Get<Eremite.View.HUD.IngredientsMenu>()
                                                ?? throw new ApiException(409, "the ingredients menu did not open");
        menu.OnIngredientClicked(ing);
        menu.Hide();
        done.Add($"{ing.good.name} clicked in the ingredients menu ({(before ? "allowed" : "not allowed")} before)");
    }

    private static bool UsedByActiveRecipe(IWorkshop workshop, string good) =>
        workshop.Recipes.Any(r => r.active && r.ingredients.Any(set => set.Any(i => i.allowed && i.good.name == good)));

    private static class MainControllerTutorial
    {
        public static bool IsFirstTutorial(IGameServices game) =>
            Eremite.Controller.MetaController.Instance.MetaServices.TutorialService.IsFirstTutorial(game.BiomeService.CurrentBiome);
    }

    /// <summary>
    /// POST /recipe/global_limit: the recipes popup's global limit for a {good} ({limit}, 0 is none): every workshop recipe making it that
    /// follows the global limit takes it, then the workshops service keeps it (GlobalRecipeSlot's change).
    /// </summary>
    public static object GlobalLimit(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Profiles.RequireTestProfile(request, "changing a global limit");
        ConstructionTools.RequireInput();
        GoodModel good = Data.FindGood(request.Str("good") ?? throw new ApiException(400, "give {good} and {limit}"));
        int limit = Math.Max(0, Math.Min(Settings.maxProductionLimit, request.Int("limit", 0)));
        List<object> followed = new();
        foreach (Building b in game.BuildingsService.Buildings.Values.Where(x => x is IWorkshop))
        {
            IWorkshop workshop = (IWorkshop)b;
            foreach (WorkshopRecipeState w in workshop.Recipes.Where(r => !r.isLimitLocal && Produced(r) == good.Name))
            {
                workshop.ChangeLimitFor(w, limit, isLocalChange: false);
                followed.Add(new { id = b.Id, building = b.ModelName, recipe = w.model });
            }
        }

        game.WorkshopsService.SetGlobalLimitFor(good.Name, limit);
        return new { good = good.Name, limit = game.WorkshopsService.GetGlobalLimitFor(good.Name), followed, note = "recipes with a local limit keep theirs" };
    }

    /// <summary>POST /camp/mode: a camp's cutting mode as its panel's toggles ({mode}: None, OnlyMarked, NoGlades, NoGladesAndOnlyMarked, OnlyMarkedGlades); {all: true} for every camp, as with the modifier key.</summary>
    public static object CampMode(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Profiles.RequireTestProfile(request, "changing a camp's mode");
        ConstructionTools.RequireInput();
        Building b = Find(game, request);
        if (b is not Camp camp)
        {
            throw new ApiException(409, $"{b.ModelName} is not a camp");
        }

        string name = request.Str("mode") ?? throw new ApiException(400, "give {mode}: " + string.Join(", ", Enum.GetNames(typeof(CampMode))));
        if (!Enum.TryParse(name, true, out CampMode mode))
        {
            throw new ApiException(400, $"mode '{name}': " + string.Join(", ", Enum.GetNames(typeof(CampMode))));
        }

        camp.SetMode(mode);
        if (request.Bool("all", false))
        {
            foreach (Camp other in game.BuildingsService.Camps.Values.Where(c => c != camp))
            {
                other.SetMode(camp.state.mode);
            }
        }

        return new { camps = game.BuildingsService.Camps.Values.Select(c => new { id = c.Id, mode = c.state.mode.ToString() }).ToList() };
    }

    /// <summary>POST /building/sleep: a building put to sleep or woken ({sleep}), as its shortcut does (BuildingsInputController.TryToSleep); refused where CanSleep says no.</summary>
    public static object Sleep(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Profiles.RequireTestProfile(request, "putting a building to sleep");
        ConstructionTools.RequireInput();
        Building b = Find(game, request);
        if (!b.CanSleep())
        {
            throw new ApiException(409, $"{b.ModelName} (id {b.Id}) cannot sleep (CanSleep)");
        }

        bool sleep = request.Bool("sleep", !b.IsSleeping.Value);
        if (sleep != b.IsSleeping.Value)
        {
            if (sleep)
            {
                b.Sleep();
            }
            else
            {
                b.WakeUp();
            }
        }

        return new { id = b.Id, building = b.ModelName, asleep = b.IsSleeping.Value, note = "a sleeping building's workers are freed and it stops; waking it does not bring them back (workers_assign)" };
    }
}
