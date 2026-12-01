using System.Collections.Generic;
using TotS;
using TotS.Input;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;

namespace UnityMcp.Control;

/// <summary>
/// Presses the interact button (the game's <c>Interaction/Use</c> action) once. The game then acts on whatever it
/// has highlighted: the interactable in reach just in front of the player (an NPC to talk to, something to pick
/// up, a door), with its own targeting, interaction state machine and animations.
/// </summary>
internal static class Interact
{
    public static object Describe()
    {
        InteractionInput input = RequireInput();
        return new
        {
            state = input.InteractionState.ToString(),
            touching = Target(input.TouchedInteractable),
            // Reset ends only when every control of every Interaction action is idle (InputManager.InputIdle)
            heldControls = input.InteractionState == InteractionState.Reset ? HeldControls(input) : null,
            note = StuckReason(),
        };
    }

    /// <summary>
    /// Why Use does nothing, when the interaction input is stuck in Reset by a real mouse or keyboard control that reads
    /// as held (seen: /Mouse/leftButton = 1 with nobody touching the mouse, a press whose release the game never got).
    /// </summary>
    internal static string StuckReason()
    {
        InputManager manager = InputManager.Instance;
        InteractionInput input = manager != null ? manager.Interaction : null;
        if (input == null || input.InteractionState != InteractionState.Reset)
        {
            return null;
        }

        List<string> held = HeldControls(input);
        return held.Count == 0 ? null
            : $"the interaction input is stuck in Reset: {string.Join(", ", held)} reads as held, and nothing is highlighted until it is let go" +
              (held.Exists(h => h.Contains("/Mouse/") || h.Contains("/Keyboard/")) ? " (POST /input/release-stuck lets go of the game's mouse and keyboard)" : "");
    }

    /// <summary>
    /// POST /input/release-stuck: queue a state event with no buttons pressed for the game's mouse and keyboard devices
    /// whose buttons read as held (Input System state only; nothing is sent to the desktop). The virtual gamepad is left
    /// alone (POST /gamepad/reset).
    /// </summary>
    public static object ReleaseStuck(HttpRequest request)
    {
        List<string> released = new();
        foreach (InputDevice device in InputSystem.devices)
        {
            if (device is Mouse mouse && (mouse.leftButton.isPressed || mouse.rightButton.isPressed || mouse.middleButton.isPressed))
            {
                InputSystem.QueueStateEvent(mouse, new MouseState { position = mouse.position.ReadValue() });
                released.Add(mouse.path);
            }
            else if (device is Keyboard keyboard && keyboard.anyKey.isPressed)
            {
                InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                released.Add(keyboard.path);
            }
        }

        return new
        {
            released,
            note = released.Count > 0 ? "applied at the start of the next frame; GET /player/interact shows the interaction state" : "no mouse or keyboard button reads as held",
        };
    }

    /// <summary>The controls that keep the interaction input in Reset: pressed buttons and axes away from zero.</summary>
    private static List<string> HeldControls(InteractionInput input)
    {
        List<string> held = new();
        foreach (InputAction action in input.m_InteractionActions.Get().actions)
        {
            if (InputManager.InputIdle(action))
            {
                continue;
            }

            foreach (InputControl control in action.controls)
            {
                if ((control is ButtonControl button && button.isPressed) || (control is AxisControl axis && !Mathf.Approximately(axis.ReadValue(), 0f)))
                {
                    held.Add($"{action.name}: {control.path} = {control.ReadValueAsObject()}");
                }
            }
        }

        return held;
    }

    public static object Press(HttpRequest request)
    {
        InteractionInput input = RequireInput();
        bool force = request.Bool("force", false);

        InputManager.IInteractable touched = input.TouchedInteractable;
        if (touched == null && !force)
        {
            throw new ApiException(409, "nothing to interact with in reach: the game only targets things just in front of the player. " +
                                        "Walk up to it so the walk ends close and facing it (walk to its position with tolerance ~0.7), or pass {force: true}");
        }

        if (input.InteractionState != InteractionState.Idle && !force)
        {
            throw new ApiException(409, $"the interaction input is busy ({input.InteractionState}); retry in a moment, or pass {{force: true}}");
        }

        Autopilot.Instance.Stop("interacting");
        InputPress.NextFrame(input.m_InteractionActions.Use);
        return new
        {
            pressing = true,
            target = Target(touched),
            note = "the press lands next frame; check /state (gameState), /dialogue, or take a screenshot",
        };
    }

    private static object Target(InputManager.IInteractable interactable)
    {
        if (interactable == null || interactable.GameObject == null)
        {
            return null;
        }

        Vector3 position = interactable.Location.Position;
        float? distance = PlayerManager.TryGetActivePlayer(out Player player) ? Json.R(Vector3.Distance(player.transform.position, position)) : (float?)null;
        return new
        {
            name = interactable.GameObject.name,
            path = Json.Path(interactable.GameObject.transform),
            position = Json.V(position),
            distance,
        };
    }

    private static InteractionInput RequireInput()
    {
        if (!PlayerManager.TryGetActivePlayer(out Player _))
        {
            throw new ApiException(409, "no active player: load a world first");
        }

        InputManager manager = InputManager.Instance;
        if (manager == null || manager.Interaction == null)
        {
            throw new ApiException(409, "the game's input manager is not up");
        }

        return manager.Interaction;
    }
}
