using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TotS;
using TotS.Data;
using TotS.DateTime;
using TotS.Decoration;
using TotS.Garden;
using TotS.Input;
using TotS.Inventory;
using TotS.Items;
using TotS.UI;
using TotS.Speech;
using UnityEngine;
using UnityEngine.AI;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// The garden: beds (<c>GrowthMedium</c>), plants (<c>GardenManager.Gardenables</c>), the watering can, water to refill
/// it from, and the seed bag. GET /garden.
///
/// The game's rules (TotS/Garden, TotS/Items):
/// - A bed holds water (<c>GrowthMediumAspect.Instance.WaterLevel</c>); it counts as watered at
///   <c>m_WaterNeededToBeConsideredWatered</c> (one day's water) and holds up to <c>m_MaxDaysOfWaterCanHold</c> days. Each
///   new day a dry spell takes a day's water away; rain or snow adds one.
/// - A plant grows once a day by season multiplier × (1 if its bed is watered, else its not-watered multiplier) through
///   PlantGrowth → CropGrowth → Harvestable.
/// - Watering is a long use of the can (hold Use): every frame the spout's water falls straight down, and every bed
///   within the splash radius of where it lands gets the frame's water. A tap of Use while the can points at water
///   (a <c>WaterCollider</c>) refills it.
/// - Harvest: Use on a harvestable plant (<c>Gardenable.Interact</c>), if the produce fits the backpack.
/// - Planting: a seed picked in the backpack's Seed Bag tab starts decorate mode with the seed as the moving placeable;
///   Decorate/Pick plants it where the decorate ray lands, if that is on a bed's soil, in season, and outside the
///   other plants' no-planting radius. Picking a seed at all needs the player inside the homestead boundary
///   (<c>DecorationManager.CanPlantDecorate</c>).
/// </summary>
internal static class Garden
{
    internal sealed class Bed
    {
        public GrowthMedium Medium;
        public int Index;
        public string Id;
        public string Name;
        public Bounds Bounds;
        public List<Collider> Soil;
        public GrowthMediumAspect.Instance Aspect;

        public float Water => Aspect.WaterLevel;
        public float Needed => Aspect.Aspect.m_WaterNeededToBeConsideredWatered;
        public float Max => Aspect.Aspect.m_MaxDaysOfWaterCanHold * Needed;
        public bool Watered => Aspect.IsWatered;
    }

    internal static Item ItemOf(GrowthMedium bed) => Clock.Safe(() => bed.m_ItemComponent != null ? bed.m_ItemComponent.Item : null);

    /// <summary>Every bed in the world (placed garden beds), in a stable order (west to east, then south to north).</summary>
    internal static List<Bed> Beds()
    {
        List<Bed> beds = new();
        foreach (GrowthMedium medium in Object.FindObjectsOfType<GrowthMedium>())
        {
            if (medium == null || !medium.isActiveAndEnabled)
            {
                continue;
            }

            Item item = ItemOf(medium);
            GrowthMediumAspect.Instance aspect = item != null ? Clock.Safe(() => item.GetAspect<GrowthMediumAspect.Instance>()) : null;
            if (aspect == null)
            {
                continue;
            }

            List<Collider> soil = medium.GetComponentsInChildren<SoilCollider>(true)
                .Select(s => Clock.Safe(() => s.Collider) ?? s.GetComponent<Collider>())
                .Where(c => c != null && c.enabled && c.gameObject.activeInHierarchy)
                .ToList();
            Bounds bounds = soil.Count > 0 ? soil[0].bounds : new Bounds(medium.transform.position, Vector3.one);
            foreach (Collider c in soil.Skip(1))
            {
                bounds.Encapsulate(c.bounds);
            }

            beds.Add(new Bed
            {
                Medium = medium,
                Id = item.ID.ToString(),
                Name = Inventories.ItemName(item) ?? item.ItemType?.name ?? medium.name,
                Bounds = bounds,
                Soil = soil,
                Aspect = aspect,
            });
        }

        beds = beds.OrderBy(b => Mathf.Round(b.Bounds.center.x)).ThenBy(b => b.Bounds.center.z).ToList();
        for (int i = 0; i < beds.Count; i++)
        {
            beds[i].Index = i;
        }

        return beds;
    }

    internal static Bed BedOf(List<Bed> beds, GrowthMediumAspect.Instance aspect) => aspect == null ? null : beds.FirstOrDefault(b => b.Aspect == aspect);

    internal static List<Gardenable> Plants() =>
        Singleton<GardenManager>.TryGetInstance(out GardenManager garden) && garden.Gardenables != null
            ? garden.Gardenables.Where(g => g != null && g.isActiveAndEnabled && Clock.Safe(() => g.GardenableAspectInstance) != null).ToList()
            : new List<Gardenable>();

    /// <summary>A plant's name: its own (most are untranslated), else its produce's ("Lettuce plant"), else the type id.</summary>
    internal static string PlantName(ItemType plant)
    {
        if (plant == null)
        {
            return null;
        }

        string own = Inventories.ItemName(plant);
        if (own != null)
        {
            return own;
        }

        string produce = Inventories.ItemName(Clock.Safe(() => plant.GetAspect<GardenableAspect>()?.HarvestedItemType));
        return produce != null ? produce + " plant" : plant.name;
    }

    internal static string PlantName(Gardenable g) => PlantName(g.ItemType) ?? g.name;

    internal static ShireDateTimeConstants.Season Season() => Singleton<DateTimeManager>.Instance.CurrentSeason;

    internal static List<string> Seasons(SeasonAvailabilities s) =>
        s?.Availabilities?.Where(a => a.IsAvailable).Select(a => a.Season.ToString()).ToList() ?? new List<string>();

    // ---- the can ----

    internal static PlayerHandManager Hands() =>
        Singleton<PlayerHandManager>.TryGetInstance(out PlayerHandManager hands) && hands != null ? hands : null;

    internal static bool IsCan(Item item) => item != null && item.TryGetAspect<ToolAspect>(out ToolAspect tool) && tool.ToolType == TotS.ToolType.WateringCan;

    internal static Item CanItem()
    {
        PlayerHandManager hands = Hands();
        if (hands == null)
        {
            return null;
        }

        Clock.Safe(() => { hands.UpdateLoadoutItems(); return true; });
        return hands.ToolsUnlocked?.FirstOrDefault(IsCan)
               ?? Singleton<InventoryManager>.Instance.Tools?.Items.FirstOrDefault(IsCan);
    }

    internal static WateringCanAspect.Instance CanWater(Item can) => can != null ? Clock.Safe(() => can.GetAspect<WateringCanAspect.Instance>()) : null;

    /// <summary>The can's live tool object while it is in hand.</summary>
    internal static ToolWateringCan LiveCan() => Object.FindObjectsOfType<ToolWateringCan>().FirstOrDefault(c => c != null && c.isActiveAndEnabled);

    internal static bool CanInHand()
    {
        PlayerHandManager hands = Hands();
        return hands != null && IsCan(hands.CurrentToolItem) && !hands.Stashed;
    }

    /// <summary>Where the spout's water lands now (the game's own ray: straight down from the spout, the can's water layers).</summary>
    internal static bool SpoutHit(ToolWateringCan can, out RaycastHit hit)
    {
        hit = default;
        return can != null && can.m_Spout != null &&
               Physics.Raycast(new Ray(can.m_Spout.position, Physics.gravity), out hit, 100f, can.m_WaterLayerMask, QueryTriggerInteraction.Ignore);
    }

    /// <summary>The beds the game would water from a spout hit: colliders within the splash radius whose hub has a bed.</summary>
    internal static List<GrowthMedium> SplashBeds(ToolWateringCan can, Vector3 point)
    {
        List<GrowthMedium> beds = new();
        foreach (Collider c in Physics.OverlapSphere(point, can.m_SplashRadius, can.m_WaterLayerMask, QueryTriggerInteraction.Collide))
        {
            if (c.TryGetComponent(out GameCollider gc) && gc.Hub != null && gc.Hub.GetComponent<GrowthMedium>() is { } bed && !beds.Contains(bed))
            {
                beds.Add(bed);
            }
        }

        return beds;
    }

    internal static object DescribeCan()
    {
        Item can = CanItem();
        if (can == null)
        {
            return new { owned = false, note = "no watering can among the tools (debug_unlock {key: Unlock_Watering_Can_Level_1}; Farmer Cotton gives it in the story)" };
        }

        WateringCanAspect.Instance water = CanWater(can);
        ToolWateringCan live = LiveCan();
        return new
        {
            owned = true,
            name = Inventories.ItemName(can),
            inHand = CanInHand(),
            water = water != null ? Json.R(water.WaterLevel) : (float?)null,
            capacity = water != null ? Json.R(water.WaterCapacity) : (float?)null,
            pourPerSecond = water != null ? Json.R(water.WaterPourPerSecond) : (float?)null,
            empty = water?.IsEmpty,
            live = live == null ? null : new
            {
                watering = live.m_Watering,
                refilling = live.m_Refilling,
                atWaterSource = live.m_IsAtWaterSource,
                bedsInRange = Clock.Safe(() => live.m_WaterableDetection != null && live.m_WaterableDetection.PlantsWithinRange),
                splashRadius = Json.R(live.m_SplashRadius),
                spout = live.m_Spout != null ? Json.V(live.m_Spout.position) : null,
                spoutLands = SpoutHit(live, out RaycastHit hit) ? Json.V(hit.point) : null,
            },
        };
    }

    // ---- water to refill from ----

    internal sealed class WaterSource
    {
        public WaterCollider Water;
        public Collider Collider;
        public Vector3 Closest;
        public float Distance;
    }

