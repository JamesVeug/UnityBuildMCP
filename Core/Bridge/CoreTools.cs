using System.Text.Json.Nodes;

namespace UnityMcp.Bridge;

/// <summary>
/// The tools every game's harness has, over the core's routes (<c>Core/Control</c>: <c>CoreRoutes</c>, <c>KeyInput</c>). A game
/// branch's <c>Tools</c> constructor ends with <see cref="AddCoreTools"/> (the core's seam, README).
/// </summary>
public sealed partial class Tools
{
    /// <param name="keyInput">False for a game without Unity's Input System, whose plugin is built without key input
    /// (<c>UnityMcpKeyInput</c> in Control.props): <c>key_press</c> is then not listed.</param>
    private void AddCoreTools(bool keyInput = true)
    {
        // ---- input ----
        if (keyInput)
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

        // ---- UI ----
        Add("ui_list_buttons", "Active UI buttons with their labels, interactable flags and hierarchy paths. A busy screen has hundreds: filter with `text`.",
            args => Get("/ui/buttons", Pick(args, "text")),
            new Prop("text", "string", "Only buttons whose label or path contains this."));
        Add("ui_click", "Click a UI button by its label (exact match first, then substring) or by hierarchy path, through its own onClick as a " +
                        "player's click would. Waits (default 10 s) for the button to appear and become clickable.",
            args => Post("/ui/click", Pick(args, "text", "path", "force", "timeout")),
            new Prop("text", "string", "The button's label."),
            new Prop("path", "string", "The button's hierarchy path from ui_list_buttons, when labels are ambiguous or empty (icon buttons)."),
            new Prop("timeout", "number", "Seconds to wait for it to be clickable (default 10, max 25; 0 = fail at once)."),
            new Prop("force", "boolean", "Click even if the button is not interactable."));

        // ---- scene hierarchy ----
        Add("hierarchy", "The scene hierarchy. Without `path`: every loaded scene (and DontDestroyOnLoad) with its root objects. With `path`: " +
                         "that object and `depth` levels of its children. Each object has its path, active flags, child count and position.",
            args => Get("/hierarchy", Pick(args, "path", "depth", "components", "inactive")),
            new Prop("path", "string", "An object's path, as hierarchy, hierarchy_find and ui_list_buttons give it (\"Root/Child\")."),
            new Prop("depth", "integer", "Levels below the scene or the object (default 1: a scene's roots, an object's children; max 6)."),
            new Prop("components", "boolean", "List each object's component types."),
            new Prop("inactive", "boolean", "Include inactive objects (default true)."));
        Add("hierarchy_find", "Find objects in the loaded scenes by name and/or by a component type, with their paths, scenes, positions and components.",
            args => Get("/hierarchy/find", Pick(args, "name", "component", "inactive", "limit")),
            new Prop("name", "string", "Part of the object's name."),
            new Prop("component", "string", "A component's type name, e.g. Camera or Button: an exact match first, else any type whose name contains it."),
            new Prop("inactive", "boolean", "Include inactive objects (default false)."),
            new Prop("limit", "integer", "How many to return (default 50, max 500)."));

        // ---- capture ----
        Add("screenshot", "Capture the game's rendered frame and return it as an image. Also saved to a file whose path is returned.", Screenshot,
            new Prop("maxWidth", "integer", "Downscale to this width (default 1280)."),
            new Prop("format", "string", "jpg (default) or png.", false, ["jpg", "png"]),
            new Prop("quality", "integer", "JPEG quality 1-100 (default 75)."));
        Add("record_start", "Start recording the game's rendered frames as JPG files, one every interval real seconds (whether or not its window is on top), " +
                            "for a video of a run: join them afterwards with ffmpeg -framerate N -i frame_%05d.jpg.",
            args =>
            {
                JsonObject body = Pick(args, "interval", "width", "folder");
                if (body["folder"] == null)
                {
                    body["folder"] = Path.Combine(Path.GetTempPath(), $"{GameInfo.ServerName}-recording", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                }

                return Post("/record/start", body);
            },
            new Prop("interval", "number", "Real seconds between frames (default 1)."),
            new Prop("width", "integer", "Frame width (default 960)."),
            new Prop("folder", "string", $"Where to write the frames (default %TEMP%\\{GameInfo.ServerName}-recording\\<time>)."));
        Add("record_stop", "Stop recording the game's frames; returns the folder and how many frames were written.", _ => Post("/record/stop"));
        Add("record_status", "The frame recording: active, folder, frames written.", _ => Get("/record"));
        AddVideoTools(); // VideoTools.cs
    }
}
