# CLAUDE.md

Harness for *Inscryption*'s Kaycee's Mod: an MCP server that plays runs and tests mods. `README.md` says what it does and lists the tools; `PLAYBOOK.md` is how to play a run with them (read it before playing one).

## The shared core

This is the `inscryption` branch of [UnityBuildMCP](https://github.com/JamesVeug/UnityBuildMCP). `Core/` comes from `main` and is shared by every game's branch; the projects take it in through `Core/Control.props` and `Core/Bridge.props` (namespaces `UnityMcp.Control`, `UnityMcp.Bridge`).

- **A core change is made on `main`** and merged here (`git merge main`) and into every other game branch. Never merge this branch into `main`.
- **Pushing:** `inscryption` may be pushed freely. Ask the user before pushing `main` or any other branch.
- Commits go straight to the checked-out branch.
- This game's seams for the core: `GameInfo`, `ControlPlugin.Log`, `Game.IsForeign` (a copy the player started). `UnityMcpKeyInput` is off: the game has no Unity Input System.
- `README.md` and `CLAUDE.md` are this branch's own (`.gitattributes`: `merge=ours`), which needs `git config merge.ours.driver true` once per clone.

## Build and run

```
dotnet build Inscryption_MCP.slnx -c Release       # nothing to deploy: game_launch copies the plugin into Run\BepInEx
scripts/rebuild.sh                                 # Git Bash: closes the harness's game, builds, starts it again
scripts/mcp.sh game_status '{}'                    # one tool call without an MCP client
```

- The plugin is net48 for Unity 2019.4 Mono, **without Reflection.Emit**: no `dynamic`, no compiled expressions, no Newtonsoft code generation (`JsonWithoutEmit.cs`).
- A running game keeps the plugin it started with. An open MCP session keeps the bridge it started with.
- Instance 2 is `game_launch {"instance": 2}`, with its own folder, save and port 8796. For scripts, `INSCRYPTION_CONTROL_PORT=8796` in front of the command then reaches it. Never use the variable to launch, or together with `instance`.

## Rules

- **The player's save is never written.** `SaveIsolation.cs` moves every save path into `Run\Save` and closes the game if it cannot. After any change near saving, compare the hashes of `*.gwsave` in the game folder before and after.
- **The mod manager's profile is only read.** Mods that are switched off there are copied under their real names; the rest are linked.
- **The game's own code does everything:** a click on the real object through `Clicks`, never a changed field. Test aids are the exception.
- **Only what a player sees.** No draw order, no upcoming turns, nothing under a face-down card, not even in a debug tool.
- **Test aids are named `test_...`** and say in their description that they cheat.
- No dependency on InscryptionAPI.
- Everything that touches Unity runs on the main thread (`Router.Add`). A route answers at once, and `/wait` says when the next decision is there.
- `Run/` and `Decompiled/` are git-ignored. Decompiled code is copyrighted: never commit it or copy it into the plugin.

## Code map

| File | Holds |
|---|---|
| `Inscryption_Control/Api.cs` | Every route with its description (`GET /` lists them) |
| `Flow.cs` | What the game waits for, `/wait`, the busy texts. **Start here when a tool returns too early or never.** |
| `State.cs` | `/state`: phase, `next`, the run, the deck's changes |
| `Clicks.cs`, `Choice.cs` | A click as the cursor makes it; one numbered, named choice |
| `Menu.cs`, `Map.cs`, `Events.cs`, `Battle.cs` | The four phases: what is on offer, and the moves |
| `Sigils.cs` | Activated sigils: which can be used now, and the click on their icon |
| `Cards.cs`, `Rulebook.cs`, `Words.cs` | Cards, sigils and items in the game's words, without its markup |
| `Dialogue.cs`, `Speed.cs` | Lines kept but not shown (config `Dialogue / Show`: shown and clicked away); the time scale |
| `Commentary.cs` | The panel with the plan, the thoughts and "Thinking..." (on and off in `Flow.Waits`), and how long a move waits for them |
| `Core/Control/Video.cs`, `Core/Bridge/VideoTools.cs` (core) | Picture and sound of the game into ffmpeg; the tools for it, and joining the two. This game's part is `Video.Waits` in `Flow.cs` and `Commentary.cs`: the marks for `Core/scripts/cut_video.py` |
| `SaveIsolation.cs` | The save kept apart |
| `TestAids.cs` | The cheats |
| `Inscryption_McpBridge/Tools.cs` | The MCP tools. `Act()` makes a move and waits for the next decision |
| `Inscryption_McpBridge/Game.cs` | Launching, instances, the BepInEx folder, the mods from the profile |

## Game code

```
ilspycmd -p -o Decompiled\Assembly-CSharp "<game>\Inscryption_Data\Managed\Assembly-CSharp.dll"
```

One file per type under `Decompiled/Assembly-CSharp/DiskCardGame/`. Read the game's sequencer before changing how an event is played: `<Something>Sequencer.cs` for events, `<Something>BattleSequencer.cs` and `<Something>BossOpponent.cs` for battles.

## Testing a change

There are no unit tests: a change is checked in the game.

```
python scripts/smoke_run.py --start --steps 60 --speed 8     # plays on with the test aids, fails on the first odd answer
python scripts/smoke_run.py --start --lose                   # a lost run and its end screen
```

- It covers menus, events and results, not play: battles are tipped with `test_end_battle`. For a battle change, play one with the tools and compare with `screenshot`.
- `test_event` jumps to any event or boss from the map.
- The same `seed` gives the same map only from the same save.
- Say plainly when a change was built but not run in the game.

## Adding a tool

1. A route in `Api.cs`. Throw `ApiException(status, message)` for what can go wrong, and name what is possible instead.
2. The tool in `Tools.cs`: `Act(...)` for a move, `Get(...)` for reading.
3. The table in `README.md`.
