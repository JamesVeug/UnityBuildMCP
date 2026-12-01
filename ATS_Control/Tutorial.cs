using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite;
using Eremite.Controller;
using Eremite.Model.Configs;
using Eremite.Services;
using Eremite.Tutorial.Controllers;
using Eremite.Tutorial.Model;
using Eremite.Tutorial.Views;
using Eremite.View.Cameras;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// T-01: the tutorial as its scripts run it (GameTutorialController in the tutorial settlements, WorldTutorialController
/// on the world map). The harness never moves the phase: it reads what the script waits for and passes each gate as a
/// player does (a tooltip's button, the camera moved through its controller, a blueprint picked, the clock resumed).
/// </summary>
internal static class Tutorial
{
    private static readonly Regex Tags = new("<[^>]*>", RegexOptions.Compiled);

    private static ITutorialService Service =>
        State.MetaReady ? MetaController.Instance.MetaServices.TutorialService : throw new ApiException(409, $"the profile's services are not up (phase: {State.Phase()})");

    private static IServices App => (MainController.Instance as MainController)?.AppServices;

    private static TutorialsConfig Config => (MainController.Instance as MainController)?.Settings.tutorialsConfig;

    /// <summary>What the script waits for at each phase (GameTutorialController / WorldTutorialController), in words.</summary>
    private static string Gate(TutorialPhase phase) => phase switch
    {
        TutorialPhase.None => "the first tutorial settlement to load (Continue on a new profile)",
        TutorialPhase.CameraControl => "the camera to move (camera_look: the camera controller's velocity at least 0.1)",
        TutorialPhase.ReputationPick => "the first blueprint picked (the reputation rewards' pick: nothing left to collect)",
        TutorialPhase.TimeControl => "the clock resumed (time_set {pause: false}; the script has released it)",
        TutorialPhase.Wood => "the tooltip continued (it also hides itself after a few seconds)",
        TutorialPhase.Tut1End => "nothing: tutorial 1 is played on to its result like any settlement",
        TutorialPhase.Tut2Input or TutorialPhase.Tut3Input or TutorialPhase.Tut4Input => "any input, or the tooltip continued",
        TutorialPhase.Farm => "the tooltip continued, after the script's own camera move to the farming spot",
        TutorialPhase.Tut2End => "nothing: tutorial 2 is played on to its result; then the world map's tutorial starts",
        TutorialPhase.WorldIntro => "the world map's level-up and rewards popups closed (popup_close), then the tooltip continued",
        TutorialPhase.CapitalUpgrade => "a Smoldering City upgrade bought and the citadel left (capital_buy)",
        TutorialPhase.CyclePreFinish => "the cycle end the script forced, played through to a new map (world_cycle_end)",
        TutorialPhase.EmbarkIntro => "a field picked on the world map (embark_open)",
        TutorialPhase.WorldCTA => "the tooltip continued; then the main tutorial is finished and Embark can be pressed",
        TutorialPhase.WorldEnd => "nothing: the main tutorial is finished",
        TutorialPhase.InstallingEngines => "engines installed in the workshop the script opened (its rainpunk tab)",
        TutorialPhase.Tut3End => "nothing: tutorial 3 is played on to its result",
        TutorialPhase.Tut4End => "nothing: tutorial 4 is played on to its result",
        _ => "the tooltip continued (tutorial_continue)",
    };

    private static string Clean(string text) => Tags.Replace(text ?? "", "").Trim();

    private static TutorialTooltip Tooltip() => App?.TooltipsService.Get<TutorialTooltip>();

    private static object TooltipState(TutorialTooltip tooltip)
    {
        if (tooltip == null)
        {
            return null;
        }

        string[] pages = null;
        try
        {
            pages = tooltip.trigger != null ? tooltip.GetTexts().Select(Clean).ToArray() : null;
        }
        catch (Exception)
        {
            // a dynamic text source that cannot answer now
        }

        return new
        {
            shown = tooltip.isShown,
            text = tooltip.textTyper != null && tooltip.textTyper.textMesh != null ? Clean(tooltip.textTyper.textMesh.text) : null,
            pages,
            buttonShown = tooltip.button != null && tooltip.button.gameObject.activeInHierarchy,
            morePages = tooltip.hasMoreText,
            showsOn = tooltip.trigger?.showOn.ToString(),
        };
    }

    private static object Game(TutorialGameConfig config, ITutorialService service) => config == null ? null : new
    {
        name = config.Name,
        displayName = config.displayName?.Text,
        biome = config.biome != null ? config.biome.Name : null,
        locked = config.requiredMetaReward != null && !MetaController.Instance.MetaServices.MetaConditionsService.IsUnlocked(config.requiredMetaReward),
        lockedReason = config.requiredMetaReward != null && !MetaController.Instance.MetaServices.MetaConditionsService.IsUnlocked(config.requiredMetaReward)
            ? Clean(config.lockedTooltip?.Text)
            : null,
        requiredMetaReward = config.requiredMetaReward != null ? config.requiredMetaReward.Name : null,
        finished = service.WasEverFinished(config),
    };

