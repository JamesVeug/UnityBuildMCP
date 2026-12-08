using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using TMPro;
using TotS;
using TotS.DateTime;
using TotS.Gifting;
using TotS.SaveGame;
using TotS.Speech;
using TotS.Tutorialisation;
using TotS.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// What is in the player's way: tutorial prompts, confirm prompts, the sleep confirmation and day summary, reward and
/// gift sequences, any other <see cref="ModalUI"/>, and toasts. <see cref="Advance"/> gets past the ones that need no
/// decision (Next, Close, OK, Continue) and refuses real choices unless told which to pick.
/// </summary>
internal static class Modals
{
    /// <summary>One thing in the way, top-most first in <see cref="Scan"/>.</summary>
    internal sealed class Blocker
    {
        public string Kind;
        public string Title;
        public string Text;
        public string Page;
        public List<Button> Buttons = new();
        /// <summary>The button that moves on without choosing anything (Next, Close, OK, Continue). Null for a choice.</summary>
        public Button Primary;
        /// <summary>A real decision: <see cref="Advance"/> stops here unless told what to pick.</summary>
        public bool Choice;
        /// <summary>Nothing to press yet (an animation plays); the reason.</summary>
        public string Waiting;
        public object Choices;
        public string Note;
        /// <summary>When there is no button to press: what moves it on (a tutorial prompt that waits for an input action), and whether it may run now.</summary>
        public Action Press;
        public string PressLabel;
        public Func<bool> PressReady;
        /// <summary>Answers by keyword (confirm, cancel, alternate), for prompts whose buttons are wired to these calls.</summary>
        public Dictionary<string, Action> Answers;
        /// <summary>An item choice: picks the named item (and arranges its confirm); returns the step's text.</summary>
        public Func<string, AdvanceRun, string> PickItem;
        public Transform Root;
    }

    private static List<Grids.Entry> ItemCells(Component grid) =>
        grid == null ? new List<Grids.Entry>() : Grids.Scan().Where(e => e.Kind == "item" && e.Cell.transform.IsChildOf(grid.transform)).ToList();

    private static Grids.Entry ItemCell(Component grid, string name, string kind)
    {
        List<Grids.Entry> cells = ItemCells(grid);
        List<Grids.Entry> matches = Grids.Match(cells, name, null);
        if (matches.Count == 0)
        {
            throw new InvalidOperationException($"no '{name}' among the {kind} items: " + string.Join(", ", cells.Select(c => c.Name)));
        }

        return matches[0];
    }

    private static string Clean(string text) =>
        text == null ? null : Regex.Replace(Regex.Replace(text, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase), "<.*?>", string.Empty).Trim();

    private static string Text(LocalizedText text) =>
        text != null && text.isActiveAndEnabled && text.Text != null ? Clean(text.Text.text) : null;

    /// <summary>The visible text under a root, outside its buttons, one line per text object.</summary>
    private static string Texts(Transform root, int max = 12)
    {
        if (root == null)
        {
            return null;
        }

        List<string> lines = root.GetComponentsInChildren<TMP_Text>()
            .Where(t => t.isActiveAndEnabled && t.GetComponentInParent<Button>() == null)
            .Select(t => Clean(t.text))
            .Where(t => !string.IsNullOrEmpty(t))
            .Distinct()
            .Take(max)
            .ToList();
        return lines.Count > 0 ? string.Join("\n", lines) : null;
    }

    private static List<Button> ActiveButtons(Transform root) =>
        root == null ? new List<Button>() : root.GetComponentsInChildren<Button>().Where(b => b.isActiveAndEnabled).ToList();

    internal static bool Clickable(Button button) => button != null && button.isActiveAndEnabled && button.IsInteractable();

    private static bool Selected(Button button) =>
        button != null && EventSystem.current != null && EventSystem.current.currentSelectedGameObject == button.gameObject;

    /// <summary>The game states that are awake now, root first (the active one is last).</summary>
    internal static List<GameStateManager.GameState> StateChain()
    {
        if (!Singleton<GameStateManager>.TryGetInstance(out GameStateManager manager) || manager.m_AwakeStateChain == null)
        {
            return new List<GameStateManager.GameState>();
        }

        return manager.m_AwakeStateChain.ToList();
    }

