using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Eremite.Model;
using Eremite.Model.Meta;
using Eremite.Model.State;
using Eremite.Services.World;
using Eremite.View.UI;
using Eremite.WorldMap;
using Eremite.WorldMap.Controllers;
using Eremite.WorldMap.UI;
using UniRx;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// B-30: the profile's progress (MetaStateService: level, experience, the meta currencies, the highest difficulty won, the
/// features MetaPerksService switches on) and the Smoldering City's upgrades (CapitalService), bought as the player buys one:
/// into the citadel (EnterCitadelButton), its upgrades popup (CapitalUpgradePopup), an upgrade's preview and its Buy button
/// (CapitalUpgradePreview), then out again (CapitalHUD's close), which the world map's tutorial waits for.
/// </summary>
internal static class Capital
{
    private static object Reward(MetaRewardModel reward) => new
    {
        reward = reward.Name,
        displayName = Words.Of(() => reward.DisplayName),
        description = Words.Of(() => reward.Description),
        amount = Words.Of(reward.GetAmountText),
    };

    /// <summary>GET /meta: works on the world map and in a settlement.</summary>
    public static object MetaStatus(HttpRequest request)
    {
        if (!State.MetaReady)
        {
            throw new ApiException(409, $"the profile's services are not up (phase: {State.Phase()})");
        }

        var meta = World.Meta;
        LevelState level = meta.MetaStateService.Level;
        MetaStats stats = meta.MetaStateService.Stats;
        MetaPerksState perks = meta.MetaStateService.Perks;
        DifficultyModel highest = Words.Settings.difficulties.FirstOrDefault(d => d.index == stats.highestWonDifficulty);
        Dictionary<string, object> numbers = Json.SimpleMembers(perks);
        return new
        {
            level = level.level,
            experience = level.exp,
            toNextLevel = level.targetExp,
            lastLevel = meta.MetaEconomyService.IsLastLevel(level),
            experienceWaiting = meta.MetaStateService.Rewards.expToGrant,
            currencies = Words.Settings.metaCurrencies.Select(c => new
            {
                currency = c.Name,
                displayName = Words.Of(() => c.DisplayName),
                amount = meta.MetaEconomyService.GetAmount(c),
                thisCycle = meta.MetaEconomyService.GetCycleAmount(c),
            }).ToList(),
            highestWonDifficulty = highest != null ? Words.Difficulty(highest) : (object)stats.highestWonDifficulty,
            maxUnlockedDifficulty = Words.Difficulty(meta.MetaConditionsService.GetMaxUnlockedDifficulty()),
            highestWonSeal = stats.highestWonSeal,
            settlements = new { started = stats.gamesStarted, finished = stats.gamesFinished, won = stats.gamesWon, lost = stats.gamesLost },
            features = numbers.Where(p => p.Value is bool).ToDictionary(p => p.Key, p => p.Value),
            bonuses = numbers.Where(p => p.Value is not bool && Convert.ToDouble(p.Value) != 0).ToDictionary(p => p.Key, p => p.Value),
            embarkPoints = meta.MetaPerksService.GetBasePreparationPoints(),
            caravans = meta.MetaPerksService.GetCaravansAmount(),
            unlockedFactions = perks.unlockedFactions,
            racesWithRevealEffect = perks.racesWithRevealEffect,
            housesWithUpgrades = perks.housesWithUpgrades,
            upgradesBought = meta.MetaStateService.Capital.unlockedUpgrades.Count,
        };
    }

    private static ICapitalService Service => World.Services.CapitalService;

    private static string WhyNot(CapitalStructureModel structure, CapitalUpgradeModel upgrade)
    {
        ICapitalService service = Service;
        if (service.IsUnlocked(upgrade))
        {
            return "bought";
        }

        if (!upgrade.HasAccessTo())
        {
            return "needs a DLC";
        }

        if (World.Meta.MetaStateService.Level.level < upgrade.requiredLevel)
        {
            return $"needs level {upgrade.requiredLevel}";
        }

        if (!service.IsReached(structure, upgrade))
        {
            return "the structure's earlier upgrades first";
        }

        return service.CanBeBought(structure, upgrade) ? null : "not enough currency";
    }

    private static object Upgrade(CapitalStructureModel structure, CapitalUpgradeModel upgrade)
    {
        ICapitalService service = Service;
        string why = WhyNot(structure, upgrade);
        return Json.NoNulls(new
        {
            upgrade = upgrade.Name,
            displayName = Words.Of(() => upgrade.displayName.Text),
            level = Array.IndexOf(structure.upgrades, upgrade) + 1,
            requiredLevel = upgrade.requiredLevel,
            price = Words.Currencies(upgrade.price),
            rewards = upgrade.rewards.Select(Reward).ToList(),
            bought = service.IsUnlocked(upgrade) ? true : (bool?)null,
            canBuy = why == null,
            whyNot = why == "bought" ? null : why,
        });
    }

