using System.Collections.Generic;
using System.Linq;
using DiskCardGame;
using HarmonyLib;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>What the game says: every line shown is kept, and one that waits for a click is clicked away by itself.</summary>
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
        string text = Words.Clean(__result);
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
