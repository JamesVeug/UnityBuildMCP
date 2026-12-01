using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Eremite;
using Eremite.Buildings;
using Eremite.Controller;
using Eremite.Model;
using Eremite.Services;
using Eremite.View.HUD;
using Eremite.View.HUD.Construction;
using Newtonsoft.Json.Linq;
using Pathfinding;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// B-17: roads and farm fields, laid as the build menu's group requests lay them. A road drag from one field to another takes the
/// path the game's road planner asks its seeker for (the A* path a player's drag draws), a click lays one field; a farm field drag
/// takes the rectangle's free grass (the fields planner's own filter). Both then go through the request's own Spawn.
/// </summary>
internal static class RoadTools
{
    private static T InScene<T>() where T : Component =>
        Resources.FindObjectsOfTypeAll<T>().FirstOrDefault(c => c != null && c.gameObject.scene.IsValid());

    private static BuildingsPanel Panel() => InScene<BuildingsPanel>() ?? throw new ApiException(409, "the build menu (BuildingsPanel) is not in the scene");

    private static object Pos(Vector2Int p) => new { x = p.x, y = p.y };

    private static Vector2Int Field(HttpRequest request, string x, string y) =>
        request.Has(x) && request.Has(y) ? new Vector2Int(request.Int(x, 0), request.Int(y, 0)) : throw new ApiException(400, $"give {{{x}, {y}}}");

    /// <summary>The road the request names ({road}: model or display name, default the build menu's first, the plain path), as the menu offers it.</summary>
    private static RoadModel Road(IGameServices game, HttpRequest request)
    {
        List<RoadModel> roads = game.GameContentService.Buildings.Value.OfType<RoadModel>().Where(r => game.ConstructionService.ShouldShowInShop(r)).ToList();
        string name = request.Str("road");
        if (name == null)
        {
            return roads.OrderBy(r => r.level).FirstOrDefault() ?? throw new ApiException(409, "the build menu offers no road");
        }

        return Data.FindBuilding(name) is RoadModel road && roads.Contains(road) ? road : throw new ApiException(409, $"'{name}' is not a road the build menu offers: " +
            string.Join(", ", roads.Select(r => r.Name)));
    }

