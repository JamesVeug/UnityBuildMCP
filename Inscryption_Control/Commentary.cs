using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;

namespace UnityMcp.Control;

/// <summary>
/// The panel at the edge of the screen that tells whoever watches what the one playing plans and thinks: the plan on top, the
/// last thoughts below it, the newest at the bottom, and "Thinking…" while the game waits for the next move. It only shows
/// text. It takes no clicks and knows nothing of the game.
/// </summary>
internal static class Commentary
{
    private const int MaxPlan = 300;
    private const int MaxPlanLines = 6;
    private const int MaxThought = 240;

    /// <summary>Thoughts on the panel at most; fewer when they are long.</summary>
    private const int Shown = 4;

    // For a screen 1080 high; the canvas scales with the height. The game's lines run across the top, two rows at most, the
    // scales stand on the left, and the items hang on the right from the middle down: this is the room between them
    private const float Width = 390f;
    private const float Top = 150f;
    private const float MaxHeight = 460f;
    private const float Margin = 18f;

    // In the menu the decks and the challenges fill the upper part: there the panel stands at the bottom, over the footer
    private const float MenuBottom = 145f;
    private const float MenuMaxHeight = 340f;

    private const float MaxPause = 10f;
    private const float SecondsPerLetter = 0.025f;

    /// <summary>Real seconds after which nobody is taken to be thinking any more: the one playing stopped without a word.</summary>
    private const float MaxThinking = 600f;

    private static readonly Color Back = new(0.05f, 0.04f, 0.03f, 0.82f);
    private static readonly Color Accent = new(0.88f, 0.55f, 0.24f);
    private static readonly Color Bright = new(0.96f, 0.92f, 0.83f);
    private static readonly Color Dim = new(0.96f, 0.92f, 0.83f, 0.55f);

    private static readonly List<string> s_Thoughts = new();
    private static string s_Plan = "";
    private static ConfigEntry<KeyCode> s_Key;
    private static float s_Pause;
    private static float s_ReadUntil;
    private static bool s_Hidden;
    private static float? s_ThinkingSince;
    private static bool s_InMenu;

    private static Transform s_Host;
    private static RectTransform s_Panel;
    private static Text s_PlanTitle;
    private static Text s_PlanText;
    private static GameObject s_Line;
    private static readonly List<Text> s_ThoughtTexts = new();
    private static Text s_ThinkingText;

    private static bool Visible => !s_Hidden && (s_Plan.Length > 0 || s_Thoughts.Count > 0 || s_ThinkingSince != null);

    /// <summary>Real seconds left to read what was said last: the next move waits for them.</summary>
    public static float Reading => Visible ? Mathf.Max(0f, s_ReadUntil - Time.unscaledTime) : 0f;

    public static void Configure(ConfigFile config, Transform host)
    {
        s_Host = host;
        s_Key = config.Bind("Commentary", "Hide Key", KeyCode.F8, "Hides the commentary panel, and shows it again.");
        s_Pause = Mathf.Clamp(config.Bind("Commentary", "Reading Pause", 0f,
            $"Real seconds a move waits at most for a comment to be read; a short comment takes less. 0: moves never wait. Up to {MaxPause}.").Value, 0f, MaxPause);
    }

    public static void Update()
    {
        if (Input.GetKeyDown(s_Key.Value))
        {
            s_Hidden = !s_Hidden;
            Refresh();
        }

        if (s_ThinkingSince is { } since)
        {
            float seconds = Time.unscaledTime - since;
            if (seconds > MaxThinking)
            {
                Thinking(false);
            }
            else if (s_ThinkingText != null)
            {
                s_ThinkingText.text = Dots(seconds);
            }
        }
    }

    /// <summary>The game waits for the next move from now on (true), or one is being made: until then the panel says that somebody is at it.</summary>
    public static void Thinking(bool thinking)
    {
        if (thinking != s_ThinkingSince.HasValue)
        {
            s_ThinkingSince = thinking ? Time.unscaledTime : null;
            Refresh();
        }
    }

