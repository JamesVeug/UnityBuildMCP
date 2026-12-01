using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite;
using Eremite.Buildings;
using Eremite.Buildings.UI.Relics;
using Eremite.Model;
using Eremite.Services;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// B-21: glade events (the game's Relic buildings: dangerous events, abandoned caches and camps, ruins to search). Read as their
/// panel shows them: danger, the decisions with each one's goods sets (the alternatives and the one picked), rewards, working time
/// and effects, the effects the event lays on the settlement while unsolved and when the next step comes, workers, progress. Acted on
/// through the panel itself: opened as a click opens it, the decision and goods picked as its slots pick them, then its own Start
/// (refused with the button's own tooltip) or Cancel.
/// </summary>
internal static class RelicTools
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

    private static object Effect(EffectModel e) => e == null ? null : new { effect = e.Name, displayName = Text(() => e.DisplayName), description = Text(() => e.Description) };

    private static object Effect(string name)
    {
        try
        {
            return Effect(Settings.GetEffect(name));
        }
        catch (Exception)
        {
            return new { effect = name };
        }
    }

    private static Relic Find(IGameServices game, HttpRequest request)
    {
        int id = request.Has("id") ? request.Int("id", 0) : throw new ApiException(400, "give {id} (relics_list)");
        return game.BuildingsService.Relics.TryGetValue(id, out Relic relic) && relic != null ? relic : throw new ApiException(404, $"no glade event with id {id} (relics_list)");
    }

    private static bool Hidden(IGameServices game, Relic r) => game.GladesService.IsGlade(r.Field);

    private static object Decision(IGameServices game, Relic r, int index)
    {
        RelicDecision d = r.GetDecision(index);
        GoodsSet[] sets = r.model.GetRequriedGoods(game.BiomeService.DifficultyIndex, index);
        return new
        {
            decision = index,
            label = Text(() => d.label?.displayName.Text),
            tag = d.decisionTag != null ? d.decisionTag.Name : null,
            picked = r.state.decisionIndex == index ? true : (bool?)null,
            workingTime = r.model.HasWorkingTime(game.BiomeService.DifficultyIndex, index) ? Json.R(d.workingTime) : (float?)null,
            goods = sets.Select((set, i) => new
            {
                set = i,
                picked = r.state.pickedGoods != null && index < r.state.pickedGoods.Length && i < r.state.pickedGoods[index].Length ? r.state.pickedGoods[index][i] : 0,
                alternatives = set.goods.Select((g, gi) => new { index = gi, good = g.Name, displayName = GoodName(g.Name), amount = g.amount, inStorage = game.StorageService.Main.GetAmount(g.Name) }).ToList(),
            }).ToList(),
            rewards = r.state.rewardsSets != null && index < r.state.rewardsSets.Length ? r.state.rewardsSets[index]?.Select(Effect).ToList() : null,
            workingEffects = d.workingEffects?.Select(Effect).ToList(),
        };
    }

    private static object Describe(IGameServices game, Relic r)
    {
        bool hidden = Hidden(game, r);
        int decisions = r.model.GetDifficulty(game.BiomeService.DifficultyIndex)?.decisions.Length ?? 0;
        float now = game.GameTimeService.Time;
        return new
        {
            id = r.Id,
            relic = r.ModelName,
            name = Text(() => r.DisplayName),
            label = Text(() => r.model.label?.displayName.Text),
            danger = r.model.dangerLevel.ToString(),
            field = new { x = r.Field.x, y = r.Field.y },
            underFog = hidden ? true : (bool?)null,
            state = r.state.investigationFinished ? (r.AnyRewardsToDeliver() ? "solved, rewards being carried to storage" : "solved")
                : r.state.investigationStarted ? "being worked on" : "waiting",
            canCancel = r.CanCancel() ? true : (bool?)null,
            workers = r.HasAnyWorkplace()
                ? new { working = r.CountWorkers(), places = r.Workplaces.Length, villagers = r.Workers.Where(id => id != 0).ToList() }
                : null,
            progress = r.state.investigationStarted && r.HasWorkingTime() ? Json.R(r.state.workProgress) : (float?)null,
            timeLeft = r.state.investigationStarted && !r.state.investigationFinished && r.HasWorkingTime() ? Json.R(r.GetExpectedWorkingTimeLeft()) : (float?)null,
            goodsDelivered = r.state.relicGoods?.goods?.Where(g => g.Value > 0).ToDictionary(g => g.Key, g => g.Value),
            order = r.HasOrder() ? new { model = r.state.order?.model, completed = r.IsOrderCompleted() } : null,
            decisions = hidden ? null : Enumerable.Range(0, decisions).Select(i => Decision(game, r, i)).ToList(),
            effectsNow = r.model.hasDynamicEffects && r.state.currentDynamicEffect >= 0 && !r.state.investigationFinished ? r.GetCurrentDynamicEffects().Select(Effect).ToList() : null,
            nextEffectsIn = r.model.hasDynamicEffects && !r.state.investigationFinished && !r.IsLastDynamicEffectReached() ? Json.R(r.state.nextDynamicEffectChange - now) : (float?)null,
            nextEffects = r.model.hasDynamicEffects && !r.state.investigationFinished && !r.IsLastDynamicEffectReached()
                ? r.model.effectsTiers[r.state.currentDynamicEffect + 1].effect.Select(Effect).ToList()
                : null,
            activeEffects = r.model.activeEffects?.Length > 0 && !r.state.investigationFinished ? r.model.activeEffects.Select(Effect).ToList() : null,
        };
    }

    /// <summary>GET /relics: every glade event ({id} for one), as its panel shows it; those under the fog only by place.</summary>
    public static object List(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        if (request.Has("id"))
        {
            return Describe(game, Find(game, request));
        }

        bool all = request.Bool("all", false);
        List<Relic> relics = game.BuildingsService.Relics.Values.Where(r => r != null && (all || !Hidden(game, r))).OrderBy(r => r.state.investigationFinished).ThenBy(r => r.Id).ToList();
        return new
        {
            count = relics.Count,
            underFog = game.BuildingsService.Relics.Values.Count(r => r != null && Hidden(game, r)),
            note = "decisions: each one's goods sets (pick one alternative per set: relic_start's goods), rewards and working time; effectsNow: what the " +
                   "event does to the settlement until solved, nextEffects in nextEffectsIn seconds. Workers through workers_assign. {all: true} lists those under the fog",
            relics = relics.Select(r => Describe(game, r)).ToList(),
        };
    }

    private static IEnumerator OpenPanel(IGameServices game, Relic relic, Action<RelicPanel> opened)
    {
        game.GameInputService.Focus(relic, pick: true);
        RelicPanel panel = null;
        for (int i = 0; i < 30; i++)
        {
            yield return null;
            panel = RelicPanel.Instance;
            if (panel != null && panel.current == relic && i >= 5)
            {
                break;
            }
        }

        opened(panel != null && panel.current == relic ? panel : null);
    }

    /// <summary>
    /// POST /relic/start: glade event {id}: {decision} (index, or part of its label; for an event with several) and {goods}: [{set, good}]
    /// (one alternative per goods set), picked as the panel's slots pick them, then the panel's Start, refused with its own tooltip.
    /// </summary>
    public static IEnumerator Start(HttpRequest request, Action<HttpResponse> respond)
    {
        IGameServices game;
        Relic relic;
        int decision;
        try
        {
            game = State.RequireGame();
            Profiles.RequireTestProfile(request, "starting a glade event");
            ConstructionTools.RequireInput();
            relic = Find(game, request);
            if (Hidden(game, relic))
            {
                throw new ApiException(409, "the event is under the fog: open its glade first (glade_path)");
            }

            if (relic.model.isClickable && relic.model.overridePanelButton && relic.model.interactionType == RelicInteractionType.TraderPanel)
            {
                throw new ApiException(409, $"a click on this glade event opens a trader panel, not the glade event panel: trader_status {{relic: {relic.Id}}}, " +
                                            $"then trader_trade or trader_buy_perk with {{relic: {relic.Id}}}");
            }

            if (relic.state.investigationStarted)
            {
                throw new ApiException(409, relic.state.investigationFinished ? "already solved" : "already being worked on (relic_cancel to stop)");
            }

            int count = relic.model.GetDifficulty(game.BiomeService.DifficultyIndex).decisions.Length;
            string d = request.Str("decision");
            decision = d == null ? (relic.state.decisionIndex >= 0 ? relic.state.decisionIndex : 0)
                : int.TryParse(d, out int n) ? n
                : Enumerable.Range(0, count).FirstOrDefault(i => (Text(() => relic.GetDecision(i).label?.displayName.Text) ?? "").IndexOf(d, StringComparison.OrdinalIgnoreCase) >= 0);
            if (decision < 0 || decision >= count)
            {
                throw new ApiException(400, $"decision {decision}: this event has 0 to {count - 1}");
            }
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        RelicPanel panel = null;
        yield return OpenPanel(game, relic, p => panel = p);
        if (panel == null)
        {
            respond(HttpResponse.Error(409, "the event's panel did not open (ui_status)"));
            yield break;
        }

        List<string> done = new();
        try
        {
            // The decision slot's click (RelicDecisionSlot -> RelicPanel.OnDecisionChanged), also for an event whose one decision has rewards to pick
            if (relic.state.decisionIndex != decision)
            {
                panel.OnDecisionChanged(decision);
                done.Add($"decision {decision}");
            }

            GoodsSet[] sets = relic.model.GetRequriedGoods(game.BiomeService.DifficultyIndex, decision);
            if (request.Json["goods"] is Newtonsoft.Json.Linq.JArray goods)
            {
                foreach (Newtonsoft.Json.Linq.JToken pick in goods)
                {
                    // A bare value here threw past the ApiException handler and left the request unanswered (504), 2026-11-29
                    if (pick is not Newtonsoft.Json.Linq.JObject)
                    {
                        throw new ApiException(400, "goods: [{set, good}], one object per goods set, e.g. [{\"set\": 0, \"good\": \"Sea Marrow\"}]");
                    }

                    int set = pick["set"]?.ToObject<int>() ?? 0;
                    string name = pick["good"]?.ToString() ?? throw new ApiException(400, "goods: [{set, good}]");
                    if (set < 0 || set >= sets.Length)
                    {
                        throw new ApiException(400, $"goods set {set}: the decision has 0 to {sets.Length - 1}");
                    }

                    int index = Array.FindIndex(sets[set].goods, g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase) ||
                                                                      string.Equals(GoodName(g.Name), name, StringComparison.OrdinalIgnoreCase));
                    if (index < 0)
                    {
                        throw new ApiException(400, $"set {set} has no '{name}': " + string.Join(", ", sets[set].goods.Select(g => g.Name)));
                    }

                    // The goods slot's pick (RelicDecisionSlot.OnGoodChanged / RelicProgressPanel.OnGoodChanged)
                    relic.state.pickedGoods[decision][set] = index;
                    done.Add($"set {set}: {sets[set].goods[index].Name}");
                }

                panel.SetUpProgress();
                panel.SetUpRewards();
                panel.UpdateStartButton();
            }

            if (!panel.CanStartInvestigation())
            {
                throw new ApiException(409, "the panel's Start refuses: " + (Text(panel.GetButtonTooltipDesc) ?? Text(() => panel.GetText(panel.GetStartButtonKey())) ?? "(no reason given)"));
            }

            panel.StartClicked();
            done.Add("started");
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message + (done.Count > 0 ? $" (done before: {string.Join(", ", done)})" : "")));
            yield break;
        }

        yield return null;
        respond(HttpResponse.Json(new { done, relic = Describe(game, relic) }));
    }

    /// <summary>POST /relic/cancel: glade event {id}'s work stopped by the panel's Cancel (held to charge): goods back to storage, workers stopped.</summary>
    public static IEnumerator Cancel(HttpRequest request, Action<HttpResponse> respond)
    {
        IGameServices game;
        Relic relic;
        try
        {
            game = State.RequireGame();
            Profiles.RequireTestProfile(request, "cancelling a glade event");
            ConstructionTools.RequireInput();
            relic = Find(game, request);
            if (!relic.CanCancel())
            {
                throw new ApiException(409, "the panel offers no Cancel now (only while it is worked on and has a working time)");
            }
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        RelicPanel panel = null;
        yield return OpenPanel(game, relic, p => panel = p);
        if (panel == null)
        {
            respond(HttpResponse.Error(409, "the event's panel did not open (ui_status)"));
            yield break;
        }

        panel.CancelClicked();
        yield return null;
        respond(HttpResponse.Json(new { cancelled = relic.Id, relic = Describe(game, relic) }));
    }
}