    /// <summary>
    /// POST /road/place: a road from {x, y} to {to_x, to_y} along the path the game's road planner draws for that drag (its seeker's
    /// A* path; one field when both are the same), or along {fields: [[x, y], ...]} as one click each. Each field becomes a road
    /// construction site where the game's RoadRequest lays one: allowed terrain, no fog, empty (or a lower road, upgraded).
    /// </summary>
    public static IEnumerator Place(HttpRequest request, Action<HttpResponse> respond)
    {
        IGameServices game;
        RoadModel model;
        RoadPlanner planner;
        List<Vector2Int> positions = null;
        try
        {
            game = State.RequireGame();
            Profiles.RequireTestProfile(request, "laying a road");
            ConstructionTools.RequireInput();
            model = Road(game, request);
            planner = Panel().roadPlanner;
            if (request.Json["fields"] is JArray list)
            {
                positions = list.Select(f => f is JArray xy && xy.Count == 2 ? new Vector2Int(xy[0].ToObject<int>(), xy[1].ToObject<int>())
                    : throw new ApiException(400, "fields: a list of [x, y]")).ToList();
            }
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        if (positions == null)
        {
            Vector2Int from, to;
            try
            {
                from = Field(request, "x", "y");
                to = request.Has("to_x") ? Field(request, "to_x", "to_y") : from;
            }
            catch (ApiException e)
            {
                respond(HttpResponse.Error(e.Status, e.Message));
                yield break;
            }

            if (from == to)
            {
                positions = new List<Vector2Int> { from };
            }
            else
            {
                // The planner's own seeker, from the drag's start to its end (RoadPlanner.UpdatePlan)
                Path found = null;
                planner.seeker.StartPath(from.ToWorldCenter(), to.ToWorldCenter(), p => found = p);
                float start = Time.realtimeSinceStartup;
                while (found == null && Time.realtimeSinceStartup - start < 5f)
                {
                    yield return null;
                }

                if (found == null || found.error || found.path == null)
                {
                    respond(HttpResponse.Error(409, $"the road planner found no path from {from.x},{from.y} to {to.x},{to.y}" + (found?.errorLog is { } log ? $": {log}" : "")));
                    yield break;
                }

                positions = found.path.ConvertAll(n => ((Vector3)n.position).ToGrid());
            }
        }

        try
        {
            // A road site is in the roads service only once built: compare what stands on each field before and after
            Dictionary<Vector2Int, IMapObject> before = positions.Distinct().Where(game.MapService.InBounds).ToDictionary(p => p, p => game.MapService.GetObjectOn(p));
            List<object> skipped = positions.Where(p => !CanLay(game, model, p)).Distinct().Select(p => (object)new { x = p.x, y = p.y, why = WhyNot(game, model, p) }).ToList();
            new RoadRequest(model, planner, () => { }).Spawn(positions);
            List<Vector2Int> laid = before.Keys.Where(p => game.MapService.GetObjectOn(p) is Road r && r.model == model && !ReferenceEquals(r, before[p])).ToList();
            respond(HttpResponse.Json(new
            {
                road = model.Name,
                laid = laid.Count,
                fields = laid.Select(Pos).ToList(),
                path = positions.Count > 40 ? null : positions.Select(Pos).ToList(),
                pathLength = positions.Count,
                skipped,
                note = "each laid field is a road construction site; builders bring its goods (a plain path costs nothing). map_text draws roads as =",
            }));
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
        }
    }

    // RoadRequest.CanSpawn's rule, for saying why a field was left out
    private static bool CanLay(IGameServices game, RoadModel model, Vector2Int p) =>
        game.MapService.InBounds(p) && model.allowedTerrains.Contains(game.MapService.GetField(p).Type) && !game.GladesService.IsGlade(p) &&
        (game.MapService.IsFieldEmpty(p) || (game.RoadsService.HasRoad(p) && game.RoadsService.GetRoad(p).model.level < model.level));

    private static string WhyNot(IGameServices game, RoadModel model, Vector2Int p)
    {
        if (!game.MapService.InBounds(p))
        {
            return "off the map";
        }

        if (game.GladesService.IsGlade(p))
        {
            return "under the fog";
        }

        if (!model.allowedTerrains.Contains(game.MapService.GetField(p).Type))
        {
            return $"{game.MapService.GetField(p).Type} is not allowed";
        }

        return game.RoadsService.HasRoad(p) ? "already a road" : $"taken by {game.MapService.GetObjectOn(p)?.GetType().Name}";
    }

    /// <summary>
    /// POST /field/place: farm fields over the rectangle {x, y, w, h}, as a drag of the build menu's farm field does: the fields planner's
    /// own filter (free grass under no fog) picks the fields and the game's FieldRequest lays them. Farms nearby work them.
    /// </summary>
    public static object PlaceFields(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Profiles.RequireTestProfile(request, "laying farm fields");
        ConstructionTools.RequireInput();
        FarmfieldModel model = game.GameContentService.Buildings.Value.OfType<FarmfieldModel>().FirstOrDefault(game.ConstructionService.ShouldShowInShop)
                               ?? throw new ApiException(409, "the build menu offers no farm field");
        Vector2Int corner = Field(request, "x", "y");
        int w = Math.Max(1, Math.Min(request.Int("w", 1), 30)), h = Math.Max(1, Math.Min(request.Int("h", 1), 30));
        FieldsPlanner planner = Panel().fieldsPlanner;
        planner.lastFrameRect = new RectInt(corner.x, corner.y, w, h);
        List<Vector2Int> positions = planner.GetPositions();
        new FieldRequest(model, planner, () => { }).Spawn(positions);
        List<Farm> farms = game.BuildingsService.Buildings.Values.OfType<Farm>().ToList();
        return new
        {
            laid = positions.Count,
            ofFields = w * h,
            fields = positions.Count > 60 ? null : positions.Select(Pos).ToList(),
            leftOut = w * h - positions.Count,
            farmsInRange = farms.Select(f => new
            {
                id = f.Id,
                farm = f.ModelName,
                fields = positions.Count(p => f.AreaRect.Contains(new Vector2(p.x + 0.5f, p.y + 0.5f))),
            }).Where(f => f.fields > 0).ToList(),
            note = "only free grass under no fog takes a field (map_text: ','); a farm works the fields within its area (farmsInRange)",
        };
    }
}
