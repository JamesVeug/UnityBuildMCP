using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TotS;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// A job that runs one coroutine per request and is polled with GET (the decorate and shared-meal jobs). Exceptions,
/// <see cref="ApiException"/> included, and the deadline end it as a failure; cutscenes do not count against the deadline.
/// </summary>
internal abstract class JobBase : MonoBehaviour
{
    protected bool m_Running;
    protected string m_Mode;
    protected string m_Phase = "idle";
    protected string m_Error;
    protected string m_Outcome;
    protected float m_Start;
    protected float m_End;
    protected float m_Deadline;
    private Coroutine m_Routine;
    protected readonly List<string> m_Steps = new();
    protected readonly List<object> m_Results = new();
    protected HttpRequest m_Request = new();

    internal bool IsRunning => m_Running;

    protected abstract string JobName { get; }

    protected abstract string[] Modes { get; }

    protected abstract IEnumerator Body(string mode);

    /// <summary>Let go of whatever the job holds (pad buttons, walks, aims).</summary>
    protected virtual void Cleanup()
    {
    }

    protected virtual object Extra() => null;

    protected float Now => Time.realtimeSinceStartup;

    internal void Step(string text) => m_Steps.Add($"{Now - m_Start:0.0}s {text}");

    public object Begin(string mode, HttpRequest request, float defaultTimeout = 120f)
    {
        if (m_Running)
        {
            throw new ApiException(409, $"the {JobName} job is already running ({m_Mode}): stop it first");
        }

        if (!Modes.Contains(mode))
        {
            throw new ApiException(400, $"mode: {string.Join(", ", Modes)}");
        }

        if (!PlayerManager.TryGetActivePlayer(out Player player) || player == null)
        {
            throw new ApiException(409, "no active player: load a world first");
        }

        m_Mode = mode;
        m_Request = request ?? new HttpRequest();
        m_Running = true;
        m_Phase = "running";
        m_Error = null;
        m_Outcome = null;
        m_Steps.Clear();
        m_Results.Clear();
        m_Start = Now;
        m_Deadline = m_Start + Mathf.Clamp(m_Request.Float("timeout", defaultTimeout), 5f, 1800f);
        m_Routine = StartCoroutine(Guard(Body(mode)));
        return Summary();
    }

    public object Stop()
    {
        if (m_Running)
        {
            Finish(null, "stopped by request");
        }

        return Summary();
    }

    private void Finish(string outcome, string error = null)
    {
        m_Running = false;
        m_End = Now;
        m_Outcome = outcome ?? m_Outcome;
        m_Error = error;
        m_Phase = error == null ? "done" : "failed";
        Step(error == null ? outcome : "failed: " + error);
        if (m_Routine != null)
        {
            StopCoroutine(m_Routine);
            m_Routine = null;
        }

        try
        {
            Cleanup();
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogWarning($"{JobName} job cleanup: {e.Message}");
        }
    }

    private IEnumerator Guard(IEnumerator body)
    {
        Stack<IEnumerator> stack = new();
        stack.Push(body);
        while (stack.Count > 0 && m_Running)
        {
            if (Now > m_Deadline && !Cutscenes.HoldsPlayer())
            {
                Finish(null, $"timed out after {Now - m_Start:0} s");
                yield break;
            }

            if (Cutscenes.HoldsPlayer())
            {
                m_Deadline += Time.unscaledDeltaTime;
            }

            IEnumerator top = stack.Peek();
            bool more;
            try
            {
                more = top.MoveNext();
            }
            catch (ApiException e)
            {
                Finish(null, e.Message);
                yield break;
            }
            catch (Exception e)
            {
                ControlPlugin.Log.LogError($"{JobName} job ({m_Mode}): {e.GetType().FullName}: {e.Message}{Environment.NewLine}{e.StackTrace}");
                string where = string.IsNullOrEmpty(e.StackTrace) ? "" : " at " + e.StackTrace.Split('\n')[0].Trim();
                Finish(null, e.GetType().Name + ": " + e.Message + where);
                yield break;
            }

            if (!more)
            {
                stack.Pop();
                continue;
            }

            if (top.Current is IEnumerator nested)
            {
                stack.Push(nested);
                continue;
            }

            yield return top.Current;
        }

        if (m_Running)
        {
            Finish(m_Outcome ?? "done");
        }
    }

    protected static Player Player() => PlayerManager.TryGetActivePlayer(out Player p) && p != null ? p : throw new ApiException(409, "the player went away");

