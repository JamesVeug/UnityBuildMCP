using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite;
using Eremite.Controller;
using Eremite.Services;
using Eremite.View.HUD.SeasonConditions;
using Eremite.View.Popups;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// B-01: the open popups and what holds the game (the clock's locks, the input's locks, what the Back key would do),
/// and a popup closed through its own Back.
/// </summary>
internal static class Ui
{
    private static IServices App => (MainController.Instance as MainController)?.AppServices;

    private static readonly Regex Tags = new("<[^>]*>", RegexOptions.Compiled);

    /// <summary>
    /// Something on screen that waits for the player: a <see cref="Popup"/> (the popup service lists those), or one of the
    /// game's panels that behave as one without being one (the popup service never hears of them).
    /// </summary>
    private sealed class Window
    {
        public string Name;
        /// <summary>The object its show and hide switch.</summary>
        public GameObject Root;
        /// <summary>The popup or panel component, which the Back key's target may be.</summary>
        public Component Owner;
        public Func<bool> Shown;
        /// <summary>Clicking outside it, when that closes it.</summary>
        public Button Blend;
        public bool Tracked;
        public bool AutoPause;
        public string Note;
    }

    // ---- popups and panels ----

    private static bool Safe(Func<bool> test)
    {
        try
        {
            return test();
        }
        catch (Exception)
        {
            return false; // destroyed, or an override reads something gone
        }
    }

    private static Window FromPopup(Popup popup, bool tracked)
    {
        GameObject root = popup.GetMainParent();
        return new Window
        {
            Name = popup.GetType().Name,
            Root = root,
            Owner = popup,
            Shown = () => Safe(() => popup != null && popup.GetMainParent() != null && popup.GetMainParent().activeInHierarchy),
            Blend = popup.blendButton,
            Tracked = tracked,
            AutoPause = popup.autoPause,
        };
    }

    /// <summary>
    /// The forest mysteries shown as a new settlement opens (not a Popup). It also hides itself once the clock has been
    /// paused and then runs (SetUpAsync), so a settlement that starts paused keeps it until the player unpauses or closes it.
    /// </summary>
    private static Window FromPanel(SeasonEffectsInitialPanel panel) => new()
    {
        Name = nameof(SeasonEffectsInitialPanel),
        Root = panel.content,
        Owner = panel,
        // Hiding fades it out on the scaled clock first (AnimateHide), so while paused it stays drawn, no longer interactable
        Shown = () => Safe(() => panel != null && panel.content.activeInHierarchy && !panel.isHiding && panel.canvasGroup.interactable),
        Blend = panel.blendButton,
        AutoPause = false,
        Note = "the forest mysteries of a new settlement; not a Popup. It also goes by itself once the clock runs after a pause",
    };

    /// <summary>
    /// Every window on screen: the popup service's list top first, then any shown popup the list lacks (one that
    /// bypassed Show, or was shown before a scene load cleared the list), then the panels that act as popups.
    /// </summary>
    private static List<Window> Open()
    {
        List<Window> open = new();
        if (App == null)
        {
            return open;
        }

        List<Popup> tracked = App.PopupsService is PopupsService service ? service.activePopups.Where(p => p != null).ToList() : new List<Popup>();
        open.AddRange(tracked.Select(p => FromPopup(p, tracked: true)).Where(w => w.Shown()));
        open.AddRange(Resources.FindObjectsOfTypeAll<Popup>()
            .Where(p => p != null && p.gameObject.scene.IsValid() && !tracked.Contains(p))
            .Select(p => FromPopup(p, tracked: false))
            .Where(w => w.Shown())
            .OrderBy(w => w.Name, StringComparer.Ordinal));
        open.AddRange(Object.FindObjectsOfType<SeasonEffectsInitialPanel>()
            .Select(FromPanel)
            .Where(w => w.Shown()));
        return open;
    }

    private static string Clean(string text) => Tags.Replace(text ?? "", "").Trim();