    private static bool Inside(Transform child, IEnumerable<Transform> roots) => roots.Any(r => r != null && child.IsChildOf(r));

    // ---- scan ----

    public static List<Blocker> Scan()
    {
        List<Blocker> blockers = new();

        // Tutorial prompts: a slideshow (Next/Previous, Close on the last page) or a dialog/tooltip prompt (OK).
        // Both pause the game (ModalUI state with PausesGame) and lock their button for 1-2 s after each page.
        foreach (TutorialPromptBase prompt in Object.FindObjectsOfType<TutorialPromptBase>().Where(p => p.isActiveAndEnabled))
        {
            Button primary = prompt is TutorialSlideshow slideshow ? slideshow.m_NextButton : (prompt as TutorialPrompt)?.m_OKButton;
            int count = prompt.m_Prompts?.Count ?? 0;
            Blocker blocker = new()
            {
                Kind = prompt is TutorialSlideshow ? "tutorialSlideshow" : "tutorialPrompt",
                Title = Text(prompt.m_HeaderText),
                Text = Text(prompt.m_BodyText),
                Page = count > 0 ? $"{prompt.m_CurrentPromptIndex + 1}/{count}" : null,
                Buttons = ActiveButtons(prompt.transform),
                Primary = primary != null && primary.isActiveAndEnabled ? primary : null,
                Root = prompt.transform,
            };

            // A prompt that waits for an input action ("Open the Tool Wheel"): the action's performed callback calls
            // OnConfirmButtonClicked, which closes it and, if the prompt says so, simulates the action.
            PromptInputAction input = count > 0 ? prompt.m_Prompts[prompt.m_CurrentPromptIndex]?.InputAction : null;
            if (prompt is TutorialPrompt dialog && input != null && !input.Default)
            {
                blocker.Kind = "tutorialActionPrompt";
                blocker.Note = $"waits for the input action {input.CustomAction}" + (input.ExecuteAction ? "; closing it performs the action" : "");
                if (blocker.Primary == null)
                {
                    blocker.Press = dialog.OnConfirmButtonClicked;
                    blocker.PressLabel = input.CustomAction;
                    blocker.PressReady = () => dialog.m_ButtonTimer.IsExpired;
                }
            }

            blocker.Text ??= Texts(prompt.transform);
            blockers.Add(blocker);
        }

        // The tool wheel left open with no tutorial prompt on it (the rod tutorial's action prompt opens it): it holds the
        // player and the quests, so close it as the game does (InteractionGameState.CloseToolWheel)
        if (blockers.Count == 0 && StateChain().LastOrDefault()?.DebugName == "ToolWheel")
        {
            blockers.Add(new Blocker
            {
                Kind = "toolWheel",
                Text = "the tool wheel is open",
                Press = () => Singleton<TotsGameStates>.Instance.InteractionGameState.CloseToolWheel(),
                PressLabel = "InteractionGameState.CloseToolWheel",
            });
        }

        // Confirm prompts (stash all, start a meal, discard changes, ...): always a decision
        foreach (GenericConfirmPromptUI prompt in Object.FindObjectsOfType<GenericConfirmPromptUI>().Where(p => p.isActiveAndEnabled))
        {
            if (Inside(prompt.transform, blockers.Select(b => b.Root)))
            {
                continue;
            }

            GenericConfirmPromptUI target = prompt;
            blockers.Add(new Blocker
            {
                Kind = "confirmPrompt",
                Text = Texts(prompt.transform),
                Buttons = ActiveButtons(prompt.transform),
                Choice = true,
                Answers = new Dictionary<string, Action>
                {
                    ["confirm"] = target.ConfirmPrompt,
                    ["cancel"] = target.CancelPrompt,
                    ["alternate"] = target.ConfirmAlternatePrompt,
                },
                Root = prompt.transform,
            });
        }

        // Any other modal (ModalUI.Show): a single button is an acknowledgement, more than one is a choice
        foreach (ModalUIGameStateUI modal in Object.FindObjectsOfType<ModalUIGameStateUI>().Where(m => m.isActiveAndEnabled))
        {
            if (blockers.Any(b => b.Root != null && b.Root.IsChildOf(modal.transform)))
            {
                continue;
            }

            blockers.Add(Generic("modal", modal.transform));
        }

        // Going to bed: "Sleep until morning?" is a decision; the day summary's Continue appears after 2 s
        foreach (DayTransitionConfirmationPageUI page in Object.FindObjectsOfType<DayTransitionConfirmationPageUI>().Where(p => p.isActiveAndEnabled))
        {
            DayTransitionConfirmationPageUI target = page;
            blockers.Add(new Blocker
            {
                Kind = "sleepConfirm",
                Text = Texts(page.transform),
                Buttons = ActiveButtons(page.transform),
                Choice = true,
                Answers = new Dictionary<string, Action>
                {
                    ["confirm"] = target.ConfirmDayTransition,
                    ["cancel"] = target.CancelDayTransition,
                },
                Root = page.transform,
            });
        }

        foreach (DayTransitionSummaryPageUI page in Object.FindObjectsOfType<DayTransitionSummaryPageUI>().Where(p => p.isActiveAndEnabled))
        {
            Button confirm = page.m_ButtonToSelectOnOpen;
            blockers.Add(new Blocker
            {
                Kind = "daySummary",
                Text = Texts(page.transform, 20),
                Buttons = ActiveButtons(page.transform),
                Primary = confirm,
                Waiting = confirm != null && confirm.gameObject.activeInHierarchy ? null : "the Continue button appears 2 s after the summary opens",
                Root = page.transform,
            });
        }

        // Reward and gift sequences, read from the game states that are awake
        foreach (GameStateManager.GameState state in StateChain())
        {
            Blocker reward = Reward(state);
            if (reward != null)
            {
                blockers.Add(reward);
            }
        }

        // Keep on a fishing catch card with a full backpack: the backpack opens to swap one stack for the fish
        foreach (TotS.UI.FishingInventoryScreen swap in Object.FindObjectsOfType<TotS.UI.FishingInventoryScreen>().Where(s => s.isActiveAndEnabled))
        {
            blockers.Add(new Blocker
            {
                Kind = "fishingBackpackSwap",
                Text = Texts(swap.transform),
                Choice = true,
                Choices = Grids.Scan().Where(e => e.Kind == "item" && e.Cell.transform.IsChildOf(swap.transform)).Select(e => new { item = e.Name, count = e.Count }).ToList(),
                Note = "the backpack is full: pick a stack to throw away for the fish (POST /backpack/choose {item}), or {cancel: true} to go back to the catch card",
                Root = swap.transform,
            });
        }

        // A shop screen (state BuySell): a decision, never pressed through
        TotS.BuySell.UI.BuySellUIScreen shop = Shops.Screen();
        if (shop != null)
        {
            blockers.Add(new Blocker
            {
                Kind = "shop",
                Title = shop.m_Controller != null ? $"{Shops.OwnerName(shop.m_Controller.ShopNameID)}'s shop ({shop.m_Controller.ShopNameID})" : "shop",
                Text = $"page {Shops.Mode(shop)}, money {Shops.Money()}",
                Choice = true,
                Choices = Shops.Brief(),
                Note = "a shop is open (state BuySell): GET /shop lists the stock and prices; POST /shop/trade buys or sells; POST /shop/close leaves",
                Root = shop.transform,
            });
        }

        return blockers;
    }

