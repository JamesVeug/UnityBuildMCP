# UNITY_BUILD_MCP

One test harness for Unity games' BepInEx mods, shared by every game: a BepInEx plugin that serves the running game over
localhost HTTP (the *control plugin*) and an MCP server that turns its routes into tools for an AI agent (the *bridge*).

Repository: https://github.com/JamesVeug/UnityBuildMCP

## Branches

- **`main`: the core, no game in it.** `Core/Control/` (the plugin's HTTP server and router, main-thread dispatch, JSON,
  screenshots, other mods' tools found by `RegisterControlTools`, key input: `POST /input/key`) and `Core/Bridge/` (the MCP server loop, other
  mods' tools as MCP tools, BepInEx config edits, the core's tools: `key_press`). `Core/Control.props` and `Core/Bridge.props` add them to a
  game's projects.
- **One branch per game, named by the game's full name**: `tales_of_the_shire` (Tales of the Shire, was `TOTS_MCP`), `against_the_storm` (Against the Storm, was `ATS_MCP`). Each holds
  the game's own tools on top of the core: `<Game>_Control/` and `<Game>_McpBridge/` (the same assembly names, plugin GUIDs and
  ports as before, so mods' tools and scripts keep working), the game's solution and `Directory.Build.props`, and its
  git-ignored `Decompiled/`.

A core change is made on `main` and merged into every game branch. A game branch never merges into `main`: a core fix found
on a game branch is moved to `main` first, then merged out.

## Both games at once

One checkout per branch, as git worktrees beside this one:

```
git worktree add ..\UNITY_BUILD_MCP-tales_of_the_shire tales_of_the_shire
git worktree add ..\UNITY_BUILD_MCP-against_the_storm against_the_storm
```

Each builds and runs on its own (see its branch's README and CLAUDE.md).

## The seams a game supplies

| Side | The core expects | Why |
|---|---|---|
| Plugin | `UnityMcp.Control.ControlPlugin` with a static `Log` (BepInEx `ManualLogSource`) | The core logs through it |
| Plugin | Unity's, BepInEx's and the Input System's references (`Unity.InputSystem.dll`), the game's Unity version | Each game's project compiles the core against its own; key input uses the Input System |
| Plugin | `MainThread.EachFrame` handlers, if any | A game's per-frame watchers (Against the Storm's scene watcher) |
| Bridge | `UnityMcp.Bridge.GameInfo`: `ServerName`, `Instructions`, `StateFolder`, `StateEnv` | The MCP server's name and text; where config changes are remembered |
| Bridge | `UnityMcp.Bridge.Tools` (partial, with `Add`, `Prop`, `Post`, `Pick`; its constructor ends with `AddCoreTools()`), `Game` | The game's tool list with the core's (`CoreTools.cs`), and how its copies are launched |

What differs per game beyond that stays on the game's branch: launching (Steam's launch environment, a mod manager's
profile), ports, the input system's wrappers, UniTask's version.
