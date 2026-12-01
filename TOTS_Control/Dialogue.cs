using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using TotS;
using TotS.Speech;
using UnityEngine.EventSystems;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// Reads the open dialogue from the game's <see cref="DialoguePanel"/> and advances it by pressing
/// <c>DialogueUI/Continue</c>, the button a player presses. The panel's own rules apply: the first press while a
/// line is typing finishes the line; after that the game waits about half a second before it accepts the next
/// press; with choices on screen, the press answers with the selected one.
/// A dialogue node with no text is a <b>blank step</b>: the panel keeps showing the previous line (or nothing), with the
/// new node's choices or hidden continue response, or none while the game moves on by itself (a scene change).
/// Gifting, trading and cost choices replace the panel with their own screen (<see cref="HandIns"/>).
/// </summary>
[HarmonyPatch]
internal static class Dialogue
{
    /// <summary>The last node the game put on the panel (DialoguePanel.InitDialogue).</summary>
    private sealed class Node
    {
        public int Seq;
        public int Frame;
        public string Speaker;
        public string Text;
        public bool PlayerSpeaking;
        public int Responses;
    }

    private static Node s_Last;
    private static int s_Seq;

    [HarmonyPatch(typeof(DialoguePanel), nameof(DialoguePanel.InitDialogue))]
    private static class InitDialoguePatch
    {
        private static void Postfix(string speakerName, string localizedText, bool playerSpeaking, List<TotS.Speech.DialogueManager.IDialogueResponse> responses, bool __result)
        {
            if (!__result)
            {
                return; // the same responses again: the game changed nothing
            }

            s_Last = new Node
            {
                Seq = ++s_Seq,
                Frame = UnityEngine.Time.frameCount,
                Speaker = speakerName,
                Text = Clean(localizedText),
                PlayerSpeaking = playerSpeaking,
                Responses = responses?.Count ?? 0,
            };
        }
    }

    /// <summary>Whether the game's last node had no text: the panel still shows what came before.</summary>
    private static bool Blank() => s_Last != null && string.IsNullOrEmpty(s_Last.Text);

    private static string Mode()
    {
        DialogueUIScreen screen = HandIns.Screen();
        return screen != null ? screen.CurrentMode.ToString() : null;
    }
    private static DialoguePanel Panel() => Object.FindObjectsOfType<DialoguePanel>().FirstOrDefault(p => p.isActiveAndEnabled);

    private static string GameState() =>
        Singleton<GameStateManager>.TryGetInstance(out GameStateManager m) ? m.CurrentState?.DebugName : null;

    private static string Clean(string text) => text == null ? null : Regex.Replace(text, "<.*?>", string.Empty).Trim();

    /// <summary>The choices shown to the player, in screen order (the hidden "continue" response is not one).</summary>
    private static List<DialogueResponseUI> Choices(DialoguePanel panel) =>
        panel.m_Responses.Where(r => r != null && r.ResponseType != TotS.Speech.DialogueManager.ResponseType.Empty).ToList();

    private static bool Typing(DialoguePanel panel) =>
        (panel.m_DialogueBoxUI != null && panel.m_DialogueBoxUI.TypewriterPlaying) ||
        (panel.m_PlayerDialogueBoxUI != null && panel.m_PlayerDialogueBoxUI.TypewriterPlaying);

    /// <summary>
    /// Whether a Continue press now advances (or, with a choice, answers), by the rules of
    /// <see cref="DialoguePanel.OnContinue"/>: the line has finished typing, the panel's post-line delay is over, and
    /// there is a hidden "continue" response or choices on screen. canProceed alone is not enough: it stays true from
    /// the previous line for half a second after a new line has typed, while the game holds the choices back.
    /// </summary>
    private static bool Ready(DialoguePanel panel, List<DialogueResponseUI> choices) =>
        !Typing(panel) && panel.m_CanProceed && (panel.m_EmptyResponse != null || (panel.m_ResponsesEnabled && choices.Count > 0));

    public static object Describe()
    {
        DialoguePanel panel = Panel();
        if (panel == null)
        {
            // A gifting, trading or cost-choice screen replaces the panel (the game state stays Dialogue). Otherwise still
            // "Dialogue" while a scripted scene runs between two dialogues (a walk, a warp): more lines may follow
            object handIn = HandIns.Describe();
            return new
            {
                open = false,
                mode = Mode(),
                step = handIn != null ? "handIn" : null,
                handIn,
                gameState = GameState(),
                // The dialogue ended into a shop screen (state BuySell): GET /shop
                shop = Shops.Brief(),
                node = s_Seq,
            };
        }

        DialogueBoxUI box = panel.m_DialogueBoxUI;
        DialogueBoxUI player = panel.m_PlayerDialogueBoxUI;
        List<DialogueResponseUI> choices = Choices(panel);
        bool blank = Blank();
        bool typing = Typing(panel);
        bool choicesShown = panel.m_ResponsesEnabled && choices.Count > 0;
        string shown = box != null ? Clean(box.DialogueText) : null;

