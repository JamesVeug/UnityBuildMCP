using System.Collections.Generic;
using HarmonyLib;
using TotS;
using TotS.Navigation;
using UnityEngine;
using UnityEngine.AI;

namespace UnityMcp.Control;

/// <summary>
/// Walks the local hobbit to a point the way a player would: it computes a NavMesh path and, every frame,
/// feeds the direction to the next corner into <see cref="PlayerMovement"/> as movement input (the same
/// input the keyboard or gamepad produces), so animation, speed and collisions are the game's own.
///
/// Long walks: when the NavMesh path to the target is partial (the target's tiles are not streamed in yet, or the
/// path search ran out of budget) or the target has no NavMesh yet, it follows the game's own road graph (the
/// <see cref="NavigationGraph"/> behind the signposts and the map's guidance path) one node at a time, walking to the
/// furthest node ahead that has a complete NavMesh path, and goes straight for the target once one exists.
///
/// Can also hold a fixed world direction for a set time, or turn on the spot to face a point.
/// </summary>
public sealed class Autopilot : MonoBehaviour
{
    public enum Status
    {
        Idle,
        Walking,
        Arrived,
        Stuck,
        TimedOut,
        Failed,
        Stopped,
    }

    private enum Mode
    {
        Walk,
        Direction,
        Face,
    }

    public static Autopilot Instance { get; private set; }

    /// <summary>Read by the movement patch: the input to inject this frame.</summary>
    internal static bool HasInput;
    internal static Vector2 Input;
    internal static Vector2 FaceInput;
    internal static CharacterMovement.Move MoveMode;

    private const float RepathSeconds = 0.75f;
    private const float CornerReachedDistance = 0.35f;
    private const float StuckProgress = 0.25f;
    /// <summary>Targets further than this with no NavMesh near them may just not be streamed in yet.</summary>
    internal const float FarDistance = 40f;
    /// <summary>Road-graph waypoints are only tried this far ahead: complete NavMesh paths are only expected nearby.</summary>
    private const float WaypointReach = 70f;
    private const float WaypointReselectSeconds = 2.5f;
    /// <summary>Skipping slows to a walk this close to the end, so the hobbit does not overshoot.</summary>
    private const float RunSlowdownDistance = 3f;
    private const float FacedAngle = 10f;
    /// <summary>Moving less than this in <see cref="BlockedProbeSeconds"/> while steering means something solid is in the way.</summary>
    private const float BlockedProbeDistance = 0.2f;
    private const float BlockedProbeSeconds = 0.75f;
    private const float SidestepSeconds = 0.6f;

    public Status Current { get; private set; } = Status.Idle;
    public string Message { get; private set; } = "";

    private Mode m_Mode;
    private Vector3 m_Target;
    private Vector3 m_NavTarget;
    private bool m_TargetOnNavMesh;
    private float m_Tolerance;
    private float m_StartTime;
    private float m_Deadline;
    private float m_StuckSeconds;
    private bool m_Run;
    private Vector2 m_Direction;

    private Vector3[] m_Corners;
    private int m_Corner;
    private float m_NextRepath;
    private bool m_PartialPath;

    // Road-graph routing for long walks
    private List<Vector3> m_Route;
    private Vector3 m_RouteTarget;
    private int m_Waypoint = -1;
    private Vector3 m_WaypointPosition;
    private float m_NextWaypointSelect;
    private int m_WaypointsUsed;

    private float m_BestDistance;
    private float m_BestDistanceTime;
    private bool m_Blocked;
    private float m_LastUpdate;
    private float m_DistanceWalked;
    private Vector3 m_LastPosition;

    // Getting round things the NavMesh does not know about (signposts, fences, animals): step aside, then carry on
    private Vector3 m_ProbePosition;
    private float m_ProbeTime;
    private float m_SidestepUntil;
    private Vector2 m_SidestepDirection;
    private int m_Sidesteps;

    private void Awake()
    {
        Instance = this;
    }

    private static int AreaMask(Player player)
    {
        NavMeshAgent agent = player.Movement.NavAgent;
        return agent != null ? agent.areaMask : NavMesh.AllAreas;
    }