    internal static List<WaterSource> WaterSources(Vector3 from, float radius)
    {
        List<WaterSource> list = new();
        foreach (WaterCollider w in Object.FindObjectsOfType<WaterCollider>())
        {
            Collider c = w != null ? Clock.Safe(() => w.Collider) ?? w.GetComponent<Collider>() : null;
            if (c == null || !c.enabled || !c.gameObject.activeInHierarchy)
            {
                continue;
            }

            Vector3 closest = ClosestPoint(c, from);
            float d = Autopilot.Flat(from, closest);
            if (d <= radius)
            {
                list.Add(new WaterSource { Water = w, Collider = c, Closest = closest, Distance = d });
            }
        }

        return list.OrderBy(s => s.Distance).ToList();
    }

    /// <summary>The closest point of a collider (Physics.ClosestPoint where Unity supports it, else its bounds).</summary>
    internal static Vector3 ClosestPoint(Collider c, Vector3 from)
    {
        bool exact = c is BoxCollider || c is SphereCollider || c is CapsuleCollider || (c is MeshCollider mesh && mesh.convex);
        return exact ? c.ClosestPoint(from) : c.bounds.ClosestPoint(from);
    }

    /// <summary>
    /// The game's water-source test (<c>ToolWateringCan.PlayerIsAtWaterSource</c>) run from a stand point instead of the
    /// can: a 2 m ray forward-down (0, -1, 1.5) that hits a <c>WaterCollider</c>. The can sits in the hand, a little above
    /// the feet; <paramref name="height"/> approximates that.
    /// </summary>
    internal static bool WaterAhead(Vector3 stand, Vector3 forward, float height)
    {
        forward.y = 0f;
        forward.Normalize();
        Vector3 dir = forward * 1.5f + Vector3.down;
        RaycastHit[] hits = Physics.RaycastAll(new Ray(stand + Vector3.up * (height + 0.2f), dir.normalized), 2f);
        return hits.Any(h => h.collider.TryGetComponent(out WorldCollider wc) && wc.WorldCollider is WaterCollider);
    }

    /// <summary>Stand points on the bank, with the direction to face, from which the can sees water ahead.</summary>
    internal static List<(Vector3 stand, Vector3 facing, float distance)> RefillStands(Vector3 from, float radius, int max)
    {
        List<(Vector3, Vector3, float)> found = new();
        int mask = PlayerManager.TryGetActivePlayer(out Player player) && player.Movement.NavAgent != null ? player.Movement.NavAgent.areaMask : NavMesh.AllAreas;
        foreach (WaterSource source in WaterSources(from, radius).Take(4))
        {
            for (float r = 0f; r <= 6f && found.Count < max * 4; r += 0.6f)
            {
                int steps = r == 0f ? 1 : Mathf.Max(6, Mathf.RoundToInt(2f * Mathf.PI * r / 0.6f));
                for (int i = 0; i < steps; i++)
                {
                    float a = i * Mathf.PI * 2f / steps;
                    Vector3 p = source.Closest + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * r;
                    if (!NavMesh.SamplePosition(p + Vector3.up * 0.5f, out NavMeshHit hit, 1.5f, mask))
                    {
                        continue;
                    }

                    Vector3 toWater = ClosestPoint(source.Collider, hit.position) - hit.position;
                    toWater.y = 0f;
                    if (toWater.sqrMagnitude < 0.0001f)
                    {
                        continue; // standing over the water's bounds
                    }

                    for (int k = -2; k <= 2; k++)
                    {
                        Vector3 facing = Quaternion.Euler(0f, k * 20f, 0f) * toWater.normalized;
                        if (WaterAhead(hit.position, facing, 0.8f))
                        {
                            found.Add((hit.position, facing, Autopilot.Flat(from, hit.position)));
                            break;
                        }
                    }
                }
            }
        }

        return found.OrderBy(f => f.Item3).Take(max).Select(f => (f.Item1, f.Item2, f.Item3)).ToList();
    }

    // ---- planting ----

    internal static float NoPlantingRadius(ItemType plant)
    {
        GameObject prefab = plant != null ? Clock.Safe(() => plant.GetAspect<GardenableAspect>()?.Prefab) : null;
        Gardenable g = prefab != null ? prefab.GetComponentInChildren<Gardenable>(true) : null;
        return g != null ? g.NoPlantingRadius : 0.55f;
    }

    /// <summary>
    /// Inside the area where seeds can be planted: the homestead boundary, or the boundary of a decoration provider that
    /// allows planting (the decorate ray's hits outside the decorate state's boundary are dropped as out of bounds).
    /// </summary>
    internal static bool InHomestead(Vector3 point)
    {
        DecorationManager manager = DecorationManager.Instance;
        if (manager == null)
        {
            return false;
        }

        if (manager.HomesteadBoundary != null && Clock.Safe(() => manager.HomesteadBoundary.ContainsWorldPoint(point)))
        {
            return true;
        }

        return manager.DecorationAvailable != null && manager.DecorationAvailable.Any(p => p != null && Clock.Safe(() => p.PlantingAvailable) &&
                                                                                         Clock.Safe(() => p.Boundary != null && p.Boundary.ContainsWorldPoint(point)));
    }

    internal static object DescribeBoundaries(List<Bed> beds)
    {
        DecorationManager manager = DecorationManager.Instance;
        if (manager == null)
        {
            return null;
        }

        object One(object provider, IDecorationBoundaryProvider boundary) => new
        {
            type = provider?.GetType().Name,
            name = provider is Component c ? Json.Path(c.transform) : null,
            planting = provider is IDecorationAvailableProvider a ? Clock.Safe(() => a.PlantingAvailable) : (bool?)null,
            decorating = provider is IDecorationAvailableProvider d ? Clock.Safe(() => d.IsDecorationAvailable()) : (bool?)null,
            containsPlayer = boundary != null && Clock.Safe(() => boundary.ContainsPlayer()),
            bedsInside = boundary == null ? 0 : beds.Count(b => Clock.Safe(() => boundary.ContainsWorldPoint(b.Bounds.center))),
        };

        return new
        {
            homestead = manager.HomesteadBoundary != null ? One(manager.HomesteadBoundary, manager.HomesteadBoundary) : null,
            plantingBoundary = manager.PlantingBoundary?.GetType().Name,
            decorationBoundary = manager.DecorationBoundary?.GetType().Name,
            providers = (manager.DecorationAvailable ?? new List<IDecorationAvailableProvider>()).Where(p => p != null).Select(p => One(p, Clock.Safe(() => p.Boundary))).ToList(),
        };
    }

    /// <summary>The bed whose soil a downward ray at the point hits first (what the decorate ray would land on), or null.</summary>
    internal static Bed SoilAt(List<Bed> beds, Vector3 point, out Vector3 surface, out string what)
    {
        surface = point;
        what = null;
        RaycastHit[] hits = Physics.RaycastAll(point + Vector3.up * 1.5f, Vector3.down, 3f, DecorationManager.Instance.PlaceableLayerMask, QueryTriggerInteraction.Ignore);
        foreach (RaycastHit hit in hits.OrderBy(h => h.distance))
        {
            if (!hit.collider.TryGetComponent(out GameCollider gc) || gc is TotS.Tools.TerrainToNavMesh.NavHeightMeshCollider || gc is QuestInteractableCollider || gc is TotS.Scripts.Tools.ToolCollider ||
                gc is DecorationIgnoreCollider || hit.collider.GetComponent<PlayerCollider>() != null)
            {
                continue;
            }

            surface = hit.point;
            what = gc.GetType().Name + " " + hit.collider.name;
            if (gc is SoilCollider soil && soil.GrowthMedium != null)
            {
                return beds.FirstOrDefault(b => b.Medium == soil.GrowthMedium);
            }

            return null;
        }

        return null;
    }

    /// <summary>Why the game would refuse to plant <paramref name="plant"/> at a point, or null when its rules allow it.</summary>
    internal static string PlantProblem(List<Bed> beds, List<Gardenable> plants, ItemType plant, Vector3 point, out Bed bed, out Vector3 surface, bool ignoreSeason = false)
    {
        bed = SoilAt(beds, point, out surface, out string what);
        if (!InHomestead(point))
        {
            return "outside the garden (the homestead boundary)";
        }

        if (bed == null)
        {
            return "not on a garden bed's soil (DECORATION_INVALID_PROMPT_PLANT_SOIL)" + (what != null ? $": the ray lands on {what}" : ": nothing under it");
        }

        GardenableAspect aspect = plant != null ? plant.GetAspect<GardenableAspect>() : null;
        if (aspect != null && !ignoreSeason && !aspect.PlantableSeasons.IsAvailableIn(Season()))
        {
            return $"out of season (DECORATION_INVALID_PROMPT_WRONG_SEASON): {Inventories.ItemName(plant)} is planted in {string.Join(", ", Seasons(aspect.PlantableSeasons))}; it is {Season()}";
        }

        float mine = NoPlantingRadius(plant);
        Bed target = bed;
        Vector3 at = surface;
        bool overlapping = Singleton<GardenManager>.Instance.ProximityDetection == GardenManager.ProximityDetectionMode.OverlappingPlant;
        Gardenable near = plants.Where(p => Clock.Safe(() => p.GardenableAspectInstance.GrowthMedium) == target.Aspect)
            .FirstOrDefault(p =>
            {
                float d = Vector3.Distance(at, p.transform.position);
                // 5 cm to spare: the game refused a spot exactly the two radii apart (float rounding)
                return overlapping ? d < p.NoPlantingRadius + 0.05f || d < mine + 0.05f : d < mine + p.NoPlantingRadius + 0.05f;
            });
        if (near != null)
        {
            return $"too close to the {PlantName(near)} at {Autopilot.Fmt(near.transform.position)}, {Vector3.Distance(at, near.transform.position):0.00} m away " +
                   $"(the radii add up to {mine + near.NoPlantingRadius:0.00} m; DECORATION_INVALID_PROMPT_PLANT_PROXIMITY)";
        }

        return null;
    }

