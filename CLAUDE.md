# CLAUDE.md

Test harness for *Against the Storm* and its multiplayer mod. See `README.md` for what it does and the tool list, `TODO.md` for what has been seen working and found, `BACKLOG.md` for the ordered tasks (goal: a full playthrough by tools alone, the tutorial played and then the first five settlements; each item names the game code to read first and a check to run in the game). It is a port of `C:\GitProjects\TOTS_MCP` (the same harness for Tales of the Shire): look there for how a larger tool set is built on the same core.


## The shared core (UNITY_BUILD_MCP)

This folder (`C:\GitProjects\ATS_MCP`) is a clone of `UNITY_BUILD_MCP` with the `against_the_storm` branch checked out; its local `main` is the old `ATS_MCP` history, kept for reference. The parts every game's harness shares live
in `Core/` and come from the `main` branch: the plugin's HTTP server, router, main-thread queue, JSON, screenshots and other
mods' tools (`Core/Control/`), and the bridge's MCP loop, mod tools and BepInEx config edits (`Core/Bridge/`); the projects
take them in through `Core/Control.props` and `Core/Bridge.props`. Plugin and bridge code is in the namespaces
`UnityMcp.Control` and `UnityMcp.Bridge`; the assembly names, plugin GUID and ports are unchanged.

- **A core change is made on `main`** (`C:\GitProjects\UNITY_BUILD_MCP`), pushed, and merged here with `git fetch` then
  `git merge origin/main` (never `git merge main`: here that is the old history), and into every other game branch. Never merge this branch into `main`; a core fix found here is moved to `main` first.
- This game's seams for the core: `GameInfo` (the MCP server's name and text) and `ControlPlugin.Log`.
- `README.md` and `CLAUDE.md` are this game's (`.gitattributes`: `merge=ours`; the repository's config needs
  `git config merge.ours.driver true`).

## Build

```
dotnet build ATS_MCP.slnx -c Release                                          # compile both, no deploy
dotnet build ATS_Control\ATS_Control.csproj -c Release -p:DeployToGame=true   # also copy the plugin into the mod manager's profile
```

