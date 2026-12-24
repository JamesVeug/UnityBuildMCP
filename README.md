# UnityBuildMCP

One test harness for Unity games' BepInEx mods, shared by every game. It has two parts. A BepInEx plugin serves the running
game over localhost HTTP (the *control plugin*). An MCP server turns those routes into tools for an AI agent such as Claude
Code (the *bridge*). With both in place, an agent can launch a game, play it, check a mod's behaviour and report back, with
nobody at the keyboard.

Repository: https://github.com/JamesVeug/UnityBuildMCP

## What an AI agent can do with it

The core on `main` gives every game the same tools. Each game's branch adds tools that know that game.

**Any game, from the core**
- Launch the game and quit it, or several copies at once on different ports, and read each copy's BepInEx log.
- Take screenshots of the rendered frame, and record frames for a video of a run.
- Record a video of the game with its own sound, also while its window is covered (needs [ffmpeg](https://ffmpeg.org/)).
- Read the scene hierarchy: the loaded scenes, an object's children and components, objects found by name or component type.
- List the UI's buttons and click one by its label or path, through its own `onClick`, waiting until it can be clicked.
- Press keys as a player would, through Unity's Input System, so a mod's hotkey or a bound action reacts.
- Use tools that other mods register, with no reference from the mod to the harness.
- Change BepInEx config entries for a test, then put the original values back, even from a later bridge process.

**What a game's branch adds.** The existing branches show the kinds of tool a game can have on top of the core:
- Get from the title screen to play: through the menus, a profile or a save.
- Read the game's state in its own words: what the player sees on a panel, a tooltip or the HUD.
- Act through the game's own code, as a player's click would, rather than writing its state.
- Run game time until an event happens, and stop there.
- Set up a test sooner with the game's own debug tools.
- Test a multiplayer mod: drive two copies of the game and check that what one player does reaches the other.

A typical request to an agent looks like this:

```
Start the game, continue my save, open the options menu,
and take a screenshot of what my mod added there.
```

## Branches

- **`main` is the core, with no game in it.** `Core/Control/` holds the plugin's HTTP server and router, main-thread
  dispatch, JSON helpers, the routes every game serves (`CoreRoutes`: route list, health, screenshots, frame recording,
  videos with sound, UI buttons, the scene hierarchy, quit), other mods' tools and key input. `Core/Bridge/` holds the MCP
  server loop, the HTTP calls to the plugin, the game's processes, instances and log, the tool list with its helpers, other
  mods' tools as MCP tools, BepInEx config edits, and the core's tools. `Core/Control.props` and `Core/Bridge.props` add them
  to a game's projects. `main` does not build on its own.
- **Each game has its own branch, named by the game's full name.** `tales_of_the_shire` (was `TOTS_MCP`) and
  `against_the_storm` (was `ATS_MCP`). Each holds the game's own tools on top of the core: `<Game>_Control/`,
  `<Game>_McpBridge/`, the game's solution and `Directory.Build.props`, and a git-ignored `Decompiled/` folder.

A core change is made on `main` and merged into every game branch. A game branch never merges into `main`. A core fix found on
a game branch is moved to `main` first, then merged out.

## Use a game that already has a branch

1. Install the game, BepInEx 5 for it, and the [.NET 9 SDK](https://dotnet.microsoft.com/download).
2. Clone the repository and check out the game's branch:

   ```
   git clone https://github.com/JamesVeug/UnityBuildMCP.git
   cd UnityBuildMCP
   git checkout against_the_storm
   ```

3. Follow that branch's README. It covers the game's paths, the build and deploy command, and how to register the bridge with
   Claude Code.

To work on both games at once, use one checkout per branch, as git worktrees beside this one:

```
git worktree add ..\UNITY_BUILD_MCP-tales_of_the_shire tales_of_the_shire
git worktree add ..\UNITY_BUILD_MCP-against_the_storm against_the_storm
```

## Add a new game: basic Unity integration

### What the game needs

- **A Mono build of Unity.** The plugin targets .NET Framework 4.8 under BepInEx 5. IL2CPP games are not supported.
- **BepInEx 5** installed for the game, in its folder or a mod manager's profile.
- **Unity's Input System** (`Unity.InputSystem.dll` in the game's `Managed` folder), for the core's key input. A game
  without it sets `<UnityMcpKeyInput>false</UnityMcpKeyInput>` in its plugin project, above the import of
  `Core/Control.props`, and ends its `Tools` constructor with `AddCoreTools(keyInput: false)`.
- **Unity UI** (`UnityEngine.UI.dll` in the game's `Managed` folder). The core's button tools use it.
- **Newtonsoft.Json** (`Newtonsoft.Json.dll` in the game's `Managed` folder). The plugin's JSON uses it. If the game lacks
  it, ship it beside the plugin.
- **The .NET 9 SDK** to build. The bridge runs on .NET 9.
- **ffmpeg** with libx264, only for videos (`video_start`): on the `PATH`, or its path in `FFMPEG_PATH`.

### Steps

1. **Fork the repository and branch from `main`.** Name the branch after the game in lower case with underscores, such as
   `hollow_knight`.

   ```
   git checkout main
   git checkout -b my_game
   ```

2. **Copy the project skeleton from `against_the_storm`.** Take `Directory.Build.props`, `NuGet.Config` (it adds the BepInEx
   package feed), the solution file, and the two project files. Rename `ATS` to your game's short name and point the paths at your game. Keep the `<Import>` of
   `../Core/Control.props` in the plugin project and of `../Core/Bridge.props` in the bridge project. Put machine-specific
   paths in a git-ignored `Directory.Path.props`.

3. **Write the plugin class.** The core expects `UnityMcp.Control.ControlPlugin` with a static `Log`. This is enough for a
   first working server:

   ```csharp
   using BepInEx;
   using BepInEx.Logging;
   using UnityEngine;

   namespace UnityMcp.Control;

   [BepInPlugin("MyGame.Control", "MyGame_Control", "0.1.0")]
   public class ControlPlugin : BaseUnityPlugin
   {
       internal static ManualLogSource Log;
       private HttpServer m_Server;

       private void Awake()
       {
           Log = Logger;
           Application.runInBackground = true; // keep running while the agent's window has focus

           // An object of our own: some games destroy BepInEx's manager object
           GameObject host = new GameObject("MyGame_Control") { hideFlags = HideFlags.HideAndDontSave };
           DontDestroyOnLoad(host);
           MainThread mainThread = host.AddComponent<MainThread>();
           host.AddComponent<ModTools>(); // other plugins' tools

           Router router = new Router(); // already serves the core's POST /input/key
           CoreRoutes.Register(router, mainThread, "MyGame_Control", "0.1.0"); // GET /, /screenshot, /ui/*, /hierarchy...
           // the game's own routes go here; one with the same method and path as a core route replaces it

           m_Server = new HttpServer(router, mainThread);
           int port = m_Server.Start(8785, 10); // the first free port of ten
           Log.LogInfo(port > 0 ? $"Control server on http://127.0.0.1:{port}/" : "Control server found no free port");
       }

       private void OnApplicationQuit() => m_Server?.Stop();
   }
   ```

   Pick a first port that no other game's branch uses (each branch's `Game.BasePort`), so two games' harnesses can run at
   once.

4. **Write the bridge.** The core already has the MCP server, the HTTP calls to the plugin, the game's processes and log, and
   the code behind the generic tools. The game supplies three small pieces in `UnityMcp.Bridge`:

   ```csharp
   namespace UnityMcp.Bridge;

   public static class GameInfo
   {
       public const string ServerName = "mygame";        // tools appear as mcp__mygame__*
       public const string ControlName = "MyGame_Control"; // the plugin's name, for messages
       public const string StateFolder = "MyGame_MCP";     // %LOCALAPPDATA%\MyGame_MCP keeps config changes
       public const string StateEnv = "MYGAME_MCP_STATE";
       public const string Instructions =
           "Drives a running copy of My Game through the MyGame_Control BepInEx plugin. " +
           "Start the game, then use game_status, screenshot, key_press and read_log.";
   }

   public sealed partial class Game
   {
       public const string ProcessName = "MyGame"; // MyGame.exe

       public string GamePath { get; } =
           Environment.GetEnvironmentVariable("MYGAME_PATH") ?? @"C:\Program Files (x86)\Steam\steamapps\common\My Game";

       public int BasePort { get; } = 8785; // the plugin's first port

       public string BepInExRoot(int instance) => Path.Combine(GamePath, instance == 1 ? "BepInEx" : $"BepInEx_P{instance}");
   }

   public sealed partial class Tools
   {
       public Tools(Game game)
       {
           m_Game = game;
           Mods = new ModTools(game);

           Add("game_status", "Whether the game runs and its control server answers.", Status);
           Add("read_log", "The end of the BepInEx log.", ReadLog,
               new Prop("lines", "integer", "How many lines (default 80)."));
           Add("mod_list", "Tools that other mods registered with the control plugin.", ModList);
           Add("mod_call", "Call another mod's tool by its name.", ModCall,
               new Prop("tool", "string", "The tool's name from mod_list.", Required: true),
               new Prop("args", "object", "Its arguments."));
           Add("game_api", "Call any route of the control plugin (GET / lists them).", Raw,
               new Prop("method", "string", "GET or POST.", Required: true),
               new Prop("path", "string", "The route, e.g. /screenshot.", Required: true),
               new Prop("body", "object", "The JSON body, or query values for GET."));

           AddCoreTools(); // the core's tools: screenshot, record_*, hierarchy, ui_click, key_press...
       }
   }
   ```

   This bridge expects you to start the game yourself. To have the agent launch and quit it, copy `Launch` from a game
   branch's `Game` and the `game_launch` and `game_quit` tools from its `Tools`. Launching differs per game: Steam's launch
   environment, a mod manager's profile, a DRM stub. For two copies at once, a game built with Unity's Force Single Instance
   needs `ReleaseSingleInstance` (in `ToolsCore.cs`) called before the second copy starts.

5. **Build, deploy and check the server.** Build the plugin, copy `MyGame_Control.dll` into `BepInEx\plugins\MyGame_Control\`,
   and start the game. The BepInEx log should show the server's address. Then ask it for its routes:

   ```
   curl http://127.0.0.1:8785/
   ```

6. **Register the bridge with Claude Code** and ask the agent for a screenshot:

   ```
   claude mcp add mygame -- dotnet C:\path\to\MyGame_McpBridge\bin\Release\net9.0\MyGame_McpBridge.dll
   ```

## Add your own hooks

A hook is a route in the plugin that reads or acts on the game, plus a tool in the bridge that calls it.

**1. A route in the plugin.** Handlers run on Unity's main thread, so they may touch game objects. Throw `ApiException` for an
expected failure, and the agent receives its message.

```csharp
router.Add("POST", "/player/heal", "Heal the player by {amount}, or to full", request =>
{
    Player player = Object.FindObjectOfType<Player>() ?? throw new ApiException(409, "no player in this scene");
    player.Heal(request.Int("amount", player.MaxHealth));
    return new { health = player.Health };
});
```

For work that takes several frames, use the other `Add` overload. It gives you a `respond` callback, which you call once from
a coroutine started with `mainThread.Run(...)`.

**2. A tool in the bridge.** The agent reads the description to decide when to call the tool.

```csharp
Add("player_heal", "Heal the player. Without an amount, heals to full.",
    args => Post("/player/heal", Pick(args, "amount")),
    new Prop("amount", "integer", "How much to heal."));
```

**3. Per-frame watchers.** Code that must run every frame, such as a scene watcher or an event log, subscribes to
`MainThread.EachFrame`.

**4. Marks for cutting a video.** Call `Video.Waits(true)` when the game starts to wait for the agent's next move and
`Video.Waits(false)` when a move comes. `Core/scripts/cut_video.py` (Python with numpy) then makes a copy of a video without
the time in between. Without these calls videos work as well, but cannot be cut.

**5. Tools from another mod.** A mod can add tools without referencing the harness. Its plugin class declares this method,
and the harness finds and calls it once at startup:

```csharp
private void RegisterControlTools(Action<IDictionary<string, object>> addTool)
{
    addTool(new Dictionary<string, object>
    {
        ["name"] = "status",
        ["description"] = "Whether the mod is connected to its server.",
        ["readOnly"] = true,
        ["handler"] = (Func<string, string>)(argsJson => "{\"connected\": true}"),
    });
}
```

The agent sees it as `<mod>_status`, where `<mod>` is the mod's plugin name in lower case. The full list of keys is in
`Core/Control/ModTools.cs`.

**Rules that keep hooks reliable**
- Act through the game's own code, such as a button's `onClick` or a service's method, rather than writing its state. The
  game then runs everything that follows, as it would for a player.
- A route must answer within 30 seconds. For a longer wait, start the work in the route and have the bridge poll a status
  route.
- Decompiled game code goes in the git-ignored `Decompiled/` folder for reading only. Never commit it or copy it into the
  plugin.

## Keep a game branch up to date

Merge `main` into your branch whenever the core changes, then build and test in the game:

```
git fetch origin
git merge origin/main
```

A fix to the core belongs on `main`. Make it there, keep `Core/` free of any one game's names and types, and merge it out to
every game branch.

## The seams a game supplies

| Side | The core expects | Why |
|---|---|---|
| Plugin | `UnityMcp.Control.ControlPlugin` with a static `Log` (BepInEx `ManualLogSource`) | The core logs through it |
| Plugin | Unity's, BepInEx's, Newtonsoft.Json's, Unity UI's (`UnityEngine.UI.dll`) and the Input System's (`Unity.InputSystem.dll`) references, the game's Unity version | Each game's project compiles the core against its own; buttons use Unity UI, key input the Input System (optional: `UnityMcpKeyInput`). TextMeshPro labels are read by reflection, so it is optional |
| Plugin | `CoreRoutes.Register(router, mainThread, name, version)` before the game's routes | The core's routes; a game route registered after it with the same method and path replaces the core's |
| Plugin | `MainThread.EachFrame` handlers, if any | A game's per-frame watchers, such as a scene watcher or an event log |
| Plugin | `Video.Waits(bool)` calls, optional | When the game waits for a move, for cutting that time out of a video |
| Bridge | `UnityMcp.Bridge.GameInfo`: `ServerName`, `ControlName`, `Instructions`, `StateFolder`, `StateEnv` | The MCP server's name and text; the plugin's name in messages; where config changes are remembered |
| Bridge | `UnityMcp.Bridge.Game` (partial): `ProcessName`, `GamePath`, `BasePort`, `BepInExRoot(int)` | Where the game and each instance's BepInEx are, and which port instance 1 answers on. HTTP, processes and the log are in `GameCore.cs` |
| Bridge | `static partial void IsForeign(string commandLine, ref bool foreign)` in the same class, optional | True for a copy of the game that is not the harness's: the player's own, where the harness runs from its own folders. No tool then takes it for instance 1 or stops it |
| Bridge | `UnityMcp.Bridge.Tools` (partial): a constructor that sets `m_Game` and `Mods`, adds the game's tools and ends with `AddCoreTools()` (`keyInput: false` without the Input System) | The game's tool list. Dispatch, the helpers (`Add`, `Prop`, `Get`, `Post`, `Pick`...) and the generic tools' code are in `ToolsCore.cs`; the core's own tools are in `CoreTools.cs` |

What differs per game beyond that stays on the game's branch: launching (Steam's launch environment, a mod manager's
profile), preparing extra instances, ports, the input system's wrappers, UniTask's version.

## AI declaration

This project was written almost entirely by Claude, Anthropic's AI model, working in Claude Code. A person directed the work,
chose what to build, and checked the results by running the games. Commits Claude helped write carry a `Co-Authored-By:
Claude` trailer.

The harness exists so that AI agents can test games and mods. Its tools and descriptions are written for an agent to read.

## License

The harness's code is under the [MIT License](LICENSE).

The license covers this repository's code only. The games, their code and assets, and their names belong to their owners.
Decompiled game code is never part of this repository.
