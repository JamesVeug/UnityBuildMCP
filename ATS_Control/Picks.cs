using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite;
using Eremite.Buildings;
using Eremite.Model;
using Eremite.Model.State;
using Eremite.Services;
using Eremite.View.HUD;
using Eremite.View.Popups;
using Eremite.View.Popups.CornerstonesLimitPick;
using UniRx;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// B-23: everything waiting for the player's choice: blueprints at reputation rewards (ReputationRewardsService), the year's
/// cornerstone (CornerstonesService) and the newcomers at the gate (NewcomersService), each read in the game's words. A choice is made
/// in the game's own popup: requested as its HUD marker requests it, then its slot's handler (OnBuildingPicked, OnRewardPicked, Skip,
/// Reroll, OnGroupPicked), so the popup moves on to the next pick or closes as for a player.
/// </summary>
internal static class PickTools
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

    private static object Effect(string name)
    {
        try
        {
            EffectModel e = Settings.GetEffect(name);
            return new { cornerstone = e.Name, displayName = Text(() => e.DisplayName), description = Text(() => e.Description) };
        }
        catch (Exception)
        {
            return new { cornerstone = name };
        }
    }

    private static object Blueprints(IGameServices game)
    {
        IReputationRewardsService service = game.ReputationRewardsService;
        int waiting = service.RewardsToCollect.Value;
        return Json.NoNulls(new
        {
            waiting,
            wildcardPicks = game.EffectsService.GetWildcardPicksLeft() > 0 ? game.EffectsService.GetWildcardPicksLeft() : (int?)null,
            // The wildcard popup's list (WildcardSearchBar with no filter): the biome's wildcards the profile has and this settlement has not
            wildcardOptions = game.EffectsService.GetWildcardPicksLeft() > 0 ? WildcardOptions(game).Select(b => new
            {
                building = b.Name,
                displayName = Text(() => b.displayName.Text),
                category = b.category != null ? Text(() => b.category.displayName.Text) : null,
            }).ToList() : null,
            options = waiting > 0 ? service.GetCurrentPicks().Select((p, i) =>
            {
                BuildingModel b = Settings.GetBuilding(p.building);
                return new { option = i, building = b.Name, displayName = Text(() => b.displayName.Text), category = b.category != null ? b.category.Name : null, description = Text(() => b.Description) };
            }).ToList() : null,
            reroll = waiting > 0 && MainControllerPerks.RerollEnabled && !MainControllerPerks.AnyTutorial(game)
                ? new { price = new { good = service.GetRerollPrice().name, amount = service.GetRerollPrice().amount }, canAfford = service.CanAffordReroll() }
                : null,
        });
    }

    private static object Cornerstone(IGameServices game)
    {
        ICornerstonesService service = game.CornerstonesService;
        RewardPickState pick = service.GetCurrentPick();
        if (pick == null)
        {
            return null;
        }

        Good payoff = service.GetDeclinePayoff();
        return new
        {
            year = pick.date.year,
            options = pick.options.Select((o, i) => new { option = i, cornerstone = Effect(o) }).ToList(),
            rerollsLeft = service.GetRerollsLeft(),
            declinePayoff = new { good = payoff.name, displayName = GoodName(payoff.name), amount = payoff.amount },
            atLimit = AtCornerstoneLimit(game) ? "the cornerstone limit is reached: picking one asks which to remove (pick_cornerstone {option, remove})" : null,
            limit = game.StateService.Effects.cornerstonesLimit > 0 ? game.StateService.Effects.cornerstonesLimit : (int?)null,
        };
    }

    /// <summary>The wildcard popup's buildings: the biome's wildcards not unlocked here but unlocked on the profile (WildcardSearchBar.CanBePicked).</summary>
    private static List<BuildingModel> WildcardOptions(IGameServices game) =>
        game.BiomeService.Blueprints.wildcards.Select(w => w.building)
            .Where(b => b != null && !game.GameContentService.IsUnlocked(b) && Eremite.Controller.MetaController.Instance.MetaServices.MetaConditionsService.IsUnlocked(b))
            .OrderBy(b => b.category.order).ThenBy(b => b.Order).ToList();

    private static bool AtCornerstoneLimit(IGameServices game) =>
        game.StateService.Effects.cornerstonesLimit > 0 && game.StateService.Cornerstones.activeCornerstones.Count >= game.StateService.Effects.cornerstonesLimit;

    private static object Newcomers(IGameServices game)
    {
        INewcomersService service = game.NewcomersService;
        return new
        {
            waiting = service.AreNewcomersWaitning(),
            groups = service.AreNewcomersWaitning() ? service.GetCurrentNewcomers().Select((g, i) => new
            {
                group = i,
                villagers = g.races,
                goods = g.goods.Select(x => new { good = x.name, displayName = GoodName(x.name), amount = x.amount }).ToList(),
            }).ToList() : null,
            nextIn = service.AreNewcomersWaitning() ? (float?)null : Json.R(service.GetTimeToNextVisit()),
        };
    }

    private static class MainControllerPerks
    {
        public static bool RerollEnabled => Eremite.Controller.MetaController.Instance.MetaServices.MetaStateService.Perks.reputationRewardsRerollEnabled;

        public static bool AnyTutorial(IGameServices game) =>
            Eremite.Controller.MetaController.Instance.MetaServices.TutorialService.IsAnyTutorial(game.BiomeService.CurrentBiome);
    }

    /// <summary>GET /picks: the blueprints, the cornerstone and the newcomers waiting for a choice.</summary>
    public static object Status(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        return new
        {
            blueprints = Blueprints(game),
            cornerstone = Cornerstone(game),
            newcomers = Newcomers(game),
            note = "pick_blueprint {option | name}, pick_cornerstone {option | name | decline}, pick_newcomers {group}; each is chosen in the game's own popup",
        };
    }

    private static T InScene<T>() where T : Component =>
        Resources.FindObjectsOfTypeAll<T>().FirstOrDefault(c => c != null && c.gameObject.scene.IsValid());

    /// <summary>The popup on screen, requested first if it is not (as its HUD marker requests it), with a few frames for its slots to fill.</summary>
    private static IEnumerator Open<T>(Action request, Action<T> opened) where T : Popup
    {
        T popup = Ui.Shown<T>().FirstOrDefault();
        if (popup == null)
        {
            request();
            float start = Time.realtimeSinceStartup;
            while ((popup = Ui.Shown<T>().FirstOrDefault()) == null && Time.realtimeSinceStartup - start < 3f)
            {
                yield return null;
            }
        }

        for (int i = 0; i < 5; i++)
        {
            yield return null;
        }

        opened(popup);
    }

    private static int Option(HttpRequest request, IList<string> names, Func<string, string> display)
    {
        if (request.Has("option"))
        {
            int i = request.Int("option", 0);
            return i >= 0 && i < names.Count ? i : throw new ApiException(400, $"option {i}: there are {names.Count}");
        }

        return OptionByName(request.Str("name") ?? throw new ApiException(400, "give {option} (picks_status) or {name}"), names, display);
    }

    private static int OptionByName(string name, IList<string> names, Func<string, string> display)
    {
        int found = names.ToList().FindIndex(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase) || string.Equals(display(n), name, StringComparison.OrdinalIgnoreCase));
        if (found < 0)
        {
            found = names.ToList().FindIndex(n => n.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 || (display(n) ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        if (found < 0)
        {
            // Apostrophes and spaces vary between the model's name and the display name ("Trapper's Camp", "Trappers' Camp")
            static string Bare(string s) => new((s ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
            string bare = Bare(name);
            found = names.ToList().FindIndex(n => Bare(n).Contains(bare) || Bare(display(n)).Contains(bare));
        }

        return found >= 0 ? found : throw new ApiException(404, $"no option '{name}': " + string.Join(", ", names.Select(n => $"{n} ({display(n)})")));
    }

    private static void Fail(Action<HttpResponse> respond, Exception e)
    {
        if (e is ApiException api)
        {
            respond(HttpResponse.Error(api.Status, api.Message));
            return;
        }

        ControlPlugin.Log.LogError(e);
        respond(HttpResponse.Error(500, e.Message));
    }

    /// <summary>POST /pick/blueprint: a blueprint chosen ({option} or {name}) in the reputation rewards popup, or {reroll: true} with its reroll button.</summary>
    public static IEnumerator Blueprint(HttpRequest request, Action<HttpResponse> respond)
    {
        IGameServices game;
        try
        {
            game = State.RequireGame();
            Profiles.RequireTestProfile(request, "picking a blueprint");
            ConstructionTools.RequireInput();
            if (game.ReputationRewardsService.RewardsToCollect.Value <= 0)
            {
                throw new ApiException(409, "no blueprint waits (picks_status)");
            }

            if (game.EffectsService.GetWildcardPicksLeft() > 0)
            {
                throw new ApiException(409, $"{game.EffectsService.GetWildcardPicksLeft()} wildcard pick(s) wait first: pick_wildcard {{buildings}} (picks_status' wildcardOptions)");
            }
        }
        catch (Exception e)
        {
            Fail(respond, e);
            yield break;
        }

        ReputationRewardsPopup popup = null;
        yield return Open<ReputationRewardsPopup>(game.ReputationRewardsService.RequestPopup, p => popup = p);
        try
        {
            if (popup == null)
            {
                throw new ApiException(409, "the reputation rewards popup did not open (ui_status)");
            }

            string done;
            if (request.Bool("reroll", false))
            {
                if (!popup.rerollButton.gameObject.activeInHierarchy || !game.ReputationRewardsService.CanAffordReroll())
                {
                    throw new ApiException(409, popup.rerollButton.gameObject.activeInHierarchy ? "the reroll cannot be afforded" : "the popup has no reroll button (not unlocked, or a tutorial)");
                }

                popup.Reroll();
                done = "rerolled";
            }
            else
            {
                List<string> names = game.ReputationRewardsService.GetCurrentPicks().Select(p => p.building).ToList();
                int option = Option(request, names, n => Text(() => Settings.GetBuilding(n).displayName.Text));
                if (!game.ReputationRewardsService.CanPickOption(option))
                {
                    throw new ApiException(409, "that option cannot be picked now (the game's poll)");
                }

                popup.OnBuildingPicked(Settings.GetBuilding(names[option]));
                done = $"picked {names[option]}";
            }

            respond(HttpResponse.Json(new { done, blueprints = Blueprints(game), popupOpen = Ui.Shown<ReputationRewardsPopup>().Any() }));
        }
        catch (Exception e)
        {
            Fail(respond, e);
        }
    }

    /// <summary>
    /// POST /pick/wildcard {buildings: [names]}: the wildcard popup (a reputation reward's "any blueprint"): each building's slot clicked, then
    /// its Confirm, which the game allows only with exactly as many picks as are waiting. The buildings are unlocked in this settlement.
    /// </summary>
    public static IEnumerator Wildcard(HttpRequest request, Action<HttpResponse> respond)
    {
        IGameServices game;
        List<BuildingModel> wanted;
        try
        {
            game = State.RequireGame();
            Profiles.RequireTestProfile(request, "picking a wildcard blueprint");
            ConstructionTools.RequireInput();
            int left = game.EffectsService.GetWildcardPicksLeft();
            if (left <= 0)
            {
                throw new ApiException(409, "no wildcard pick waits (picks_status)");
            }

            List<BuildingModel> options = WildcardOptions(game);
            List<string> names = request.Json["buildings"] is Newtonsoft.Json.Linq.JArray list ? list.Select(t => t.ToString()).ToList()
                : request.Str("building") is { } one ? new List<string> { one }
                : throw new ApiException(400, "give {buildings: [names]} (picks_status' wildcardOptions)");
            wanted = names.Select(n => options[OptionByName(n, options.Select(b => b.Name).ToList(), b => Text(() => Settings.GetBuilding(b).displayName.Text))]).Distinct().ToList();
            if (wanted.Count != left)
            {
                throw new ApiException(409, $"{left} wildcard pick(s) wait: the popup's Confirm takes exactly that many (given {wanted.Count})");
            }
        }
        catch (Exception e)
        {
            Fail(respond, e);
            yield break;
        }

        WildcardPopup popup = null;
        yield return Open<WildcardPopup>(game.ReputationRewardsService.RequestPopup, p => popup = p);
        try
        {
            if (popup == null)
            {
                throw new ApiException(409, "the wildcard popup did not open (ui_status)");
            }

            foreach (BuildingModel b in wanted)
            {
                WildcardSlot slot = popup.slots.FirstOrDefault(s => s != null && s.gameObject.activeInHierarchy && s.GetModel() == b)
                                    ?? throw new ApiException(409, $"the wildcard popup shows no slot for {b.Name}");
                if (!popup.picks.Contains(b))
                {
                    popup.OnSlotClicked(slot);
                }
            }

            if (!popup.confirmButton.interactable)
            {
                throw new ApiException(409, $"the popup's Confirm is off ({popup.picks.Count} picked of {game.EffectsService.GetWildcardPicksLeft()})");
            }

            popup.confirmButton.onClick.Invoke();
            respond(HttpResponse.Json(new
            {
                picked = wanted.Select(b => b.Name).ToList(),
                unlocked = wanted.Select(b => new { building = b.Name, here = game.GameContentService.IsUnlocked(b) }).ToList(),
                wildcardPicksLeft = game.EffectsService.GetWildcardPicksLeft(),
                blueprints = Blueprints(game),
            }));
        }
        catch (Exception e)
        {
            Fail(respond, e);
        }
    }

    /// <summary>POST /pick/cornerstone: the year's cornerstone chosen ({option} or {name}) in its popup, {decline: true} (its payoff), or {reroll: true}.</summary>
    public static IEnumerator Cornerstone(HttpRequest request, Action<HttpResponse> respond)
    {
        IGameServices game;
        try
        {
            game = State.RequireGame();
            Profiles.RequireTestProfile(request, "picking a cornerstone");
            ConstructionTools.RequireInput();
            if (game.CornerstonesService.GetCurrentPick() == null)
            {
                throw new ApiException(409, "no cornerstone waits (picks_status)");
            }
        }
        catch (Exception e)
        {
            Fail(respond, e);
            yield break;
        }

        RewardPickPopup popup = null;
        yield return Open<RewardPickPopup>(() => game.GameBlackboardService.OnRewardsPopupRequested.OnNext(Unit.Default), p => popup = p);
        string done = null;
        string removing = null;
        try
        {
            if (popup == null)
            {
                throw new ApiException(409, "the cornerstone popup did not open (ui_status)");
            }

            if (request.Bool("reroll", false))
            {
                if (game.CornerstonesService.GetRerollsLeft() <= 0)
                {
                    throw new ApiException(409, "no rerolls left");
                }

                popup.Reroll();
                done = "rerolled";
            }
            else if (request.Bool("decline", false))
            {
                Good payoff = game.CornerstonesService.GetDeclinePayoff();
                popup.Skip();
                done = $"declined for {payoff.amount} {GoodName(payoff.name)}";
            }
            else
            {
                List<string> names = game.CornerstonesService.GetCurrentPick().options;
                int option = Option(request, names, n => Text(() => Settings.GetEffect(n).DisplayName));
                if (AtCornerstoneLimit(game))
                {
                    List<string> active = game.StateService.Cornerstones.activeCornerstones;
                    string remove = request.Str("remove") ?? throw new ApiException(409,
                        "the cornerstone limit is reached: the game asks which one to remove. Give {remove} (one of: " +
                        string.Join(", ", active.Select(a => $"{a} ({Text(() => Settings.GetEffect(a).DisplayName)})")) + ") or decline instead");
                    removing = active.FirstOrDefault(a => string.Equals(a, remove, StringComparison.OrdinalIgnoreCase) ||
                                                          string.Equals(Text(() => Settings.GetEffect(a).DisplayName), remove, StringComparison.OrdinalIgnoreCase))
                               ?? throw new ApiException(404, $"no active cornerstone '{remove}': " + string.Join(", ", active.Select(a => Text(() => Settings.GetEffect(a).DisplayName) ?? a)));
                }

                if (!game.CornerstonesService.CanPickOption(option))
                {
                    throw new ApiException(409, "that option cannot be picked now (the game's poll)");
                }

                popup.OnRewardPicked(Settings.GetEffect(names[option]));
                done = $"picked {names[option]}";
            }
        }
        catch (Exception e)
        {
            Fail(respond, e);
            yield break;
        }

        if (removing != null)
        {
            // The pick asked which cornerstone to remove (CornerstonesLimitPickPopup): its slot, then its Confirm
            CornerstonesLimitPickPopup limit = null;
            float until = Time.realtimeSinceStartup + 3f;
            while ((limit = Ui.Shown<CornerstonesLimitPickPopup>().FirstOrDefault()) == null && Time.realtimeSinceStartup < until)
            {
                yield return null;
            }

            for (int i = 0; i < 5; i++)
            {
                yield return null;
            }

            try
            {
                if (limit == null)
                {
                    throw new ApiException(409, "the pick did not ask which cornerstone to remove (ui_status)");
                }

                CornerstonesLimitPickSlot slot = limit.slots.FirstOrDefault(s => s != null && s.gameObject.activeInHierarchy && s.GetState()?.name == removing)
                                                 ?? throw new ApiException(409, $"the removal popup has no slot for {removing}");
                slot.button.onClick.Invoke();
                if (!limit.confirmButton.interactable)
                {
                    throw new ApiException(409, "the removal popup's Confirm stayed off after the slot's click");
                }

                limit.confirmButton.onClick.Invoke();
                done += $", removed {removing}";
            }
            catch (Exception e)
            {
                Fail(respond, e);
                yield break;
            }

            for (int i = 0; i < 3; i++)
            {
                yield return null;
            }
        }

        yield return null;
        respond(HttpResponse.Json(new { done, cornerstone = Cornerstone(game), active = game.StateService.Cornerstones.activeCornerstones.Select(Effect).ToList(), popupOpen = Ui.Shown<RewardPickPopup>().Any() }));
    }

    /// <summary>POST /pick/newcomers: a newcomers {group} chosen in the newcomers popup: its villagers join and its goods go to storage.</summary>
    public static IEnumerator NewcomersPick(HttpRequest request, Action<HttpResponse> respond)
    {
        IGameServices game;
        List<NewcomersGroup> groups;
        try
        {
            game = State.RequireGame();
            Profiles.RequireTestProfile(request, "picking newcomers");
            ConstructionTools.RequireInput();
            if (!game.NewcomersService.AreNewcomersWaitning())
            {
                throw new ApiException(409, $"no newcomers wait; the next come in {Json.R(game.NewcomersService.GetTimeToNextVisit())} s");
            }

            groups = game.NewcomersService.GetCurrentNewcomers();
        }
        catch (Exception e)
        {
            Fail(respond, e);
            yield break;
        }

        NewcomersPopup popup = null;
        yield return Open<NewcomersPopup>(() => game.GameBlackboardService.OnNewcomersPopupRequested.OnNext(groups), p => popup = p);
        try
        {
            int group = request.Int("group", 0);
            if (popup == null)
            {
                throw new ApiException(409, "the newcomers popup did not open (ui_status)");
            }

            if (group < 0 || group >= groups.Count)
            {
                throw new ApiException(400, $"group {group}: there are {groups.Count}");
            }

            if (!game.NewcomersService.CanPickOption(group))
            {
                throw new ApiException(409, "that group cannot be picked now (the game's poll)");
            }

            int before = game.VillagersService.Villagers.Count;
            popup.OnGroupPicked(groups[group]);
            respond(HttpResponse.Json(new { picked = group, villagers = new { before, now = game.VillagersService.Villagers.Count }, newcomers = Newcomers(game) }));
        }
        catch (Exception e)
        {
            Fail(respond, e);
        }
    }
}