- `ATS_Control` is a BepInEx 5 plugin (net48, `LangVersion=latest`). `Assembly-CSharp.dll` is referenced with `Publicize="true"`, so private game members are accessible. Game assemblies come from `$(ATSPath)\Against the Storm_Data\Managed\`; Unity's from the `UnityEngine.Modules` 2021.3.45 package.
- The mods live in a mod manager's profile (`$(ATSProfilePath)`, by default Thunderstore Mod Manager's `Default`), not in the game folder. The deploy copies there, and the bridge starts the game with Doorstop pointed there.
- `ATS_McpBridge` is net9.0 with no package references. The build moves a locked DLL aside, so it works while sessions run; open sessions keep their old tools.
- No tests. The plugin only runs in the game. `scripts/mcp.sh <tool> '<json-args>'` (Git Bash) calls one of the bridge's tools without an MCP client: a smoke test, and how a session opened in another repository (which has no `ats` server) drives the game. `ATS_CONTROL_PORT=8776` before it reaches instance 2; it shifts every instance's port, so never combine it with an `instance` argument (that addresses port 8777). To launch or quit instance 2, pass `{instance: 2}` without the variable.
- Verification means running the game: deploy, `game_quickstart`, call the new tool, compare with a screenshot or the log. Say plainly when a change is compiled but not run.

## Testing a change

`source scripts/dev.sh` (Git Bash) gives the loop used for M0 (its header lists the helpers):

```
source scripts/dev.sh
ats_restart "MCP Test 2"        # quit instance 2 cleanly, build + deploy, start it on that test profile, press Continue
ats ui_status                   # any bridge tool on instance 2
ats time_run '{"until": "order_new"}'
ats_quit                        # clean quit: the player's profile stays the one the game opens next
```

- Test on instance 2 with only the ATS API and this harness loaded (`only_plugins: ["ATS_API_Devs-API", "ATS_Control"]`, `ats_restart`'s default): the user's choice for the playthrough, 2026-11-29 ("Disable all mods except api and mcp"). Every other mod of the profile is left out of that copy; the player's own profile and instance 1 keep them all. `ats` sets the port for you: never also pass `instance`.
- The deploy needs the game quit (the plugin's DLL is locked while it runs); `ats_restart` does both. A build alone is safe at any time.
- To repeat a run from the same moment (B-07 compared three years this way): `settlement_save_quit`, `ats_save_backup <name>`, run, `ats_quit`, `ats_save_restore <name>`, `ats_restart`. The game autosaves at season changes, so a run cannot be repeated without the copy.
- A run of several minutes: run the command in the background and wait for its notification. The bridge's `time_run` waits up to its `timeout` (default 600 s) for the plugin to report the stop.
- Screenshots land in `%TEMP%\ats-screenshots\`; read the file to see it.
- Test profiles in use: `MCP Test` and `MCP Test 2` (tutorial skipped; tools are built and checked there) and `MCP Test Tutorial` (never skipped; the recorded run). `TODO.md`, "Where things stand", says what each holds.

## Code map

| File | Holds |
|---|---|
| `ATS_Control/ControlPlugin.cs`, `HttpServer.cs`, `Http.cs`, `Router.cs`, `MainThread.cs`, `Json.cs` | The plugin, its loopback HTTP server, routing, the main-thread queue (and the per-frame watchers `State.WatchSceneLoads`, `Events.Update`), JSON helpers |
| `Api.cs` | Every route, with the description `GET /` lists |
| `State.cs` | The phase (`State.Phase()`), `/state`, `/settlement`, `/time` |
| `Profiles.cs` | The game's profiles, the test profile, the player's profile restored before a quit, `/tutorial/skip` |
| `World.cs` | B-28, B-31: the world map: the cycle as the calendar shows it, the fields as their tooltip and embark panel read them, towns, the cycle's end through the calendar's button and its popup |
| `Embark.cs` | B-29: the embark screen (difficulty dropdown, caravans, embark points and their offer, the town's name), the modifier rewards' popup, the Embark button (`world_embark`) |
| `Capital.cs` | B-30: the profile's progress (`meta_status`) and the Smoldering City's upgrades, bought through the citadel, its popup and an upgrade's preview |
| `Words.cs` | The world map tools' words: texts by key, tags taken out, currencies, effects and difficulties named as the player sees them |
| `Ui.cs` | B-01: open popups (and panels that act as one) and what holds the clock, input and Back key; a popup closed through its own Back |
| `Camera.cs` | B-02: the settlement's camera read and moved |
| `TestAids.cs` | B-03: the game's own debug console commands (`Eremite.Tools.Runtime`, Quantum Console: `QFSW.QC.dll`) |
| `Session.cs` | B-04, B-05: Save & Quit, Abandon / Move On, the result screen |
| `Events.cs` | B-06: the event log (subscribed again at each settlement load) and `time_run` (`Events.Run`) |
| `Fast.cs` | B-07: `time_fast`, a test aid only |
| `Tutorial.cs` | T-01: the tutorial's state, the script's gates in words, its tooltip; T-05: a tutorial started from the world map's tutorials button; B-37: every tutorial tooltip of the scene (`tutorial_texts`) |
| `Data.cs` | B-08: the game's data (`Settings`) in its words, with the profile's unlocks and the settlement's; finding a model by the agent's words (`One`); the recipes popup opened and read |
| `Rules.cs` | B-09: reputation, impatience (with the HUD bars' tooltips), difficulty, biome for `/settlement`; `/effects` with each effect's source |
| `MapTools.cs` | B-10: the map's landmarks and open area, an area as text, fields, the resources under no fog |
| `Buildings.cs` | B-11: the buildings list, one building as its panel shows it, its panel opened (`building_open`) |
| `Construction.cs` | B-16: the build menu's offer, a building placed through the game's placing code (`build_place`), the fields where it fits, removal (one or an area), construction priority; `RequireInput` (a tutorial script holding the input refuses the act tools) |
| `Roads.cs` | B-17: roads along the road planner's path, farm fields over a rectangle |
| `Workers.cs` | B-18: worker slots filled and freed, the woodcutters' HUD button |
| `Trees.cs` | B-20: trees marked over an area; the way to a glade (a 0-1 search through the trees from the open land) |
| `Relics.cs` | B-21: glade events read as their panel shows them, started and cancelled through `RelicPanel` itself |
| `Orders.cs` | B-22: the order slots, options drawn and picked, delivery, tracking |
| `Picks.cs` | B-23: blueprints, cornerstones and newcomers read and chosen through their popups' own handlers; B-35: the wildcard popup, the cornerstone limit's removal popup |
| `Hearth.cs` | B-24: the hearth's fire, fuels, hub and sacrifices |
| `Trade.cs` | B-25: the trader read, trades and perks through `TraderPanel`, the force button; a glade event's trader (`{relic}`, B-35) |
| `Records.cs` | B-26: `settlement_summary`, a settlement's record (score through the result screen's `ScoreCalculator`); the records themselves are in `RUNS.md` |
| `Production.cs` | B-19: recipes switched, prioritised, limited (local and global), ingredients allowed; a camp's mode; sleep |
| `Villagers.cs` | B-12: villagers by race, each race's resolve as its race panel shows it, needs |
| `Goods.cs` | B-13: goods with made and used per minute from the trends, food and fuel, one good's operations; the trends popup opened and read |
| `Alerts.cs` | B-14: the monitors' alerts and the news log |
| `Forest.cs` | B-15: hostility with its sources, the forest mysteries drawn, the undiscovered glades |
| `Outlook.cs` | B-33: `outlook`, everything on a clock in one list (`GoodsTools.Supplies` for food and fuel) |
| `Levers.cs` | B-34: resolve levers: the race panel's favour button, consumption control's permits, what serves each need here |
| `Rainpunk.cs` | T-06: a workshop's Rainpunk tab read and its engines installed through the tab's own button |
| `Payments.cs` | B-35: the payments popup (pay, automatic payment) and the game's yes-or-no question (`DecisionPopup`) answered |
| `Recorder.cs` | A run recorded as JPG frames from the rendered frame (`record_start`), for the user's videos |
| `StartupGuard.cs` | A Harmony prefix on `MetaServices.LoadingCompleted`: callbacks of menu objects a reload destroyed are dropped, so a start cannot end in "Loading Error" (TODO, Found on the way) |
| `SingleInstance.cs` | Two copies at once: the game's single-instance mutex closed in a running copy (a test aid the bridge calls before it starts another copy) |
| `Screenshot.cs`, `ModTools.cs` | Screenshots; other mods' tools (README, Extending) |
| `ATS_McpBridge/Tools.cs` | Every MCP tool; the ones that wait (quickstart, embark, save and quit, result, Move On, `time_run`) poll the plugin |
| `ATS_McpBridge/Game.cs`, `BepInExConfig.cs` | Launching and quitting copies of the game, instances and ports, `BepInEx_Pn` folders |

## Game code

`Decompiled/Assembly-CSharp/` (git-ignored) holds ILSpy output for the game, 1.11.5R: one file per type, a folder per namespace (`Decompiled/Assembly-CSharp/Eremite.Services/ReputationService.cs`). Copyrighted: never commit it, and do not copy game code into the plugin. Regenerate after a game update:

```
ilspycmd -p -o Decompiled\Assembly-CSharp "<ATSPath>\Against the Storm_Data\Managed\Assembly-CSharp.dll"
```

Read the game's implementation before adding a route that calls into it. The game's code is under the `Eremite` namespaces:

- `MainController` (always there) holds the app services and loads scenes: 0 menu, 1 settlement, 2 transition, 3 world map (`Eremite.Controller.Scenes`).
- `MetaController` holds the profile's services (`MetaStateService`, `GameSaveService`).
- `GameController` exists only in a settlement; its `GameServices` (about 120 services: `StorageService`, `VillagersService`, `BuildingsService`, `TimeScaleService`...) are ready once `GameServices.Loaded`.
- A settlement is one `GameState` object (`StateService.State`), saved as JSON.

## Rules

- Everything touching Unity runs on the main thread: register routes with `Router.Add`; they are queued to `MainThread`. Only pure, thread-safe routes may pass `offMainThread: true`.
- Act through the game's own code (a button's `onClick`, a service's method), not by writing its state.
- A route that changes a profile's progress says so in its description (`TEST AID`) and calls `Profiles.RequireTestProfile`: tests play on the harness's own game profile (`MCP Test...`, README "The test profile"), never on the user's. Do not embark, abandon or end a settlement on the user's profile without being asked.
- The harness must work with the tutorial, not only skip it (the user, 2026-11-28): no tool moves `TutorialService.Phase` itself, and a tool held by a tutorial script (clock, camera, input) says so. `MCP Test` has the tutorial skipped, for building and checking tools; `MCP Test Tutorial` never skips, for the recorded run (BACKLOG.md, The tutorial).
- A profile is switched in memory only (`ProfilesService.PerformLogout`, not `ChangeProfile`, which writes `Profiles.save`), and `/game/quit` restores the start profile on disk. Keep it that way: the user's game must open on their own profile.
- The game's scene loads overlap (mods that change texts make the menu reload several times at start). Never act on "the menu is up" from the scene and the loading screen alone: use `State.Phase()`, which stays `Loading` while a load is in flight. A profile switch made between two menu loads once gave the test profile the user's progress in memory (2026-11-28).
- A route must answer within 30 s (the HTTP server's limit). A step that saves or loads a scene (Save & Quit, the result screen's way back, Move On, embark) answers once the load has started, and its bridge tool polls `/state` for the menu or the world map. A wait for game time (`time_run`) is started by the route, ended by the plugin itself (it pauses the game the moment the event is logged), and polled by the bridge.
- A panel's buttons are often wired in its `Start`, a frame after it first shows: open it the game's way, wait until it is shown and a few frames more, then press (Save & Quit did nothing when pressed in the same frame; `Session.OpenGameMenu`).
- A question the game asks (a `DecisionPopup`) is answered with its own Confirm button (`Session.Confirm`), so the game's code after the answer runs as for a player.
- The game pauses itself through its autopause settings (`AutopauseController`: a season's start, newcomers, the trader, a glade, the window losing the focus). `time_run` stops there and says so; the agent runs it again. Do not turn those settings off: they are the player's.
- Test aids (`test_force`, `test_goods`, `test_command`, `time_fast`) are for checking a tool sooner, never for a recorded settlement. The playthrough runs at the game's speeds (3x at most): above that the villagers ate a quarter less food over a year (B-07).
- The real mouse matters: at or past the window's edge it drops the camera's focus (edge scrolling), so the camera code steps a glide itself when the controller did not (`steppedByHarness`). Expect the same for anything else that reads the pointer.
- Files mix LF and CRLF line endings (git's `autocrlf`). Edit them with the Edit tool, or with a script that keeps the file's own line ending; a replace that assumes `\n` silently misses in a CRLF file (it did once in this repo).
- Other mods add their own tools by declaring `RegisterControlTools(Action<IDictionary<string, object>>)` on their plugin class (`ModTools.cs`, README "Extending"). Keep that convention BCL-only: a mod must never need a reference to this plugin. Prefer adding a mod's features as tools in that mod over reflecting into it from here.

## Adding a route and tool

1. `ATS_Control/Api.cs`: `router.Add(method, path, description, handler)`. Throw `ApiException(status, message)` for expected failures.
2. `ATS_McpBridge/Tools.cs`: `Add(name, description, run, props…)`, usually `args => Get(path, Pick(args, …))` or `Post(…)`.
3. Update the table in `README.md`, and when the item's check has been seen in the game, `TODO.md`'s "Seen working", the item's line in `BACKLOG.md` ("Done <date> (TODO)"), the code map above for a new file, and `TODO.md`'s "Found on the way" for anything about the game that cost time to learn.