    protected IEnumerator Wait(float seconds)
    {
        float until = Now + seconds;
        while (Now < until)
        {
            yield return null;
        }
    }

    protected IEnumerator Frames(int frames)
    {
        int until = Time.frameCount + frames;
        while (Time.frameCount < until)
        {
            yield return null;
        }
    }

    /// <summary>Wait until <paramref name="condition"/> holds or <paramref name="seconds"/> pass; read <see cref="m_WaitOk"/> after.</summary>
    protected IEnumerator WaitFor(Func<bool> condition, float seconds)
    {
        float until = Now + seconds;
        m_WaitOk = Safe(condition);
        while (!m_WaitOk && Now < until)
        {
            yield return null;
            m_WaitOk = Safe(condition);
        }
    }

    protected bool m_WaitOk;

    private static bool Safe(Func<bool> condition)
    {
        try
        {
            return condition();
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Cheap enough for every frame: a tutorial or other modal holds the game (Modals.Scan is far too slow per frame).</summary>
    internal static bool Blocked() =>
        Time.timeScale == 0f || Modals.StateChain().Any(s => s.DebugName is "ModalUI" or "Tutorial" or "Reward");

    /// <summary>
    /// Gets past tutorials and other modals the way modal_advance does (the screen's own primary button, or the input a
    /// prompt waits for); a real decision stops the job. {modals: stop} stops at any.
    /// </summary>
    protected IEnumerator ClearModals(float timeout = 20f)
    {
        float until = Now + timeout;
        float settle = -1f;
        while (Now < until)
        {
            if (!Blocked())
            {
                if (settle < 0f)
                {
                    settle = Now + 0.6f; // the next tutorial can open a moment after one closes
                }

                if (Now >= settle)
                {
                    yield break;
                }

                yield return null;
                continue;
            }

            settle = -1f;
            Modals.Blocker top = Modals.Scan().FirstOrDefault();
            string what = top == null ? "the game is paused" : top.Kind + (top.Title != null ? $" '{top.Title}'" : "") + (top.Text != null ? $" (\"{Short(top.Text)}\")" : "");
            if (m_Request.Str("modals") == "stop")
            {
                throw new ApiException(409, $"{what} is in the way ({{modals: stop}}): answer it (modal_advance), then try again");
            }

            if (top != null && top.Choice)
            {
                throw new ApiException(409, $"{what} needs a decision: answer it (modal_advance {{choose}} or modal_answer), then try again");
            }

            if (top != null && top.Primary != null && Modals.Clickable(top.Primary))
            {
                Step($"pressed '{UiButtons.Label(top.Primary)}' on {what}");
                top.Primary.onClick.Invoke();
            }
            else if (top != null && top.Primary == null && top.Press != null && (top.PressReady == null || top.PressReady()))
            {
                Step($"performed {top.PressLabel} on {what}");
                top.Press();
            }

            yield return Wait(0.4f);
        }

        if (Blocked())
        {
            throw new ApiException(409, "a modal stayed in the way for 20 s (GET /modal)");
        }
    }

    /// <summary>
    /// Press a UI button as A on it does: select it through the EventSystem, then its onClick. Some of the game's handlers
    /// throw after doing their work (the shared-meal start prompt's confirm): that is noted, not a failure.
    /// </summary>
    protected IEnumerator Press(UnityEngine.UI.Button button, string what)
    {
        UnityEngine.EventSystems.EventSystem.current?.SetSelectedGameObject(button.gameObject);
        yield return Frames(2);
        try
        {
            button.onClick.Invoke();
        }
        catch (Exception e)
        {
            Step($"the game's handler for {what} threw {e.GetType().Name} ({e.Message}) after the press");
            ControlPlugin.Log.LogWarning($"{JobName} job: the game's handler for {what} threw: {e}");
        }
    }

    internal static string Short(string text, int max = 120)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        text = text.Replace("\n", " ").Trim();
        return text.Length <= max ? text : text.Substring(0, max) + "…";
    }

    public object Summary() => new
    {
        running = m_Running,
        mode = m_Mode,
        phase = m_Phase,
        outcome = m_Outcome,
        error = m_Error,
        elapsed = m_Phase == "idle" ? 0f : Json.R((m_Running ? Now : m_End) - m_Start),
        results = m_Results.ToList(),
        extra = Extra(),
        steps = m_Steps.ToList(),
    };
}
