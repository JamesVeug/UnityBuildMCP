using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using TotS;
using TotS.Character.NPCCharacter;
using TotS.DateTime;
using TotS.Input;
using TotS.Inventory;
using TotS.Items;
using TotS.Mail;
using TotS.SharedMeals;
using TotS.SharedMeals.UI;
using TotS.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// Shared meals: the queued meal, the venues and their seats, the meal in progress (guests, dishes, who eats what), and the
/// results. The flow: invite at the letter desk (venue, guests, confirm: QueueSharedMealForTomorrow); the next day ring the
/// venue's bell and confirm (SharedMealGameState); set the table in its decorate mode (one meal per guest, from the
/// venue's meal inventories); Start Meal (Select); the cutscene; the results screen.
/// </summary>
internal static class SharedMeals
{
    internal static SharedMealManager Manager() => Singleton<SharedMealManager>.TryGetInstance(out SharedMealManager m) ? m : null;

    internal static SharedMealGameState State() => Singleton<TotsGameStates>.TryGetInstance(out TotsGameStates s) ? s.SharedMealState : null;

    internal static bool InMeal() => State() is { } s && s.IsAwake;

    internal static string NpcName(NPCConfig npc) => npc == null ? null : Clock.Safe(() => npc.DisplayNameLocalized) ?? npc.ID;

    internal static string NpcName(string id)
    {
        NPCConfig npc = Singleton<NPCManager>.TryGetInstance(out NPCManager npcs) ? Clock.Safe(() => npcs.GetNPCID(id)) : null;
        return npc != null ? NpcName(npc) : id;
    }

    internal static string VenueName(SharedMealLocationConfig c) => c == null ? null : Clock.Safe(() => c.DisplayNameLocalised) ?? c.name;

    internal static bool IsToday(ShireDate date) =>
        Singleton<TotS.DateTime.DateTimeManager>.TryGetInstance(out TotS.DateTime.DateTimeManager dt) && date.Equals(dt.CurrentDateTime.Date);

    internal static List<SharedMealLocation> Locations() => Object.FindObjectsOfType<SharedMealLocation>().Where(l => l != null && l.Config != null).ToList();

    internal static SharedMealLocation LocationFor(SharedMealLocationConfig config) => Locations().FirstOrDefault(l => l.Config == config);

    /// <summary>The meal's phase: settingTable (its decorate mode), cutscene, results; null when no meal is on.</summary>
    internal static string Phase()
    {
        SharedMealGameState s = State();
        if (s == null || !s.IsAwake)
        {
            return null;
        }

        List<string> chain = Modals.StateChain().Select(g => g.DebugName).ToList();
        return chain.Contains("SharedMealResultsState") ? "results"
            : chain.Contains("SharedMealCutsceneState") ? "cutscene"
            : chain.Contains("SharedMealDecorationState") ? "settingTable"
            : chain.LastOrDefault();
    }

    internal static List<Item> Meals(IEnumerable<TotS.Inventory.Inventory> inventories) =>
        inventories.Where(i => i != null).SelectMany(i => i.Items).Where(i => i?.ItemType != null && i.ItemType.HasAspect<MealAspect>()).ToList();

    internal static TotS.Inventory.Inventory[] MealInventories(SharedMealLocationConfig config)
    {
        InventoryManager m = Singleton<InventoryManager>.Instance;
        TotS.Inventory.Inventory[] list = config != null ? Clock.Safe(() => config.Inventories) : null;
        return list != null && list.Length > 0 ? list.Where(i => i != null).ToArray() : new[] { m.Backpack, m.Pantry };
    }

    internal static List<object> DescribeMeals(IEnumerable<Item> meals) => meals.GroupBy(i => (i.ItemType, Grids.Quality(i))).Select(g => (object)new
    {
        name = Inventories.ItemName(g.Key.ItemType) ?? g.Key.ItemType.name,
        id = g.Key.ItemType.name,
        quality = g.Key.Item2,
        count = g.Count(),
    }).ToList();

    internal static List<object> DescribeCravings(Cravings cravings) => cravings?.Current?.Select(c => (object)new
    {
        meal = Clock.Safe(() => c.IsCravingType ? c.MealEditorName : null),
        flavour = Clock.Safe(() => c.IsCravingFlavour ? c.FlavourCraving.ToString() : null),
    }).ToList();

    /// <summary>Seat i is the i-th invited guest's chair (the player takes the last one); a meal on the table goes to the guest it is nearest.</summary>
    internal static List<object> DescribeSeats(SharedMealLocation location) => Clock.Safe(() => location.ChairNPCPairs?.Select((pair, i) => (object)new
    {
        seat = i,
        guest = location.AttendeeConfigs != null && i < location.AttendeeConfigs.Length ? NpcName(location.AttendeeConfigs[i]) : null,
        guestId = location.AttendeeConfigs != null && i < location.AttendeeConfigs.Length ? location.AttendeeConfigs[i]?.ID : null,
        sitting = NpcName(pair.NPCSittingHere),
        chair = pair.Chair != null ? Json.V(pair.Chair.position) : null,
        plate = pair.MealArtPos != null ? Json.V(pair.MealArtPos.position) : null,
    }).ToList());

    internal static object DescribeLocation(SharedMealLocation l, Vector3 from) => new
    {
        venue = VenueName(l.Config),
        id = l.Config.name,
        capacity = l.Config.LocationCapacity,
        position = Json.V(l.transform.position),
        distance = Json.R(Vector3.Distance(from, l.transform.position)),
        bellReady = Clock.Safe(() => l.m_LocationActive && !l.m_SharedMealActivated),
        active = Clock.Safe(() => l.m_LocationActive),
        started = Clock.Safe(() => l.m_SharedMealActivated),
        exitRadius = Json.R(l.ExitRadius),
        path = Json.Path(l.transform),
        seats = DescribeSeats(l),
    };

