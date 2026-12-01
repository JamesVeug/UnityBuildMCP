using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TotS;
using TotS.Cutscenes;
using TotS.Input;
using TotS.Quests;
using TotS.UI;
using UnityEngine;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// Cutscenes, as the game plays them:
/// <list type="bullet">
/// <item>quest cutscenes (<see cref="QuestCutscene"/>): a quest node's timeline played through the <c>"CutScene"</c> game
/// state (<see cref="QuestCutSceneGameState"/>, <c>QuestManager.IsQuestCutsceneActive</c>); skippable only when the node
/// has <c>m_AllowCutsceneToBeSkipped</c>;</item>
/// <item>the cutscene manager's scenes (<see cref="CutsceneManager"/>, state <c>"Cutscene"</c>): the intro and the
/// scenes quests trigger by name (<see cref="QuestTriggerCutscene"/>); always skippable;</item>
/// <item>quest timelines (<see cref="QuestTimeline"/>, and <see cref="QuestCutsceneTimelineListener"/>): a quest node's
/// timeline played in the world with no game state; the node completes when it stops. The player has no skip;</item>
/// <item>the credits (<c>"Credits"</c>), and the night's scenes of a day transition, which have no skip.</item>
/// </list>
/// The player skips by holding <c>UI/PickHold</c> (pad A) for <c>UI.ShortHoldTime</c> (1.5 s) while the skip prompt shows.
/// The prompt shows for <c>CutsceneSkipShowTooltipTime</c> (4 s) after any button press (<c>InputSystem.onAnyButtonPress</c>),
/// and the hold only counts while it shows (<c>UIInput.CutsceneUIWrapper.Update</c>).
/// </summary>
internal static class Cutscenes
{
    /// <summary>One thing playing now.</summary>
    internal sealed class Playing
    {
        public string Kind; // questCutscene, cutscene, credits, questTimeline, night
        public string Key;
        public string Name;
        public IQuest Quest;
        public bool Skippable;
        public bool HoldsPlayer;
        public bool Paused;
        public bool Loading;
        public PlayableDirector Director;
        public Component Source;
        public string Note;
    }

    internal static QuestCutSceneGameState QuestState() =>
        Singleton<TotsGameStates>.TryGetInstance(out TotsGameStates states) ? states.QuestCutSceneState : null;

    internal static CutsceneManager Manager() => Singleton<CutsceneManager>.TryGetInstance(out CutsceneManager m) ? m : null;

    private static bool PlayerCanMove() =>
        PlayerManager.TryGetActivePlayer(out Player player) && player != null && Safe(() => player.Movement.MovementAllowed());

