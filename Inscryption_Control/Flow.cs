using System;
using System.Collections;
using System.Collections.Generic;
using DiskCardGame;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>Where the game is and what it waits for: the player's next decision, or nothing yet (an animation, dialogue, a load).</summary>
internal static class Flow
{
    public sealed class Moment
    {
        /// <summary>Starting, Loading, Menu, Map, Battle, Event, Credits.</summary>
        public string Phase;

        /// <summary>The decision the game waits for, or null: <see cref="Busy"/> says why.</summary>
        public string Awaiting;

        public string Busy;

        /// <summary>Changes when what can be decided changes: a decision counts once this has stood still for a moment.</summary>
        public string Signature;

        public static Moment Wait(string phase, string busy) => new() { Phase = phase, Busy = busy };

        public static Moment Decide(string phase, string awaiting, string signature = "") =>
            new() { Phase = phase, Awaiting = awaiting, Signature = $"{phase}:{awaiting}:{signature}" };
    }

    /// <summary>Real seconds a decision must stand unchanged before it is reported (animations open and close gaps between steps).</summary>
    private const float SettleSeconds = 0.4f;

    private static float s_IntroSince = -1f;

    public static RunState Run => SaveManager.SaveFile.ascensionActive ? AscensionSaveData.Data.currentRun : null;

    public static bool InMenu => Singleton<AscensionMenuScreens>.Instance != null;

    public static bool AtTable => Singleton<GameFlowManager>.Instance != null;

    /// <summary>At a table with a run: what map, battle and event tools need.</summary>
    public static void RequireRun()
    {
        if (!AtTable || Run == null)
        {
            throw new ApiException(409, InMenu ? "no run is being played: the game is in the Kaycee's Mod menu (run_start)" : "no run is being played");
        }
    }

    public static Moment Read()
    {
        string scene = SceneLoader.ActiveSceneName;
        if (InMenu)
        {
            return Menu.Moment();
        }

        if (!AtTable)
        {
            return Moment.Wait(scene.Contains("Credits") ? "Credits" : scene == SceneLoader.StartSceneName ? "Starting" : "Loading", $"scene {scene}");
        }

        GameFlowManager flow = Singleton<GameFlowManager>.Instance;
        string phase = flow.CurrentGameState switch
        {
            GameState.Map => "Map",
            GameState.CardBattle => "Battle",
            GameState.SpecialCardSequence => "Event",
            _ => flow.CurrentGameState.ToString(),
        };
        if (Run == null)
        {
            return Moment.Wait(phase, "no run");
        }

        if (PauseMenu.instance != null && PauseMenu.instance.Paused)
        {
            return Moment.Wait(phase, "the pause menu is open");
        }

        if (Dialogue.WaitingForClick)
        {
            return Moment.Wait(phase, "dialogue");
        }

        if (flow.Transitioning)
        {
            return Moment.Wait(phase, "going to the next part of the run");
        }

        if (phase == "Map" && !Run.runIntroCompleted)
        {
            return Moment.Wait(phase, "the run's opening: the deck is laid out");
        }

        return phase switch
        {
            "Map" => Map.Moment(),
            "Battle" => Battle.Moment(),
            "Event" => Events.Moment(),
            _ => Moment.Wait(phase, "not at the table"),
        };
    }

    /// <summary>
    /// Every frame: the panel's place, the credits, and a new run's opening. That is the deck laid out; looking down goes on to
    /// the map. Done once the deck has been there a
    /// moment and nothing is being said. The game unlocks the view for it; at a high speed the last card can be dealt after
    /// that, which locks it again for good, so a lock that stays is not waited for.
    /// </summary>
    public static void Update()
    {
        Commentary.Place(InMenu);
        SkipCredits();
        ViewManager views = Singleton<ViewManager>.Instance;
        TextDisplayer text = Singleton<TextDisplayer>.Instance;
        if (!AtTable || Run == null || Run.runIntroCompleted || views == null || views.CurrentView != View.MapDeckReview || text == null || text.PlayingEvent || text.Displaying)
        {
            s_IntroSince = -1f;
            return;
        }

        if (s_IntroSince < 0f)
        {
            s_IntroSince = Time.time;
        }
        else if (Time.time - s_IntroSince > (views.Controller.LockState == ViewLockState.Unlocked ? 2f : 6f))
        {
            s_IntroSince = -1f;
            views.SwitchToView(View.MapDefault);
        }
    }

