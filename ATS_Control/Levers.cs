using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite.Buildings;
using Eremite.Model;
using Eremite.Services;
using Eremite.View.HUD;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// B-34: the levers on a race's resolve. The read (`resolve_levers`): per race, its resolve against the threshold, the favour button as the
/// race panel shows it (whether it can be pressed and the tooltip's words, the resolve it gives and costs the others, the cooldown), and each
/// need with whether it is met, allowed, and what serves it here (buildings standing, blueprints owned but not built, goods in store); plus
/// consumption control (on for the profile, blocked by an effect) and the raw food permits. The acts: `resolve_favor` presses the race
/// panel's favour button; `needs_permit` sets a permit as the consumption popup's toggles do.
/// </summary>
internal static class LeverTools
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

    private static T Safe<T>(Func<T> f, T fallback = default)
    {
        try
        {
            return f();
        }
        catch (Exception)
        {
            return fallback;
        }
    }

    private static string GoodName(string good) => Text(() => Settings.GetGood(good).displayName.Text) ?? good;

    private static RaceModel FindRace(string name) =>
        Settings.Races.FirstOrDefault(r => r != null && (string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase) ||
                                                         string.Equals(Text(() => r.displayName.Text), name, StringComparison.OrdinalIgnoreCase) ||
                                                         string.Equals(Text(() => r.pluralName.Text), name, StringComparison.OrdinalIgnoreCase)))
        ?? throw new ApiException(404, $"no race named '{name}'");

    private static NeedModel FindNeed(RaceModel race, string name)
    {
        IEnumerable<NeedModel> needs = race != null ? race.needs.Where(n => n != null) : Settings.Needs.Where(n => n != null);
        List<NeedModel> list = needs.ToList();
        return list.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase))
               ?? list.FirstOrDefault(n => string.Equals(Text(() => n.DisplayName), name, StringComparison.OrdinalIgnoreCase))
               ?? list.FirstOrDefault(n => n.referenceGood != null && (string.Equals(n.referenceGood.Name, name, StringComparison.OrdinalIgnoreCase) ||
                                                                      string.Equals(Text(() => n.referenceGood.displayName.Text), name, StringComparison.OrdinalIgnoreCase)))
               ?? throw new ApiException(404, $"no need '{name}'" + (race != null ? $" for the {race.Name}: " + string.Join(", ", list.Where(n => n.isVisible).Select(n => n.Name)) : ""));
    }

    /// <summary>Consumption control as the popup's button sees it: on for the profile and not a tutorial; blocked by an effect (the popup's words).</summary>
    private static object Consumption(IGameServices game)
    {
        bool enabled = Enabled(game);
        bool blocked = game.EffectsService.IsConsumptionControlBlocked();
        return new
        {
            enabled,
            blocked = blocked ? Text(() => Eremite.Services.TextsGatekeeper.GetText("GameUI_ConsumptionPopupButton_Blocked")) ?? "blocked by an effect" : null,
            rawFood = game.StateService.Actors.rawFoodConsumptionPermits?.Select(p => new { good = p.Key, displayName = GoodName(p.Key), allowed = p.Value, inStorage = game.StorageService.Main.GetAmount(p.Key) }).ToList(),
            note = enabled
                ? "needs_permit {race, need, on} forbids or allows a complex food or service for a race ({need, on} with no race: every race, as the popup's need column does); " +
                  "{raw_food: good, on} whether villagers may eat that raw food. A race denied a need others get feels it as unfair treatment"
                : "consumption control is not unlocked on this profile (the Smoldering City's upgrade), or this is a tutorial",
        };
    }

    private static bool Enabled(IGameServices game) =>
        Eremite.Controller.MetaController.Instance.MetaServices.MetaPerksService.IsConsumptionControlEnabled() &&
        !Eremite.Controller.MetaController.Instance.MetaServices.TutorialService.IsAnyTutorial(game.BiomeService.CurrentBiome);

    /// <summary>The favour button on a race's panel (one per race in the HUD's race slots).</summary>
    private static FavoringButton Button(RaceModel race) =>
        Object.FindObjectsOfType<FavoringButton>(true).FirstOrDefault(b => b.race == race);

    private static object Favor(IGameServices game, RaceModel race)
    {
        IResolveService resolve = game.ResolveService;
        FavoringButton button = Button(race);
        bool canPress = race.canBeFavored && !resolve.IsFavoringOnCooldown() && !game.EffectsService.IsFavoringBlocked() &&
                        game.VillagersService.GetRaceAmount(race.Name) > 0 &&
                        game.RacesService.GetRevealedRaces().Any(r => r != race.Name && game.VillagersService.GetRaceAmount(r) > 0);
        return new
        {
            favored = resolve.IsFavored(race.Name),
            anyFavored = resolve.IsAnyFavored() ? game.StateService.Actors.favoriteRace : null,
            canPress = canPress || resolve.IsFavored(race.Name),
            cooldownLeft = resolve.IsFavoringOnCooldown() ? Json.R(resolve.GetFavorCooldownLeft()) : (float?)null,
            resolveForRace = Safe(() => game.EffectsService.GetResolveFor(Settings.resolveConfig.favoringEffect)),
            resolveForOthers = Safe(() => game.EffectsService.GetResolveFor(Settings.resolveConfig.favoringPenalty)),
            tooltip = button != null ? Text(button.GetTooltipDesc) : null,
        };
    }

    private static IEnumerable<Building> Standing(IGameServices game) => game.BuildingsService.Buildings.Values.Where(b => b != null);

    /// <summary>Who serves a need here: houses and service buildings standing (finished or not), and those unlocked but not built.</summary>
    private static object ServedBy(IGameServices game, NeedModel need)
    {
        // A house or a service building serves it directly; for a need with a good (a complex food, a coat...), the buildings that make the good
        string good = need.referenceGood != null ? need.referenceGood.Name : null;
        bool Serves(BuildingModel b) => (b is HouseModel h && h.servedNeeds != null && h.servedNeeds.Contains(need)) ||
                                        (b is InstitutionModel i && i.recipes != null && i.recipes.Any(r => r.servedNeed == need)) ||
                                        (good != null && Data.RecipesHere(game, b).Any(r => Data.RecipeGood(r) == good));
        List<Building> standing = Standing(game).Where(b => b.BuildingModel != null && Serves(b.BuildingModel)).ToList();
        List<string> unlocked = Settings.Buildings
            .Where(b => b != null && b.isInShop && Serves(b) && Safe(() => game.GameContentService.IsUnlocked(b)) && standing.All(s => s.BuildingModel != b))
            .Select(b => Text(() => b.displayName.Text) ?? b.Name).ToList();
        return new
        {
            standing = standing.Count > 0 ? standing.GroupBy(b => b.BuildingModel).Select(g => new
            {
                building = Text(() => g.Key.displayName.Text) ?? g.Key.Name,
                count = g.Count(),
                finished = g.Count(b => b.IsFinished()),
            }).ToList() : null,
            unlockedNotBuilt = unlocked.Count > 0 ? unlocked : null,
        };
    }

    /// <summary>GET /resolve/levers: per race, resolve, the favour button, and each need with what serves it here; consumption control.</summary>
    public static object Levers(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        IResolveService resolve = game.ResolveService;
        INeedsService needs = game.NeedsService;
        List<RaceModel> races = request.Str("race") is { } name
            ? new List<RaceModel> { FindRace(name) }
            : game.VillagersService.Races.Where(r => r.Value.Count > 0).Select(r => Settings.GetRace(r.Key)).Where(r => r != null).OrderBy(r => r.order).ToList();
        return new
        {
            note = "a race gives reputation while its resolve is at or above its threshold. Levers: favour one race (resolve_favor: it gains resolveForRace, every other race " +
                   "loses resolveForOthers, and a cooldown follows its end), meet more needs (build what serves them, make the goods), or forbid a need to save its goods " +
                   "(needs_permit; unfair if others get it). servedBy: the buildings that serve the need or make its good (a house, a service building, a workshop), " +
                   "standing here, and those unlocked here but not built",
            consumptionControl = Consumption(game),
            races = races.Select(r =>
            {
                int villagers = game.VillagersService.GetRaceAmount(r.Name);
                return new
                {
                    race = r.Name,
                    displayName = Text(() => r.pluralName.Text),
                    villagers,
                    resolve = resolve.GetRoundedResolveFor(r.Name),
                    target = resolve.PreviewTargetResolveFor(r.Name),
                    threshold = resolve.GetMinResolveForReputation(r.Name),
                    reputationPerMinute = Json.R(resolve.GetDisplayableReputationChange(r.Name) * 60f),
                    favor = Favor(game, r),
                    homeless = game.VillagersService.GetHomelessAmount(r.Name),
                    needs = r.needs.Where(n => n != null && n.isVisible).OrderBy(n => n.order).Select(n => Json.NoNulls(new
                    {
                        need = n.Name,
                        displayName = Text(() => n.DisplayName),
                        category = Text(() => n.category.displayName.Text),
                        good = n.referenceGood != null ? n.referenceGood.Name : null,
                        met = Safe(() => needs.CountVillagersWithFulfilled(n, r)),
                        allowed = Safe(() => (bool?)needs.IsPermited(r, n)),
                        averageImpact = Safe(() => n.HasFallbackEffect
                            ? resolve.GetRoundedAverageResolveImpact(r.Name, n.effect, n.fallbackEffect)
                            : resolve.GetRoundedAverageResolveImpact(r.Name, n.effect)),
                        maxImpact = Safe(() => (int?)needs.GetMaxResolveImpact(r, n)),
                        inStorage = n.referenceGood != null ? game.StorageService.Main.GetAmount(n.referenceGood.Name) : (int?)null,
                        servedBy = ServedBy(game, n),
                    })).ToList(),
                };
            }).ToList(),
        };
    }

    /// <summary>
    /// POST /resolve/favor {race} | {stop: true}: the race panel's favour button pressed (FavoringButton.OnClick): a race not favoured is
    /// favoured (another race's favour ends first, which starts the cooldown); the race favoured stops. Refused as the button is greyed.
    /// </summary>
    public static IEnumerator FavorRace(HttpRequest request, Action<HttpResponse> respond)
    {
        IGameServices game;
        RaceModel race;
        try
        {
            game = State.RequireGame();
            Profiles.RequireTestProfile(request, "favouring a race");
            ConstructionTools.RequireInput();
            if (request.Bool("stop", false))
            {
                string favored = game.StateService.Actors.favoriteRace;
                if (favored == null)
                {
                    throw new ApiException(409, "no race is favoured");
                }

                race = Settings.GetRace(favored);
            }
            else
            {
                race = FindRace(request.Str("race") ?? throw new ApiException(400, "give {race} (or {stop: true})"));
            }
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        FavoringButton button = Button(race);
        bool opened = false;
        if (button == null || !button.gameObject.activeInHierarchy)
        {
            game.GameBlackboardService.OnRacePanelShowRequested.OnNext(race);
            opened = true;
            for (int i = 0; i < 30; i++)
            {
                yield return null;
                button = Button(race);
                if (button != null && button.gameObject.activeInHierarchy && i >= 5)
                {
                    break;
                }
            }
        }

        if (button == null || !button.gameObject.activeInHierarchy)
        {
            respond(HttpResponse.Error(409, $"the {race.Name}' race panel did not open: is the race in the HUD? (ui_status)"));
            yield break;
        }

        // Let the button's Update set its interactable flag for this frame
        yield return null;
        bool wasFavored = game.ResolveService.IsFavored(race.Name);
        string before = game.StateService.Actors.favoriteRace;
        Dictionary<string, int> targets = game.VillagersService.Races.Where(r => r.Value.Count > 0).ToDictionary(r => r.Key, r => game.ResolveService.PreviewTargetResolveFor(r.Key));
        if (!button.button.interactable)
        {
            string why = Text(button.GetTooltipDesc);
            if (game.ResolveService.IsFavoringOnCooldown())
            {
                why = $"on cooldown for {Json.R(game.ResolveService.GetFavorCooldownLeft())} s more. " + why;
            }

            if (opened)
            {
                game.GameBlackboardService.OnRacePanelHideRequested.OnNext(race);
            }

            respond(HttpResponse.Error(409, "the favour button is greyed out: " + why));
            yield break;
        }

        button.button.onClick.Invoke();
        for (int i = 0; i < 3; i++)
        {
            yield return null;
        }

        if (opened)
        {
            game.GameBlackboardService.OnRacePanelHideRequested.OnNext(race);
        }

        IResolveService resolve = game.ResolveService;
        string after = game.StateService.Actors.favoriteRace;
        respond(HttpResponse.Json(new
        {
            pressed = race.Name,
            before,
            favored = after,
            what = wasFavored ? "favour ended" : after == race.Name ? (before != null ? $"{before}' favour ended, {race.Name} favoured" : $"{race.Name} favoured")
                : before != null ? $"{before}' favour ended; the cooldown keeps {race.Name} from being favoured yet" : "nothing changed",
            cooldownLeft = resolve.IsFavoringOnCooldown() ? Json.R(resolve.GetFavorCooldownLeft()) : (float?)null,
            targets = targets.ToDictionary(p => p.Key, p => new { before = p.Value, after = resolve.PreviewTargetResolveFor(p.Key) }),
        }));
    }

    /// <summary>
    /// POST /needs/permit: {race, need, on} one race's permit for a need (the race row's toggle), {need, on} every race's (the need column's
    /// toggle), {raw_food, on} a raw food's (the raw food toggles). Refused as the popup is: consumption control locked or blocked, a need it
    /// cannot forbid.
    /// </summary>
    public static object Permit(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Profiles.RequireTestProfile(request, "changing consumption control");
        ConstructionTools.RequireInput();
        if (!Enabled(game))
        {
            throw new ApiException(409, "consumption control is not unlocked on this profile (a Smoldering City upgrade), or this is a tutorial settlement");
        }

        if (game.EffectsService.IsConsumptionControlBlocked())
        {
            throw new ApiException(409, "consumption control is blocked: " + (Text(() => Eremite.Services.TextsGatekeeper.GetText("GameUI_ConsumptionPopupButton_Blocked")) ?? "by an effect"));
        }

        if (!request.Has("on"))
        {
            throw new ApiException(400, "give {on: true|false}");
        }

        bool on = request.Bool("on", true);
        INeedsService needs = game.NeedsService;
        if (request.Str("raw_food") is { } rawName)
        {
            Dictionary<string, bool> permits = game.StateService.Actors.rawFoodConsumptionPermits;
            string good = permits.Keys.FirstOrDefault(k => string.Equals(k, rawName, StringComparison.OrdinalIgnoreCase) || string.Equals(GoodName(k), rawName, StringComparison.OrdinalIgnoreCase))
                          ?? throw new ApiException(404, $"no raw food '{rawName}': " + string.Join(", ", permits.Keys.Select(GoodName)));
            needs.SetPermision(good, on);
            return new { rawFood = good, displayName = GoodName(good), allowed = needs.IsPermited(good) };
        }

        string needName = request.Str("need") ?? throw new ApiException(400, "give {need} (with {race} for one race) or {raw_food}");
        string raceName = request.Str("race");
        List<RaceModel> races;
        NeedModel need;
        if (raceName != null)
        {
            RaceModel race = FindRace(raceName);
            need = FindNeed(race, needName);
            races = new List<RaceModel> { race };
        }
        else
        {
            need = FindNeed(null, needName);
            // The popup's need column (NeedGlobalConsumptionSlot): every revealed race that has the need
            races = game.RacesService.Races.Where(r => game.RacesService.IsRevealed(r) && r.HasNeed(need)).ToList();
        }

        if (!need.canBeProhibited)
        {
            throw new ApiException(409, $"{Text(() => need.DisplayName) ?? need.Name} cannot be forbidden (the popup has no toggle for it)");
        }

        foreach (RaceModel r in races)
        {
            needs.SetPermision(r, need, on);
        }

        return new
        {
            need = need.Name,
            displayName = Text(() => need.DisplayName),
            races = races.Select(r => new
            {
                race = r.Name,
                allowed = needs.IsPermited(r, need),
                unfair = Safe(() => (bool?)needs.IsUnfairlyProhibited(r, need)),
                target = game.ResolveService.PreviewTargetResolveFor(r.Name),
            }).ToList(),
            note = "the villagers' resolve follows at their next meal or service; resolve_levers and resolve_status show it",
        };
    }
}
