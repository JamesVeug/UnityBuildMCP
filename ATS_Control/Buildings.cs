using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Eremite;
using Eremite.Buildings;
using Eremite.Characters;
using Eremite.Characters.Villagers;
using Eremite.Model;
using Eremite.Services;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// B-11: the settlement's buildings: a list (place, construction, workers, idle, asleep) and one building as its panel shows it
/// (recipes, storage, range, the hearth's fire and hub, each worker's task in the game's words). Placing is B-16's (Construction.cs).
/// </summary>
internal static class BuildingTools
{
    private static readonly Regex Tags = new("<[^>]*>", RegexOptions.Compiled);

    private static string Text(Func<string> text)
    {
        try
        {
            string value = text();
            return value == null || value.Contains("Missing key<") ? null : Regex.Replace(Tags.Replace(value, ""), @"\s+", " ").Trim();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string GoodName(string good) => Text(() => MainController.Settings.GetGood(good).displayName.Text) ?? good;

    private static class MainController
    {
        public static Settings Settings => Eremite.Controller.MainController.Instance.Settings;
    }

    /// <summary>Every building, standing and being built (BuildingsService keeps them apart).</summary>
    private static IEnumerable<Building> All(IGameServices game) =>
        game.BuildingsService.Buildings.Values.Concat(game.BuildingsService.Constructions.Values).Where(b => b != null).Distinct();

    /// <summary>The name the game shows: its display name and its number among its kind ("Woodcutters' Camp #2").</summary>
    private static string ShownName(IGameServices game, Building b)
    {
        string name = Text(() => b.DisplayName) ?? b.ModelName;
        int index = 0;
        try
        {
            index = game.ConstructionService.GetShowIndex(b);
        }
        catch (Exception)
        {
            // not in the construction service's lists (the main storage, a glade event): no number
        }

        return index > 0 ? $"{name} #{index}" : name;
    }

    /// <summary>Goods delivered to a construction site against what it needs.</summary>
    private static object Construction(Building b)
    {
        if (b.IsFinished())
        {
            return null;
        }

        BuildingState state = b.BuildingState;
        LimitedGoodsCollection delivered = state.deliveredGoods;
        Dictionary<string, int> needed = delivered?.limits ?? new Dictionary<string, int>();
        return new
        {
            progress = Json.R(state.buildingProgress),
            builders = state.builders,
            priority = state.constructionPriority,
            goods = needed.Select(n => new
            {
                good = n.Key,
                displayName = GoodName(n.Key),
                needed = n.Value,
                delivered = delivered.goods.TryGetValue(n.Key, out int d) ? d : 0,
            }).ToList(),
            allDelivered = needed.All(n => (delivered.goods.TryGetValue(n.Key, out int d) ? d : 0) >= n.Value),
        };
    }

    // A storage's workplaces are haulers', off until the profile unlocks them (AreWorkplacesActive): its panel shows none then
    internal static bool HasWorkplaces(ProductionBuilding p) => p != null && p.Workplaces != null && p.Workplaces.Length > 0 && p.AreWorkplacesActive;

    private static object WorkersBrief(Building b) => b is ProductionBuilding p && HasWorkplaces(p)
        ? new { working = p.CountWorkers(), places = p.Workplaces.Length }
        : null;

    /// <summary>GET /buildings: every building with its place, construction, workers, idle and asleep.</summary>
    public static object List(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        string filter = request.Str("building");
        List<Building> list = All(game)
            .Where(b => filter == null || b.ModelName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (Text(() => b.DisplayName) ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
            .Where(b => request.Bool("roads", false) || b.BuildingModel.Type != BuildingType.Road)
            .OrderBy(b => b.BuildingModel.category?.order ?? 999).ThenBy(b => b.ModelName).ThenBy(b => b.Id)
            .ToList();
        return new
        {
            count = list.Count,
            roads = request.Bool("roads", false) ? (int?)null : All(game).Count(b => b.BuildingModel.Type == BuildingType.Road),
            note = "field: the building's lowest corner on the grid (map_text draws it); construction: goods delivered against needed, while being built; " +
                   "idle: the game's own flag (every worker idle for 2 s); building_status {id} for its panel",
            buildings = list.Select(b => new
            {
                id = b.Id,
                building = b.ModelName,
                name = ShownName(game, b),
                type = b.BuildingModel.Type.ToString(),
                field = new { x = b.Field.x, y = b.Field.y },
                size = new[] { b.Size.x, b.Size.y },
                rotation = b.Rotation,
                finished = b.IsFinished(),
                construction = Construction(b),
                workers = WorkersBrief(b),
                idle = b is ProductionBuilding p && b.IsFinished() && p.IsIdle ? true : (bool?)null,
                asleep = b.BuildingState.isSleeping ? true : (bool?)null,
            }).ToList(),
        };
    }

    /// <summary>The building a request names: {id}, or {building} (model or display name, or part of one) when only one matches.</summary>
    private static Building Find(IGameServices game, HttpRequest request)
    {
        if (request.Has("id"))
        {
            int id = request.Int("id", 0);
            return All(game).FirstOrDefault(b => b.Id == id) ?? throw new ApiException(404, $"no building with id {id} (buildings_list)");
        }

        string name = request.Str("building") ?? throw new ApiException(400, "give {id} or {building}");
        List<Building> found = All(game).Where(b => string.Equals(b.ModelName, name, StringComparison.OrdinalIgnoreCase) ||
                                                    string.Equals(Text(() => b.DisplayName), name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count == 0)
        {
            found = All(game).Where(b => b.ModelName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         (Text(() => b.DisplayName) ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        }

        return found.Count switch
        {
            1 => found[0],
            0 => throw new ApiException(404, $"no building matches '{name}' (buildings_list)"),
            _ => throw new ApiException(409, $"{found.Count} buildings match '{name}': " + string.Join(", ", found.Select(b => $"{ShownName(game, b)} (id {b.Id})")) + ". Give {id}"),
        };
    }

    /// <summary>A building's recipes as its state holds them (each building type keeps a list named recipes): on or off, limit.</summary>
    private static List<object> Recipes(Building b)
    {
        IEnumerable states = b is IWorkshop workshop ? workshop.Recipes : RecipeStates(b.BuildingState);
        if (states == null)
        {
            return null;
        }

        List<object> list = new();
        foreach (object item in states)
        {
            if (item is not RecipeState state)
            {
                continue;
            }

            RecipeModel model = Text(() => state.model) != null ? MainController.Settings.GetRecipe(state.model) : null;
            string produced = model?.GetProducedGood();
            list.Add(new
            {
                recipe = state.model,
                makes = produced != null ? GoodName(produced) : null,
                stars = model?.grade?.level,
                on = state.active,
                priority = b is IWorkshop || b is GathererHut ? state.prio : (int?)null,
                limit = state is WorkshopRecipeState w && w.limit > 0 ? w.limit : (int?)null,
                limitLocal = state is WorkshopRecipeState w2 && w2.limit > 0 ? w2.isLimitLocal : (bool?)null,
            });
        }

        return list;
    }

    private static IEnumerable RecipeStates(object state)
    {
        FieldInfo field = state?.GetType().GetField("recipes", BindingFlags.Public | BindingFlags.Instance);
        return field?.GetValue(state) as IEnumerable;
    }

    /// <summary>Each workplace: who works there and their task as the worker slot's tooltip says it.</summary>
    internal static List<object> Workers(IGameServices game, ProductionBuilding p)
    {
        if (!HasWorkplaces(p))
        {
            return null;
        }

        List<object> list = new();
        for (int i = 0; i < p.Workplaces.Length; i++)
        {
            int id = p.Workers != null && i < p.Workers.Length ? p.Workers[i] : 0;
            Actor actor = id != 0 ? SafeActor(game, id) : null;
            Villager villager = actor as Villager;
            list.Add(new
            {
                place = i,
                villager = id != 0 ? id : (int?)null,
                race = villager?.Race,
                name = villager != null ? Text(() => villager.state.name) : null,
                task = actor != null ? Text(actor.GetTaskDescription) : null,
                onlyAutomatons = p.Workplaces[i]?.onlyForAutomatons == true ? true : (bool?)null,
            });
        }

        return list;
    }

    private static Actor SafeActor(IGameServices game, int id)
    {
        try
        {
            return game.ActorsService.GetActor(id);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static object Storage(Building b)
    {
        if (b is not ProductionBuilding p || p.ProductionStorage?.Goods == null)
        {
            return null;
        }

        return p.ProductionStorage.Goods.goods.Where(g => g.Value > 0).ToDictionary(g => GoodName(g.Key), g => g.Value);
    }

    private static object Hearth(Hearth hearth)
    {
        if (hearth == null)
        {
            return null;
        }

        HearthState state = hearth.state;
        return new
        {
            fireOn = SafeBool(hearth.IsFireOn),
            fireLow = SafeBool(hearth.IsFireLow),
            burningSecondsLeft = Json.R(state.burningTimeLeft),
            maxBurningSeconds = Json.R(hearth.model.maxBurningTime),
            lastFuel = state.lastFuel.name != null ? GoodName(state.lastFuel.name) : null,
            hubLevel = state.hubIndex + 1,
            range = SafeFloat(hearth.GetRange),
            corruption = state.corruption > 0f ? Json.R(state.corruption) : (float?)null,
        };
    }

    private static bool? SafeBool(Func<bool> f)
    {
        try
        {
            return f();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static float? SafeFloat(Func<float> f)
    {
        try
        {
            return Json.R(f());
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>GET /building: one building as its panel shows it.</summary>
    public static object Status(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Building b = Find(game, request);
        BuildingModel model = b.BuildingModel;
        ProductionBuilding production = b as ProductionBuilding;
        return new
        {
            id = b.Id,
            building = b.ModelName,
            name = ShownName(game, b),
            type = model.Type.ToString(),
            category = Text(() => model.category.displayName.Text),
            description = Text(() => model.Description),
            field = new { x = b.Field.x, y = b.Field.y },
            size = new[] { b.Size.x, b.Size.y },
            rotation = b.Rotation,
            finished = b.IsFinished(),
            construction = Construction(b),
            asleep = b.BuildingState.isSleeping,
            canSleep = SafeBool(b.CanSleep),
            idle = production != null && b.IsFinished() ? production.IsIdle : (bool?)null,
            profession = production != null ? Text(() => model.Profession.displayName.Text) : null,
            workers = production != null ? Workers(game, production) : null,
            recipes = Recipes(b),
            campMode = b is Camp camp ? camp.state.mode.ToString() : null,
            range = model switch
            {
                CampModel c => c.maxDistance,
                GathererHutModel g => g.maxDistance,
                _ => (float?)null,
            },
            storage = Storage(b),
            hearth = Hearth(b as Hearth),
            house = b is House house
                ? new { residents = house.state.residents?.Count, places = SafeInt(house.GetHousingPlaces) }
                : null,
            note = "task: each worker's status as the game's worker slot tooltip says it (why a building stands idle); recipes: on or off and any limit",
        };
    }

    private static int? SafeInt(Func<int> f)
    {
        try
        {
            return f();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// POST /building/open: open a building's panel as a click on it does (GameInputService.Focus: picked, and the camera asked to look
    /// at it), then answer with building_status once the panel has had a few frames to fill.
    /// </summary>
    public static IEnumerator Open(HttpRequest request, Action<HttpResponse> respond)
    {
        HttpResponse error = null;
        try
        {
            IGameServices game = State.RequireGame();
            game.GameInputService.Focus(Find(game, request), pick: true);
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

        for (int i = 0; i < 10; i++)
        {
            yield return null;
        }

        try
        {
            respond(HttpResponse.Json(Status(request)));
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
        }
    }
}