    /// <summary>Free planting spots on a bed's soil for a plant, by the game's rules, spaced so they do not block each other.</summary>
    internal static List<Vector3> FreeSpots(List<Bed> beds, List<Gardenable> plants, Bed bed, ItemType plant, int max, bool ignoreSeason = false)
    {
        float mine = NoPlantingRadius(plant);
        List<Vector3> spots = new();
        Bounds b = bed.Bounds;
        float step = 0.15f;
        List<Vector3> candidates = new();
        for (float x = b.min.x + 0.1f; x <= b.max.x - 0.1f; x += step)
        {
            for (float z = b.min.z + 0.1f; z <= b.max.z - 0.1f; z += step)
            {
                candidates.Add(new Vector3(x, b.max.y, z));
            }
        }

        // Fill from one corner so the spots pack in
        foreach (Vector3 c in candidates.OrderBy(c => c.x - b.min.x + (c.z - b.min.z) * 0.01f))
        {
            if (spots.Count >= max)
            {
                break;
            }

            if (PlantProblem(beds, plants, plant, c, out Bed on, out Vector3 surface, ignoreSeason) != null || on != bed)
            {
                continue;
            }

            if (spots.Any(s => Vector3.Distance(s, surface) < 2f * mine + 0.05f))
            {
                continue;
            }

            spots.Add(surface);
        }

        return spots;
    }

    internal static List<Item> Seeds() => Singleton<InventoryManager>.Instance.SeedBag?.Items.ToList() ?? new List<Item>();

    internal static ItemType PlantOf(ItemType seed) => seed != null ? Clock.Safe(() => seed.GetAspect<SeedAspect>()?.PlantToGrow) : null;

    internal static object DescribeSeeds() => Seeds().GroupBy(i => i.ItemType).Select(g =>
    {
        ItemType plant = PlantOf(g.Key);
        GardenableAspect aspect = plant != null ? plant.GetAspect<GardenableAspect>() : null;
        return new
        {
            name = Inventories.ItemName(g.Key) ?? g.Key.name,
            id = g.Key.name,
            count = g.Count(),
            plant = PlantName(plant),
            seasons = aspect != null ? Seasons(aspect.PlantableSeasons) : null,
            inSeason = aspect?.PlantableSeasons.IsAvailableIn(Season()),
            noPlantingRadius = Json.R(NoPlantingRadius(plant)),
            growthDays = aspect?.TotalGrowthTime,
        };
    }).ToList();

    // ---- GET /garden ----

    internal static object DescribeBed(Bed b, List<Gardenable> plants, Vector3? from) => new
    {
        index = b.Index,
        id = b.Id,
        name = b.Name,
        center = Json.V(b.Bounds.center),
        size = Json.V(b.Bounds.size),
        distance = from.HasValue ? Json.R(Autopilot.Flat(from.Value, b.Bounds.center)) : (float?)null,
        water = Json.R(b.Water),
        neededToBeWatered = Json.R(b.Needed),
        max = Json.R(b.Max),
        watered = b.Watered,
        days = Json.R(b.Water / Mathf.Max(0.01f, b.Needed)),
        plants = plants.Count(p => Clock.Safe(() => p.GardenableAspectInstance.GrowthMedium) == b.Aspect),
        inGarden = InHomestead(b.Bounds.center),
        soilColliders = b.Soil.Count,
    };

    internal static object DescribePlant(Gardenable g, List<Bed> beds, Vector3? from)
    {
        GardenableAspect.Instance a = g.GardenableAspectInstance;
        GardenableAspect aspect = a.Aspect;
        Bed bed = BedOf(beds, a.GrowthMedium);
        int stageLength = Clock.Safe(() => a.CurrentStage.Length);
        float growth = Clock.Safe(() => a.m_CurrentStageGrowth);
        float seasonRate = Clock.Safe(() => aspect.SeasonMultiplier.GetMultiplierBySeason(Season()));
        int remaining = Clock.Safe(() => a.m_Stages.Skip(a.m_StageIndex).TakeWhile(s => s.StageType != GardenableAspect.PlantStageType.Harvestable).Sum(s => s.Length)) - Mathf.FloorToInt(a.IsHarvestable ? 0 : growth);
        Vector3? walkTo = NavMesh.SamplePosition(g.transform.position, out NavMeshHit hit, 2f, NavMesh.AllAreas) ? hit.position : (Vector3?)null;
        return new
        {
            name = PlantName(g),
            id = g.ItemType != null ? g.ItemType.name : null,
            position = Json.V(g.transform.position),
            distance = from.HasValue ? Json.R(Autopilot.Flat(from.Value, g.transform.position)) : (float?)null,
            planted = a.IsPlanted,
            bed = bed?.Index,
            stage = a.CurrentStage.StageType.ToString(),
            stageProgress = Json.R(a.NormalisedStageProgress),
            stageGrowth = Json.R(growth),
            stageLength,
            harvestable = a.IsHarvestable,
            watered = a.IsWatered,
            bedWater = bed != null ? Json.R(bed.Water) : (float?)null,
            // Growth per day: season × water; the days left assume every day is watered at today's season rate
            growthPerDayIfWatered = Json.R(seasonRate),
            notWateredMultiplier = Json.R(aspect.NotWateredMultiplier),
            daysToHarvestIfWatered = a.IsHarvestable ? 0 : seasonRate > 0f ? Mathf.CeilToInt(Mathf.Max(0, remaining) / seasonRate) : (int?)null,
            produce = Inventories.ItemName(aspect.HarvestedItemType),
            quality = a.HarvestableQuality,
            harvestsLeft = a.RemainingHarvestCount,
            yield = aspect.HarvestYield,
            seasons = Seasons(aspect.PlantableSeasons),
            noPlantingRadius = Json.R(g.NoPlantingRadius),
            walkTo = walkTo.HasValue ? Json.V(walkTo.Value) : null,
        };
    }

    public static object Describe(HttpRequest request)
    {
        Vector3? from = PlayerManager.TryGetActivePlayer(out Player player) && player != null ? player.transform.position : (Vector3?)null;
        List<Bed> beds = Beds();
        List<Gardenable> plants = Plants().OrderBy(p => from.HasValue ? Autopilot.Flat(from.Value, p.transform.position) : 0f).ToList();
        DecorationManager manager = DecorationManager.Instance;
        bool spots = request.Bool("spots", false);
        ItemType spotPlant = null;
        if (spots)
        {
            string seed = request.Str("seed");
            Item seedItem = Seeds().FirstOrDefault(i => seed == null || Matches(i.ItemType, seed));
            spotPlant = seedItem != null ? PlantOf(seedItem.ItemType) : null;
        }

        return new
        {
            season = Season().ToString(),
            date = Clock.Safe(() => Singleton<DateTimeManager>.Instance.CurrentDateTime.Date.ToStringShort()),
            canPlant = manager != null && manager.CanPlantDecorate,
            playerInGarden = from.HasValue && InHomestead(from.Value),
            boundaries = request.Bool("debug", false) ? DescribeBoundaries(beds) : null,
            beds = beds.Select(b => DescribeBed(b, plants, from)).ToList(),
            plants = plants.Take(request.Int("limit", 60)).Select(p => DescribePlant(p, beds, from)).ToList(),
            summary = new
            {
                beds = beds.Count,
                dryBedsWithPlants = beds.Count(b => !b.Watered && plants.Any(p => Clock.Safe(() => p.GardenableAspectInstance.GrowthMedium) == b.Aspect)),
                dryBeds = beds.Count(b => !b.Watered),
                plants = plants.Count,
                harvestable = plants.Count(p => p.GardenableAspectInstance.IsHarvestable),
            },
            wateringCan = DescribeCan(),
            water = from.HasValue
                ? WaterSources(from.Value, request.Float("waterRadius", 80f)).Take(3).Select(s => new { name = Json.Path(s.Water.transform), closest = Json.V(s.Closest), distance = Json.R(s.Distance) }).ToList()
                : null,
            seeds = DescribeSeeds(),
            freeSpots = spots && spotPlant != null
                ? beds.Where(b => InHomestead(b.Bounds.center)).Select(b => new { bed = b.Index, spots = FreeSpots(beds, plants, b, spotPlant, 12).Select(Json.V).ToList() }).ToList()
                : null,
            events = GardenWatch.Events,
            job = GardenJob.Instance != null && GardenJob.Instance.Phase != "idle" ? GardenJob.Instance.Summary() : null,
        };
    }

    internal static bool Matches(ItemType type, string name)
    {
        if (type == null || string.IsNullOrEmpty(name))
        {
            return type != null;
        }

        string display = Inventories.ItemName(type) ?? "";
        return display.Equals(name, StringComparison.OrdinalIgnoreCase) || type.name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
               display.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 || type.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}

// ---- events ----

[HarmonyPatch(typeof(GardenManager), nameof(GardenManager.NewPlaceableSeedPlantedEvent))]
internal static class GardenManager_NewPlaceableSeedPlantedEvent_Patch
{
    // __runOriginal: another mod's prefix can skip the event (the Multiplayer mod does, planting for another player)
    private static void Postfix(Item seedPlant, GrowthMediumAspect.Instance gardenBed, bool __runOriginal)
    {
        if (!__runOriginal)
        {
            return;
        }

        GardenWatch.Add("planted", Garden.PlantName(seedPlant?.ItemType), seedPlant?.ContextGameObject != null ? seedPlant.ContextGameObject.transform.position : (Vector3?)null, Garden.BedOf(Garden.Beds(), gardenBed)?.Index);
    }
}

[HarmonyPatch(typeof(GardenManager), nameof(GardenManager.NewPlantHarvestedEvent))]
internal static class GardenManager_NewPlantHarvestedEvent_Patch
{
    private static void Postfix(IEnumerable<Item> harvestedItems)
    {
        List<Item> items = harvestedItems?.ToList() ?? new List<Item>();
        GardenWatch.Add("harvested", string.Join(", ", items.GroupBy(i => Inventories.ItemName(i)).Select(g => $"{g.Key} ×{g.Count()}")), null, null,
            items.Select(i => Grids.Quality(i) ?? 0).DefaultIfEmpty(0).Max());
    }
}

[HarmonyPatch(typeof(GardenManager), nameof(GardenManager.PlantWateredEvent))]
internal static class GardenManager_PlantWateredEvent_Patch
{
    private static void Postfix(List<GardenableAspect.Instance> wateredGardenableAspectInstance) =>
        GardenWatch.Add("bedWatered", $"{wateredGardenableAspectInstance?.Count ?? 0} plant(s) in it", null, null);
}

[HarmonyPatch(typeof(WateringCanAspect.Instance), nameof(WateringCanAspect.Instance.Refill))]
internal static class WateringCan_Refill_Patch
{
    private static void Postfix(WateringCanAspect.Instance __instance) => GardenWatch.Add("canRefilled", $"{__instance.WaterLevel:0.##} of {__instance.WaterCapacity:0.##}", null, null);
}

internal static class GardenWatch
{
    internal static int Version;
    private static readonly List<object> s_Events = new();
    internal static readonly List<(int n, string kind, string what, Vector3? where, int? bed, int quality)> Raw = new();

