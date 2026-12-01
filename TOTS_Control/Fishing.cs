using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TotS;
using TotS.Fishing;
using TotS.Items;
using UnityEngine;
using UnityEngine.AI;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// Reads the fishing minigame (<see cref="FishingController"/>) and helps with the one step that is too quick for HTTP
/// round trips: pressing Hook inside the bite window. Every press goes through the virtual gamepad, as a player's would.
/// The whole catch and the reeling autopilot are <see cref="FishJob"/>; catches are recorded by <see cref="FishingWatch"/>.
///
/// The game's flow, with the rod equipped: hold Use (A) to charge the cast, release to cast; wait for a bite; press Hook (A)
/// within the fish's <c>BiteLeniency</c> once it bites (ReadyForStrike) — pressing while it only nibbles scares it off;
/// then hold Reel (A or right trigger) to pull it in while keeping line tension under the maximum, and hold the left
/// stick in the arc that matches the fish's side (the stick's own angle, whatever the camera does).
/// </summary>
internal static class Fishing
{
    internal static FishingController Controller() =>
        Singleton<FishingController>.TryGetInstance(out FishingController controller) && controller != null
            ? controller
            : throw new ApiException(409, "no fishing controller (load a world first)");

    internal static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

    internal static float MaxTension(FishingController c)
    {
        try
        {
            return c.m_FishingUpgradeController.EquippedLineUpgrade.MaxLineTension;
        }
        catch (Exception)
        {
            return 0f; // no rod set up yet
        }
    }

