using System;
using System.Collections.Generic;
using DiskCardGame;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// A click on something in the game, as the cursor makes one: enter, press, release, leave, on the object itself instead of
/// where the mouse is. Refused where the cursor could not click it either: the cursor is off, the thing is hidden or disabled.
/// </summary>
internal static class Clicks
{
    private static readonly HashSet<string> ExcludedLayers = new() { "AlternateInteractable", "NonInteractable" };

    /// <summary>Whether the cursor may interact at all, or null: why not.</summary>
    public static string CursorBlock()
    {
        InteractionCursor cursor = Singleton<InteractionCursor>.Instance;
        if (cursor == null)
        {
            return "no cursor in this scene";
        }

        if (!cursor.gameObject.activeInHierarchy || !cursor.enabled)
        {
            return "the cursor is hidden (a transition or an animation)";
        }

        return cursor.InteractionDisabled ? "clicking is off (dialogue or an animation)" : null;
    }

    /// <summary>Why this cannot be clicked now, or null.</summary>
    public static string WhyNot(MainInputInteractable target)
    {
        if (target == null)
        {
            return "it is gone";
        }

        string block = CursorBlock();
        if (block != null && !(Singleton<InteractionCursor>.Instance is { InteractionDisabled: true } cursor && cursor.DisabledInteractionExceptions.Contains(target)))
        {
            return block;
        }

        if (!target.gameObject.activeInHierarchy)
        {
            return "it is hidden";
        }

        if (!IsEnabled(target))
        {
            return "it is disabled";
        }

        return ExcludedLayers.Contains(LayerMask.LayerToName(target.gameObject.layer)) ? "it is not clickable" : null;
    }

    public static bool CanClick(MainInputInteractable target) => WhyNot(target) == null;

    public static bool IsEnabled(InteractableBase target)
    {
        try
        {
            return target != null && target.Enabled;
        }
        catch (Exception)
        {
            return false; // no collider at all
        }
    }

    /// <param name="entered">The cursor is on it already.</param>
    public static void Click(MainInputInteractable target, string what, bool entered = false)
    {
        string reason = WhyNot(target);
        if (reason != null)
        {
            throw new ApiException(409, $"cannot click {what}: {reason}");
        }

        if (!entered)
        {
            target.CursorEnter();
        }

        target.CursorSelectStart();
        // The press may destroy or disable it; the mouse's release then lands on nothing
        if (target != null && target.gameObject.activeInHierarchy && IsEnabled(target))
        {
            target.CursorSelectEnd();
        }

        if (target != null && target.gameObject.activeInHierarchy && IsEnabled(target))
        {
            target.CursorExit();
        }
    }

    /// <summary>Look somewhere else, as the W/S/A/D keys do: only a view the current mode allows, while the view is not locked.</summary>
    public static void Look(View view)
    {
        ViewManager views = Singleton<ViewManager>.Instance;
        if (views == null)
        {
            throw new ApiException(409, "no table to look at in this scene");
        }

        if (views.CurrentView == view)
        {
            return;
        }

        if (views.Controller.LockState == ViewLockState.Locked)
        {
            throw new ApiException(409, "the view is locked now (an animation or dialogue)");
        }

        if (!views.Controller.CurrentControlModeAllowsView(view))
        {
            throw new ApiException(409, $"cannot look at {view} now");
        }

        views.SwitchToView(view);
    }
}