    internal static void Add(string kind, string what, Vector3? where, int? bed, int quality = 0)
    {
        Version++;
        Raw.Add((Version, kind, what, where, bed, quality));
        s_Events.Add(new
        {
            n = Version,
            kind,
            what,
            position = where.HasValue ? Json.V(where.Value) : null,
            bed,
            quality = quality > 0 ? quality : (int?)null,
            date = Clock.Safe(() => Singleton<DateTimeManager>.Instance.CurrentDateTime.Date.ToStringShort()),
            time = Json.R(Time.realtimeSinceStartup),
        });
        if (s_Events.Count > 40)
        {
            s_Events.RemoveAt(0);
            Raw.RemoveAt(0);
        }
    }

    internal static List<object> Events => s_Events.ToList();

    internal static List<(int n, string kind, string what, Vector3? where, int? bed, int quality)> Since(int version) => Raw.Where(e => e.n > version).ToList();
}

/// <summary>
/// The garden job: water dry beds with the can (hold Use), refill it at water (a tap of Use), harvest ripe plants
/// (the approach job's Use), or plant seeds through the backpack's Seed Bag tab and decorate mode (aim, Decorate/Pick).
/// POST /garden/water | /garden/harvest | /garden/plant start it; GET /garden/job; POST /garden/stop.
/// </summary>
internal sealed class GardenJob : MonoBehaviour
{
    public static GardenJob Instance { get; private set; }

    internal static bool Running => Instance != null && Instance.m_Running;

    private bool m_Running;
    private string m_Mode;
    private string m_Phase = "idle";
    private string m_Error;
    private string m_Outcome;
    private float m_Start;
    private float m_End;
    private float m_Deadline;
    private Coroutine m_Routine;
    private readonly List<string> m_Steps = new();
    private readonly List<object> m_Results = new();
    private HttpRequest m_Request;

    // Where the spout's water lands relative to the player while pouring (learned on the first pour)
    private static float s_Reach = 0.75f;
    private static float s_Side;
    private static bool s_ReachMeasured;

    private void Awake() => Instance = this;

    public string Phase => m_Phase;

    private void Step(string text)
    {
        m_Steps.Add($"{Time.realtimeSinceStartup - m_Start:0.0}s {text}");
        m_Phase = m_Phase == "idle" ? "running" : m_Phase;
    }

    public object Start(string mode, HttpRequest request)
    {
        if (m_Running)
        {
            throw new ApiException(409, $"the garden job is already running ({m_Mode}): POST /garden/stop first");
        }

        if (!PlayerManager.TryGetActivePlayer(out Player player) || player == null)
        {
            throw new ApiException(409, "no active player: load a world first");
        }

        if (Approach.Instance.Running || (GatherJob.Instance != null && GatherJob.Instance.Running))
        {
            throw new ApiException(409, "another walking job is running (approach or gather): stop it first");
        }

        m_Mode = mode;
        m_Request = request;
        m_Running = true;
        m_Phase = "running";
        m_Error = null;
        m_Outcome = null;
        m_Steps.Clear();
        m_Results.Clear();
        m_Start = Time.realtimeSinceStartup;
        m_Deadline = m_Start + Mathf.Clamp(request.Float("timeout", mode == "harvest" ? 240f : 300f), 10f, 1800f);
        IEnumerator body = mode switch
        {
            "water" => Water(),
            "harvest" => Harvest(),
            "plant" => Plant(),
            "refill" => RefillOnly(),
            _ => throw new ApiException(400, "mode: water, harvest or plant"),
        };
        m_Routine = StartCoroutine(Guard(body));
        return Summary();
    }

    public object Stop()
    {
        if (m_Running)
        {
            Finish(null, "stopped by request");
        }

        return Summary();
    }

    private void Cleanup()
    {
        if (m_Routine != null)
        {
            StopCoroutine(m_Routine);
            m_Routine = null;
        }

        VirtualGamepad.Instance.ReleaseButton("Interaction/Use");
        if (Approach.Instance.Running)
        {
            Approach.Instance.Stop();
        }

        Autopilot.Instance.Stop("garden job ended");
        DecorateAim.Clear();
    }

    private void Finish(string outcome, string error = null)
    {
        m_Running = false;
        m_End = Time.realtimeSinceStartup;
        m_Outcome = outcome;
        m_Error = error;
        m_Phase = error == null ? "done" : "failed";
        Step(error == null ? outcome : "failed: " + error);
        Cleanup();
    }

    /// <summary>Runs a job body; turns exceptions and the deadline into a failure.</summary>
    private IEnumerator Guard(IEnumerator body)
    {
        Stack<IEnumerator> stack = new();
        stack.Push(body);
        while (stack.Count > 0 && m_Running)
        {
            if (Time.realtimeSinceStartup > m_Deadline && !Cutscenes.HoldsPlayer())
            {
                Finish(null, $"timed out after {Time.realtimeSinceStartup - m_Start:0} s");
                yield break;
            }

            if (Cutscenes.HoldsPlayer())
            {
                m_Deadline += Time.unscaledDeltaTime;
            }

            IEnumerator top = stack.Peek();
            bool more;
            try
            {
                more = top.MoveNext();
            }
            catch (ApiException e)
            {
                Finish(null, e.Message);
                yield break;
            }
            catch (Exception e)
            {
                ControlPlugin.Log.LogError(e);
                Finish(null, e.GetType().Name + ": " + e.Message);
                yield break;
            }

            if (!more)
            {
                stack.Pop();
                continue;
            }

            if (top.Current is IEnumerator nested)
            {
                stack.Push(nested);
                continue;
            }

            yield return top.Current;
        }

        if (m_Running)
        {
            Finish(m_Outcome ?? "done");
        }
    }

    private static Player Player() => PlayerManager.TryGetActivePlayer(out Player p) && p != null ? p : throw new ApiException(409, "the player went away");

    private IEnumerator Wait(float seconds)
    {
        float until = Time.realtimeSinceStartup + seconds;
        while (Time.realtimeSinceStartup < until)
        {
            yield return null;
        }
    }

    private string m_WalkError;

    /// <summary>
    /// Walk to a point. A walk that ends short is a failure unless within <paramref name="closeEnough"/> m of it; with
    /// <paramref name="soft"/> the failure is left in <see cref="m_WalkError"/> instead of ending the job.
    /// </summary>
    private IEnumerator WalkTo(Vector3 point, float tolerance, float closeEnough = 0f, bool soft = false)
    {
        m_WalkError = null;
        Player player = Player();
        if (Autopilot.Flat(player.transform.position, point) <= tolerance)
        {
            yield break;
        }

        Autopilot.Instance.WalkTo(point, tolerance, m_Request.Bool("run", true), Mathf.Clamp(m_Deadline - Time.realtimeSinceStartup, 10f, 90f), 4f);
        while (Autopilot.Instance.Current == Autopilot.Status.Walking)
        {
            yield return null;
        }

        if (Autopilot.Instance.Current != Autopilot.Status.Arrived)
        {
            float left = Autopilot.Flat(Player().transform.position, point);
            if (left <= closeEnough)
            {
                Step($"the walk stopped {left:0.00} m short ({Autopilot.Instance.Current}); close enough");
                yield break;
            }

            m_WalkError = $"the walk to {Autopilot.Fmt(point)} ended {Autopilot.Instance.Current}: {Autopilot.Instance.Message}";
            if (!soft)
            {
                throw new ApiException(409, m_WalkError);
            }
        }
    }

    /// <summary>At least <paramref name="margin"/> m outside every bed (the hobbit gets stuck on a bed's frame).</summary>
    private static bool ClearOfBeds(List<Garden.Bed> beds, Vector3 p, float margin) =>
        beds.All(b => p.x < b.Bounds.min.x - margin || p.x > b.Bounds.max.x + margin || p.z < b.Bounds.min.z - margin || p.z > b.Bounds.max.z + margin);

    /// <summary>What the game highlights for Use now (its hierarchy path), or null: Use goes to it instead of the tool.</summary>
    private static string Highlighted()
    {
        InputManager.IInteractable touched = Clock.Safe(() => InputManager.Instance?.Interaction?.TouchedInteractable);
        return touched?.GameObject != null ? Json.Path(touched.GameObject.transform) : null;
    }

    private static bool InDialogue() => Modals.StateChain().Any(s => s.DebugName == "Dialogue");

    /// <summary>Continue a dialogue with no choices (a story look-at prompt's monologue) to its end.</summary>
    private IEnumerator RunMonologue(string what)
    {
        float until = Time.realtimeSinceStartup + 25f;
        int lines = 0;
        while (InDialogue() && Time.realtimeSinceStartup < until)
        {
            DialoguePanel panel = Object.FindObjectsOfType<DialoguePanel>().FirstOrDefault(p => p.isActiveAndEnabled);
            if (panel != null && panel.m_ResponsesEnabled && panel.m_Responses.Any(r => r != null && r.ResponseType != TotS.Speech.DialogueManager.ResponseType.Empty))
            {
                throw new ApiException(409, $"{what} opened a dialogue with choices: answer it (dialogue_status / dialogue_continue), then try again");
            }

            try
            {
                Dialogue.Continue(new HttpRequest());
                lines++;
            }
            catch (ApiException)
            {
                // not ready yet, or a blank step the game moves on from by itself
            }

            yield return Wait(0.35f);
        }

        Step($"{what}: ran its monologue to the end ({lines} press(es))");
    }