    /// <summary>The guests the letter desk lists (met, available, with a craving) and whether each can be invited (not disgruntled).</summary>
    internal static List<object> Invitable()
    {
        List<object> list = new();
        if (!Singleton<NPCManager>.TryGetInstance(out NPCManager npcs))
        {
            return list;
        }

        SharedMealManager m = Manager();
        foreach (NPCConfig npc in (Clock.Safe(() => npcs.GetIDsOfAllNPCs()) ?? Enumerable.Empty<NPCConfig>()).Where(n => n != null))
        {
            bool listed = Clock.Safe(() => !npc.IsUnavailable && npc.HasMetPlayer && npcs.HasCraving(npc));
            if (!listed)
            {
                continue;
            }

            list.Add(new
            {
                name = NpcName(npc),
                id = npc.ID,
                canInvite = Clock.Safe(() => npcs.MoodResponse(npc).WillAttendSharedMeals),
                cravingKnown = m != null && Clock.Safe(() => m.KnowsCraving(npc)),
                questGuest = m != null && Clock.Safe(() => m.AllSharedMealQuestGuests.Contains(npc)) ? true : (bool?)null,
            });
        }

        return list;
    }

    internal static object DescribeParticipant(Participant p, Item nearest)
    {
        SingleMealOpinion opinion = nearest != null ? Clock.Safe(() => p.MealItemOpinion(nearest)) : null;
        return new
        {
            guest = NpcName(p.ID),
            id = p.ID,
            cravings = DescribeCravings(p.Cravings),
            nearestMeal = nearest != null ? Inventories.ItemName(nearest) : null,
            predicted = opinion?.Satisfaction.ToString(),
            ate = p.EatenMealItem != null ? Inventories.ItemName(p.EatenMealItem) : null,
        };
    }

    public static object Describe(HttpRequest request)
    {
        SharedMealManager m = Manager() ?? throw new ApiException(409, "no SharedMealManager: load a world first");
        Vector3 at = PlayerManager.TryGetActivePlayer(out Player player) && player != null ? player.transform.position : Vector3.zero;
        SharedMealLocationConfig queued = m.QueuedSharedMealLocationConfig;
        SharedMealController controller = m.Controller;
        SharedMealLocation location = controller?.Location ?? (queued != null ? LocationFor(queued) : null);
        TotS.Inventory.Inventory[] mealSources = MealInventories(location?.Config ?? queued);
        return new
        {
            queued = m.SharedMealQueued && queued != null ? new
            {
                venue = VenueName(queued),
                venueId = queued.name,
                date = m.QueuedSharedMealDate.ToString(),
                today = IsToday(m.QueuedSharedMealDate),
                guests = m.QueuedSharedMealAttendees?.Select(n => new { name = NpcName(n), id = n?.ID }).ToList(),
                capacity = queued.LocationCapacity,
                mealsNeeded = m.QueuedSharedMealAttendees?.Length,
                mealsAvailable = Meals(mealSources).Count,
                loaded = location != null,
            } : null,
            phase = Phase(),
            inProgress = controller == null ? null : new
            {
                venue = VenueName(controller.Location?.Config),
                participants = Clock.Safe(() => controller.Participants.Select(p => DescribeParticipant(p, NearestMealTo(controller, p))).ToList()),
                mealsPlaced = controller.MealsPlaced,
                mealsNeeded = controller.ParticipantCount,
                enough = Clock.Safe(() => controller.EnoughMealsOnTable()),
                onTable = Clock.Safe(() => controller.SpecificPlacedMeals.Select(kv => (object)new
                {
                    meal = Inventories.ItemName(kv.Value),
                    quality = Grids.Quality(kv.Value),
                    position = kv.Key != null ? Json.V(kv.Key.transform.position) : null,
                    nearestSeat = kv.Key != null ? NearestSeat(controller.Location, kv.Key.transform.position) : null,
                }).ToList()),
                opinions = Clock.Safe(() => controller.ParticipantsEntireMealOpinion?.Select(DescribeOpinion).ToList()),
            },
            location = location != null ? DescribeLocation(location, at) : null,
            venues = Clock.Safe(() => m.GetAvailableSharedMealConfigs().Select(c => (object)new
            {
                venue = VenueName(c),
                id = c.name,
                capacity = c.LocationCapacity,
                loaded = LocationFor(c) != null,
                distance = LocationFor(c) is { } l ? Json.R(Vector3.Distance(at, l.transform.position)) : (float?)null,
            }).ToList()),
            meals = DescribeMeals(Meals(mealSources)),
            mealInventories = mealSources.Select(i => i.ID).ToList(),
            guests = request.Bool("guests", true) ? Invitable() : null,
            letterDesk = Object.FindObjectsOfType<LetterDesk>().Select(d => (object)new { path = Json.Path(d.transform), distance = Json.R(Vector3.Distance(at, d.transform.position)) }).FirstOrDefault(),
            questCosts = request.Bool("quests", true) ? Clock.Safe(() => Decorate.QuestCosts(TotS.Data.QuestCostsDatabase.QuestCostBehaviourType.Send_Invite, TotS.Data.QuestCostsDatabase.QuestCostBehaviourType.Shared_Meal)) : null,
            questGuests = Clock.Safe(() => m.AllSharedMealQuestGuests.Select(NpcName).ToList()),
            lastResults = SharedMealWatch.LastResults,
            events = SharedMealWatch.Events,
            job = SharedMealJob.Instance != null && SharedMealJob.Instance.IsRunning ? SharedMealJob.Instance.Summary() : null,
            states = Modals.StateChain().Select(s => s.DebugName).ToList(),
        };
    }

    internal static Item NearestMealTo(SharedMealController controller, Participant p)
    {
        if (p.Npc == null || controller.SpecificPlacedMeals == null || controller.SpecificPlacedMeals.Count == 0)
        {
            return null;
        }

        return controller.SpecificPlacedMeals.Where(kv => kv.Key != null).OrderBy(kv => Vector3.Distance(kv.Key.transform.position, p.Npc.transform.position)).Select(kv => kv.Value).FirstOrDefault();
    }

    internal static int? NearestSeat(SharedMealLocation location, Vector3 point)
    {
        if (location?.ChairNPCPairs == null)
        {
            return null;
        }

        int best = -1;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < location.ChairNPCPairs.Length; i++)
        {
            Transform plate = location.ChairNPCPairs[i].MealArtPos ?? location.ChairNPCPairs[i].Chair;
            float d = plate != null ? Vector3.Distance(plate.position, point) : float.MaxValue;
            if (d < bestDistance)
            {
                bestDistance = d;
                best = i;
            }
        }

