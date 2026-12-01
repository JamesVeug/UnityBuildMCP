using System;
using System.Linq;
using HarmonyLib;
using TotS;
using TotS.Input;
using UnityEngine;
using UnityEngine.InputSystem;

namespace UnityMcp.Control;

/// <summary>
/// Presses one of the game's input actions (e.g. <c>Interaction/Use</c>, <c>DialogueUI/Continue</c>) for one frame,
/// as a tap on the keyboard or gamepad would. The game reads buttons through
/// <see cref="InputManager.InputButtonJustPressed"/> and <see cref="InputManager.InputButtonPressed"/>; patching
/// those makes the action read as pressed, so whatever the game does on that button runs as for a real press.
/// </summary>
internal static class InputPress
{
    private static int s_Frame = -1;
    private static Guid s_ActionId;

    /// <summary>Make <paramref name="action"/> read as pressed on the next frame (one frame: a tap).</summary>
    public static void NextFrame(InputAction action)
    {
        s_ActionId = action.id;
        s_Frame = Time.frameCount + 1;
    }

    /// <summary>Read by the patches below.</summary>
    internal static bool IsPressed(InputAction action) => s_Frame == Time.frameCount && action != null && action.id == s_ActionId;

    public static InputActions Actions()
    {
        InputManager manager = InputManager.Instance;
        if (manager == null || manager.Actions == null)
        {
            throw new ApiException(409, "the game's input manager is not up");
        }

        return manager.Actions;
    }

    public static string Name(InputAction action) => action.actionMap != null ? $"{action.actionMap.name}/{action.name}" : action.name;

    public static object Press(HttpRequest request)
    {
        string name = request.Str("action") ?? throw new ApiException(400, "give {action}, e.g. DialogueUI/Continue (GET /input/actions lists them)");
        InputAction action = Actions().FindAction(name, throwIfNotFound: false)
                             ?? throw new ApiException(404, $"no input action '{name}'; names are Map/Action, e.g. DialogueUI/Continue (GET /input/actions lists them)");

        NextFrame(action);
        return new
        {
            pressing = Name(action),
            mapEnabled = action.actionMap != null && action.actionMap.enabled,
            note = "the press lands next frame. Only code that is listening then reacts: a disabled map's buttons usually do nothing",
        };
    }

    private sealed class Counts
    {
        public int Started, Performed, Canceled;
    }

    private static readonly System.Collections.Generic.Dictionary<Guid, Counts> s_Counts = new();

    /// <summary>
    /// GET /input/action: what an action reads now (phase, value, pressed, the control that drives it) and how many
    /// started/performed/canceled callbacks it has raised since it was first inspected. Inspect once before a test to
    /// start counting.
    /// </summary>
    public static object Inspect(HttpRequest request)
    {
        string name = request.Str("action") ?? throw new ApiException(400, "give {action}, e.g. Movement/GamepadMove");
        InputAction action = Actions().FindAction(name, throwIfNotFound: false)
                             ?? throw new ApiException(404, $"no input action '{name}' (GET /input/actions lists them)");

        bool firstLook = !s_Counts.TryGetValue(action.id, out Counts counts);
        if (firstLook)
        {
            counts = new Counts();
            s_Counts[action.id] = counts;
            action.started += _ => counts.Started++;
            action.performed += _ => counts.Performed++;
            action.canceled += _ => counts.Canceled++;
        }

        object value;
        try
        {
            value = action.ReadValueAsObject() switch
            {
                Vector2 v => Json.V(v),
                float f => Json.R(f),
                null => null,
                object o => o.ToString(),
            };
        }
        catch (Exception e)
        {
            value = "unreadable: " + e.Message;
        }

        return new
        {
            action = Name(action),
            mapEnabled = action.actionMap != null && action.actionMap.enabled,
            enabled = action.enabled,
            phase = action.phase.ToString(),
            value,
            isPressed = action.IsPressed(),
            activeControl = action.activeControl?.path,
            gameReadsPressed = InputManager.InputButtonPressed(action),
            callbacks = firstLook ? null : new { started = counts.Started, performed = counts.Performed, canceled = counts.Canceled },
            note = firstLook ? "now counting this action's callbacks; inspect again to read them" : null,
            bindings = action.bindings.Where(b => !b.isComposite).Select(b => b.effectivePath),
        };
    }

    public static object List()
    {
        return Actions().asset.actionMaps.Select(map => new
        {
            map = map.name,
            enabled = map.enabled,
            actions = map.actions.Select(a => a.name),
        });
    }
}

// The game reads every button through these two helpers. They are too large for Mono to inline, so callers do
// go through the patched methods.

[HarmonyPatch(typeof(InputManager), nameof(InputManager.InputButtonJustPressed))]
internal static class InputManager_InputButtonJustPressed_Patch
{
    private static bool Prefix(InputAction action, ref bool __result)
    {
        if (!InputPress.IsPressed(action))
        {
            return true;
        }

        __result = true;
        return false;
    }
}

[HarmonyPatch(typeof(InputManager), nameof(InputManager.InputButtonPressed))]
internal static class InputManager_InputButtonPressed_Patch
{
    private static bool Prefix(InputAction action, ref bool __result)
    {
        if (!InputPress.IsPressed(action))
        {
            return true;
        }

        __result = true;
        return false;
    }
}