    /// <summary>Cheap enough for every frame: a tutorial or other modal holds the game (Modals.Scan is far too slow per frame).</summary>
    private static bool Blocked() =>
        Time.timeScale == 0f || Modals.StateChain().Any(s => s.DebugName is "ModalUI" or "Tutorial" or "Reward");

    /// <summary>
    /// Gets past tutorials and other modals the way modal_advance does (the screen's own primary button, or the input a
    /// prompt waits for), e.g. the "Watering Can Unlocked" tutorial; a real decision stops the job. {modals: stop} stops at any.
    /// </summary>
    private IEnumerator ClearModals()
    {
        float until = Time.realtimeSinceStartup + 20f;
        float settle = -1f;
        while (Time.realtimeSinceStartup < until)
        {
            if (!Blocked())
            {
                if (settle < 0f)
                {
                    settle = Time.realtimeSinceStartup + 0.6f; // the next tutorial can open a moment after one closes
                }

                if (Time.realtimeSinceStartup >= settle)
                {
                    yield break;
                }

                yield return null;
                continue;
            }

            settle = -1f;
            Modals.Blocker top = Modals.Scan().FirstOrDefault();
            string what = top == null ? "the game is paused" : top.Kind + (top.Title != null ? $" '{top.Title}'" : "");
            if (m_Request.Str("modals") == "stop")
            {
                throw new ApiException(409, $"{what} is in the way ({{modals: stop}}): answer it (modal_advance), then try again");
            }

            if (top != null && top.Choice)
            {
                throw new ApiException(409, $"{what} needs a decision: answer it (modal_advance {{choose}} or modal_answer), then try again");
            }

            if (top != null && top.Primary != null && Modals.Clickable(top.Primary))
            {
                Step($"pressed '{UiButtons.Label(top.Primary)}' on {what}");
                top.Primary.onClick.Invoke();
            }
            else if (top != null && top.Primary == null && top.Press != null && (top.PressReady == null || top.PressReady()))
            {
                Step($"performed {top.PressLabel} on {what}");
                top.Press();
            }

            yield return Wait(0.4f);
        }

        if (Blocked())
        {
            throw new ApiException(409, "a modal stayed in the way for 20 s (GET /modal)");
        }
    }

    private IEnumerator Face(Vector3 point)
    {
        Autopilot.Instance.Face(point, 1.5f);
        while (Autopilot.Instance.Current == Autopilot.Status.Walking)
        {
            yield return null;
        }

        yield return null;
    }

    private IEnumerator EquipCan()
    {
        if (Garden.CanInHand())
        {
            yield break;
        }

        Item can = Garden.CanItem() ?? throw new ApiException(409, "no watering can among the tools: debug_unlock {key: Unlock_Watering_Can_Level_1} (Farmer Cotton gives it in the story)");
        PlayerHandManager hands = Garden.Hands();
        hands.EquipTool(can);
        Step($"equipped the {Inventories.ItemName(can)} (PlayerHandManager.EquipTool, as the tool wheel does)");
        float until = Time.realtimeSinceStartup + 3f;
        while ((Garden.LiveCan() == null || !Garden.CanInHand()) && Time.realtimeSinceStartup < until)
        {
            yield return null;
        }

        yield return Wait(0.4f); // the equip animation
        if (Garden.LiveCan() == null)
        {
            throw new ApiException(409, "the watering can did not come out (no ToolWateringCan in hand)");
        }
    }

    // ================================================================ water