    /// <summary>
    /// Walk to a point. A target with no NavMesh within 5 m is refused when it is near the player (it is off the
    /// walkable ground); further than <see cref="FarDistance"/>, or with {far}, it is accepted, because the tiles there
    /// may not be streamed in yet: the walk follows the road graph and snaps the target once its NavMesh exists.
    /// </summary>
    public void WalkTo(Vector3 target, float tolerance, bool run, float timeoutSeconds, float stuckSeconds, bool far = false)
    {
        Player player = RequirePlayer();
        int areaMask = AreaMask(player);
        bool onNavMesh = NavMesh.SamplePosition(target, out NavMeshHit hit, 5f, areaMask);
        if (!onNavMesh && !far && Flat(player.transform.position, target) < FarDistance)
        {
            throw new ApiException(409, $"no NavMesh within 5m of the target {Fmt(target)}; pick a point on walkable ground (world/sample helps), or pass far=true if its area is not streamed in yet");
        }

        Begin(timeoutSeconds, run);
        m_Mode = Mode.Walk;
        m_Target = target;
        m_NavTarget = onNavMesh ? hit.position : target;
        m_TargetOnNavMesh = onNavMesh;
        m_Tolerance = Mathf.Max(0.1f, tolerance);
        m_StuckSeconds = stuckSeconds;
        m_Corners = null;
        m_Corner = 0;
        m_NextRepath = 0f;
        m_PartialPath = false;
        m_Route = null;
        m_Waypoint = -1;
        m_NextWaypointSelect = 0f;
        m_WaypointsUsed = 0;
        m_Sidesteps = 0;
        m_SidestepUntil = 0f;
        m_ProbePosition = player.transform.position;
        m_ProbeTime = Time.realtimeSinceStartup;
        m_BestDistance = float.PositiveInfinity; // set from the first path, in Update
        Message = $"walking to {Fmt(m_NavTarget)}" + (onNavMesh ? "" : " (no NavMesh there yet: following the road graph)");
    }

    /// <summary>
    /// Move the target of a walk in progress without restarting it: the timeout carries on. For following someone
    /// who moves.
    /// </summary>
    public void Retarget(Vector3 target, float tolerance)
    {
        if (Current != Status.Walking || m_Mode != Mode.Walk || !PlayerManager.TryGetActivePlayer(out Player player) || player == null)
        {
            return;
        }

        bool onNavMesh = NavMesh.SamplePosition(target, out NavMeshHit hit, 5f, AreaMask(player));
        m_Target = target;
        m_NavTarget = onNavMesh ? hit.position : target;
        m_TargetOnNavMesh = onNavMesh;
        m_Tolerance = Mathf.Max(0.1f, tolerance);
        m_NextRepath = 0f;
        // Re-baseline progress: the remaining distance jumps when the target moves
        m_BestDistance = float.PositiveInfinity;
    }

    public void MoveDirection(Vector2 worldDirectionXZ, float seconds, bool run)
    {
        RequirePlayer();
        if (worldDirectionXZ.sqrMagnitude < 0.0001f)
        {
            throw new ApiException(400, "direction must not be zero");
        }

        Begin(seconds, run);
        m_Mode = Mode.Direction;
        m_Direction = worldDirectionXZ.normalized;
        Message = $"moving in direction ({m_Direction.x:0.##}, {m_Direction.y:0.##}) for {seconds:0.#}s";
    }

    /// <summary>Turn on the spot to face a point (facing input with no movement input), up to {seconds}.</summary>
    public void Face(Vector3 point, float seconds)
    {
        RequirePlayer();
        Begin(seconds, false);
        m_Mode = Mode.Face;
        m_Target = point;
        Message = $"turning to face {Fmt(point)}";
    }

    public void Stop(string reason = "stopped by request")
    {
        if (Current == Status.Walking)
        {
            Finish(Status.Stopped, reason);
        }
    }

    /// <summary>Degrees between the player's facing and the direction to a point, on the ground plane.</summary>
    public static float AngleTo(Transform player, Vector3 point)
    {
        Vector3 to = point - player.position;
        to.y = 0f;
        Vector3 forward = player.forward;
        forward.y = 0f;
        return to.sqrMagnitude < 0.0001f ? 0f : Vector3.Angle(forward, to);
    }