    private static List<string> Owners(IEnumerable<object> owners) => owners.Select(o => o is Component c && c != null ? c.GetType().Name : o?.GetType().Name).ToList();

    /// <summary>The tutorial script holding the input (the build menu and the world cannot be clicked meanwhile), or null.</summary>
    internal static string InputHeldBy()
    {
        InputService input = App?.InputService as InputService;
        object holder = input?.inputLock.locks.FirstOrDefault(o => o is GameTutorialController || o is WorldTutorialController);
        return holder?.GetType().Name;
    }

    /// <summary>What the tutorial's scripts hold now: the clock, the camera, the input, the Back key, the loading screen.</summary>
    private static object Holds()
    {
        static bool Script(object o) => o is GameTutorialController || o is WorldTutorialController;
        IGameServices game = State.Game;
        CameraController camera = game != null && GameController.Instance != null ? GameController.Instance.CameraController : null;
        TimeScaleService time = game?.TimeScaleService as TimeScaleService;
        InputService input = App?.InputService as InputService;
        BackableService back = App?.BackableService as BackableService;
        return new
        {
            clock = time != null && time.locks.Keys.Any(Script),
            camera = camera != null && camera.MovementLock is Lockable m && m.locks.Any(Script),
            input = input != null && input.inputLock.locks.Any(Script),
            back = back != null && back.list.Any(Script),
            clockLockedBy = time != null ? Owners(time.locks.Keys) : null,
            inputLockedBy = input != null ? Owners(input.inputLock.locks) : null,
        };
    }

    /// <summary>GET /tutorial</summary>
    public static object Status(HttpRequest request = null)
    {
        ITutorialService service = Service;
        TutorialsConfig config = Config;
        TutorialPhase phase = service.Phase.Value;
        IGameServices game = State.Game;
        string settlement = null;
        if (game != null)
        {
            var biome = game.BiomeService.CurrentBiome;
            settlement = service.IsFirstTutorial(biome) ? "tutorial 1" : service.IsSecondTutorial(biome) ? "tutorial 2" :
                service.IsThirdTutorial(biome) ? "tutorial 3" : service.IsFourthTutorial(biome) ? "tutorial 4" : null;
        }

        int hidden = game != null ? Resources.FindObjectsOfTypeAll<HideForTutorial>().Count(h => h != null && h.gameObject.scene.IsValid() && !h.gameObject.activeSelf) : 0;
        TutorialTooltip tooltip = Tooltip();
        return new
        {
            active = service.IsActive(),
            mainFinished = service.IsMainFinished(),
            phase = phase.ToString(),
            persistentPhase = service.PersistentPhase.Value.ToString(),
            waitsFor = service.IsActive() || phase == TutorialPhase.None ? Gate(phase) : null,
            settlement,
            tooltip = tooltip != null && tooltip.isShown ? TooltipState(tooltip) : null,
            holds = Holds(),
            hudPartsHidden = hidden,
            games = config == null ? null : new[] { config.tut1Config, config.tut2Config, config.tut3Config, config.tut4Config }.Select(c => Game(c, service)).ToList(),
        };
    }

    /// <summary>POST /tutorial/continue: the tooltip's button, as the ContinueTutorial key does; waits for it while the text types.</summary>
    public static IEnumerator Continue(HttpRequest request, Action<HttpResponse> respond)
    {
        float timeout = Mathf.Clamp(request.Float("timeout", 10f), 0f, 25f);
        float start = Time.realtimeSinceStartup;
        TutorialTooltip tooltip = null;
        bool Ready() => (tooltip = Tooltip()) != null && tooltip.isShown && tooltip.button != null && tooltip.button.gameObject.activeInHierarchy;
        while (!Ready() && Time.realtimeSinceStartup - start < timeout)
        {
            yield return null;
        }

        if (!Ready())
        {
            string why;
            try
            {
                why = tooltip == null || !tooltip.isShown
                    ? $"no tutorial tooltip is shown; the script waits for: {Gate(Service.Phase.Value)}"
                    : "the tooltip's button did not show (its text still typing, or this tooltip has none)";
            }
            catch (Exception e)
            {
                why = e.Message;
            }

            respond(HttpResponse.Error(409, why));
            yield break;
        }

        string before = Service.Phase.Value.ToString();
        bool morePages = tooltip.hasMoreText;
        tooltip.button.onClick.Invoke();
        // The script moves on in its own frame
        for (int i = 0; i < 3; i++)
        {
            yield return null;
        }

        object answer;
        try
        {
            answer = new { continued = true, page = morePages ? "next page" : "last page", phaseBefore = before, tutorial = Status() };
        }
        catch (Exception e)
        {
            respond(HttpResponse.Error(500, e.Message));
            yield break;
        }

        respond(HttpResponse.Json(answer));
    }

