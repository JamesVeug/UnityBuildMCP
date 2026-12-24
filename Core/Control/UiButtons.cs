using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

// Inside the namespace, so that it wins over a type of the game that is also called Button and has no namespace
using Button = UnityEngine.UI.Button;

/// <summary>
/// Unity UI buttons found by their label or hierarchy path and clicked through their own <c>onClick</c>, as a player's click
/// would. A label is read from a TextMeshPro text under the button when the game has TextMeshPro (found by reflection, so the
/// core needs no reference to it), else from a UI <see cref="Text"/>. Routes: <c>GET /ui/buttons</c>, <c>POST /ui/click</c>.
/// </summary>
public static class UiButtons
{
    private static readonly Type s_TmpText = Type.GetType("TMPro.TMP_Text, Unity.TextMeshPro", false);
    private static readonly PropertyInfo s_TmpTextValue = s_TmpText?.GetProperty("text");

    /// <summary>The button's label, "" when it has none (an icon), "(gone)" when it was destroyed.</summary>
    public static string Label(Button button)
    {
        if (button == null)
        {
            return "(gone)"; // destroyed: its screen closed
        }

        if (s_TmpText != null)
        {
            Component tmp = button.GetComponentInChildren(s_TmpText);
            if (tmp != null && s_TmpTextValue.GetValue(tmp) is string value && !string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        Text text = button.GetComponentInChildren<Text>();
        return text != null ? text.text.Trim() : "";
    }

    /// <summary>Every active button with its label, whether it is interactable, and its hierarchy path.</summary>
    public static object List() => List(null);

    /// <summary>The active buttons whose label or path contains <paramref name="filter"/> (all when null).</summary>
    public static object List(string filter)
    {
        return Object.FindObjectsOfType<Button>()
            .Where(b => b.isActiveAndEnabled)
            .Select(b => new { label = Label(b), interactable = b.IsInteractable(), path = Json.Path(b.transform) })
            .Where(b => filter == null || b.label.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 || b.path.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
            .OrderBy(b => b.path)
            .ToList();
    }

    /// <summary>The one active button the request names, or null with the reason. Several matches is final: waiting will not help.</summary>
    private static Button FindButton(HttpRequest request, out string problem, out bool final)
    {
        Button[] buttons = Object.FindObjectsOfType<Button>().Where(b => b.isActiveAndEnabled).ToArray();
        Button[] matches;
        string path = request.Str("path");
        if (path != null)
        {
            matches = buttons.Where(b => Json.Path(b.transform) == path).ToArray();
        }
        else
        {
            string text = request.Str("text") ?? throw new ApiException(400, "give {text} or {path}");
            matches = buttons.Where(b => string.Equals(Label(b), text, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0)
            {
                matches = buttons.Where(b => Label(b).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
            }
        }

        final = matches.Length > 1;
        problem = matches.Length == 0 ? "no active button matches; see /ui/buttons" :
            matches.Length > 1 ? "several buttons match: " + string.Join(", ", matches.Select(b => $"'{Label(b)}' at {Json.Path(b.transform)}")) + ". Use {path}" : null;
        return matches.Length == 1 ? matches[0] : null;
    }

    /// <summary>POST /ui/click: clicks the named button as soon as it exists and is interactable, checking every frame up to the timeout.</summary>
    public static IEnumerator ClickWhenReady(HttpRequest request, Action<HttpResponse> respond)
    {
        bool force = request.Bool("force", false);
        float timeout = Mathf.Clamp(request.Float("timeout", 10f), 0f, 25f);
        float start = Time.realtimeSinceStartup;

        while (true)
        {
            Button button = null;
            string problem = null;
            bool final = false;
            HttpResponse answer = null;
            try
            {
                button = FindButton(request, out problem, out final);
                if (button != null && !button.IsInteractable() && !force)
                {
                    problem = $"'{Label(button)}' is not interactable (locked for a moment, or the menu is still animating in)";
                }
                else if (button != null)
                {
                    string label = Label(button);
                    string path = Json.Path(button.transform);
                    button.onClick.Invoke();
                    answer = HttpResponse.Json(new { clicked = label, path, waited = Json.R(Time.realtimeSinceStartup - start) });
                }
            }
            catch (ApiException e)
            {
                answer = HttpResponse.Error(e.Status, e.Message);
            }
            catch (Exception e)
            {
                ControlPlugin.Log.LogError(e);
                answer = HttpResponse.Error(500, e.Message);
            }

            if (answer == null && (final || Time.realtimeSinceStartup - start >= timeout))
            {
                answer = HttpResponse.Error(button == null && !final ? 404 : 409, problem + (final ? "" : $" (waited {timeout:0.#} s)"));
            }

            if (answer != null)
            {
                respond(answer);
                yield break;
            }

            yield return null;
        }
    }
}