    private IEnumerator Water()
    {
        yield return ClearModals();
        yield return EquipCan();
        bool full = m_Request.Bool("full", false);
        bool all = m_Request.Bool("all", false);
        string only = m_Request.Str("bed");
        List<Garden.Bed> beds = Garden.Beds();
        List<Gardenable> plants = Garden.Plants();
        List<Garden.Bed> todo = beds
            .Where(b => only == null ? (all || plants.Any(p => Clock.Safe(() => p.GardenableAspectInstance.GrowthMedium) == b.Aspect)) : (b.Index.ToString() == only || b.Id == only))
            .Where(b => full ? b.Water < b.Max - 0.01f : !b.Watered)
            .OrderBy(b => Autopilot.Flat(Player().transform.position, b.Bounds.center))
            .ToList();
        if (todo.Count == 0)
        {
            m_Outcome = only != null ? $"bed {only} needs no water" : beds.Count == 0 ? "no garden beds are loaded (walk or warp to the garden)" :
                all ? "every bed is watered" : "every bed with plants in it is watered" + (beds.Any(b => !b.Watered) ? $" ({beds.Count(b => !b.Watered)} empty bed(s) are dry: all: true waters them too)" : "");
            yield break;
        }

        Step($"{todo.Count} bed(s) to water: {string.Join(", ", todo.Select(b => $"#{b.Index} {b.Water:0.#}/{b.Needed:0.#}"))}");
        foreach (Garden.Bed bed in todo)
        {
            yield return WaterBed(bed, full);
        }

        List<Garden.Bed> after = Garden.Beds();
        int skipped = todo.Count(t => !after.Any(b => b.Aspect == t.Aspect && b.Watered));
        m_Outcome = $"watered {after.Count(b => todo.Any(t => t.Aspect == b.Aspect) && b.Watered)} of {todo.Count} bed(s)" + (skipped > 0 ? $" ({skipped} not: see results)" : "") + "; " +
                    $"can {Garden.CanWater(Garden.CanItem())?.WaterLevel:0.##} left";
    }

    private IEnumerator WaterBed(Garden.Bed bed, bool full)
    {
        float before = bed.Water;
        float target = full ? bed.Max - 0.01f : bed.Needed;
        int refills = 0;
        float poured = 0f;
        List<string> notes = new();
        List<Vector3> avoid = new();
        int rivals = 0;
        // From far away (NavMesh paths come back partial past a few tens of metres) walk to the garden first
        if (Autopilot.Flat(Player().transform.position, bed.Bounds.center) > 25f)
        {
            Step($"walking to bed #{bed.Index}, {Autopilot.Flat(Player().transform.position, bed.Bounds.center):0} m away");
            Vector3 near = NavMesh.SamplePosition(bed.Bounds.center, out NavMeshHit nh, 3f, NavMesh.AllAreas) ? nh.position : bed.Bounds.center;
            yield return WalkTo(near, 2.5f, closeEnough: 10f, soft: true);
        }

        for (int attempt = 1; attempt <= 6 && bed.Water < target; attempt++)
        {
            WateringCanAspect.Instance can = Garden.CanWater(Garden.CanItem());
            if (can == null || can.IsEmpty || can.WaterLevel < Mathf.Min(1f, can.WaterCapacity * 0.1f))
            {
                if (refills >= 2)
                {
                    throw new ApiException(409, "the can is empty again after two refills");
                }

                yield return Refill();
                refills++;
                yield return EquipCan();
            }

            (Vector3 stand, Vector3 aim, Vector3 face)? spot = StandFor(bed, avoid);
            if (spot == null)
            {
                string why = $"no spot beside bed #{bed.Index} that the hobbit can reach on foot from here (a complete NavMesh path) and from which the spout (about {s_Reach:0.00} m ahead) lands on its soil";
                notes.Add(why);
                Step(why + "; skipping it");
                break;
            }

            Step($"bed #{bed.Index} ({bed.Water:0.##}/{bed.Needed:0.##}): standing at {Autopilot.Fmt(spot.Value.stand)} to pour onto {Autopilot.Fmt(spot.Value.aim)}");
            yield return ClearModals();
            yield return WalkTo(spot.Value.stand, 0.2f, closeEnough: 0f, soft: true);
            if (m_WalkError != null)
            {
                Step(m_WalkError + "; trying another spot");
                avoid.Add(spot.Value.stand);
                continue;
            }

            yield return Face(spot.Value.face);
            yield return EquipCan();

            // Use goes to whatever the game highlights (an NPC, a story look-at prompt) instead of the can
            string rival = Highlighted();
            InputManager.IInteractable touched = Clock.Safe(() => InputManager.Instance?.Interaction?.TouchedInteractable);
            if (touched?.GameObject != null && touched.GameObject.transform.IsChildOf(bed.Medium.transform))
            {
                rival = null; // the bed itself
            }

            if (rival != null)
            {
                rivals++;
                if (rivals <= 2)
                {
                    Step($"the game highlights {rival} here, so Use would go to it, not the can; trying another spot");
                    avoid.Add(spot.Value.stand);
                    continue;
                }

                if (!rival.Contains("LE_"))
                {
                    throw new ApiException(409, $"every spot beside bed #{bed.Index} has {rival} highlighted: Use would go to it, not the can");
                }

                Step($"a story look-at prompt ({rival}) wins the highlight on every side: using it once, as a player would");
                VirtualGamepad.Instance.Tap("Interaction/Use", 0.05f);
                yield return Wait(1f);
                yield return RunMonologue(rival);
                continue;
            }

            // Hold Use: a long use after the game's hold time; the can pours every frame it is held. Pouring is judged by the
            // bed's water rising, not the can's nominal rate (the bed got about a third of it per second in testing)
            float startLevel = bed.Water;
            VirtualGamepad.Instance.HoldDown("Interaction/Use");
            float holdStart = Time.realtimeSinceStartup;
            float pourStart = -1f;
            float lastRise = holdStart;
            float lastLevel = startLevel;
            bool missed = false;
            Vector3? landed = null;
            List<GrowthMedium> splash = null;
            while (true)
            {
                yield return null;
                float now = Time.realtimeSinceStartup;
                ToolWateringCan live = Garden.LiveCan();
                if (live == null)
                {
                    notes.Add("the can went out of hand while pouring");
                    break;
                }

                if (live.m_Watering && pourStart < 0f)
                {
                    pourStart = now;
                    Step($"pouring after {pourStart - holdStart:0.00} s of holding Use");
                }

                if (live.m_Watering && Garden.SpoutHit(live, out RaycastHit hit))
                {
                    landed = hit.point;
                    splash = Garden.SplashBeds(live, hit.point);
                    Transform p = Player().transform;
                    Vector3 fwd = p.forward;
                    fwd.y = 0f;
                    fwd.Normalize();
                    Vector3 rel = hit.point - p.position;
                    float reach = Vector3.Dot(rel, fwd);
                    float side = Vector3.Dot(rel, Vector3.Cross(Vector3.up, fwd));
                    if (reach > 0.1f && reach < 2.5f)
                    {
                        s_Reach = reach;
                        s_Side = side;
                        s_ReachMeasured = true;
                    }
                }

                if (bed.Water > lastLevel + 0.0001f)
                {
                    lastLevel = bed.Water;
                    lastRise = now;
                }

                if (bed.Water >= target)
                {
                    break;
                }

                if (Garden.CanWater(Garden.CanItem())?.IsEmpty == true)
                {
                    notes.Add("the can ran dry");
                    break;
                }

                if (pourStart > 0f && now - pourStart > 1.5f && bed.Water <= startLevel + 0.0001f)
                {
                    missed = true;
                    break;
                }

                if (pourStart > 0f && bed.Water > startLevel && now - lastRise > 2f)
                {
                    notes.Add("the water stopped reaching the bed");
                    break;
                }

                if (pourStart < 0f && now - holdStart > 3f)
                {
                    notes.Add($"no pour after 3 s of holding Use (at water source: {live.m_IsAtWaterSource}, refilling: {live.m_Refilling})");
                    break;
                }

                if (now - holdStart > 90f)
                {
                    notes.Add("poured for 90 s");
                    break;
                }
            }

            VirtualGamepad.Instance.ReleaseButton("Interaction/Use");
            poured += Mathf.Max(0f, bed.Water - startLevel);
            yield return Wait(0.4f);
            if (InDialogue())
            {
                // The hold went to something that talks (a look-at prompt that came into reach): finish it and try again
                Step("Use started a dialogue instead of pouring");
                yield return RunMonologue("the dialogue Use opened");
                avoid.Add(spot.Value.stand);
                continue;
            }

            if (missed)
            {
                Step($"the water lands at {(landed.HasValue ? Autopilot.Fmt(landed.Value) : "?")} (beds splashed: {splash?.Count ?? 0}), not on bed #{bed.Index}; " +
                     $"spout reach now {s_Reach:0.00} m ahead, {s_Side:0.00} m to the side; moving");
            }
            else
            {
                Step($"bed #{bed.Index}: water {startLevel:0.##} → {bed.Water:0.##}" + (bed.Water >= target ? " (watered)" : ""));
            }
        }

        m_Results.Add(new
        {
            bed = bed.Index,
            before = Json.R(before),
            after = Json.R(bed.Water),
            needed = Json.R(bed.Needed),
            watered = bed.Watered,
            poured = Json.R(poured),
            refills,
            notes,
        });
        if (bed.Water < target)
        {
            Step($"bed #{bed.Index} still short of water ({bed.Water:0.##}/{target:0.##})");
        }
    }

    /// <summary>
    /// A walkable stand point beside the bed and the point on its soil the spout lands on from there, facing it. The
    /// spout's landing point relative to the hobbit (reach ahead, offset to the side) is measured on the first pour.
    /// </summary>
    private (Vector3 stand, Vector3 aim, Vector3 face)? StandFor(Garden.Bed bed, List<Vector3> avoid = null)
    {
        Player player = Player();
        int mask = player.Movement.NavAgent != null ? player.Movement.NavAgent.areaMask : NavMesh.AllAreas;
        Bounds b = bed.Bounds;
        // The splash wets every bed within its radius of where the water lands, so landing just inside the edge is enough
        Bounds inner = b;
        inner.Expand(new Vector3(-Mathf.Min(0.12f, b.size.x * 0.3f), 0f, -Mathf.Min(0.12f, b.size.z * 0.3f)));
        List<Garden.Bed> all = Garden.Beds();
        List<(Vector3 stand, Vector3 aim, float score)> found = new();
        float maxR = Mathf.Max(b.extents.x, b.extents.z) + s_Reach + 1f;
        for (float r = 0.3f; r <= maxR; r += 0.15f)
        {
            for (int i = 0; i < 36; i++)
            {
                float a = i * Mathf.PI * 2f / 36f;
                Vector3 dir = new(Mathf.Cos(a), 0f, Mathf.Sin(a));
                Vector3 p = new Vector3(b.center.x, b.min.y, b.center.z) + dir * r;
                if (p.x > b.min.x - 0.3f && p.x < b.max.x + 0.3f && p.z > b.min.z - 0.3f && p.z < b.max.z + 0.3f)
                {
                    continue; // on or against the bed
                }

                if (!NavMesh.SamplePosition(p, out NavMeshHit hit, 0.3f, mask) || Autopilot.Flat(hit.position, p) > 0.2f)
                {
                    continue;
                }

                // Facing the aim point from the stand point, the spout lands reach ahead and side across
                Vector3 stand = hit.position;
                if (!ClearOfBeds(all, stand, 0.28f) || (avoid != null && avoid.Any(v => Autopilot.Flat(v, stand) < 0.6f)))
                {
                    continue;
                }

                Vector3 facing = -dir;
                Vector3 aim = stand + facing * s_Reach + Vector3.Cross(Vector3.up, facing) * s_Side;
                Vector3 aimFlat = new(aim.x, inner.center.y, aim.z);
                if (!inner.Contains(new Vector3(aimFlat.x, inner.center.y, aimFlat.z)) ||
                    Garden.SoilAt(new List<Garden.Bed> { bed }, aim, out Vector3 surface, out _) != bed)
                {
                    continue;
                }

                float score = Autopilot.Flat(player.transform.position, stand) + Vector3.Distance(new Vector3(surface.x, 0, surface.z), new Vector3(b.center.x, 0, b.center.z)) * 0.5f;
                found.Add((stand, surface, score));
            }
        }

        if (found.Count == 0)
        {
            return null;
        }

        // The best-scored stand a complete NavMesh path reaches (a pocket between beds and a wall can be unreachable)
        NavMeshPath path = new();
        (Vector3 s, Vector3 t, float _) = found.OrderBy(f => f.score).Take(40)
            .FirstOrDefault(f => Autopilot.Flat(player.transform.position, f.stand) < 0.3f ||
                                 (NavMesh.CalculatePath(player.transform.position, f.stand, mask, path) && path.status == NavMeshPathStatus.PathComplete));
        if (s == default && t == default)
        {
            return null;
        }

        // Face a point beyond the aim along the same line, so the side offset carries the spout onto the aim
        Vector3 face = s + (t - s - Vector3.Cross(Vector3.up, (t - s).normalized) * s_Side).normalized * 2f;
        return (s, t, new Vector3(face.x, t.y, face.z));
    }

    private IEnumerator RefillOnly()
    {
        yield return ClearModals();
        yield return EquipCan();
        WateringCanAspect.Instance water = Garden.CanWater(Garden.CanItem());
        float before = water?.WaterLevel ?? 0f;
        if (water != null && water.WaterLevel >= water.WaterCapacity - 0.001f && !m_Request.Bool("force", false))
        {
            m_Outcome = $"the can is already full ({water.WaterLevel:0.##} of {water.WaterCapacity:0.##})";
            yield break;
        }

        yield return Refill(m_Request.Bool("force", false));
        m_Outcome = $"the can: {before:0.##} → {Garden.CanWater(Garden.CanItem())?.WaterLevel:0.##}";
    }

    private IEnumerator Refill(bool evenIfFull = false)
    {
        WateringCanAspect.Instance water = Garden.CanWater(Garden.CanItem());
        if (water != null && water.WaterLevel >= water.WaterCapacity - 0.001f && !evenIfFull)
        {
            yield break;
        }

        Player player = Player();
        List<(Vector3 stand, Vector3 facing, float distance)> stands = Garden.RefillStands(player.transform.position, m_Request.Float("waterRadius", 150f), 6);
        if (stands.Count == 0)
        {
            throw new ApiException(409, $"the can needs water and no bank within {m_Request.Float("waterRadius", 150f):0} m lets the can reach water (no WaterCollider ahead of any walkable spot)");
        }

        foreach ((Vector3 stand, Vector3 facing, float distance) in stands.Take(3))
        {
            Step($"refilling: walking {distance:0} m to the water's edge at {Autopilot.Fmt(stand)}");
            yield return WalkTo(stand, 0.25f);
            yield return Face(stand + facing * 2f);
            yield return EquipCan();
            ToolWateringCan live = Garden.LiveCan();
            // The game's own check runs every frame while the can is held (PlayerIsAtWaterSource); nudge forward if it does not see water yet
            for (int nudge = 0; nudge < 3 && live != null && !live.m_IsAtWaterSource; nudge++)
            {
                Autopilot.Instance.MoveDirection(new Vector2(facing.x, facing.z), 0.25f, false);
                while (Autopilot.Instance.Current == Autopilot.Status.Walking)
                {
                    yield return null;
                }

                yield return Wait(0.2f);
            }

            if (live == null || !live.m_IsAtWaterSource)
            {
                Step("the can does not see water from here (ToolWateringCan.m_IsAtWaterSource false); trying the next spot");
                continue;
            }

            float level = Garden.CanWater(Garden.CanItem())?.WaterLevel ?? 0f;
            // A tap of Use: the can's quick use refills while it sees water. If the refill animation has not started
            // within a second (seen once: the first tap after walking up did nothing), tap again
            for (int tap = 1; tap <= 3; tap++)
            {
                VirtualGamepad.Instance.Tap("Interaction/Use", 0.05f);
                float started = Time.realtimeSinceStartup + 1.2f;
                while (Time.realtimeSinceStartup < started && !(Garden.LiveCan()?.m_Refilling ?? false) && (Garden.CanWater(Garden.CanItem())?.WaterLevel ?? 0f) <= level)
                {
                    yield return null;
                }

                if ((Garden.LiveCan()?.m_Refilling ?? false) || (Garden.CanWater(Garden.CanItem())?.WaterLevel ?? 0f) > level)
                {
                    if (tap > 1)
                    {
                        Step($"the refill started on tap {tap}");
                    }

                    break;
                }
            }

            float until = Time.realtimeSinceStartup + 6f;
            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
                WateringCanAspect.Instance w = Garden.CanWater(Garden.CanItem());
                if (w != null && w.WaterLevel >= w.WaterCapacity - 0.001f)
                {
                    break;
                }
            }

            WateringCanAspect.Instance after = Garden.CanWater(Garden.CanItem());
            if (after != null && after.WaterLevel >= after.WaterCapacity - 0.001f)
            {
                Step($"refilled: {level:0.##} → {after.WaterLevel:0.##} (a tap of Use at the water: the refill animation)");
                m_Results.Add(new { refill = true, at = Json.V(Player().transform.position), before = Json.R(level), after = Json.R(after.WaterLevel) });
                yield break;
            }

            Step($"the tap of Use did not refill the can (level {after?.WaterLevel:0.##}); trying the next spot");
        }

        throw new ApiException(409, "could not refill the can at any of the nearest banks");
    }