    public object Describe()
    {
        Vector3? position = PlayerManager.TryGetActivePlayer(out Player player) ? player.transform.position : (Vector3?)null;
        bool walk = m_Mode == Mode.Walk;
        return new
        {
            status = Current.ToString(),
            message = Message,
            mode = m_Mode switch { Mode.Direction => "direction", Mode.Face => "face", _ => "walk" },
            target = m_Mode == Mode.Direction ? null : Json.V(m_Target),
            navTarget = walk ? Json.V(m_NavTarget) : null,
            targetOnNavMesh = walk ? m_TargetOnNavMesh : (bool?)null,
            distance = walk && position.HasValue ? Json.R(Flat(position.Value, m_NavTarget)) : (float?)null,
            partialPath = m_PartialPath,
            // Long walks: the road-graph node walked to now, and how many were used
            waypoint = walk && m_Waypoint >= 0 ? Json.V(m_WaypointPosition) : null,
            waypointsUsed = walk ? m_WaypointsUsed : (int?)null,
            routeNodes = walk ? m_Route?.Count : null,
            // Times it stepped aside from something solid the NavMesh does not know about
            sidesteps = walk ? m_Sidesteps : (int?)null,
            movementBlocked = m_Blocked,
            elapsed = Current == Status.Idle ? 0f : Json.R(Time.realtimeSinceStartup - m_StartTime),
            distanceWalked = Json.R(m_DistanceWalked),
            position = position.HasValue ? Json.V(position.Value) : null,
            facingAngle = m_Mode == Mode.Face && player != null ? Json.R(AngleTo(player.transform, m_Target)) : (float?)null,
        };
    }

    private void Begin(float timeoutSeconds, bool run)
    {
        Current = Status.Walking;
        m_StartTime = Time.realtimeSinceStartup;
        m_Deadline = m_StartTime + Mathf.Max(0.1f, timeoutSeconds);
        m_BestDistanceTime = m_StartTime;
        m_Blocked = false;
        m_DistanceWalked = 0f;
        m_LastPosition = PlayerManager.TryGetActivePlayer(out Player p) ? p.transform.position : Vector3.zero;
        m_Run = run;
        MoveMode = run ? CharacterMovement.Move.Skip : CharacterMovement.Move.Normal;
        HasInput = false;
    }

    private void Finish(Status status, string message)
    {
        Current = status;
        Message = message;
        HasInput = false;
        Input = Vector2.zero;
        FaceInput = Vector2.zero;
    }

    private void Update()
    {
        if (Current != Status.Walking)
        {
            HasInput = false;
            return;
        }

        if (!PlayerManager.TryGetActivePlayer(out Player player) || player == null)
        {
            Finish(Status.Failed, "the player went away (world unloaded?)");
            return;
        }

        float now = Time.realtimeSinceStartup;
        Vector3 position = player.transform.position;
        m_DistanceWalked += Flat(position, m_LastPosition);
        m_LastPosition = position;

        // Dialogue, cutscenes, menus and teleports stop the game's movement; time spent there is not "stuck"
        m_Blocked = !player.Movement.MovementAllowed();
        float dt = m_LastUpdate > 0f && now - m_LastUpdate < 1f ? now - m_LastUpdate : 0f;
        m_LastUpdate = now;
        if (m_Blocked)
        {
            m_BestDistanceTime = now;
        }

        // A cutscene holds the player: stop steering (quest cutscenes leave movement allowed, so the autopilot would
        // otherwise walk the hobbit through them) and let the walk carry on when it ends; its time does not count
        if (Cutscenes.HoldsPlayer())
        {
            m_Deadline += dt;
            m_BestDistanceTime = now;
            m_NextRepath = now; // re-plan once it is over: a cutscene may have moved the player
            HasInput = false;
            Input = Vector2.zero;
            FaceInput = Vector2.zero;
            return;
        }

        switch (m_Mode)
        {
            case Mode.Direction:
                if (now >= m_Deadline)
                {
                    Finish(Status.Arrived, $"moved for {now - m_StartTime:0.#}s");
                    return;
                }

                Input = m_Direction;
                FaceInput = m_Direction;
                HasInput = true;
                return;

            case Mode.Face:
                UpdateFace(player, now);
                return;

            default:
                UpdateWalk(player, position, now);
                return;
        }
    }

