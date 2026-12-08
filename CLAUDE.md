# CLAUDE.md

Test harness for *Tales of the Shire* and the TOTS_Multiplayer mod (`C:\GitProjects\TOTS_Multiplayer`). See `README.md` for what it does and the tool list.


## The shared core (UNITY_BUILD_MCP)

This folder (`C:\GitProjects\TOTS_MCP`) is a clone of `UNITY_BUILD_MCP` with the `tales_of_the_shire` branch checked out; its local `main` is the old `TOTS_MCP` history, kept for reference. The parts every game's harness shares live
in `Core/` and come from the `main` branch: the plugin's HTTP server, router, main-thread queue, JSON, screenshots and other
mods' tools (`Core/Control/`), and the bridge's MCP loop, mod tools and BepInEx config edits (`Core/Bridge/`); the projects
take them in through `Core/Control.props` and `Core/Bridge.props`. Plugin and bridge code is in the namespaces
`UnityMcp.Control` and `UnityMcp.Bridge`; the assembly names, plugin GUID and ports are unchanged.

- **A core change is made on `main`** (`C:\GitProjects\UNITY_BUILD_MCP`), pushed, and merged here with `git fetch` then
  `git merge origin/main` (never `git merge main`: here that is the old history), and into every other game branch. Never merge this branch into `main`; a core fix found here is moved to `main` first.
- This game's seams for the core: `GameInfo` (the MCP server's name and text) and `ControlPlugin.Log`.
- `README.md` and `CLAUDE.md` are this game's (`.gitattributes`: `merge=ours`; the repository's config needs
  `git config merge.ours.driver true`).

## Players' setup

Every Tales of the Shire mod's README recommends installing the [BepInEx Pack for Tales of the Shire](https://www.nexusmods.com/talesoftheshirealordoftheringsgame/mods/6) from Nexus Mods to play mods (the user, 2026-11-30); keep it in any README or install step written here.

## Build

```
dotnet build TOTS_MCP.sln -c Release                                            # compile both, no deploy
dotnet build TOTS_Control\TOTS_Control.csproj -c Release -p:DeployToGame=true   # also copy the plugin into the game
```

- `TOTS_Control` is a BepInEx 5 plugin (net48, `LangVersion=latest`). `Assembly-CSharp.dll` is referenced with `Publicize="true"`, so private game members are accessible. Game assemblies come from `$(TOTSPath)\TotS_Data\Managed\`.
- `TOTS_McpBridge` is net9.0 with no package references. Every open Claude session's bridge has its DLL loaded; the build moves the locked DLL and PDB into `bin\<Config>
et9.0\stale\` (`MoveLockedOutputAside` in the csproj) and installs the new ones, so `dotnet build -c Release` works while sessions run. Open sessions keep their old tools; new sessions get the new ones.
- The bridge drives several copies of the game (instances: 1 = `BepInEx\`, port 8765; n = `BepInEx_Pn\`, port 8764 + n). README "Two copies of the game".
- No tests. The bridge can be smoke-tested by piping JSON-RPC lines into it; the plugin only runs in the game, and Claude cannot verify in-game behaviour without it running.

## Game code

The decompiled game lives in `C:\GitProjects\TOTS_Multiplayer\Decompiled\Assembly-CSharp\` (git-ignored there, never copy it here). Read the game's implementation before adding a route that calls into it. `docs/reference/GAME-CODE-MAP.md` in that repo is a guided tour.

Rules that matter here:

- Use `Singleton<T>.TryGetInstance`, not `.Instance`, to probe the game's managers: `.Instance` does a one-time `FindObjectsOfType` and can destroy duplicates.
- Everything touching Unity runs on the main thread: register routes with `Router.Add`; they are queued to `MainThread`. Only pure, thread-safe routes may pass `offMainThread: true`.
- The plugin must work without the Multiplayer mod: reach its types by reflection (`State.Multiplayer`), never by reference.
- Other mods add their own tools by declaring `RegisterControlTools(Action<IDictionary<string, object>>)` on their plugin class (`ModTools.cs`, README "Extending"). Keep that convention BCL-only: a mod must never need a reference to this plugin. The Multiplayer mod's tools live in its own repo (`TOTS_Multiplayer\ControlTools.cs`); prefer adding multiplayer features there over reflecting into the mod from here.

## Adding a route and tool

1. `TOTS_Control/Api.cs`: `router.Add(method, path, description, handler)`. Throw `ApiException(status, message)` for expected failures.
2. `TOTS_McpBridge/Tools.cs`: `Add(name, description, run, props…)`, usually `args => Get(path, Pick(args, …))` or `Post(…)`.
3. Update the tables in `README.md`.