    /// <summary>Which of its two places the panel takes.</summary>
    public static void Place(bool inMenu)
    {
        if (inMenu != s_InMenu)
        {
            s_InMenu = inMenu;
            Refresh();
        }
    }

    /// <summary>They move, so nobody takes a still picture for a game that hangs.</summary>
    private static string Dots(float seconds) => "Thinking" + new string('.', 1 + (int)(seconds * 2f) % 3);

    /// <summary>Puts a plan or a thought on the panel, and answers with what is on it now.</summary>
    public static object Say(HttpRequest request)
    {
        float pause = request.Float("pause", s_Pause);
        if (!(pause >= 0f && pause <= MaxPause))
        {
            throw new ApiException(400, $"pause: 0 to {MaxPause} seconds");
        }

        s_Pause = pause;
        bool cut = false;
        int letters = 0;
        if (request.Has("plan"))
        {
            string[] lines = request.Str("plan").Split('\n').Select(OneLine).Where(l => l.Length > 0).ToArray();
            cut |= lines.Length > MaxPlanLines;
            s_Plan = Fit(string.Join("\n", lines.Take(MaxPlanLines)), MaxPlan, ref cut);
            letters += s_Plan.Length;
        }

        letters += Add(request.Str("thought", ""), ref cut);
        Show(letters);
        return new
        {
            plan = s_Plan,
            thoughts = s_Thoughts.ToArray(),
            pause = Json.R(s_Pause),
            note = Note(cut),
        };
    }

    /// <summary>A thought from inside a move of several steps. Returns what is to be said about it, or null.</summary>
    public static string Think(string thought)
    {
        bool cut = false;
        int letters = Add(thought, ref cut);
        Show(letters);
        return letters > 0 ? Note(cut) : null;
    }

    /// <summary>Returns how many letters there are to read.</summary>
    private static int Add(string text, ref bool cut)
    {
        string thought = OneLine(text ?? "");
        if (thought.Length == 0)
        {
            return 0;
        }

        thought = Fit(thought, MaxThought, ref cut);
        s_Thoughts.Add(thought);
        if (s_Thoughts.Count > Shown)
        {
            s_Thoughts.RemoveAt(0);
        }

        return thought.Length;
    }

    private static void Show(int letters)
    {
        if (letters > 0)
        {
            Video.Waits(false);
            s_ReadUntil = Time.unscaledTime + Mathf.Min(s_Pause, Mathf.Max(1f, letters * SecondsPerLetter));
        }

        Refresh();
    }

    private static string Note(bool cut) => s_Hidden ? $"the panel is hidden: someone pressed {s_Key.Value} in the game"
        : cut ? $"too long, the end was cut off: a plan has room for {MaxPlan} letters in {MaxPlanLines} lines, a thought for {MaxThought}"
        : null;

    /// <summary>A new run starts with an empty panel.</summary>
    public static void Clear()
    {
        s_Plan = "";
        s_Thoughts.Clear();
        s_ReadUntil = 0f;
        Refresh();
    }