    private void UpdateFace(Player player, float now)
    {
        float angle = AngleTo(player.transform, m_Target);
        if (angle <= FacedAngle)
        {
            Finish(Status.Arrived, $"facing {Fmt(m_Target)} ({angle:0.#}° off) after {now - m_StartTime:0.##}s");
            return;
        }

        if (now >= m_Deadline)
        {
            Finish(Status.TimedOut, $"still {angle:0.#}° off after {now - m_StartTime:0.#}s");
            return;
        }

        Vector3 to = m_Target - player.transform.position;
        Input = Vector2.zero;
        FaceInput = new Vector2(to.x, to.z).normalized;
        HasInput = true;
    }

    private void UpdateWalk(Player player, Vector3 position, float now)
    {
        float distance = Flat(position, m_NavTarget);
        if (distance <= m_Tolerance)
        {
            Finish(Status.Arrived, $"arrived within {distance:0.##}m of {Fmt(m_NavTarget)} after {now - m_StartTime:0.#}s" +
                                   (m_WaypointsUsed > 0 ? $", by {m_WaypointsUsed} road-graph waypoint(s)" : ""));
            return;
        }

        if (now >= m_Deadline)
        {
            Finish(Status.TimedOut, $"timed out {distance:0.##}m from the target" + PathNote());
            return;
        }

        if (now >= m_NextRepath)
        {
            m_NextRepath = now + RepathSeconds;
            Repath(player, position, now);
        }

        Vector3 next = NextCorner(position);

        // Progress is measured along the path, not in a straight line: a path that first leads away from the
        // target (round a building, up to some steps) is still progress
        float remaining = RemainingDistance(position);
        if (remaining < m_BestDistance - StuckProgress)
        {
            m_BestDistance = remaining;
            m_BestDistanceTime = now;
        }
        else if (now - m_BestDistanceTime > m_StuckSeconds)
        {
            Finish(Status.Stuck, $"no progress along the path for {m_StuckSeconds:0.#}s, {distance:0.##}m from the target ({remaining:0.##}m by the path)" + PathNote());
            return;
        }

        Vector3 delta = next - position;
        Vector2 direction = new Vector2(delta.x, delta.z);
        if (direction.sqrMagnitude < 0.0001f)
        {
            HasInput = false;
            return;
        }

        if (Sidestep(player, position, direction.normalized, now))
        {
            return;
        }

        MoveMode = m_Run && remaining > RunSlowdownDistance ? CharacterMovement.Move.Skip : CharacterMovement.Move.Normal;
        Input = direction.normalized;
        FaceInput = Input;
        HasInput = true;
    }

    /// <summary>
    /// When the hobbit has been steering but not moving (pressed against a signpost, a fence post, an animal: solid
    /// things the NavMesh path runs through), walk sideways for a moment, to whichever side has NavMesh, then re-plan.
    /// Returns true while stepping aside.
    /// </summary>
    private bool Sidestep(Player player, Vector3 position, Vector2 direction, float now)
    {
        if (now < m_SidestepUntil)
        {
            MoveMode = CharacterMovement.Move.Normal;
            Input = m_SidestepDirection;
            FaceInput = m_SidestepDirection;
            HasInput = true;
            return true;
        }

        if (m_Blocked || !HasInput)
        {
            m_ProbePosition = position;
            m_ProbeTime = now;
            return false;
        }

        if (now - m_ProbeTime < BlockedProbeSeconds)
        {
            return false;
        }

        bool stuck = Flat(position, m_ProbePosition) < BlockedProbeDistance;
        m_ProbePosition = position;
        m_ProbeTime = now;
        if (!stuck)
        {
            return false;
        }

        // Alternate sides, starting with the one that has more open NavMesh
        int areaMask = AreaMask(player);
        float Open(float angle)
        {
            Vector2 d = Rotate(direction, angle);
            Vector3 end = position + new Vector3(d.x, 0f, d.y) * 1.5f;
            return NavMesh.Raycast(position, end, out NavMeshHit hit, areaMask) ? hit.distance : 1.5f;
        }

        float left = Open(75f);
        float right = Open(-75f);
        float side = left >= right ? 75f : -75f;
        if (m_Sidesteps % 2 == 1)
        {
            side = -side;
        }

        m_Sidesteps++;
        m_SidestepDirection = Rotate(direction, side);
        m_SidestepUntil = now + SidestepSeconds;
        m_NextRepath = m_SidestepUntil; // re-plan from wherever the step ends
        Input = m_SidestepDirection;
        FaceInput = m_SidestepDirection;
        HasInput = true;
        return true;
    }

