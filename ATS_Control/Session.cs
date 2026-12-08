using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Eremite.Controller;
using Eremite.Services;
using Eremite.View;
using Eremite.View.HUD.Result;
using Eremite.View.Popups;
using TMPro;
using UniRx;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// B-04 and B-05: leaving a settlement (the game menu's Save &amp; Quit, its Abandon) and its result screen, read and answered
/// (back to the world map, or keep playing a won settlement). Every step presses the game's own buttons and answers its
/// own questions.
/// </summary>
internal static class Session
{
    private static T InScene<T>() where T : Component =>
        Resources.FindObjectsOfTypeAll<T>().FirstOrDefault(c => c != null && c.gameObject.scene.IsValid());

    private static IEnumerator WaitFor(Func<bool> done, float seconds)
    {
        float start = Time.realtimeSinceStartup;
        while (!done() && Time.realtimeSinceStartup - start < seconds)
        {
            yield return null;
        }
    }

    /// <summary>Confirms the question the game just asked (the DecisionPopup on screen), as its Confirm button does; false if none came.</summary>
    internal static IEnumerator Confirm(Action<bool> confirmed)
    {
        DecisionPopup question = null;
        yield return WaitFor(() => (question = Ui.Shown<DecisionPopup>().FirstOrDefault()) != null, 5f);
        if (question == null)
        {
            confirmed(false);
            yield break;
        }

        question.confirmButton.onClick.Invoke();
        confirmed(true);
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

    /// <summary>
    /// Opens the game menu as its HUD button does and waits until it is shown and its buttons are wired: they add their
    /// click listeners in Start, a frame after the menu first shows (pressed at once, Save &amp; Quit did nothing).
    /// </summary>
    private static IEnumerator OpenGameMenu(Action<GameMenuPopup> opened)
    {
        GameMenuPopup menu = InScene<GameMenuPopup>();
        if (menu == null)
        {
            opened(null);
            yield break;
        }

        if (!Ui.Shown<GameMenuPopup>().Contains(menu))
        {
            State.Game.GameBlackboardService.OnGameMenuRequested.OnNext(Unit.Default);
        }

        yield return WaitFor(() => Ui.Shown<GameMenuPopup>().Contains(menu), 3f);
        for (int i = 0; i < 3; i++)
        {
            yield return null;
        }

        opened(menu);
    }

    /// <summary>The scene load a button started is under way (Loading), or it did not start.</summary>
    private static IEnumerator WaitForLoadStart(float seconds)
    {
        yield return WaitFor(() => State.SceneLoadsInFlight > 0 || State.Phase() == "Loading", seconds);
    }

    // ---- B-04 ----

    /// <summary>
    /// POST /settlement/save_quit: the game menu's Save &amp; Quit: the settlement saved, then the main menu. Answers once the
    /// menu's load has started (the HTTP answer must come within 30 s); the bridge waits for the menu.
    /// </summary>
    public static IEnumerator SaveQuit(HttpRequest request, Action<HttpResponse> respond)
    {
        bool tutorial;
        object before;
        try
        {
            IGameServices game = State.RequireGame();
            tutorial = MetaController.Instance.MetaServices.TutorialService.IsActive();
            if (tutorial && !request.Bool("force", false))
            {
                throw new ApiException(409, "in the tutorial the game's Save & Quit saves nothing and abandons the tutorial settlement (QuitGameButton): {force: true} to do it anyway");
            }

            before = Brief(game);
        }
        catch (Exception e)
        {
            Fail(respond, e);
            yield break;
        }

        GameMenuPopup menu = null;
        yield return OpenGameMenu(m => menu = m);
        QuitGameButton quit = menu != null ? menu.GetComponentsInChildren<QuitGameButton>(true).FirstOrDefault() : null;
        if (quit == null)
        {
            respond(HttpResponse.Error(409, "the game menu or its Save & Quit button (QuitGameButton) was not found"));
            yield break;
        }

        quit.button.onClick.Invoke();
        yield return WaitForLoadStart(25f);
        string phase = State.Phase();
        respond(phase == "Loading" || phase == "Menu"
            ? HttpResponse.Json(new { quitting = true, saved = !tutorial, settlement = before, phase })
            : HttpResponse.Error(409, $"Save & Quit was pressed but no load started within 25 s (phase: {phase}); see ui_status"));
    }

    private static object Brief(IGameServices game) => new
    {
        year = game.CalendarService.Year,
        season = game.CalendarService.Season.ToString(),
        gameTime = Json.R(game.GameTimeService.Time),
        reputation = Json.R(game.ReputationService.Reputation.Value),
        villagers = game.VillagersService.VillagerCount,
        goods = game.StorageService.Main.Goods.goods.Where(g => g.Value > 0).Sum(g => g.Value),
    };

    /// <summary>
    /// POST /settlement/abandon: the game menu's Abandon and its question confirmed; the settlement is lost and the result
    /// screen opens. On a won settlement played on (finished) the same button is Move On: back to the world map.
    /// </summary>
    public static IEnumerator Abandon(HttpRequest request, Action<HttpResponse> respond)
    {
        bool movingOn;
        try
        {
            IGameServices game = State.RequireGame();
            if (MetaController.Instance.MetaServices.TutorialService.IsAnyTutorial(game.BiomeService.CurrentBiome))
            {
                throw new ApiException(409, "a tutorial settlement: the game menu's button there skips the tutorial, not this");
            }

            movingOn = game.StateService.GameObjectives.finished; // GameMenuPopup.IsFinished: the result screen answered
            if (!movingOn && game.ReputationService.IsGameFinished())
            {
                throw new ApiException(409, "the settlement has ended and its result screen waits: use result_continue");
            }

            if (!movingOn)
            {
                Profiles.RequireTestProfile(request, "abandoning a settlement");
            }
        }
        catch (Exception e)
        {
            Fail(respond, e);
            yield break;
        }

        GameMenuPopup menu = null;
        yield return OpenGameMenu(m => menu = m);
        if (menu == null)
        {
            respond(HttpResponse.Error(409, "the settlement has no game menu"));
            yield break;
        }

        menu.abandonButton.onClick.Invoke();
        bool asked = false;
        yield return Confirm(c => asked = c);
        if (!asked)
        {
            respond(HttpResponse.Error(504, "the game did not ask to confirm the abandon"));
            yield break;
        }

        if (movingOn)
        {
            // Move On loads the world map; answered once that has started, the bridge waits for the map
            yield return WaitForLoadStart(12f);
            respond(HttpResponse.Json(new { movingOn = true, phase = State.Phase() }));
            yield break;
        }

        yield return WaitFor(() => ResultShown() != null, 10f);
        yield return Result(respond);
    }

    // ---- B-05 ----

    private static GameResultPopup ResultShown() => Ui.Shown<GameResultPopup>().FirstOrDefault();

    private static string Text(TMP_Text text) => text != null ? System.Text.RegularExpressions.Regex.Replace(text.text ?? "", "<[^>]*>", "").Trim() : null;

    private static object Button(Button b) => b == null ? null : new { label = UiButtons.Label(b), shown = b.gameObject.activeInHierarchy, interactable = b.IsInteractable() };

    /// <summary>GET /result: the result screen: won or lost, the game's words for it, experience, the currencies gained, the score.</summary>
    public static IEnumerator Result(Action<HttpResponse> respond)
    {
        object answer;
        try
        {
            IGameServices game = State.RequireGame();
            GameResultPopup popup = ResultShown();
            var objectives = game.StateService.GameObjectives;
            GameProgressionPanel progression = popup != null ? popup.progressionPanel : null;
            List<ScoreData> score = null;
            try
            {
                score = new ScoreCalculator().GetScore();
            }
            catch (Exception)
            {
                // the score panel's calculator needs a finished game's state; leave it out
            }

            answer = new
            {
                shown = popup != null,
                won = objectives.hasWon,
                lost = objectives.hasLost,
                finished = objectives.finished,
                header = popup != null ? Text(popup.headerText) : null,
                description = popup != null ? Text(popup.descText) : null,
                experience = progression != null
                    ? new { gained = Text(progression.gainedExpText), level = Text(progression.levelText), bar = Text(progression.expText) }
                    : null,
                currencies = progression?.gainedCurrency,
                score = score?.Select(s => new { s.label, s.amount, s.points }).ToList(),
                scoreTotal = score?.Sum(s => s.points),
                buttons = popup != null ? new { worldMap = Button(popup.menuButton), keepPlaying = Button(popup.continueButton) } : null,
                popup = popup != null ? Ui.Describe(popup) : null,
            };
        }
        catch (Exception e)
        {
            Fail(respond, e);
            yield break;
        }

        respond(HttpResponse.Json(answer));
    }

    /// <summary>POST /result/continue: {to: world} presses the result screen's way back to the world map; {to: keep_playing} its Continue, the question confirmed.</summary>
    public static IEnumerator Continue(HttpRequest request, Action<HttpResponse> respond)
    {
        string to = request.Str("to", "world");
        GameResultPopup popup;
        try
        {
            State.RequireGame();
            popup = ResultShown() ?? throw new ApiException(409, "no result screen is open");
            Button button = to switch
            {
                "world" => popup.menuButton,
                "keep_playing" => popup.continueButton,
                _ => throw new ApiException(400, "{to}: world or keep_playing"),
            };
            if (!button.gameObject.activeInHierarchy)
            {
                throw new ApiException(409, "the result screen offers no Continue here (only a won settlement, not in the tutorial or Ironman)");
            }
        }
        catch (Exception e)
        {
            Fail(respond, e);
            yield break;
        }

        // The progression panel animates in first; its buttons are pressed once they can be (within the HTTP answer's 30 s)
        Button press = to == "world" ? popup.menuButton : popup.continueButton;
        yield return WaitFor(() => press.IsInteractable(), 15f);
        press.onClick.Invoke();

        if (to == "keep_playing")
        {
            bool asked = false;
            yield return Confirm(c => asked = c);
            yield return WaitFor(() => ResultShown() == null, 10f);
            respond(HttpResponse.Json(new { keptPlaying = asked && ResultShown() == null, ui = Ui.Status() }));
            yield break;
        }

        // The save, then the world map's load (or the seal's credits). Answered once it has started; the bridge waits for the map
        yield return WaitForLoadStart(12f);
        string phase = State.Phase();
        respond(phase == "Loading" || phase == "WorldMap"
            ? HttpResponse.Json(new { to = "world", phase })
            : HttpResponse.Error(409, $"the button was pressed but no load started (phase: {phase}); see ui_status"));
    }
}