    private static FishingRodUpgradeRod RodUpgrade(FishingController c)
    {
        try
        {
            return c.m_FishingUpgradeController != null ? c.m_FishingUpgradeController.EquippedRodUpgrade : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static float MinCast(FishingController c) => RodUpgrade(c)?.MinDistanceCast ?? 3f;

    internal static float MaxCast(FishingController c) => RodUpgrade(c)?.MaxDistanceCast ?? 8f;

    /// <summary>Degrees the hobbit turns per frame at full left stick while the cast charges (not scaled by frame time).</summary>
    internal static float TurnPerFrame(FishingController c) => RodUpgrade(c)?.CastingTurnModifier ?? 1f;

    internal static string FishName(Fishable fishable) =>
        fishable == null ? null : Inventories.ItemName(fishable.ItemType) ?? (fishable.ItemType != null ? fishable.ItemType.name : fishable.name);

    internal static Vector3 ShadowPosition(MysteryFishable m) =>
        m.m_AttractionRangeFishingTarget != null ? m.m_AttractionRangeFishingTarget.transform.position : m.transform.position;

    // ---- tools ----

    internal static bool IsRod(Item item) => item != null && item.TryGetAspect<ToolAspect>(out ToolAspect tool) && tool.ToolType == TotS.ToolType.FishingRod;

    private static string ToolName(Item item) => item == null ? null : Inventories.ItemName(item) ?? item.ItemType?.name;

    private static string ToolTypeName(Item item) => item != null && item.TryGetAspect<ToolAspect>(out ToolAspect tool) ? tool.ToolType.ToString() : null;

    /// <summary>Equip the first fishing rod among the tool-wheel slots (PlayerHandManager.EquipTool, as the wheel and hotkeys do).</summary>
    internal static Item EquipRod(PlayerHandManager hands) => Equip(hands, IsRod, "a fishing rod (Old Noakes gives the Beginner Rod)");

    private static Item Equip(PlayerHandManager hands, Func<Item, bool> match, string what)
    {
        hands.UpdateLoadoutItems();
        Item tool = hands.ToolsUnlocked?.FirstOrDefault(t => t != null && match(t))
                    ?? throw new ApiException(404, $"no {what} among the unlocked tools: " +
                                                   string.Join(", ", (hands.ToolsUnlocked ?? new List<Item>()).Select(t => ToolName(t) ?? "(empty)")));
        // EquipTool on the tool already in hand puts it away: only call it when it is not out
        if (hands.CurrentToolItem != tool || hands.Stashed)
        {
            hands.EquipTool(tool);
        }

        return tool;
    }

    /// <summary>POST /tools/equip: {tool: name or type (FishingRod, WateringCan...)} or {stash: true}.</summary>
    public static object EquipTool(HttpRequest request)
    {
        PlayerHandManager hands = Singleton<PlayerHandManager>.TryGetInstance(out PlayerHandManager h) && h != null
            ? h
            : throw new ApiException(409, "no PlayerHandManager (load a world first)");
        if (request.Bool("stash", false))
        {
            bool put = hands.UnEquipTool();
            return new { stashed = put, tool = ToolName(hands.CurrentToolItem), toolStashed = hands.Stashed };
        }

        string name = request.Str("tool") ?? throw new ApiException(400, "give {tool}: a tool's name or type (FishingRod, WateringCan...), or {stash: true}");
        bool rod = name.Equals("rod", StringComparison.OrdinalIgnoreCase);
        Item tool = Equip(hands, t => rod ? IsRod(t)
            : string.Equals(ToolTypeName(t), name, StringComparison.OrdinalIgnoreCase)
              || (ToolName(t)?.IndexOf(name, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0, $"tool matching '{name}'");
        return new { equipped = ToolName(tool), type = ToolTypeName(tool), toolStashed = hands.Stashed, slots = hands.ToolsUnlocked?.Select(t => ToolName(t)) };
    }

    // ---- where to fish from ----

    /// <summary>
    /// Fishable water at a point, by the game's own rule (<c>TryValidateCastLocation</c>): the nearest valid hit straight
    /// down is a <see cref="FishingTarget"/>.
    /// </summary>
    internal static bool WaterAt(FishingController c, Vector3 point)
    {
        RaycastHit[] hits = Physics.RaycastAll(point + Vector3.up * 4f, Vector3.down, c.k_FishingMaxDrop + 4f);
        float best = float.MaxValue;
        FishingTarget target = null;
        foreach (RaycastHit hit in hits)
        {
            if (c.IsValidLureHit(hit, out FishingTarget t) && hit.distance < best)
            {
                best = hit.distance;
                target = t;
            }
        }

        return target != null;
    }

    /// <summary>From a spot on the bank: water every half metre from the rod's minimum cast to the fish, and nothing solid in the way.</summary>
    private static bool LaneClear(FishingController c, Vector3 stand, Vector3 fish, float minCast)
    {
        Vector3 flat = new Vector3(fish.x - stand.x, 0f, fish.z - stand.z);
        float distance = flat.magnitude;
        if (distance < 0.1f)
        {
            return false;
        }

        Vector3 dir = flat / distance;
        for (float t = minCast; t <= distance + 0.01f; t += 0.5f)
        {
            Vector3 p = stand + dir * t;
            p.y = fish.y;
            if (!WaterAt(c, p))
            {
                return false;
            }
        }

        return !Physics.Linecast(stand + Vector3.up * 1.4f, fish + Vector3.up * 0.5f, out RaycastHit block, Layers.Mask.Default, QueryTriggerInteraction.Ignore)
               || block.collider.GetComponentInParent<FishingTarget>() != null;
    }

    internal sealed class Plan
    {
        public MysteryFishable Shadow;
        public Vector3 Stand;
        public bool Walk;
        public float PathLength;
        public float Range;
        public string FishName;
        public int? Quality;
        private Vector3 m_Last;

        public Vector3 FishPosition
        {
            get
            {
                if (Shadow != null && Shadow.isActiveAndEnabled)
                {
                    m_Last = ShadowPosition(Shadow);
                }

                return m_Last;
            }
        }

        public object Describe(Player player) => new
        {
            shadow = Shadow != null ? Shadow.name : null,
            fish = FishName,
            quality = Quality,
            fishAt = Json.V(FishPosition),
            stand = Json.V(Stand),
            walk = Walk,
            pathLength = Json.R(PathLength),
            range = Json.R(Range),
            playerDistance = player != null ? Json.R(Flat(player.transform.position, FishPosition)) : (float?)null,
        };
    }

    internal static IEnumerable<MysteryFishable> Shadows(Vector3 from) =>
        Object.FindObjectsOfType<MysteryFishable>()
            .Where(m => m != null && m.isActiveAndEnabled)
            .OrderBy(m => Flat(from, ShadowPosition(m)));

    /// <summary>
    /// The nearest wandering fish shadow with a spot on the bank in casting range of it: on the NavMesh, between the rod's
    /// minimum cast + 0.4 m and its maximum − 0.6 m (and 2.5 m inside the line's length) from the fish, with fishable water
    /// all the way. Spots nearest by NavMesh path win, preferring about 1.2 m past the minimum cast (short casts leave the
    /// most line). The player's own spot is used when it qualifies.
    /// </summary>
    internal static Plan FindPlan(FishingController c, Player player, float maxWalk, ICollection<MysteryFishable> skip, out string why)
    {
        float min = MinCast(c), max = MaxCast(c);
        float lo = min + 0.4f, hi = Mathf.Min(max - 0.6f, c.m_LineLength - 2.5f);
        float ideal = Mathf.Clamp(min + 1.2f, lo, hi);
        Vector3 at = player.transform.position;
        int mask = player.Movement.NavAgent != null ? player.Movement.NavAgent.areaMask : NavMesh.AllAreas;
        List<string> notes = new();

        List<MysteryFishable> shadows = Shadows(at).Where(m => m.m_FishableTargetType == MysteryFishable.FishableType.Fish && !skip.Contains(m)).Take(8).ToList();
        if (shadows.Count == 0)
        {
            why = "no fish shadow is active near the player" + (skip.Count > 0 ? $" (besides {skip.Count} skipped)" : "") + ". " + WhyNoFish(c);
            return null;
        }

        float[] radii = new[] { ideal, ideal + 0.5f, ideal - 0.4f, ideal + 1.0f, ideal + 1.6f, ideal + 2.2f }
            .Where(r => r >= lo - 0.01f && r <= hi + 0.01f).Distinct().ToArray();
        bool fromHere = NavMesh.SamplePosition(at, out NavMeshHit here, 2f, mask);

        foreach (MysteryFishable shadow in shadows)
        {
            Vector3 fish = ShadowPosition(shadow);
            string label = $"'{shadow.name}' ({FishName(shadow.Fishable)}, {Flat(at, fish):0.0} m)";
            if (shadow.m_CurrentFishableBehaviour != MysteryFishable.FishableBehaviourState.Wandering)
            {
                notes.Add($"{label} is {shadow.m_CurrentFishableBehaviour}");
                continue;
            }

            if (!WaterAt(c, fish))
            {
                notes.Add($"{label}: no fishable water at it");
                continue;
            }

            Plan Make(Vector3 stand, bool walk, float path) => new()
            {
                Shadow = shadow,
                Stand = stand,
                Walk = walk,
                PathLength = path,
                Range = Flat(stand, fish),
                FishName = FishName(shadow.Fishable),
                Quality = shadow.Fishable != null ? shadow.Fishable.Quality : null,
            };

            float distance = Flat(at, fish);
            if (distance >= lo && distance <= hi && LaneClear(c, at, fish, min))
            {
                why = null;
                return Make(at, false, 0f);
            }

            List<(Vector3 Stand, float Range)> spots = new();
            foreach (float r in radii)
            {
                for (int a = 0; a < 360; a += 10)
                {
                    Vector3 p = fish + new Vector3(Mathf.Sin(a * Mathf.Deg2Rad), 0f, Mathf.Cos(a * Mathf.Deg2Rad)) * r;
                    if (!NavMesh.SamplePosition(p, out NavMeshHit hit, 1.5f, mask))
                    {
                        continue;
                    }

                    float range = Flat(hit.position, fish);
                    if (range < lo || range > hi || spots.Any(s => Flat(s.Stand, hit.position) < 0.3f) || !LaneClear(c, hit.position, fish, min))
                    {
                        continue;
                    }

                    spots.Add((hit.position, range));
                }
            }

            if (spots.Count == 0)
            {
                notes.Add($"{label}: no NavMesh spot {lo:0.#}-{hi:0.#} m from it with fishable water all the way");
                continue;
            }

            (Vector3 Stand, float Range, float Path)? best = null;
            float bestScore = float.MaxValue;
            NavMeshPath path = new();
            foreach ((Vector3 stand, float range) in spots.OrderBy(s => Flat(at, s.Stand)).Take(16))
            {
                float length;
                if (Flat(at, stand) < 0.5f)
                {
                    length = 0f;
                }
                else if (fromHere && NavMesh.CalculatePath(here.position, stand, mask, path) && path.status == NavMeshPathStatus.PathComplete)
                {
                    length = 0f;
                    for (int i = 1; i < path.corners.Length; i++)
                    {
                        length += Vector3.Distance(path.corners[i - 1], path.corners[i]);
                    }
                }
                else
                {
                    continue;
                }

                float score = length + 2f * Mathf.Abs(range - ideal);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = (stand, range, length);
                }
            }

            if (best == null)
            {
                notes.Add($"{label}: {spots.Count} spots, none with a complete NavMesh path from the player");
                continue;
            }

            if (best.Value.Path > maxWalk)
            {
                notes.Add($"{label}: nearest spot is {best.Value.Path:0} m away (maxWalk {maxWalk:0})");
                continue;
            }

            why = null;
            return Make(best.Value.Stand, best.Value.Path > 0.3f, best.Value.Path);
        }

        why = "no fish shadow has a spot in casting range: " + string.Join("; ", notes);
        return null;
    }

    /// <summary>Why there may be no fish: each nearby location's shadows against its per-day-period cap.</summary>
    internal static string WhyNoFish(FishingController c)
    {
        Vector3? at = PlayerManager.TryGetActivePlayer(out Player p) ? p.transform.position : null;
        List<string> parts = Locations(at, 6).Select(l => $"{l.Id}: {l.Active} shadows, {l.Caught} caught this day period of max {l.Max} (at most {l.MaxShown} shown)" +
                                                          (l.SpawningIn > 0f ? $", next in {l.SpawningIn:0} s" : "")).ToList();
        return parts.Count == 0 ? "No fishing location is loaded nearby." : "Fishing locations: " + string.Join("; ", parts);
    }

    private sealed class LocationInfo
    {
        public string Id;
        public float Distance;
        public int Active;
        public int Caught;
        public int Max;
        public int MaxShown;
        public float SpawningIn;
        public Vector3 Position;
    }

    private static IEnumerable<LocationInfo> Locations(Vector3? at, int limit) =>
        Object.FindObjectsOfType<FishingLocation>()
            .Where(l => l != null && l.isActiveAndEnabled)
            .Select(l => new LocationInfo
            {
                Id = l.FishingLocationID,
                Position = l.transform.position,
                Distance = at.HasValue ? Flat(at.Value, l.transform.position) : 0f,
                Active = l.m_ActiveMysteryFishables?.Count ?? 0,
                Caught = l.m_FishCaughtDuringCurrentDayPeriod,
                Max = l.m_MaxFish,
                MaxShown = l.m_MaxShownFish,
                SpawningIn = l.m_SpawningFishInSeconds,
            })
            .OrderBy(l => l.Distance)
            .Take(limit);

    /// <summary>
    /// The game's side rule (<c>FishingController.UpdateArcAndCheckPullingCorrectly</c>): the fish's side is
    /// SignedAngle(lure move direction, player forward); each side wants the stick inside an angle band.
    /// Returns the side and a stick value in the middle of its band.
    /// </summary>
    internal static bool TryGetPull(FishingController controller, out string side, out Vector2 stick, out float angle)
    {
        side = null;
        stick = Vector2.zero;
        angle = 0f;
        if (controller.m_CurrentLure == null || !PlayerManager.TryGetActivePlayer(out Player player))
        {
            return false;
        }

        Vector3 move = controller.m_CurrentLure.MoveDir;
        if (move.sqrMagnitude < 0.0001f)
        {
            return false;
        }

        angle = Vector3.SignedAngle(move, player.transform.forward, Vector3.up);
        (side, float stickDegrees) = angle switch
        {
            > 70f => ("right", -10f),
            > 30f => ("backRight", -40f),
            > -30f => ("back", -90f),
            > -70f => ("backLeft", -140f),
            _ => ("left", -170f),
        };
        float radians = stickDegrees * Mathf.Deg2Rad;
        stick = new Vector2(Mathf.Cos(radians), Mathf.Sin(radians));
        return true;
    }

    public static object Describe(HttpRequest request)
    {
        FishingController c = Controller();
        PlayerHandManager hands = Singleton<PlayerHandManager>.TryGetInstance(out PlayerHandManager h) ? h : null;
        Vector3? playerPos = PlayerManager.TryGetActivePlayer(out Player player) ? player.transform.position : null;
        int limit = Mathf.Clamp(request?.Int("limit", 5) ?? 5, 1, 20);

        Fishable fishable = c.CurrentFishable;
        float maxTension = MaxTension(c);

        object pull = null;
        if (TryGetPull(c, out string side, out Vector2 stick, out float angle))
        {
            pull = new { fishSide = side, angle = Json.R(angle), stick = Json.V(stick), reelingCorrectly = c.ReelingCorrectly };
        }

        float? stamina = null;
        try
        {
            stamina = fishable != null ? Json.R(c.FishableStaminaPercent) : null;
        }
        catch (Exception)
        {
            // only valid while a fish is on the line
        }

        FishingRodUpgradeRod rod = RodUpgrade(c);
        object line = null;
        try
        {
            FishingRodUpgradeLine l = c.m_FishingUpgradeController?.EquippedLineUpgrade;
            line = l == null ? null : new
            {
                maxTension = Json.R(l.MaxLineTension),
                tensionRate = Json.R(l.PlayerTensionRate),
                recoveryRate = Json.R(l.PlayerTensionRecoveryRate),
                recoveryDelay = Json.R(l.PlayerTensionRecoveryDelay),
            };
        }
        catch (Exception)
        {
            // no rod
        }

        FishingWatch watch = FishingWatch.Instance;
        FishJob job = FishJob.Instance;
        return new
        {
            state = c.m_FishingState.ToString(),
            tool = hands?.CurrentToolItem?.ToString(),
            toolStashed = hands?.Stashed,
            toolsUnlocked = hands?.ToolsUnlocked?.Select(t => t?.ToString()),
            canStartCasting = SafeCanStartCasting(c),
            castEffort = Json.R(c.m_CastEffort),
            reeling = c.m_Reeling,
            tension = Json.R(c.m_LineTension),
            maxTension = Json.R(maxTension),
            tensionLevel = c.CurrentTensionLevel,
            distance = Json.R(c.m_CurrentDistance),
            lineLength = Json.R(c.m_LineLength),
            autoCatchDistance = Json.R(c.m_AutoCatchDistance),
            lure = c.m_CurrentLure != null ? Json.V(c.m_CurrentLure.transform.position) : null,
            rod = rod == null ? null : new
            {
                minCast = Json.R(rod.MinDistanceCast),
                maxCast = Json.R(rod.MaxDistanceCast),
                castEffortRate = c.m_FishingRod != null ? Json.R(c.m_FishingRod.CastEffortIncreaseRate) : (float?)null,
                turnPerFrame = Json.R(rod.CastingTurnModifier),
                maxTurn = Json.R(rod.CastingMaximumTurnModifier),
                line,
            },
            fish = fishable == null ? null : new
            {
                name = FishName(fishable),
                quality = fishable.Quality,
                weight = Json.R(fishable.Weight),
                strength = Json.R(fishable.Strength),
                maxStamina = Json.R(fishable.MaxStamina),
                maxSpeed = Json.R(fishable.MaxMoveSpeed),
                erraticness = Json.V(fishable.Erraticness),
                biteLeniency = Json.R(fishable.BiteLeniency),
                biteTimeLeft = c.m_FishingState == FishingController.FishingStates.ReadyForStrike
                    ? Json.R(fishable.BiteLeniency - (Time.time - c.m_BiteStopWatch))
                    : (float?)null,
                stamina,
            },
            pull,
            // Each shadow already carries its fish (FishingLocation.ConfigureFish picks it when the shadow spawns)
            spots = Shadows(playerPos ?? Vector3.zero)
                .Take(limit)
                .Select(m => new
                {
                    name = m.name,
                    kind = m.m_FishableTargetType.ToString(),
                    fish = FishName(m.Fishable),
                    quality = m.Fishable != null ? m.Fishable.Quality : (int?)null,
                    weight = m.Fishable != null ? Json.R(m.Fishable.Weight) : (float?)null,
                    strength = m.Fishable != null ? Json.R(m.Fishable.Strength) : (float?)null,
                    maxStamina = m.Fishable != null ? Json.R(m.Fishable.MaxStamina) : (float?)null,
                    behaviour = m.m_CurrentFishableBehaviour.ToString(),
                    // a shadow ignores a lure for 5 s after it last reacted to one (StartFishableApproach)
                    ignoresLureFor = Time.time - m.TimeRemaining < 5f ? Json.R(5f - (Time.time - m.TimeRemaining)) : (float?)null,
                    water = WaterAt(c, ShadowPosition(m)),
                    position = Json.V(ShadowPosition(m)),
                    distance = playerPos.HasValue ? Json.R(Flat(playerPos.Value, ShadowPosition(m))) : (float?)null,
                }),
            locations = Locations(playerPos, 4).Select(l => new
            {
                id = l.Id,
                distance = Json.R(l.Distance),
                shadows = l.Active,
                caughtThisDayPeriod = l.Caught,
                maxPerDayPeriod = l.Max,
                maxShown = l.MaxShown,
                spawningIn = l.SpawningIn > 0f ? Json.R(l.SpawningIn) : (float?)null,
            }),
            lastCatch = watch?.Latest?.Describe(),
            watch = watch?.Describe(limit),
            job = job == null ? null : new { running = job.Running, phase = job.Phase },
        };
    }

    private static bool? SafeCanStartCasting(FishingController c)
    {
        try
        {
            return c.CanStartCasting();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// GET /fishing/fish: the game's fish table (FishableDatabase) with each fish's fight stats, and where it can be
    /// drawn now: its weight at every location for the current season, weather, day period and fishing club level
    /// (FishingLocationsDatabase.GetFinalWeight, what <c>FishingManager.GetRandomFishID</c> sums).
    /// </summary>
    public static object FishTable(HttpRequest request)
    {
        FishingManager manager = Singleton<FishingManager>.TryGetInstance(out FishingManager m) && m != null
            ? m
            : throw new ApiException(409, "no FishingManager (load a world first)");
        TotS.DateTime.DateTimeManager clock = Singleton<TotS.DateTime.DateTimeManager>.Instance;
        int club = 0;
        try
        {
            club = Singleton<TotS.Clubs.ClubManager>.Instance.FishingClub.CurrentLevel;
        }
        catch (Exception)
        {
            // no club data yet
        }

        FishingController.FishableLocation[] locations = (FishingController.FishableLocation[])Enum.GetValues(typeof(FishingController.FishableLocation));
        HashSet<string> loaded = new(Object.FindObjectsOfType<FishingLocation>().Where(l => l != null && l.isActiveAndEnabled).Select(l => l.FishingLocationID));
        Dictionary<ItemType, TotS.Data.FishingLocationsDatabase.FishingLocationsDatabaseEntry> where = manager.LocationsDatabase.Entries
            .Where(e => e?.Fish_ID != null)
            .GroupBy(e => e.Fish_ID)
            .ToDictionary(g => g.Key, g => g.First());

        var fish = manager.FishableDatabase.Entries
            .Where(e => e?.Fish_ID != null)
            .Select(e =>
            {
                where.TryGetValue(e.Fish_ID, out TotS.Data.FishingLocationsDatabase.FishingLocationsDatabaseEntry w);
                List<object> now = w == null
                    ? new List<object>()
                    : locations
                        .Select(l => (location: l, weight: w.GetFinalWeight(manager.LookupStringIDFromFishableLocation(l), 0, clock.CurrentSeason, club, clock.CurrentWeatherCondition, clock.CurrentDayPeriod)))
                        .Where(x => x.weight > 0f)
                        .Select(x => (object)new { location = x.location.ToString(), weight = Json.R(x.weight), loaded = loaded.Contains(x.location.ToString()) })
                        .ToList();
                return new
                {
                    name = Inventories.ItemName(e.Fish_ID) ?? e.Fish_ID.name,
                    type = e.Fish_ID.name,
                    strength = Json.R(e.Strength),
                    maxStamina = Json.R(e.Stamina_Max),
                    startingStamina = Json.R(e.Starting_Stamina_Percentage),
                    maxSpeed = Json.R(e.Max_Move_Speed),
                    erraticness = Json.V(e.Erracticness),
                    biteLeniency = Json.R(e.Bite_Leniency),
                    breakoutAt = Json.R(e.Breakout_Percentages),
                    size = e.Size,
                    prefers = new { time = e.Lorebook_Preference_Time_Period, weather = e.Lorebook_Preference_Weather, location = e.Lorebook_Preference_Location },
                    now,
                    // What the weight is made of: a zero anywhere keeps the fish away
                    factors = w == null ? null : new
                    {
                        locations = locations.Select(l => (l, b: w.GetWeightByLocation(manager.LookupStringIDFromFishableLocation(l)))).Where(x => x.b > 0f)
                            .Select(x => $"{x.l} {x.b:0.##}").Distinct().ToList(),
                        season = Json.R(w.GetMultiplierBySeason(clock.CurrentSeason)),
                        clubLevel = Json.R(w.GetMultiplierByProficiencyLevel(club)),
                        clubLevels = w.Rod_Multiplier_Level,
                        weather = Json.R(w.GetMultiplierByWeather(clock.CurrentWeatherCondition)),
                        dayPeriod = Json.R(w.GetMultiplierByDayPeriod(clock.CurrentDayPeriod)),
                    },
                };
            })
            .OrderByDescending(f => f.strength * f.maxStamina)
            .ToList();

        return new
        {
            season = clock.CurrentSeason.ToString(),
            dayPeriod = clock.CurrentDayPeriod.ToString(),
            weather = clock.CurrentWeatherCondition.ToString(),
            fishingClubLevel = club,
            loadedLocations = loaded.OrderBy(l => l),
            count = fish.Count,
            fish,
        };
    }

    /// <summary>
    /// POST /fishing/debug-fish: TEST AID. The game's own debug override (<c>FishingManager.FishDebugOverride</c>, set by its
    /// FishingDebugPanel): every shadow spawned from now on carries {fish}. The shadows already swimming get it too, with the
    /// fish part of <c>FishingLocation.ConfigureFish</c> (<c>Fishable.SetFishable</c>, <c>SetFishID</c>). {quality: 1-3}
    /// forces the quality; {off: true} clears both overrides (shadows keep what they carry until they respawn).
    /// </summary>
    public static object DebugFish(HttpRequest request)
    {
        FishingManager manager = Singleton<FishingManager>.TryGetInstance(out FishingManager m) && m != null
            ? m
            : throw new ApiException(409, "no FishingManager (load a world first)");
        if (request.Bool("off", false))
        {
            manager.FishDebugOverride = false;
            manager.FishQualityDebugOverride = false;
            return new { overridden = false };
        }

        string name = request.Str("fish") ?? throw new ApiException(400, "give {fish} (a name from GET /fishing/fish) or {off: true}");
        TotS.Data.FishableDatabase.FishableDatabaseEntry entry = manager.FishableDatabase.Entries.FirstOrDefault(e => e?.Fish_ID != null &&
                (string.Equals(Inventories.ItemName(e.Fish_ID), name, StringComparison.OrdinalIgnoreCase) || string.Equals(e.Fish_ID.name, name, StringComparison.OrdinalIgnoreCase)))
            ?? throw new ApiException(404, $"no fish '{name}'; GET /fishing/fish lists them");
        int? quality = request.Has("quality") ? Mathf.Clamp(request.Int("quality", 1), 1, 3) : null;

        manager.FishDebugOverride = true;
        manager.FishDebugOverrideID = entry.Fish_ID.SerialisedID;
        manager.FishQualityDebugOverride = quality.HasValue;
        if (quality.HasValue)
        {
            manager.FishQualityDebugOverrideValue = quality.Value;
        }

        List<string> rerolled = new();
        foreach (MysteryFishable shadow in Object.FindObjectsOfType<MysteryFishable>()
                     .Where(s => s != null && s.isActiveAndEnabled && s.m_FishableTargetType == MysteryFishable.FishableType.Fish
                                 && s.m_CurrentFishableBehaviour == MysteryFishable.FishableBehaviourState.Wandering))
        {
            FishingLocation location = shadow.Fishable != null ? shadow.Fishable.FishingLocation : null;
            if (location == null || location.m_FishingLocationsDatabase == null)
            {
                continue;
            }

            int q = quality ?? location.m_FishingLocationsDatabase.GetFishQuality(entry.Fish_ID);
            shadow.Fishable.SetFishable(entry, location, q, location.m_FishingLocationsDatabase.CalculateFishWeight(entry.Fish_ID, q));
            shadow.SetFishID(entry.Fish_ID.SerialisedID);
            rerolled.Add($"{shadow.name} at {location.FishingLocationID}");
        }

        return new
        {
            overridden = true,
            fish = Inventories.ItemName(entry.Fish_ID) ?? entry.Fish_ID.name,
            strength = Json.R(entry.Strength),
            maxStamina = Json.R(entry.Stamina_Max),
            maxSpeed = Json.R(entry.Max_Move_Speed),
            erraticness = Json.V(entry.Erracticness),
            biteLeniency = Json.R(entry.Bite_Leniency),
            quality,
            rerolled,
            note = "test aid: every new shadow carries this fish until {off: true}",
        };
    }

    /// <summary>
    /// POST /fishing/hook-on-bite: watch every frame and tap Hook on the virtual gamepad as soon as the fish bites
    /// (ReadyForStrike). Answers once the hook has landed, the line left the water, or {timeout} (default 20 s) ran out.
    /// </summary>
    public static IEnumerator HookOnBite(HttpRequest request, Action<HttpResponse> respond)
    {
        FishingController c = Controller();
        float timeout = Mathf.Clamp(request.Float("timeout", 20f), 0.5f, 25f);
        float deadline = Time.unscaledTime + timeout;
        float start = Time.unscaledTime;

        while (true)
        {
            FishingController.FishingStates state = c.m_FishingState;
            if (state == FishingController.FishingStates.ReadyForStrike)
            {
                float leftAtPress = c.CurrentFishable != null ? c.CurrentFishable.BiteLeniency - (Time.time - c.m_BiteStopWatch) : 0f;
                try
                {
                    VirtualGamepad.Instance.Tap("Fishing/Hook");
                }
                catch (Exception e)
                {
                    respond(HttpResponse.Error(e is ApiException api ? api.Status : 500, "could not press Hook: " + e.Message));
                    yield break;
                }

                float pressed = Time.unscaledTime;

                // Give the press two frames to land, then report what it did
                yield return null;
                yield return null;
                yield return null;
                respond(HttpResponse.Json(new
                {
                    hooked = c.m_FishingState == FishingController.FishingStates.ReelingFish || c.m_FishingState == FishingController.FishingStates.ReelingItem,
                    state = c.m_FishingState.ToString(),
                    waited = Json.R(pressed - start),
                    biteTimeLeftAtPress = Json.R(leftAtPress),
                }));
                yield break;
            }

            if (state != FishingController.FishingStates.WaitingForBite && state != FishingController.FishingStates.PlayingCast)
            {
                respond(HttpResponse.Json(new { hooked = false, state = state.ToString(), note = "the line is not in the water (cast first)" }));
                yield break;
            }

            if (Time.unscaledTime >= deadline)
            {
                respond(HttpResponse.Json(new { hooked = false, state = state.ToString(), note = $"no bite within {timeout:0.#}s; call again to keep waiting" }));
                yield break;
            }

            yield return null;
        }
    }
}
