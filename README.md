# Inscryption_MCP

Lets Claude Code (or any MCP client, or `curl`) play *Inscryption*'s Kaycee's Mod: start the game, start a run, play the map, its events, battles and bosses to the end of the run, and quit. It is made for playing runs and for trying out mods without a person at the keyboard. It is the `inscryption` branch of [UnityBuildMCP](https://github.com/JamesVeug/UnityBuildMCP), whose `main` holds the parts shared by every game.

| Project | Runs | Role |
|---|---|---|
| `Inscryption_Control` | Inside the game (BepInEx 5 plugin, net48) | Serves a JSON API on `http://127.0.0.1:8795/`. Loopback only. |
| `Inscryption_McpBridge` | Outside the game (net9.0 console app) | A stdio MCP server that wraps the API as tools, and launches and quits the game. No package dependencies. |

- **The game's own code does everything.** A tool clicks the same card, slot or bell a player would, through the game's own handler. The mouse is not used, so the window needs no focus.
- **Only what a player sees.** The state never holds the draw order, the opponent's next turns or what lies under a face-down card.
- **Your save and mod profile are left alone.** The harness's copy of the game has its own BepInEx folder and its own save, both in `Run\` here ([Your save](#your-save)).
- **Vanilla by default.** Mods are loaded only when `game_launch` names them. The plugin needs no other mod, InscryptionAPI included.

## Set up

Needs the Steam version of the game (Steam running), [BepInExPack Inscryption](https://thunderstore.io/c/inscryption/p/BepInEx/BepInExPack_Inscryption/) installed through a mod manager, and the .NET 9 SDK.

```
dotnet build Inscryption_MCP.slnx -c Release
claude mcp add inscryption -- dotnet <this folder>\Inscryption_McpBridge\bin\Release\net9.0\Inscryption_McpBridge.dll
```

`.mcp.json` does the second line for sessions opened in this folder; its path is this PC's. There is nothing to deploy: the bridge copies the built plugin into `Run\BepInEx` at every launch.

| | Build property | Environment variable | Default |
|---|---|---|---|
| The game folder | `InscryptionPath` | `INSCRYPTION_PATH` | `C:\Program Files (x86)\Steam\steamapps\common\Inscryption` |
| The mod manager's profile: BepInEx is copied from it, mods are taken from it | | `INSCRYPTION_PROFILE_PATH` | `%AppData%\Thunderstore Mod Manager\DataFolder\Inscryption\profiles\Default` |
| The port of instance 1 (instance 2 has the next one, and so on) | | `INSCRYPTION_CONTROL_PORT` | `8795` |
| `ffmpeg.exe`, only for videos | | `FFMPEG_PATH` | the one on the `PATH` |

Set the build property in a `Directory.Path.props` beside `Directory.Build.props` (git-ignored).

## Play

```
game_launch                                   the Kaycee's Mod menu, about 10 seconds
run_options, run_start {"deck": "Vanilla"}    the first map
map_go {"choice": "1"}                        ... follow state.next until the run ends
game_quit                                     keeps the run
```

The game starts in a window of 1280x720 and without sound. `game_launch {"window": "1920x1080", "sound": true}` changes that, and `"window": "player"` takes the screen settings of your own game.

Every action returns once the game waits for the next decision: `done` (what was done), `said` (the dialogue meanwhile, which the game does not show), `deckChange` (cards that joined or left the deck) and `state`. `state.next` names the tool for the decision at hand. [PLAYBOOK.md](PLAYBOOK.md) is how to play a run with them.

### Tools

| Tool | Does |
|---|---|
| `game_launch`, `game_plugins`, `game_quit` | Start the game (`plugins`: mods of the mod manager's profile to run with, their dependencies come along; `["all"]` for every one) and wait for the menu; list those mods; go back to the menu and close the game. |
| `game_status`, `game_wait`, `game_speed`, `game_select_instance`, `read_log` | The state at any time; wait for the next decision after a call that ran out of time; the game's speed, 0.1 to 10; point later calls at another copy; the BepInEx log. |
| `menu_open`, `menu_click`, `menu_unlock_all` | The Kaycee's Mod menu from anywhere; an option of its screens (stats, the screens after a run); every deck, challenge, card and item unlocked in the harness's save, for when it is asked for. |
| `run_options`, `run_start`, `run_continue`, `run_status` | Starter decks and challenges; a new run, with a `deck_thought` and a `challenges_thought` for whoever watches (with a run in progress it refuses until `on_existing` says `continue` or `abandon`); the run in progress; the run in full, every card of the deck. |
| `rulebook`, `dialogue` | What the rulebook says about a sigil, item or boon; the last lines said. |
| `commentary` | The panel in the game for whoever watches: set the `plan`, add a `thought`, or set how long moves `pause` for it ([Watching a run](#watching-a-run)). |
| `video_start`, `video_stop`, `video_status` | A video of the game with its sound ([Filming a run](#filming-a-run)). |
| `map_go` | Take one of the open paths. `map.ahead` shows the nodes in sight and where they lead. |
| `event_choose` | Choose in an event, whichever it is: card choices, campfire, sacrifice stones, bone altar, backpack, woodcarver, trapper, trader, cave trial, boulders, mycologists, Goobert, a rare card. An event a mod adds offers what can be clicked in it. |
| `battle_status`, `battle_draw`, `battle_play_card`, `battle_use_item`, `battle_activate_sigil`, `battle_end_turn` | The battle as on the table; draw from the deck or the squirrels; play a card into a slot with its sacrifices; use an item on a target; use an activated sigil on a card in play (mods bring them); ring the bell. |
| `battle_choose`, `battle_cancel`, `battle_accept_surrender` | Answer a choice (a target, a searched card, the Trapper's trade); take a card, item or sigil back; take the olive branch. |
| `test_give_card`, `test_give_item`, `test_give_teeth`, `test_end_battle`, `test_event`, `run_start {"seed"}` | **Test aids: cheats** for trying out cards, items, events and mods. Not for a run that is meant to count. |
| `mod_list`, `mod_call`, `game_api` | Tools that other plugins registered; a raw call to the HTTP API (`GET /` lists its routes). |
| `screenshot`, `record_start`, `record_stop`, `record_status`, `hierarchy`, `hierarchy_find`, `ui_list_buttons`, `ui_click` | The core's own tools, the same for every game. |

Without an MCP client: `scripts/mcp.sh <tool> '<json>'` (Git Bash).

## Watching a run

A panel on the right of the game shows what the one playing is up to: the plan on top, the last thoughts below it, the newest at the bottom. A new run empties it. In the menu it stands at the bottom, clear of the decks and challenges.

- Every move on the map, in events and in battles takes a `thought`, which is shown before the move is made. `run_start` takes a `deck_thought` and a `challenges_thought`, shown while each is picked. `commentary` sets the plan, and says what belongs to no move.
- "Thinking..." with moving dots is on the panel while the game waits for the next move, so a pause does not look like a hang. It goes after 10 minutes without a move.
- Moves do not wait for a comment to be read. `commentary {"pause": 4}` makes them wait up to 4 real seconds until the game closes; `Reading Pause` in `Run\BepInEx\config\a.inscryption.control.cfg` changes it for good.
- What the game says is not shown: no lines, no voices, no time spent on them. The tools still tell it (`said`, `dialogue`). `Show = true` under `[Dialogue]` in the same file brings it back; a line that waits for a click is then clicked away.
- The credits after a won run are skipped.
- F8 in the game hides the panel and shows it again (`Hide Key` in the same file).
- The panel takes no clicks. Screenshots and videos show it.

## Filming a run

```
game_launch {"window": "1920x1080", "sound": true}   without these it is a small video without sound
video_start {"folder": "C:/Videos/my-run"}     without a folder: Videos\Inscryption\<date and time>
...                                            play, at game_speed 1: the sound of a faster game is not worth hearing
video_stop                                     joins picture and sound into run.mp4
python Core/scripts/cut_video.py C:/Videos/my-run   run_cut.mp4, without the time in which the game only waited for a move
```

- **Needs** [ffmpeg](https://ffmpeg.org/) with libx264. The cutting script also needs Python with numpy.
- Only the game is filmed and heard: no other window, no other program, and its own window may be covered. A minimized window was not tried.
- The picture is 1080p at 30 frames a second, or the window's height if that is less (`height`, `fps`).
- The sound is as loud as the game's own volume options. `video_stop` makes the whole video louder by one factor, up to where nothing clips.
- The folder also keeps `video.mkv`, `audio.wav` and `moves.txt` (when the game waited and when a move came), which the script cuts from. After that they can go. The run of 40 minutes took 1.0 GB for the picture, 0.46 GB for the sound and 1.1 GB for `run.mp4`; without the waiting it was 28 minutes and 0.7 GB.
- Call `video_stop` before `game_quit`: only it makes `run.mp4`.

## Your save

The game keeps its save in the game folder. In the harness's copy that folder is replaced, before the first read, by `Run\Save` here (`Run\Save_P2` for instance 2). If that cannot be done, the plugin disables saving and closes the game. With InscryptionAPI loaded, its `ModdedSaveFile.gwsave` goes to the same place.

- The harness's save starts empty, so decks and challenges unlock by playing, or at once with `menu_unlock_all`.
- Steam achievements are not sent. `Achievements = true` in `Run\BepInEx\config\` turns them on.
- The game saves a run on arrival at the map. After `game_quit` in a battle or an event, that node starts over.
- To start afresh, quit the game and delete `Run\Save`.
- A copy of the game you started yourself is never taken for the harness's, and no tool closes it.

## Tools from other mods

A plugin can add tools without referencing this one: it declares `RegisterControlTools(Action<IDictionary<string, object>> register)` on its plugin class. `mod_list` then lists them and `mod_call` calls them. The README on `main` describes the convention.

## Two copies of the game

`game_launch {"instance": 2}` starts a second copy with its own BepInEx folder, save and port (8796). `game_select_instance` switches between them.

## Known problems

- **The game sometimes acts without a tool call.** Seen on 2026-12-24 with instance 2, at speed 6 with mods: turns ended, one battle was played on to its end, and the player stood up from the table (`phase: FirstPerson3D`, "not at the table"). The cause is not confirmed. The likely one is the keyboard: the game stands up on the key for down or for looking down, the harness keeps it running in the background, and keys typed in another window may reach it. When a move is refused because the game is somewhere else, read `game_status`. From "not at the table", `menu_open` and `run_continue` lead back to the map.
- **Stimpack (StarCraft Core 1.4.0) can never be activated.** The fault is in the mod: `ActivatedStimpackAbility.CanActivate()` asks for `tempMod != null`, and only `Activate()` sets it. `cannotActivate` then says "it can do nothing now", also with enough health and bones. The check should probably be `tempMod == null`.
- **An activated sigil that costs energy has not been tried in the game.** None was found in the mods at hand. Sigils that cost bones or blood, take a target or trade a pelt have been.

## AI declaration

This project was written almost entirely by Claude, Anthropic's AI model, working in Claude Code. A person directed the work, chose what to build, and checked the results. Commits Claude helped write carry a `Co-Authored-By: Claude` trailer.

## License

The harness's code is under the [MIT License](LICENSE). It covers this repository's code only: Inscryption, its code, assets and name belong to their owners. Decompiled game code is never part of this repository.