    /// <summary>POST /tutorial/reset: the game's own reset of the tutorial (TutorialService.ResetTutorial), for another run.</summary>
    /// <summary>
    /// POST /tutorial/start {tutorial}: T-05: a tutorial settlement started from the world map's tutorials button (WorldTutorialsHUD): its
    /// panel shown, the tutorial's slot pressed (refused with the slot's tooltip while its required upgrade is locked), the game's question
    /// confirmed. Answers once the settlement's load has started; the bridge waits for it.
    /// </summary>
    public static IEnumerator Start(HttpRequest request, Action<HttpResponse> respond)
    {
        Eremite.WorldMap.UI.WorldTutorialsHUD hud;
        TutorialGameConfig config;
        try
        {
            Profiles.RequireTestProfile(request, "starting a tutorial settlement");
            if (State.Phase() != "WorldMap")
            {
                throw new ApiException(409, $"start a tutorial from the world map (phase: {State.Phase()})");
            }

            string wanted = request.Str("tutorial") ?? throw new ApiException(400, "give {tutorial}: 1 to 4, its name (Tutorial 3) or its title (Hostility & Trade)");
            TutorialGameConfig[] configs = { Config.tut1Config, Config.tut2Config, Config.tut3Config, Config.tut4Config };
            config = int.TryParse(wanted, out int n) && n >= 1 && n <= 4 ? configs[n - 1]
                : configs.FirstOrDefault(c => c != null && (string.Equals(c.name, wanted, StringComparison.OrdinalIgnoreCase) ||
                                                            string.Equals(Clean(c.displayName?.Text), wanted, StringComparison.OrdinalIgnoreCase)))
                  ?? throw new ApiException(404, $"no tutorial '{wanted}': 1 to 4, " + string.Join(", ", configs.Select(c => $"{c.name} ({Clean(c.displayName?.Text)})")));
            hud = Object.FindObjectOfType<Eremite.WorldMap.UI.WorldTutorialsHUD>();
            if (hud == null)
            {
                throw new ApiException(409, "the world map's tutorials button is not there (ironman mode hides it)");
            }
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        // The tutorials button shows its panel of four slots
        if (!hud.IsShown)
        {
            hud.button.onClick.Invoke();
        }

        Eremite.WorldMap.UI.WorldTutorialsHUDSlot slot = null;
        for (int i = 0; i < 30 && slot == null; i++)
        {
            yield return null;
            slot = hud.slots.FirstOrDefault(s => s != null && s.config == config && s.gameObject.activeInHierarchy && i >= 5);
        }

        if (slot == null)
        {
            respond(HttpResponse.Error(409, "the tutorials panel did not show that tutorial's slot (ui_status)"));
            yield break;
        }

        if (!slot.button.interactable)
        {
            respond(HttpResponse.Error(409, "the tutorial is locked: " + Clean(config.lockedTooltip?.Text)));
            yield break;
        }

        slot.button.onClick.Invoke();
        bool confirmed = false;
        yield return Session.Confirm(c => confirmed = c);
        if (!confirmed)
        {
            respond(HttpResponse.Error(409, "the game did not ask to start the tutorial (ui_status)"));
            yield break;
        }

        respond(HttpResponse.Json(new { started = true, tutorial = config.name, title = Clean(config.displayName?.Text), note = "the tutorial settlement is loading" }));
    }

    public static object Reset(HttpRequest request)
    {
        Profiles.RequireTestProfile(request, "resetting the tutorial");
        string phase = State.Phase();
        if (phase != "Menu" && phase != "WorldMap")
        {
            throw new ApiException(409, $"reset the tutorial from the main menu or the world map (phase: {phase})");
        }

        Service.ResetTutorial();
        return Status();
    }

    private static readonly System.Reflection.FieldInfo TriggersField =
        typeof(TutorialText).GetField("triggers", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

    /// <summary>
    /// GET /tutorial/texts: every tutorial tooltip the loaded scene holds (its TutorialText objects, active or not: the settlement's HUD carries
    /// all four tutorial games', the world map its own), in phase order, each with its pages in the game's words. For the playbook (B-37).
    /// </summary>
    public static object Texts(HttpRequest request)
    {
        var rows = Resources.FindObjectsOfTypeAll<TutorialText>()
            .Where(t => t != null && t.gameObject.scene.IsValid())
            .SelectMany(t => (TriggersField?.GetValue(t) as TutorialTextTrigger[]) ?? [])
            .Where(trigger => trigger != null)
            .GroupBy(trigger => trigger.showOn)
            .OrderBy(g => (int)g.Key)
            .Select(g => new
            {
                phase = g.Key.ToString(),
                pages = g.SelectMany(trigger =>
                {
                    try
                    {
                        return trigger.dynamicTextSource != null
                            ? new[] { Clean(trigger.dynamicTextSource.GetDynamicText()) }
                            : (trigger.textsKeys ?? []).Select(k => Clean(Words.Key(k))).ToArray();
                    }
                    catch (Exception)
                    {
                        return new[] { "(a dynamic text that cannot answer now)" };
                    }
                }).Distinct().ToList(),
            })
            .ToList();
        return new { scene = State.Phase(), count = rows.Count, texts = rows };
    }
}