    private static Blocker Generic(string kind, Transform root)
    {
        List<Button> buttons = ActiveButtons(root);
        return new Blocker
        {
            Kind = kind,
            Text = Texts(root),
            Buttons = buttons,
            Primary = buttons.Count == 1 ? buttons[0] : null,
            Choice = buttons.Count != 1,
            Root = root,
        };
    }

    private static Blocker Reward(GameStateManager.GameState state)
    {
        switch (state)
        {
            case RewardGameState.ItemChoiceRewardGameState choice:
            {
                ItemChoicePanel panel = choice.m_UI;
                bool initialised = ItemChoices.Initialised(panel);
                return new Blocker
                {
                    Kind = "rewardItemChoice",
                    Title = panel != null ? Text(panel.m_InventoryName) : null,
                    Text = Texts(panel != null ? panel.transform : null),
                    Buttons = ActiveButtons(panel != null ? panel.transform : null),
                    Choice = true,
                    Choices = choice.m_ItemChoices?.Select(kv => new
                    {
                        item = Inventories.ItemName(kv.Key.ItemType),
                        count = kv.Value,
                        quality = kv.Key.HasQuality ? kv.Key.Quality : (int?)null,
                    }).ToList(),
                    Note = initialised
                        ? "a reward that offers a choice: take one item with modal_advance {choose: item} or backpack_choose {item}; the rest are not given. It cannot be cancelled"
                        : "a reward that offers a choice, but the game's panel is empty: its item stage (" + Newtonsoft.Json.JsonConvert.SerializeObject(ItemChoices.Stage(choice)) +
                          ") is not registered, so Confirm does nothing and the player is stuck. modal_advance {choose: item} or backpack_choose {item} chooses through the game state; " +
                          "backpack_choose {cancel: true} cancels the reward",
                    PickItem = !initialised ? (name, run) => ItemChoices.CompleteThroughState(choice, name) : (name, run) =>
                    {
                        Grids.Entry cell = ItemCell(panel.m_Grid, name, "reward");
                        Grids.Select(cell);
                        cell.PickAction?.Invoke();
                        if (!panel.SelectionRequirementMet())
                        {
                            throw new InvalidOperationException($"picking {cell.Name} did not complete the choice");
                        }

                        run.PendingConfirm = panel.m_ConfimButton;
                        return $"picked {cell.Name} on rewardItemChoice (chosen)";
                    },
                    Root = panel != null ? panel.transform : null,
                };
            }
            case RewardGameState.ItemTrashingRewardGameState trashing:
                return new Blocker
                {
                    Kind = "rewardItemTrashing",
                    Text = Texts(trashing.m_UI != null ? trashing.m_UI.transform : null),
                    Buttons = ActiveButtons(trashing.m_UI != null ? trashing.m_UI.transform : null),
                    Choice = true,
                    Choices = trashing.m_NumberOfItemsToTrash?.Select(kv => new { inventory = kv.Key?.ID, stacksToTrash = kv.Value }).ToList(),
                    Note = "the inventory is full: choose stacks to throw away, POST /backpack/choose {items: [...]} (backpack_choose), or {cancel: true}",
                    Root = trashing.m_UI != null ? trashing.m_UI.transform : null,
                };
            case RewardGameState.AnimationSequenceRewardGameState:
                return new Blocker
                {
                    Kind = "rewardAnimation",
                    Waiting = "the reward giver's and the player's emotes play, then the items are given",
                };
            case StagedItemChoiceSubGameState staged:
            {
                MultiOptionGiftingPageUI page = Object.FindObjectsOfType<MultiOptionGiftingPageUI>().FirstOrDefault(p => p.isActiveAndEnabled);
                return new Blocker
                {
                    Kind = "giftItemChoice",
                    Choice = true,
                    Choices = staged.m_ItemsToStage?.Select(Inventories.ItemName).ToList(),
                    Note = "pick one gift from the staged items: modal_advance {choose: item} (selects it, which stages it, then the page's Pick). " +
                           "Nothing in this build of the game starts this sequence (StagedGiftReceiveGameState is never enabled), so it is untested",
                    PickItem = page == null ? null : (name, run) =>
                    {
                        Grids.Entry cell = ItemCell(page.m_Grid, name, "gift");
                        Grids.Select(cell);
                        page.OnPick();
                        return $"picked {cell.Name} on giftItemChoice (chosen)";
                    },
                    Root = page != null ? page.transform : null,
                };
            }
            default:
                return null;
        }
    }

