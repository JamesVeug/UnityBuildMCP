using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Eremite;
using Eremite.Controller;
using Eremite.Model;
using Eremite.Model.State;
using Eremite.Services;
using Eremite.Services.World;
using Eremite.WorldMap;
using Eremite.WorldMap.UI;
using UniRx;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// The world map (B-28, B-31): the fields a settlement can be started on, each read as its tooltip and its embark panel read
/// it (WorldFieldTooltip, WorldFieldPanel), the cycle as its calendar shows it (WorldCalendarDisplay), and the cycle's end
/// through the calendar's button and the end's popup (WorldCycleEndPopup), played through to the new map. Embarking is
/// Embark.cs's (B-29).
/// </summary>
internal static class World
{
    internal static IWorldServices Services
    {
        get
        {
            string phase = State.Phase();
            if (phase != "WorldMap" || WorldController.Instance == null || WorldController.Instance.WorldServices == null)
            {
                throw new ApiException(409, $"not on the world map (phase: {phase})");
            }

            return WorldController.Instance.WorldServices;
        }
    }

    internal static IMetaServices Meta => MetaController.Instance.MetaServices;

    private static IWorldStateService WorldState => Meta.WorldStateService;

    /// <summary>The difficulty a field's tooltip prices its rewards at: the last one picked, unless the field needs a higher one.</summary>
    private static DifficultyModel TooltipDifficulty(WorldField field, IWorldMapService map)
    {
        DifficultyModel min = map.GetMinDifficultyFor(field);
        int last = Meta.MetaStateService.Gameplay.lastPickedDifficlty;
        DifficultyModel picked = Words.Settings.difficulties.FirstOrDefault(d => d.index == last);
        return picked != null && min.index <= picked.index ? picked : min;
    }

    private static int DistanceFromLastTown(WorldField field, IWorldMapService map) => field.CubicPos.CubicDistanceTo(map.FindLastTown().field);

    /// <summary>
    /// The modifiers within one field of this one (WorldStateService.GetModifiersInfluencing, as the tooltip reads them). A
    /// modifier's model is drawn the first time it is revealed; every field within one of a revealed field already shows its
    /// modifier on the map, so reading it here draws nothing new.
    /// </summary>
    private static List<ModifierModel> Modifiers(WorldField field) =>
        WorldState.GetModifiersInfluencing(field.CubicPos).Select(Words.Settings.GetModifier).ToList();

    private static object Town(WorldField field)
    {
        if (!WorldState.Cities.TryGetValue(field.CubicPos, out WorldCityState city))
        {
            return null;
        }

        return new { name = Words.Of(() => WorldState.GetDisplayNameFor(field.CubicPos)), capital = field.IsCapitalField(), won = city.wasWon, year = city.finishedYear, city.population, city.score };
    }

    private static object Seal(WorldField field)
    {
        if (!field.IsSealedBiome())
        {
            return null;
        }

        WorldSealModel seal = WorldState.GetNearbySeal(field.CubicPos);
        return new { seal = seal.Name, displayName = Words.Of(() => seal.displayName.Text), canAfford = Services.WorldSealsService.CanAffordSeal(seal), seal.minFragmentsToStart };
    }

    /// <summary>A field as world_status lists it: what its tooltip shows, with where it lies.</summary>
    internal static object Describe(WorldField field, IWorldMapService map)
    {
        DifficultyModel min = map.GetMinDifficultyFor(field);
        DifficultyModel priced = TooltipDifficulty(field, map);
        bool revealed = map.IsRevealed(field.CubicPos);
        return Json.NoNulls(new
        {
            x = field.CubicPos.x,
            y = field.CubicPos.y,
            z = field.CubicPos.z,
            biome = field.Biome != null ? field.Biome.Name : null,
            biomeName = Words.Of(() => field.Biome.displayName.Text),
            minDifficulty = Words.Difficulty(min),
            ring = field.CubicPos.CubicDistanceToCenter(),
            fromLastTown = DistanceFromLastTown(field, map),
            pickable = map.CanBePicked(field),
            modifiers = revealed ? Modifiers(field).Select(m => new { modifier = m.Name, displayName = Words.Of(() => m.DisplayName), positive = m.effect.IsPositive }).ToList() : null,
            rewards = revealed ? Words.Currencies(Meta.MetaEconomyService.GetCurrenciesFor(field.CubicPos, priced)) : null,
            rewardsAt = revealed ? priced.Name : null,
            town = Town(field),
            seal = Seal(field),
        });
    }

