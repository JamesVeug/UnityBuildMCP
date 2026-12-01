using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Cysharp.Threading.Tasks;
using Eremite;
using Eremite.Buildings;
using Eremite.MapObjects;
using Eremite.Model;
using Eremite.Services;
using Eremite.View;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// B-16: building as the build menu does. What it offers now (its categories' slots: unlocked, in the shop, below the limit), a
/// building placed at a field through the game's own placing code (the request's plan, its placing events, CanBePlaced, then the
/// game's ManualPlacingFinished), the nearest fields where it fits (a plan moved over them, as the pointer moves it), a building
/// removed as the destruction mode removes it (its question answered with its own Confirm), and a site's construction priority.
/// </summary>
internal static class ConstructionTools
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

    private static Settings Settings => Eremite.Controller.MainController.Instance.Settings;

    private static string GoodName(string good) => Text(() => Settings.GetGood(good).displayName.Text) ?? good;

    /// <summary>The build menu's categories show only these (BuildingsPanel.ShouldShow), and in each the shop's buildings (BuildingsSmallListTooltip).</summary>
    private static bool InMenu(IGameServices game, BuildingModel m) =>
        m != null && m.category != null && (m.category.isOnHUD || (m.category.isDebugOnHUD && DebugModes.Construction)) && game.ConstructionService.ShouldShowInShop(m);

    private static IEnumerable<BuildingModel> Menu(IGameServices game) => game.GameContentService.Buildings.Value.Where(m => InMenu(game, m));

    /// <summary>The build-menu building a request names; one the menu does not offer is refused with why.</summary>
    private static BuildingModel MenuModel(IGameServices game, string name)
    {
        if (name == null)
        {
            throw new ApiException(400, "give {building}: its model or display name (build_options)");
        }

        BuildingModel model = Data.FindBuilding(name);
        if (!game.GameContentService.IsUnlocked(model))
        {
            throw new ApiException(409, $"{model.Name} is not unlocked in this settlement: the build menu does not offer it (build_options)");
        }

        if (!InMenu(game, model))
        {
            throw new ApiException(409, $"{model.Name} is not in the build menu (a road or farm field has its own tool; others come from the game itself)");
        }

        return model;
    }

    private static List<object> Cost(IGameServices game, BuildingModel model) => game.ConstructionService.GetConstructionCostFor(model)
        .Select(g => (object)new { good = g.name, displayName = GoodName(g.name), amount = g.amount, inStorage = game.StorageService.Main.GetAmount(g.name) })
        .ToList();

    private static bool Affordable(IGameServices game, BuildingModel model) =>
        game.ConstructionService.GetConstructionCostFor(model).All(g => game.StorageService.Main.GetAmount(g.name) >= g.amount);

    /// <summary>Why a tutorial script would refuse the act: it holds the input (the build menu cannot be clicked meanwhile).</summary>
    internal static void RequireInput()
    {
        string holder = Tutorial.InputHeldBy();
        if (holder != null)
        {
            throw new ApiException(409, $"the tutorial holds the input ({holder}): pass its gate first (tutorial_status, tutorial_continue)");
        }
    }

    // ---- build_options ----

    /// <summary>GET /build/options: what the build menu offers now, by category, with cost, size, limit and whether it can be picked.</summary>
    public static object Options(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        string category = request.Str("category");
        List<BuildingModel> list = Menu(game)
            .Where(m => category == null || m.category.Name.IndexOf(category, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (Text(() => m.category.displayName.Text) ?? "").IndexOf(category, StringComparison.OrdinalIgnoreCase) >= 0)
            .ToList();
        return new
        {
            count = list.Count,
            note = "the build menu's slots: canBuild false is a dimmed slot (blocked says why). A site is placed whatever the storage holds and waits for its " +
                   "goods (affordable: the main storage has them now). size is [x, y] at rotation 0; rotation 1 and 3 swap them. build_place {building, x, y}",
            categories = list.GroupBy(m => m.category).OrderBy(g => g.Key.order).Select(g => new
            {
                category = g.Key.Name,
                displayName = Text(() => g.Key.displayName.Text),
                buildings = g.Select(m => new
                {
                    building = m.Name,
                    displayName = Text(() => m.displayName.Text),
                    size = new[] { m.size.x, m.size.y },
                    cost = Cost(game, m),
                    affordable = Affordable(game, m),
                    built = game.BuildingsService.GetBuildingAmount(m),
                    limit = m.maxAmount > 0 ? m.maxAmount : (int?)null,
                    canBuild = game.ConstructionService.CanConstruct(m),
                    blocked = game.ConstructionService.CanConstruct(m) ? null : Text(m.GetConstructionBlockDesc),
                    placedOn = PlacedOn(m),
                    isNew = game.GameContentService.NewBuildings.Contains(m) ? true : (bool?)null,
                }).ToList(),
            }).ToList(),
        };
    }

    /// <summary>A building that fits only on something: a mine on its ore, an extractor on a spring.</summary>
    private static string PlacedOn(BuildingModel m) => m switch
    {
        MineModel => "ore it can mine (map_resources)",
        ExtractorModel => "a spring (map_resources)",
        _ => null,
    };

    // ---- placing ----

    private static int Rotation(IGameServices game, HttpRequest request, BuildingModel model)
    {
        if (request.Has("rotation"))
        {
            return ((request.Int("rotation", 0) % 4) + 4) % 4;
        }

        // The game starts a plan at the rotation last placed for that building (ConstructionService.GetDefaultRotationFor)
        return game.ConstructionService is ConstructionService service && service.lastRotations.TryGetValue(model.Name, out int last) ? last : 0;
    }

    /// <summary>A plan of the building, as the build menu's request makes one (not yet on the grid), with its placing begun.</summary>
    private static Building Plan(IGameServices game, BuildingModel model, int rotation)
    {
        Building building = new BuildingCreator().CreateBuilding(model, rotation);
        building.SetInitialRotation(rotation, isMirrored: false);
        // What StartPlacing does before following the pointer: an extractor lifts the springs off the grid to stand on them
        building.OnPlacingStarted();
        building.FirePlacingEvents();
        return building;
    }

    private static void MoveTo(Building plan, Vector2Int field)
    {
        plan.transform.position = field.ToWorld();
        plan.SetPosition(plan.transform.position);
    }

    private static bool Fits(IGameServices game, Building plan, Vector2Int field)
    {
        MoveTo(plan, field);
        return game.ConstructionService.InBounds(plan, field) && plan.CanBePlaced();
    }

    /// <summary>A plan given up, as the request's own cancel does.</summary>
    private static void Cancel(Building plan)
    {
        plan.OnPlacingCanceled();
        plan.FirePlacingCanceledEvents();
        plan.Remove(refund: false);
    }

    /// <summary>What stands on or blocks each field of the footprint, for a refusal the agent can act on.</summary>
    private static List<string> WhyNot(IGameServices game, Building plan, Vector2Int field)
    {
        List<string> why = new();
        Vector2Int size = plan.Size;
        for (int i = 0; i < size.x; i++)
        {
            for (int j = 0; j < size.y; j++)
            {
                Vector2Int p = new(field.x + i, field.y + j);
                if (!((IMapObject)plan).BlocksField(i, j, plan.Rotation, plan.IsMirrored))
                {
                    continue;
                }

                if (!game.MapService.InBounds(p.x, p.y))
                {
                    why.Add($"{p.x},{p.y} off the map");
                    continue;
                }

                Field f = game.MapService.GetField(p);
                if (game.GladesService.IsGlade(p))
                {
                    why.Add($"{p.x},{p.y} under the fog (an undiscovered glade)");
                }
                else if (!game.MapService.IsFieldEmpty(p))
                {
                    why.Add($"{p.x},{p.y} taken by {Occupant(game.MapService.GetObjectOn(p))}");
                }
                else if (!plan.BuildingModel.allowedTerrains.Contains(f.Type))
                {
                    why.Add($"{p.x},{p.y} is {f.Type}, not allowed");
                }
                else if (!plan.CanBePlacedOn(f))
                {
                    why.Add(PlacedOn(plan.BuildingModel) is { } on ? $"it must stand on {on}" : $"{p.x},{p.y} refused by the game");
                }
            }
        }

        return why.Distinct().Take(12).ToList();
    }

    private static string Occupant(IMapObject o) => o switch
    {
        Building b => $"{Text(() => b.DisplayName) ?? b.ModelName} (id {b.Id})",
        NaturalResource r => $"a tree ({Text(() => r.Model.displayName.Text) ?? r.Model.Name})",
        null => "something",
        _ => o.GetType().Name,
    };

    private static Vector2Int RequireField(HttpRequest request)
    {
        if (!request.Has("x") || !request.Has("y"))
        {
            throw new ApiException(400, "give {x, y}: the field of the building's lowest corner (build_find_spot finds one)");
        }

        return new Vector2Int(request.Int("x", 0), request.Int("y", 0));
    }

    /// <summary>
    /// POST /build/place: a build-menu building placed at a field as the menu's request places it once the world is clicked: the plan
    /// made and its placing begun (its events, an extractor's springs), moved to the field, CanBePlaced (the game's own check: grid,
    /// fog, terrain, ore or spring), then the game's ManualPlacingFinished makes it a construction site. Refused with the menu's reason.
    /// </summary>
    public static object Place(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Profiles.RequireTestProfile(request, "placing a building");
        RequireInput();
        BuildingModel model = MenuModel(game, request.Str("building"));
        if (model is RoadModel || model is FarmfieldModel)
        {
            throw new ApiException(409, $"{model.Name} is laid along a line or around a farm: road_place / field_place (B-17)");
        }

        if (!game.ConstructionService.CanConstruct(model))
        {
            throw new ApiException(409, $"{model.Name}: {Text(model.GetConstructionBlockDesc) ?? "the build menu's slot is dimmed"}");
        }

        Vector2Int field = RequireField(request);
        int rotation = Rotation(game, request, model);
        Building plan = Plan(game, model, rotation);
        if (!Fits(game, plan, field))
        {
            List<string> why = WhyNot(game, plan, field);
            Cancel(plan);
            throw new ApiException(409, $"{model.Name} does not fit at {field.x},{field.y} with rotation {rotation}: " +
                                        (why.Count > 0 ? string.Join("; ", why) : "the game's CanBePlaced refused it") + " (build_find_spot)");
        }

        string housing = plan is House && !InHearthRange(game, plan)
            ? "a house outside every lit hearth's range shelters nobody (the game allows it): build_find_spot lists houses' spots in range"
            : null;
        plan.ManualPlacingFinished();
        return new
        {
            placed = plan.Id,
            warning = housing,
            building = model.Name,
            name = Text(() => plan.DisplayName),
            field = new { x = plan.Field.x, y = plan.Field.y },
            rotation = plan.Rotation,
            size = new[] { plan.Size.x, plan.Size.y },
            cost = Cost(game, model),
            note = "a construction site: builders bring its goods from storage and build it (buildings_list shows its progress, events logs it finished)",
        };
    }

    // ---- build_move ----

    /// <summary>
    /// POST /build/move: building {id} moved to the field {x, y} ({rotation}, default its own) as the game's mover moves it once the
    /// world is clicked: the move paid for and the original lifted, a copy planned and moved to the field, CanBePlaced (the game's own
    /// check), then the mover's own finish: the original set on its new field with the copy's rotation, its workers sent back to work,
    /// a site's construction reset where the game resets it. Refused with the reason when it does not fit (the move cancelled and
    /// refunded as the game's cancel does).
    /// </summary>
    public static object Move(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Profiles.RequireTestProfile(request, "moving a building");
        RequireInput();
        int id = request.Int("id", 0);
        if (!game.BuildingsService.Buildings.TryGetValue(id, out Building building))
        {
            throw new ApiException(400, $"no building {id} (buildings_list)");
        }

        if (!game.ConstructionService.CanBeMoved(building))
        {
            throw new ApiException(409, $"{building.ModelName} {id} cannot be moved (its panel has no move button)");
        }

        if (!game.ConstructionService.CanAffordMove(building))
        {
            throw new ApiException(409, $"{building.ModelName} {id}: the storage lacks the moving cost");
        }

        if (game.ModeService.BuildingMovingMode.Value)
        {
            throw new ApiException(409, "a building is being moved already");
        }

        Vector2Int field = RequireField(request);
        Vector2Int from = building.Field;
        int rotation = request.Has("rotation") ? ((request.Int("rotation", 0) % 4) + 4) % 4 : building.Rotation;

        // BuildingMover.MoveBuilding without its placing loop, which follows the pointer until the world is clicked
        BuildingMover mover = new BuildingMover();
        mover.PayForMoving(building);
        mover.PrepareOriginal(building);
        mover.PrepareCopy();
        mover.PrepareMode();
        mover.PrepareForDestruction();
        mover.PlayMoveStartedSound();
        mover.DispatchStartEvent();

        // What the copy's StartPlacing does before following the pointer, then the pointer on the field
        Building copy = mover.copy;
        copy.SetInitialRotation(rotation, building.IsMirrored);
        copy.OnPlacingStarted();
        copy.FirePlacingEvents();
        if (!Fits(game, copy, field))
        {
            List<string> why = WhyNot(game, copy, field);
            copy.OnPlacingCanceled();
            copy.FirePlacingCanceledEvents();
            // The mode's end is the game's cancel: the move refunded, the original back where it was
            game.ModeService.MoveBuildingButtonClicked();
            throw new ApiException(409, $"{building.ModelName} {id} does not fit at {field.x},{field.y} with rotation {rotation}: " +
                                        (why.Count > 0 ? string.Join("; ", why) : "the game's CanBePlaced refused it") + " (build_find_spot)");
        }

        // BuildingMover.Move once the copy is placed
        mover.completed = true;
        mover.MoveOriginalToNewLocation();
        mover.PlayMoveFinishedSound();
        mover.DispatchFinishedEvent();
        mover.ResetConstruction();
        mover.EndMode();
        mover.Dispose();
        return new
        {
            moved = id,
            building = building.ModelName,
            from = new { x = from.x, y = from.y },
            field = new { x = building.Field.x, y = building.Field.y },
            rotation = building.Rotation,
            finished = building.BuildingState.finished,
        };
    }

    // ---- build_find_spot ----

    /// <summary>The point a search is around: {x, y}, or {near} (a building id or name), else the main hearth.</summary>
    private static Vector2 Around(IGameServices game, HttpRequest request, out string what)
    {
        if (request.Has("near_x") && request.Has("near_y"))
        {
            what = $"field {request.Int("near_x", 0)},{request.Int("near_y", 0)}";
            return new Vector2(request.Int("near_x", 0) + 0.5f, request.Int("near_y", 0) + 0.5f);
        }

        Building b;
        string near = request.Str("near");
        if (near == null)
        {
            b = game.BuildingsService.GetMainHearth();
        }
        else if (int.TryParse(near, out int id))
        {
            b = game.BuildingsService.Buildings.Values.Concat(game.BuildingsService.Constructions.Values).FirstOrDefault(x => x != null && x.Id == id)
                ?? throw new ApiException(404, $"no building with id {id}");
        }
        else
        {
            List<Building> found = game.BuildingsService.Buildings.Values.Where(x => x != null && (x.ModelName.IndexOf(near, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                                                                  (Text(() => x.DisplayName) ?? "").IndexOf(near, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            b = found.Count > 0 ? found[0] : throw new ApiException(404, $"no building named '{near}' (buildings_list)");
        }

        what = $"{Text(() => b.DisplayName) ?? b.ModelName} (id {b.Id})";
        return new Vector2(b.Field.x + b.Size.x / 2f, b.Field.y + b.Size.y / 2f);
    }

    private static bool NextToRoad(IGameServices game, Vector2Int field, Vector2Int size)
    {
        for (int i = -1; i <= size.x; i++)
        {
            for (int j = -1; j <= size.y; j++)
            {
                bool edge = i == -1 || j == -1 || i == size.x || j == size.y;
                bool corner = (i == -1 || i == size.x) && (j == -1 || j == size.y);
                if (edge && !corner && game.MapService.InBounds(field.x + i, field.y + j) && game.MapService.GetObjectOn(field.x + i, field.y + j) is Road)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Whether a building where it stands is within a finished, lit hearth's range (HousingService.IsInHearthRange's test).</summary>
    private static bool InHearthRange(IGameServices game, Building building) =>
        game.BuildingsService.Hearths.Values.Any(h => h.IsFinished() && h.IsFireOn() && h.IsInRange(building));

    /// <summary>
    /// GET /build/find_spot: the nearest fields where a building fits, found as the pointer finds them: one plan of it moved over the
    /// fields around a point with the game's CanBePlaced at each, then given up as the request's cancel does.
    /// </summary>
    public static object FindSpot(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        BuildingModel model = MenuModel(game, request.Str("building"));
        Vector2 center = Around(game, request, out string around);
        int radius = Math.Max(1, Math.Min(request.Int("radius", 12), 40));
        int count = Math.Max(1, Math.Min(request.Int("count", 5), 30));
        bool roadOnly = request.Bool("next_to_road", false);
        bool anyRange = request.Bool("out_of_hearth_range", false);
        int[] rotations = request.Has("rotation") ? new[] { ((request.Int("rotation", 0) % 4) + 4) % 4 } : new[] { 0, 1 };
        List<(Vector2Int field, int rotation, Vector2Int size, float distance, bool road)> spots = new();
        Building plan = Plan(game, model, rotations[0]);
        try
        {
            foreach (int rotation in rotations)
            {
                plan.SetInitialRotation(rotation, isMirrored: false);
                Vector2Int size = plan.Size;
                if (rotation == 1 && rotations.Length > 1 && size.x == size.y)
                {
                    continue; // a square building covers the same fields turned
                }

                for (int x = (int)center.x - radius; x <= (int)center.x + radius; x++)
                {
                    for (int y = (int)center.y - radius; y <= (int)center.y + radius; y++)
                    {
                        Vector2Int field = new(x, y);
                        float distance = Vector2.Distance(center, new Vector2(x + size.x / 2f, y + size.y / 2f));
                        if (distance > radius || !game.MapService.InBounds(x, y) || !Fits(game, plan, field))
                        {
                            continue;
                        }

                        bool road = NextToRoad(game, field, size);
                        if (plan is House && !anyRange && !InHearthRange(game, plan))
                        {
                            continue; // a house there would shelter nobody
                        }

                        if (!roadOnly || road)
                        {
                            spots.Add((field, rotation, size, distance, road));
                        }
                    }
                }
            }
        }
        finally
        {
            Cancel(plan);
        }

        return new
        {
            building = model.Name,
            around,
            radius,
            found = spots.Count,
            note = "each spot's field is the lowest corner for build_place {building, x, y, rotation}; distance from the point to the building's middle, in fields; " +
                   "nextToRoad: a road touches a side" + (plan is House && !anyRange ? "; a house's spots are within a lit hearth's range only (out_of_hearth_range: true for all)" : ""),
            spots = spots.OrderBy(s => s.distance).Take(count).Select(s => new
            {
                x = s.field.x,
                y = s.field.y,
                rotation = s.rotation,
                size = new[] { s.size.x, s.size.y },
                distance = Json.R(s.distance),
                nextToRoad = s.road,
            }).ToList(),
        };
    }

    // ---- removing and priority ----

    private static Building Find(IGameServices game, HttpRequest request)
    {
        int id = request.Has("id") ? request.Int("id", 0) : throw new ApiException(400, "give {id} (buildings_list)");
        return game.BuildingsService.Buildings.Values.Concat(game.BuildingsService.Constructions.Values).FirstOrDefault(b => b != null && b.Id == id)
               ?? throw new ApiException(404, $"no building with id {id} (buildings_list)");
    }

    /// <summary>The buildings a removal names: {id}, or every one with a field in {x, y, w, h} ({building} filters: "Path" for roads, "Farm Field").</summary>
    private static List<Building> Targets(IGameServices game, HttpRequest request)
    {
        if (request.Has("id"))
        {
            return [Find(game, request)];
        }

        if (!request.Has("x") || !request.Has("y"))
        {
            throw new ApiException(400, "give {id}, or an area {x, y, w, h} with {building} to filter (e.g. Path for roads)");
        }

        RectInt area = new(request.Int("x", 0), request.Int("y", 0), Math.Max(1, request.Int("w", 1)), Math.Max(1, request.Int("h", 1)));
        string filter = request.Str("building");
        return game.BuildingsService.Buildings.Values.Concat(game.BuildingsService.Constructions.Values).Where(b => b != null).Distinct()
            .Where(b => area.Overlaps(new RectInt(b.Field.x, b.Field.y, b.Size.x, b.Size.y)))
            .Where(b => filter == null || b.ModelName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (Text(() => b.DisplayName) ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
            .ToList();
    }

    /// <summary>
    /// POST /build/remove: as the destruction mode's click on each building (Building.Pick then DestroyBuilding): refused if the game would
    /// refuse it (CanBeDestroyed), else the game's own ExecuteManualDestroy, whose question (if it asks one) is answered with its Confirm button.
    /// </summary>
    public static System.Collections.IEnumerator Remove(HttpRequest request, Action<HttpResponse> respond)
    {
        IGameServices game;
        List<Building> targets;
        try
        {
            game = State.RequireGame();
            Profiles.RequireTestProfile(request, "removing a building");
            RequireInput();
            targets = Targets(game, request);
            if (targets.Count == 0)
            {
                throw new ApiException(404, "no building there (buildings_list, map_text)");
            }

            if (targets.Count == 1 && !targets[0].CanBeDestroyed())
            {
                Building b = targets[0];
                throw new ApiException(409, $"{b.ModelName} (id {b.Id}) cannot be removed: " +
                                            (b.BuildingModel.destroyable ? "the game blocks its removal now (IsRemovingBlocked)" : "it is not destroyable"));
            }
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        List<object> removed = new(), refused = new();
        Dictionary<string, int> refund = new();
        foreach (Building building in targets)
        {
            if (building == null || building.IsRemoved.Value)
            {
                continue;
            }

            if (!building.CanBeDestroyed())
            {
                refused.Add(new { id = building.Id, building = building.ModelName, why = building.BuildingModel.destroyable ? "removal blocked now" : "not destroyable" });
                continue;
            }

            float rate = game.EffectsService.GetBuildingRefundRate(building.BuildingModel.baseRefundRate);
            Dictionary<string, int> back = building.ShouldRefundGoodsOnRemoval()
                ? building.BuildingState.deliveredGoods.goods.Where(g => g.Value > 0).ToDictionary(g => g.Key, g => (new Good(g.Key, g.Value) * rate).amount)
                : new Dictionary<string, int>();
            building.ExecuteManualDestroy().Forget();
            bool asked = false;
            if (!building.IsRemoved.Value)
            {
                yield return Session.Confirm(c => asked = c);
                for (int i = 0; i < 3 && !building.IsRemoved.Value; i++)
                {
                    yield return null;
                }
            }

            if (building.IsRemoved.Value)
            {
                removed.Add(new { id = building.Id, building = building.ModelName, questionConfirmed = asked ? true : (bool?)null });
                foreach (KeyValuePair<string, int> g in back)
                {
                    refund[g.Key] = refund.TryGetValue(g.Key, out int n) ? n + g.Value : g.Value;
                }
            }
            else
            {
                refused.Add(new { id = building.Id, building = building.ModelName, why = "still there: the game's removal question did not come or was not confirmed" });
            }
        }

        respond(removed.Count == 0
            ? HttpResponse.Error(409, "nothing removed: " + string.Join("; ", refused.Select(r => r.ToString())))
            : HttpResponse.Json(new
            {
                removed = removed.Count,
                buildings = removed.Count > 40 ? null : removed,
                refused = refused.Count > 0 ? refused : null,
                refund = refund.Select(g => new { good = g.Key, displayName = GoodName(g.Key), amount = g.Value }).ToList(),
            }));
    }

    /// <summary>POST /build/priority: a construction site's priority, as its panel's plus and minus do (-5 to 5); {all: true} for every site of that building, as with the modifier key held.</summary>
    public static object Priority(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Profiles.RequireTestProfile(request, "changing a construction priority");
        Building building = Find(game, request);
        if (building.IsFinished())
        {
            throw new ApiException(409, $"{building.ModelName} (id {building.Id}) is finished: priority is for construction sites");
        }

        int priority = request.Has("priority") ? Math.Max(-5, Math.Min(5, request.Int("priority", 0))) : throw new ApiException(400, "give {priority}: -5 to 5");
        if (request.Bool("all", false))
        {
            game.BuildingsService.ChangeGlobalPriorityTo(building, priority);
        }
        else
        {
            game.BuildingsService.ChangePriorityTo(building, priority);
        }

        return new
        {
            id = building.Id,
            building = building.ModelName,
            priority = building.BuildingState.constructionPriority,
            sites = game.BuildingsService.Constructions.Values.Where(b => b != null && b.BuildingModel == building.BuildingModel)
                .Select(b => new { id = b.Id, priority = b.BuildingState.constructionPriority }).ToList(),
        };
    }
}
