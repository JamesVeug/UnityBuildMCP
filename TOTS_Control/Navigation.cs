using System;
using System.Collections.Generic;
using System.Linq;
using TotS;
using TotS.Areas;
using TotS.Character.NPCCharacter;
using TotS.Input;
using TotS.Navigation;
using TotS.Quests;
using TotS.World;
using UnityEngine;
using UnityEngine.AI;
using WW;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// The game's road graph (<see cref="NavigationGraph"/>): the signposted network the map's guidance path follows. It
/// covers the whole world whatever is streamed in, so long walks use it for waypoints.
/// </summary>
internal static class RoadGraph
{
    private static NavigationGraph s_Graph;

    public static NavigationGraph Graph()
    {
        if (s_Graph == null)
        {
            s_Graph = Object.FindObjectOfType<NavigationGraph>();
        }

        return s_Graph;
    }

    /// <summary>Node positions from the node nearest <paramref name="from"/> to the one nearest <paramref name="to"/>, or null without a graph or route.</summary>
    public static List<Vector3> Route(Vector3 from, Vector3 to)
    {
        NavigationGraph graph = Graph();
        if (graph == null || graph.m_Nodes == null)
        {
            return null;
        }

        NavigationGraphNode start = graph.FindClosestNode(from);
        NavigationGraphNode end = graph.FindClosestNode(to);
        if (start == null || end == null)
        {
            return null;
        }

        TotS.Navigation.Path path = graph.FindPath(start, end);
        return path.IsValid ? path.Nodes.Select(n => n.Position).ToList() : null;
    }

    public static float Length(IList<Vector3> points)
    {
        float length = 0f;
        for (int i = 0; i < points.Count - 1; i++)
        {
            length += Autopilot.Flat(points[i], points[i + 1]);
        }

        return length;
    }
}

/// <summary>Something to walk to (and maybe interact with): an NPC, an interactable object, a map place, or a point.</summary>
internal sealed class Target
{
    public string Kind;
    public string Name;
    public NPCConfig Config;   // primary-cast NPC
    public NPCHub Hub;         // tertiary NPC (no config lookup)
    public Transform Transform; // object or place
    public Vector3 Point;
    public string Source;       // how it was chosen (objective: the step text)

    public bool IsCharacter => Config != null || Hub != null;

    /// <summary>The live NPC object, if there is one now.</summary>
    public NPCHub LiveHub()
    {
        if (Hub != null)
        {
            return Hub;
        }

        return Config != null && Singleton<NPCManager>.TryGetInstance(out NPCManager npcs) && npcs.TryGetNPC(Config, out NPCHub hub) && hub != null ? hub : null;
    }

    /// <summary>Where the target is now. NPCs move on their schedules, so this is read again every frame.</summary>
    public bool TryPosition(out Vector3 position, out string note)
    {
        note = null;
        NPCHub hub = LiveHub();
        if (hub != null)
        {
            position = hub.transform.position;
            return true;
        }

        if (Config != null)
        {
            // Not spawned: where the game says they are (their scenario's location, or their spawn location)
            Vector3? where = Npcs.UnspawnedPosition(Config, out note);
            position = where ?? Vector3.zero;
            return where.HasValue;
        }

        if (Kind == "npc")
        {
            position = Vector3.zero;
            note = "the NPC went away (despawned)";
            return false;
        }

        if (Transform != null)
        {
            position = Transform.position;
            return true;
        }

        if (Kind == "point")
        {
            position = Point;
            return true;
        }

        position = Vector3.zero;
        note = "the target went away (unloaded?)";
        return false;
    }

    /// <summary>Whether the game's highlighted interactable is (part of) this target. Places and points own whatever is in reach.</summary>
    public bool Owns(InputManager.IInteractable touched)
    {
        if (touched == null || touched.GameObject == null)
        {
            return false;
        }

        Transform t = touched.GameObject.transform;
        NPCHub hub = LiveHub();
        if (hub != null)
        {
            return t == hub.transform || t.IsChildOf(hub.transform) || hub.transform.IsChildOf(t);
        }

        if (Kind == "object" && Transform != null)
        {
            return t == Transform || t.IsChildOf(Transform) || Transform.IsChildOf(t);
        }

        return Kind == "place" || Kind == "point";
    }

    public object Describe(Vector3? from)
    {
        bool found = TryPosition(out Vector3 position, out string note);
        NPCHub hub = LiveHub();
        return new
        {
            kind = Kind,
            name = Name,
            source = Source,
            spawned = IsCharacter ? hub != null : (bool?)null,
            path = hub != null ? Json.Path(hub.transform) : Transform != null ? Json.Path(Transform) : null,
            position = found ? Json.V(position) : null,
            distance = found && from.HasValue ? Json.R(Autopilot.Flat(from.Value, position)) : (float?)null,
            note,
        };
    }
}

/// <summary>NPC lookups: the primary cast from <see cref="NPCManager"/> (spawned or not), plus any other NPC in the world (tertiary villagers).</summary>
internal static class Npcs
{
    private static NPCManager Manager() =>
        Singleton<NPCManager>.TryGetInstance(out NPCManager npcs) ? npcs : throw new ApiException(409, "no NPC manager: load a world first");

