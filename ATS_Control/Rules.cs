using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite.Controller;
using Eremite.Model;
using Eremite.Model.State;
using Eremite.Services;
using Eremite.View.HUD.Orders;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// B-09: how the settlement is won or lost and the rules in force: reputation with its sources, the queen's impatience with
/// its rate and grace period, the difficulty and the biome (for settlement_status); every condition and perk with its text
/// and where it came from (effects_status).
/// </summary>
internal static class Rules
{
    private static readonly Regex Tags = new("<[^>]*>", RegexOptions.Compiled);

    // The game's ">Missing key<" (a text it has not got) is left out as null
    private static string Plain(string text) => text == null || text.Contains("Missing key<") ? null : Regex.Replace(Tags.Replace(text, ""), @"\s+", " ").Trim();

    private static string Safe(Func<string> text)
    {
        try
        {
            return Plain(text());
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Reputation: points, the target, where the points came from, the rate the HUD's bar tooltip shows, and that tooltip's words.</summary>
    public static object Reputation(IGameServices game)
    {
        IReputationService reputation = game.ReputationService;
        float FromSource(ReputationChangeSource source) => Json.R(reputation.GetReputationGainedFrom(source));
        return new
        {
            points = Json.R(reputation.Reputation.Value),
            toWin = reputation.GetReputationToWin(),
            left = Json.R(reputation.GetReputationToWin() - reputation.Reputation.Value),
            // What the bar's tooltip shows: reputation per minute from the races' resolve at this moment (ResolveService)
            perMinuteFromResolve = Json.R(game.ResolveService.GetDisplayableReputationChange() * 60f),
            sources = new
            {
                orders = FromSource(ReputationChangeSource.Order),
                resolve = FromSource(ReputationChangeSource.Resolve),
                gladeEvents = FromSource(ReputationChangeSource.Relics),
                other = FromSource(ReputationChangeSource.Other),
            },
            won = game.StateService.GameObjectives.hasWon,
            hud = BarTooltip(positive: true),
        };
    }

    /// <summary>The queen's impatience: points, the limit, the rate, the time left at that rate, and the grace period once at the limit.</summary>
    public static object Impatience(IGameServices game)
    {
        IReputationService reputation = game.ReputationService;
        GameObjectivesState objectives = game.StateService.GameObjectives;
        float perSec = reputation.GetReputationPenaltyPerSec();
        float basePerSec = reputation.GetBaseReputationPenaltyPerSec();
        float left = reputation.GetPenaltyLeftToLoose();
        bool atLimit = reputation.HasReputationPenaltyToLoose();
        return new
        {
            points = Json.R(reputation.ReputationPenalty.Value),
            toLose = reputation.GetReputationPenaltyToLoose(),
            left = Json.R(left),
            perMinute = Json.R(perSec * 60f),
            basePerMinute = Json.R(basePerSec * 60f),
            // The rate's multiplier: the settlement's (effects, orders) and the profile's, never below the game's minimum
            speed = basePerSec > 0f ? Json.R(perSec / basePerSec) : (float?)null,
            minutesToLimitAtThisRate = !atLimit && perSec > 0f ? Json.R(left / perSec / 60f) : (float?)null,
            atLimit,
            // At the limit the settlement is lost when this runs out (the HUD's grace timer); refilled while below it
            gracePeriodSeconds = Json.R(objectives.gracePeriodLeft),
            lost = objectives.hasLost,
            hud = BarTooltip(positive: false),
        };
    }

    /// <summary>The words of the HUD's reputation (or impatience) bar tooltip, from the game's own trigger on the bar.</summary>
    private static object BarTooltip(bool positive)
    {
        ReputationBarTooltipTrigger trigger = Object.FindObjectsOfType<ReputationBarTooltipTrigger>().FirstOrDefault(t => t.positive == positive);
        return trigger == null ? null : new { header = Safe(trigger.GetHeader), text = Safe(trigger.GetDesc) };
    }

    public static object Difficulty(IGameServices game)
    {
        var d = game.BiomeService.Difficulty;
        return d == null ? null : new { name = d.Name, displayName = Safe(d.GetRawDisplayName), index = d.index };
    }

    public static object Biome(IGameServices game)
    {
        var b = game.BiomeService.CurrentBiome;
        return b == null ? null : new { name = b.Name, displayName = Safe(() => b.displayName.Text) };
    }

    // ---- effects_status ----

    /// <summary>Where an effect in force came from, as far as the settlement's state says.</summary>
    private sealed class Sources
    {
        private readonly Dictionary<string, string> m_Source = new();

        public Sources(IGameServices game)
        {
            void Mark(IEnumerable<string> names, string source)
            {
                foreach (string name in names ?? [])
                {
                    if (name != null && !m_Source.ContainsKey(name))
                    {
                        m_Source[name] = source;
                    }
                }
            }

            ConditionsState conditions = game.StateService.Conditions;
            Mark(game.StateService.Cornerstones.activeCornerstones, "cornerstone");
            Mark(game.BiomeService.Difficulty?.modifiers?.Where(m => m?.effect != null).Select(m => m.effect.Name), "difficulty");
            Mark(game.BiomeService.CurrentBiome?.effects?.Where(e => e != null).Select(e => e.Name), "biome");
            Mark(conditions.earlyEffects, "field modifier");
            Mark(conditions.lateEffects, "field modifier");
            // A forest mystery is a seasonal effect model; a simple one applies its effect as a perk under the effect's own name
            Mark(conditions.seasonalEffects?.Select(s => s.name), "forest mystery");
            Mark(conditions.seasonalEffects?.Select(s => SeasonalPerk(s.name)), "forest mystery");
            Mark(MetaController.Instance?.MetaServices?.WorldStateService?.Cycle?.activeEventsEffects, "world event");
            Mark(MetaController.Instance?.MetaServices?.MetaStateService?.GameConditions?.embarkEffects, "embark");
            Settings settings = MainController.Instance.Settings;
            Mark(settings.needsConfig?.needsExtraEffects?.Where(e => e != null).Select(e => e.Name), "the game's needs rules");
            Mark(settings.blightConfig?.initialEffects?.Where(e => e != null).Select(e => e.Name), "blightrot");
            foreach (RaceModel race in MainController.Instance.Settings.Races.Where(r => r != null))
            {
                Mark(race.passiveEffect != null ? [race.passiveEffect.Name] : null, "race: " + race.Name);
                Mark(race.revealEffect != null ? [race.revealEffect.Name] : null, "race revealed: " + race.Name);

                // A speciality's global effect, held while one of the race works there (a Lizard firekeeper's Sacred Pyre)
                foreach (RaceCharacteristicModel c in race.characteristics ?? [])
                {
                    if (c?.globalEffect != null && c.tag != null)
                    {
                        Mark([c.globalEffect.Name], $"race speciality: {race.Name} at {c.tag.Name}");
                    }
                }
            }
        }

        private static string SeasonalPerk(string name)
        {
            try
            {
                return (MainController.Instance.Settings.GetSeasonalEffect(name) as SimpleSeasonalEffectModel)?.effect?.Name;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public string Of(string effect) => m_Source.TryGetValue(effect, out string source) ? source : null;
    }

    /// <summary>
    /// GET /effects: the conditions the HUD's modifiers panel lists (EffectsService.GetAllConditions: the field's modifiers,
    /// world events, the biome's effects, the difficulty's modifiers) and every perk in force (PerksService: what the HUD's
    /// perks bar shows, and the hidden ones with {hidden: true}), each with its text and source.
    /// </summary>
    public static object Effects(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        bool hidden = request.Bool("hidden", false);
        Sources sources = new(game);
        object Effect(EffectModel e) => new
        {
            effect = e.Name,
            displayName = Safe(() => e.DisplayName),
            description = Safe(() => e.Description),
            positive = SafeBool(() => e.IsPositive),
            source = sources.Of(e.Name),
        };

        List<EffectModel> conditions = game.EffectsService.GetAllConditions().Where(e => e != null).ToList();
        List<PerkState> perks = game.PerksService.SortedPerks.Where(p => hidden || !p.hidden).ToList();
        return new
        {
            note = "conditions: the HUD's modifiers panel (field modifiers, world events, the biome, the difficulty); perks: the HUD's perks bar, each with its stacks. " +
                   "source: where the settlement's state says it came from (cornerstone, difficulty, biome, field modifier, forest mystery, world event, embark, " +
                   "a race); null for the rest (an order's or a glade's reward, a blueprint, the trader...)",
            difficulty = Difficulty(game),
            biome = Biome(game),
            conditions = conditions.Select(Effect).ToList(),
            perkCount = perks.Count,
            hiddenPerks = hidden ? (int?)null : game.PerksService.SortedPerks.Count(p => p.hidden),
            perks = perks.Select(p =>
            {
                EffectModel model = SafeModel(game, p.name);
                return new
                {
                    effect = p.name,
                    displayName = model != null ? Safe(() => model.DisplayName) : null,
                    description = model != null ? Safe(() => model.Description) : null,
                    stacks = p.stacks,
                    hidden = p.hidden ? true : (bool?)null,
                    positive = model != null ? SafeBool(() => model.IsPositive) : null,
                    source = sources.Of(p.name),
                };
            }).ToList(),
        };
    }

    private static bool? SafeBool(Func<bool> check)
    {
        try
        {
            return check();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static EffectModel SafeModel(IGameServices game, string name)
    {
        try
        {
            return game.GameModelService.GetEffect(name);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
