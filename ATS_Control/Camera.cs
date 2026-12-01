using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Eremite;
using Eremite.Buildings;
using Eremite.Controller;
using Eremite.Services;
using Eremite.View.Cameras;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// B-02: the settlement's camera, read and moved, so a screenshot shows what a read describes.
///
/// The camera rig (<see cref="CameraController"/>) is a point on the ground the camera looks at; a rotator turns it and
/// the camera's local z is the zoom. It moves to a field through the game's own focus request
/// (<c>GameBlackboardService.OnFocusRequested</c>, which <see cref="CameraTarget"/> turns into the controller's target,
/// as a click on a glade's indicator does), so it glides there and sets the controller's <c>movementVelocity</c> as a
/// player's move does (the tutorial's camera gate reads that). Coordinates are the map's fields: x and y, world x and z.
/// </summary>
internal static class CameraTools
{
    private static CameraController Controller()
    {
        IGameServices game = State.RequireGame();
        CameraController controller = GameController.Instance != null ? GameController.Instance.CameraController : null;
        return controller != null ? controller : throw new ApiException(409, "the settlement has no camera controller yet");
    }

    /// <summary>The field a world point lies in.</summary>
    private static object Field(Vector3 world) => new { x = Mathf.FloorToInt(world.x), y = Mathf.FloorToInt(world.z) };

    /// <summary>The field whose corner is nearest: a field's object, which a focus goes to, stands at its corner (x, 0, y).</summary>
    private static object Corner(Vector3 world) => new { x = Mathf.RoundToInt(world.x), y = Mathf.RoundToInt(world.z) };

    private static List<string> Owners(ILockable lockable) =>
        lockable is Lockable l ? l.locks.Select(o => o is Component c && c != null ? c.GetType().Name : o?.GetType().Name).ToList() : new List<string>();

    /// <summary>Where a viewport point's ray meets the ground (the rig's height), as a field; null above the horizon.</summary>
    private static object Ground(Camera camera, float height, float vx, float vy)
    {
        Ray ray = camera.ViewportPointToRay(new Vector3(vx, vy, 0f));
        Plane ground = new(Vector3.up, new Vector3(0f, height, 0f));
        return ground.Raycast(ray, out float distance) && distance < 1000f ? Field(ray.GetPoint(distance)) : null;
    }

    /// <summary>GET /camera</summary>
    public static object Status(HttpRequest request = null)
    {
        CameraController controller = Controller();
        Camera camera = controller.Camera;
        Vector3 position = controller.transform.position;
        float z = camera.transform.localPosition.z;
        Vector2 limit = controller.ZoomLimit;
        Transform target = controller.target;
        IMapService map = State.Game.MapService;

        return new
        {
            at = Corner(position),
            world = Json.V(position),
            rotation = Json.R(controller.rotator.rotation.eulerAngles.y),
            // 0 = as far out as the game allows, 1 = as close in
            zoom = Json.R(Mathf.InverseLerp(limit.x, limit.y, z)),
            target = target != null ? new { name = target.name, at = Corner(target.position) } : null,
            moving = controller.movementVelocity.magnitude >= 0.1f,
            velocity = Json.R(controller.movementVelocity.magnitude),
            // What the screen shows, as fields where the corners' and the centre's rays meet the ground (null: sky)
            view = camera != null
                ? new
                {
                    center = Ground(camera, position.y, 0.5f, 0.5f),
                    bottomLeft = Ground(camera, position.y, 0f, 0f),
                    bottomRight = Ground(camera, position.y, 1f, 0f),
                    topLeft = Ground(camera, position.y, 0f, 1f),
                    topRight = Ground(camera, position.y, 1f, 1f),
                }
                : null,
            map = new { width = map.Fields.width, height = map.Fields.height },
            locks = new
            {
                movement = Owners(controller.MovementLock),
                zoom = Owners(controller.ZoomLock),
                rotation = Owners(controller.RotationLock),
            },
            // The controller moves only while the game's window has the focus; camera_look steps it itself otherwise
            windowFocused = Application.isFocused,
            pointer = Pointer(),
        };
    }