    private static string Safe(Func<string> get)
    {
        try
        {
            return get();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static T SafeValue<T>(Func<T> get) where T : struct
    {
        try
        {
            return get();
        }
        catch (Exception)
        {
            return default;
        }
    }

    /// <summary>Where an NPC that is not in the world now is: their current scenario's place (or spawn place) if its map location is loaded.</summary>
    public static Vector3? UnspawnedPosition(NPCConfig config, out string note)
    {
        note = null;
        try
        {
            NPCManager npcs = Manager();
            WorldSystemIdentifier where = npcs.GetCurrentNPCLocation(config);
            if (where != null && Singleton<MapLocationManager>.Instance.TryGetMapLocationLocation(where, out Location location) && location.Position != Vector3.zero)
            {
                return location.Position;
            }

            Vector3 spawn = config.Location.Position;
            if (spawn != Vector3.zero)
            {
                return spawn;
            }

            note = "not in the world now, and the map location of where they are (" + (where != null ? where.name : "unknown") + ") is not loaded";
        }
        catch (Exception e)
        {
            note = "no position: " + e.GetType().Name + ": " + e.Message;
        }

        return null;
    }

    private sealed class Entry
    {
        public NPCConfig Config;
        public NPCHub Hub;
        public string Name;
        public string[] Keys;
    }

    private static List<Entry> All()
    {
        NPCManager npcs = Manager();
        List<Entry> entries = new();
        HashSet<NPCHub> seen = new();
        foreach (NPCConfig config in npcs.GetIDsOfAllNPCs())
        {
            if (config == null)
            {
                continue;
            }

            NPCHub hub = npcs.TryGetNPC(config, out NPCHub h) && h != null ? h : null;
            if (hub != null)
            {
                seen.Add(hub);
            }

            string name = Safe(() => config.DisplayNameLocalized);
            entries.Add(new Entry
            {
                Config = config,
                Hub = hub,
                Name = name,
                Keys = new[] { name, config.ID, config.name, hub != null ? hub.name : null },
            });
        }

        // Tertiary villagers, animals and anyone else with an NPCHub in the world. Pooled instances wait far below the
        // world (y = -10000): they are not in it
        foreach (NPCHub hub in Object.FindObjectsOfType<NPCHub>())
        {
            if (hub == null || seen.Contains(hub) || hub.transform.position.y < -1000f)
            {
                continue;
            }

            string name = Safe(() => hub.Name);
            entries.Add(new Entry { Hub = hub, Name = string.IsNullOrEmpty(name) ? hub.name : name, Keys = new[] { name, hub.name } });
        }

        return entries;
    }

    /// <summary>0 = exact match on a key, 1 = a key starts with the text, 2 = contains it, -1 = no match.</summary>
    private static int Match(Entry entry, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 2;
        }

        int best = -1;
        foreach (string key in entry.Keys)
        {
            if (string.IsNullOrEmpty(key))
            {
                continue;
            }

            int score = string.Equals(key, text, StringComparison.OrdinalIgnoreCase) ? 0
                : key.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 1
                : key.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ? 2
                : -1;
            if (score >= 0 && (best < 0 || score < best))
            {
                best = score;
            }
        }

        return best;
    }

    private static IEnumerable<(Entry entry, int score)> Matching(string text, Vector3? from, bool all = true) =>
        All()
            .Where(e => all || e.Config != null)
            .Select(e => (entry: e, score: Match(e, text)))
            .Where(p => p.score >= 0)
            .OrderBy(p => p.score)
            .ThenByDescending(p => p.entry.Hub != null)
            .ThenBy(p => from.HasValue && p.entry.Hub != null ? Autopilot.Flat(from.Value, p.entry.Hub.transform.position) : float.MaxValue);

    /// <summary>
    /// GET /npcs {name, limit: 20, all}: NPCs whose name, id or object name contains the text; best match, then spawned,
    /// then nearest first. Without a name only the primary cast is listed, unless {all: true}.
    /// </summary>
    public static object Find(HttpRequest request)
    {
        string text = request.Str("name");
        int limit = Mathf.Clamp(request.Int("limit", 20), 1, 200);
        Vector3? from = PlayerManager.TryGetActivePlayer(out Player player) ? player.transform.position : (Vector3?)null;
        NPCManager npcs = Manager();
        List<(Entry entry, int score)> matches = Matching(text, from, all: text != null || request.Bool("all", false)).ToList();

        return new
        {
            total = matches.Count,
            npcs = matches.Take(limit).Select(m => Describe(m.entry, npcs, from)).ToList(),
        };
    }

    private static object Describe(Entry entry, NPCManager npcs, Vector3? from)
    {
        NPCConfig config = entry.Config;
        NPCHub hub = entry.Hub;
        string note = null;
        Vector3? position = hub != null ? hub.transform.position : config != null ? UnspawnedPosition(config, out note) : null;
        WorldSystemIdentifier where = config != null ? SafeRef(() => npcs.GetCurrentNPCLocation(config)) : null;
        object walkTo = position.HasValue && NavMesh.SamplePosition(position.Value, out NavMeshHit hit, 3f, NavMesh.AllAreas) ? Json.V(hit.position) : null;

        return new
        {
            name = entry.Name,
            id = config != null ? config.ID : null,
            // primary: the named cast (NPCManager); villager: a tertiary hobbit; other: animals and the rest
            kind = config != null ? "primary" : hub != null && hub.name.IndexOf("Tertiary", StringComparison.OrdinalIgnoreCase) >= 0 ? "villager" : "other",
            // In the world now: the position is where they stand. Otherwise where the game places them (not walkable yet if that area is not streamed in)
            spawned = hub != null,
            asleep = config != null ? SafeValue(() => npcs.NPCIsAsleep(config)) : (bool?)null,
            metPlayer = config != null ? SafeValue(() => config.HasMetPlayer) : (bool?)null,
            objectName = hub != null ? hub.name : null,
            path = hub != null ? Json.Path(hub.transform) : null,
            position = position.HasValue ? Json.V(position.Value) : null,
            rotationY = hub != null ? Json.R(hub.transform.eulerAngles.y) : (float?)null,
            distance = position.HasValue && from.HasValue ? Json.R(Autopilot.Flat(from.Value, position.Value)) : (float?)null,
            // Nearest NavMesh point within 3 m; null when their area is not streamed in. player_interact_with walks up to them
            walkTo,
            location = where != null ? new { id = where.name, name = Untranslated(Safe(() => where.DisplayNameLocalized)) } : null,
            scenario = config != null ? Safe(() => npcs.GetActiveScenario(config)?.DebugName) : Safe(() => hub.ScenarioReceiver?.CurrentScenario?.DebugName),
            note,
        };
    }

    /// <summary>Null for an untranslated name (the game returns the key, "..._Location.DisplayName").</summary>
    internal static string Untranslated(string name) =>
        string.IsNullOrEmpty(name) || name.EndsWith(".DisplayName", StringComparison.Ordinal) ? null : name;

    private static T SafeRef<T>(Func<T> get) where T : class
    {
        try
        {
            return get();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The best NPC for a name, as a walk target.</summary>
    public static Target Resolve(string text)
    {
        Vector3? from = PlayerManager.TryGetActivePlayer(out Player player) ? player.transform.position : (Vector3?)null;
        (Entry entry, int score) best = Matching(text, from).FirstOrDefault();
        if (best.entry == null)
        {
            throw new ApiException(404, $"no NPC matches '{text}'; GET /npcs lists them");
        }

        return new Target { Kind = "npc", Name = best.entry.Name, Config = best.entry.Config, Hub = best.entry.Config == null ? best.entry.Hub : null };
    }

    public static Target FromConfig(NPCConfig config, string source) =>
        new() { Kind = "npc", Name = Safe(() => config.DisplayNameLocalized) ?? config.name, Config = config, Source = source };
}

/// <summary>Finds walk targets other than NPCs: interactable objects, map places, the tracked quest step's targets.</summary>
internal static class Targets
{
    /// <summary>The target a request names: {npc}, {object}, {place}, {objective: true} or {x, y, z}.</summary>
    public static Target FromRequest(HttpRequest request, bool interact)
    {
        if (request.Has("npc"))
        {
            return Npcs.Resolve(request.Str("npc"));
        }

        if (request.Has("object"))
        {
            return InteractableObject(request.Str("object"), interact);
        }

        if (request.Has("place"))
        {
            return Place(request.Str("place"));
        }

        if (request.Bool("objective", false))
        {
            return Objective(request.Int("index", 0));
        }

        if (request.Has("name"))
        {
            // Any of them: an NPC first, then an object, then a place
            string name = request.Str("name");
            try
            {
                return Npcs.Resolve(name);
            }
            catch (ApiException)
            {
                // not an NPC
            }

            try
            {
                return InteractableObject(name, interact);
            }
            catch (ApiException)
            {
                return Place(name);
            }
        }

        if (request.Has("x") && request.Has("z"))
        {
            Vector3 point = new(request.Float("x"), request.Float("y", 0f), request.Float("z"));
            return new Target { Kind = "point", Name = Autopilot.Fmt(point), Point = point };
        }

        throw new ApiException(400, "give {npc}, {object}, {place}, {name} (any of those), {objective: true}, or {x, y, z}");
    }

    /// <summary>An interactable whose object name or hierarchy path contains the text, nearest first; any object if none (when not interacting).</summary>
    public static Target InteractableObject(string text, bool interact)
    {
        Vector3? from = PlayerManager.TryGetActivePlayer(out Player player) ? player.transform.position : (Vector3?)null;
        float Distance(Transform t) => from.HasValue ? Vector3.Distance(from.Value, t.position) : 0f;
        bool Matches(Transform t) => t.name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 || (text.Contains("/") && Json.Path(t) == text);

        Interactable best = Object.FindObjectsOfType<Interactable>()
            .Where(i => i != null && i.isActiveAndEnabled && i.GetComponentInParent<NPCHub>() == null && Matches(i.transform))
            .OrderBy(i => Distance(i.transform))
            .FirstOrDefault();
        if (best != null)
        {
            return new Target { Kind = "object", Name = best.name, Transform = best.transform };
        }

        if (!interact)
        {
            Transform any = Object.FindObjectsOfType<Transform>().Where(Matches).OrderBy(Distance).FirstOrDefault();
            if (any != null)
            {
                return new Target { Kind = "object", Name = any.name, Transform = any };
            }
        }

        throw new ApiException(404, $"no interactable object matches '{text}' (world_find searches every object)");
    }

    /// <summary>
    /// Why the game will not highlight an object's <see cref="Interactable"/> whatever the player does: an active
    /// <see cref="BlockInteraction"/> switches it off (story locks), the component is off, or its colliders are. Null if none.
    /// </summary>
    public static string InteractableProblem(Transform target)
    {
        if (target == null)
        {
            return null;
        }

        Interactable interactable = target.GetComponentInChildren<Interactable>(true) ?? target.GetComponentInParent<Interactable>();
        if (interactable == null)
        {
            return null;
        }

        BlockInteraction block = Object.FindObjectsOfType<BlockInteraction>().FirstOrDefault(b => b != null && b.m_Interactable == interactable);
        if (block != null)
        {
            return $"the game blocks it: {Json.Path(block.transform)} (BlockInteraction) switches its Interactable off while it is active";
        }

        if (!interactable.gameObject.activeInHierarchy)
        {
            return "its Interactable's object is inactive";
        }

        if (!interactable.enabled)
        {
            return "its Interactable is switched off";
        }

        if (!interactable.m_CollidersEnabled)
        {
            return "its colliders are switched off";
        }

        // The touch sphere only finds colliders whose GameCollider leads to the Interactable
        List<Collider> own = interactable.GetComponentsInChildren<Collider>(true)
            .Where(c => c.GetComponent<GameCollider>() is { } g && g.Interactable == interactable)
            .ToList();
        if (own.Count > 0 && !own.Any(c => c.enabled && c.gameObject.activeInHierarchy))
        {
            return $"its interaction collider is switched off ({string.Join(", ", own.Select(c => c.name))}): the game has not made it usable yet";
        }

        return null;
    }

    /// <summary>
    /// Whether the game would touch (highlight) <paramref name="target"/> for a player standing at <paramref name="stand"/>
    /// facing <paramref name="facing"/>: the game's own test (<c>InteractionInput.GetGamePadTouchedInteractable</c>, which
    /// it also runs with a mouse outside decorate mode), a sphere one step in front of the feet and a line from there to the
    /// collider that nothing on its blocking layers cuts. It does not weigh rivals (another interactable nearer or of higher
    /// priority). Null when it cannot tell (no target or no interaction input).
    /// </summary>
    public static bool? InReachFrom(Interactable target, Vector3 stand, Vector3 facing)
    {
        InteractionInput input = InputManager.Instance != null ? InputManager.Instance.Interaction : null;
        if (target == null || input == null || input.m_GamePad == null)
        {
            return null;
        }

        Vector3 forward = facing - stand;
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.0001f)
        {
            return null;
        }

        Vector3 touch = stand + forward.normalized * input.m_GamePad.TargetDistance;
        Collider[] hits = Physics.OverlapSphere(touch + new Vector3(0f, 0.5f, 0f), input.m_GamePad.TargetRadius, input.m_InteractableLayerMask, QueryTriggerInteraction.Collide);
        foreach (Collider collider in hits)
        {
            Interactable owner = collider.TryGetComponent(out GameCollider game) ? game.Interactable : collider.GetComponentInParent<Interactable>();
            if (owner != target)
            {
                continue;
            }

            Vector3 closest = input.GetClosestPoint(collider, touch);
            if (!Physics.Raycast(new Ray(touch, closest - touch), out _, Vector3.Distance(touch, closest), input.m_InteractionBlockingLayerMask))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The raw facts behind <see cref="InteractableProblem"/>: the Interactable's switches and its colliders.</summary>
    public static object InteractableState(Transform target)
    {
        Interactable interactable = target == null ? null : target.GetComponentInChildren<Interactable>(true) ?? target.GetComponentInParent<Interactable>();
        if (interactable == null)
        {
            return null;
        }

        List<Collider> colliders = interactable.GetComponentsInChildren<Collider>(true).ToList();
        return new
        {
            path = Json.Path(interactable.transform),
            active = interactable.gameObject.activeInHierarchy,
            enabled = interactable.enabled,
            collidersEnabled = interactable.m_CollidersEnabled,
            locked = interactable.Locked,
            colliders = colliders.Select(c => new { path = Json.Path(c.transform), enabled = c.enabled && c.gameObject.activeInHierarchy, layer = LayerMask.LayerToName(c.gameObject.layer), trigger = c.isTrigger }).Take(6).ToList(),
            blockers = Object.FindObjectsOfType<BlockInteraction>().Where(b => b != null && b.m_Interactable == interactable).Select(b => Json.Path(b.transform)).ToList(),
            problem = InteractableProblem(target),
        };
    }

    /// <summary>A loaded map place (MapLocation) by its identifier or localised name.</summary>
    public static Target Place(string text)
    {
        if (!Singleton<MapLocationManager>.TryGetInstance(out MapLocationManager manager))
        {
            throw new ApiException(409, "no map location manager: load a world first");
        }

        Vector3? from = PlayerManager.TryGetActivePlayer(out Player player) ? player.transform.position : (Vector3?)null;
        MapLocation best = manager.ActiveMapLocations
            .Where(l => l != null && l.Identifier != null)
            .Select(l => (location: l, score: PlaceScore(l, text)))
            .Where(p => p.score >= 0)
            .OrderBy(p => p.score)
            .ThenBy(p => from.HasValue ? Vector3.Distance(from.Value, p.location.transform.position) : 0f)
            .Select(p => p.location)
            .FirstOrDefault();
        if (best == null)
        {
            throw new ApiException(404, $"no loaded map place matches '{text}'");
        }

        return new Target { Kind = "place", Name = PlaceName(best), Transform = best.transform };
    }

    /// <summary>
    /// NavMesh points 0.8-1.7 m from an object, at or below its height (the touch sphere is in front of the player at
    /// about waist height, so a point above a low object cannot reach it; objects often sit on a step or bank below a
    /// path, so up to 1.4 m below is fine), best first: shortest complete path from the player, near its height, its
    /// front side. The nearest NavMesh point when there are none.
    /// </summary>
    public static List<Vector3> StandPoints(Transform obj, Vector3 position, Player player, out string how)
    {
        NavMeshAgent agent = player.Movement.NavAgent;
        int areaMask = agent != null ? agent.areaMask : NavMesh.AllAreas;
        Vector3 from = player.transform.position;
        Vector3 start = NavMesh.SamplePosition(from, out NavMeshHit startHit, 2f, areaMask) ? startHit.position : from;
        Vector3 forward = obj != null ? new Vector3(obj.forward.x, 0f, obj.forward.z).normalized : Vector3.zero;

        List<(Vector3 point, float score, bool complete)> found = new();
        foreach (float radius in new[] { 0.8f, 1.2f, 1.7f })
        {
            for (int i = 0; i < 12; i++)
            {
                float angle = i * 30f * Mathf.Deg2Rad;
                Vector3 direction = new(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                if (!NavMesh.SamplePosition(position + direction * radius, out NavMeshHit hit, 1.25f, areaMask))
                {
                    continue;
                }

                float dy = hit.position.y - position.y;
                if (dy < -1.4f || dy > 0.4f || Autopilot.Flat(hit.position, position) < 0.5f)
                {
                    continue;
                }

                // Several directions snap to the same NavMesh point
                if (found.Any(f => Vector3.Distance(f.point, hit.position) < 0.3f))
                {
                    continue;
                }

                NavMeshPath path = new NavMeshPath();
                bool complete = NavMesh.CalculatePath(start, hit.position, areaMask, path) && path.status == NavMeshPathStatus.PathComplete;
                float score = (complete ? RoadGraph.Length(path.corners) : 1000f + Autopilot.Flat(from, hit.position))
                              + radius * 2f
                              + Mathf.Abs(dy) * 3f
                              - (Vector3.Dot(forward, direction) > 0.5f ? 1.5f : 0f);
                found.Add((hit.position, score, complete));
            }
        }

        if (found.Count > 0)
        {
            found.Sort((a, b) => a.score.CompareTo(b.score));
            // Some objects can be touched from a few of these points only (the kitchen pantry: from inside its nook), and
            // the 8 nearest by path can all miss them: put the points the game's own touch test reaches from first
            Interactable interactable = obj != null ? obj.GetComponentInChildren<Interactable>(true) ?? obj.GetComponentInParent<Interactable>() : null;
            List<bool?> reach = found.Select(f => InReachFrom(interactable, f.point, position)).ToList();
            int reachable = reach.Count(r => r == true);
            List<Vector3> points = found.Select((f, i) => (f.point, first: reach[i] == true ? 0 : 1))
                .OrderBy(p => p.first) // stable: by score within each group
                .Select(p => p.point)
                .Take(8)
                .ToList();
            how = $"{found.Count} beside it, best {(found[0].complete ? "with a complete path" : "with no complete path yet")}" +
                  (reach.Any(r => r.HasValue) ? $", the game's touch reaches it from {reachable}" : "");
            return points;
        }

        if (NavMesh.SamplePosition(position, out NavMeshHit near, 5f, areaMask))
        {
            how = "no NavMesh beside it at its height: the nearest NavMesh point";
            return new List<Vector3> { near.position };
        }

        how = "no NavMesh near it (not streamed in?): its own position";
        return new List<Vector3> { position };
    }

    /// <summary>GET /places {name, limit: 30}: the loaded map places (MapLocation), best match then nearest first.</summary>
    public static object ListPlaces(HttpRequest request)
    {
        if (!Singleton<MapLocationManager>.TryGetInstance(out MapLocationManager manager))
        {
            throw new ApiException(409, "no map location manager: load a world first");
        }

        string text = request.Str("name");
        int limit = Mathf.Clamp(request.Int("limit", 30), 1, 500);
        Vector3? from = PlayerManager.TryGetActivePlayer(out Player player) ? player.transform.position : (Vector3?)null;
        var places = manager.ActiveMapLocations
            .Where(l => l != null && l.Identifier != null)
            .Select(l => (location: l, score: text == null ? 0 : PlaceScore(l, text)))
            .Where(p => p.score >= 0)
            .OrderBy(p => p.score)
            .ThenBy(p => from.HasValue ? Vector3.Distance(from.Value, p.location.transform.position) : 0f)
            .ToList();

        return new
        {
            current = MapLocation.CurrentLocation,
            total = places.Count,
            places = places.Take(limit).Select(p =>
            {
                Vector3 position = p.location.transform.position;
                return new
                {
                    name = PlaceName(p.location),
                    identifier = p.location.Identifier.name,
                    unlocked = p.location.IsUnlocked,
                    position = Json.V(position),
                    distance = from.HasValue ? Json.R(Autopilot.Flat(from.Value, position)) : (float?)null,
                    walkTo = NavMesh.SamplePosition(position, out NavMeshHit hit, 3f, NavMesh.AllAreas) ? Json.V(hit.position) : null,
                };
            }).ToList(),
        };
    }

    private static string PlaceName(MapLocation location)
    {
        try
        {
            // Untranslated identifiers come back as their key ("..._Location.DisplayName")
            string name = location.Identifier.DisplayNameLocalized;
            return string.IsNullOrEmpty(name) || name.EndsWith(".DisplayName", StringComparison.Ordinal) ? location.Identifier.name : name;
        }
        catch (Exception)
        {
            return location.Identifier.name;
        }
    }

    private static int PlaceScore(MapLocation location, string text)
    {
        string[] keys = { PlaceName(location), location.Identifier.name, location.name };
        int best = -1;
        foreach (string key in keys.Where(k => !string.IsNullOrEmpty(k)))
        {
            int score = string.Equals(key, text, StringComparison.OrdinalIgnoreCase) ? 0 : key.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : -1;
            if (score >= 0 && (best < 0 || score < best))
            {
                best = score;
            }
        }

        return best;
    }

    /// <summary>
    /// The tracked step's targets (what the HUD shows: the pinned tale's first active step with text): its characters
    /// first, then its places. {index} picks one.
    /// </summary>
    public static Target Objective(int index)
    {
        List<Target> targets = ObjectiveTargets(out string step);
        if (targets.Count == 0)
        {
            throw new ApiException(409, step == null
                ? "no tracked quest step (between two steps the tracker is briefly empty: quest_wait, then retry)"
                : $"the tracked step \"{step}\" has no characters or places to walk to");
        }

        if (index < 0 || index >= targets.Count)
        {
            throw new ApiException(400, $"index {index} is out of range: the tracked step has {targets.Count} target(s)");
        }

        return targets[index];
    }

    public static List<Target> ObjectiveTargets(out string stepText)
    {
        stepText = null;
        if (!Singleton<TaskTrackerManager>.TryGetInstance(out TaskTrackerManager tracker))
        {
            throw new ApiException(409, "no quest tracker: load a world first");
        }

        ulong pinned = tracker.m_PinnedQuestTracker.ArticyID;
        TaskTrackerManager.RootQuestTracker root = tracker.RootTrackers.FirstOrDefault(r => pinned != 0 && r.ArticyID == pinned);
        TaskTrackerManager.StepQuestTracker step = root?.AllActiveStepChildren.FirstOrDefault(s => Quests.Localize(s.DescriptionKey) != null);
        List<Target> targets = new();
        if (step == null)
        {
            return targets;
        }

        stepText = Quests.Localize(step.DescriptionKey);
        if (step.m_TaskCharactersDict != null)
        {
            foreach (NPCConfig config in step.m_TaskCharactersDict.Values.Where(c => c != null))
            {
                targets.Add(Npcs.FromConfig(config, stepText));
            }
        }

        if (step.m_TaskLocationsDict != null)
        {
            Singleton<MapLocationManager>.TryGetInstance(out MapLocationManager manager);
            foreach (KeyValuePair<ulong, MapLocation> pair in step.m_TaskLocationsDict)
            {
                MapLocation location = pair.Value;
                if (location == null && manager != null)
                {
                    manager.TryGetMapLocation(pair.Key, out location);
                }

                if (location != null)
                {
                    targets.Add(new Target { Kind = "place", Name = PlaceName(location), Transform = location.transform, Source = stepText });
                }
            }
        }

        return targets;
    }
}

/// <summary>Where the player is: the game's current map location name and the areas (rooms, interiors, districts) it is in.</summary>
internal static class Whereabouts
{
    public static object Describe(Player player)
    {
        if (player == null)
        {
            return null;
        }

        try
        {
            List<object> areas = new();
            foreach (AreaVisitor visitor in player.GetComponentsInChildren<AreaVisitor>(true))
            {
                foreach (Area area in visitor.Areas)
                {
                    if (area != null)
                    {
                        Transform parent = area.transform.parent;
                        areas.Add(new
                        {
                            name = parent != null ? parent.name + "/" + area.name : area.name,
                            type = area.AreaType != null ? area.AreaType.name : null,
                            id = area.Id != null ? area.Id.name : null,
                        });
                    }
                }
            }

            return new { location = MapLocation.CurrentLocation, areas };
        }
        catch (Exception e)
        {
            return new { error = e.GetType().Name + ": " + e.Message };
        }
    }
}

/// <summary>
/// Walks up to a target (an NPC who may be moving, an object, a place, the tracked quest step) and optionally
/// interacts with it, as one job: walk (re-aiming at a moving NPC every frame), stop within the tolerance, turn to
/// face it, check that the game highlights it, press Use, and report what the press did.
/// </summary>
internal sealed class Approach : MonoBehaviour
{
    private enum Phase
    {
        Idle,
        Walking,
        Facing,
        Checking,
        Closing,
        Pressed,
        Done,
        Failed,
    }

    public static Approach Instance { get; private set; }

    private Phase m_Phase = Phase.Idle;
    private Target m_Target;
    private bool m_Interact;
    private float m_Tolerance;
    private bool m_Run;
    private float m_StartTime;
    private float m_Deadline;
    private float m_StuckSeconds;
    private string m_Message = "";
    private readonly List<string> m_Steps = new();

    private Vector3 m_LastIssued;
    // Objects are walked up to from a stand point beside them at their own height, not to the nearest NavMesh point
    // (that can be on a roof or bank above them)
    private List<Vector3> m_StandPoints = new();
    private int m_StandIndex;
    private Vector3 m_StandFor;
    private bool m_StandRefined;
    private int m_Walks;
    private int m_Retargets;
    private float m_Walked;
    private Vector3 m_LastPosition;
    private float m_PhaseStart;
    private bool m_CloserTried;

    private int m_InventoryBefore;
    private int m_ForageBefore;
    private string m_StoryRival;
    private string m_GameStateBefore;
    private int m_QuestVersionBefore;
    private float m_SettleUntil;
    private object m_Result;
    private string m_Touching;
    // Time a cutscene held the player: it does not count against the timeout, and the job waits it out
    private float m_LastTick;
    private float m_CutsceneWait;
    private string m_InCutscene;

    private void Awake() => Instance = this;

    public bool Running => m_Phase is Phase.Walking or Phase.Facing or Phase.Checking or Phase.Closing or Phase.Pressed;

    /// <summary>Whether the last job pressed Use on its target.</summary>
    public bool Pressed { get; private set; }

    public object Start(HttpRequest request)
    {
        bool interact = request.Bool("interact", false);
        Target target = Targets.FromRequest(request, interact);
        float tolerance = request.Float("tolerance", target.IsCharacter || interact ? 0.7f : 1f);
        Begin(target, interact, tolerance, request.Bool("run", true), request.Float("stuckSeconds", 8f), request.Float("timeout", 180f));
        return Describe();
    }

    /// <summary>The last message (what it did, or why it failed).</summary>
    public string Message => m_Message;

    /// <summary>The job's outcome without the autopilot and whereabouts details.</summary>
    public object Summary() => new
    {
        status = m_Phase switch { Phase.Idle => "Idle", Phase.Done => "Done", Phase.Failed => "Failed", _ => "Running" },
        message = m_Message,
        elapsed = m_Phase == Phase.Idle ? 0f : Json.R(Time.realtimeSinceStartup - m_StartTime),
        distanceWalked = Json.R(m_Walked),
        cutsceneWaited = m_CutsceneWait > 0f ? Json.R(m_CutsceneWait) : (float?)null,
        touching = m_Touching,
        result = m_Result,
        steps = m_Steps.ToList(),
    };

    /// <summary>Start a job on a target chosen by code (the gather and storage jobs).</summary>
    public void Begin(Target target, bool interact, float tolerance, bool run, float stuckSeconds, float timeout)
    {
        if (!PlayerManager.TryGetActivePlayer(out Player player) || player == null)
        {
            throw new ApiException(409, "no active player: load a world first");
        }

        if (!target.TryPosition(out Vector3 position, out string note))
        {
            throw new ApiException(409, $"{target.Kind} '{target.Name}' has no position now: {note}");
        }

        m_Target = target;
        m_Interact = interact;
        m_Tolerance = Mathf.Max(0.2f, tolerance);
        m_Run = run;
        m_StuckSeconds = stuckSeconds;
        m_StartTime = Time.realtimeSinceStartup;
        m_Deadline = m_StartTime + Mathf.Max(1f, timeout);
        m_Steps.Clear();
        m_Walks = 0;
        m_Retargets = 0;
        m_CloserTried = false;
        m_Result = null;
        m_Touching = null;
        m_StoryRival = null;
        Pressed = false;
        m_StandFor = new Vector3(float.NaN, 0f, 0f);
        m_StandRefined = false;
        m_StandPoints.Clear();
        m_StandIndex = 0;
        m_Walked = 0f;
        m_LastPosition = player.transform.position;
        m_LastTick = m_StartTime;
        m_CutsceneWait = 0f;
        m_InCutscene = null;

        Step($"{target.Kind} '{target.Name}' at {Autopilot.Fmt(position)}, {Autopilot.Flat(player.transform.position, position):0.#} m away" +
             (target.IsCharacter && target.LiveHub() == null ? " (not in the world now: walking to where the game places them)" : ""));

        Vector3 goal = Goal(player, position);
        if (Autopilot.Flat(player.transform.position, goal) <= m_Tolerance)
        {
            StartFacing(position);
        }
        else
        {
            Walk(goal, m_Tolerance);
        }
    }

    public object Stop()
    {
        if (Running)
        {
            Autopilot.Instance.Stop("approach stopped");
            Fail("stopped by request");
        }

        return Describe();
    }

    private void Step(string text)
    {
        m_Steps.Add($"{Time.realtimeSinceStartup - m_StartTime:0.0}s {text}");
        m_Message = text;
    }

    private void Walk(Vector3 position, float tolerance)
    {
        m_Walks++;
        m_LastIssued = position;
        float left = Mathf.Max(1f, m_Deadline - Time.realtimeSinceStartup);
        Autopilot.Instance.WalkTo(position, tolerance, m_Run, left, m_StuckSeconds, far: true);
        m_Phase = Phase.Walking;
        m_PhaseStart = Time.realtimeSinceStartup;
    }

    /// <summary>Where to walk for a target at <paramref name="position"/>: the target itself, or for an object a stand point beside it.</summary>
    private Vector3 Goal(Player player, Vector3 position)
    {
        if (m_Target.Kind != "object")
        {
            return position;
        }

        float distance = Autopilot.Flat(player.transform.position, position);
        bool moved = float.IsNaN(m_StandFor.x) || Vector3.Distance(m_StandFor, position) > 0.5f;
        bool refine = !m_StandRefined && distance < 15f;
        if (moved || refine)
        {
            m_StandRefined |= distance < 15f;
            m_StandFor = position;
            m_StandPoints = Targets.StandPoints(m_Target.Transform, position, player, out string how);
            m_StandIndex = 0;
            Step($"stand point {Autopilot.Fmt(m_StandPoints[0])} ({how})");
        }

        return m_StandPoints[Mathf.Min(m_StandIndex, m_StandPoints.Count - 1)];
    }

    private void StartFacing(Vector3 position)
    {
        m_Phase = Phase.Facing;
        m_PhaseStart = Time.realtimeSinceStartup;
        Autopilot.Instance.Face(position, 1.5f);
    }

    private void Fail(string message)
    {
        m_Phase = Phase.Failed;
        Step("failed: " + message);
    }

    private void Done(string message)
    {
        m_Phase = Phase.Done;
        Step(message);
    }

    private void Update()
    {
        if (!Running)
        {
            return;
        }

        try
        {
            Tick();
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogError(e);
            Autopilot.Instance.Stop("approach failed");
            Fail(e.GetType().Name + ": " + e.Message);
        }
    }

    private void Tick()
    {
        float now = Time.realtimeSinceStartup;
        if (!PlayerManager.TryGetActivePlayer(out Player player) || player == null)
        {
            Fail("the player went away (world unloaded?)");
            return;
        }

        m_Walked += Autopilot.Flat(player.transform.position, m_LastPosition);
        m_LastPosition = player.transform.position;
        float dt = now - m_LastTick;
        m_LastTick = now;

        // A cutscene holds the player: walking, facing and the highlight check wait for it, and its time does not count
        // against the timeout. After Use (Pressed) a cutscene is a reaction, reported in the result.
        if (m_Phase != Phase.Pressed && Cutscenes.HoldsPlayer())
        {
            m_Deadline += dt;
            m_PhaseStart += dt;
            m_CutsceneWait += dt;
            if (m_InCutscene == null)
            {
                object playing = Cutscenes.Summary();
                m_InCutscene = playing != null ? Newtonsoft.Json.JsonConvert.SerializeObject(playing) : "a cutscene";
                Step($"waiting: a cutscene holds the player {m_InCutscene}");
            }

            return;
        }

        if (m_InCutscene != null)
        {
            m_InCutscene = null;
            Step($"the cutscene is over ({m_CutsceneWait:0.#} s waited in all): carrying on");
        }

        if (m_Phase != Phase.Pressed && now >= m_Deadline)
        {
            Autopilot.Instance.Stop("approach timed out");
            Fail($"timed out after {now - m_StartTime:0.#} s");
            return;
        }

        if (m_Phase == Phase.Pressed)
        {
            // A picked-up item or a used object may be gone now: that is part of the reaction, not a failure
            Settle(now);
            return;
        }

        if (!m_Target.TryPosition(out Vector3 position, out string note))
        {
            Autopilot.Instance.Stop("target lost");
            Fail($"lost the target: {note}");
            return;
        }

        float distance = Autopilot.Flat(player.transform.position, position);
        Autopilot pilot = Autopilot.Instance;
        switch (m_Phase)
        {
            case Phase.Walking:
                Vector3 goal = Goal(player, position);
                if (pilot.Current == Autopilot.Status.Walking)
                {
                    // Follow a moving NPC: re-aim when they have moved enough to matter at this distance
                    float threshold = Mathf.Clamp(distance * 0.1f, 0.3f, 5f);
                    if (Autopilot.Flat(goal, m_LastIssued) > threshold)
                    {
                        m_Retargets++;
                        m_LastIssued = goal;
                        pilot.Retarget(goal, m_Tolerance);
                    }

                    return;
                }

                if (pilot.Current == Autopilot.Status.Arrived)
                {
                    if (Autopilot.Flat(player.transform.position, goal) <= m_Tolerance + 0.35f)
                    {
                        Step($"arrived {distance:0.##} m from '{m_Target.Name}' ({pilot.Message})");
                        if (!m_Interact && !m_Target.IsCharacter && m_Target.Kind != "object")
                        {
                            Done("arrived");
                            return;
                        }

                        StartFacing(position);
                        return;
                    }

                    if (m_Walks >= 30)
                    {
                        Fail($"the target keeps moving away ({distance:0.#} m after {m_Walks} walks)");
                        return;
                    }

                    Walk(goal, m_Tolerance); // it moved off while we arrived at its old spot
                    return;
                }

                Fail($"walk ended {pilot.Current}: {pilot.Message}");
                return;

            case Phase.Facing:
                if (pilot.Current == Autopilot.Status.Walking)
                {
                    return;
                }

                m_Phase = Phase.Checking;
                m_PhaseStart = now;
                return;

            case Phase.Checking:
                Check(player, position, distance, now);
                return;

            case Phase.Closing:
                if (pilot.Current == Autopilot.Status.Walking)
                {
                    return;
                }

                StartFacing(position);
                return;

        }
    }

    private void Check(Player player, Vector3 position, float distance, float now)
    {
        InputManager.IInteractable touched = InputManager.Instance?.Interaction?.TouchedInteractable;
        m_Touching = touched?.GameObject != null ? TouchName(touched.GameObject.transform) : null;
        bool owned = m_Target.Owns(touched);
        if (!owned && touched?.GameObject != null && m_Touching.Contains("LE_"))
        {
            m_StoryRival = Json.Path(touched.GameObject.transform);
        }

        if (owned && !m_Interact)
        {
            Done($"in reach: the game highlights '{m_Touching}' ({distance:0.##} m, {Autopilot.AngleTo(player.transform, position):0} deg off)");
            return;
        }

        if (owned)
        {
            InteractionInput input = InputManager.Instance.Interaction;
            if (input.InteractionState != InteractionState.Idle)
            {
                if (now - m_PhaseStart > 3f)
                {
                    Fail($"the interaction input stayed busy ({input.InteractionState})");
                }

                return;
            }

            m_InventoryBefore = InventoryWatch.Instance.Version;
            m_ForageBefore = ForageWatch.Instance.Version;
            QuestWatch.Instance.Refresh();
            m_QuestVersionBefore = QuestWatch.Instance.TrackerVersion;
            m_GameStateBefore = GameState();
            InputPress.NextFrame(input.m_InteractionActions.Use);
            Pressed = true;
            Step($"pressed Use on '{m_Touching}' ({distance:0.##} m)");
            m_Phase = Phase.Pressed;
            m_PhaseStart = now;
            m_SettleUntil = 0f;
            return;
        }

        if (now - m_PhaseStart < 0.6f)
        {
            return; // the highlight follows a frame or two after the hobbit stops turning
        }

        if (!m_Interact && !m_Target.IsCharacter && m_Target.Kind != "object")
        {
            Done($"arrived {distance:0.##} m away");
            return;
        }

        if (!m_CloserTried)
        {
            m_CloserTried = true;
            Step($"not highlighted yet (the game highlights {(m_Touching != null ? $"'{m_Touching}'" : "nothing")}): stepping closer");
            Vector3 closer = m_Target.Kind == "object" ? m_StandPoints[Mathf.Min(m_StandIndex, m_StandPoints.Count - 1)] : position;
            m_LastIssued = closer;
            Autopilot.Instance.WalkTo(closer, m_Target.Kind == "object" ? 0.2f : 0.35f, false, 6f, 3f, far: true);
            m_Phase = Phase.Closing;
            m_PhaseStart = now;
            return;
        }

        if (m_Target.Kind == "object" && m_StandIndex + 1 < m_StandPoints.Count)
        {
            m_StandIndex++;
            m_CloserTried = false;
            // Something else wins the game's highlight here (a higher-priority interactable next to the target, such as a
            // story "look at" prompt on a bed): try the stand points furthest from it first
            Transform rival = touched?.GameObject != null ? touched.GameObject.transform : null;
            if (rival != null)
            {
                Vector3 at = rival.position;
                List<Vector3> rest = m_StandPoints.Skip(m_StandIndex).OrderByDescending(p => Autopilot.Flat(p, at)).ToList();
                m_StandPoints = m_StandPoints.Take(m_StandIndex).Concat(rest).ToList();
            }

            Vector3 next = m_StandPoints[m_StandIndex];
            Step($"still not highlighted: trying stand point {m_StandIndex + 1} of {m_StandPoints.Count}, {Autopilot.Fmt(next)}");
            Walk(next, 0.25f);
            return;
        }

        string why = Interact.StuckReason() ?? (m_Target.Kind == "object" ? WhyNotUsable() ?? Targets.InteractableProblem(m_Target.Transform) : null);
        if (why == null && m_StoryRival != null)
        {
            // Story "look at" prompts (Lookems) have priority over what they sit on, until they have been used once
            why = $"a story 'look at' prompt wins the highlight around it: Use it once (player_interact_with {{object: \"{m_StoryRival}\"}}), then try again";
        }
        Fail($"next to '{m_Target.Name}' ({distance:0.##} m) but the game highlights {(m_Touching != null ? $"'{m_Touching}'" : "nothing")}" +
             (why != null ? $": {why}" : m_Target.Kind == "object" ? " (it may not be usable now: out of season, already picked, locked)" : ""));
    }

    /// <summary>The highlighted object's name, with its parents when the name alone says nothing ("Interactable").</summary>
    private static string TouchName(Transform t)
    {
        string name = t.name;
        for (int i = 0; i < 2 && t.parent != null && (name.StartsWith("Interactable") || name.StartsWith("QB_")); i++)
        {
            t = t.parent;
            name = t.name + "/" + name;
        }

        return name;
    }

    /// <summary>After the press: wait for the game to react (state change, dialogue, item, quest step), then a moment more.</summary>
    private void Settle(float now)
    {
        bool gone = !m_Target.TryPosition(out _, out _);
        bool reacted = gone || GameState() != m_GameStateBefore || InventoryWatch.Instance.Version != m_InventoryBefore || QuestWatch.Instance.TrackerVersion != m_QuestVersionBefore ||
                       ForageWatch.Instance.Version != m_ForageBefore;
        if (reacted && m_SettleUntil == 0f)
        {
            m_SettleUntil = now + 0.75f;
        }

        if ((m_SettleUntil > 0f && now >= m_SettleUntil) || now - m_PhaseStart > 3f)
        {
            m_Result = Result();
            List<ForageWatch.Pick> forage = ForageWatch.Instance.Since(m_ForageBefore);
            string full = forage.Any(p => p.Kind is "backpackFull" or "refused") ? "; the game showed its 'backpack full' prompt: nothing was added" : "";
            string why = !reacted || full.Length > 0 ? WhyNotUsable() : null;
            Done(reacted
                ? $"the game reacted: state {m_GameStateBefore} -> {GameState()}" + (gone ? $", '{m_Target.Name}' is gone (picked up?)" : "") + full
                : "pressed; no state change, item or quest change within 3 s" + (why != null ? $" ({why})" : ""));
        }
    }

    private object Result()
    {
        QuestWatch.Instance.Refresh();
        return new
        {
            gameStateBefore = m_GameStateBefore,
            gameState = GameState(),
            dialogue = Dialogue.Describe(),
            inventoryChanges = InventoryWatch.Instance.Since(m_InventoryBefore),
            questsChanged = QuestWatch.Instance.TrackerVersion != m_QuestVersionBefore,
            targetGone = !m_Target.TryPosition(out _, out _),
            forage = ForageWatch.Instance.Since(m_ForageBefore).Select(p => p.Describe()).ToList(),
            // Use can start a cutscene (a quest interactable): cutscene_wait waits it out
            cutscene = Cutscenes.Summary(),
        };
    }

    /// <summary>For a forageable or pick-up target: why Use does not pick it now (null if it would, or if it is not one).</summary>
    private string WhyNotUsable()
    {
        try
        {
            Forageables.Entry entry = Forageables.For(m_Target.Transform);
            return entry != null ? Forageables.WhyNot(entry) : null;
        }
        catch (Exception e)
        {
            return "could not check: " + e.Message;
        }
    }

    private static string GameState() =>
        Singleton<GameStateManager>.TryGetInstance(out GameStateManager m) ? m.CurrentState?.DebugName : null;

    public object Describe()
    {
        Vector3? from = PlayerManager.TryGetActivePlayer(out Player player) ? player.transform.position : (Vector3?)null;
        return new
        {
            status = m_Phase switch { Phase.Idle => "Idle", Phase.Done => "Done", Phase.Failed => "Failed", _ => "Running" },
            phase = m_Phase.ToString(),
            message = m_Message,
            target = m_Target?.Describe(from),
            interact = m_Interact,
            tolerance = m_Tolerance,
            elapsed = m_Phase == Phase.Idle ? 0f : Json.R(Time.realtimeSinceStartup - m_StartTime),
            walks = m_Walks,
            retargets = m_Retargets,
            distanceWalked = Json.R(m_Walked),
            // Seconds a cutscene held the player (the job waited; they do not count against the timeout)
            cutsceneWaited = m_CutsceneWait > 0f ? Json.R(m_CutsceneWait) : (float?)null,
            touching = m_Touching,
            result = m_Result,
            steps = m_Steps.ToList(),
            autopilot = Autopilot.Instance.Describe(),
            where = Whereabouts.Describe(player),
        };
    }
}

/// <summary>Route reports: what the NavMesh, the road graph and the game's own guidance say about getting somewhere.</summary>
internal static class Routes
{
    public static object Describe(HttpRequest request)
    {
        if (!PlayerManager.TryGetActivePlayer(out Player player) || player == null)
        {
            throw new ApiException(409, "no active player: load a world first");
        }

        Target target = Targets.FromRequest(request, false);
        if (!target.TryPosition(out Vector3 position, out string note))
        {
            throw new ApiException(409, $"{target.Kind} '{target.Name}' has no position now: {note}");
        }

        Vector3 from = player.transform.position;
        NavMeshAgent agent = player.Movement.NavAgent;
        int areaMask = agent != null ? agent.areaMask : NavMesh.AllAreas;
        bool onNavMesh = NavMesh.SamplePosition(position, out NavMeshHit hit, 5f, areaMask);
        Vector3 start = NavMesh.SamplePosition(from, out NavMeshHit startHit, 2f, areaMask) ? startHit.position : from;

        object navMesh;
        if (onNavMesh)
        {
            NavMeshPath path = new NavMeshPath();
            bool ok = NavMesh.CalculatePath(start, hit.position, areaMask, path);
            Vector3[] corners = path.corners;
            navMesh = new
            {
                targetOnNavMesh = true,
                snapped = Json.V(hit.position),
                status = ok ? path.status.ToString() : "failed",
                corners = corners.Length,
                length = Json.R(RoadGraph.Length(corners)),
                end = corners.Length > 0 ? Json.V(corners[corners.Length - 1]) : null,
                endToTarget = corners.Length > 0 ? Json.R(Autopilot.Flat(corners[corners.Length - 1], hit.position)) : (float?)null,
            };
        }
        else
        {
            navMesh = new { targetOnNavMesh = false, note = "no NavMesh within 5 m of the target: its area is not streamed in, or it is off the walkable ground" };
        }

        List<Vector3> route = RoadGraph.Route(from, position);
        int limit = Mathf.Clamp(request.Int("limit", 40), 0, 500);
        object guidance = null;
        if (Singleton<MapLocationManager>.TryGetInstance(out MapLocationManager maps))
        {
            IReadOnlyList<Vector3> path = maps.CurrentNavigationPath;
            guidance = new
            {
                state = maps.CurrentGuidanceState.ToString(),
                pinned = maps.PinnedMapTrackable?.ToString(),
                nodes = path.Count,
                path = path.Take(limit).Select(Json.V).ToList(),
            };
        }

        return new
        {
            target = target.Describe(from),
            straight = Json.R(Autopilot.Flat(from, position)),
            navMesh,
            roadGraph = route == null
                ? (object)new { found = false }
                : new
                {
                    found = true,
                    nodes = route.Count,
                    length = Json.R(RoadGraph.Length(route)),
                    fromPlayerToFirst = Json.R(Autopilot.Flat(from, route[0])),
                    lastToTarget = Json.R(Autopilot.Flat(route[route.Count - 1], position)),
                    path = route.Take(limit).Select(Json.V).ToList(),
                },
            // The map's own guidance (the pinned map marker's signpost route), when the player has one pinned
            guidance,
            where = Whereabouts.Describe(player),
        };
    }
}