    /// <summary>GET /capital {all}: every structure with its upgrades; by default the bought ones and the next of each structure.</summary>
    public static object Status(HttpRequest request)
    {
        ICapitalService service = Service;
        bool all = request.Bool("all", false);
        return new
        {
            level = World.Meta.MetaStateService.Level.level,
            currencies = Words.Settings.metaCurrencies.Select(c => Words.Currency(new MetaCurrency(c.Name, World.Meta.MetaEconomyService.GetAmount(c)))).ToList(),
            inCitadel = InCitadel(),
            popupOpen = Ui.Shown<CapitalUpgradePopup>().Any(),
            canBuyAny = Words.Settings.capitalStructures.Any(s => s.upgrades.Any(u => !service.IsUnlocked(u) && service.CanBeBought(s, u) && u.HasAccessTo())),
            structures = Words.Settings.capitalStructures.Select(s =>
            {
                List<CapitalUpgradeModel> shown = all ? s.upgrades.ToList()
                    : s.upgrades.Where(service.IsUnlocked).Concat(s.upgrades.Where(u => !service.IsUnlocked(u) && u.HasAccessTo()).Take(1)).ToList();
                return new
                {
                    structure = s.Name,
                    displayName = Words.Of(() => s.displayName.Text),
                    level = service.GetStructureLevel(s),
                    upgrades = shown.Select(u => Upgrade(s, u)).ToList(),
                };
            }).ToList(),
        };
    }

    private static WorldTransitionController Transition => Object.FindObjectOfType<WorldTransitionController>();

    private static bool InCitadel()
    {
        WorldTransitionController transition = Transition;
        return transition != null && transition.capitalParent != null && transition.capitalParent.activeSelf;
    }