    /// <summary>The real mouse: at or past the screen's edge it scrolls the camera (if edge scrolling is on) and drops a focus.</summary>
    private static object Pointer()
    {
        IServices app = (MainController.Instance as MainController)?.AppServices;
        if (app == null)
        {
            return null;
        }

        Vector2 mouse = app.InputService.MousePosition;
        bool inside = mouse.x >= 0f && mouse.y >= 0f && mouse.x < Screen.width && mouse.y < Screen.height;
        return new
        {
            insideWindow = inside,
            edgeScrolling = app.ClientPrefsService.CameraEdgeScrolling.Value,
        };
    }

    /// <summary>The building a {building} names: its id, or a part of its name or display name.</summary>
    private static Building FindBuilding(IGameServices game, string key)
    {
        Dictionary<int, Building> buildings = game.BuildingsService.Buildings;
        if (int.TryParse(key, out int id))
        {
            return buildings.TryGetValue(id, out Building byId) ? byId : throw new ApiException(404, $"no building with id {id}");
        }

        List<Building> matches = buildings.Values
            .Where(b => string.Equals(b.ModelName, key, StringComparison.OrdinalIgnoreCase) || string.Equals(b.DisplayName, key, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count == 0)
        {
            matches = buildings.Values
                .Where(b => b.ModelName.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0 || (b.DisplayName ?? "").IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
        }

        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new ApiException(404, $"no building matches '{key}'"),
            _ => throw new ApiException(409, $"several buildings match '{key}': " +
                                             string.Join(", ", matches.Take(20).Select(b => $"{b.Id} {b.ModelName} at {b.Field.x},{b.Field.y}")) + ". Use its id"),
        };
    }

    /// <summary>
    /// POST /camera: move to {x, y} (a field) or {building}, and/or set {zoom} (0..1) and {rotation} (degrees); or {reset: true},
    /// the game's camera reset. Waits for the glide to end, then frees the camera as it is.
    /// </summary>
    public static IEnumerator Look(HttpRequest request, Action<HttpResponse> respond)
    {
        CameraController controller;
        Vector2Int? field = null;
        string what = null;
        IGameServices game;
        try
        {
            game = State.RequireGame();
            controller = Controller();
            bool force = request.Bool("force", false);

            if (request.Bool("reset", false))
            {
                CameraReseter reseter = Object.FindObjectOfType<CameraReseter>() ?? throw new ApiException(409, "the settlement has no CameraReseter");
                reseter.ResetCamera(); // as the camera reset key does
                respond(HttpResponse.Json(new { reset = true, camera = Status() }));
                yield break;
            }

            if (request.Has("building"))
            {
                Building building = FindBuilding(game, request.Str("building"));
                // Its middle field: the game's own focus on a building takes its corner (GameInputService.Focus)
                field = building.Field + new Vector2Int(building.Size.x / 2, building.Size.y / 2);
                what = $"{building.ModelName} ({building.Id})";
            }
            else if (request.Has("x") || request.Has("y"))
            {
                if (!request.Has("x") || !request.Has("y"))
                {
                    throw new ApiException(400, "give both {x} and {y} (a field: world x and z)");
                }

                field = new Vector2Int(request.Int("x", 0), request.Int("y", 0));
                what = $"field {field.Value.x},{field.Value.y}";
            }

            IMapService map = game.MapService;
            if (field is { } f && (f.x < 0 || f.y < 0 || f.x >= map.Fields.width || f.y >= map.Fields.height))
            {
                throw new ApiException(400, $"field {f.x},{f.y} is off the map ({map.Fields.width} x {map.Fields.height})");
            }

            List<string> held = new();
            if (field != null && controller.MovementLock.IsLocked())
            {
                held.Add("movement by " + string.Join(", ", Owners(controller.MovementLock)));
            }

            if (request.Has("zoom") && controller.ZoomLock.IsLocked())
            {
                held.Add("zoom by " + string.Join(", ", Owners(controller.ZoomLock)));
            }

            if (request.Has("rotation") && controller.RotationLock.IsLocked())
            {
                held.Add("rotation by " + string.Join(", ", Owners(controller.RotationLock)));
            }

            if (held.Count > 0 && !force)
            {
                throw new ApiException(409, $"the camera is held ({string.Join("; ", held)}): a tutorial script holds it while it moves the camera itself. {{force: true}} moves it anyway");
            }

            if (field == null && !request.Has("zoom") && !request.Has("rotation"))
            {
                throw new ApiException(400, "give {x, y}, {building}, {zoom}, {rotation} or {reset: true}");
            }

            if (request.Has("zoom"))
            {
                // No call sets the zoom to a value: the game's ChangeZoom glides by scroll steps. Set as the camera's load does (SetUp)
                float zoom = Mathf.Clamp01(request.Float("zoom", 0.5f));
                Vector2 limit = controller.ZoomLimit;
                Transform cam = controller.Camera.transform;
                cam.localPosition = new Vector3(cam.localPosition.x, cam.localPosition.y, Mathf.Lerp(limit.x, limit.y, zoom));
                controller.zoomVelocity = Vector3.zero;
                controller.zoomFactor = zoom;
            }

            if (request.Has("rotation"))
            {
                // As the controller's Rotate: the rotator turned about the vertical, and the camera's rotation told
                Vector3 euler = controller.rotator.rotation.eulerAngles;
                controller.rotator.rotation = Quaternion.Euler(euler.x, request.Float("rotation", euler.y), 0f);
                controller.rotationVelocity = Vector3.zero;
                game.GameBlackboardService.OnCameraRotated.OnNext(controller.CameraTransform);
            }

            if (field != null)
            {
                game.GameBlackboardService.OnFocusRequested.OnNext(field.Value);
            }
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

        // Glide there. The controller glides to its target only while the window has the focus, and drops the target on any
        // camera input, the screen edge included (CameraController.UpdateMovement), which the real mouse resting outside
        // the window counts as. In a frame where it did not glide, take its step for it: toward the same field, with its
        // own settings and velocity, so the camera arrives either way and moves as a glide does.
        float start = Time.realtimeSinceStartup;
        float timeout = Mathf.Clamp(request.Float("timeout", 15f), 0f, 25f);
        Transform goal = field != null ? game.MapService.Fields.Get(field.Value).transform : null;
        string stepped = null;
        bool arrived = goal == null;
        while (!arrived && Time.realtimeSinceStartup - start < timeout)
        {
            yield return null; // after the controller's Update
            if (controller == null || goal == null)
            {
                break; // the settlement went
            }

            bool glided = controller.target == goal && Application.isFocused;
            if (!glided)
            {
                stepped ??= !Application.isFocused ? "the game's window does not have the focus" : "the controller dropped its target (camera input, or the mouse at or past the screen's edge)";
                Vector3 position = Vector3.SmoothDamp(controller.transform.position, goal.position, ref controller.movementVelocity,
                    controller.movementToTargetSmoothTime, controller.movementToTargetMaxVelocity, Time.unscaledDeltaTime);
                controller.transform.position = controller.cameraBounds != null ? controller.cameraBounds.ClampPosition(position) : position;
            }

            Vector3 gap = goal.position - controller.transform.position;
            gap.y = 0f;
            arrived = gap.magnitude < 0.1f;
        }

        object answer;
        try
        {
            // Free the camera where it is, as the game does when a focus ends (OnFocusReleased), so nothing pulls it back later
            if (goal != null && controller != null && controller.target == goal)
            {
                State.Game?.GameBlackboardService.OnFocusReleased.OnNext(field.Value);
            }

            answer = new
            {
                looked = what,
                arrived,
                waited = Json.R(Time.realtimeSinceStartup - start),
                steppedByHarness = stepped,
                camera = Status(),
            };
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
