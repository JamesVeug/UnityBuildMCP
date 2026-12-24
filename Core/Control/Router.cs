using System;
using System.Collections.Generic;
using System.Linq;

namespace UnityMcp.Control;

/// <summary>
/// A handler runs on Unity's main thread and must call <c>respond</c> exactly once, now or later
/// (from a coroutine, say). The HTTP thread waits for it.
/// </summary>
public delegate void Handler(HttpRequest request, Action<HttpResponse> respond);

/// <summary>
/// The routes. Filled once at startup, before the server starts, and only read after that (from the HTTP threads),
/// so it needs no locking. Routes that come and go at runtime (other mods' tools) sit behind one prefix route.
/// </summary>
public sealed class Router
{
    public sealed class Route
    {
        public string Method;
        /// <summary>The path as listed by <c>GET /</c>. For a prefix route, a pattern such as <c>/mods/{mod}/{tool}</c>.</summary>
        public string Path;
        public string Description;
        public Handler Handler;
        /// <summary>Runs on the HTTP thread instead of the main thread (for things that must answer even when the game is stuck).</summary>
        public bool OffMainThread;
        /// <summary>For a prefix route: every path starting with this (ends with '/') goes to <see cref="Handler"/>.</summary>
        public string Prefix;
    }

    private readonly Dictionary<string, Route> m_Routes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Route> m_PrefixRoutes = new();

    /// <summary>Every game's router starts with the core's own routes (UNITY_BUILD_MCP: key input, where the game has the Input System).</summary>
    public Router()
    {
#if UNITYMCP_KEY_INPUT
        KeyInput.Register(this);
#endif
    }

    public IEnumerable<Route> Routes => m_Routes.Values.Concat(m_PrefixRoutes).OrderBy(r => r.Path).ThenBy(r => r.Method);

    public void Add(string method, string path, string description, Handler handler, bool offMainThread = false)
    {
        m_Routes[Key(method, path)] = new Route
        {
            Method = method,
            Path = path,
            Description = description,
            Handler = handler,
            OffMainThread = offMainThread,
        };
    }

    /// <summary>Shorthand for a handler that answers synchronously with a JSON-serializable value.</summary>
    public void Add(string method, string path, string description, Func<HttpRequest, object> handler)
    {
        Add(method, path, description, (request, respond) => respond(HttpResponse.Json(handler(request))));
    }

    /// <summary>
    /// A route for every path under <paramref name="prefix"/> (which ends with '/'). An exact route wins over it,
    /// and a longer prefix over a shorter one. <paramref name="pattern"/> is what <c>GET /</c> lists.
    /// </summary>
    public void AddPrefix(string method, string prefix, string pattern, string description, Handler handler)
    {
        m_PrefixRoutes.Add(new Route
        {
            Method = method,
            Path = pattern,
            Prefix = prefix,
            Description = description,
            Handler = handler,
        });
    }

    public bool TryGet(string method, string path, out Route route)
    {
        if (m_Routes.TryGetValue(Key(method, path), out route))
        {
            return true;
        }

        route = m_PrefixRoutes
            .Where(r => string.Equals(r.Method, method, StringComparison.OrdinalIgnoreCase) && UnderPrefix(path, r))
            .OrderByDescending(r => r.Prefix.Length)
            .FirstOrDefault();
        return route != null;
    }

    public bool PathExists(string path) =>
        m_Routes.Values.Any(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase)) || m_PrefixRoutes.Any(r => UnderPrefix(path, r));

    private static bool UnderPrefix(string path, Route route) => path.Length > route.Prefix.Length && path.StartsWith(route.Prefix, StringComparison.OrdinalIgnoreCase);

    private static string Key(string method, string path) => method.ToUpperInvariant() + " " + path.TrimEnd('/');
}