    // ================================================================ harvest

    private IEnumerator Harvest()
    {
        string only = m_Request.Str("plant");
        int max = m_Request.Int("count", int.MaxValue);
        int done = 0;
        HashSet<Gardenable> tried = new();
        while (done < max)
        {
            Player player = Player();
            Gardenable next = Garden.Plants()
                .Where(p => !tried.Contains(p) && p.GardenableAspectInstance.IsHarvestable && (only == null || Garden.Matches(p.ItemType, only)))
                .OrderBy(p => Autopilot.Flat(player.transform.position, p.transform.position))
                .FirstOrDefault();
            if (next == null)
            {
                break;
            }

            tried.Add(next);
            string name = Garden.PlantName(next);
            if (!Clock.Safe(() => next.CheckSpaceInInventory()))
            {
                throw new ApiException(409, $"the {name}'s produce does not fit the backpack: the game does not let Use harvest it (Gardenable.AllowInteraction)");
            }

            // A tool in hand that blocks harvesting by hand: put it away, as the player would
            InputManager.IHoldable held = Forageables.Held();
            if (held != null && !Clock.Safe(() => next.CanShowAsInteractable(held, out _)) && Clock.Safe(() => next.CanShowAsInteractable(null, out _)))
            {
                Step($"putting away the tool in hand: it blocks harvesting the {name} by hand");
                Garden.Hands()?.UnEquipTool();
                yield return Wait(0.5f);
            }

            yield return ClearModals();
            int version = GardenWatch.Version;
            Target target = new() { Kind = "object", Name = name, Transform = next.transform, Source = "garden" };
            Step($"harvesting the {name} at {Autopilot.Fmt(next.transform.position)}");
            Approach.Instance.Begin(target, interact: true, tolerance: 0.7f, run: m_Request.Bool("run", true), stuckSeconds: 8f, timeout: Mathf.Min(120f, m_Deadline - Time.realtimeSinceStartup));
            while (Approach.Instance.Running)
            {
                yield return null;
            }

            // In a shared world (the Multiplayer mod) a player who does not decide the garden's area harvests with the area
            // authority's answer, about half a second after Use: wait up to 4 s for it
            float harvestBy = Time.realtimeSinceStartup + 4f;
            yield return Wait(0.5f);
            while (!GardenWatch.Since(version).Any(e => e.kind == "harvested") && Time.realtimeSinceStartup < harvestBy)
            {
                yield return null;
            }

            var harvested = GardenWatch.Since(version).Where(e => e.kind == "harvested").ToList();
            object approach = Approach.Instance.Summary();
            if (harvested.Count > 0)
            {
                done++;
                m_Results.Add(new { plant = name, harvested = harvested.Select(h => h.what).ToList(), quality = harvested.Max(h => h.quality), stillThere = next != null && next.isActiveAndEnabled });
                Step($"harvested {string.Join(", ", harvested.Select(h => h.what))}");
            }
            else
            {
                m_Results.Add(new { plant = name, harvested = (List<string>)null, approach });
                Step($"nothing harvested from the {name}: {Approach.Instance.Message}");
            }
        }

        int ripe = Garden.Plants().Count(p => p.GardenableAspectInstance.IsHarvestable);
        m_Outcome = done == 0
            ? (tried.Count == 0 ? "nothing is ripe" + (only != null ? $" matching '{only}'" : "") : $"tried {tried.Count} ripe plant(s), harvested none")
            : $"harvested {done} plant(s); {ripe} ripe left";
        if (done == 0 && tried.Count > 0)
        {
            throw new ApiException(409, m_Outcome);
        }
    }

    // ================================================================ plant

    private static BackpackInventoryScreen InventoryScreen() =>
        Object.FindObjectsOfType<BackpackInventoryScreen>().FirstOrDefault(s => s != null && s.isActiveAndEnabled && s is not FishingInventoryScreen);

