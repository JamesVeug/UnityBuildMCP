using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Eremite;
using Eremite.Buildings;
using Eremite.Controller.Generator;
using Eremite.MapObjects;
using Eremite.Model;
using Eremite.Model.State;
using Eremite.Services;
using Eremite.View;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// B-10: the settlement's map as an agent can read it: its size and landmarks, each field (terrain, fog, what stands on it), the
/// resources the player can see, and an area drawn as text. Fields are the game's grid (x, y), as camera_look takes them.
/// Nothing under the fog of an undiscovered glade is told: the player cannot see it either.
/// </summary>
internal static class MapTools
{
    private const int MaxTextSide = 140;
    private const int MaxFields = 600;

    /// <summary>The fields of undiscovered glades (GladesService.Glades holds only those), for one request.</summary>
    private static HashSet<Vector2Int> Fog(IGameServices game) => new(game.GladesService.Glades.SelectMany(g => g.fields));

    private static string Text(Func<string> text)
    {
        try
        {
            return text();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static object Pos(Vector2Int p) => new { x = p.x, y = p.y };

    /// <summary>
    /// The open area: the land in bounds with no tree on it and no fog over it (the starting glade, the glades opened since and the
    /// forest cut back), with its bounding box.
    /// </summary>
    private static (RectInt box, int count) OpenArea(IGameServices game, HashSet<Vector2Int> fog)
    {
        Map<Field> fields = game.MapService.Fields;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue, count = 0;
        for (int x = 0; x < fields.width; x++)
        {
            for (int y = 0; y < fields.height; y++)
            {
                Field field = fields.Get(x, y);
                // Water is the map's edge beyond the forest (seen 2026-11-29), not part of the settlement
                if (field == null || field.Type == FieldType.None || field.Type == FieldType.Water || fog.Contains(field.Pos) ||
                    game.MapService.GetObjectOn(x, y) is NaturalResource)
                {
                    continue;
                }

                count++;
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }
        }

        return count == 0 ? (new RectInt(0, 0, fields.width, fields.height), 0) : (new RectInt(minX, minY, maxX - minX + 1, maxY - minY + 1), count);
    }

    private static object BuildingBrief(Building b) => b == null
        ? null
        : new { id = b.Id, building = b.ModelName, displayName = Text(() => b.DisplayName), field = Pos(b.Field), size = new[] { b.Size.x, b.Size.y }, rotation = b.Rotation, finished = b.IsFinished() };

    /// <summary>GET /map: the map's size, the hearth and the main storage, the open area, how many glades are still undiscovered.</summary>
    public static object Status(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        HashSet<Vector2Int> fog = Fog(game);
        (RectInt box, int count) = OpenArea(game, fog);
        Map<Field> fields = game.MapService.Fields;
        return new
        {
            width = fields.width,
            height = fields.height,
            note = "fields are (x, y) on the game's grid, as camera_look and map_text take them; the open area is the land with no tree and no fog " +
                   "(the starting glade and what has been opened since)",
            hearths = game.BuildingsService.Hearths.Values.Select(BuildingBrief).ToList(),
            mainStorage = BuildingBrief(game.StorageService.Main),
            openArea = new { x = box.x, y = box.y, w = box.width, h = box.height, fields = count },
            undiscoveredGlades = game.GladesService.Glades.Count,
            buildings = game.BuildingsService.Buildings.Count,
            trees = game.ResourcesService.NaturalResources.Count(r => !fog.Contains(r.Key)),
        };
    }

    /// <summary>The area a request names ({x, y, w, h}), by default the open area with a margin, kept inside the map.</summary>
    private static RectInt Area(HttpRequest request, IGameServices game, HashSet<Vector2Int> fog, int maxSide)
    {
        Map<Field> fields = game.MapService.Fields;
        RectInt area;
        if (request.Has("x") || request.Has("y"))
        {
            area = new RectInt(request.Int("x", 0), request.Int("y", 0), request.Int("w", 20), request.Int("h", 20));
        }
        else
        {
            RectInt open = OpenArea(game, fog).box;
            area = new RectInt(open.x - 2, open.y - 2, open.width + 4, open.height + 4);
        }

        int x0 = Mathf.Clamp(area.xMin, 0, fields.width - 1), y0 = Mathf.Clamp(area.yMin, 0, fields.height - 1);
        int x1 = Mathf.Clamp(area.xMax, x0 + 1, fields.width), y1 = Mathf.Clamp(area.yMax, y0 + 1, fields.height);
        if (x1 - x0 > maxSide || y1 - y0 > maxSide)
        {
            throw new ApiException(400, $"the area {x1 - x0}x{y1 - y0} is larger than {maxSide}x{maxSide}: give {{x, y, w, h}}");
        }

        return new RectInt(x0, y0, x1 - x0, y1 - y0);
    }

    // ---- what is on a field ----

    private sealed class Spot
    {
        public FieldType Type;
        public bool Fog;
        public Building Building;
        public bool Road;
        public NaturalResource Tree;
        public ResourceDeposit Deposit;
        public Lake Lake;
        public Spring Spring;
        public Ore Ore;
        public IMapObject Other;
    }

    private static Spot Look(IGameServices game, HashSet<Vector2Int> fog, int x, int y)
    {
        Field field = game.MapService.GetField(x, y);
        Spot spot = new() { Type = field != null ? field.Type : FieldType.None, Fog = fog.Contains(new Vector2Int(x, y)) };
        if (spot.Fog)
        {
            return spot;
        }

        IMapObject obj = game.MapService.GetObjectOn(x, y);
        switch (obj)
        {
            case Building b:
                spot.Building = b;
                break;
            case NaturalResource r:
                spot.Tree = r;
                break;
            case ResourceDeposit d:
                spot.Deposit = d;
                break;
            case Lake l:
                spot.Lake = l;
                break;
            case Spring s:
                spot.Spring = s;
                break;
            case null:
            case Field: // the grid answers with the field itself where nothing stands
                break;
            default:
                spot.Other = obj;
                break;
        }

        Vector2Int pos = new(x, y);
        spot.Road = game.RoadsService.HasRoad(pos);
        spot.Ore = game.OreService.Ore.TryGetValue(pos, out Ore ore) ? ore : null;
        return spot;
    }

    // ---- map_text ----

    private const string BuildingLetters = "ABCDEFGHIJKLMNOPQRSUVWXYZ0123456789";

    /// <summary>
    /// GET /map/text: an area as a grid of characters, north (+y) at the top, with a legend: terrain, fog, trees, deposits, lakes,
    /// springs, ore, roads, and a letter per kind of building (lower case while under construction).
    /// </summary>
    public static object Text(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        HashSet<Vector2Int> fog = Fog(game);
        RectInt area = Area(request, game, fog, MaxTextSide);
        Dictionary<string, char> letters = new();
        Dictionary<char, object> buildingLegend = new();
        Dictionary<char, int> counts = new();

        char Glyph(Spot s)
        {
            if (s.Fog) return '#';
            if (s.Building != null)
            {
                Building b = s.Building;
                if (b.BuildingModel.Type == BuildingType.Relic) return '!';
                if (b.BuildingModel.Type == BuildingType.Road) return '=';
                if (!letters.TryGetValue(b.ModelName, out char letter))
                {
                    letter = letters.Count < BuildingLetters.Length ? BuildingLetters[letters.Count] : '?';
                    letters[b.ModelName] = letter;
                    buildingLegend[letter] = Text(() => b.DisplayName) + " (" + b.ModelName + ")";
                }

                return b.IsFinished() ? letter : char.ToLowerInvariant(letter);
            }

            if (s.Road) return '=';
            if (s.Tree != null) return s.Tree.IsMarked() ? 'T' : 't';
            if (s.Deposit != null) return 'd';
            if (s.Lake != null) return 'l';
            if (s.Spring != null) return 's';
            if (s.Other != null) return '*';
            if (s.Ore != null) return 'o';
            return s.Type switch
            {
                FieldType.Sand => '.',
                FieldType.Grass => ',',
                FieldType.Water => '~',
                FieldType.Ruins => ':',
                _ => ' ',
            };
        }

        List<string> rows = new();
        StringBuilder line = new();
        for (int y = area.yMax - 1; y >= area.yMin; y--)
        {
            line.Clear();
            line.Append(y.ToString().PadLeft(3)).Append(' ');
            for (int x = area.xMin; x < area.xMax; x++)
            {
                char c = Glyph(Look(game, fog, x, y));
                counts[c] = counts.TryGetValue(c, out int n) ? n + 1 : 1;
                line.Append(c);
            }

            rows.Add(line.ToString());
        }

        // Column numbers: the tens digit above the units digit, so a field's x can be read off
        string tens = "    " + new string(Enumerable.Range(area.xMin, area.width).Select(x => x % 10 == 0 ? (char)('0' + x / 10 % 10) : ' ').ToArray());
        string units = "    " + new string(Enumerable.Range(area.xMin, area.width).Select(x => (char)('0' + x % 10)).ToArray());
        rows.Insert(0, units);
        rows.Insert(0, tens);
        return new
        {
            area = new { x = area.x, y = area.y, w = area.width, h = area.height },
            note = "north (+y) at the top; the row label is y, the two header rows give x (tens over units)",
            legend = new Dictionary<string, string>
            {
                ["."] = "sand: buildable", [","] = "grass: buildable, fertile (farm fields)", ["~"] = "water (around the forest: the map's edge)", [":"] = "ruins", [" "] = "nothing (off the map's land)",
                ["#"] = "fog: an undiscovered glade", ["t"] = "tree", ["T"] = "tree marked for cutting", ["d"] = "resource deposit", ["l"] = "lake (fishing)",
                ["s"] = "spring", ["o"] = "ore (a mine goes on top)", ["="] = "road", ["!"] = "glade event", ["*"] = "another object",
            },
            buildings = buildingLegend.ToDictionary(p => p.Key.ToString(), p => p.Value),
            buildingsNote = "upper case: built; lower case: under construction",
            counts = counts.OrderByDescending(p => p.Value).ToDictionary(p => p.Key.ToString(), p => p.Value),
            rows,
        };
    }

    // ---- map_fields ----

    /// <summary>GET /map/fields: each field of a small area: terrain, fog, and what stands on it.</summary>
    public static object Fields(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        HashSet<Vector2Int> fog = Fog(game);
        if (!request.Has("x") && !request.Has("y"))
        {
            throw new ApiException(400, "give {x, y} and optionally {w, h} (default 10 x 10); map_text draws a larger area");
        }

        RectInt area = new(request.Int("x", 0), request.Int("y", 0), request.Int("w", 10), request.Int("h", 10));
        if (area.width * area.height > MaxFields)
        {
            throw new ApiException(400, $"at most {MaxFields} fields at once");
        }

        List<object> list = new();
        for (int y = area.yMin; y < area.yMax; y++)
        {
            for (int x = area.xMin; x < area.xMax; x++)
            {
                if (!game.MapService.InBounds(x, y))
                {
                    continue;
                }

                Spot s = Look(game, fog, x, y);
                list.Add(new
                {
                    x,
                    y,
                    terrain = s.Type.ToString(),
                    fog = s.Fog ? true : (bool?)null,
                    glade = s.Fog ? game.GladesService.GetGlade(new Vector2Int(x, y))?.model : null,
                    building = s.Building != null ? new { id = s.Building.Id, building = s.Building.ModelName, displayName = Text(() => s.Building.DisplayName), finished = s.Building.IsFinished() } : null,
                    road = s.Road ? true : (bool?)null,
                    tree = s.Tree != null ? new { tree = s.Tree.Model.Name, displayName = Text(() => s.Tree.Model.displayName.Text), charges = s.Tree.State.chargesLeft, marked = s.Tree.IsMarked() } : null,
                    deposit = s.Deposit != null ? new { id = s.Deposit.State.id, deposit = s.Deposit.Model.Name, displayName = Text(() => s.Deposit.Model.displayName.Text), charges = s.Deposit.State.chargesLeft } : null,
                    lake = s.Lake != null ? new { id = s.Lake.State.id, lake = s.Lake.Model.Name, charges = s.Lake.State.chargesLeft } : null,
                    spring = s.Spring != null ? new { id = s.Spring.State.id, spring = s.Spring.Model.Name } : null,
                    ore = s.Ore != null ? new { id = s.Ore.State.id, ore = s.Ore.Model.Name } : null,
                    other = s.Other?.GetType().Name,
                    empty = !s.Fog && game.MapService.IsFieldEmpty(x, y),
                });
            }
        }

        return new { area = new { x = area.x, y = area.y, w = area.width, h = area.height }, fields = list };
    }

    // ---- map_resources ----

    /// <summary>GET /map/resources: the resources the player can see: trees by kind, deposits, ore, lakes and springs with their charges.</summary>
    public static object Resources(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        HashSet<Vector2Int> fog = Fog(game);
        bool Seen(Vector2Int p) => !fog.Contains(p);

        var trees = game.ResourcesService.NaturalResources
            .Where(p => Seen(p.Key) && p.Value != null && p.Value.State.isActive)
            .GroupBy(p => p.Value.Model)
            .Select(g => new
            {
                tree = g.Key.Name,
                displayName = Text(() => g.Key.displayName.Text),
                gives = Text(() => g.Key.production.good.displayName.Text),
                extra = g.Key.extraProduction?.Where(e => e?.good != null).Select(e => $"{Text(() => e.good.displayName.Text)} {Mathf.RoundToInt(e.chance * 100)}%").ToList(),
                count = g.Count(),
                reachable = g.Count(p => p.Value.State.isAvailable),
                marked = g.Count(p => p.Value.IsMarked()),
                charges = g.Sum(p => p.Value.State.chargesLeft),
            })
            .OrderByDescending(t => t.count)
            .ToList();

        var deposits = game.DepositsService.Deposits.Values.Distinct()
            .Where(d => d != null && d.State.isActive && Seen(d.State.position))
            .Select(d => new
            {
                id = d.State.id,
                deposit = d.Model.Name,
                displayName = Text(() => d.Model.displayName.Text),
                gives = Text(() => d.Model.production.good.displayName.Text),
                extra = d.Model.extraProduction?.Where(e => e?.good != null).Select(e => $"{Text(() => e.good.displayName.Text)} {Mathf.RoundToInt(e.chance * 100)}%").ToList(),
                field = Pos(d.State.position),
                size = new[] { d.State.size.x, d.State.size.y },
                charges = d.State.chargesLeft,
                maxCharges = d.State.maxCharges,
                reachable = d.State.isAvailable,
            }).OrderBy(d => d.field.ToString()).ToList();

        var ore = game.OreService.Ore.Values.Distinct()
            .Where(o => o != null && Seen(o.State.position))
            .Select(o => new
            {
                id = o.State.id,
                ore = o.Model.Name,
                displayName = Text(() => o.Model.displayName.Text),
                gives = Text(() => o.Model.refGood.good.displayName.Text),
                field = Pos(o.State.position),
                charges = o.State.mainCharges?.Sum(),
                extraCharges = o.State.extraCharges?.Sum(),
            }).ToList();

        var lakes = game.LakesService.Lakes.Values.Distinct()
            .Where(l => l != null && Seen(l.State.position))
            .Select(l => new
            {
                id = l.State.id,
                lake = l.Model.Name,
                displayName = Text(() => l.Model.displayName.Text),
                gives = Text(() => l.Model.production.good.displayName.Text),
                field = Pos(l.State.position),
                size = new[] { l.State.size.x, l.State.size.y },
                charges = l.State.chargesLeft,
                maxCharges = l.State.maxCharges,
                reachable = l.State.isAvailable,
            }).ToList();

        var springs = game.SpringsService.Springs.Values.Distinct()
            .Where(s => s != null && Seen(s.State.position))
            .Select(s => new
            {
                id = s.State.id,
                spring = s.Model.Name,
                displayName = Text(() => s.Model.displayName.Text),
                water = Text(() => s.Model.water.displayName.Text),
                field = Pos(s.State.position),
                size = new[] { s.State.size.x, s.State.size.y },
                reachable = s.State.isAvailable,
                extractor = s.State.extractor != 0 ? s.State.extractor : (int?)null,
            }).ToList();

        return new
        {
            note = "only what is under no fog. reachable: the game's own flag (villagers can get there); charges: how many more times it can be gathered " +
                   "(a tree's are summed by kind)",
            trees,
            deposits,
            ore,
            lakes,
            springs,
        };
    }
}
