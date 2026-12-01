using System.Text.Json.Nodes;

namespace UnityMcp.Bridge;

/// <summary>
/// The tools every game's harness has, over the core's routes (<c>Core/Control</c>). A game branch's <c>Tools</c> is partial
/// and calls <see cref="AddCoreTools"/> at the end of its constructor (the core's seam, README); they use its own
/// <c>Add</c>, <c>Prop</c> and <c>Post</c>, which every game's <c>Tools</c> has in the same shape.
/// </summary>
public sealed partial class Tools
{
    private void AddCoreTools()
    {
        Add("key_press",
            "Press a keyboard key in the game as a player would, through Unity's Input System (the control plugin's POST /input/key): " +
            "the key goes down on the next frame and comes up after `frames` frames, so a mod's hotkey (wasPressedThisFrame) or an " +
            "action bound to the key reacts. Key names are UnityEngine.InputSystem.Key's: F8, Enter, Escape, Space, A, Digit1, LeftArrow...",
            args => Post("/input/key", Pick(args, "key", "frames", "shift", "ctrl", "alt")),
            new Prop("key", "string", "The key, e.g. F8.", Required: true),
            new Prop("frames", "integer", "Frames to hold it (default 2)."),
            new Prop("shift", "boolean", "Hold Shift with it."),
            new Prop("ctrl", "boolean", "Hold Ctrl with it."),
            new Prop("alt", "boolean", "Hold Alt with it."));
    }
}