    /// <summary>Everything playing now. Cheap enough for every frame (field reads; no object searches).</summary>
    internal static List<Playing> Now(bool nights = true)
    {
        List<Playing> list = new();
        TotsGameStates states = Singleton<TotsGameStates>.TryGetInstance(out TotsGameStates s) ? s : null;

        QuestCutSceneGameState quest = states?.QuestCutSceneState;
        QuestCutSceneGameState.CutSceneHandle handle = quest?.m_Current;
        if (handle != null)
        {
            PlayableDirector director = handle.m_Director;
            QuestCutscene node = CutsceneWatch.ActiveQuestCutscenes.FirstOrDefault(q => q != null && q.m_CutSceneHandle == (ICutSceneHandle)handle);
            list.Add(new Playing
            {
                Kind = "questCutscene",
                Key = "questCutscene:" + (director != null ? director.GetInstanceID() : 0),
                Name = director != null ? director.name : "?",
                Quest = Safe(() => node != null && node.m_Quest != null ? node.m_Quest.Quest : null),
                Skippable = quest.m_AllowCutsceneSkipping,
                HoldsPlayer = true,
                Paused = !quest.IsActive,
                Director = director,
                Source = node,
                Note = quest.m_AllowCutsceneSkipping ? null : "this cutscene does not let the player skip it (m_AllowCutsceneToBeSkipped is off)",
            });
        }

        CutsceneManager manager = Manager();
        if (manager != null && manager.m_ActiveCutscene != null)
        {
            CutsceneController controller = manager.m_ActiveCutscene;
            list.Add(new Playing
            {
                Kind = "cutscene",
                Key = "cutscene:" + controller.GetInstanceID(),
                Name = manager.m_ActiveCutsceneDefinition?.CutsceneName ?? controller.name,
                Skippable = true,
                HoldsPlayer = true,
                Loading = Safe(() => controller.IsLoading),
                Director = controller.m_Director,
                Source = controller,
            });
        }

        if (states?.CreditsGameState != null && states.CreditsGameState.Enabled)
        {
            list.Add(new Playing { Kind = "credits", Key = "credits", Name = "Credits", Skippable = true, HoldsPlayer = true, Paused = !states.CreditsGameState.IsActive });
        }

        bool? canMove = null;
        foreach (Component timeline in CutsceneWatch.WorldTimelines)
        {
            PlayableDirector director = WorldDirector(timeline);
            if (director == null || director.state != PlayState.Playing)
            {
                continue;
            }

            canMove ??= PlayerCanMove();
            QuestBehaviour behaviour = timeline is QuestTimeline t ? t.m_Quest : (timeline as QuestCutscene)?.m_Quest;
            list.Add(new Playing
            {
                Kind = "questTimeline",
                Key = "questTimeline:" + director.GetInstanceID(),
                Name = director.name,
                Quest = Safe(() => behaviour != null ? behaviour.Quest : null),
                Skippable = false,
                // It plays in the world with no game state of its own: it holds the player only if something else stops movement
                HoldsPlayer = canMove == false,
                Director = director,
                Source = timeline,
                Note = "a quest timeline plays in the world; its quest step completes when it stops. The player has no skip",
            });
        }

        if (nights)
        {
            (string sequence, string subState) = Clock.Transition();
            if (subState != null && subState.IndexOf("CutSc", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                list.Add(new Playing
                {
                    Kind = "night",
                    Key = "night:" + subState,
                    Name = $"{subState} ({sequence})",
                    Skippable = false,
                    HoldsPlayer = true,
                    Note = "a day transition's scene: the game has no skip for it (DayTransitionCutSceneSubGameState). sleep, or game_wait day_transition_done, follows the night",
                });
            }
        }

        return list;
    }

    internal static PlayableDirector WorldDirector(Component timeline) => timeline switch
    {
        QuestTimeline t => t != null && t.m_State == QuestTimeline.State.Playing ? t.m_Director : null,
        QuestCutscene c => c != null ? c.m_Director : null,
        _ => null,
    };

    /// <summary>A cutscene that holds the player now (not a night): what waits and the approach job wait for.</summary>
    internal static bool HoldsPlayer() => Now(nights: false).Any(p => p.HoldsPlayer);

    private static object QuestInfo(IQuest quest) => quest == null ? null : new
    {
        name = quest.Name,
        technicalName = Quests.TechnicalName(quest.ID),
        state = quest.State.ToString(),
    };

    internal static object Describe(Playing p)
    {
        CutsceneWatch.Record record = CutsceneWatch.Instance?.Open(p.Key);
        return new
        {
            kind = p.Kind,
            name = p.Name,
            quest = QuestInfo(p.Quest),
            skippable = p.Skippable,
            holdsPlayer = p.HoldsPlayer,
            paused = p.Paused,
            loading = p.Loading,
            time = p.Director != null ? Json.R((float)p.Director.time) : (float?)null,
            duration = p.Director != null ? Json.R((float)p.Director.duration) : (float?)null,
            playingFor = record != null ? Json.R(Time.realtimeSinceStartup - record.Started) : (float?)null,
            path = p.Director != null ? Json.Path(p.Director.transform) : p.Source != null ? Json.Path(p.Source.transform) : null,
            skip = p.Kind switch
            {
                "questCutscene" => p.Skippable ? "hold UI/PickHold (pad A) 1.5 s while the prompt shows; or QuestCutscene.Skip()" : "the player cannot skip it; QuestCutscene.Skip() (test aid: cutscene_skip {method: direct, force: true})",
                "cutscene" => "hold UI/PickHold (pad A) 1.5 s while the prompt shows; or CutsceneController.Cancel()",
                "credits" => "hold UI/PickHold; or CreditsUIScreen.Skip()",
                "questTimeline" => "none for the player; PlayableDirector.Stop() completes its step (test aid: cutscene_skip {method: direct, force: true})",
                _ => "none",
            },
            note = p.Note,
        };
    }

    /// <summary>For /state: the cutscene that matters most now (holding the player first), or null. Nights are left to <c>time.dayTransition</c>.</summary>
    public static object Summary()
    {
        List<Playing> now = Now(nights: false);
        if (now.Count == 0)
        {
            return null;
        }

        Playing top = now.OrderByDescending(p => p.HoldsPlayer).First();
        return new
        {
            kind = top.Kind,
            name = top.Name,
            quest = top.Quest != null ? Safe(() => top.Quest.Name) : null,
            skippable = top.Skippable,
            holdsPlayer = top.HoldsPlayer,
            count = now.Count,
        };
    }

    /// <summary>The skip prompt: shown now, and how long since the last button press (it shows for 4 s after one).</summary>
    private static object SkipPrompt()
    {
        QuestCutSceneGameState quest = QuestState();
        CutsceneManager manager = Manager();
        UIInput.CutsceneUIWrapper wrapper = InputManager.Instance != null ? InputManager.Instance.UI?.CutsceneUI : null;
        float showFor = Singleton<GameStateManager>.TryGetInstance(out GameStateManager m) ? m.CutsceneSkipShowTooltipTime : 4f;
        return new
        {
            questCutscenePromptShown = quest?.m_SkipCutsceneTooltipGroup?.Active,
            cutscenePromptShown = manager?.m_CutsceneGameState?.m_CutsceneControlsTooltipGroup?.Active,
            inputEnabled = wrapper?.IsEnabled,
            // The prompt's timer: 0 at the last button press (any device), shown while below showFor
            secondsSinceButton = wrapper != null && wrapper.IsEnabled ? Json.R(wrapper.m_Timer.SecondsElapsed) : (float?)null,
            showFor,
            hold = $"UI/PickHold (pad A) for {(InputManager.Instance != null ? InputManager.Instance.UI.ShortHoldTime : 1.5f):0.0#} s",
            skipping = quest?.m_SkippingCurrentCutscene,
        };
    }

    // ---- GET /cutscene ----

    public static object Describe(HttpRequest request)
    {
        List<Playing> now = Now();
        QuestManager quests = Singleton<QuestManager>.TryGetInstance(out QuestManager q) ? q : null;
        return new
        {
            playing = now.Count > 0,
            holdsPlayer = now.Any(p => p.HoldsPlayer && p.Kind != "night"),
            now = now.Select(Describe).ToList(),
            skipPrompt = SkipPrompt(),
            signals = new
            {
                cutsceneManagerPlaying = Manager()?.IsPlayingCutscene,
                questCutsceneActive = quests?.IsQuestCutsceneActive,
                states = Modals.StateChain().Select(s => s.DebugName).Where(n => n is "Cutscene" or "CutScene" or "Credits" or "DayTransition").ToList(),
                playerCanMove = PlayerCanMove(),
                screenFader = ScreenFader.Status.ToString(),
            },
            history = CutsceneWatch.Instance?.History(request.Int("limit", 10)),
            loaded = request.Bool("all", false) ? Catalogue(request.Str("name")) : null,
        };
    }

    /// <summary>The cutscenes the loaded scenes hold: quest cutscenes and timelines with their quest and state, quest-triggered scenes, and the cutscene manager's list.</summary>
    private static object Catalogue(string name)
    {
        bool Match(Component c, IQuest quest) =>
            name == null || Json.Path(c.transform).IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 ||
            (quest != null && ((quest.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                               (Quests.TechnicalName(quest.ID) ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0));

        IEnumerable<T> Loaded<T>() where T : Component =>
            Resources.FindObjectsOfTypeAll<T>().Where(c => c != null && c.gameObject.scene.IsValid() && c.gameObject.scene.isLoaded);

        IQuest QuestOf(QuestBehaviour b) => Safe(() => b != null ? b.Quest : null);

        CutsceneManager manager = Manager();
        return new
        {
            questCutscenes = Loaded<QuestCutscene>().Select(c => (c, quest: QuestOf(c.m_Quest))).Where(x => Match(x.c, x.quest)).Select(x => new
            {
                path = Json.Path(x.c.transform),
                type = x.c.GetType().Name,
                quest = QuestInfo(x.quest),
                skippable = x.c.m_AllowCutsceneToBeSkipped,
                teleportsPlayer = x.c.m_TeleportPlayerBeforeStartingCutscene,
                playing = x.c.m_CutSceneHandle != null,
            }).ToList(),
            questTimelines = Loaded<QuestTimeline>().Select(t => (t, quest: QuestOf(t.m_Quest))).Where(x => Match(x.t, x.quest)).Select(x => new
            {
                path = Json.Path(x.t.transform),
                quest = QuestInfo(x.quest),
                playing = x.t.m_State == QuestTimeline.State.Playing,
                duration = x.t.m_Director != null ? Json.R((float)x.t.m_Director.duration) : (float?)null,
            }).ToList(),
            questTriggeredCutscenes = Loaded<QuestTriggerCutscene>().Select(t => (t, quest: QuestOf(t.m_Quest))).Where(x => Match(x.t, x.quest)).Select(x => new
            {
                path = Json.Path(x.t.transform),
                cutscene = x.t.m_CutsceneName,
                quest = QuestInfo(x.quest),
            }).ToList(),
            cutsceneManager = manager?.m_CutsceneDefinitions?.Select(d => d.CutsceneName).ToList(),
        };
    }

    // ---- POST /cutscene/skip ----

    /// <summary>
    /// Skip what plays. {method: hold} is the player's way (hold UI/PickHold on the virtual pad while the prompt shows);
    /// {method: direct} calls the game's own cancel (QuestCutscene.Skip, CutsceneController.Cancel, CreditsUIScreen.Skip,
    /// or PlayableDirector.Stop for a quest timeline); {method: auto} (default) holds first, then goes direct.
    /// Cutscenes the player cannot skip need {force: true} (a test aid) and the direct way.
    /// </summary>
    public static IEnumerator Skip(HttpRequest request, Action<HttpResponse> respond)
    {
        string method = (request.Str("method") ?? "auto").ToLowerInvariant();
        bool force = request.Bool("force", false);
        float timeout = Mathf.Clamp(request.Float("timeout", 10f), 2f, 25f);
        string kind = request.Str("kind");

        List<Playing> now = Now();
        Playing target = now.Where(p => kind == null || string.Equals(p.Kind, kind, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.HoldsPlayer).ThenBy(p => p.Kind == "night").FirstOrDefault();
        if (target == null)
        {
            respond(HttpResponse.Error(409, now.Count == 0 ? "no cutscene is playing" : $"no '{kind}' cutscene is playing; playing: " + string.Join(", ", now.Select(p => $"{p.Kind} '{p.Name}'"))));
            yield break;
        }

        if (target.Kind == "night")
        {
            respond(HttpResponse.Error(409, $"'{target.Name}' is a night's scene: the game has no skip for it. sleep, or game_wait day_transition_done, follows the night"));
            yield break;
        }

        if (method is not ("auto" or "hold" or "direct"))
        {
            respond(HttpResponse.Error(400, "method is auto, hold or direct"));
            yield break;
        }

        bool canHold = target.Skippable && target.Kind is "questCutscene" or "cutscene" or "credits";
        if (!target.Skippable && !(method == "direct" && force))
        {
            respond(HttpResponse.Error(409, $"{target.Kind} '{target.Name}' cannot be skipped by the player ({target.Note ?? "no skip"}). Wait for it (cutscene_wait), " +
                                            "or end it anyway with {method: direct, force: true} (a test aid: the game's own cancel)"));
            yield break;
        }

        if (method == "hold" && !canHold)
        {
            respond(HttpResponse.Error(409, $"{target.Kind} '{target.Name}' has no hold to skip; use {{method: direct}}"));
            yield break;
        }

        float start = Time.realtimeSinceStartup;
        List<string> steps = new();
        void Step(string text) => steps.Add($"{Time.realtimeSinceStartup - start:0.00}s {text}");
        bool Ended() => Now().All(p => p.Key != target.Key);

        float? promptShownAt = null, skipStartedAt = null, endedAt = null;
        string how = null;
        CutsceneWatch.Record record = CutsceneWatch.Instance?.Open(target.Key);
        QuestCutSceneGameState quest = QuestState();
        CutsceneManager manager = Manager();

        bool PromptShown() => target.Kind switch
        {
            "questCutscene" => quest?.m_SkipCutsceneTooltipGroup?.Active == true,
            "cutscene" => manager?.m_CutsceneGameState?.m_CutsceneControlsTooltipGroup?.Active == true,
            _ => true,
        };

        Step($"{target.Kind} '{target.Name}': prompt {(PromptShown() ? "already showing" : "hidden")}");
        if (method != "direct" && canHold)
        {
            // The press itself is a real device event, so the game's onAnyButtonPress restarts the prompt's 4 s timer;
            // the hold then counts while the prompt shows
            const float holdSeconds = 1.75f;
            VirtualGamepad pad = VirtualGamepad.Instance;
            pad.HoldDown("UI/PickHold");
            CutsceneWatch.Instance?.Mark(target.Key, "skip held (UI/PickHold)");
            Step($"holding UI/PickHold (pad A) for up to {holdSeconds} s");
            float holdStart = Time.realtimeSinceStartup;
            bool released = false;
            while (Time.realtimeSinceStartup - holdStart < holdSeconds + 2.5f)
            {
                yield return null;
                float t = Time.realtimeSinceStartup - start;
                if (promptShownAt == null && PromptShown())
                {
                    promptShownAt = t;
                    Step("the skip prompt shows");
                }

                if (skipStartedAt == null && quest?.m_SkippingCurrentCutscene == true && target.Kind == "questCutscene")
                {
                    skipStartedAt = t;
                    Step("the game started skipping (fade to black)");
                }

                if (Ended())
                {
                    endedAt = t;
                    how = "hold";
                    break;
                }

                if (!released && (skipStartedAt != null || Time.realtimeSinceStartup - holdStart >= holdSeconds))
                {
                    pad.ReleaseButton("UI/PickHold");
                    released = true;
                    Step("released UI/PickHold");
                }
            }

            if (!released)
            {
                pad.ReleaseButton("UI/PickHold");
                Step("released UI/PickHold");
            }

            if (how == null)
            {
                Step("the hold did not end it");
            }
        }

        if (how == null && method != "hold")
        {
            CutsceneWatch.Instance?.Mark(target.Key, "skipped directly");
            string called;
            try
            {
                called = Direct(target);
            }
            catch (Exception e)
            {
                called = $"the direct skip failed: {e.GetType().Name}: {e.Message}";
                ControlPlugin.Log.LogError(e);
            }

            Step(called);
            float directStart = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - directStart < timeout)
            {
                if (Ended())
                {
                    endedAt = Time.realtimeSinceStartup - start;
                    how = "direct";
                    break;
                }

                yield return null;
            }
        }

        bool skipped = how != null;
        if (skipped)
        {
            Step($"ended ({how})");
        }

        object result = new
        {
            skipped,
            method = how,
            kind = target.Kind,
            name = target.Name,
            quest = target.Quest != null ? Safe(() => target.Quest.Name) : null,
            playedFor = record != null ? Json.R(start - record.Started) : (float?)null,
            promptShownAfter = promptShownAt,
            skipStartedAfter = skipStartedAt,
            endedAfter = endedAt,
            steps,
            now = Now().Select(Describe).ToList(),
            playerCanMove = PlayerCanMove(),
        };
        respond(skipped ? HttpResponse.Json(result) : HttpResponse.Json(new { error = $"the cutscene did not end ({(method == "hold" ? "the hold did not skip it" : "timed out")})", detail = result }, 409));
    }

    /// <summary>The game's own cancel for each kind. Returns what it called.</summary>
    private static string Direct(Playing target)
    {
        switch (target.Kind)
        {
            case "questCutscene":
                if (target.Source is QuestCutscene node)
                {
                    node.Skip(); // what the quest skip calls (IQuestSkippable): stops the timeline; the node completes
                    return $"QuestCutscene.Skip() on {Json.Path(node.transform)}";
                }

                QuestCutSceneGameState state = QuestState();
                ((ICutSceneHandle)state.m_Current).Cancel();
                return "QuestCutSceneGameState's handle Cancel() (no QuestCutscene node found)";

            case "cutscene":
                ((CutsceneController)target.Source).Cancel(); // what the skip hold calls
                return "CutsceneController.Cancel()";

            case "credits":
                CreditsUIScreen screen = Object.FindObjectsOfType<CreditsUIScreen>().FirstOrDefault(c => c.isActiveAndEnabled);
                if (screen == null)
                {
                    throw new ApiException(409, "the credits screen was not found");
                }

                screen.Skip();
                return "CreditsUIScreen.Skip()";

            case "questTimeline":
                target.Director.Stop(); // its OnStopped completes the quest node, as when it plays to the end
                return $"PlayableDirector.Stop() on {Json.Path(target.Director.transform)} (test aid)";

            default:
                throw new ApiException(409, $"{target.Kind} has no skip");
        }
    }

    // ---- POST /cutscene/play (test aid) ----

    /// <summary>
    /// Callbacks for a cutscene-manager scene started by the test aid. Nothing waits on it. A cancel leaves the screen black
    /// (CutsceneManager.CancelCutscene calls ScreenFader.HideScreen) and in the game the quest that follows fades it back in;
    /// here nothing follows, so the screen is faded back in.
    /// </summary>
    private sealed class LogCallbacks : ICutsceneTriggerRequestCallbacks
    {
        public void CutsceneStarted(string cutsceneName) => ControlPlugin.Log.LogInfo($"cutscene/play: '{cutsceneName}' started");

        public void CutsceneCancelled(string cutsceneName)
        {
            ControlPlugin.Log.LogInfo($"cutscene/play: '{cutsceneName}' cancelled");
            FadeBackIn();
        }

        public void CutsceneCompleted(string cutsceneName)
        {
            ControlPlugin.Log.LogInfo($"cutscene/play: '{cutsceneName}' completed");
            FadeBackIn();
        }

        internal static void FadeBackIn()
        {
            if (!ScreenFader.IsFadedIn)
            {
                ScreenFader.StartFadeIn(1f);
            }
        }
    }

    /// <summary>
    /// TEST AID: play a cutscene again, to test waiting and skipping without replaying the story.
    /// {name} matches a loaded quest cutscene (its path or quest name; GET /cutscene {all}): its timeline is played through the
    /// game's own QuestCutSceneGameState.PlayDirector, as the quest node does, but its quest is not touched (the handle is not
    /// the node's). {allowSkip: true} lets the player skip this run (the state's own flag): no quest cutscene in the loaded
    /// scenes allows it. Or {name} is a cutscene manager scene (the intro scenes), started with CutsceneManager.PlayCutscene.
    /// </summary>
    public static object Play(HttpRequest request)
    {
        string name = request.Str("name") ?? throw new ApiException(400, "give {name}: a quest cutscene's path or quest name, or a cutscene manager scene (GET /cutscene {all: true})");
        if (Now(nights: false).Any(p => p.HoldsPlayer))
        {
            throw new ApiException(409, "a cutscene is playing already");
        }

        CutsceneManager manager = Manager();
        string scene = manager?.m_CutsceneDefinitions?.Select(d => d.CutsceneName).FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) ??
                       manager?.m_CutsceneDefinitions?.Select(d => d.CutsceneName).FirstOrDefault(n => n.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
        if (scene != null)
        {
            manager.PlayCutscene(new CutsceneTriggerRequest(scene, new LogCallbacks(), manager));
            return new { playing = "cutscene", name = scene, note = "TEST AID: the cutscene manager's scene, started by name (CutsceneManager.PlayCutscene); its own quest is not touched" };
        }

        List<QuestCutscene> loaded = Resources.FindObjectsOfTypeAll<QuestCutscene>()
            .Where(c => c != null && c.gameObject.scene.IsValid() && c.gameObject.scene.isLoaded && c.m_Director != null).ToList();
        QuestCutscene node = loaded.FirstOrDefault(c => string.Equals(Json.Path(c.transform), name, StringComparison.OrdinalIgnoreCase)) ??
                             loaded.FirstOrDefault(c => Json.Path(c.transform).IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) ??
                             loaded.FirstOrDefault(c => (Safe(() => c.m_Quest.Quest.Name) ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) ??
                             throw new ApiException(404, $"no loaded quest cutscene or cutscene manager scene matches '{name}' (GET /cutscene {{all: true}} lists them)");

        bool allowSkip = request.Bool("allowSkip", node.m_AllowCutsceneToBeSkipped);
        if (!node.m_Director.gameObject.activeInHierarchy)
        {
            // Quest nodes keep their timeline object switched off until the node runs
            node.m_Director.gameObject.SetActive(true);
        }

        ICutSceneHandle handle = QuestState().PlayDirector(node.m_Director, node.m_TimelineCamera, node.m_TimelineSignals, allowSkip);
        if (handle != null)
        {
            // A quest cutscene's timeline may fade to black at its end, and in the game the quest step that follows fades the
            // screen back in. Here nothing follows, so the screen is faded back in (as for a cutscene-manager scene above).
            handle.Stopped += _ =>
            {
                ControlPlugin.Log.LogInfo($"cutscene/play: quest cutscene '{node.m_Director.name}' stopped");
                LogCallbacks.FadeBackIn();
            };
        }

        return new
        {
            playing = "questCutscene",
            name = node.m_Director.name,
            path = Json.Path(node.transform),
            quest = QuestInfo(Safe(() => node.m_Quest.Quest)),
            skippable = allowSkip,
            gameSkippable = node.m_AllowCutsceneToBeSkipped,
            duration = Json.R((float)node.m_Director.duration),
            note = "TEST AID: the node's timeline through QuestCutSceneGameState.PlayDirector, as the node plays it; its quest is not touched" +
                   (allowSkip && !node.m_AllowCutsceneToBeSkipped ? "; skipping allowed for this run only (the game does not allow it for this cutscene)" : ""),
        };
    }

    // ---- POST /cutscene/wait ----

    /// <summary>
    /// Wait until nothing plays (quest cutscenes, the cutscene manager, the credits, and with {timelines: true} quest
    /// timelines too) for {settle} seconds with the screen faded in. Up to {timeout} (max 25) s. Nights are not waited for.
    /// </summary>
    public static IEnumerator Wait(HttpRequest request, Action<HttpResponse> respond)
    {
        float timeout = Mathf.Clamp(request.Float("timeout", 20f), 0f, 25f);
        float settle = Mathf.Clamp(request.Float("settle", 1f), 0f, 10f);
        bool timelines = request.Bool("timelines", true);
        float start = Time.realtimeSinceStartup;
        float quietSince = -1f;
        bool sawAny = false;

        bool Counts(Playing p) => p.Kind != "night" && (timelines || p.Kind != "questTimeline" || p.HoldsPlayer);

        while (true)
        {
            float now = Time.realtimeSinceStartup;
            List<Playing> playing = Now().Where(Counts).ToList();
            sawAny |= playing.Count > 0;
            if (playing.Count > 0 || !ScreenFader.IsFadedIn)
            {
                quietSince = -1f;
            }
            else if (quietSince < 0f)
            {
                quietSince = now;
            }

            bool done = quietSince >= 0f && now - quietSince >= settle;
            if (done || now - start >= timeout)
            {
                respond(HttpResponse.Json(new
                {
                    done,
                    waited = Json.R(now - start),
                    sawCutscene = sawAny,
                    // Every cutscene that played during the wait, also one already playing when it began
                    cutscenes = CutsceneWatch.Instance?.Since(start),
                    now = Now().Select(Describe).ToList(),
                    playerCanMove = PlayerCanMove(),
                    screenFader = ScreenFader.Status.ToString(),
                }));
                yield break;
            }

            yield return null;
        }
    }

    internal static T Safe<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception)
        {
            return default;
        }
    }
}

/// <summary>
/// Follows cutscenes every frame: when each starts and ends, whether the skip prompt showed, and how it ended. Quest
/// timelines and quest cutscenes are found through postfixes on their start (they have no game state of their own,
/// or none that names them).
/// </summary>
[HarmonyPatch]
internal sealed class CutsceneWatch : MonoBehaviour
{
    public static CutsceneWatch Instance { get; private set; }

    internal sealed class Record
    {
        public string Key;
        public string Kind;
        public string Name;
        public string Quest;
        public bool Skippable;
        public bool HoldsPlayer;
        public float Started;
        public float Ended = -1f;
        public float? PromptShown;
        public string How;
        public readonly List<string> Marks = new();
        public int Index;

        public object Describe() => new
        {
            kind = Kind,
            name = Name,
            quest = Quest,
            skippable = Skippable,
            holdsPlayer = HoldsPlayer,
            started = Json.R(Started),
            seconds = Ended >= 0f ? Json.R(Ended - Started) : Json.R(Time.realtimeSinceStartup - Started),
            ended = Ended >= 0f,
            promptShownAfter = PromptShown.HasValue ? Json.R(PromptShown.Value - Started) : (float?)null,
            how = How,
            marks = Marks.Count > 0 ? Marks : null,
        };
    }

    internal static readonly List<QuestCutscene> ActiveQuestCutscenes = new();
    internal static readonly List<Component> WorldTimelines = new();

    private readonly Dictionary<string, Record> m_Open = new();
    private readonly List<Record> m_History = new();
    private int m_Count;

    public int Count => m_Count;

    private void Awake() => Instance = this;

    public Record Open(string key) => key != null && m_Open.TryGetValue(key, out Record r) ? r : null;

    public void Mark(string key, string text)
    {
        Record r = Open(key);
        if (r != null)
        {
            r.Marks.Add($"{Time.realtimeSinceStartup - r.Started:0.00}s {text}");
            r.How ??= text;
        }
    }

    public List<object> History(int limit) => m_History.AsEnumerable().Reverse().Take(Mathf.Max(1, limit)).Select(r => r.Describe()).ToList();

    /// <summary>The records still playing at <paramref name="time"/> or started after it.</summary>
    public List<object> Since(float time) => m_History.Where(r => r.Ended < 0f || r.Ended >= time).Select(r => r.Describe()).ToList();

    private void Update()
    {
        WorldTimelines.RemoveAll(t => t == null || Cutscenes.WorldDirector(t) == null || Cutscenes.WorldDirector(t).state != PlayState.Playing);
        ActiveQuestCutscenes.RemoveAll(q => q == null || q.m_CutSceneHandle == null);

        List<Cutscenes.Playing> now;
        try
        {
            now = Cutscenes.Now();
        }
        catch (Exception)
        {
            return; // a load in progress
        }

        float t = Time.realtimeSinceStartup;
        foreach (Cutscenes.Playing p in now)
        {
            if (p.Kind == "night")
            {
                continue; // DayWatch records nights
            }

            if (!m_Open.TryGetValue(p.Key, out Record r))
            {
                r = new Record
                {
                    Key = p.Key,
                    Kind = p.Kind,
                    Name = p.Name,
                    Quest = p.Quest != null ? Cutscenes.Safe(() => p.Quest.Name) : null,
                    Skippable = p.Skippable,
                    HoldsPlayer = p.HoldsPlayer,
                    Started = t,
                    Index = m_Count++,
                };
                m_Open[p.Key] = r;
                m_History.Add(r);
                if (m_History.Count > 40)
                {
                    m_History.RemoveAt(0);
                }

                ControlPlugin.Log.LogInfo($"Cutscene started: {p.Kind} '{p.Name}'" + (r.Quest != null ? $" (quest '{r.Quest}')" : "") + (p.Skippable ? ", skippable" : ""));
            }

            r.HoldsPlayer |= p.HoldsPlayer;
            if (r.PromptShown == null && PromptShown(p))
            {
                r.PromptShown = t;
            }
        }

        foreach (string key in m_Open.Keys.Where(k => now.All(p => p.Key != k)).ToList())
        {
            Record r = m_Open[key];
            r.Ended = t;
            r.How ??= "played to the end";
            m_Open.Remove(key);
            ControlPlugin.Log.LogInfo($"Cutscene ended: {r.Kind} '{r.Name}' after {t - r.Started:0.0} s ({r.How})");
        }
    }

    private static bool PromptShown(Cutscenes.Playing p) => p.Kind switch
    {
        "questCutscene" => Cutscenes.QuestState()?.m_SkipCutsceneTooltipGroup?.Active == true,
        "cutscene" => Cutscenes.Manager()?.m_CutsceneGameState?.m_CutsceneControlsTooltipGroup?.Active == true,
        _ => false,
    };

    // ---- the game's own starts, for the kinds with no game state that names them ----

    [HarmonyPostfix]
    [HarmonyPatch(typeof(QuestCutscene), "StartCutscene")]
    private static void QuestCutsceneStarted(QuestCutscene __instance)
    {
        if (!ActiveQuestCutscenes.Contains(__instance))
        {
            ActiveQuestCutscenes.Add(__instance);
        }
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(QuestCutscene), nameof(QuestCutscene.Skip))]
    private static void QuestCutsceneSkipping(QuestCutscene __instance)
    {
        // The quest skip (debug_quest_skip, skip-to) and cutscene_skip {direct} both come here
        if (__instance.m_CutSceneHandle != null && __instance.m_Director != null)
        {
            Instance?.Mark("questCutscene:" + __instance.m_Director.GetInstanceID(), "QuestCutscene.Skip() (the quest skip, or a direct skip)");
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(QuestTimeline), "DoActivated")]
    private static void QuestTimelineStarted(QuestTimeline __instance)
    {
        if (!WorldTimelines.Contains(__instance))
        {
            WorldTimelines.Add(__instance);
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(QuestCutsceneTimelineListener), "DoActivated")]
    private static void ListenerTimelineStarted(QuestCutsceneTimelineListener __instance)
    {
        if (!WorldTimelines.Contains(__instance))
        {
            WorldTimelines.Add(__instance);
        }
    }
}