    private static (CapitalStructureModel, CapitalUpgradeModel) Find(string key)
    {
        var all = Words.Settings.capitalStructures.SelectMany(s => s.upgrades.Select(u => (structure: s, upgrade: u))).ToList();
        string Display((CapitalStructureModel s, CapitalUpgradeModel u) p) => Words.Of(() => p.u.displayName.Text);
        var hits = all.Where(p => string.Equals(p.upgrade.Name, key, StringComparison.OrdinalIgnoreCase)).ToList();
        if (hits.Count == 0)
        {
            // A display name is shared by a structure's levels ("Embarkation Point" I, II...): the next one not bought
            hits = all.Where(p => string.Equals(Display(p), key, StringComparison.OrdinalIgnoreCase) || p.upgrade.Name.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0
                                  || (Display(p) ?? "").IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(p => Service.IsUnlocked(p.upgrade)).ToList();
        }

        return hits.Count > 0 ? hits[0] : throw new ApiException(404, $"no Smoldering City upgrade matches '{key}'; capital_status lists them");
    }

    private static IEnumerator WaitFor(Func<bool> done, float seconds)
    {
        float until = Time.realtimeSinceStartup + seconds;
        while (!done() && Time.realtimeSinceStartup < until)
        {
            yield return null;
        }
    }

    /// <summary>Out of the citadel as its HUD's close button does, waiting for the world (OnWorldEnabled).</summary>
    private static IEnumerator Leave(IWorldServices services)
    {
        CapitalUpgradePopup popup = Ui.Shown<CapitalUpgradePopup>().FirstOrDefault();
        if (popup != null)
        {
            popup.closeButton.onClick.Invoke();
            yield return WaitFor(() => !Ui.Shown<CapitalUpgradePopup>().Any(), 3f);
        }

        CapitalHUD hud = Object.FindObjectOfType<CapitalHUD>();
        if (hud != null && InCitadel())
        {
            hud.closeButton.onClick.Invoke();
            yield return WaitFor(() => !InCitadel(), 5f);
            yield return WaitFor(() => !((Eremite.Controller.MainController.Instance as Eremite.Controller.MainController)?.AppServices?.InputService?.IsLocked() ?? false), 3f); // the camera zooms out, then the input is given back
        }
    }

    /// <summary>
    /// POST /capital/buy {upgrade, stay}: into the citadel, the upgrades popup, the upgrade's preview, its Buy button; then out
    /// to the world map again unless {stay: true}. Refused as the preview's button is off, with the reason.
    /// </summary>
    public static IEnumerator Buy(HttpRequest request, Action<HttpResponse> respond)
    {
        IWorldServices services;
        CapitalStructureModel structure;
        CapitalUpgradeModel upgrade;
        try
        {
            services = World.Services;
            Profiles.RequireTestProfile(request, "buying a Smoldering City upgrade");
            if (World.Meta.IronmanService.IsIronmanMode)
            {
                throw new ApiException(409, "an Ironman run buys its upgrades another way (not a tool)");
            }

            (structure, upgrade) = Find(request.Str("upgrade") ?? throw new ApiException(400, "give {upgrade}: its name or display name, from capital_status"));
            string why = WhyNot(structure, upgrade);
            if (why != null)
            {
                throw new ApiException(409, $"{Words.Of(() => upgrade.displayName.Text)} ({upgrade.Name}) cannot be bought: {why}");
            }
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        List<string> steps = [];
        if (!InCitadel())
        {
            services.WorldBlackboardService.OnCapitalFieldClicked.OnNext(services.WorldMapService.GetField(Vector3Int.zero)); // EnterCitadelButton
            yield return WaitFor(InCitadel, 6f);
            if (!InCitadel())
            {
                respond(HttpResponse.Error(409, "the citadel did not open; ui_status says what is on screen"));
                yield break;
            }

            steps.Add("into the citadel");
            yield return WaitFor(() => false, 1f); // its transition plays on
        }

        CapitalUpgradePopup popup = Ui.Shown<CapitalUpgradePopup>().FirstOrDefault();
        if (popup == null)
        {
            services.WorldBlackboardService.CapitalUpgradePanelRequested.OnNext(true); // the citadel's upgrades button
            yield return WaitFor(() => (popup = Ui.Shown<CapitalUpgradePopup>().FirstOrDefault()) != null, 5f);
            if (popup == null)
            {
                respond(HttpResponse.Error(409, "the upgrades popup did not open"));
                yield break;
            }

            steps.Add("the upgrades popup");
            for (int i = 0; i < 3; i++)
            {
                yield return null;
            }
        }

        services.WorldBlackboardService.CapitalUpgradPreviewRequested.OnNext(new CapitalUpgradePreviewRequest(structure, upgrade)); // the upgrade's slot
        CapitalUpgradePreview preview = null;
        yield return WaitFor(() => (preview = popup.GetComponentsInChildren<CapitalUpgradePreview>(false).FirstOrDefault(p => p.model == upgrade)) != null, 3f);
        if (preview == null)
        {
            respond(HttpResponse.Error(409, "the upgrade's preview did not show"));
            yield break;
        }

        yield return null;
        if (!preview.unlockButton.gameObject.activeInHierarchy || !preview.unlockButton.CanInteract)
        {
            respond(HttpResponse.Error(409, $"the preview's Buy button is off: {Words.Of(preview.GetLockedButtonDesc) ?? WhyNot(structure, upgrade) ?? "no reason given"}"));
            yield break;
        }

        preview.unlockButton.OnClick.OnNext(Unit.Default); // Buy
        steps.Add("bought " + Words.Of(() => upgrade.displayName.Text));
        for (int i = 0; i < 3; i++)
        {
            yield return null;
        }

        bool bought = Service.IsUnlocked(upgrade);
        if (!request.Bool("stay", false))
        {
            yield return Leave(services);
            steps.Add(InCitadel() ? "still in the citadel" : "back on the world map");
        }

        try
        {
            respond(HttpResponse.Json(new
            {
                bought,
                upgrade = Upgrade(structure, upgrade),
                steps,
                rewards = upgrade.rewards.Select(Reward).ToList(),
                currencies = Words.Settings.metaCurrencies.Select(c => Words.Currency(new MetaCurrency(c.Name, World.Meta.MetaEconomyService.GetAmount(c)))).ToList(),
                inCitadel = InCitadel(),
                ui = Ui.Status(),
            }));
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogError(e);
            respond(HttpResponse.Error(500, e.Message));
        }
    }

    /// <summary>POST /capital/leave: out of the citadel (its popup closed first), as its HUD's close button does.</summary>
    public static IEnumerator LeaveRoute(HttpRequest request, Action<HttpResponse> respond)
    {
        IWorldServices services;
        try
        {
            services = World.Services;
            if (!InCitadel() && !Ui.Shown<CapitalUpgradePopup>().Any())
            {
                throw new ApiException(409, "not in the citadel");
            }
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        yield return Leave(services);
        respond(HttpResponse.Json(new { inCitadel = InCitadel(), ui = Ui.Status() }));
    }
}
