using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using DiskCardGame;
using HarmonyLib;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// What the game says. Every line is kept for the answers' `said`. Lines are not shown (<see cref="SilentDialogue"/>) unless
/// the config says so; a shown one that waits for a click is clicked away by itself.
/// </summary>
[HarmonyPatch(typeof(TextDisplayer), nameof(TextDisplayer.ShowMessage))]
internal static class Dialogue
{
    public sealed class Line
    {
        public int id;
        public string text;
    }

    private const int Kept = 200;

    private static readonly List<Line> s_Lines = new();
    private static float s_ShownAt;

    /// <summary>Real seconds a line that waits for a click stays up before the harness clicks it away.</summary>
    public static float ReadSeconds = 0.6f;

    public static bool AutoAdvance = true;

    /// <summary>Config Dialogue / Show: lines appear in the game, with their voices and the time they take.</summary>
    public static bool Shown { get; private set; }

    public static int LastId { get; private set; }

    /// <summary>A line is up that waits for a click.</summary>
    public static bool WaitingForClick
    {
        get
        {
            TextDisplayer displayer = Singleton<TextDisplayer>.Instance;
            return displayer != null && displayer.Displaying && displayer.CurrentAdvanceMode == TextDisplayer.MessageAdvanceMode.Input &&
                   Singleton<InteractionCursor>.Instance != null && Singleton<InteractionCursor>.Instance.InteractionDisabled;
        }
    }

    public static void Configure(ConfigFile config) => Shown = config.Bind("Dialogue", "Show", false,
        "Show what the game says. Off: no lines, no voices and no waiting for them; the tools still tell what was said.").Value;

    public static object[] Since(int id) => s_Lines.Where(l => l.id > id).Select(l => (object)l.text).ToArray();

    public static object[] Last(int count) => s_Lines.Skip(Mathf.Max(0, s_Lines.Count - count)).Cast<object>().ToArray();

    public static void Update()
    {
        if (AutoAdvance && WaitingForClick && Time.unscaledTime - s_ShownAt >= ReadSeconds)
        {
            // What the release of the mouse button does (TextDisplayer.ManagedUpdate)
            Singleton<TextDisplayer>.Instance.continuePressed = true;
        }
    }

    private static void Postfix(string __result)
    {
        s_ShownAt = Time.unscaledTime;
        Keep(__result);
    }

    /// <summary>A line as the game would show it, for those that are not.</summary>
    public static string Parse(string message, string[] variables) => DialogueParser.ParseDialogueCodes(Localization.Translate(message), variables);

    public static void Keep(string line)
    {
        string text = Words.Clean(line);
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        s_Lines.Add(new Line { id = ++LastId, text = text });
        if (s_Lines.Count > Kept)
        {
            s_Lines.RemoveAt(0);
        }
    }
}

/// <summary>
/// Dialogue without the lines: the game's sequences go straight on where they would wait for one. What else a line does stays:
/// it counts as said, moves Leshy's head, and leaves the cursor and the view as it would.
/// </summary>
[HarmonyPatch(typeof(TextDisplayer))]
internal static class SilentDialogue
{
    [HarmonyPrefix, HarmonyPatch(nameof(TextDisplayer.PlayDialogueEvent))]
    private static bool Event(TextDisplayer __instance, string eventId, TextDisplayer.MessageAdvanceMode advanceMode, string[] variableStrings, Action<DialogueEvent.Line> newLineCallback, ref IEnumerator __result)
    {
        if (Dialogue.Shown)
        {
            return true;
        }

        __result = Silent();
        return false;

        IEnumerator Silent()
        {
            DialogueEvent dialogue = DialogueDataUtil.Data.GetEvent(eventId);
            if (dialogue == null)
            {
                yield break;
            }

            __instance.startOfDialogueLines?.Invoke();
            foreach (DialogueEvent.Line line in dialogue.GetLines(DialogueEventsData.GetEventRepeatCount(eventId) - 1))
            {
                newLineCallback?.Invoke(line);
                __instance.newDialogueEventLine?.Invoke(line);
                __instance.ParseSpecialInstruction(line.specialInstruction);
                Dialogue.Keep(Dialogue.Parse(line.text, variableStrings));
            }

            __instance.endOfDialogueLines?.Invoke();
            DialogueEventsData.MarkEventPlayed(eventId);
            if (advanceMode == TextDisplayer.MessageAdvanceMode.Input)
            {
                Release();
            }
        }
    }

    [HarmonyPrefix, HarmonyPatch(nameof(TextDisplayer.ShowUntilInput))]
    private static bool UntilInput(string message, string[] variableStrings, ref IEnumerator __result)
    {
        if (Dialogue.Shown)
        {
            return true;
        }

        __result = Silent();
        return false;

        IEnumerator Silent()
        {
            string line = Dialogue.Parse(message, variableStrings);
            if (!string.IsNullOrEmpty(line))
            {
                Dialogue.Keep(line);
                Release();
            }

            yield break;
        }
    }

    [HarmonyPrefix, HarmonyPatch(nameof(TextDisplayer.ShowThenClear))]
    private static bool ThenClear(string message, string[] variableStrings, ref IEnumerator __result)
    {
        if (Dialogue.Shown)
        {
            return true;
        }

        __result = Silent();
        return false;

        IEnumerator Silent()
        {
            Dialogue.Keep(Dialogue.Parse(message, variableStrings));
            yield break;
        }
    }

    /// <summary>The line is kept by <see cref="Dialogue"/>'s postfix, which runs all the same.</summary>
    [HarmonyPrefix, HarmonyPatch(nameof(TextDisplayer.ShowMessage))]
    private static bool Message(string message, string[] variableStrings, ref string __result)
    {
        if (Dialogue.Shown)
        {
            return true;
        }

        __result = Dialogue.Parse(message, variableStrings);
        return false;
    }

    /// <summary>What the end of a line that waited for a click leaves behind (TextDisplayer.ShowUntilInput): sequences count on it.</summary>
    private static void Release()
    {
        Singleton<InteractionCursor>.Instance.InteractionDisabled = false;
        Singleton<ViewManager>.Instance.OffsetFOV(0f, 0.15f);
        Singleton<UIManager>.Instance.Effects.GetEffect<EyelidMaskEffect>().SetIntensity(0f, 0.15f);
    }
}