    /// <summary>The credits after a won run end at once, the way the Escape key ends them.</summary>
    private static void SkipCredits()
    {
        if (SceneLoader.ActiveSceneName == "Ascension_Credits" && UnityEngine.Object.FindObjectOfType<CreditsDisplayer>() is { ending: false } credits)
        {
            credits.ending = true;
            credits.StartCoroutine(credits.FinishSequence());
        }
    }

    /// <summary>Answers once the game waits for a decision, or after {timeout} seconds with what it is busy with.</summary>
    public static IEnumerator WhenReady(HttpRequest request, Action<HttpResponse> respond)
    {
        float timeout = Mathf.Clamp(request.Float("timeout", 20f), 0f, 25f);
        if (timeout == 0f)
        {
            Waits(false); // the bridge looks once before each move
        }

        int since = request.Int("since", Dialogue.LastId);
        float start = Time.unscaledTime;
        float stableFrom = start;
        string last = null;
        while (true)
        {
            yield return null;
            Moment now;
            try
            {
                now = Read();
            }
            catch (Exception e)
            {
                // Between two scenes a manager can be half gone
                now = Moment.Wait("Loading", $"{e.GetType().Name} while reading the state");
            }

            string signature = now.Awaiting != null ? now.Signature : null;
            if (signature != last)
            {
                last = signature;
                stableFrom = Time.unscaledTime;
            }

            bool ready = signature != null && Time.unscaledTime - stableFrom >= SettleSeconds;
            if (!ready && Time.unscaledTime - start < timeout)
            {
                continue;
            }

            if (ready && timeout > 0f)
            {
                Waits(true);
            }

            HttpResponse response;
            try
            {
                Dictionary<string, object> state = State.Describe(now, request.Bool("rules", false));
                object[] said = Dialogue.Since(since);
                response = HttpResponse.Json(new
                {
                    ready,
                    waited = Json.R(Time.unscaledTime - start),
                    said = said.Length > 0 ? said : null,
                    lastLine = Dialogue.LastId,
                    reading = Commentary.Reading > 0f ? Json.R(Commentary.Reading) : (object)null, // a move waits this long
                    deckChange = ready || timeout == 0 ? State.DeckChange() : null, // timeout 0: before a move, to compare with
                    state,
                });
            }
            catch (Exception e)
            {
                ControlPlugin.Log.LogError(e);
                response = HttpResponse.Error(500, $"{e.GetType().Name}: {e.Message}");
            }

            respond(response);
            yield break;
        }
    }

    /// <summary>The game waits for a move from now on (true), or one is being made (false): for the video's cuts and for the panel.</summary>
    private static void Waits(bool waits)
    {
        Video.Waits(waits);
        Commentary.Thinking(waits);
    }

    /// <summary>Throws what the game is busy with, or that it waits for something else, unless it waits for one of these.</summary>
    public static Moment Require(params string[] awaiting)
    {
        Moment now = Read();
        if (now.Awaiting != null && Array.IndexOf(awaiting, now.Awaiting) >= 0)
        {
            return now;
        }

        throw new ApiException(409, now.Awaiting == null
            ? $"not now: the game is busy ({now.Phase}: {now.Busy}). Use game_wait"
            : $"not now: the game waits for '{now.Awaiting}' ({now.Phase}), {State.Hint(now)}");
    }
}