    private static string OneLine(string text) => string.Join(" ", text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));

    private static string Fit(string text, int letters, ref bool cut)
    {
        if (text.Length <= letters)
        {
            return text;
        }

        cut = true;
        return text.Substring(0, letters - 1).TrimEnd() + "…";
    }

    // ---- the panel ----

    private static void Refresh()
    {
        if (s_Panel == null)
        {
            if (!Visible)
            {
                return;
            }

            Build();
        }

        s_Panel.gameObject.SetActive(Visible);
        if (!Visible)
        {
            return;
        }

        s_Panel.anchorMin = s_Panel.anchorMax = s_Panel.pivot = new Vector2(1f, s_InMenu ? 0f : 1f);
        s_Panel.anchoredPosition = new Vector2(-Margin, s_InMenu ? MenuBottom : -Top);
        bool plan = s_Plan.Length > 0;
        s_PlanTitle.gameObject.SetActive(plan);
        s_PlanText.gameObject.SetActive(plan);
        s_PlanText.text = s_Plan;
        s_Line.SetActive(plan && s_Thoughts.Count > 0);
        for (int i = 0; i < Shown; i++)
        {
            bool used = i < s_Thoughts.Count;
            bool newest = i == s_Thoughts.Count - 1;
            s_ThoughtTexts[i].gameObject.SetActive(used);
            s_ThoughtTexts[i].text = used ? s_Thoughts[i] : "";
            s_ThoughtTexts[i].color = newest ? Bright : Dim;
        }

        // Its room is kept while a move is made, so the panel does not jump
        s_ThinkingText.text = Dots(s_ThinkingSince is { } since ? Time.unscaledTime - since : 0f);
        s_ThinkingText.color = s_ThinkingSince != null ? Accent : Color.clear;

        // The oldest give way when there is no room; the plan and the newest always stay
        LayoutRebuilder.ForceRebuildLayoutImmediate(s_Panel);
        for (int i = 0; i < s_Thoughts.Count - 1 && s_Panel.rect.height > (s_InMenu ? MenuMaxHeight : MaxHeight); i++)
        {
            s_ThoughtTexts[i].gameObject.SetActive(false);
            LayoutRebuilder.ForceRebuildLayoutImmediate(s_Panel);
        }
    }

    private static void Build()
    {
        GameObject root = new("Commentary");
        root.hideFlags = HideFlags.HideAndDontSave;
        root.transform.SetParent(s_Host, false);
        Canvas canvas = root.AddComponent<Canvas>(); // no GraphicRaycaster: the panel is never in the way of a click
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 1000;
        CanvasScaler scaler = root.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 1f;

        Image back = Child<Image>("Panel", root.transform);
        back.color = Back;
        back.raycastTarget = false;
        s_Panel = back.rectTransform;
        s_Panel.sizeDelta = new Vector2(Width, 0f);
        VerticalLayoutGroup layout = back.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(18, 18, 14, 14);
        layout.spacing = 10f;
        layout.childControlWidth = layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        back.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        // Any letter a comment may hold: the game's own fonts have only those of its texts
        Font font = Font.CreateDynamicFontFromOSFont(new[] { "Georgia", "Times New Roman", "Arial" }, 22);
        s_PlanTitle = Line("Plan title", font, 16, Accent);
        s_PlanTitle.text = "PLAN";
        s_PlanTitle.fontStyle = FontStyle.Bold;
        s_PlanText = Line("Plan", font, 20, Bright);
        Image line = Child<Image>("Line", s_Panel);
        line.color = new Color(Accent.r, Accent.g, Accent.b, 0.6f);
        line.raycastTarget = false;
        line.gameObject.AddComponent<LayoutElement>().preferredHeight = 2f;
        s_Line = line.gameObject;
        for (int i = 0; i < Shown; i++)
        {
            s_ThoughtTexts.Add(Line($"Thought {i + 1}", font, 20, Dim));
        }

        s_ThinkingText = Line("Thinking", font, 18, Accent);
        s_ThinkingText.fontStyle = FontStyle.Italic;
    }

    private static Text Line(string name, Font font, int size, Color color)
    {
        Text text = Child<Text>(name, s_Panel);
        text.font = font;
        text.fontSize = size;
        text.color = color;
        text.supportRichText = false; // "attack < 2" is not markup
        text.raycastTarget = false;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        return text;
    }

    private static T Child<T>(string name, Transform parent) where T : Component
    {
        GameObject child = new(name);
        child.hideFlags = HideFlags.HideAndDontSave;
        child.transform.SetParent(parent, false);
        return child.AddComponent<T>();
    }
}