    private IEnumerator Plant()
    {
        bool force = m_Request.Bool("force", false);
        string seedName = m_Request.Str("seed");
        Item seed = Garden.Seeds().FirstOrDefault(i => Garden.Matches(i.ItemType, seedName) || Garden.Matches(Garden.PlantOf(i.ItemType), seedName));
        if (seed == null)
        {
            throw new ApiException(404, $"no {(seedName != null ? $"'{seedName}' " : "")}seeds in the Seed Bag (debug_give {{item: \"... Seeds\"}}); it holds: " +
                                        string.Join(", ", Garden.Seeds().GroupBy(i => Inventories.ItemName(i)).Select(g => $"{g.Key} ×{g.Count()}")));
        }

        ItemType seedType = seed.ItemType;
        ItemType plantType = Garden.PlantOf(seedType);
        string seedLabel = Inventories.ItemName(seedType) ?? seedType.name;
        int seedsBefore = Garden.Seeds().Count(i => i.ItemType == seedType);
        GardenableAspect plantAspect = plantType?.GetAspect<GardenableAspect>();
        if (plantAspect != null && !plantAspect.PlantableSeasons.IsAvailableIn(Garden.Season()))
        {
            string why = $"{seedLabel} is out of season: planted in {string.Join(", ", Garden.Seasons(plantAspect.PlantableSeasons))}; it is {Garden.Season()}";
            if (!force)
            {
                throw new ApiException(409, why + " (the game refuses the pick in the Seed Bag with its season alert; {force: true} tries anyway to show it)");
            }

            Step(why + "; trying anyway (force)");
        }

        // Where to plant
        List<Garden.Bed> beds = Garden.Beds();
        List<Gardenable> plants = Garden.Plants();
        List<Vector3> spots = new();
        if (m_Request.Has("x") && m_Request.Has("z"))
        {
            Vector3 point = new(m_Request.Float("x", 0f), m_Request.Float("y", float.NaN), m_Request.Float("z", 0f));
            if (float.IsNaN(point.y))
            {
                // The ground (or bed) under x, z: the top surface a ray from high above meets
                point.y = Physics.Raycast(new Vector3(point.x, 500f, point.z), Vector3.down, out RaycastHit ground, 1000f, DecorationManager.Instance.PlaceableLayerMask, QueryTriggerInteraction.Ignore)
                    ? ground.point.y
                    : Player().transform.position.y;
            }

            spots.Add(point);
        }
        else
        {
            int count = Mathf.Clamp(m_Request.Int("count", 1), 1, 30);
            count = Mathf.Min(count, seedsBefore);
            string bedText = m_Request.Str("bed");
            IEnumerable<Garden.Bed> candidates = beds.Where(b => Garden.InHomestead(b.Bounds.center));
            if (bedText != null)
            {
                Garden.Bed named = beds.FirstOrDefault(b => b.Index.ToString() == bedText || b.Id == bedText)
                                   ?? throw new ApiException(404, $"no bed '{bedText}': beds are 0..{beds.Count - 1} (GET /garden)");
                if (!Garden.InHomestead(named.Bounds.center))
                {
                    throw new ApiException(409, $"bed #{named.Index} ({named.Name} at {Autopilot.Fmt(named.Bounds.center)}) is outside the garden (the homestead " +
                                                "boundary): decorate mode drops the ray's hits outside it, so the game cannot plant there");
                }

                candidates = candidates.Where(b => b == named);
            }

            foreach (Garden.Bed b in candidates.OrderBy(b => Autopilot.Flat(Player().transform.position, b.Bounds.center)))
            {
                if (spots.Count >= count)
                {
                    break;
                }

                spots.AddRange(Garden.FreeSpots(beds, plants, b, plantType, count - spots.Count, ignoreSeason: force));
            }

            if (spots.Count == 0)
            {
                throw new ApiException(409, $"no free spot for {seedLabel} on {(bedText != null ? $"bed {bedText}" : "any bed in the garden")} " +
                                            $"(each plant keeps others {Garden.NoPlantingRadius(plantType):0.00} m + their own radius away; GET /garden?spots=true lists free spots)");
            }
        }

        List<object> checks = spots.Select(s => (object)new { spot = Json.V(s), problem = Garden.PlantProblem(beds, plants, plantType, s, out Garden.Bed on, out _), bed = on?.Index }).ToList();
        Step($"planting {spots.Count} × {seedLabel} ({Garden.PlantName(plantType)}) at {string.Join(", ", spots.Select(Autopilot.Fmt))}");

        // Into the garden, beside the first spot
        yield return ClearModals();
        Player player = Player();
        Vector3 first = spots[0];
        Vector3? stand = PlantingStand(beds, player, first);
        if (stand == null)
        {
            Step($"already in the garden {Autopilot.Flat(player.transform.position, first):0.0} m from {Autopilot.Fmt(first)}");
        }
        else
        {
            yield return WalkTo(stand.Value, 0.4f, closeEnough: 2.5f);
            yield return Face(first);
        }

        DecorationManager manager = DecorationManager.Instance;
        float canPlantBy = Time.realtimeSinceStartup + 1f;
        while (!manager.CanPlantDecorate && Time.realtimeSinceStartup < canPlantBy)
        {
            yield return null;
        }

        if (!manager.CanPlantDecorate && !force)
        {
            throw new ApiException(409, "planting is not available here: the player is not inside the garden (DecorationManager.CanPlantDecorate false; the homestead boundary) " +
                                        "— the game refuses the seed pick with its garden-bed alert; {force: true} tries anyway to show it");
        }

        // The backpack: Interaction/Inventory on the pad (Y), then the Seed Bag tab
        yield return ClearModals();
        if (InventoryScreen() == null)
        {
            VirtualGamepad.Instance.Tap("Interaction/Inventory", 0.05f);
            float until = Time.realtimeSinceStartup + 4f;
            while (InventoryScreen() == null && Time.realtimeSinceStartup < until)
            {
                yield return null;
            }
        }

        BackpackInventoryScreen screen = InventoryScreen() ?? throw new ApiException(409, "the backpack did not open (Interaction/Inventory)");
        Step("opened the backpack (pad Interaction/Inventory)");
        yield return Wait(0.3f);
        screen.ClickSeedBagTab();
        Grids.Entry cell = null;
        float tabBy = Time.realtimeSinceStartup + 3f;
        while (cell == null && Time.realtimeSinceStartup < tabBy)
        {
            yield return null;
            cell = Grids.Scan().FirstOrDefault(e => e.Kind == "item" && e.Cell != null && e.Cell.transform.IsChildOf(screen.transform) &&
                                                     e.Cell is IGridItem g && g.IndexItem != null && g.IndexItem.Count > 0 && g.IndexItem.Top.ItemType == seedType);
        }

        if (cell == null)
        {
            screen.ClickClose();
            throw new ApiException(409, $"the Seed Bag tab shows no {seedLabel} cell");
        }

        Step($"Seed Bag tab (the screen's own tab switch); picking {seedLabel} ×{cell.Count}");
        Grids.Select(cell);
        yield return null;
        yield return null;
        cell.PickAction?.Invoke();
        float decorBy = Time.realtimeSinceStartup + 4f;
        while (!(Decorate.Moving() is { } m && Clock.Safe(() => m.IsPlacingSeed)) && Time.realtimeSinceStartup < decorBy)
        {
            yield return null;
        }

        if (!(Decorate.Moving() is { } moving && Clock.Safe(() => moving.IsPlacingSeed)))
        {
            BackpackInventoryScreen still = InventoryScreen();
            string refusal = still == null ? "the screen closed but planting mode did not start"
                : !still.AllowedToPlantSeed ? "the game refused: not inside the garden (its garden-bed alert showed; DecorationManager.CanPlantDecorate false)"
                : !still.m_SeedInSeason ? "the game refused: the seed is out of season (its season alert showed)"
                : "planting mode did not start after the pick";
            still?.ClickClose();
            m_Results.Add(new { refused = refusal, checks });
            throw new ApiException(409, refusal);
        }

        Step("planting mode: state Decorate with the seed as the moving placeable (PlantingDecorationMode)");
        yield return Wait(0.3f);

        int planted = 0;
        foreach (Vector3 spot in spots)
        {
            yield return ClearModals();
            string pre = Garden.PlantProblem(Garden.Beds(), Garden.Plants(), plantType, spot, out Garden.Bed onBed, out Vector3 surface);
            DecorateAim.Set(new Vector3(spot.x, surface.y, spot.z), "above", 1.5f);
            yield return Wait(0.15f);
            int frame = Time.frameCount;
            while (Time.frameCount < frame + 3)
            {
                yield return null;
            }

            PlacementWatch.Check check = PlacementWatch.Last;
            object verdict = PlacementWatch.DescribeLast();
            if (check == null || !check.Valid)
            {
                string reason = check?.Message ?? check?.MessageKey ?? "invalid";
                if (!force)
                {
                    m_Results.Add(new { spot = Json.V(spot), planted = false, gameSays = verdict, ourCheck = pre });
                    Step($"the game will not plant at {Autopilot.Fmt(spot)}: {reason} ({check?.MessageKey}); our check: {pre ?? "ok"}");
                    continue;
                }

                Step($"the game marks {Autopilot.Fmt(spot)} invalid ({check?.MessageKey}); pressing Pick anyway (force)");
            }

            int gardenVersion = GardenWatch.Version;
            int placementVersion = PlacementWatch.Version;
            VirtualGamepad.Instance.Tap("Decorate/Pick", 0.05f);
            float until = Time.realtimeSinceStartup + 2.5f;
            while (GardenWatch.Version == gardenVersion && PlacementWatch.Version == placementVersion && Time.realtimeSinceStartup < until)
            {
                yield return null;
            }

            yield return Wait(0.3f);
            // In a shared world (the Multiplayer mod) a player who does not decide the garden's area plants with the area
            // authority's answer, about half a second after the seed is placed: wait for it when the seed was placed
            if (!GardenWatch.Since(gardenVersion).Any(e => e.kind == "planted") && PlacementWatch.Since(placementVersion).Any(e => e.kind == "placed"))
            {
                float answerBy = Time.realtimeSinceStartup + 4f;
                while (!GardenWatch.Since(gardenVersion).Any(e => e.kind == "planted") && Time.realtimeSinceStartup < answerBy)
                {
                    yield return null;
                }
            }

            var plantedEvents = GardenWatch.Since(gardenVersion).Where(e => e.kind == "planted").ToList();
            if (plantedEvents.Count > 0)
            {
                planted++;
                m_Results.Add(new { spot = Json.V(spot), planted = true, plant = plantedEvents[0].what, bed = plantedEvents[0].bed, position = plantedEvents[0].where.HasValue ? Json.V(plantedEvents[0].where.Value) : null });
                Step($"planted {plantedEvents[0].what} at {(plantedEvents[0].where.HasValue ? Autopilot.Fmt(plantedEvents[0].where.Value) : "?")} (bed #{plantedEvents[0].bed})");
            }
            else
            {
                object last = PlacementWatch.Events.LastOrDefault();
                m_Results.Add(new { spot = Json.V(spot), planted = false, gameSays = PlacementWatch.DescribeLast(), events = last, ourCheck = pre });
                Step($"Pick did not plant at {Autopilot.Fmt(spot)}: {PlacementWatch.Last?.Message ?? PlacementWatch.Last?.MessageKey ?? "no placement event"}");
            }

            // After a planting the game takes the next seed of the kind out of the bag as the new moving placeable (or a
            // 'no seeds' proxy when none are left), so the bag's count now is one short: compare with the count before
            if (planted >= seedsBefore && planted < spots.Count)
            {
                Step("no more of these seeds: every one the Seed Bag held is planted");
                break;
            }
        }

        DecorateAim.Clear();
        if (m_Request.Bool("leave", true))
        {
            yield return ClearModals();
            List<string> steps = new();
            yield return Decorate.LeaveRoutine(steps);
            foreach (string s in steps)
            {
                Step(s);
            }
        }

        int seedsAfter = Garden.Seeds().Count(i => i.ItemType == seedType);
        m_Outcome = $"planted {planted} of {spots.Count} {seedLabel}; Seed Bag {seedsBefore} → {seedsAfter}";
        if (planted == 0)
        {
            throw new ApiException(409, m_Outcome + ": " + string.Join("; ", m_Steps.Where(s => s.Contains("will not plant") || s.Contains("did not plant")).Select(s => s.Substring(s.IndexOf(' ') + 1))));
        }
    }

    /// <summary>
    /// Where to stand to plant at a spot: nowhere new when the player is already in the garden within 2.2 m of it;
    /// else the nearest walkable point in the garden, clear of the beds, that a complete NavMesh path reaches.
    /// </summary>
    private static Vector3? PlantingStand(List<Garden.Bed> beds, Player player, Vector3 spot)
    {
        Vector3 at = player.transform.position;
        if (Garden.InHomestead(at) && Autopilot.Flat(at, spot) <= 2.2f && ClearOfBeds(beds, at, 0.2f))
        {
            return null;
        }

        int mask = player.Movement.NavAgent != null ? player.Movement.NavAgent.areaMask : NavMesh.AllAreas;
        List<Vector3> candidates = new();
        for (float r = 0.8f; r <= 3f; r += 0.3f)
        {
            for (int i = 0; i < 24; i++)
            {
                float a = i * Mathf.PI * 2f / 24f;
                Vector3 p = spot + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * r;
                if (NavMesh.SamplePosition(p, out NavMeshHit hit, 0.3f, mask) && Garden.InHomestead(hit.position) && ClearOfBeds(beds, hit.position, 0.45f))
                {
                    candidates.Add(hit.position);
                }
            }
        }

        NavMeshPath path = new();
        foreach (Vector3 c in candidates.OrderBy(c => Autopilot.Flat(at, c)).Take(12))
        {
            if (NavMesh.CalculatePath(at, c, mask, path) && path.status == NavMeshPathStatus.PathComplete)
            {
                return c;
            }
        }

        return candidates.OrderBy(c => Autopilot.Flat(at, c)).Cast<Vector3?>().FirstOrDefault();
    }

    public object Summary() => new
    {
        running = m_Running,
        mode = m_Mode,
        phase = m_Phase,
        outcome = m_Outcome,
        error = m_Error,
        elapsed = m_Phase == "idle" ? 0f : Json.R((m_Running ? Time.realtimeSinceStartup : m_End) - m_Start),
        results = m_Results.ToList(),
        spoutReach = s_ReachMeasured ? new { ahead = Json.R(s_Reach), side = Json.R(s_Side) } : null,
        steps = m_Steps.ToList(),
    };
}