        return best >= 0 ? best : null;
    }

    internal static object DescribeOpinion(SingleMealOpinion o)
    {
        string id = o.Participant?.ID;
        RelationshipManager.RelationshipData rel = id != null && Singleton<RelationshipManager>.TryGetInstance(out RelationshipManager r) ? Clock.Safe(() => r.GetRelationshipData(id)) : null;
        return new
        {
            guest = NpcName(id),
            id,
            meal = o.MealItem != null ? Inventories.ItemName(o.MealItem) : null,
            quality = o.MealItem != null ? Grids.Quality(o.MealItem) : null,
            satisfaction = o.Satisfaction.ToString(),
            xpEarned = Json.R(o.TotalXPEarned),
            xpBefore = o.PreMealXP,
            xpNow = rel != null ? Clock.Safe(() => (float?)rel.CurrentXP) : null,
            friendshipLevel = rel != null ? Clock.Safe(() => (int?)rel.CurrentRelationshipLevel) : null,
        };
    }
}

/// <summary>Shared meal events from the game: queued, a meal placed on the table, complete (with the results), ended.</summary>
internal static class SharedMealWatch
{
    private static readonly List<object> s_Events = new();
    internal static int Version;
    internal static object LastResults;

    internal static List<object> Events => s_Events.ToList();

    internal static void Add(string kind, object detail)
    {
        Version++;
        s_Events.Add(new { n = Version, kind, detail, time = Json.R(Time.realtimeSinceStartup) });
        if (s_Events.Count > 30)
        {
            s_Events.RemoveAt(0);
        }
    }
}

[HarmonyPatch(typeof(SharedMealManager), nameof(SharedMealManager.QueueSharedMeal))]
internal static class SharedMealManager_QueueSharedMeal_Patch
{
    private static void Postfix(SharedMealManager __instance, NPCConfig[] attendees, SharedMealLocationConfig location, ShireDate date)
    {
        try
        {
            if (__instance.SharedMealQueued && __instance.QueuedSharedMealLocationConfig == location)
            {
                // A local copy: BepInEx.Analyzers' Harmony003 reads a call on a value-type parameter as a write to it
                ShireDate when = date;
                SharedMealWatch.Add("queued", new { venue = SharedMeals.VenueName(location), date = when.ToString(), guests = attendees?.Select(SharedMeals.NpcName).ToList() });
            }
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogWarning("shared meal watch: " + e.Message);
        }
    }
}

[HarmonyPatch(typeof(SharedMealController), nameof(SharedMealController.PlaceablePlaced))]
internal static class SharedMealController_PlaceablePlaced_Patch
{
    private static void Postfix(SharedMealController __instance, Placeable placedPlaceable, bool isMeal)
    {
        try
        {
            if (isMeal && placedPlaceable != null)
            {
                SharedMealWatch.Add("mealPlaced", new
                {
                    meal = Decorate.ItemName(placedPlaceable),
                    position = Json.V(placedPlaceable.transform.position),
                    nearestSeat = SharedMeals.NearestSeat(__instance.Location, placedPlaceable.transform.position),
                    onTable = __instance.MealsPlaced,
                    needed = __instance.ParticipantCount,
                });
            }
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogWarning("shared meal watch: " + e.Message);
        }
    }
}

/// <summary>The meal is eaten: read the results before the controller goes away with the results screen.</summary>
[HarmonyPatch(typeof(SharedMealManager), nameof(SharedMealManager.RaiseSharedMealCompleteEvent))]
internal static class SharedMealManager_RaiseSharedMealCompleteEvent_Patch
{
    private static void Prefix(SharedMealController sharedMeal)
    {
        try
        {
            SharedMealWatch.LastResults = new
            {
                venue = SharedMeals.VenueName(sharedMeal?.Location?.Config),
                guests = sharedMeal?.ParticipantsEntireMealOpinion?.Select(SharedMeals.DescribeOpinion).ToList(),
                time = Json.R(Time.realtimeSinceStartup),
            };
            SharedMealWatch.Add("complete", SharedMealWatch.LastResults);
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogWarning("shared meal watch: " + e.Message);
        }
    }
}

[HarmonyPatch(typeof(SharedMealManager), nameof(SharedMealManager.ClearSharedMealState))]
internal static class SharedMealManager_ClearSharedMealState_Patch
{
    // A local copy, as in the QueueSharedMeal patch (Harmony003)
    private static void Prefix(MealEndReason reason)
    {
        MealEndReason why = reason;
        SharedMealWatch.Add("ended", new { reason = why.ToString() });
    }
}

/// <summary>
/// POST /shared-meal/invite|start|place|eat|run: a shared meal as a player, one coroutine per call; poll GET /shared-meal/job.
/// </summary>
internal sealed class SharedMealJob : DecorateJobBase
{
    public static SharedMealJob Instance { get; private set; }

    private void Awake() => Instance = this;

    protected override string JobName => "shared meal";

    protected override string[] Modes => ["invite", "start", "place", "eat", "run"];

    public object Start(string mode, HttpRequest request)
    {
        if (GardenJob.Running || (DecorateJob.Instance != null && DecorateJob.Instance.IsRunning))
        {
            throw new ApiException(409, "another decorate or garden job is running: stop it first");
        }

        if (Approach.Instance.Running)
        {
            throw new ApiException(409, "the approach job is running: stop it first");
        }

        return Begin(mode, request, mode is "invite" or "start" or "run" ? 240f : 180f);
    }

    protected override void Cleanup()
    {
        base.Cleanup();
        VirtualGamepad.Instance.ReleaseButton("UI/PickHold");
        if (Approach.Instance.Running)
        {
            Approach.Instance.Stop();
        }
    }

    protected override IEnumerator Body(string mode) => mode switch
    {
        "invite" => Invite(),
        "start" => StartMeal(),
        "place" => SetTable(),
        "eat" => Eat(),
        "run" => Run(),
        _ => throw new ApiException(400, "mode"),
    };

    private static SharedMealManager Manager() => SharedMeals.Manager() ?? throw new ApiException(409, "no SharedMealManager: load a world first");

    private IEnumerator Run()
    {
        if (!SharedMeals.InMeal())
        {
            yield return StartMeal();
        }

        if (SharedMeals.Phase() == "settingTable")
        {
            yield return SetTable();
        }

        yield return Eat();
    }

    // ---------------------------------------------------------------- invite