    private static Vector2 Rotate(Vector2 v, float degrees)
    {
        float r = degrees * Mathf.Deg2Rad;
        float c = Mathf.Cos(r);
        float s = Mathf.Sin(r);
        return new Vector2(v.x * c - v.y * s, v.x * s + v.y * c);
    }

    private string PathNote()
    {
        if (!m_TargetOnNavMesh)
        {
            return " (the target has no NavMesh yet: its area is not streamed in, or it is off the walkable ground)";
        }

        return m_PartialPath ? " (the NavMesh path only reaches part of the way)" : "";
    }

    private void Repath(Player player, Vector3 position, float now)
    {
        int areaMask = AreaMask(player);
        Vector3 start = NavMesh.SamplePosition(position, out NavMeshHit startHit, 2f, areaMask) ? startHit.position : position;

        // The target's tiles may have streamed in since the walk started
        if (!m_TargetOnNavMesh && NavMesh.SamplePosition(m_Target, out NavMeshHit targetHit, 5f, areaMask))
        {
            m_NavTarget = targetHit.position;
            m_TargetOnNavMesh = true;
            m_BestDistance = float.PositiveInfinity;
        }

        NavMeshPath path = new NavMeshPath();
        bool found = m_TargetOnNavMesh && NavMesh.CalculatePath(start, m_NavTarget, areaMask, path) && path.status != NavMeshPathStatus.PathInvalid && path.corners.Length > 0;
        if (found && path.status == NavMeshPathStatus.PathComplete)
        {
            UsePath(path, partial: false);
            if (m_Waypoint >= 0)
            {
                m_Waypoint = -1; // a straight path exists now: leave the road graph
                m_BestDistance = float.PositiveInfinity;
            }

            return;
        }

        // Partial or no path: walk the road graph towards the target
        if (TryWaypointPath(player, start, areaMask, now, out NavMeshPath waypointPath))
        {
            UsePath(waypointPath, partial: true);
            return;
        }

        if (found)
        {
            UsePath(path, partial: true);
        }
        // On failure keep the previous path; with none, NextCorner heads straight for the target
    }

    private void UsePath(NavMeshPath path, bool partial)
    {
        m_Corners = path.corners;
        m_Corner = 1; // corners[0] is the start of the path, where the player already is
        m_PartialPath = partial;
    }

    /// <summary>
    /// A complete NavMesh path to the furthest road-graph node ahead (within <see cref="WaypointReach"/>), on the
    /// game's route from the player to the target. Re-chosen every few seconds and when the current one is near.
    /// </summary>
    private bool TryWaypointPath(Player player, Vector3 start, int areaMask, float now, out NavMeshPath result)
    {
        result = null;
        Vector3 position = player.transform.position;
        if (m_Route == null || Flat(m_RouteTarget, m_Target) > 5f)
        {
            m_Route = RoadGraph.Route(position, m_Target);
            m_RouteTarget = m_Target;
            m_Waypoint = -1;
        }

        if (m_Route == null || m_Route.Count == 0)
        {
            return false;
        }

        bool reselect = m_Waypoint < 0 || now >= m_NextWaypointSelect || Flat(position, m_WaypointPosition) < 6f;
        if (!reselect)
        {
            NavMeshPath keep = new NavMeshPath();
            if (NavMesh.CalculatePath(start, m_WaypointPosition, areaMask, keep) && keep.status == NavMeshPathStatus.PathComplete)
            {
                result = keep;
                return true;
            }
        }

        m_NextWaypointSelect = now + WaypointReselectSeconds;

        // Furthest node first; never go back to a node before the current one
        int from = Mathf.Max(0, m_Waypoint);
        for (int i = m_Route.Count - 1; i >= from; i--)
        {
            Vector3 node = m_Route[i];
            if (Flat(node, position) > WaypointReach)
            {
                continue;
            }

            if (!NavMesh.SamplePosition(node, out NavMeshHit hit, 3f, areaMask))
            {
                continue;
            }

            // A node the player is already at is no way forward
            if (Flat(hit.position, position) < (i < m_Route.Count - 1 ? 4f : 1.5f))
            {
                continue;
            }

            NavMeshPath candidate = new NavMeshPath();
            if (!NavMesh.CalculatePath(start, hit.position, areaMask, candidate) || candidate.status != NavMeshPathStatus.PathComplete || candidate.corners.Length == 0)
            {
                continue;
            }

            if (i != m_Waypoint)
            {
                m_WaypointsUsed++;
                m_BestDistance = float.PositiveInfinity;
            }

            m_Waypoint = i;
            m_WaypointPosition = hit.position;
            result = candidate;
            return true;
        }

        return false;
    }

