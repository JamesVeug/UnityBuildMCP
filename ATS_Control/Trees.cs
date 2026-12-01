using System;
using System.Collections.Generic;
using System.Linq;
using Eremite;
using Eremite.Buildings;
using Eremite.MapObjects;
using Eremite.Model;
using Eremite.Model.State;
using Eremite.Services;
using Eremite.View;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// B-20: trees marked for cutting as the harvest panel's selector marks them (NaturalResource.Mark / Unmark, one kind of tree per
/// pick: the selector takes only trees of the picked good), and the way to a glade: the fewest trees between the open land and one
/// glade, marked, so that camps cutting only marked trees open it. A glade is revealed when a tree beside one of its fields is cut
/// (GladesService.ReavelAdjacentFields), and a tree is cut only once the open land reaches it.
/// </summary>
internal static class TreeTools
{
    private static Settings Settings => Eremite.Controller.MainController.Instance.Settings;

    private static string GoodName(string good)
    {
        try
        {
            return Settings.GetGood(good).displayName.Text;
        }
        catch (Exception)
        {
            return good;
        }
    }

    private static RectInt Area(HttpRequest request)
    {
        if (!request.Has("x") || !request.Has("y"))
        {
            throw new ApiException(400, "give {x, y, w, h}: the area's lowest corner and size");
        }

        return new RectInt(request.Int("x", 0), request.Int("y", 0), Math.Max(1, Math.Min(request.Int("w", 1), 60)), Math.Max(1, Math.Min(request.Int("h", 1), 60)));
    }

    /// <summary>The good the trees to mark give ({good}: model or display name), or null for every kind.</summary>
    private static string Good(HttpRequest request) => request.Str("good") is { } name ? Data.FindGood(name).Name : null;

    private static object Counts(IGameServices game) => new
    {
        marked = game.ResourcesService.NaturalResources.Values.Count(r => r != null && r.IsMarked()),
        byGood = game.ResourcesService.NaturalResources.Values.Where(r => r != null && r.IsMarked()).GroupBy(r => r.Model.RefGoodName)
            .ToDictionary(g => GoodName(g.Key), g => g.Count()),
    };

    /// <summary>
    /// POST /trees/mark: every tree in {x, y, w, h} (of {good} only, as the harvest panel picks one kind) marked, or unmarked with
    /// {unmark: true}; {skip_glade_edge: true} leaves the trees beside a glade alone, as the selector does with its modifier held.
    /// </summary>
    public static object Mark(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Profiles.RequireTestProfile(request, "marking trees");
        ConstructionTools.RequireInput();
        RectInt area = Area(request);
        string good = Good(request);
        bool unmark = request.Bool("unmark", false), skipEdge = request.Bool("skip_glade_edge", false);
        int changed = 0, skipped = 0;
        for (int x = area.xMin; x < area.xMax; x++)
        {
            for (int y = area.yMin; y < area.yMax; y++)
            {
                if (!game.ResourcesService.NaturalResources.TryGetValue(new Vector2Int(x, y), out NaturalResource tree) || tree == null ||
                    (good != null && tree.Model.RefGoodName != good))
                {
                    continue;
                }

                if (unmark)
                {
                    changed += tree.IsMarked() ? 1 : 0;
                    tree.Unmark();
                }
                else if (skipEdge && tree.State.isGladeEdge)
                {
                    skipped++;
                    tree.Unmark();
                }
                else
                {
                    changed += tree.IsMarked() ? 0 : 1;
                    tree.Mark();
                }
            }
        }

        return new
        {
            changed,
            skippedGladeEdge = skipEdge ? skipped : (int?)null,
            now = Counts(game),
            note = "camps cut marked trees only in an OnlyMarked mode (camp_mode); map_text draws a marked tree as T",
        };
    }

    // ---- glade_path ----

    private static GladeState Target(IGameServices game, HttpRequest request)
    {
        List<GladeState> glades = game.GladesService.Glades.Where(g => g != null).ToList();
        if (request.Has("x") && request.Has("y"))
        {
            Vector2Int p = new(request.Int("x", 0), request.Int("y", 0));
            return glades.FirstOrDefault(g => g.fields.Contains(p)) ??
                   glades.OrderBy(g => Vector2Int.Distance(game.GladesService.GetCenterField(g), p)).FirstOrDefault() ??
                   throw new ApiException(404, "no undiscovered glade left");
        }

        string danger = request.Str("danger", "None");
        return glades.Where(g => string.Equals(game.GladesService.GetDangerLevel(g).ToString(), danger, StringComparison.OrdinalIgnoreCase))
                   .OrderBy(g => game.GladesService.GetDistanceToOrigin(g)).FirstOrDefault()
               ?? throw new ApiException(404, $"no undiscovered glade of danger {danger} (glades_status)");
    }