    // ---- describe ----

    private static object Describe(Blocker b) => b == null ? null : new
    {
        kind = b.Kind,
        title = b.Title,
        text = b.Text,
        page = b.Page,
        choice = b.Choice,
        waiting = b.Waiting,
        // What modal_advance does with it
        next = b.Choice ? "needs a decision" :
            b.Primary != null && (b.Waiting == null || Clickable(b.Primary)) ? $"press '{UiButtons.Label(b.Primary)}'" :
            b.Press != null ? $"perform {b.PressLabel}" : "wait",
        buttons = b.Buttons.Select(button => new
        {
            label = UiButtons.Label(button),
            clickable = Clickable(button),
            selected = Selected(button),
            primary = button == b.Primary,
            path = Json.Path(button.transform),
        }),
        answers = b.Answers?.Keys.ToList(),
        choices = b.Choices,
        note = b.Note,
    };

    public static object Describe()
    {
        List<Blocker> blockers = Scan();
        List<GameStateManager.GameState> chain = StateChain();
        return new
        {
            blocking = blockers.Count > 0,
            top = Describe(blockers.FirstOrDefault()),
            all = blockers.Select(Describe).ToList(),
            gameState = chain.LastOrDefault()?.DebugName,
            states = chain.Select(s => s.DebugName).ToList(),
            timeScale = Time.timeScale,
            screenFader = ScreenFader.Status.ToString(),
            dialogueOpen = Object.FindObjectsOfType<DialoguePanel>().Any(p => p.isActiveAndEnabled),
            // A cutscene (not a modal, but it holds the player): modal_advance waits for it, or skips it with {skipCutscenes: true}
            cutscene = Cutscenes.Summary(),
            // An open shop screen (state BuySell), or null; GET /shop has the stock
            shop = Shops.Brief(),
            toasts = Toasts(),
            tutorials = TutorialSwitch.Describe(),
        };
    }

