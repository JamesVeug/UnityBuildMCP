using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// The scene hierarchy read as a player's tools would show it: loaded scenes, their root objects, children, components.
/// Paths are <see cref="Json.Path"/>'s ("Root/Child/Grandchild"), the same as <c>/ui/buttons</c> gives. Routes:
/// <c>GET /hierarchy</c>, <c>GET /hierarchy/find</c>.
/// </summary>
internal static class Hierarchy
{
    private const int MaxNodes = 2000;

    /// <summary>GET /hierarchy: the loaded scenes and their roots, or the object at {path}, with {depth} levels of children.</summary>
    public static object Describe(HttpRequest request, GameObject host)
    {
        int depth = Mathf.Clamp(request.Int("depth", 1), 0, 6);
        bool components = request.Bool("components", false);
        bool inactive = request.Bool("inactive", true);
        int budget = MaxNodes;

        string path = request.Str("path");
        if (path != null)
        {
            Transform target = Resolve(path, host) ?? throw new ApiException(404, $"no object at '{path}' in the loaded scenes (see /hierarchy or /hierarchy/find)");
            object node = Node(target, depth, components, inactive, ref budget);
            return new { scene = target.gameObject.scene.name, node, truncated = budget <= 0 };
        }

        List<object> scenes = new();
        foreach (Scene scene in Scenes(host))
        {
            List<object> roots = new();
            foreach (GameObject root in scene.GetRootGameObjects().Where(g => inactive || g.activeSelf))
            {
                roots.Add(Node(root.transform, depth - 1, components, inactive, ref budget));
            }

            scenes.Add(new { name = scene.name, path = scene.path, buildIndex = scene.buildIndex, active = scene == SceneManager.GetActiveScene(), roots });
        }

        return new { scenes, truncated = budget <= 0 };
    }

    /// <summary>GET /hierarchy/find: objects whose name contains {name} and/or with a component whose type name contains {component}.</summary>
    public static object Find(HttpRequest request, GameObject host)
    {
        string name = request.Str("name");
        string component = request.Str("component");
        if (name == null && component == null)
        {
            throw new ApiException(400, "give {name}, {component} or both");
        }

        bool inactive = request.Bool("inactive", false);
        int limit = Mathf.Clamp(request.Int("limit", 50), 1, 500);
        HashSet<Scene> loaded = new(Scenes(host));

        // FindObjectsOfTypeAll also returns assets and prefabs: keep only objects in a loaded scene
        IEnumerable<Transform> candidates = inactive
            ? Resources.FindObjectsOfTypeAll<Transform>().Where(t => loaded.Contains(t.gameObject.scene))
            : Object.FindObjectsOfType<Transform>();
        List<Transform> named = candidates
            .Where(t => name == null || t.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
            .ToList();

        // A component type named exactly so wins (Camera, not every CameraObstacleCollider); a part of a name only when none is
        string componentMatch = null;
        List<Transform> found = named;
        if (component != null)
        {
            found = named.Where(t => HasComponent(t, n => string.Equals(n, component, StringComparison.OrdinalIgnoreCase))).ToList();
            componentMatch = "exact";
            if (found.Count == 0)
            {
                found = named.Where(t => HasComponent(t, n => n.IndexOf(component, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
                componentMatch = "part of a type name";
            }
        }

        return new
        {
            total = found.Count,
            componentMatch,
            objects = found
                .Select(t => new { t, path = Json.Path(t) })
                .OrderBy(x => x.path, StringComparer.Ordinal)
                .Take(limit)
                .Select(x => new
                {
                    name = x.t.name,
                    path = x.path,
                    scene = x.t.gameObject.scene.name,
                    active = x.t.gameObject.activeInHierarchy,
                    position = Json.V(x.t.position),
                    components = ComponentNames(x.t),
                }),
        };
    }

    private static object Node(Transform t, int depth, bool components, bool inactive, ref int budget)
    {
        budget--;
        List<object> children = null;
        if (depth > 0 && budget > 0)
        {
            children = new List<object>();
            foreach (Transform child in t)
            {
                if (budget <= 0)
                {
                    break;
                }

                if (inactive || child.gameObject.activeSelf)
                {
                    children.Add(Node(child, depth - 1, components, inactive, ref budget));
                }
            }
        }

        return Json.NoNulls(new
        {
            name = t.name,
            path = Json.Path(t),
            active = t.gameObject.activeSelf,
            activeInHierarchy = t.gameObject.activeInHierarchy,
            childCount = t.childCount,
            position = Json.V(t.position),
            components = components ? ComponentNames(t) : null,
            children,
        });
    }

    private static bool HasComponent(Transform t, Func<string, bool> typeName) =>
        t.GetComponents<Component>().Any(c => c != null && typeName(c.GetType().Name));

    private static List<string> ComponentNames(Transform t) =>
        t.GetComponents<Component>().Select(c => c == null ? "(missing script)" : c.GetType().Name).ToList();

    /// <summary>The loaded scenes, then DontDestroyOnLoad (reachable only through an object that lives in it, such as the plugin's host).</summary>
    private static IEnumerable<Scene> Scenes(GameObject host)
    {
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            Scene scene = SceneManager.GetSceneAt(i);
            if (scene.isLoaded)
            {
                yield return scene;
            }
        }

        if (host != null && host.scene.IsValid())
        {
            yield return host.scene;
        }
    }

    /// <summary>The object at a path from a scene root; the first match when siblings share a name.</summary>
    private static Transform Resolve(string path, GameObject host)
    {
        string[] parts = path.Split('/');
        foreach (Scene scene in Scenes(host))
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root.name != parts[0])
                {
                    continue;
                }

                Transform current = root.transform;
                for (int i = 1; i < parts.Length && current != null; i++)
                {
                    Transform next = null;
                    foreach (Transform child in current)
                    {
                        if (child.name == parts[i])
                        {
                            next = child;
                            break;
                        }
                    }

                    current = next;
                }

                if (current != null)
                {
                    return current;
                }
            }
        }

        return null;
    }
}