    private static readonly Vector2Int[] Steps = { Vector2Int.left, Vector2Int.right, Vector2Int.up, Vector2Int.down };

    private static bool Land(IGameServices game, Vector2Int p)
    {
        if (!game.MapService.InBounds(p.x, p.y))
        {
            return false;
        }

        FieldType type = game.MapService.GetField(p).Type;
        return type != FieldType.None && type != FieldType.Water;
    }

    /// <summary>
    /// POST /glade/path: the fewest trees between the open land and a glade ({x, y} in or near it; default the nearest of {danger: None}),
    /// marked for cutting (with {mark: false} only listed). The path steps between fields side by side (the way a cut tree opens its
    /// neighbours), its last tree beside one of the glade's fields; open fields cost nothing, buildings and other objects block.
    /// </summary>
    public static object GladePath(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        bool mark = request.Bool("mark", true);
        if (mark)
        {
            Profiles.RequireTestProfile(request, "marking trees");
            ConstructionTools.RequireInput();
        }

        GladeState glade = Target(game, request);
        HashSet<Vector2Int> gladeFields = new(glade.fields);
        HashSet<Vector2Int> fog = new(game.GladesService.Glades.Where(g => g != null).SelectMany(g => g.fields));
        Dictionary<Vector2Int, NaturalResource> trees = game.ResourcesService.NaturalResources;

        // 0-1 search from every open field: stepping onto a tree costs one, onto open land nothing
        Dictionary<Vector2Int, int> cost = new();
        Dictionary<Vector2Int, Vector2Int> from = new();
        LinkedList<Vector2Int> queue = new();
        int width = game.MapService.Fields.width, height = game.MapService.Fields.height;
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++)
            {
                Vector2Int p = new(x, y);
                if (Land(game, p) && !fog.Contains(p) && game.MapService.IsFieldEmpty(p))
                {
                    cost[p] = 0;
                    queue.AddLast(p);
                }
            }
        }

        Vector2Int? goal = null;
        while (queue.Count > 0)
        {
            Vector2Int p = queue.First.Value;
            queue.RemoveFirst();
            if (trees.ContainsKey(p) && Steps.Any(s => gladeFields.Contains(p + s)))
            {
                goal = p;
                break;
            }

            foreach (Vector2Int s in Steps)
            {
                Vector2Int n = p + s;
                if (!Land(game, n) || fog.Contains(n))
                {
                    continue;
                }

                bool tree = trees.ContainsKey(n);
                if (!tree && !game.MapService.IsFieldEmpty(n))
                {
                    continue;
                }

                int c = cost[p] + (tree ? 1 : 0);
                if (cost.TryGetValue(n, out int known) && known <= c)
                {
                    continue;
                }

                cost[n] = c;
                from[n] = p;
                if (tree)
                {
                    queue.AddLast(n);
                }
                else
                {
                    queue.AddFirst(n);
                }
            }
        }

        if (goal == null)
        {
            throw new ApiException(409, $"no way through the trees to the glade at {game.GladesService.GetCenterField(glade)}");
        }

        List<Vector2Int> path = new();
        for (Vector2Int p = goal.Value; ; p = from[p])
        {
            if (trees.ContainsKey(p))
            {
                path.Add(p);
            }

            if (!from.ContainsKey(p))
            {
                break;
            }
        }

        path.Reverse();
        if (mark)
        {
            foreach (Vector2Int p in path)
            {
                trees[p].Mark();
            }
        }

        List<Camp> camps = game.BuildingsService.Camps.Values.Where(c => c != null).ToList();
        Vector2Int middle = game.GladesService.GetCenterField(glade);
        return new
        {
            glade = new
            {
                model = glade.model,
                danger = game.GladesService.GetDangerLevel(glade).ToString(),
                fields = glade.fields.Count,
                middle = new { x = middle.x, y = middle.y },
                distance = Json.R(game.GladesService.GetDistanceToOrigin(glade)),
            },
            trees = path.Count,
            marked = mark,
            path = path.Select(p => new
            {
                x = p.x,
                y = p.y,
                inCampRange = camps.Where(c => game.ResourcesService.InDistance(c, trees[p])).Select(c => c.Id).ToList(),
            }).ToList(),
            outOfEveryCamp = path.Count(p => !camps.Any(c => game.ResourcesService.InDistance(c, trees[p]))),
            note = "the last tree is beside the glade: cutting it reveals the glade. Camps cut marked trees first only in an OnlyMarked mode (camp_mode " +
                   "OnlyMarked, or OnlyMarkedGlades to keep off other glades); a tree outside every camp's range needs a camp nearer (build_find_spot)",
        };
    }
}