        return new
        {
            open = true,
            mode = Mode(),
            // typing, choices, line, or blank: a node with no text (the box keeps the line before it, if any)
            step = typing ? "typing" : choicesShown ? "choices" : blank ? "blank" : "line",
            blank,
            blankNote = blank
                ? (panel.m_EmptyResponse != null || choicesShown
                    ? "a blank step: the game's node has no line; the box still shows the one before it. Continue (or a choice) moves on as usual"
                    : "a blank step with nothing to press: the game moves on by itself (a scene change or a scripted walk); wait")
                : null,
            speaker = box != null ? Clean(box.SpeakerNameText) : null,
            text = blank && !choicesShown ? null : shown,
            stillShown = blank ? shown : null,
            playerLine = player != null ? Clean(player.DialogueText) : null,
            typing,
            ready = Ready(panel, choices),
            // Between lines: the last answer was taken and the next line has not arrived yet
            pending = panel.m_Responses.Count == 0,
            canProceed = panel.m_CanProceed,
            choicesShown,
            choices = choices.Select((r, i) => new
            {
                index = i,
                text = Clean(r.Response),
                type = r.ResponseType.ToString(),
                selected = r == panel.m_SelectedResponse,
                // The exit response: DialogueUI/Back (dialogue_leave) answers with it
                exit = r == panel.m_ExitResponse ? true : (bool?)null,
                // A shop choice (the NPC is working their shop): Buy or Sell opens the shop screen (state BuySell)
                shop = Shops.ShopPage(r),
            }),
            canLeave = panel.m_ResponsesEnabled && panel.m_ExitResponse != null,
            monologue = panel.IsMonologue,
            // Moves with every node the game puts on the panel, blank ones too
            node = s_Seq,
        };
    }

    public static object Continue(HttpRequest request)
    {
        DialoguePanel panel = Panel() ?? throw new ApiException(409, HandIns.Kind(HandIns.Screen()) is { } kind
            ? $"no line is open: the {kind} screen is (GET /dialogue; answer it with /dialogue/give, /dialogue/trade or /dialogue/cancel)"
            : "no dialogue is open");
        bool typing = Typing(panel);
        List<DialogueResponseUI> choices = Choices(panel);
        bool hasChoice = request.Has("choice");

        string chosen = null;
        if (typing)
        {
            if (hasChoice)
            {
                throw new ApiException(409, "the line is still typing, so the choices are not on screen yet; continue without a choice to finish the line, then retry");
            }
        }
        else if (!hasChoice && choices.Count > 0)
        {
            throw new ApiException(409, "this line has choices: give {choice} (0-based index or part of the text): " +
                                        string.Join(" | ", choices.Select((r, i) => $"{i}: {Clean(r.Response)}")));
        }
        else if (Blank() && panel.m_EmptyResponse == null && choices.Count == 0)
        {
            throw new ApiException(409, "a blank step with nothing to press: the game moves on by itself (a scene change or a scripted walk); wait and read GET /dialogue again");
        }
        else if (!Ready(panel, choices))
        {
            throw new ApiException(409, "the dialogue is not ready for the next press yet (the game waits about half a second after a line); retry shortly");
        }
        else if (hasChoice)
        {
            DialogueResponseUI response = FindChoice(choices, request.Str("choice"));
            if (response.Button != null && EventSystem.current != null)
            {
                EventSystem.current.SetSelectedGameObject(response.Button.gameObject);
            }

            response.OnSelect();
            chosen = Clean(response.Response);
        }

        InputPress.NextFrame(InputPress.Actions().DialogueUI.Continue);
        return new
        {
            pressing = "DialogueUI/Continue",
            effect = typing ? "finishes the line being typed" : chosen != null ? $"answers '{chosen}'" : "advances",
            note = "the press lands next frame; GET /dialogue shows the result",
        };
    }

    /// <summary>
    /// POST /dialogue/leave: press DialogueUI/Back, which answers with the line's exit response ("Goodbye", "Not now")
    /// when it has one and the choices are on screen (DialoguePanel.OnBack).
    /// </summary>
    public static object Leave(HttpRequest request)
    {
        DialoguePanel panel = Panel() ?? throw new ApiException(409, HandIns.Kind(HandIns.Screen()) is { } kind
            ? $"no line is open: the {kind} screen is; /dialogue/cancel backs out of it"
            : "no dialogue is open");
        List<DialogueResponseUI> choices = Choices(panel);
        if (Typing(panel))
        {
            throw new ApiException(409, "the line is still typing; the choices are not on screen yet (continue once to finish it)");
        }

        if (panel.m_ExitResponse == null)
        {
            throw new ApiException(409, "this line has no exit response, so Back does nothing" +
                                        (choices.Count > 0 ? ": answer a choice: " + string.Join(" | ", choices.Select((r, i) => $"{i}: {Clean(r.Response)}")) : ": continue instead"));
        }

        if (!panel.m_ResponsesEnabled)
        {
            throw new ApiException(409, "the choices are not on screen yet (the game holds them back about half a second after a line); retry shortly");
        }

        string exit = Clean(panel.m_ExitResponse.Response);
        InputPress.NextFrame(InputPress.Actions().DialogueUI.Back);
        return new
        {
            pressing = "DialogueUI/Back",
            effect = $"answers with the exit response '{exit}'",
            note = "the press lands next frame; GET /dialogue shows the result",
        };
    }

    private static DialogueResponseUI FindChoice(List<DialogueResponseUI> choices, string choice)
    {
        if (choices.Count == 0)
        {
            throw new ApiException(409, "this line has no choices; continue without one");
        }

        if (int.TryParse(choice, out int index))
        {
            if (index < 0 || index >= choices.Count)
            {
                throw new ApiException(400, $"choice {index} is out of range: there are {choices.Count} (0-based)");
            }

            return choices[index];
        }

        List<DialogueResponseUI> matches = choices.Where(r => Clean(r.Response).IndexOf(choice, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        if (matches.Count != 1)
        {
            string all = string.Join(" | ", choices.Select((r, i) => $"{i}: {Clean(r.Response)}"));
            throw new ApiException(matches.Count == 0 ? 404 : 409, $"'{choice}' matches {matches.Count} choices; give an index or more of the text. Choices: {all}");
        }

        return matches[0];
    }
}