    // ---- toasts (UI/PromptController): they time out by themselves ----

    internal static bool ToastsBusy()
    {
        if (!Singleton<PromptController>.TryGetInstance(out PromptController controller) || controller.m_PromptContainers == null)
        {
            return false;
        }

        return UniversalQueued(controller) > 0 || controller.m_PromptContainers.Any(c => c != null && c.Busy);
    }

    /// <summary>
    /// A toast is on screen and counting down (entering, showing or leaving). Toasts parked in WaitingForStateChange,
    /// and the queue behind them, wait for a game state that allows prompts, so waiting for them can take forever.
    /// </summary>
    internal static bool ToastsTicking()
    {
        if (!Singleton<PromptController>.TryGetInstance(out PromptController controller) || controller.m_PromptContainers == null)
        {
            return false;
        }

        return controller.m_PromptContainers.OfType<PromptDisplayContainer>()
            .Any(c => c.m_Displays != null && c.m_Displays.Any(d => d.State is IPromptDisplay.PromptDisplayState.Enter or IPromptDisplay.PromptDisplayState.Tick or IPromptDisplay.PromptDisplayState.Exit));
    }

    // A Queue<> field: Unity's assemblies place Queue<> in mscorlib, the reference assemblies in System, so read it untyped
    private static readonly System.Reflection.FieldInfo s_UniversalQueue = AccessTools.Field(typeof(PromptController), "m_UniversalQueuedPrompts");

    private static int UniversalQueued(PromptController controller) => (s_UniversalQueue?.GetValue(controller) as ICollection)?.Count ?? 0;

    private static object Toasts()
    {
        if (!Singleton<PromptController>.TryGetInstance(out PromptController controller) || controller.m_PromptContainers == null)
        {
            return null;
        }

        return new
        {
            busy = ToastsBusy(),
            ticking = ToastsTicking(),
            queued = UniversalQueued(controller),
            showing = controller.m_PromptContainers.OfType<PromptDisplayContainer>()
                .Where(c => c.m_Displays != null && c.m_Displays.Count > 0)
                .SelectMany(c => c.m_Displays.Select(d => new
                {
                    container = c.m_ID != null ? c.m_ID.name : null,
                    state = d.State.ToString(),
                    text = d.DisplayGameObject != null ? Texts(d.DisplayGameObject.transform, 4) : null,
                }))
                .ToList(),
        };
    }

    // ---- answer a prompt ----

    public static object Answer(HttpRequest request, string answer)
    {
        if (answer == "confirm" && request.Bool("alternate", false))
        {
            answer = "alternate";
        }

        Blocker prompt = Scan().FirstOrDefault(b => b.Answers != null) ??
                         throw new ApiException(409, "no confirm prompt is open (GET /modal shows what is)");
        prompt.Answers[answer]();
        return new { answered = answer, kind = prompt.Kind, text = prompt.Text };
    }

    // ---- get past whatever is in the way ----

    internal sealed class AdvanceRun
    {
        public float Deadline;
        public float NextClick;
        public string Choose;
        public bool Chosen;
        public bool WaitForToasts;
        public float QuietSince = -1f;
        public float Settle;
        /// <summary>An item choice's Confirm, pressed once it unlocks after the pick.</summary>
        public Button PendingConfirm;
        public bool SkipCutscenes;
        public string CutsceneSeen;
        /// <summary>The cutscene being skipped by the hold, and until when to wait for it to end.</summary>
        public string CutsceneSkip;
        public string CutsceneSkipTried;
        public float CutsceneSkipUntil;
        /// <summary>The last full scan and when it ran (the scan takes about 0.4 s).</summary>
        public List<Blocker> ScanCache;
        public float ScanAt;
        public readonly List<string> Steps = new();
        public object Result;
    }

