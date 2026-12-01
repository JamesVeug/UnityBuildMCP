using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Eremite.Buildings;
using Eremite.Buildings.UI;
using Eremite.Buildings.UI.Rainpunk;
using Eremite.Controller;
using Eremite.Services;
using Eremite.Tutorial.Model;
using UniRx;
using UnityEngine.UI;

namespace UnityMcp.Control;

/// <summary>
/// T-06: the least of rainpunk tutorial 4 needs. A workshop with rainpunk (its model's engines) shows a Rainpunk tab on its panel when the
/// profile has rainpunk on (WorkshopPanel.ShouldRainpankBeEnabled); until its engines are installed the tab shows the install button with
/// its price (BuildingRainpunkPanel.Unlock: Workshop.UnlockRainpunk takes the price from the main storage). Installed, each engine has a
/// pressure gauge (requested level 0 to max), perks at levels, and draws the workshop's water from the storage. Reading all that and
/// pressing the install button are the tools; the gauges and the rest stay after the goal (BACKLOG.md).
/// </summary>
internal static class RainpunkTools
{
    private static readonly FieldInfo RainpunkPanelField = typeof(WorkshopPanel).GetField("rainpunkPanel", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo UnlockButtonField = typeof(BuildingRainpunkPanel).GetField("unlockButton", BindingFlags.NonPublic | BindingFlags.Instance);

    private static bool Enabled() => MetaController.Instance.MetaServices.MetaPerksService.IsRainpunkEnabled();

    private static Workshop Find(IGameServices game, HttpRequest request)
    {
        List<Workshop> all = game.BuildingsService.Workshops.Values.Where(w => w != null && w.HasRainpunk()).ToList();
        if (request.Has("id"))
        {
            int id = request.Int("id", 0);
            Building b = game.BuildingsService.Buildings.Values.Concat(game.BuildingsService.Constructions.Values).FirstOrDefault(x => x != null && x.Id == id)
                         ?? throw new ApiException(404, $"no building with id {id} (buildings_list)");
            return b is Workshop w && w.HasRainpunk() ? w : throw new ApiException(409, $"{b.ModelName} (id {id}) is not a workshop with engines");
        }

        return all.Count == 1 ? all[0] : throw new ApiException(400, all.Count == 0
            ? "no workshop with engines stands here"
            : "give {id}: " + string.Join(", ", all.Select(w => $"{w.ModelName} ({w.Id})")));
    }

    private static object Perk(Workshop w, int engine, RainpunkEngineLevel level, int current)
    {
        Eremite.Model.BuildingPerkModel perk = w.GetPerkFor(engine, level);
        return new
        {
            level = level.level,
            perk = perk?.Name,
            displayName = Words.Of(() => perk.DisplayName),
            description = Words.Clean(Words.Of(() => perk.GetDescription(w))),
            active = level.level <= current,
        };
    }

    private static object Describe(IGameServices game, Workshop w)
    {
        Eremite.Model.Good price = w.GetRainpunkUnlockPrice();
        Eremite.Model.WaterModel water = w.GetWaterType();
        BuildingBlight blight = w.HasBlight() ? w.GetBuildingBlight() : null;
        bool spawning = game.RainpunkService.IsWaterSpawningBlight(w);
        return new
        {
            id = w.Id,
            building = w.ModelName,
            displayName = Words.Of(() => w.BuildingModel.displayName.Text),
            finished = w.IsFinished(),
            tabShown = Enabled(),
            installed = w.state.rainpunkUnlocked,
            installPrice = Words.Good(price.name, price.amount),
            canInstall = !w.state.rainpunkUnlocked && w.IsFinished() && game.StorageService.Main.IsAvailable(price),
            water = new
            {
                good = water.good.Name,
                displayName = Words.GoodName(water.good.Name),
                inStorage = game.RainpunkService.CountWaterLeft(water),
                tanksCapacity = game.RainpunkService.CountTanksCapacity(water),
                inWorkshop = Json.R(w.state.waterLeft),
                lowWater = w.HasLowWater(),
            },
            blight = new
            {
                spawnsCysts = spawning,
                waterPerCyst = spawning ? game.RainpunkService.GetWaterPerCysts(w) : (int?)null,
                waterUsed = w.state.waterUsed,
                cysts = blight?.GetActiveCysts(),
                tooltip = Words.Clean(spawning
                    ? Words.Key("GameUI_RainpunkPanel_BlightBar_Tooltip_Desc", game.RainpunkService.GetWaterPerCysts(w), w.state.waterUsed, game.RainpunkService.GetWaterPerCysts(w))
                    : Words.Key("GameUI_RainpunkPanel_BlightBar_Tooltip_LowDiff_Desc")),
            },
            engines = w.model.rainpunk.engines.Select((m, i) =>
            {
                RainpunkEngineState s = w.state.engines[i];
                return new
                {
                    engine = i,
                    type = m.type.ToString(),
                    level = s.level,
                    requestedLevel = s.requestedLevel,
                    maxLevel = m.maxLevel,
                    working = w.GetEngineCurrentLevel(i),
                    label = Words.Clean(Words.Key(m.counterText.key, s.level, m.maxLevel)),
                    usage = Words.Clean(Words.Key(m.usageText.key, Math.Round(m.waterPerSec * 60f, 1))),
                    perks = m.levels.Select(l => Perk(w, i, l, s.level)).ToList(),
                };
            }).ToList(),
        };
    }

    /// <summary>GET /rainpunk: every workshop with engines, or one ({id}), as its panel's Rainpunk tab shows it.</summary>
    public static object Status(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        List<Workshop> list = request.Has("id")
            ? [Find(game, request)]
            : game.BuildingsService.Workshops.Values.Where(w => w != null && w.HasRainpunk()).ToList();
        return new
        {
            rainpunkOn = Enabled(),
            note = Enabled()
                ? "a workshop's Rainpunk tab: install its engines (rainpunk_install, the tab's button, its price from the main storage), then each engine's " +
                  "gauge asks for a level and draws the workshop's water; a level's perk acts while the engine runs at it"
                : "the profile has no rainpunk (meta_status features.rainpunkEnabled): the workshop panels show no Rainpunk tab",
            workshops = list.Select(w => Describe(game, w)).ToList(),
        };
    }

    private static bool PanelShowing(Workshop w) =>
        WorkshopPanel.Instance != null && WorkshopPanel.Instance.IsActive() && BuildingPanel.currentBuilding == w;

    /// <summary>
    /// POST /rainpunk/install: workshop {id}'s engines installed with its Rainpunk tab's button, as a click does: the panel opened (or the one
    /// tutorial 4 opened), the tab asked for, the button pressed once it is wired and lit (the price in the main storage).
    /// </summary>
    public static IEnumerator Install(HttpRequest request, Action<HttpResponse> respond)
    {
        Workshop w;
        IGameServices game;
        try
        {
            game = State.RequireGame();
            Profiles.RequireTestProfile(request, "installing engines");
            w = Find(game, request);
            // Tutorial 4 holds the input while it waits for exactly this button, on the panel it opened itself
            if (!(MetaController.Instance.MetaServices.TutorialService.Phase.Value == TutorialPhase.InstallingEngines && PanelShowing(w)))
            {
                ConstructionTools.RequireInput();
            }

            if (!Enabled())
            {
                throw new ApiException(409, "the profile has no rainpunk: the workshop's panel shows no Rainpunk tab (meta_status features.rainpunkEnabled)");
            }

            if (!w.IsFinished())
            {
                throw new ApiException(409, $"{w.ModelName} (id {w.Id}) is still a construction site");
            }

            if (w.state.rainpunkUnlocked)
            {
                throw new ApiException(409, $"{w.ModelName} (id {w.Id}) has its engines installed already");
            }
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        if (!PanelShowing(w))
        {
            game.GameInputService.Focus(w, pick: true);
            float until = UnityEngine.Time.realtimeSinceStartup + 3f;
            while (!PanelShowing(w) && UnityEngine.Time.realtimeSinceStartup < until)
            {
                yield return null;
            }
        }

        if (!PanelShowing(w))
        {
            respond(HttpResponse.Error(409, $"{w.ModelName}'s panel did not open (ui_status)"));
            yield break;
        }

        game.GameBlackboardService.OnRainpunkTabRequested.OnNext(Unit.Default);
        BuildingRainpunkPanel tab = RainpunkPanelField?.GetValue(WorkshopPanel.Instance) as BuildingRainpunkPanel;
        Button button = tab != null ? UnlockButtonField?.GetValue(tab) as Button : null;
        float wired = UnityEngine.Time.realtimeSinceStartup + 3f;
        while ((button == null || !button.gameObject.activeInHierarchy) && UnityEngine.Time.realtimeSinceStartup < wired)
        {
            yield return null;
        }

        // The tab's buttons get their listeners in Start, a frame or more after it first shows
        for (int i = 0; i < 4; i++)
        {
            yield return null;
        }

        if (button == null || !button.gameObject.activeInHierarchy)
        {
            respond(HttpResponse.Error(409, $"{w.ModelName}'s Rainpunk tab or its install button was not found (ui_status)"));
            yield break;
        }

        if (!button.interactable)
        {
            Eremite.Model.Good price = w.GetRainpunkUnlockPrice();
            respond(HttpResponse.Error(409, $"the install button is off: it costs {price.amount} {Words.GoodName(price.name)} and the main storage has " +
                                            $"{game.StorageService.Main.GetAmount(price.name)}"));
            yield break;
        }

        button.onClick.Invoke();
        yield return null;
        yield return null;
        respond(w.state.rainpunkUnlocked
            ? HttpResponse.Json(new { installed = true, workshop = Describe(game, w) })
            : HttpResponse.Error(409, "the install button was pressed but the engines are not installed (rainpunk_status)"));
    }
}
