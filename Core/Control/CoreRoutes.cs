using System.Collections;
using System.Linq;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// The routes every game's plugin serves, registered by the game's plugin right after it makes its <see cref="Router"/>:
/// the route list, health, other mods' tools, screenshots, frame recording, videos with sound, UI buttons, the scene hierarchy, the
/// single-instance release and quit. A route the game adds afterwards with the same method and path replaces the core's
/// (a game whose quit must do something first registers its own <c>POST /game/quit</c>).
/// </summary>
public static class CoreRoutes
{
    public static void Register(Router router, MainThread mainThread, string pluginName, string pluginVersion)
    {
        router.Add("GET", "/", "List the routes", (_, respond) => respond(HttpResponse.Json(new
        {
            plugin = pluginName,
            version = pluginVersion,
            routes = router.Routes.Select(r => new { method = r.Method, path = r.Path, description = r.Description }),
        })), offMainThread: true);

        router.Add("GET", "/health", "Answers from the HTTP thread, even while the game is frozen; 'frame' stops advancing if it is",
            (_, respond) => respond(HttpResponse.Json(new { ok = true, frame = MainThread.Frame, version = pluginVersion })),
            offMainThread: true);

        // ---- other mods' tools (ModTools.cs) ----
        ModTools modTools = ModTools.Instance != null ? ModTools.Instance : mainThread.gameObject.AddComponent<ModTools>();
        router.Add("GET", "/mods", "Tools other BepInEx plugins registered (RegisterControlTools): each with its MCP name, route, description and input schema; " +
                                   "plus each mod's registration problems. Answers from the HTTP thread",
            (_, respond) => respond(HttpResponse.Json(modTools.Describe())), offMainThread: true);
        router.AddPrefix("POST", ModTools.RoutePrefix, ModTools.RoutePrefix + "{mod}/{tool}", "Call a mod's tool with the JSON body as its arguments (GET /mods lists them)", modTools.Handle);
        router.AddPrefix("GET", ModTools.RoutePrefix, ModTools.RoutePrefix + "{mod}/{tool}", "Call a read-only mod tool, with query values as its arguments", modTools.Handle);

        // ---- UI (UiButtons.cs) ----
        router.Add("GET", "/ui/buttons", "Active UI buttons with their labels, interactable flags and hierarchy paths. {text} filters by label or path",
            request => UiButtons.List(request.Str("text")));
        router.Add("POST", "/ui/click", "Click a button by {text} (its label; exact match first, then substring) or {path}, waiting up to {timeout: 10} s (max 25) " +
                                        "for it to appear and become clickable. {force: true} clicks even if not interactable",
            (request, respond) => mainThread.Run(UiButtons.ClickWhenReady(request, respond)));

        // ---- scene hierarchy (Hierarchy.cs) ----
        router.Add("GET", "/hierarchy", "The scene hierarchy. Without {path}: every loaded scene (and DontDestroyOnLoad) with its root objects. With {path} " +
                                        "(as /ui/buttons and /hierarchy/find give it): that object. {depth: 1} levels below the scene or the object (max 6), " +
                                        "{components: true} lists each object's component types, {inactive: true} includes inactive objects",
            request => Hierarchy.Describe(request, mainThread.gameObject));
        router.Add("GET", "/hierarchy/find", "Objects in the loaded scenes whose name contains {name} and/or that have a component of type {component} " +
                                             "(its exact name, else any type whose name contains it); {inactive: true} includes inactive objects; {limit: 50} (max 500)",
            request => Hierarchy.Find(request, mainThread.gameObject));

        // ---- capture (Screenshot.cs, Recorder.cs, Video.cs) ----
        router.Add("GET", "/screenshot", "The rendered frame as an image. {maxWidth: 1280, format: jpg|png, quality: 75}",
            (request, respond) => mainThread.Run(Screenshot.Capture(request, respond)));
        router.Add("POST", "/record/start", "Record the rendered frames as JPGs, one every {interval: 1} real seconds, {width: 960} wide, into {folder} " +
                                            "(default %TEMP%\\unity-recording\\<time>): for a video of a run", request => Recorder.Start(request, mainThread));
        router.Add("POST", "/record/stop", "Stop the recording; returns its folder and frame count", _ => Recorder.Stop());
        router.Add("GET", "/record", "The recording: active, folder, frames", _ => Recorder.Status());
        router.Add("POST", "/video/start", "Record the picture and the game's own sound into {folder}: video.mkv, audio.wav, moves.txt; " +
                                           "{ffmpeg: its path, fps: 30, height: 1080, encoder: ffmpeg's options}", request => Video.Start(request, mainThread));
        router.Add("POST", "/video/stop", "Stop the video; answers once its files are complete", (request, respond) => mainThread.Run(Video.Stop(request, respond)));
        router.Add("GET", "/video", "The video being recorded: seconds, frames, sound", _ => Video.Status());

        // ---- process ----
        router.Add("POST", "/game/single_instance/release", "TEST AID: close this copy's single-instance mutex (Unity's Force Single Instance), so one more copy of the game can start " +
                                                            "beside it; a game's launch tool does it for every running copy before it starts another", _ => SingleInstance.Release());
        router.Add("POST", "/game/quit", "Quit the game", (_, respond) =>
        {
            respond(HttpResponse.Json(new { quitting = true }));
            mainThread.Run(QuitNextFrame());
        });
    }

    /// <summary>Application.Quit a frame after the answer has gone out. A game's own quit route may use it too.</summary>
    public static IEnumerator QuitNextFrame()
    {
        yield return null;
        Application.Quit();
    }
}