    private static List<string> Names(string key, HttpRequest request)
    {
        if (!request.Has(key))
        {
            return new List<string>();
        }

        JToken token = request.Json[key];
        return token.Type == JTokenType.Array
            ? token.Select(t => t.ToString()).ToList()
            : token.ToString().Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
    }

    private static bool NameMatches(NPCConfig npc, string name) =>
        string.Equals(npc.ID, name, StringComparison.OrdinalIgnoreCase) || string.Equals(SharedMeals.NpcName(npc), name, StringComparison.OrdinalIgnoreCase) ||
        (SharedMeals.NpcName(npc) ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;

    private static LetterDeskUIScreen DeskScreen() => Object.FindObjectsOfType<LetterDeskUIScreen>().FirstOrDefault(s => s.isActiveAndEnabled);

    private static LetterDeskSharedMealInviteUI InviteUI() => Object.FindObjectsOfType<LetterDeskSharedMealInviteUI>().FirstOrDefault(s => s.isActiveAndEnabled);

    private static bool InMailbox() => Modals.StateChain().Any(st => st.DebugName == "Mailbox");

    private static string InviteState(LetterDeskSharedMealInviteUI ui) => ui == null ? null : Clock.Safe(() => ui.m_InviteState.ToString());

    private IEnumerator WalkUpAndUse(Transform target, string what)
    {
        yield return ClearModals();
        Step($"walking to {what} at {Autopilot.Fmt(target.position)} ({Vector3.Distance(Player().transform.position, target.position):0.0} m) and pressing Use");
        HttpRequest approach = new() { Body = new JObject { ["object"] = Json.Path(target), ["interact"] = true, ["run"] = m_Request.Bool("run", true) }.ToString() };
        Approach.Instance.Start(approach);
        while (Approach.Instance.Running)
        {
            yield return null;
        }
    }

    private IEnumerator Invite()
    {
        SharedMealManager m = Manager();
        if (m.SharedMealQueued)
        {
            throw new ApiException(409, $"a shared meal is queued already ({SharedMeals.VenueName(m.QueuedSharedMealLocationConfig)} on {m.QueuedSharedMealDate}" +
                                        $"{(SharedMeals.IsToday(m.QueuedSharedMealDate) ? ", today" : "")}, with {string.Join(", ", m.QueuedSharedMealAttendees.Select(SharedMeals.NpcName))}): " +
                                        "the desk shows its warning instead of the planner");
        }

        List<SharedMealLocationConfig> venues = Clock.Safe(() => m.GetAvailableSharedMealConfigs()) ?? new List<SharedMealLocationConfig>();
        if (venues.Count == 0)
        {
            throw new ApiException(409, "no shared-meal venue is unlocked: the desk hides its shared-meal button (the story unlocks the first venue)");
        }

        string venueName = m_Request.Str("venue");
        SharedMealLocationConfig venue = venueName == null ? null
            : venues.FirstOrDefault(v => string.Equals(SharedMeals.VenueName(v), venueName, StringComparison.OrdinalIgnoreCase) || string.Equals(v.name, venueName, StringComparison.OrdinalIgnoreCase))
              ?? venues.FirstOrDefault(v => (SharedMeals.VenueName(v) ?? "").IndexOf(venueName, StringComparison.OrdinalIgnoreCase) >= 0 || v.name.IndexOf(venueName, StringComparison.OrdinalIgnoreCase) >= 0);
        if (venueName != null && venue == null)
        {
            throw new ApiException(404, $"no venue '{venueName}' unlocked (venues: {string.Join(", ", venues.Select(SharedMeals.VenueName))})");
        }

        // Walk to the letter desk and press Use: the Mailbox state with the desk's root screen
        if (!InMailbox() && DeskScreen() == null && InviteUI() == null)
        {
            LetterDesk desk = Object.FindObjectsOfType<LetterDesk>().OrderBy(d => Vector3.Distance(Player().transform.position, d.transform.position)).FirstOrDefault()
                              ?? throw new ApiException(409, "no letter desk is loaded: it is in the player's home (player_warp {place: Home})");
            yield return WalkUpAndUse(desk.transform, "the letter desk");
            yield return WaitFor(InMailbox, 6f);
            if (!m_WaitOk)
            {
                throw new ApiException(409, "the letter desk did not open: " + Newtonsoft.Json.JsonConvert.SerializeObject(Approach.Instance.Summary()));
            }

            Step("the letter desk is open (Mailbox, RootMail)");
        }

        yield return ClearModals();
        yield return WaitFor(() => DeskScreen() != null || InviteUI() != null, 4f);
        if (!m_WaitOk)
        {
            throw new ApiException(409, $"the letter desk's screen is not showing (states {string.Join(" > ", Modals.StateChain().Select(st => st.DebugName))})");
        }

        // The planner: the desk's shared-meal button (A on it)
        if (InviteUI() == null)
        {
            LetterDeskUIScreen screen = DeskScreen();
            Button planner = screen.m_SharedMealPlanningButton;
            if (planner == null || !planner.gameObject.activeInHierarchy)
            {
                throw new ApiException(409, "the desk shows no shared-meal button (no venue unlocked)");
            }

            yield return Press(planner, "the desk's shared-meal button");
            yield return WaitFor(() => InviteUI() != null, 4f);
            if (!m_WaitOk)
            {
                throw new ApiException(409, "the shared-meal planner did not open after its button");
            }

            Step($"opened the shared-meal planner (the desk's '{Short(UiButtons.Label(planner))}' button)");
            yield return Wait(0.5f);
        }

        yield return ClearModals();

        LetterDeskSharedMealInviteUI ui = InviteUI();
        for (int i = 0; i < 3 && InviteState(InviteUI()) is "SelectingAttendees" or "Confirming"; i++)
        {
            Step($"the planner is at {InviteState(InviteUI())}; going back (its own Back)");
            InviteUI().OnClose();
            yield return Wait(0.4f);
        }

        ui = InviteUI();

        // Venue: down on the pad (CharacterCustomisation/ReduceValue) moves to the next, up to the previous; A picks it
        VenueSelectWidget widget = ui.m_LetterDeskLocationSelectUI.m_VenueSelectWidget;
        List<SharedMealLocationConfig> listed = widget.m_LocationConfigs;
        venue ??= listed.FirstOrDefault();
        int target = listed.IndexOf(venue);
        for (int guard = 0; guard < 12 && widget.m_DisplayIndex != target; guard++)
        {
            VirtualGamepad.Instance.Tap(widget.m_DisplayIndex < target ? "CharacterCustomisation/ReduceValue" : "CharacterCustomisation/IncrementValue", 0.05f);
            yield return Wait(0.3f);
        }

        if (widget.m_DisplayIndex != target)
        {
            throw new ApiException(409, $"could not select the venue {SharedMeals.VenueName(venue)} (the widget shows #{widget.m_DisplayIndex})");
        }

        Step($"venue: {SharedMeals.VenueName(venue)} (seats {venue.LocationCapacity}; {listed.Count} listed: {string.Join(", ", listed.Select(SharedMeals.VenueName))})");
        VirtualGamepad.Instance.Tap("UI/Submit", 0.05f);
        yield return WaitFor(() => InviteState(InviteUI()) == "SelectingAttendees", 1.5f);
        if (!m_WaitOk)
        {
            ui.m_LetterDeskLocationSelectUI.ConfirmPickLocation();
            yield return WaitFor(() => InviteState(InviteUI()) == "SelectingAttendees", 1.5f);
            Step("A did not pick the venue; used the venue screen's own confirm (ConfirmPickLocation)");
        }
        else
        {
            Step("picked the venue (pad A)");
        }

        if (InviteState(InviteUI()) != "SelectingAttendees")
        {
            throw new ApiException(409, "the guest list did not open after the venue");
        }

        yield return Wait(0.4f);
        yield return ClearModals(); // first time: the cravings tutorial

        // Guests: the cells; A on a cell toggles it (TownsfolkDisplayUI.OnPick); exactly the venue's capacity
        LetterDeskAttendeeSelectUI select = ui.m_LetterDeskAttendeeSelectUI;
        List<TownsfolkDisplayUI> cells = select.m_AttendeeUIList.Where(c => c != null && c.NPCConfig != null).ToList();
        List<string> wanted = Names("guests", m_Request);
        List<NPCConfig> quest = Clock.Safe(() => m.AllSharedMealQuestGuests.ToList()) ?? new List<NPCConfig>();
        List<TownsfolkDisplayUI> picks = new();
        foreach (string name in wanted)
        {
            TownsfolkDisplayUI cell = cells.FirstOrDefault(c => string.Equals(c.NPCConfig.ID, name, StringComparison.OrdinalIgnoreCase) || string.Equals(SharedMeals.NpcName(c.NPCConfig), name, StringComparison.OrdinalIgnoreCase))
                                      ?? cells.FirstOrDefault(c => NameMatches(c.NPCConfig, name))
                                      ?? throw new ApiException(404, $"'{name}' is not on the desk's guest list (listed: {string.Join(", ", cells.Select(c => SharedMeals.NpcName(c.NPCConfig)))}; " +
                                                                     "it lists townsfolk the player has met who are available and have a craving)");
            picks.Add(cell);
        }

        if (wanted.Count == 0)
        {
            picks.AddRange(cells.Where(c => quest.Contains(c.NPCConfig)));
            Step(picks.Count > 0 ? $"no {{guests}} given: the quest's guests, {string.Join(", ", picks.Select(c => SharedMeals.NpcName(c.NPCConfig)))}" : "no {guests} given and no quest guests");
        }

        int capacity = venue.LocationCapacity;
        if (picks.Count != capacity)
        {
            throw new ApiException(409, $"{SharedMeals.VenueName(venue)} seats exactly {capacity} guest(s); give {{guests}} ({picks.Count} chosen). Listed: " +
                                        string.Join(", ", cells.Select(c => SharedMeals.NpcName(c.NPCConfig) + (Clock.Safe(() => Singleton<NPCManager>.Instance.MoodResponse(c.NPCConfig).WillAttendSharedMeals) ? "" : " (won't come: disgruntled)"))));
        }

        foreach (TownsfolkDisplayUI cell in cells.Where(c => c.Picked && !picks.Contains(c)).ToList())
        {
            EventSystem.current?.SetSelectedGameObject(cell.Button.gameObject);
            yield return Frames(2);
            cell.OnPick();
            yield return Wait(0.2f);
        }

        foreach (TownsfolkDisplayUI cell in picks)
        {
            if (cell.Picked)
            {
                continue;
            }

            EventSystem.current?.SetSelectedGameObject(cell.Button.gameObject);
            yield return Frames(2);
            cell.OnPick(); // what A on the selected cell does (its button's event)
            yield return Wait(0.25f);
            if (!cell.Picked)
            {
                throw new ApiException(409, $"the desk would not invite {SharedMeals.NpcName(cell.NPCConfig)}" +
                                            (Clock.Safe(() => Singleton<NPCManager>.Instance.MoodResponse(cell.NPCConfig).WillAttendSharedMeals) ? "" : ": disgruntled (a missed meal), so not coming to meals for now"));
            }

            Step($"invited {SharedMeals.NpcName(cell.NPCConfig)} (A on the cell)");
        }

        // Continue: Start on the pad (SharedMeals/ConfirmAttendees)
        yield return ClearModals();
        VirtualGamepad.Instance.Tap("SharedMeals/ConfirmAttendees", 0.05f);
        yield return WaitFor(() => InviteState(InviteUI()) == "Confirming", 2f);
        if (!m_WaitOk)
        {
            select.ContinueToConfirmation();
            yield return WaitFor(() => InviteState(InviteUI()) == "Confirming", 1.5f);
            Step("Start did not continue; used the guest screen's own continue");
        }
        else
        {
            Step("continued to the invitation letter (pad Start, SharedMeals/ConfirmAttendees)");
        }

        if (InviteState(InviteUI()) != "Confirming")
        {
            throw new ApiException(409, "the invitation letter did not open");
        }

        yield return Wait(0.5f);
        yield return ClearModals();
        LetterDeskConfirmSharedMealUI confirm = InviteUI().m_LetterDeskConfirmSharedMealUI;
        bool fewMeals = confirm.m_MealCountAlert != null && confirm.m_MealCountAlert.activeSelf;
        if (fewMeals)
        {
            Step("the letter warns: fewer meals in the backpack and pantry than guests (a warning only)");
        }

        yield return Press(confirm.m_ConfirmButton, "the letter's Send Invites");
        Step($"pressed '{Short(UiButtons.Label(confirm.m_ConfirmButton))}' on the letter");
        yield return WaitFor(() => m.SharedMealQueued, 8f);
        if (!m_WaitOk)
        {
            confirm.OnConfirm();
            yield return WaitFor(() => m.SharedMealQueued, 3f);
            Step("the confirm button did not queue it; used the letter's own confirm");
        }

        if (!m.SharedMealQueued)
        {
            throw new ApiException(409, "the meal was not queued after confirming the invitation");
        }

        Step($"sent the invitations: {SharedMeals.VenueName(m.QueuedSharedMealLocationConfig)} on {m.QueuedSharedMealDate} with {string.Join(", ", m.QueuedSharedMealAttendees.Select(SharedMeals.NpcName))}");

        // Close the desk: Back until free roaming
        yield return Wait(0.8f);
        yield return ClearModals();
        for (int i = 0; i < 4 && Modals.StateChain().Any(s => s.DebugName == "Mailbox"); i++)
        {
            VirtualGamepad.Instance.Tap("MailboxUI/Back", 0.05f);
            yield return Wait(0.7f);
        }

        Step(Modals.StateChain().Any(s => s.DebugName == "Mailbox") ? "the desk is still open" : "closed the desk (pad B, MailboxUI/Back)");
        m_Results.Add(new
        {
            venue = SharedMeals.VenueName(m.QueuedSharedMealLocationConfig),
            date = m.QueuedSharedMealDate.ToString(),
            guests = m.QueuedSharedMealAttendees.Select(SharedMeals.NpcName).ToList(),
            mealCountWarning = fewMeals,
        });
        m_Outcome = $"invited {string.Join(", ", m.QueuedSharedMealAttendees.Select(SharedMeals.NpcName))} to {SharedMeals.VenueName(m.QueuedSharedMealLocationConfig)} on {m.QueuedSharedMealDate}";
    }

    // ---------------------------------------------------------------- start (the bell)

    private static SharedMealStartModal StartModal() => Object.FindObjectsOfType<SharedMealStartModal>().FirstOrDefault(s => s.isActiveAndEnabled);

    private IEnumerator StartMeal()
    {
        SharedMealManager m = Manager();
        if (SharedMeals.InMeal())
        {
            Step($"the meal is on already ({SharedMeals.Phase()})");
            yield break;
        }

        if (!m.SharedMealQueued)
        {
            throw new ApiException(409, "no shared meal is queued: invite at the letter desk first (shared_meal_invite)");
        }

        if (!SharedMeals.IsToday(m.QueuedSharedMealDate))
        {
            throw new ApiException(409, $"the meal is on {m.QueuedSharedMealDate}, not today: sleep until then (the bell only rings on the day)");
        }

        SharedMealLocation location = SharedMeals.LocationFor(m.QueuedSharedMealLocationConfig)
                                      ?? throw new ApiException(409, $"the venue {SharedMeals.VenueName(m.QueuedSharedMealLocationConfig)} is not loaded: walk or warp near it first");
        if (!Clock.Safe(() => location.m_LocationActive))
        {
            throw new ApiException(409, $"the bell at {SharedMeals.VenueName(location.Config)} is not ready (the venue is not active today)");
        }

        if (StartModal() == null)
        {
            yield return WalkUpAndUse(location.transform, $"the bell at {SharedMeals.VenueName(location.Config)}");
            yield return WaitFor(() => StartModal() != null, 5f);
        }

        SharedMealStartModal modal = StartModal()
                                     ?? throw new ApiException(409, "ringing the bell opened no start prompt: " + Newtonsoft.Json.JsonConvert.SerializeObject(Approach.Instance.Summary()));
        GenericConfirmPromptUI prompt = modal.GetComponent<GenericConfirmPromptUI>();
        Button confirm = modal.m_ConfirmButton;
        Step($"the bell rang: the start prompt ({Short(string.Join(" ", modal.GetComponentsInChildren<TMPro.TMP_Text>().Where(t => t.isActiveAndEnabled).Select(t => t.text)), 200)})");
        if (confirm == null || !confirm.interactable)
        {
            string warning = modal.m_NotEnoughMealsInTargetInventoryWarning != null && modal.m_NotEnoughMealsInTargetInventoryWarning.activeInHierarchy
                ? string.Join(" ", modal.m_NotEnoughMealsInTargetInventoryWarning.GetComponentsInChildren<TMPro.TMP_Text>().Select(t => t.text).Where(t => !string.IsNullOrWhiteSpace(t)))
                : null;
            if (warning != null)
            {
                Step($"the game says: \"{warning}\"");
            }

            prompt?.CancelPrompt();
            int have = SharedMeals.Meals(SharedMeals.MealInventories(location.Config)).Count;
            throw new ApiException(409, $"the game will not start the meal (its confirm is greyed out{(warning != null ? $"; it says \"{warning}\"" : "")}): not enough meals in {string.Join(" / ", SharedMeals.MealInventories(location.Config).Select(i => i.ID))} " +
                                        $"({have} for {location.AttendeeConfigs?.Length} guests; cook some or debug_give); the prompt was cancelled");
        }

        if (!m_Request.Bool("confirm", true))
        {
            m_Outcome = "the start prompt is open ({confirm: false})";
            yield break;
        }

        yield return Press(confirm, "the start prompt's Confirm");
        yield return WaitFor(() => Clock.Safe(() => location.m_SharedMealActivated) || SharedMeals.InMeal(), 3f);
        if (!m_WaitOk && prompt != null && StartModal() != null)
        {
            Step("the confirm button did not register; using the prompt's own confirm");
            try
            {
                prompt.ConfirmPrompt();
            }
            catch (Exception e)
            {
                Step($"the prompt's confirm threw {e.GetType().Name}");
            }
        }

        Step($"pressed '{Short(UiButtons.Label(confirm))}': the fade to the meal");
        yield return WaitFor(() => SharedMeals.InMeal() && Decorate.Awake() && m.Controller != null && m.Controller.ParticipantCount > 0, 30f);
        if (!m_WaitOk)
        {
            throw new ApiException(409, $"the meal did not start within 30 s (states: {string.Join(" > ", Modals.StateChain().Select(s => s.DebugName))})");
        }

        yield return WaitFor(() => Decorate.SubStateName() == "DecorationIdleState" || Blocked(), 5f);
        yield return ClearModals();
        SharedMealController controller = m.Controller;
        m_Results.Add(new
        {
            started = true,
            venue = SharedMeals.VenueName(location.Config),
            guests = controller.Participants.Select(p => new { guest = SharedMeals.NpcName(p.ID), cravings = SharedMeals.DescribeCravings(p.Cravings) }).ToList(),
            seats = SharedMeals.DescribeSeats(location),
        });
        Step($"the meal is on: {controller.ParticipantCount} guest(s) seated ({string.Join(", ", controller.Participants.Select(p => SharedMeals.NpcName(p.ID)))}); setting the table ({Decorate.ModeName()} decorate mode)");
        m_Outcome = $"started the shared meal at {SharedMeals.VenueName(location.Config)}";
    }

    // ---------------------------------------------------------------- set the table

    /// <summary>The dish for each guest without one: {dishes: [names in guest order]} or, by default, the guest's best predicted dish among the meals at hand.</summary>
    private List<(Participant guest, int seat, ItemType dish)> ChooseDishes(SharedMealController controller)
    {
        SharedMealLocation location = controller.Location;
        TotS.Inventory.Inventory[] sources = SharedMeals.MealInventories(location.Config);
        List<Item> meals = SharedMeals.Meals(sources);
        List<string> named = Names("dishes", m_Request);
        List<(Participant, int, ItemType)> plan = new();
        Dictionary<ItemType, int> left = meals.GroupBy(i => i.ItemType).ToDictionary(g => g.Key, g => g.Count());
        HashSet<int> served = new(controller.SpecificPlacedMeals.Keys.Where(k => k != null).Select(k => SharedMeals.NearestSeat(location, k.transform.position) ?? -1));
        List<Participant> guests = controller.Participants.Where(p => !served.Contains(Seat(location, p))).ToList();
        for (int i = 0; i < guests.Count; i++)
        {
            Participant p = guests[i];
            ItemType dish;
            if (i < named.Count)
            {
                dish = FindStoredType(named[i], sources, t => t.HasAspect<MealAspect>())
                       ?? throw new ApiException(404, $"no meal '{named[i]}' at hand for {SharedMeals.NpcName(p.ID)} (meals: {string.Join(", ", left.Select(kv => $"{Inventories.ItemName(kv.Key)} ×{kv.Value}"))})");
            }
            else
            {
                // Best for this guest by the game's own prediction (Participant.MealItemOpinion), then quality
                dish = meals.Where(it => left.TryGetValue(it.ItemType, out int n) && n > 0)
                    .OrderBy(it => Rank(Clock.Safe(() => p.MealItemOpinion(it).Satisfaction)))
                    .ThenByDescending(it => Grids.Quality(it) ?? 0)
                    .Select(it => it.ItemType).FirstOrDefault();
            }

            if (dish == null || !left.TryGetValue(dish, out int count) || count <= 0)
            {
                throw new ApiException(409, $"not enough meals at hand for {SharedMeals.NpcName(p.ID)} (one per guest; meals left: {string.Join(", ", left.Where(kv => kv.Value > 0).Select(kv => $"{Inventories.ItemName(kv.Key)} ×{kv.Value}"))})");
            }

            left[dish] = count - 1;
            plan.Add((p, Seat(location, p), dish));
        }

        return plan;
    }

    private static int Rank(Satisfaction s) => s switch
    {
        Satisfaction.CravingSatisfied => 0,
        Satisfaction.Loved => 1,
        Satisfaction.Liked => 2,
        Satisfaction.Disliked => 4,
        _ => 3,
    };

    private static int Seat(SharedMealLocation location, Participant p)
    {
        NPCConfig[] attendees = location.AttendeeConfigs;
        return attendees == null ? -1 : Array.FindIndex(attendees, a => a != null && a.ID == p.ID);
    }

    private IEnumerator SetTable()
    {
        SharedMealManager m = Manager();
        if (SharedMeals.Phase() != "settingTable")
        {
            throw new ApiException(409, $"the table is not being set now (phase {SharedMeals.Phase() ?? "no meal"}): ring the bell first (shared_meal_start)");
        }

        SharedMealController controller = m.Controller;
        SharedMealLocation location = controller.Location;
        yield return WaitFor(() => Decorate.Awake() && Decorate.SubStateName() is "DecorationIdleState" or "Moving", 5f);
        yield return ClearModals();
        List<(Participant guest, int seat, ItemType dish)> plan = ChooseDishes(controller);
        Step($"setting {plan.Count} place(s): {string.Join("; ", plan.Select(x => $"seat {x.seat} {SharedMeals.NpcName(x.guest.ID)}: {Inventories.ItemName(x.dish)}"))}");
        for (int i = 0; i < plan.Count; i++)
        {
            (Participant guest, int seat, ItemType dish) = plan[i];
            Transform plate = seat >= 0 && seat < location.ChairNPCPairs.Length ? location.ChairNPCPairs[seat].MealArtPos : null;
            if (plate == null)
            {
                throw new ApiException(409, $"no plate position for {SharedMeals.NpcName(guest.ID)} (seat {seat})");
            }

            int before = controller.MealsPlaced;
            yield return TakeFromStorage(dish, DecorationStorageButtonID.Food);
            Vector3 point = plate.position;
            point.y = Ground(point.x, point.z, Decorate.Moving()?.MovingPlaceable);
            yield return Aim(point, "above", 1.2f);
            Step($"aimed at {SharedMeals.NpcName(guest.ID)}'s plate {Autopilot.Fmt(point)}: the game says {Verdict(m_Verdict)}");
            yield return PlaceHere(m_Request.Bool("force", false), $"on {SharedMeals.NpcName(guest.ID)}'s plate");
            yield return WaitFor(() => controller.MealsPlaced > before || !m_Placed, 1.5f);
            KeyValuePair<Placeable, Item> last = controller.SpecificPlacedMeals.LastOrDefault();
            bool onTable = m_Placed && controller.MealsPlaced > before;
            m_Results.Add(new
            {
                guest = SharedMeals.NpcName(guest.ID),
                seat,
                dish = Inventories.ItemName(dish),
                placed = onTable,
                position = onTable && last.Key != null ? Json.V(last.Key.transform.position) : null,
                nearestSeat = onTable && last.Key != null ? SharedMeals.NearestSeat(location, last.Key.transform.position) : null,
                predicted = onTable && last.Value != null ? Clock.Safe(() => guest.MealItemOpinion(last.Value).Satisfaction.ToString()) : null,
                placement = m_Placement,
            });
            if (!onTable)
            {
                if (Decorate.Moving() != null)
                {
                    yield return Cancel();
                }

                throw new ApiException(409, $"{Inventories.ItemName(dish)} did not go on {SharedMeals.NpcName(guest.ID)}'s plate: the game says {m_Says}");
            }

            // The game takes the next meal of the kind out after a placement: keep it if the next guest gets the same dish
            yield return Frames(4);
            DecorateInput.Moving moving = Decorate.Moving();
            if (moving != null && (i + 1 >= plan.Count || moving.MovingPlaceable?.Item?.ItemType != plan[i + 1].dish))
            {
                yield return Cancel();
            }
        }

        DecorateAim.Clear();
        m_Outcome = $"{controller.MealsPlaced} of {controller.ParticipantCount} meals on the table" + (Clock.Safe(() => controller.EnoughMealsOnTable()) ? "" : " (not enough yet)");
    }

    // ---------------------------------------------------------------- eat: start, cutscene, results

    private IEnumerator Eat()
    {
        SharedMealManager m = Manager();
        SharedMealController controller = m.Controller ?? throw new ApiException(409, "no meal in progress (shared_meal_start)");
        if (SharedMeals.Phase() == "settingTable")
        {
            if (!Clock.Safe(() => controller.EnoughMealsOnTable()))
            {
                throw new ApiException(409, $"{controller.MealsPlaced} of {controller.ParticipantCount} meals are on the table: the game starts the meal only with one per guest (shared_meal_place)");
            }

            if (Decorate.Moving() != null)
            {
                yield return Cancel();
            }

            // Start Meal is read on the Edit page only (with storage open, Select closes the storage pages instead)
            yield return WaitFor(() => Decorate.EditActive() && Decorate.SubStateName() == "DecorationIdleState", 3f);
            VirtualGamepad.Instance.Tap("SharedMeals/Start Meal", 0.05f);
            yield return WaitFor(() => SharedMeals.Phase() == "cutscene", 4f);
            if (!m_WaitOk)
            {
                yield return ClearModals();
                VirtualGamepad.Instance.Tap("SharedMeals/Start Meal", 0.05f);
                yield return WaitFor(() => SharedMeals.Phase() == "cutscene", 4f);
            }

            if (SharedMeals.Phase() != "cutscene")
            {
                throw new ApiException(409, $"Select (SharedMeals/Start Meal) did not start the meal (phase {SharedMeals.Phase()}; {string.Join(" > ", Modals.StateChain().Select(s => s.DebugName))})");
            }

            Step("started the meal (pad Select, SharedMeals/Start Meal): the cutscene");
        }

        // The cutscene: watch it, or skip it the player's way once it plays (hold A while the skip prompt shows; skipping
        // before the intro plays would lose the friendship XP the timeline hands out)
        if (SharedMeals.Phase() == "cutscene")
        {
            float start = Now;
            bool skip = m_Request.Bool("skip", true);
            bool skipped = false;
            int tries = 0;
            while (SharedMeals.Phase() == "cutscene" && Now < start + 300f)
            {
                if (skip && !skipped && tries < 3 && Clock.Safe(() => controller.Location.CutsceneActive) && Now > start + 2f)
                {
                    tries++;
                    VirtualGamepad.Instance.Tap("UI/PickHold", 0.05f); // any button shows the skip prompt
                    yield return Wait(0.4f);
                    VirtualGamepad.Instance.HoldDown("UI/PickHold");
                    yield return Wait(2.0f);
                    VirtualGamepad.Instance.ReleaseButton("UI/PickHold");
                    float settle = Now + 2f;
                    while (Now < settle && !Clock.Safe(() => m.SkipCutscenes) && SharedMeals.Phase() == "cutscene")
                    {
                        yield return null;
                    }

                    skipped = Clock.Safe(() => m.SkipCutscenes) || SharedMeals.Phase() != "cutscene";
                    Step(skipped ? $"skipped the cutscene {Now - start:0.0} s in (held A, UI/PickHold)" : $"held A {tries} time(s); the cutscene went on");
                    yield return Wait(1.5f);
                }

                yield return null;
            }

            Step($"the cutscene ended after {Now - start:0.0} s{(skipped ? " (skipped)" : "")}");
        }

        // Results: any button finishes the bars, then Continue
        yield return WaitFor(() => SharedMeals.Phase() == "results" || !SharedMeals.InMeal(), 30f);
        if (SharedMeals.Phase() == "results")
        {
            SharedMealResultsScreenUI results = null;
            yield return WaitFor(() => (results = Object.FindObjectsOfType<SharedMealResultsScreenUI>().FirstOrDefault(r => r.isActiveAndEnabled)) != null, 5f);
            Step("the results screen");
            yield return Wait(1f);
            VirtualGamepad.Instance.Tap("UI/Submit", 0.05f);
            yield return WaitFor(() => results == null || (results.m_ContinueButton != null && results.m_ContinueButton.interactable), 15f);
            yield return Wait(0.5f);
            if (results != null && SharedMeals.Phase() == "results")
            {
                Button cont = results.m_ContinueButton;
                yield return Press(cont, "the results' Continue");
                Step($"pressed '{Short(UiButtons.Label(cont))}' on the results");
            }

            yield return WaitFor(() => !SharedMeals.InMeal(), 8f);
            if (SharedMeals.InMeal() && results != null)
            {
                results.CloseResultsScreen();
                Step("Continue did not close the results; used the screen's own close");
                yield return WaitFor(() => !SharedMeals.InMeal(), 5f);
            }
        }

        yield return ClearModals();
        m_Results.Add(new { results = SharedMealWatch.LastResults, ended = !SharedMeals.InMeal() });
        m_Outcome = SharedMeals.InMeal() ? "the meal is still on" : "the shared meal is over";
        if (SharedMeals.InMeal())
        {
            throw new ApiException(409, $"the meal did not end (phase {SharedMeals.Phase()})");
        }
    }
}