    private static List<WorldField> Pickable(IWorldMapService map) =>
        map.FieldsMap.Values
            .Where(f => f != null && map.IsRevealed(f.CubicPos) && map.CanBePicked(f))
            .OrderBy(f => DistanceFromLastTown(f, map))
            .ThenBy(f => f.CubicPos.CubicDistanceToCenter())
            .ThenBy(f => f.CubicPos.x).ThenBy(f => f.CubicPos.y)
            .ToList();

    /// <summary>GET /world: the cycle, then the fields a settlement can be started on now, nearest the last town first.</summary>
    public static object Status(HttpRequest request)
    {
        IWorldMapService map = Services.WorldMapService;
        List<WorldField> fields = Pickable(map);
        int limit = Mathf.Clamp(request.Int("limit", 30), 1, 500);
        string biome = request.Str("biome");
        EmbarkScreen screen = Object.FindObjectOfType<EmbarkScreen>();
        return new
        {
            profile = Profiles.Describe(),
            cycle = Cycle(),
            fieldsOnMap = map.FieldsMap.Count,
            pickable = fields.Count,
            lastTown = Words.Of(() => WorldState.GetDisplayNameFor(map.FindLastTown().field)),
            fields = fields.Where(f => biome == null || f.Biome.Name.IndexOf(biome, StringComparison.OrdinalIgnoreCase) >= 0
                                                    || (Words.Of(() => f.Biome.displayName.Text) ?? "").IndexOf(biome, StringComparison.OrdinalIgnoreCase) >= 0)
                .Take(limit).Select(f => Describe(f, map)),
            embarkScreen = screen != null && screen.shown ? Describe(screen.field, map) : null,
            towns = Towns(),
        };
    }

    /// <summary>The towns this cycle's settlements left (WorldState.cities: the capital and the won ones), and the lost ones (failedCities: no town on the map, the field open again).</summary>
    private static object Towns()
    {
        WorldState world = WorldState.WorldState;
        var texts = (MainController.Instance as MainController)?.AppServices?.TextsService;
        string Name(WorldCityState c) => c.name != null && texts != null && c.hasStaticName ? texts.GetLocaText(c.name) : c.name; // a static name is a text key
        object City(WorldCityState c) => new { x = c.field.x, y = c.field.y, z = c.field.z, name = Name(c), won = c.wasWon, year = c.finishedYear, c.population, c.score };
        return new
        {
            cities = world.cities.Values.Select(City).ToList(),
            failed = world.failedCities.Select(City).ToList(),
        };
    }

    internal static WorldField FieldAt(HttpRequest request, IWorldMapService map)
    {
        Vector3Int pos = new(request.Int("x", 0), request.Int("y", 0), request.Int("z", 0));
        if (!map.InBounds(pos))
        {
            throw new ApiException(404, $"no field at {pos}; world_status lists the fields");
        }

        return map.GetField(pos);
    }

    /// <summary>Why a field cannot be picked, in the order WorldMapService.CanBePicked checks it.</summary>
    internal static string WhyNotPickable(WorldField field, IWorldMapService map)
    {
        if (map.CanBePicked(field))
        {
            return null;
        }

        if (field.IsCapitalField())
        {
            return "the Smoldering City";
        }

        if (field.IsCity())
        {
            return "a town stands there";
        }

        if (WorldState.HasModifier(field.CubicPos))
        {
            return "a modifier lies on it";
        }

        if (WorldState.HasEvent(field.CubicPos))
        {
            return "a world event lies on it";
        }

        if (!map.IsRevealed(field.CubicPos))
        {
            return "in the fog";
        }

        if (!field.Biome.canBePicked)
        {
            return "its biome cannot be settled";
        }

        if (map is WorldMapService concrete && !concrete.IsRightTimeToPlay(field))
        {
            return Services.WorldCalendarService.HasPlayedFinalGame() ? "the cycle's final settlement has been played"
                : field.IsSealedBiome() ? "the seal needs more fragments"
                : "the storm is about to come: end the cycle";
        }

        return "too far from the last town";
    }

    /// <summary>
    /// GET /world/field {x, y, z, difficulty}: one field as its embark panel shows it (WorldFieldPanel and its summary): the
    /// biome's words, the reputation to win and the impatience to lose, experience, the rewards, deposits and trees, the
    /// field's effects (modifiers, the biome's, world events'), the cycle's effects and goals, and the seasonal effects at that
    /// difficulty (default: the one its tooltip uses).
    /// </summary>
    public static object Field(HttpRequest request)
    {
        IWorldMapService map = Services.WorldMapService;
        WorldField field = FieldAt(request, map);
        if (!map.IsRevealed(field.CubicPos))
        {
            return new { x = field.CubicPos.x, y = field.CubicPos.y, z = field.CubicPos.z, revealed = false, why = "in the fog: the map shows nothing of it" };
        }