    /// <summary>
    /// Presses Next / Close / OK / Continue on whatever is in the way until nothing is, waiting for locked buttons.
    /// Stops at a real choice unless {choose} names the answer (a button label, or confirm / cancel / alternate).
    /// </summary>
    public static IEnumerator Advance(HttpRequest request, Action<HttpResponse> respond)
    {
        AdvanceRun run = new()
        {
            Deadline = Time.realtimeSinceStartup + Mathf.Clamp(request.Float("timeout", 20f), 0f, 25f),
            Choose = request.Str("choose"),
            WaitForToasts = request.Bool("toasts", true),
            Settle = Mathf.Clamp(request.Float("settle", 3f), 0f, 10f),
            SkipCutscenes = request.Bool("skipCutscenes", false),
        };

        while (true)
        {
            try
            {
                Step(run);
            }
            catch (Exception e)
            {
                ControlPlugin.Log.LogError(e);
                run.Result = new { done = false, stoppedBecause = "error: " + e.Message, steps = run.Steps };
            }

            if (run.Result != null)
            {
                respond(HttpResponse.Json(run.Result));
                yield break;
            }

            yield return null;
        }
    }

    private static void Step(AdvanceRun run)
    {
        float now = Time.realtimeSinceStartup;

        // The full scan takes about 0.4 s. Run every frame it held the game at 2-3 fps, which slowed a cutscene's timeline
        // six-fold and split a 1.75 s hold into too few frames to count. So: no scan while a cutscene holds the player (the
        // cutscene states disable prompts and hide other UI), else at most every 0.3 s, and again after every press
        Cutscenes.Playing cutscene = Cutscenes.Now(nights: false).Where(p => p.HoldsPlayer).OrderByDescending(p => p.Skippable).FirstOrDefault();
        List<Blocker> blockers;
        if (cutscene != null)
        {
            blockers = new List<Blocker>();
            run.ScanCache = null;
        }
        else if (run.ScanCache != null && now - run.ScanAt < 0.3f)
        {
            blockers = run.ScanCache;
        }
        else
        {
            blockers = Scan();
            run.ScanCache = blockers;
            run.ScanAt = now;
        }

        int pressedBefore = run.Steps.Count;
        Blocker top = blockers.FirstOrDefault();

        // A cutscene holding the player is in the way too: wait it out (or skip it, with {skipCutscenes: true})
        if (top == null && run.CutsceneSkip == null)
        {
            if (cutscene != null)
            {
                top = new Blocker
                {
                    Kind = "cutscene",
                    Title = cutscene.Name,
                    Text = cutscene.Quest != null ? Cutscenes.Safe(() => cutscene.Quest.Name) : null,
                    Waiting = "a cutscene plays" + (cutscene.Skippable ? " (skippable: modal_advance {skipCutscenes: true}, or cutscene_skip)" : " (the player cannot skip it)"),
                };
                if (run.CutsceneSeen != cutscene.Key)
                {
                    run.CutsceneSeen = cutscene.Key;
                    run.Steps.Add($"waiting for {cutscene.Kind} '{cutscene.Name}'" + (cutscene.Skippable ? " (skippable)" : ""));
                }

                if (run.SkipCutscenes && run.CutsceneSkipTried != cutscene.Key && cutscene.Skippable && cutscene.Kind is "questCutscene" or "cutscene" or "credits")
                {
                    run.CutsceneSkipTried = cutscene.Key;
                    // The player's way: hold UI/PickHold; the press shows the prompt, the hold skips
                    run.Steps.Add($"skipping {cutscene.Kind} '{cutscene.Name}': holding UI/PickHold (pad A)");
                    VirtualGamepad.Instance.Tap("UI/PickHold", 1.75f);
                    CutsceneWatch.Instance?.Mark(cutscene.Key, "skip held (UI/PickHold) by modal_advance");
                    run.CutsceneSkip = cutscene.Key;
                    run.CutsceneSkipUntil = now + 4f;
                }
            }
        }
        else if (run.CutsceneSkip != null && (now > run.CutsceneSkipUntil || Cutscenes.Now(nights: false).All(p => p.Key != run.CutsceneSkip)))
        {
            run.Steps.Add(Cutscenes.Now(nights: false).Any(p => p.Key == run.CutsceneSkip) ? "the hold did not skip it" : "skipped");
            run.CutsceneSkip = null;
        }

        if (top == null && run.CutsceneSkip != null)
        {
            top = new Blocker { Kind = "cutscene", Waiting = "skipping a cutscene" };
        }

        // Done once nothing has blocked (and no toast has counted down) for the settle time: the next tutorial opens a few
        // frames after one closes, and parked toasts start ticking once the state that held them is gone
        // A fade (a warp, a scene change) also counts: tutorials only open once the screen has faded back in (TutorialRunner)
        if (top != null || !ScreenFader.IsFadedIn || (run.WaitForToasts && ToastsTicking()))
        {
            run.QuietSince = -1f;
        }
        else if (run.QuietSince < 0f)
        {
            run.QuietSince = now;
        }

        if (top == null)
        {
            if (run.QuietSince >= 0f && now - run.QuietSince >= run.Settle)
            {
                run.Result = Finish(run, true, null, null);
                return;
            }
        }
        else if (top.Choice && run.PendingConfirm != null)
        {
            if (now >= run.NextClick && Clickable(run.PendingConfirm))
            {
                string label = UiButtons.Label(run.PendingConfirm);
                run.PendingConfirm.onClick.Invoke();
                run.PendingConfirm = null;
                run.Steps.Add($"pressed '{label}' on {top.Kind}");
                run.NextClick = now + 0.3f;
            }
        }
        else if (top.Choice)
        {
            if (run.Choose == null || run.Chosen)
            {
                run.Result = Finish(run, false, run.Chosen ? "another decision after the one chosen" : "a decision is needed: give {choose}", top);
                return;
            }

            if (now >= run.NextClick)
            {
                run.Steps.Add(Choose(top, run.Choose, run));
                run.Chosen = true;
                run.NextClick = now + 0.3f;
            }
        }
        else if (top.Primary == null && top.Press != null && now >= run.NextClick && (top.PressReady == null || top.PressReady()))
        {
            try
            {
                top.Press();
                run.Steps.Add($"performed {top.PressLabel} for {top.Kind}" + (top.Text != null ? $" '{top.Text}'" : ""));
            }
            catch (NullReferenceException) when (top.Kind == "tutorialActionPrompt")
            {
                // TutorialPrompt.OnConfirmButtonClicked closes the prompt first, then simulates its custom action, which a
                // prompt may not have (the rod tutorial's "select the rod" on the tool wheel: ActionSimulator.Simulate(null)
                // throws). The prompt is closed all the same; an open tool wheel is closed on the next look.
                run.Steps.Add($"closed {top.Kind}" + (top.Text != null ? $" '{top.Text}'" : "") + $" (the game's simulated {top.PressLabel} had no action)");
            }

            run.NextClick = now + 0.3f;
        }
        else if (Clickable(top.Primary) && now >= run.NextClick)
        {
            string label = UiButtons.Label(top.Primary);
            top.Primary.onClick.Invoke();
            run.Steps.Add($"pressed '{label}' on {top.Kind}" + (top.Title != null ? $" '{top.Title}'" : "") + (top.Page != null ? $" (page {top.Page})" : ""));
            run.NextClick = now + 0.3f; // let the page change before looking again
        }

        if (run.Steps.Count > pressedBefore)
        {
            run.ScanCache = null; // something was pressed: look again from scratch
        }

        if (now >= run.Deadline)
        {
            run.Result = Finish(run, false,
                top != null ? "timed out waiting for " + top.Kind : !ScreenFader.IsFadedIn ? "timed out waiting for the screen to fade in" : "toasts still showing", top);
        }
    }