    private Vector3 NextCorner(Vector3 position)
    {
        Vector3[] corners = m_Corners;
        if (corners == null || corners.Length == 0)
        {
            return m_NavTarget;
        }

        // Only ever move forward along the path: a corner counts as done once the player is within reach of it
        // or has gone past it (the hobbit turns gradually, so it can sweep by a corner without touching it).
        // Turning back to an earlier corner makes the hobbit circle it.
        m_Corner = Mathf.Clamp(m_Corner, 0, corners.Length - 1);
        while (m_Corner < corners.Length - 1 && CornerDone(position, corners, m_Corner))
        {
            m_Corner++;
        }

        return corners[m_Corner];
    }

    /// <summary>
    /// Horizontal distance still to walk: along the path to its end, then (when the path stops short: a waypoint or a
    /// partial path) on along the road graph, or straight, to the target.
    /// </summary>
    private float RemainingDistance(Vector3 position)
    {
        Vector3[] corners = m_Corners;
        if (corners == null || corners.Length == 0)
        {
            return Flat(position, m_NavTarget);
        }

        int i = Mathf.Clamp(m_Corner, 0, corners.Length - 1);
        float length = Flat(position, corners[i]);
        for (; i < corners.Length - 1; i++)
        {
            length += Flat(corners[i], corners[i + 1]);
        }

        if (m_Waypoint >= 0 && m_Route != null && m_Waypoint < m_Route.Count)
        {
            for (int n = m_Waypoint; n < m_Route.Count - 1; n++)
            {
                length += Flat(m_Route[n], m_Route[n + 1]);
            }

            return length + Flat(m_Route[m_Route.Count - 1], m_NavTarget);
        }

        return length + Flat(corners[corners.Length - 1], m_NavTarget);
    }

    private static bool CornerDone(Vector3 position, Vector3[] corners, int index)
    {
        Vector3 corner = corners[index];
        if (Flat(position, corner) <= CornerReachedDistance)
        {
            return true;
        }

        if (index == 0)
        {
            return true; // the start of the path
        }

        // Past the corner: beyond it along the segment that leads to it
        Vector3 previous = corners[index - 1];
        Vector2 segment = new Vector2(corner.x - previous.x, corner.z - previous.z);
        Vector2 beyond = new Vector2(position.x - corner.x, position.z - corner.z);
        return Vector2.Dot(segment, beyond) > 0f;
    }

    private static Player RequirePlayer()
    {
        if (!PlayerManager.TryGetActivePlayer(out Player player) || player == null)
        {
            throw new ApiException(409, "no active player: load a world first");
        }

        return player;
    }

    internal static float Flat(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x;
        float dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    internal static string Fmt(Vector3 v) => $"({v.x:0.##}, {v.y:0.##}, {v.z:0.##})";
}

/// <summary>Injects the autopilot's input just before the game consumes movement input for the frame.</summary>
[HarmonyPatch(typeof(PlayerMovement), nameof(PlayerMovement.ScriptUpdate))]
internal static class PlayerMovement_ScriptUpdate_Patch
{
    private static void Prefix(PlayerMovement __instance)
    {
        if (!Autopilot.HasInput)
        {
            return;
        }

        if (!PlayerManager.TryGetActivePlayer(out Player player) || player == null || player.Movement != __instance)
        {
            return; // never steer remote hobbits
        }

        // Facing input with no movement input turns the hobbit on the spot (PlayerMovement.ManualMove)
        __instance.m_MoveInput = Autopilot.Input;
        __instance.m_FaceInput = Autopilot.FaceInput;
        __instance.m_MoveModeInput = Autopilot.MoveMode;
    }
}