        BiomeModel biome = field.Biome;
        DifficultyModel difficulty = request.Str("difficulty") is string d ? Embark.FindDifficulty(d) : TooltipDifficulty(field, map);
        var reputation = biome.difficulty.GetDataFor(difficulty).reputation;
        var effects = Modifiers(field).Select(m => (m.effect, source: "modifier " + m.Name))
            .Concat(biome.effects.Select(e => (effect: e, source: "biome")))
            .Concat(WorldState.Cycle.activeEventsEffects.Select(e => (effect: Words.Settings.GetEffect(e), source: "world event")))
            .OrderBy(e => e.effect.IsPositive)
            .Select(e => new { e.source, effect = Words.Effect(e.effect) })
            .ToList();
        return Json.NoNulls(new
        {
            field = Describe(field, map),
            whyNotPickable = WhyNotPickable(field, map),
            biome = new
            {
                biome = biome.Name,
                displayName = Words.Of(() => biome.displayName.Text),
                description = Words.Of(() => biome.description.Text),
                size = Words.Of(() => biome.size.Text),
                soil = Words.Of(() => biome.soilGrade.Text),
                deposits = biome.GetDepositsGoods().Select(g => Words.GoodName(g.Name)).ToList(),
                trees = biome.GetTreesGoods().Select(g => Words.GoodName(g.Name)).ToList(),
            },
            difficulty = Words.Difficulty(difficulty),
            reputationToWin = reputation.reputationToWin,
            impatienceToLose = reputation.reputationPenaltyToLoose,
            experience = Mathf.RoundToInt(reputation.reputationToWin * biome.reputationToExpWinRatio * difficulty.expMultiplier),
            sealFragmentsForWin = difficulty.sealFramentsForWin,
            rewards = Words.Currencies(Meta.MetaEconomyService.GetCurrenciesFor(field.CubicPos, difficulty)),
            negativeModifiers = Modifiers(field).Count(m => !m.effect.IsPositive),
            effects,
            cycleEffects = Services.CyclePerksService.Perks
                .Select(p => Words.Settings.GetCycleEffect(p.model))
                .Where(c => c.ShowAsModifier)
                .Select(c => new { cycleEffect = c.Name, displayName = Words.Of(() => c.DisplayName), description = Words.Of(() => c.Description), positive = c.IsPositive })
                .ToList(),
            cycleGoals = WorldState.Cycle.activeCycleGoals.Select(g => new { goal = g.model, displayName = Words.Of(() => Words.Settings.GetGoal(g.model).displayName.Text) }).ToList(),
            seasonalEffects = new
            {
                positive = difficulty.positiveEffects,
                negative = difficulty.negativeEffects,
                magnitude = Words.Of(() => difficulty.effectsMagnitude.Text),
                note = "forest mysteries drawn at the embark: the positive ones act in the drizzle, the negative ones in the storm (tutorial 3's words; the panel's bars)",
            },
        });
    }

    // ---- B-31: the cycle ----

    private static CycleEndPhase? s_LastEndPhase;
    private static readonly List<string> s_EndPhases = [];
    private static IDisposable s_EndWatch;

    /// <summary>The cycle as the calendar shows it (WorldCalendarDisplay): the year, the years left, whether it can end, the seals.</summary>
    internal static object Cycle()
    {
        IWorldServices services = Services;
        IWorldCalendarService calendar = services.WorldCalendarService;
        CycleState cycle = WorldState.Cycle;
        int left = Mathf.Max(0, calendar.YearsInCycle - calendar.Year);
        string header = calendar.IsStormAboutToCome() && !calendar.HasPlayedFinalGame() ? Words.Key("WorldUI_CycleOverHeader_PreSeal")
            : calendar.CanCycleBeFinished() ? Words.Key("WorldUI_CycleOverHeader")
            : null;
        return Json.NoNulls(new
        {
            year = calendar.Year,
            yearsInCycle = calendar.YearsInCycle,
            yearsLeft = left,
            calendarTooltip = Words.Key("WorldUI_MetaCalendar_MainTooltip_Desc", left),
            canEnd = calendar.CanCycleBeFinished(),
            header,
            finalSettlementPlayed = calendar.HasPlayedFinalGame(),
            settlementsPlayed = cycle.gamesPlayedInCycle,
            settlementsWon = cycle.gamesWonInCycle,
            sealFragments = cycle.sealFragments,
            sealTried = cycle.sealTried,
            sealWon = cycle.sealWon ? true : (bool?)null,
            modifierRewardsToCollect = cycle.modifierRewardsToCollect,
            seals = WorldState.Seals.Values.Select(s =>
            {
                WorldSealModel model = Words.Settings.GetWorldSeal(s.model);
                return new
                {
                    seal = model.Name,
                    displayName = Words.Of(() => model.displayName.Text),
                    x = s.field.x, y = s.field.y, z = s.field.z,
                    difficulty = model.difficulty != null ? model.difficulty.Name : null,
                    model.minFragmentsToStart,
                    canAfford = services.WorldSealsService.CanAffordSeal(model),
                };
            }).ToList(),
            endRewards = Words.Currencies(services.WorldSealsService.GetCycleRewardsForSeal().Concat(services.WorldSealsService.GetCycleRewardsForFragments())),
            lastEndPhase = s_LastEndPhase?.ToString(),
        });
    }