    private static bool InsideButton(Component c, Transform root)
    {
        for (Transform t = c.transform; t != null && t != root.parent; t = t.parent)
        {
            if (t.GetComponent<Button>() != null)
            {
                return true;
            }
        }

        return false;
    }

    private static bool Named(Transform t, Transform root, params string[] parts)
    {
        for (; t != null && t != root; t = t.parent)
        {
            if (parts.Any(p => t.name.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Within(object backable, Window window) =>
        ReferenceEquals(backable, window.Owner) ||
        (backable is Component c && c != null && (c.transform.IsChildOf(window.Root.transform) || c.transform.IsChildOf(window.Owner.transform)));

    /// <summary>
    /// What the game would run as this window's Back, or null: the Back key's own target when it is in the window,
    /// the popup's IBackable, a back button in it, or its clickable blend.
    /// </summary>
    private static (string how, Action run) BackOf(Window window)
    {
        if (App?.BackableService is BackableService backables && backables.list.Count > 0)
        {
            IBackable last = backables.list.Last();
            if (Within(last, window))
            {
                return ($"Back key ({Owner(last)})", last.Back);
            }
        }

        if (window.Owner is IBackable backable)
        {
            return ("its Back", backable.Back);
        }

        BackableButton button = window.Root.GetComponentsInChildren<BackableButton>(false)
            .FirstOrDefault(b => b.isActiveAndEnabled && b.button != null && b.button.gameObject.activeInHierarchy && b.button.interactable);
        if (button != null)
        {
            return ($"its back button ({Owner(button)})", button.Back);
        }

        if (window.Blend != null && window.Blend.isActiveAndEnabled && window.Blend.interactable)
        {
            return ("a click outside it (its blend)", window.Blend.onClick.Invoke);
        }

        return (null, null);
    }

    private static int Depth(Transform t, Transform root)
    {
        int depth = 0;
        for (; t != null && t != root; t = t.parent)
        {
            depth++;
        }

        return depth;
    }

    /// <summary><paramref name="onTop"/>: the first window listed (the popup service's top, or else the first shown).</summary>
    private static object Describe(Window window, bool onTop)
    {
        Transform root = window.Root.transform;
        List<TMP_Text> texts = window.Root.GetComponentsInChildren<TMP_Text>(false)
            .Where(t => t.isActiveAndEnabled && !InsideButton(t, root) && !string.IsNullOrWhiteSpace(Clean(t.text)))
            .ToList();
        // A guess: popups have no common title field. The shallowest text under an object named Title or Header
        string title = texts.Where(t => Named(t.transform, root, "Title", "Header"))
            .OrderBy(t => Depth(t.transform, root))
            .Select(t => Clean(t.text))
            .FirstOrDefault();
        (string back, _) = BackOf(window);

        return new
        {
            popup = window.Name,
            title,
            onTop,
            tracked = window.Tracked,
            autoPause = window.AutoPause,
            back,
            note = window.Note,
            texts = texts.Select(t => Clean(t.text))
                .Select(t => t.Length > 300 ? t.Substring(0, 300) + "..." : t)
                .Distinct()
                .Take(40)
                .ToList(),
            buttons = window.Root.GetComponentsInChildren<Button>(false)
                .Where(b => b.isActiveAndEnabled && b != window.Blend)
                .Select(b => new { label = UiButtons.Label(b), interactable = b.IsInteractable(), path = Json.Path(b.transform) })
                .ToList(),
            path = Json.Path(root),
        };
    }

    // ---- what holds the game ----

    private static string Owner(object owner) => owner switch
    {
        null => null,
        Component c when c != null => $"{c.GetType().Name} at {Json.Path(c.transform)}",
        Component => "(destroyed)",
        _ => owner.GetType().Name,
    };

    private static object TimeHolds()
    {
        IGameServices game = State.Game;
        if (game?.TimeScaleService is not TimeScaleService time)
        {
            return null; // no clock outside a settlement
        }

        return new
        {
            locked = time.IsLocked(),
            lockedBy = time.locks.Keys.Select(Owner).ToList(),
            paused = time.IsPaused(),
            scale = Json.R(time.Scale.Value),
            pauseBlocked = time.IsPauseBlocked(),
        };
    }

    private static object InputHolds()
    {
        if (App?.InputService is not InputService input)
        {
            return null;
        }

        return new
        {
            locked = input.IsLocked(),
            lockedBy = input.inputLock.locks.Select(Owner).ToList(),
            cancelLocked = input.IsCancelLocked(),
            cancelLockedBy = input.cancelInput.locks.Select(Owner).ToList(),
        };
    }

    /// <summary>The Back key (Cancel) goes to the last registered backable, whatever locks the input (BackableService.CheckForBack).</summary>
    private static object BackHolds()
    {
        if (App?.BackableService is not BackableService backables)
        {
            return null;
        }

        return new
        {
            next = Owner(backables.list.LastOrDefault()),
            registered = Enumerable.Reverse(backables.list).Select(Owner).ToList(),
        };
    }

    // ---- routes ----

    /// <summary>GET /ui: every open popup and what holds the clock, the input and the Back key.</summary>
    public static object Status(HttpRequest request = null)
    {
        object tutorial = null;
        if (State.MetaReady)
        {
            ITutorialService t = MetaController.Instance.MetaServices.TutorialService;
            tutorial = new { active = t.IsActive(), phase = t.Phase.Value.ToString() };
        }

        return new
        {
            phase = State.Phase(),
            popups = Open().Select((w, i) => Describe(w, onTop: i == 0)).ToList(),
            time = TimeHolds(),
            input = InputHolds(),
            back = BackHolds(),
            loadingScreen = State.LoadingScreenUp(),
            tutorial,
        };
    }

    /// <summary>The names of the popups on screen, top first, for /state.</summary>
    public static List<string> OpenNames() => Open().Select(w => w.Name).ToList();

    /// <summary>The popups of a type on screen, top first.</summary>
    public static List<T> Shown<T>() where T : Popup => Open().Select(w => w.Owner).OfType<T>().ToList();

    /// <summary>ui_status's entry for one popup.</summary>
    public static object Describe(Popup popup) => Describe(FromPopup(popup, tracked: Tracked(popup)), onTop: Open().FirstOrDefault()?.Owner == popup);

    private static bool Tracked(Popup popup) => App?.PopupsService is PopupsService service && service.activePopups.Contains(popup);

    /// <summary>POST /ui/popup/close: close {popup} (default the top one) through its own Back, and wait for it to go.</summary>
    public static IEnumerator Close(HttpRequest request, Action<HttpResponse> respond)
    {
        Window window;
        string how;
        try
        {
            List<Window> open = Open();
            if (open.Count == 0)
            {
                throw new ApiException(409, "no popup is open");
            }

            string name = request.Str("popup");
            window = name == null
                ? open[0]
                : open.FirstOrDefault(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase))
                  ?? open.FirstOrDefault(w => w.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                  ?? throw new ApiException(404, $"no open popup matches '{name}'; open: {string.Join(", ", open.Select(w => w.Name))}");

            Action run;
            (how, run) = BackOf(window);
            if (run == null)
            {
                string labels = string.Join(", ", window.Root.GetComponentsInChildren<Button>(false).Where(b => b.isActiveAndEnabled).Select(b => $"'{UiButtons.Label(b)}'"));
                throw new ApiException(409, $"{window.Name} has no Back of its own (not backable, no back button, its blend not clickable): " +
                                            $"answer it with one of its buttons ({labels})");
            }

            run();
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogError(e);
            respond(HttpResponse.Error(500, e.Message));
            yield break;
        }

        // Most popups hide at once; some fade out first (unscaled: the clock may be paused)
        float start = Time.realtimeSinceStartup;
        while (window.Shown() && Time.realtimeSinceStartup - start < 3f)
        {
            yield return null;
        }

        object answer;
        try
        {
            answer = new { closed = !window.Shown(), popup = window.Name, via = how, ui = Status() };
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogError(e);
            respond(HttpResponse.Error(500, e.Message));
            yield break;
        }

        respond(HttpResponse.Json(answer));
    }
}