    private static string Choose(Blocker blocker, string choose, AdvanceRun run)
    {
        if (blocker.PickItem != null)
        {
            return blocker.PickItem(choose, run);
        }

        if (blocker.Answers != null && blocker.Answers.TryGetValue(choose.ToLowerInvariant(), out Action answer))
        {
            answer();
            return $"answered {choose} on {blocker.Kind}";
        }

        List<Button> matches = blocker.Buttons.Where(b => string.Equals(UiButtons.Label(b), choose, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0)
        {
            matches = blocker.Buttons.Where(b => UiButtons.Label(b).IndexOf(choose, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        }

        if (matches.Count != 1)
        {
            throw new InvalidOperationException($"'{choose}' matches {matches.Count} buttons on {blocker.Kind}: " +
                                                string.Join(", ", blocker.Buttons.Select(b => $"'{UiButtons.Label(b)}'")) +
                                                (blocker.Answers != null ? "; answers: " + string.Join(", ", blocker.Answers.Keys) : ""));
        }

        if (!Clickable(matches[0]))
        {
            throw new InvalidOperationException($"'{UiButtons.Label(matches[0])}' is not clickable");
        }

        matches[0].onClick.Invoke();
        return $"pressed '{UiButtons.Label(matches[0])}' on {blocker.Kind} (chosen)";
    }

    private static object Finish(AdvanceRun run, bool done, string stoppedBecause, Blocker top) => new
    {
        done,
        stoppedBecause,
        steps = run.Steps,
        blockedBy = Describe(top),
        gameState = StateChain().LastOrDefault()?.DebugName,
        screenFader = ScreenFader.Status.ToString(),
        dialogueOpen = Object.FindObjectsOfType<DialoguePanel>().Any(p => p.isActiveAndEnabled),
        // false with nothing modal in the way: a game screen (tool wheel, inventory...), a cutscene or dialogue holds the player
        playerCanMove = PlayerManager.TryGetActivePlayer(out TotS.Player player) && player != null && player.Movement.MovementAllowed(),
        toastsTicking = ToastsTicking(),
    };
}

/// <summary>
/// The game's own "Skip tutorials" setting (Lorebook → Settings → Gameplay): <c>Tutorials.Skip</c>. It is per save:
/// written into every save made while it is on and read back from the save on load. <c>sticky</c> re-applies it after
/// each load (a postfix on the tutorial manager's save reads) until it is set again or the game quits.
/// </summary>
[HarmonyPatch]
internal static class TutorialSwitch
{
    private static bool? s_Sticky;

    private static Tutorials Tutorials() =>
        Singleton<TutorialManager>.TryGetInstance(out TutorialManager manager) ? manager.Tutorials : null;

    public static object Describe()
    {
        Tutorials tutorials = Tutorials();
        if (tutorials == null)
        {
            return null;
        }

        return new
        {
            skipping = tutorials.IsSkippingTutorials,
            sticky = s_Sticky,
            activeTutorials = tutorials.Active.Count,
            stepsSeen = tutorials.All.Sum(t => t.Steps.Count(s => s.HasBeenSeen)),
        };
    }

    public static object Set(HttpRequest request)
    {
        if (!request.Has("skip"))
        {
            throw new ApiException(400, "give {skip: true|false}");
        }

        bool skip = request.Bool("skip", true);
        Tutorials tutorials = Tutorials() ?? throw new ApiException(409, "the tutorial manager is not up yet");
        if (Singleton<TotsSystemGameStates>.TryGetInstance(out TotsSystemGameStates states) && states.Current != TotsSystemGameStates.RunningState.InWorld)
        {
            throw new ApiException(409, $"load a world first (state: {State.SystemState()}): loading a save sets the switch from that save");
        }

        tutorials.Skip(skip);
        s_Sticky = request.Bool("sticky", false) ? skip : null;
        return new
        {
            skipping = tutorials.IsSkippingTutorials,
            sticky = s_Sticky,
            activeTutorials = tutorials.Active.Count,
            note = "written into the next save (autosave or checkpoint) and read back from it on load. Steps marked 'ignore skip' still show",
        };
    }

    [HarmonyPatch(typeof(TutorialManager), nameof(TutorialManager.ReadSaveGame))]
    [HarmonyPatch(typeof(TutorialManager), nameof(TutorialManager.ReadEmptySaveGame))]
    [HarmonyPostfix]
    private static void AfterRead(TutorialManager __instance)
    {
        if (s_Sticky is bool skip && __instance.Tutorials != null && __instance.Tutorials.IsSkippingTutorials != skip)
        {
            __instance.Tutorials.Skip(skip);
            ControlPlugin.Log.LogInfo($"Tutorials: re-applied skip={skip} after a save was read (sticky)");
        }
    }
}