    /// <summary>GET /world/cycle</summary>
    public static object CycleStatus(HttpRequest request) => new { cycle = Cycle(), ui = Ui.Status() };

    /// <summary>
    /// POST /world/cycle/end: the calendar's button (WorldCalendarDisplay.FinishCycle), then the end's popup confirmed
    /// (WorldCycleEndPopup.Confirm): the director's animation, the new map generated, the input given back
    /// (CycleEndPhase.AnimationEnded). Refused before the storm unless {early: true}.
    /// </summary>
    public static IEnumerator CycleEnd(HttpRequest request, Action<HttpResponse> respond)
    {
        WorldCalendarDisplay calendar;
        IWorldServices services;
        try
        {
            services = Services;
            Profiles.RequireTestProfile(request, "ending the cycle");
            if (Meta.IronmanService.IsIronmanMode)
            {
                throw new ApiException(409, "an Ironman run: the calendar's button forfeits it instead");
            }

            if (!services.WorldCalendarService.CanCycleBeFinished() && !request.Bool("early", false))
            {
                throw new ApiException(409, $"the cycle is not over ({Mathf.Max(0, services.WorldCalendarService.YearsInCycle - services.WorldCalendarService.Year)} years left): " +
                                            "pass {early: true} to end it now");
            }

            calendar = Object.FindObjectOfType<WorldCalendarDisplay>() ?? throw new ApiException(409, "the world map has no calendar");
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        // Watched until the next end: a reply that comes before the animation is over leaves lastEndPhase to say when it is
        s_EndPhases.Clear();
        s_LastEndPhase = null;
        s_EndWatch?.Dispose();
        s_EndWatch = services.WorldBlackboardService.OnCycleEndPhase.Subscribe(phase =>
        {
            s_LastEndPhase = phase;
            s_EndPhases.Add(phase.ToString());
        });
        {
            WorldCycleEndPopup popup = Ui.Shown<WorldCycleEndPopup>().FirstOrDefault();
            if (popup == null)
            {
                calendar.finishButton.onClick.Invoke();
                float until = Time.realtimeSinceStartup + 5f;
                while ((popup = Ui.Shown<WorldCycleEndPopup>().FirstOrDefault()) == null && Time.realtimeSinceStartup < until)
                {
                    yield return null;
                }
            }

            if (popup == null)
            {
                respond(HttpResponse.Error(409, "the cycle end's popup did not open; ui_status says what is on screen"));
                yield break;
            }

            for (int i = 0; i < 3; i++)
            {
                yield return null;
            }

            object asked = new
            {
                text = Words.Of(() => popup.desc.text),
                upgradesThisCycle = Meta.MetaStateService.Capital.currentCycleUnlockedUpgrades.ToList(),
            };
            popup.confirmButton.onClick.Invoke();

            float deadline = Time.realtimeSinceStartup + Mathf.Clamp(request.Float("timeout", 25f), 1f, 27f);
            while (s_LastEndPhase != CycleEndPhase.AnimationEnded && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            object answer;
            try
            {
                bool done = s_LastEndPhase == CycleEndPhase.AnimationEnded;
                answer = new
                {
                    ended = done,
                    popup = asked,
                    phases = s_EndPhases.ToList(),
                    note = done ? null : "the end's animation is still playing: world_cycle's lastEndPhase reaches AnimationEnded when the new map is free",
                    cycle = Cycle(),
                    ui = Ui.Status(),
                };
            }
            catch (Exception e)
            {
                ControlPlugin.Log.LogError(e);
                respond(HttpResponse.Error(500, e.Message));
                yield break;
            }

            respond(HttpResponse.Json(answer));
        }
    }
}
