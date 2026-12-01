# TODO: what the harness needs for a full playthrough

What TOTS_Control and the MCP bridge still need before they can play *Tales of the Shire* start to finish. Today they can:
- walk (NavMesh, with the game's road graph on long walks), warp, and find objects, NPCs and map places;
- walk to the current quest objective, or up to any NPC or object, and interact with it in one call;
- click labelled UI buttons, interact, and run dialogue with choices, blank steps and the exit response;
- hand items over inside dialogue: a quest's cost choice, an NPC's trades, with cancel;
- tap any input action for one frame, and drive a virtual gamepad (tap, hold, release, sticks, triggers);
- read the quests (and wait for them to change) and the inventories, and skip a quest with the game's own skip;
- read the clock and the player's sleepiness, sleep through a night (bed, confirmation, day summary), follow a pass-out, and move time for tests;
- wait for any game state, or a day transition to start or end;
- tell when a cutscene plays and whether it can be skipped, wait it out (the walk, approach, gather and skip-to jobs and `modal_advance` do too), and skip it the player's way (hold A while the prompt shows) or with the game's own cancel;
- check the mail: walk to the mailbox, read every letter, claim the attached items (rewards that did not fit the backpack arrive this way), close it with Back;
- pick any icon-grid cell by name (inventory, ingredients, recipes, stations, seasonings);
- cook a meal end to end: recipe, ingredients, stations and seasonings, every minigame on the virtual gamepad, store, close;
- catch fish end to end: equip the rod, find a fish and a spot on the bank, cast, hook, reel (an in-game autopilot), keep or release, and report each catch;
- list forageables with why each can or cannot be picked, and gather them by name and count;
- open storage (the pantry), move items in and out through its own screen, and answer the full-backpack screens (reward trashing, the fishing swap);
- garden as a player: plant seeds through the backpack's Seed Bag and decorate mode (aimed by an override of the decorate ray), water dry beds by holding Use with the watering can and refill it at water, harvest ripe plants, and read beds, plants, the can and the seeds;
- shop: walk to a shopkeeper at work, open the shop through their dialogue, buy and sell through the shop screen (quantity, confirm, Buy/Sell page), close it, and report the trades and the money;
- decorate as a player: enter decorate mode (the hold of Select), take furniture and decorations out of storage through its own screen, aim them (indoors, outdoors, on walls, on tables), turn them with the triggers, place, move, stash and cancel, with the game's verdict in its own words;
- hold a shared meal: invite guests at the letter desk (venue, guests, letter), ring the venue's bell on the day, set one dish on each guest's plate, start the meal, skip the cutscene, and report each guest's satisfaction and friendship XP;
- report and get past tutorials and other modals, answer reward item choices, and switch tutorials off;
- back up, restore and checksum the saves, save checkpoints and load any save from the world;
- skip to later parts of the game with test aids (§17): items, money, unlocks, time, date, season and weather, friendship, fellowship, clubs, warps to named places, mail, cutscene replays, and the story itself (`debug_story_skip_to`);
- use tools that other mods register (§18): the Multiplayer mod's status, host, join, leave, configure and test bots.

**Test aids were renamed on 2026-11-18 (§17):** `time_set` and `time_speed` are now `debug_time`, `time_next_day` is `debug_next_day`, `quest_skip` is `debug_quest_skip`, `tutorials_skip` is `debug_tutorials_skip`, `cooking_unlock_station` is `debug_unlock {category: station}`, `fishing_debug_fish` is `debug_fish`, `rewards_queue` is `debug_reward_queue`. The HTTP routes did not change. Evidence written before then keeps the old names.

Areas are ranked from **most to least common** in normal play.

**★ = non-negotiable:** the story can't be finished without it. Each ★ was either seen in game or found in the game's tutorial or quest code. Unmarked areas are needed for some quests or for a complete game, or haven't been confirmed yet.

Sources: a read of the decompiled game code (2026-11-15), the Old Noakes test run that same day, and the test runs noted in each section. Class and member names come from `C:\GitProjects\TOTS_Multiplayer\Decompiled\Assembly-CSharp\TotS\`. **Nothing below has been tested in game unless it says so.**

| # | Area | How often | Harness today | |
|---|---|---|---|---|
| 0 | [Input: hold, release, sticks](#0-input-hold-release-sticks-) | Every activity | Virtual gamepad: tap, hold, release, sticks, triggers | ★ |
| 1 | [Getting around](#1-getting-around-) | Constant | Walk (long walks too), find NPCs and places, walk to the objective, walk up and interact, into the player's home | ★ |
| 2 | [Quests](#2-quests-) | Constant | Read, wait for changes, skip | ★ |
| 3 | [Dialogue](#3-dialogue-) | Constant | Lines, choices, continue, leave, blank steps; cost choice and trading (`dialogue_give`, `dialogue_trade`, `dialogue_cancel`) | ★ |
| 4 | [Gathering](#4-gathering-) | Every outing | `world_forageables` (usable or why not), `gather {item, count}`, pick reports, backpack-full refusals | ★ |
| 5 | [Inventory management](#5-inventory-management-) | Every session | Read; pick grid cells by name; equip a tool; storage screen moves; full-backpack choices | ★ |
| 6 | [Modals, tutorials, rewards](#6-modals-tutorials-rewards-) | Often (constantly early on) | Report, advance, confirm/cancel, tutorials off; reward trashing and reward item choice answered | ★ |
| 7 | [Cooking](#7-cooking-) | Most days | Whole meals (`cook`): grids, stations, seasonings, tap/timer/shake/instant minigames on the pad, texture steering | ★ |
| 8 | [Gardening](#8-gardening) | Daily watering; planting every few days | `garden_status`, `garden_plant` (Seed Bag, decorate mode, aim override, Pick), `garden_water` (hold Use; refills), `garden_refill`, `garden_harvest` | |
| 9 | [Sleeping and the day cycle](#9-sleeping-and-the-day-cycle-) | Once a day | Clock, sleepiness, `sleep` (bed to new day), pass-outs; time skips for tests | ★ |
| 10 | [Mail](#10-mail) | Often | `mail_check` (walk, open, read, claim, close), `mail_status`; rewards by mail; `debug_mail` | |
| 11 | [Shops](#11-shops) | Often | `shop_buy`, `shop_sell` (walk, talk, shop choice, trade, close); `shop_status`, `shop_open`, `shop_trade`, `shop_page`, `shop_close`; detected in `/state`, `modal_status`, `dialogue_status` | |
| 12 | [Fishing](#12-fishing-) | Occasional | Whole catches (`fish_catch`): find, walk, aim, cast, hook, reel autopilot, keep or release; catch reports; fish table | ★ |
| 13 | [Cutscenes](#13-cutscenes-) | Occasional | Detect (`/state`, `cutscene_status`), `cutscene_wait`, `cutscene_skip` (the hold, then the game's cancel); jobs wait them out | ★ (waiting) |
| 14 | [Decorating](#14-decorating) | Occasional | `decorate_enter`, `decorate_place`, `decorate_move`, `decorate_stash`, `decorate_rotate`, `decorate_cancel`; storage, placed items, quest steps in `decorate_status`; walls, tables, refusals | |
| 15 | [Shared meals](#15-shared-meals) | Occasional (the story has 7) | `shared_meal_invite` (desk), `shared_meal` (bell, dishes, cutscene, results) or `shared_meal_start` / `_place` / `_eat`; `shared_meal_status`; `debug_shared_meal` | ★ |
| 16 | [Saves and test runs](#16-saves-and-test-runs) | Every test run | Backup/restore with checksums, checkpoints, load from anywhere | |
| 17 | [Debug tools (test aids)](#17-debug-tools-test-aids) | Test setup | `debug_*`: items, money, unlocks, clock, season, weather, dates, friendship, fellowship, clubs, garden, story list and skip-to, where dialogue asks for items, the rewards database, mail, cutscene replays; warp to named places | |
| 18 | [Extensions: other mods' tools](#18-extensions-other-mods-tools) | Multiplayer tests | `GET /mods`, `/mods/{mod}/{tool}`; the bridge lists them (`list_changed`), `mod_list`, `mod_call`; the Multiplayer mod's `multiplayer_*` | |

---

## 0. Input: hold, release, sticks ★

Every area below depends on these.

**Verdict (2026-11-17): virtual gamepad.** `VirtualGamepad.cs` adds an Input System `Gamepad` (`InputSystem.AddDevice`) and drives it with queued state events, so it is real input: one mechanism covers holds, releases, sticks, triggers and InputAction callbacks. Routes: `/gamepad`, `/gamepad/press|hold|release|stick|trigger|reset|remove`, and `/input/action` to inspect an action. Bridge tools: `gamepad_button`, `gamepad_stick`, `gamepad_trigger`, `gamepad_status`, `gamepad_reset`, `input_action`. No per-reader patches are needed. `/input/press` (the one-frame patch) stays for actions with no gamepad binding.

Evidence from one in-game run (Continue on the "Finding Your Feet" save, Multiplayer mod hosting on Steam, game launched by `game_quickstart`):
- **The left stick walks the hobbit.** `/gamepad/stick {y: 1, seconds: 3}`: `Movement/GamepadMove` read `(0, 1)` from `/TOTSControlGamepad/leftStick` in phase Started, at about 1.5 m/s. The hobbit walked about 5 m and stopped when the stick recentred. Two pushes raised 2 started, 2 performed and 2 canceled callbacks, so `ReadValue<Vector2>()` and `.performed` both see the pad.
- **The right stick turns the camera:** 1 s at `x: 1` turned the camera yaw from 272° to 32°.
- **A held button is seen as held.**
  - Right trigger held (`Movement/Skip`): phase Performed, `InputManager.InputButtonPressed` true, the hobbit in the skip pose, speed up from about 1.55 to 3.1–3.3 m/s.
  - `A` (`Interaction/Use`) held 3 s on a chicken: the interaction stayed in `QuickUsing`, with `InputButtonPressed` true, for the whole hold. A tap went `QuickUsing` → `Idle`.
  - A real long-use (tool equipped, `CanLongUse`) was not tried: this save has no tools yet.
- **`InputButtonDownOrHeld` fires its tap on release.** In GamePad mode the map opens through `InputButtonDownOrHeld(Interaction/GamePadOpenDecorationMode, …, StartOpeningMap, …)` when `select` is released.
  - The one-frame `/input/press` of that action did nothing (state stayed `Default`).
  - A pad tap of `select` opened the map (state `Photo Mode`, screenshot), and a `B` tap closed it.
- **The existing tools still work with the pad present.** `player_walk_to` arrived (5.4 m in 1.8 s), and `POST /player/interact` (the `InputPress` patches) put the interaction into `QuickUsing`. While the autopilot walks, it overrides the left stick.
- There were no errors in the log, and the device was removed at quit (`Virtual gamepad removed`).

**What GamePad control mode is and what it changes** (from the game code):
- **The game starts in GamePad mode** (`ControlModeInput.m_ControlMode = GamePad`) and only leaves it on keyboard or mouse input. So a harness-launched game that nobody touches is already in GamePad mode, with or without the virtual pad. `GET /gamepad` reports `controlMode`.
- **Switching** happens on `performed` of any action (`ControlModeInput.ActionPerformed`):
  - to GamePad on a gamepad button, or a stick or trigger past 0.5;
  - to mouse and keyboard on a keyboard key, a mouse button, or 50 px of accumulated mouse movement. **Not tested:** a real key or mouse move switching it back (sending real input to the desktop was avoided).
- **Bindings:** the game binds actions to every device (no pairing or binding mask), so the pad works in either mode. But readers that branch on the mode read only that mode's controls.
- **In GamePad mode:**
  - The cursor is hidden and locked while the game window has focus (`InputManager.UpdateMouseVisibility`), and prompts show Xbox glyphs.
  - The map opens on release of `select`, and decorate mode is entered by holding `select` (`GamePadOpenDecorationMode`, `DecorateLongPressDuration`). With mouse and keyboard, both are taps on press.
  - Decorate placement is tap-tap rather than drag-and-release (`DecorateInput` ~2196, 2260).
  - Fishing reads its pull direction from `Movement/GamepadMove` (not `Fishing/GamepadFight`, which nothing reads), cooking stir/shake reads the left stick (`StirGamepad`, `ShakeInteraction`), and the camera uses the gamepad yaw/pitch speeds.
  - Menus select a default button (`DefaultUISelection`). While a UI element is selected, `InputManager.UIHasFocus` is true and movement and interaction are ignored.
  - Interaction targeting is the same in both modes, except when decorating with the mouse.
- **Focus:** with `runInBackground` set, the Input System disables any device that cannot run in the background when the window loses focus (`backgroundBehavior = ResetAndDisableNonBackgroundDevices`). The plugin answers that query for the pad (`InputSystem.onDeviceCommand`), and the device reports `canRunInBackground: true`. **Not exercised:** a game launched by the harness is never activated, so Unity reports itself focused even behind other windows and never ran the focus-lost path.

- [x] **Held presses.** `gamepad_button {hold: true, seconds}`, or until `release`. The press is a real device state, so `JustPressed` fires once and `Pressed` on every frame after it.
  - Still to try in play:
    - fishing cast
    - leaving decorate mode (about 0.33 s)
    - cooking hold stations
    - stashing furniture
    - cancelling a recipe
    - a tool long-use of `Interaction/Use`
  - Tried: the cutscene skip (`UI/PickHold`, 1.5 s) skipped a quest cutscene and the intro scene (2026-11-18, §13).
  - Tried: watering (2026-11-19, §8): a hold of `Interaction/Use` with the watering can out became the can's long use and poured 0.25-1 s after the press; leaving decorate mode by holding `Decorate/ExitDecorateMode` 0.75 s (§8).
- [x] **Release.** A tap or hold ends in a real release (`wasReleasedThisFrame`), so `InputButtonDownOrHeld` taps fire. Verified with the map. The same path serves:
  - shop Buy/Sell mode switch (`UIInput.BuySellScreenWrapper.EnterSellMode/EnterBuyMode`): seen 2026-11-19 (§11), a pad tap switched the page
  - `GeneralUI.CancelTap` (only the trading and gift screens listen to it)
  - Mailbox Back
  - gamepad decorate entry
- [x] **Axis values: decided, virtual gamepad.** Sticks and triggers set real values that `ReadValue` and the callbacks see. Still to try in play:
  - cooking stir/shake (`CookingUI/StirGamepad`, `ShakeInteraction`)
  - decorate camera and rotation triggers
  - the gamepad tool wheel (`NavigateEmotes`)
  - Seen (2026-11-18, §13): pad presses count for `InputSystem.onAnyButtonPress`; an A tap restarted the skip prompt's timer, and a hold's own press showed the prompt one frame later.
- [ ] **Stick by world direction.** Stick values are camera-relative, and the camera turns as the hobbit moves, so a fixed stick value curves. Either add a world-direction mode that re-aims every frame (as `player_move` does through the autopilot), or keep using the autopilot for walking.
- [x] **Wait for any game state** (2026-11-18): `game_wait {until: game_state | game_state_gone, state}` matches the active state, any awake state in the chain (`/state` now lists them in `states`) or the day transition's sub-state, e.g. `Cooking`, `Fishing`, `Decorate`, `ModalUI`, `Dialogue`, `Mailbox`, `BuySell`, `DaySummary`. `day_transition` / `day_transition_done` wait for a night to start or end. Seen in game: `day_transition` woke when the player passed out, and `game_state DaySummary` at a `time_next_day` summary (§9).
  - The map and photo mode both report `"Photo Mode"` (`InteractionGameState.cs:203`), so they can't be told apart this way.
  - `cutscene` / `cutscene_done` wait for a cutscene to start or end (2026-11-18, §13).

## 1. Getting around ★

**How often:** constant. **Have (2026-11-18):** `player_walk_to` (NavMesh, road-graph waypoints on long walks, sidesteps), `player_walk_to_objective`, `player_interact_with`, `npc_find`, `places_find`, `nav_route`, `world_find` (`interactable`), `player_warp`, `world_sample_navmesh`. Code: `Navigation.cs` (NPC and place lookups, the approach job, route reports) and `Autopilot.cs`.

Evidence, from seven game starts on 2026-11-18 (Continue on the "MrPlayer Tunnelly 04th Summer" save, Multiplayer mod hosting on Steam; the bridge tools run from a scratch build over stdio):
- **The story's first three objectives, played through the tools.** Each walk ended within 0.7 m with the game highlighting the NPC, and Use opened their dialogue (`Default -> Dialogue`, first line read back):

  | Step | Tool | Straight | NavMesh path | Time | Notes |
  |---|---|---|---|---|---|
  | Find and ask Old Noakes | `player_walk_to_objective {interact}` | 37.7 m | complete, 81 m | 31.8 s | "Who are you?" |
  | Ask Farmer Cotton | `player_interact_with {name: "Farmer Cotton"}` | 53.5 m | complete | 23.1 s | He was working at the Village Square store, not at the farm. |
  | Find and ask Delphinium | `player_walk_to_objective {interact}` | 145.7 m | **partial**, ends 72 m short | 62 s | 10 road-graph waypoints; 9 re-aims as she foraged. |

  After Delphinium the tracked step became "Find and ask Willow about the missing Book of Rules" (Willow Took, 68 m).
- **`nav_route` matches the game.** The road-graph route to Old Noakes was the map's own guidance path (`MapLocationManager.CurrentNavigationPath`) node for node: 9 nodes, the same positions.
- **Long walks.** The NavMesh exists far from the player (259 m away it was there), but `NavMesh.CalculatePath` gives up on long paths: `PathPartial`, ending 72-174 m short. The autopilot then walks the road graph:
  - Delphinium (first try, 100.6 m straight): 41.8 s, 4 waypoints, then a complete path; 17 re-aims.
  - The far end of the road graph, (-135.5, 11.4, 69.9): 259 m straight, 325 m walked in 105 s, 15 waypoints, 2 sidesteps, arrived 0.99 m away.
  - The player's home kitchen, 195 m: 73.5 s, 8 waypoints.
- **Stuck on a signpost (fixed).** The first long walk stopped after 60 m: road-graph nodes sit at signposts, and the post is not cut out of the NavMesh, so the path ran into it. The autopilot now steps aside (to the side with more open NavMesh) when it has steered for 0.75 s without moving 0.2 m, then re-plans.
- **Objects.** `player_interact_with {object}` picked a Penny Bun (30.7 m, 20.2 s) and a Hedge Mustard (23.6 m, 11.4 s); each reported `added … Backpack` and the object gone.
  - The nearest NavMesh point to an object can be on a roof or a stair above it. A noticeboard's put the hobbit on the Ivy Bush's grass roof; a mushroom's put him on a spiral stair 1 m above it, outside the touch sphere's reach. So objects get stand points: 0.8-1.7 m beside them, at most 0.4 m above and 1.4 m below their base, with a complete path. If nothing is highlighted, the job tries the next three.
  - Two objects were never highlighted from any stand point: the Fishing Club noticeboard (the clubs are probably not unlocked yet) and a blackberry bush. The bush's spawner grew no berries on that refresh (§4). The job now says why for forageables, for interactables the game switched off, and for a story "look at" prompt in the way.
- **Interiors: walk-in buildings work.** Walking into the General Store (to Nora, 104.8 m, 36.8 s) ended indoors: interior camera, "The Burrowses' Shop & Home" banner, area `GeneralStoreInteriorAreaId`. Walking out to the Village Square took 5.6 s. The Green Dragon worked the same way (13.2 s, `GreenDragonMusicZoneAreaId`).
- **The player's home looked closed on this save, but it is not.** Its `HouseInterior` scene streams in place when the player is near (`ExteriorHomeFacade` hides the outside). The path to the kitchen stove was `PathPartial`, the save is before the "Welcome Neighbour" quest (`T_P_A1WCN_WelcomeNeighbour`), there are `DoorBlocker` and `ProgressBlockDoor` objects, and the player still lives at the Ivy Bush.
  - **Correction (2026-11-18, §9):** a walk from the Ivy Bush to the bedroom's bedside spot went in through the front door: 77 m in 36 s, by 3 road-graph waypoints, with a complete 15.9 m NavMesh path from just outside the bedroom wall. The `PathPartial` above was probably the distance (long paths always come back partial), not an island. The kitchen was not retried on foot.
  - Beside the bed, a story "look at" prompt (`LE_Intro_Bed1`) wins the highlight from most spots; the approach now steps away from such rivals (§9).
- **The bridge tools**, from the scratch build: `npc_find`, `places_find`, `nav_route`, `world_find {interactable}`, `player_walk_to_objective`, `player_interact_with`. No errors from TOTS_Control in the log. All 17 save files matched the backup afterwards: none of these walks or talks is a save point.

- [x] **Find an NPC by name:** `npc_find` / `GET /npcs`.
  - It covers the named cast from `NPCManager` (spawned or not: 17 on this save) and every other `NPCHub` in the world: villagers (`Hbt_Tertiary*`) and animals. Pooled copies parked at y = -10000 are left out.
  - Each NPC comes with: position, `spawned`, `asleep`, where the game says they are (`GetCurrentNPCLocation`), their scenario (e.g. "Work at Store", "Forage behind Home"), and a `walkTo` point.
  - Not spawned (Gandalf and the Assessor here, "Despawn Scenario"): the position of their current or spawn map location.
- [x] **Walk to a quest target:** `player_walk_to_objective`.
  - The target is the tracked step (the HUD's rule): its characters first, then its places. `index` picks one.
  - A moving NPC is re-aimed every frame once they have moved 10% of the remaining distance (0.3-5 m).
  - It ends within 0.7 m, turns to face them (facing input with no movement turns the hobbit on the spot), and checks that the game highlights them.
- [x] **Walk up and interact in one call:** `player_interact_with {name | npc | object | place}`.
  - It presses Use once the target is highlighted and waits for the game to react: game state, dialogue, items, quest version, or the object gone.
  - If the NPC is not highlighted, it steps closer (0.35 m) once.
- [x] **Long walks:** where the NavMesh path is partial, walk the game's road graph (`NavigationGraph.FindPath`, the network behind the signposts and the map's guidance), to the furthest node within 70 m that has a complete path. Untested: a target with no NavMesh at all. The code accepts one further than 40 m and re-samples it as the walk goes, but every target tried had NavMesh.
- [ ] **Interiors:**
  - [x] Village buildings: tested in and out.
  - [x] The player's home: the bedroom, on foot from the Ivy Bush (2026-11-18, §9).
- `/player` and the approach job report `where`: `MapLocation.CurrentLocation` and the player's `AreaVisitor` areas (type and id, e.g. `GeneralStoreInteriorAreaId`, `TGT_Festival_Lockdown_AreaId`).
  - `MapLocation.CurrentLocation` only changes when an area is entered, so it can lag: it said "The Burrowses Shop & Home" outside the Ivy Bush.
- The game has no fast travel; warping stands in for it.
- Many map places are untranslated (their key comes back, `..._Location.DisplayName`). `places_find` then shows the identifier.

## 2. Quests ★

**How often:** constant. **Have (2026-11-17):** `GET /quests` / `quest_status`, and `POST /quests/wait` / `quest_wait` (`Quests.cs`).

- [x] **`GET /quests` / `quest_status`:** active tales and the current step text.
  - Each tale (`TaskTrackerManager.RootTrackers`) lists its active steps (`AllActiveStepChildren`). For each step it reports:
    - the text: `DescriptionKey` localised through `ArticyDatabase.Localization`, with tokens resolved by `ArticyExtensions.ResolveWithVariables`;
    - `TaskTrackingProgressValues` as `{count, total}`;
    - the targets, read from the step's own dictionaries (`m_TaskLocationsDict`, `m_TaskCharactersDict`). The public getters would drop any target that is not registered at that moment. Places and NPCs come with a position, distance and NavMesh `walkTo` point; NPCs also say whether they are spawned and asleep.
  - `tracked` is the pinned tale's first step with text, the HUD's rule.
  - `talesLog` mirrors the Lorebook: `tales` or `discoveries`.
  - Also reported: fellowship act and progress, `IsFTUEComplete`, `IsQuestCutsceneActive`, and the active quest count. `all=true` adds every `GetActiveQuests()` entry with its Articy technical name.
  - Articy IDs are given as hex strings: as JSON numbers they lose precision in most clients.
- [x] **Wait for a step to change.**
  - `versions.version` moves when a tale or step starts or ends, or a step's text or progress changes. `questsVersion` moves when any active quest starts or ends; `completedCount` counts `QuestCompletedEvent`s, and `recentlyCompleted` names the last ten.
  - `POST /quests/wait {what, since, timeout ≤ 25}` waits on one of them. `quest_wait` loops that call up to its own timeout (default 120 s), then returns `quest_status`.
- Evidence (2026-11-17, Continue on the "Finding Your Feet" save, Steam transport):
  - **Matches the game's screens.** `/quests` gave the tracked step "Find and ask Old Noakes about the missing Book of Rules", which the HUD showed word for word. The Lorebook's tales log listed only "Finding Your Feet", the one tale `/quests` puts in `tales`. It showed "Become a Local 23%", Act 1, the fellowship values `/quests` reports.
  - **NPC target reached.** The step's character, Old Noakes, came with a `walkTo` point 33 m away. `player_walk_to` it with tolerance 0.7 put him in reach (`/player/interact` touching him at 0.66 m).
  - **The reads follow the story.** These events moved the counters as follows:

    | Event | `version` | Quests completed | Step afterwards |
    |---|---|---|---|
    | Old Noakes' conversation | 2 → 4 | 3 | "Ask Farmer Cotton" (main tale; "Find and ask Old Noakes" moved to `completedSteps`); new tale "First Catch": "Equip the Fishing Rod" |
    | Rod equipped | | `MTV_FIS_FishingRod_Equip` | "Hook a fish" |
    | First hook | | `MTV_FIS_Fishing_Hook` | "Catch three fish", progress 0/3 |
    | First fish kept | | | progress 1/3 (`progressChanged` 3) |

    A blocking `/quests/wait` running in the background answered `changed: true` after 3.0 s (rod equipped), 10.7 s (hook) and 13.5 s (fish kept).
  - **The bridge tools.** Run over stdio against the game (after the redeploy and restart), the new bridge's `quest_wait` timed out correctly when nothing changed. Started before a 26 s walk to Noakes, it woke mid-conversation (version 2 → 3, `MTV_FIS_Prompt_Dialogue` completed), so the loop across several 25 s calls works.
  - **`tracked` can be null between steps.** At that moment `tracked` was null: the pinned tale had no step with text until the next step started. A script should wait again rather than read null as "no objective".
  - **The ModdingTools log flood does not disturb the counters.** `Quest.CompleteInternal: MTV_FIS_FishingRod_Equip` was logged about 5,700 times, yet `QuestCompletedEvent` fired once for that quest, and `questsChanged` stayed at 5 for the whole run. So the game raises the event once; the flood is only logging.
- [x] **Skip, to speed up tests (not instead of playing):** `POST /quests/skip {name, next}` / `debug_quest_skip` (was `quest_skip`) calls `QuestManager.SkipQuest(quest, next)`, the debug panel's "simulate" path. Every active node under the quest is queued, and on the next quest update each runs its clients' `IQuestSkippable.Skip` (warps, items, flags). `{name}` is an active quest's name, Articy technical name or id.
  - Skipping several steps up to a named tale: `debug_story_skip_to` (§17).
  - Evidence (2026-11-18, on a checkpoint just after Old Noakes): `quest_skip {name: "MTV_GAR"}` queued 21 nodes. `MTV_FarmerCotton_GetAcquainted` completed without its dialogue, Farmer Cotton's reward tutorial "Watering Can Unlocked" opened, the player was moved to (-10.2, 4.3, -21.6), and the tracker went to "Find and ask Delphinium about the missing Book of Rules".
- [ ] **Unknown:** `QuestCompleteQuestOnTrigger` steps fire on `OnTriggerEnter`. Check whether warping into the trigger counts, or whether the player has to walk in.

## 3. Dialogue ★

**How often:** constant. **Have:** `player_interact`, `dialogue_status`, `dialogue_continue` (tested 2026-11-15 on Old Noakes' whole first conversation); `dialogue_leave`, `dialogue_give`, `dialogue_trade`, `dialogue_cancel` and blank-step reports (2026-11-18). Code: `Dialogue.cs`, `HandIns.cs`.

- [x] Read the speaker, line, player line and choices.
- [x] Continue, and answer a choice by index or text.
- [x] Wait through scene changes inside a dialogue.
- [x] **Gifting, trading and cost choice** (2026-11-18). ★ Quests ask for items this way.
  - **What the game does** (from the code): the dialogue screen (`DialogueUIScreen`) swaps its line panel for a hand-in screen, and the game state stays `Dialogue`. The `"DialogueGifting"` state is defined but never created.
    - **Cost choice** (mode `Gifting`, `GiftUIScreen` + `CostSelectionUI`): a quest's `CostHandIn` node asks for items: a named item, any item of a category (Vegetable, Herb, Berry), a meal of a flavour or quality. Each pick from the backpack grid fills one requirement and leaves the backpack at once. Confirm runs `GiftUIScreen.ConfirmGift` and the success branch. Cancel gives the picks back and takes the cancel branch; some cost nodes (`RemoveCancellation`) cannot be cancelled.
    - **Trading** (mode `Trading`, `TradingPanel`): the NPC's trade list (`TradingDatabase`, offered at friendship levels in each trade's range). Picking a trade opens the same `CostSelectionUI` for its cost items; Confirm runs `TradingPanel.ConfirmTrade`, which awards the trade's reward.
    - **Gifting** (`GiftingPanel`): nothing opens it. The mode switch never shows that panel, and no dialogue node in the game's data has the Gifting feature (`debug_handins {kind: gift}` lists 0). The route handles it anyway; untested.
    - **Restart on cancel** (`QuestRestartDialogueOnCostGiftingCancel`): only 5 quest steps have it: Delphinium's Own Cures (herbs), Young Tom's cow lures (vegetables, 3) and Orlo's pie. `debug_handins` lists them as `restartOnCancel`; `dialogue_cancel` reports a restart in `restartedDialogue`.
  - **Routes and tools:**
    - `dialogue_status` (`GET /dialogue`) reports `mode` and, when a hand-in screen is open, `handIn`: the screen, the NPC, each requirement (item or category, minimum quality, flavour, what was given), the stacks offered, `given` ("1/3"), whether Confirm is unlocked; on the trade list each trade with its costs, what the backpack holds and why a trade cannot be made.
    - `dialogue_give {item | items | auto, quality, confirm}` (`POST /dialogue/give`): picks cells through the EventSystem and `PickSlot` (the grid's own pick), checks each pick was taken, then presses Confirm (its `onClick`).
    - `dialogue_trade {item, pay, confirm, force}` (`POST /dialogue/trade`): selects the trade and runs its `OnPick`, pays, confirms.
    - `dialogue_cancel {undo}` (`POST /dialogue/cancel`): what Cancel does on each screen (`ForceCancelGift`, `ForceCancel`, `CancelTrading`; `undo` takes back only the last pick).
    - `dialogue_continue` returns at once when a hand-in screen replaces the line.
    - Test aid `debug_handins` (`GET /debug/handins`): every `CostHandIn`, `Gifting` and `Trading` node in the game's data, with the cost, NPC, tale and whether the backpack holds it, plus every NPC's trade list. 21 cost nodes, 15 trade nodes, 0 gifting nodes.
  - **Evidence** (2026-11-18, three game starts, Continue on the "MrPlayer Tunnelly 04th Summer" save, Steam transport; bridge tools from a scratch build):
    - **Cost choice, Willow's "Restore the Foraging Club"** (3 Windfall Wood, cancellable). Reached with test aids: `debug_story_skip_to` to `TCR_ForagingClub`, which stopped three times on things a skip cannot do: "Prepare two meals for Nora and Fosco" (`debug_give` 2 Very Good Fish Cakes), "Use Nora's key in the writing desk" (Use on the quest's own interactable at the home desk), and the act 1 gate (`debug_fellowship {villagePoints: 140}`); then a skip-to `Dlg_9CA6EA69` to "Return with the wood to Willow". The skips gave the wood.
      - `dialogue_status`: `costChoice`, Willow Took, 3 × Windfall Wood wanted, "0/3", Windfall Wood ×5 offered, button "Gift" (screenshot: the same).
      - `dialogue_give {item: "Windfall Wood", confirm: false}`: "1/3", one wood left the backpack. `dialogue_cancel`: `ForceCancelGift`, the wood came back, the player said "Never mind!", the dialogue ended and the step stayed. No restart: this quest has no restart behaviour.
      - Talking again, `dialogue_give {auto: true}`: 3 given, "Gift" pressed; Willow: "Nice job. Daisy will be very happy!"; 3 wood removed (5 → 2). The dialogue went on to Daisy (a blank step at the scene change) and the step became **"Return to Nora"** (`TCR_FOR_Return_Dialogue` completed).
    - **Trading with Willow** (friendship 1; her nut trades cost 1 Windfall Wood): menu choice "So you want to trade, then?" opened `tradeSelect` with Chestnut, Hazelnut, Walnut ×3 each, all valid (screenshot: the same list). `dialogue_trade {item: Hazelnut}`: 1 wood removed, **Hazelnut ×3 added**, Willow: "I suppose we could trade some other time." (the trade's success text), then "Something else?". A second trade in the same conversation (Walnut) worked the same way.
      - Cancel: `dialogue_trade {item: Walnut, confirm: false}`, `dialogue_give {auto: true, confirm: false}` (1/1), `dialogue_cancel` gave the wood back and returned to the list; `dialogue_cancel` again left trading: "Run out of luck?" (the fail branch).
    - Fixed while testing: the cost screen is reused, and until the end of the frame it opens in it still filters with the last trade's (emptied) cost list, so a pick right away found nothing pickable. The pick now waits two frames and for a pickable cell.
  - **Not reached:** a category or meal cost (the 21 cost nodes include Vegetable, Herb, Berry, flavoured and 3-star meals), a cost that cannot be cancelled, a restart on cancel, the gifting panel, a trade the game marks invalid.
- [x] **Blank dialogue steps** (2026-11-18). A node with no text leaves the box showing the previous line, or nothing. `GET /dialogue` now has `step` (`typing`, `choices`, `line`, `blank`), `blank` and `blankNote`, with `text` null and the stale line in `stillShown`; `node` counts every node the game puts on the panel (a postfix on `DialoguePanel.InitDialogue`), so `dialogue_continue` sees a blank step as a new step. Continue on a blank step with nothing to press answers 409 "the game moves on by itself; wait".
  - Seen: after Willow's gift (the scene moving to Daisy), and twice after her reward sequence, each reported as `step: blank`; `dialogue_continue` went on to the next line.
- [x] **`dialogue_leave`** (2026-11-18): presses `DialogueUI/Back`, which answers with the exit response (`DialoguePanel.OnBack`). `GET /dialogue` marks the exit choice (`exit: true`) and says `canLeave`; the tool finishes a typing line and waits for the choices first, and refuses a line with no exit response.
  - Seen twice at Willow's menu: "answers with the exit response 'Goodbye'" → "Goodbye MrPlayer Tunnelly." → "Are you going to stand there all day?" → state `Default`. The first try, before the tool waited for the choices, got the route's 409 "the choices are not on screen yet".
- The virtual gamepad also drives dialogue (2026-11-17, Old Noakes): `A` opens the conversation and continues lines, `dpad/down` moves the choice selection, and `A` answers with the selected choice.

## 4. Gathering ★

**How often:** every outing; it supplies cooking ingredients, and quest steps use it (`QuestBehaviourPickSpecificForageable`). There is no minigame: the `Interaction/Use` tap picks things up (`InteractableItem` → `ForageableItem.Interact`).

**Have (2026-11-18):** `world_forageables` (`GET /forageables`), `gather` (`POST /gather`, polled with `GET /gather`), `gather_stop`; the approach job (`player_interact_with`) reports picks and why nothing was picked. Code: `Gathering.cs` (`Forageables`, `ForageWatch`, `GatherJob`).

**The game's rules** (from the code):
- **Highlight.** `InteractableItem.TouchPreTouch` makes a forageable untouchable, never highlighted, unless `ForageableItem.CanShowAsInteractable`: the tool in hand meets its `InteractionConfig` and `ForageableAspect.Instance.IsHarvestable()`.
- **Room.** A highlighted forageable whose item does not fit its inventory is drawn as invalid. Use then calls `BackpackCapacityPrompt.BackpackFull` (the "backpack full" prompt) and picks nothing. An item that stacks onto an existing stack still fits a full backpack.
- **Spawners.** Forageables come from an `ItemSpawner` under an `ItemSpawnerLocation`. Its `ForagingLocationDatabase` entry sets the item, the seasons, the refresh interval in days (the spawners seen had 1-2 days left), the spawn-count weighting and an optional tale.
  - Out of season, a spawner hides its items.
  - Random-activation spawners (bushes: blackberry, raspberry, hops, currant, elderberry) keep every berry cluster in the world. Each refresh activates a random number of them, which can be none. A picked cluster stays un-harvestable until the next refresh.
  - Some spawners are switched off until a quest turns them on (honey, quest items such as `Forageable_Location_Quest_TBS_Spiky_Stick`, tale TBS).
- **Picks.** `ForagingManager.NewForageablePickedEvent` (raised only when an item was added) carries the added item and awards Foraging Club XP equal to its quality.

**Why the blackberry bush was never highlighted** (§1, 2026-11-18): it belongs to `Forageable_Location_Blackberry_Secondary`, a random-activation spawner, in season (Summer, Autumn), with 0 of its 6 clusters harvestable. Its spawn weighting grows none 43% of the time, so this refresh grew nothing; it refreshes in 1 day. Harvestable blackberries grew elsewhere: 3 clusters 30 m away on another spawner.

Evidence, from three game starts on 2026-11-18 (Continue on the "MrPlayer Tunnelly 04th Summer" save, Steam transport, Multiplayer mod hosting; bridge tools from a scratch build):
- **`world_forageables {radius: 80, spawners: true}`** from the Ivy Bush, 04th Summer: 88 usable forageables (Sperage, Hedge Mustard, Hops, Pepperwort, Hazelnut, Penny Bun, Puffball, Currant, Peach), 92 not usable, grouped by reason:
  - 29 Blackberry, 14 Hops, 17 Raspberry, 4 Currant, 6 Elderberry: "not grown on this refresh, or already picked; the spawner refreshes in 1 day";
  - 22 Cranberry, 32 Grape: "out of season: it grows in Autumn, Winter; it is Summer";
  - 6 Honey: "its spawner is switched off (a quest turns it on)".
  - 119 spawners in range, each with what it grows, seasons, harvestable count and refresh days.
- **`gather`:**

  | Call | Result | Time |
  |---|---|---|
  | `{item: "Hedge Mustard", count: 2}` | 2 picked (21 m, then the next one) | 16.4 s |
  | `{item: "Sperage"}` | 1 picked, 36 m away; new backpack stack (8/10) | 12.4 s |
  | `{item: "Hops"}` | 1 picked from a bush cluster (by the code, the cluster stays, un-harvestable) | 6.3 s |
  | `{item: "Pepperwort", count: 2, radius: 90}` | 2 picked, 47 m and 58 m away; backpack 10/10 | 48.1 s |
  | `{item: "Puffball"}`, backpack full | fails at once: "the backpack is full (no room: the Backpack is full (10/10 stacks); Use shows the game's 'backpack full' prompt)" | 0.1 s |
  | `{item: "Hedge Mustard"}`, backpack full | 1 picked: it stacks onto the Hedge Mustard already carried | 9.3 s |
  | `{item: "Hedge Mustard", radius: 5}` | fails: "no 'Hedge Mustard' within 5 m; the nearest usable Hedge Mustard is 22 m away at (71.37, 7.17, 10.26) (raise radius)" | 0.1 s |

  Each pick reports item, quality, inventory, source and position. Every pick was quality 1 (Foraging Club level 1).
- **The game's refusal, seen:** `player_interact_with {object: "ForageablePuffballPrefab"}` with the backpack full walked up, pressed Use (the Puffball is highlighted, as invalid) and reported the game's prompt: `forage: [{kind: backpackFull, source: ForageablePuffballPrefab(Clone)}]`, "the game showed its 'backpack full' prompt: nothing was added".
- No errors from TOTS_Control in the log. No save was written; 17/17 files matched the backup afterwards.

- [x] **`world_forageables`:** forageables (`ForageableItem`) and pick-ups (`CollectibleInteractionHandler`) near the player, nearest first.
  - Each has the item it gives and the forageable's own item, quality, position, a NavMesh `walkTo`, whether Use picks it now (`usable`), and its spawner.
  - Unusable ones say why: switched off (and the tale), out of season (its seasons and the current one), not grown or already picked (harvestable count, the chance a refresh grows none, days to the refresh), a tool needed or a tool in hand that blocks it, no room.
  - Without `all` the unusable ones are grouped by reason. `spawners: true` lists the spawners in range.
- [x] **Report the outcome:** `ForageWatch` records each pick (a postfix on `ForagingManager.NewForageablePickedEvent`), pick-ups, a Use that reached a forageable but added nothing, and the game's backpack-full prompt (a postfix on `BackpackCapacityPrompt.BackpackFull`).
  - The approach job (`player_interact_with`) reports them in `result.forage`. When nothing was picked, or the object was never highlighted, it says why.
  - Missing tool: reported from `InteractionConfig.m_ToolRequirements`. **Not seen:** every forageable on this save is picked by hand. Forageables whose config is not a hands one cannot be picked with Use at all (`InteractableItem.QuickInteractEnd` returns); none exist here.
- [x] **`gather {item, count}`:** nearest usable match → the approach job (stand point, highlight check, Use) → check `ForageWatch` → repeat.
  - It stops when `count` items are picked, or nothing usable is left in range: it then says why, or how far the nearest usable one is.
  - It fails at once on a full backpack. Objects that gave nothing are skipped (3 in a row and it gives up).
  - It puts away a tool in hand that blocks picking by hand. **Not seen:** no forageable here is blocked by a tool.
- [ ] **Not reached:** a tool-gated forageable, spawners refreshing on a new day, quest forageables (`QuestBehaviourPickSpecificForageable`), Foraging Club levels and quality above 1.

## 5. Inventory management ★

**How often:** every session. Every other area needs to know what the player has. **Have (2026-11-17):** `GET /inventory` / `inventory` (`Inventories.cs`), read only.

- [x] **`GET /inventory`:**
  - Every non-empty inventory in `InventoryManager.m_Inventories`, well-known ones first.
    - Items are grouped by item type and quality from the inventory's stacks, each with its localised name (`ItemType.DisplayName()`, null when untranslated), type name, count and stacks.
    - Capacity is in stacks (cells), with stacks used and free.
    - Recipes and Wardrobe are only counted unless asked for (`inventory=` or `full=true`): the Wardrobe holds 139 unlockables, 129 of them untranslated body-customisation "recipes".
  - Also: the money (`PlayerCurrency`), and the equipped tool (`PlayerHandManager.CurrentToolItem`, `Stashed`) with the tool wheel's slots.
  - `changes` logs the latest `AddedItem` / `RemovedItem` / `TransferredItem` events and money changes.
  - Evidence (2026-11-17):
    - **Matches the game's screens.** The backpack screen showed the same 7 items (Oil, Brown Tater, Beef, Chanterelle, Wild Beef, Penny Bun, Hedge Mustard) and 220 money.
    - **Capacity is right.** The game builds `Backpack.Capacity` cells: 10 grid slots, 7 filled. One empty cell sits outside the visible scroll area, so a screenshot shows 9. The Seed Bag and Tale Items tabs were empty, as `/inventory` reports.
    - **Changes follow.** Old Noakes' conversation logged four additions: Beginner Rod → Tools, two furniture items → Storage, and a recipe. Equipping the rod set `tool.equipped` to "Beginner Rod". Keeping a fish logged "Dawn Dace" → Backpack, which then showed 8/10 stacks.
- [x] **Equip tools** (2026-11-18): `tool_equip {tool}` / `POST /tools/equip` calls `PlayerHandManager.EquipTool`, which the tool wheel also calls. `{tool}` is a name or a `ToolType` (`FishingRod` or `rod`, `WateringCan`...), and `{stash: true}` puts the tool away. `EquipTool` on the tool already in hand puts it away, so the helper only calls it when that tool is not out.
  - The fishing job equips the rod with the same helper (seen in game, §12). When the rod tutorial has left the wheel open, it calls the wheel's own `ToolWheelUIScreen.EquipTool(slot)` instead, which also closes it. The route itself was not called in game, and no other tool exists on this save yet.
  - By pad also works (2026-11-17): tap `dpad/up` (`Interaction/OpenToolWheel`, state `ToolWheel`), push the left stick toward the tool's slot, tap `A`. The rod, the only tool then, sits at the top.
  - `GET /inventory` reports the equipped tool and the wheel's slots in order (`tool.slots`; the rod is slot 0).
- [x] **Pick a grid item by name:** `GET /grid` / `grid_list` and `POST /grid/pick` / `grid_pick` (`Grids.cs`, 2026-11-18).
  - Kinds of cell:
    - `item`: every `GenericUIGridItem`. These are the inventory-style grids: backpack, storage, cooking ingredients, reward and gift choices, and shops (`ShopBuyUIGridItem` and `ShopSellUIGridItem` derive from it).
    - `recipe`: `RecipeUIItem`. `station`: `PrepAndCookStationSelectUI`. `seasoning`: `CookingStationSeasoningUIItem`. `slot`: `IngredientSelectUIItem`.
  - Each cell has its name, count, quality, `pickable`, `selected`, grid and screen. Cells are listed in screen order. Pooled grids wrap each cell in its own container, so the order comes from screen positions.
  - A pick selects the cell's button through `EventSystem.SetSelectedGameObject`, which runs its select handlers (highlight, details panel). It then waits a frame and calls the cell's pick method.
  - Matching: exact name or item id first, then substring. `kind`, `grid`, `screen` and `quality` narrow it; `index` chooses among matches. A recipe in another category is found by cycling the categories, as the bumpers do (`RecipeSelectNavBar.MoveNavRight`).
  - **The wiring, read from the prefabs at runtime:**
    - Item cells: `Button.onClick → GenericUIGridItem.PickSlot`; EventTrigger `Select → SelectSlot`, `Deselect → DeselectSlot`.
    - Recipe cards: `onClick → RecipeUIItem.ConfirmRecipe`; `Select → SelectRecipe`.
    - Ingredient slots: `onClick → IngredientSelectUIItem.OnClick`.
    - So a click, a pad submit and the harness's pick all run the same method.
  - Evidence (2026-11-18):
    - Cooking: the ingredient grid (it shows what fits the current slot), recipe cards (cycling from Stew to Platter to find the fish cakes), station and seasoning choices, and ingredient slots (`OnClick` moved back to slot 0). A recipe that cannot be cooked says why: "missing: Rhubarb, Rhubarb, Milk".
    - The backpack screen (pad `Y`, `Interaction/Inventory`): six items listed. A select-only pick of "Beef" moved the EventSystem selection to it; the exact name won over "Wild Beef".
  - Storage cells, the reward trashing grid and the fishing swap grid were picked the same way on 2026-11-18 (below), and the cost choice and trade cost grids (§3). Shop cells (buy and sell) and the backpack's Seed Bag cells were picked on 2026-11-19 (§8, §11).
  - Each `GET /grid` takes about 0.3 s.
- [x] **Storage and pantry** (2026-11-18): `storage_status`, `storage_open`, `storage_move`, `storage_close` (`Storage.cs`).
  - **How the game does it:** Use on a `PhysicalStorage` enters state `"Pantry"` (for the pantry and the chicken trough alike) and opens its `StorageUIScreen`: the backpack grid on the left, the storage grid (pooled, one category at a time) on the right. Picking a cell moves its stack across; a stack of more than one opens the quantity picker. The screen checks the item's `StorageAspect.ValidInventories` and room.
  - **The harness does the same:** it selects the cell through the EventSystem and calls `PickSlot`. On the quantity picker it uses the picker's own `OnIncrementValue` / `OnIncrementValueMax` and `ConfirmAndCloseQuantityPicker`. For an item in another storage category it cycles the categories, as the bumpers do (`OnNextCategory`). It closes with the screen's own `OnClose`. `{direct: true}` falls back to `InventoryManager.Transfer`.
  - **Was the pantry locked?** No. The home is entered on foot (the Ivy Bush to the kitchen: 36 s, 3 road-graph waypoints). But a story "look at" prompt, `World_2_2_Lookems/LE_Intro_Pantry1`, sits in front of the pantry. Of the 8 stand points tried, it won the highlight at the one in front of the pantry, and the others highlighted nothing. After the prompt was used, that front spot highlighted the pantry. So the cooking session's "not usable" was this prompt.
    - Use on the prompt plays a two-line monologue ("This pantry is huge!", "I'll have to get about filling it in with ingredients."). After it, `storage_open` opened the pantry (state `Pantry`, 12 s). Seen twice, in two game starts.
    - The approach job now names such a prompt when it fails: "a story 'look at' prompt wins the highlight around it: Use it once (player_interact_with {object: "…/LE_Intro_Pantry1/QB_Interact/Interactable"}), then try again".
    - **The pantry answers only from inside its nook** (2026-11-21, TOTS_Multiplayer backlog 4.10). From the east side of the house (back from a walk, or a save made there) the 8 stand points nearest by path were all outside it, and the job failed with "the game highlights nothing" from every side, in both games and in a fresh load (TOTS_Multiplayer took it for its BUG-66). Stand points the game's own touch test reaches from now go first (`Targets.InReachFrom`, 6 of 20 for the pantry). Seen: from 6.8 m east it walks straight into the nook and opens it (5.7 s), in a fresh load and with two games in a room after an orchard walk and three nights.
  - **The chicken trough is not usable on this save** until the chickens are unlocked: its `Interactable Collider` is switched off (the player has no chickens yet). `debug_unlock {key: Unlock_Chickens}` switches it on (§17: the game's "Chicken Coop Unlocked" tutorial follows, and `storage_open {name: ChickenTrough}` opened "Chicken Trough (0/4)"). `storage_open` refuses at once: "its interaction collider is switched off (Interactable Collider): the game has not made it usable yet". `GET /storage {debug: true}` shows each storage's Interactable, colliders and any `BlockInteraction`.
  - Evidence (pantry; screenshot matched the report: backpack 7 cells, "Pantry (6/500)"):

    | Move | Result |
    |---|---|
    | Penny Bun ×1 → storage | moved; no quantity picker |
    | Brown Tater ×2 (a stack of 2) → backpack | quantity picker "2 of at most 2", moved 2 |
    | Brown Tater 1 of 3 → storage | picker "1 of at most 3", moved 1 |
    | Brown Onion `all` → backpack | moved 2 |
    | Penny Bun → backpack, storage on the Vegetable tab (pad RB ×3) | moved |
    | Flour → backpack from the Vegetable tab | categories cycled to Miscellaneous, moved |
    | Flour → storage `{direct: true}` | moved by `InventoryManager.Transfer` |
    | Dawn Dace → storage (not carried) | 409 with the backpack's cells listed |
    | Oats, Maize, Beans → backpack | moved; backpack 10/10 for the reward test |

    `storage_close` returned to `Default`.
  - Not tried: a full storage, an item the storage refuses (`ValidInventories`), trashing from the storage screen (`OnTrash`), the trough.
- [x] **Full backpack** (2026-11-18): `backpack_choose` (`GET|POST /backpack/choose`) answers every screen that asks for items. `/modal` reports them; `rewards_status` lists unclaimed rewards and whether they fit.
  - **Reward trashing** (`RewardGameState` sub-state `RewardItemTrashing`, `ItemTrashingPanel`): a reward handed over in an NPC's reward dialogue that does not fit. Pick the stacks to throw away, then Confirm; or cancel, and the reward stays unclaimed.
  - **Reward choice** (`ItemChoice`, `ItemChoicePanel`): pick one item, then Confirm. **Not reached:** no reward on this save offers a choice.
  - **Fishing swap** (`FishingInventoryScreen`): Keep on a catch card with a full backpack opens the backpack. The picked stack is destroyed and the fish kept. `backpack_choose {item}` on the open card presses Keep first.
  - **How a reward reaches the trashing screen** (seen): Old Noakes' quest completion (`Reward_LST_Completion`: Cream and Milk, to the Backpack) is queued at "Return to Old Noakes".
    - With the backpack full, his completion dialogue **mailed it** instead: `RewardDelivery`, `mailed: true`, no trashing screen.
    - An unclaimed, un-mailed reward is offered in the giver's menu ("I heard you have something for me?", `NPCConfig.RewardDialogue`). With the backpack full, he says "You've got too much in your Backpack" and offers "I'll make room now!" (the trashing screen) or "Please have the goods delivered" (mail).
    - `rewards_queue` (test aid, `RewardsManager.QueueReward`; now `debug_reward_queue`) queued a copy for the test.
  - Evidence:
    - Trashing screen: "Backpack full! Select an item to trash and make room for Cream", wants 2 stacks, 10 cells (screenshot). `backpack_choose {item: "Oats"}` picked one and refused to confirm: "not enough stacks picked yet: it wants 2". `{item: "Maize"}` picked the second and pressed Confirm. Then `RewardAnimationSequence`; Cream and Milk added, the reward claimed.
    - Cancel: on a second copy, `{cancel: true}` → state `Dialogue`, Noakes: "Maybe next time.", the reward still unclaimed and offered again.
    - Fishing swap, three times: Beef, Cream and Milk each thrown away for a fish (Dawn Dace, Stone Loach, Ruffe), each catch reported `kept`.
  - Fixed while testing: the swap screen fills its grid a few frames after it opens; the first pick found no cells. The route now waits for them.

## 6. Modals, tutorials, rewards ★

**How often:** often, and constantly early in the game. Seen in game: the "Fishing Rod Unlocked!" tutorial opened right after Old Noakes' first dialogue.

**Have (2026-11-17):** `GET /modal` + `modal_status`, `POST /modal/advance` + `modal_advance`, `/modal/confirm|cancel` + `modal_answer`, `/tutorials/skip` + `debug_tutorials_skip` (was `tutorials_skip`), and a waiting `ui_click`. README "Modals and tutorials" has the details.

Evidence, from five runs of Old Noakes' intro on the "MrPlayer Tunnelly 04th Summer" save (Continue, Multiplayer mod hosting on Steam):
- **What the intro shows**, as `/modal` reported it:
  - "Fishing Rod Unlocked!": a `tutorialSlideshow`, 2 pages, Next then Close, `timeScale` 0, states `… Default > Tutorial > ModalUI`.
  - "Open the Tool Wheel": a `tutorialActionPrompt`. It has no button: it waits for `Interaction/OpenToolWheel`, and closing it opens the tool wheel (state `ToolWheel`).
  - At the first hooked fish, "Fishing has two parts": a `tutorialPrompt` with a Continue button.
  - Toasts behind them: "Very Good Fish Cakes Recipe Unlocked!", "New Townsfolk Met! Old Noakes", "Old Ruby's Pond", and a 3-4 deep queue.
- **`modal_advance`** pressed Next, Close and the tool-wheel action, waited out the toasts and finished in 23.5 s with `gameState: ToolWheel`. A pad `A` then picked the rod. On the fishing tutorial it pressed Continue, and reeling resumed.
- **`ui_click` waits:** `{text: "Next"}` clicked at once. Close, which `/modal` had just reported as not clickable, was clicked 0.16 s later.
  - The slideshow's 2 s lock (`RealtimeCountdownTimer`) was always much shorter than 2 s in these runs. Not investigated.
- **Refusals:** `/modal/confirm` with nothing open answers 409 "no confirm prompt is open".

Fixed while testing:
- **Toasts parked in `WaitingForStateChange`** (they wait for a game state that allows prompts) made the first version wait for its whole timeout. It now waits only for toasts that are entering, showing or leaving.
- **The next tutorial opens a moment after one closes:** 0.3 s in one run, more than 1.5 s in another. So "done" now needs `settle` seconds (default 3) with nothing in the way, the screen faded in (tutorials wait for `ScreenFader.IsFadedIn`) and no toast counting down.
- **Interaction stuck in `Reset`:** once, `InteractionInput` stayed in `Reset`, which only ends when every Interaction control is idle, and interact presses did nothing. `GET /player/interact` now lists the `heldControls` that keep it there.
  - **Cause found (2026-11-18):** it happened again, with `Use: /Mouse/leftButton = 1` held for minutes while nobody touched the mouse: a stale press the game never saw released. Nothing was highlighted, so the approach to Willow failed twice at 0.5 m. `POST /input/release-stuck` now queues a state event with nothing pressed for the game's mouse and keyboard (Input System only, nothing sent to the desktop); `/player/interact` and the approach's failure say so. The next game start was clear, so the route itself was not exercised.

- [x] **`GET /modal`:** what is open, with title, text, page, and buttons (label, clickable, selected, primary). It covers:
  - tutorial slideshows, prompts and action prompts;
  - `GenericConfirmPromptUI`;
  - any other `ModalUI`;
  - the sleep confirmation and the day summary;
  - `RewardGameState`'s `ItemChoice`, `RewardItemTrashing` and `RewardAnimationSequence`, and gifts' `StagedItemChoice`, with the items offered.

  Also toasts, the state chain, `timeScale`, the screen fader and the tutorial switch.
  - Seen in game: the tutorials; the sleep confirmation (`sleepConfirm`, Confirm / Cancel, answered with `/modal/cancel`) and the day summary (2026-11-18, §9); the reward trashing screen (§5) and the reward item choice (below). Confirm prompts and gift choices are read from the game code, untested.
- [x] **`ui_click` waits** for the button to exist and be clickable (default 10 s, max 25 per call).
- [x] **Confirm or cancel prompts:** `modal_answer` (`ConfirmPrompt` / `CancelPrompt` / `ConfirmAlternatePrompt`; on the sleep confirmation, `ConfirmDayTransition` / `CancelDayTransition`). Not tried on a real prompt.
- [x] **"Get past whatever is in the way" helper:** `modal_advance`.
  - It stops at a decision unless `choose` names it: a confirm prompt, the sleep confirmation, a modal with several buttons, a reward or gift item choice, or a full backpack.
  - It does not advance dialogue.
- [x] **Turn tutorials off:** `debug_tutorials_skip {skip: true}` (was `tutorials_skip`) is the game's own Lorebook setting, `Tutorials.Skip`.
  - **It is written into the save** (`Tutorials.WriteSaveGame` writes `m_IsSkippingTutorials` and which steps are inactive), and loading a save sets it from that save. Seen in game: a checkpoint saved with skip on loaded with `skipping: true`, and the original save loaded with `false`. So it is opt-in: back up first, or turn it off before a save you keep.
  - `sticky: true` re-applies it after every load until the game quits (seen: "re-applied skip=True after a save was read").
  - Skipping took active tutorials from 53 to 35: steps marked `IgnoreSkipTutorials` still show.
- [x] **Reward and gift item choices** (2026-11-18).
  - **What the game does:** a reward whose `ChoiceOfItem` is set adds an `ItemChoice` state to its reward sequence (after the trashing screen, if the items do not fit). The state shows the items on the giver's *item stage* (`CharacterItemStage`, looked up by the reward dialogue's `ItemStage`) and fills `ItemChoicePanel` only if that stage is registered. Confirm runs the state's `SelectionCompleted` with the chosen stack, and only that item is given (`AwardEverything(chosen)`: no unlocks or points).
  - **No reward in the game's data offers a choice:** `debug_rewards {choice: true}` lists 0 of 473. So this screen never opens in normal play.
  - **Test aid:** `debug_reward_queue {choice: true}` makes the queued copy a choice (the copy's flag only; not saved).
  - **The game's own panel cannot work here:** Willow's reward sequence wants item stage `Ntt_0C60F7C3`; the only stage registered was `KitchenCounterItemStage`. So the panel stays empty (no cells, no meta panel; screenshot), Confirm does nothing, and it has no cancel: the player is stuck. `modal_status` and `backpack_choose` now say so (`initialised: false`, the stage wanted and the stages registered).
  - **Answering it:** `modal_advance` refuses a choice without `choose`; `modal_advance {choose: item}` or `backpack_choose {item}` picks the cell and presses Confirm when the panel is filled, and otherwise completes the choice through the state's own `SelectionCompleted`, with the item created from the reward's variation as the panel would. `backpack_choose {cancel: true}` cancels an empty one (`SelectionCancelled`: the reward stays unclaimed).
  - **Evidence:** `debug_reward_queue {reward: Reward_LST_Completion, giver: Willow_Took, choice: true}` (Cream, Milk); "I heard you have something for me?":
    - With 1 free stack: the trashing screen first ("wants 1 stack"), Hedge Mustard thrown away, then `ItemChoice` (state chain `… Dialogue > RewardRoot > ItemChoice`), the panel empty. That game start had the old plugin: the player was stuck and the game had to be quit.
    - With room: `ItemChoice` at once. `modal_status`: `rewardItemChoice`, choices Cream ×1 and Milk ×1, the stage note. `modal_advance {timeout: 8}`: "a decision is needed: give {choose}". `modal_advance {choose: Milk}`: "chose Milk x1 through ItemChoiceRewardGameState.SelectionCompleted"; **Milk added, no Cream**, the reward left `rewards_status`, and Willow's dialogue went on.
    - A second copy: `backpack_choose {cancel: true}` → state `Dialogue`, the reward still unclaimed.
  - **Not reached:** a filled `ItemChoicePanel` (its cell pick and Confirm: the same code as the trashing screen, §5), and the gift item choice: `StagedGiftReceiveGameState` is created but nothing in this build enables it. `modal_advance {choose}` handles it (select the cell, the page's Pick); untested.
- [x] **Full backpack** (`RewardItemTrashing`, and the fishing swap): `backpack_choose` picks the stacks and confirms, or cancels (§5, seen 2026-11-18). A reward that does not fit can also be mailed: the giver's dialogue offers "Please have the goods delivered", and a completion dialogue mails it on its own. Seen end to end on 2026-11-18 (§10): Noakes' overflow letter arrived at once, could not be claimed while the backpack was full, and `mail_read` claimed it once there was room.
- [x] **Cutscenes** (2026-11-18, §13): `modal_advance` treats a cutscene that holds the player as in the way: it waits for it, or skips a skippable one by the hold with `{skipCutscenes: true}`. `/modal` reports it in `cutscene`.
- [ ] **Fishing catch card** (`FishingCaughtUI`, Keep / Release) is not a modal, so `/modal` does not report it. Pad `A` keeps the fish (§12).
- After an in-world `save_load`, Noakes' dialogue did not bring the rod tutorial back in the same game process, although that save had not seen it. On a fresh launch it always came. Not investigated.

## 7. Cooking ★

**How often:** most days. It is required: the tutorial makes the first meal (the result screen behaves differently until `QuestManager.IsFTUEComplete`), and quests ask for meals (`QuestBehaviourCookSpecificMeals`). Cooking can't fail; only the meal's quality varies.

**Have (2026-11-18):** `cooking_status` (`GET /cooking`), the `cook` tool (`POST /cooking/cook`, polled with `GET /cooking/job`), `cooking_play`, `cooking_confirm`, `cooking_store`, `cooking_close`, the grid picks (§5), and the test aid `debug_unlock {category: station}` (was `cooking_unlock_station`; §17) (`Cooking.cs`). README "Cooking" has the routes.

**Flow:** `Use` on a `CookingController` enters state `"Cooking"`. Its sub-states are `RecipeSelect` → `IngredientSelect` → `PrepAndCook` → `CookingResult`, then back to `RecipeSelect` until Close. `CookingProficiency` exists, but nothing in the game's code opens it.

**Preparation:** each ingredient goes through its mandatory steps (e.g. Chop), then an optional step (a choice of stations, or Assembly to skip it), then Assembly. Seasoning stations (frying pan, saucepan, pickling jar, mixing bowl, mortar) show a seasoning grid first, with "No seasoning" first when it is allowed.

- [x] **Pick the recipe and ingredients** with grid picks (§5). The ingredient grid shows what fits the current slot; a pick fills the slot and moves to the next. After the last slot the screen shows its confirmation button: `onClick → ConfirmEndIngredientSelect` (`cooking_confirm`).
- [x] **Play each station's minigame** (`cooking_play`, and inside `cook`). Which station uses which minigame was read from the home kitchen's prefabs at runtime (`cooking_status {kitchen: true}`):

  | Station | Minigame | Pad input | Texture added (none → full) | Played in game |
  |---|---|---|---|---|
  | Chopping board (Chop) | tap ×10 | `CookingUI/Select` taps | chunkySmooth −0.35 → +0.35 | yes |
  | Frying pan (Fry) | tap, 20 s timer that fills by itself | taps, each takes 10% off the timer | crispTender 0 → +0.4 | yes |
  | Pickling jar (Pickle) | shake ×10, left-right | left stick flicked side to side | crispTender 0 → −0.4 | yes (unlocked for the test) |
  | Mixing bowl (Mix) | shake ×5 | left stick | crispTender 0 → −0.4 | no recipe offered it |
  | Saucepan (Stir) | stir, 20 s timer that fills by itself | left-stick circles | crispTender 0 → +0.4 | yes (2026-11-18, §17: Ripened Raspberry Jam) |
  | Mortar (Grind) | stir ×5 | left-stick circles | both 0 → +0.4 | no recipe offered it |
  | Assembly bowl, dish, pot | instant (1 s) | none | none | yes |
  | Powder, Liquid, Egg, Cheese, Berry, Jam | no action (visuals for assembly) | none | none | |

  - **No station in the home kitchen uses `CookingHoldInteraction`.** The hold code is in the player, untested.
  - On this save only the chopping board and frying pan are unlocked. The other four were unlocked for the test with the game's own debug unlock (`cooking_unlock_station`, `UnlockManager.NotifyUnlockRequest`, as `MiscDebugPanel.UnlockAllCookingStations` does). The fish cakes' ingredients then offered Fry, Pickle and Assembly; no cookable recipe offered the saucepan, mortar or mixing bowl, so stir was untested in game until the debug tools (§17) gave a saucepan recipe.
  - **The Auto setting** (`CookingInteractionsType = 1`) **was not needed and not used.** The pad plays everything, and taps take the frying pan's timer down.
- [x] **Finish the meal:** the seasoning is chosen during preparation (above), not on the result screen. `cooking_store` presses Backpack or Pantry (`onClick → StoreBackpack` / `StorePantry`). `cooking_close` taps `CookingUI/Close` on the pad.
- [x] **Report the result:** `MealMade` (kept as `lastMeals`), `FinishedVariation` (meal, quality, flavour), `FinishedMealMetTextureTarget` and the flavour combo. The job also reports the meal's texture against the recipe's ideal.
- [x] **Steer the texture:** a meal gets a bonus star when its total texture falls inside the recipe's ideal box. Every step adds a texture between its "none" and "full" values, by progress; `ExitStageNow` ends a step early once allowed (from 0.1-0.2 progress). `stopAt` (one number, or one per station type) presses it at that progress. Choosing the values is left to the caller: there is no planner.
- [ ] **Shortcut for tests** (the Auto setting): not needed (see above).
- [ ] **Not reached:** the first-time cooking tutorial (FTUE was already complete on this save, so storing to the backpack did not end cooking, as it does before then); `CookingProficiency`; a cooking club level-up; the hold minigame and the mortar's stir ×5; a full backpack and pantry. Stir on the saucepan was played on 2026-11-18 (§17).
- [x] **Stir** (2026-11-18, §17): with the saucepan unlocked and a recipe and berries given by the debug tools, `cook {recipe: "Ripened Raspberry Jam", stations: ["Stir"]}` played the saucepan: `StirSaucepan`, 8 left-stick circles counted, progress 1.0 in 4.6 s (the timer fills by itself; circles take time off), then Assembly. Quality 2, Sweet; texture (−0.05, 0.45) against the jam's ideal (0.99-1, 0.99-1). 33.8 s from the walk to the chopping board to the closed screen.

**Reaching a kitchen on this save.** The first cooking is in the main story's "Welcome Neighbour" (`MainStory/T_P_A1WCN_WelcomeNeighbour/QB_Cooking_Activity`, `WCN_CookHelp_Dialogue`), in the player's home kitchen. This save is at "Finding Your Feet" with the home still locked. But its kitchen works:
- Warp inside: `player_warp` to (-0.14, 9.46, -68.19); the stove is 3 m away. Use on the chopping board's model opened cooking. No quest skip was needed.
- The `CookingController` itself sits at the world origin, so `cook` walks up to the chopping board's model, which carries its own `Interactable`, and presses Use there.
- The save's recipes (porridge, rhubarb pie, lembas) lacked ingredients. Old Noakes gives the Very Good Fish Cakes recipe, and one caught fish plus the save's Flour, Brown Onion and Brown Tater make it. FTUE was already complete: the porridge had been cooked once (2 stars).

**Evidence** (2026-11-18, "MrPlayer Tunnelly 04th Summer" save, Steam transport, Multiplayer mod hosting):
- **First meal, before the fixes below:** the `cook` job picked the recipe, four ingredients, confirm, then Assembly (instant), Chop (10 taps), Fry, Assembly for each ingredient, and stored to the backpack. Very Good Fish Cakes, quality 2, Sweet, flavour-combo star, texture (1.0, 0.9) against the ideal chunkySmooth −0.65…−0.25, crispTender 0.15…0.55. The frying pan was left to its timer: about 56 s per fry.
- **Texture target met with the `cook` tool** (bridge, from 3 m away): `{recipe: "Very Good Fish Cakes", stations: ["Fry"], play: {stopAt: {Chop: 0.3, Fry: 0.6}}}`.
  - Each chop stopped at 0.3 (3 taps, −0.14 each); each fry at 0.67 (6 taps in 1.25 s, +0.27 each).
  - The meal: quality 3, texture (−0.47, 0.50), `metTextureTarget: true`, flavour combo. 37 s in all, stored to the backpack, screen closed.
- **Shake:** `{stations: ["Pickle"], store: "pantry"}`: the pickling jar counted 10 of 10 shakes in 1.5 s, three times; quality 2, stored to the pantry. 40 s.
- **Low-level routes:** the same meal by hand.
  - `grid_pick` for the recipe (cycling categories), each ingredient, a slot switch, each station and seasoning; then `cooking_confirm`, `cooking_play` per step, `cooking_store {to: pantry}` and `cooking_close`.
  - `cooking_play` before a station was picked failed in 1.6 s: "the game waits for a station pick".
  - A `cook` started in the middle of preparation finished the meal (48 s, all steps played out).
- Saves: backup `20261118-105508-before-cooking`. A checkpoint was saved after Noakes and the first fish; it was discarded with `save_discard_new`, the game quit, `save_restore`. The folder then matched the backup, 17/17.

Fixed while testing:
- **`Modals.Scan` takes about 0.3 s** (many `FindObjectsOfType`). The first player called it every frame to look for tutorials, which held the game at about 3 fps. That stretched the frying pan's 20 s timer to about 56 s. It also left the shake uncounted: at that frame rate every frame was a reversal, and the game only updates a shake's progress on frames without one. Now a cheap per-frame check (`Time.timeScale == 0`, or a Tutorial / ModalUI / Reward game state) gates the scan, which runs at most every 0.3 s.
- **Grid scans** used `FindObjectsOfType<MonoBehaviour>()` (about 0.3 s); they now look for `GenericUIGridItem` only, and the cook job scans at most four times a second.
- **The approach target:** the controller's transform is at the world origin, and the chopping board's particle effect has no `Interactable`. The board's model is used instead.

## 8. Gardening

**How often:** watering daily; planting and harvesting every few days. Quest steps exist (`QuestBehaviourPlantSeeds`, `QuestBehaviourWaterPlants`, `QuestBehaviourHarvestPlant`), but whether the main story requires them isn't confirmed.

**Have (2026-11-19):** `garden_status` (`GET /garden`), `garden_plant` (`POST /garden/plant`), `garden_water` (`POST /garden/water`), `garden_refill` (`POST /garden/refill`), `garden_harvest` (`POST /garden/harvest`), `garden_stop`; the job is polled with `GET /garden/job`. Planting uses decorate mode's aim override (`/decorate`, §14). `debug_garden` (`WaterAllPlantsToSaturation`, grow by days) stays a test aid. Code: `TOTS_Control/Garden.cs` (`Garden`, `GardenWatch`, `GardenJob`) and `Decorate.cs`.

**The game's rules** (from the code, `TotS/Garden`, `TotS/Items`):
- **Beds** are placed items with a `GrowthMedium` (`GrowthMediumAspect.Instance`). A bed counts as watered at `m_WaterNeededToBeConsideredWatered` (3 for the small beds here, 5 for the large one) and holds up to `m_MaxDaysOfWaterCanHold` days. Each new date takes one day's water away, or on a rainy or snowy date adds one.
- **Growth.** Each new date a plant grows by its season multiplier × (1 if its bed is watered, else its not-watered multiplier: 0.5 for lettuce) through PlantGrowth → CropGrowth → Harvestable.
- **Watering** is the can's long use (`ToolWateringCan`, hold Use): every frame the water falls straight down from the spout (`m_WaterLayerMask`), and every bed within the splash radius (0.5 m) of where it lands gets the frame's water. The can holds 13 and pours 1.5 a second (`WateringCanAspect`); the beds got 3 in 2.6-8.8 s in practice.
- **Refill** is the can's quick use (a tap of Use) while its own forward-down ray sees a `WaterCollider` (`PlayerIsAtWaterSource`, checked every frame the can is held). The pond beside the garden is 4-6 m away.
- **Harvest:** Use on a ripe plant (`Gardenable.Interact`), if the produce fits the backpack. Lettuce gives 1 and is then gone (one harvest).
- **Planting:** in the backpack's Seed Bag tab, a seed pick (`BackpackInventoryScreen.OnPick`) refuses with its own alerts when planting is not available here (`DecorationManager.CanPlantDecorate`) or the seed is out of season; otherwise it closes the backpack and starts decorate mode with the seed as the moving placeable (`EnableIntoPlanting` → `PlantingDecorationMode`). `Decorate/Pick` plants where the decorate ray lands if `Placeable.CheckPlantValidity` allows it: on a bed's `SoilCollider`, not within the two plants' no-planting radii of another plant, in season, and inside the decorate state's boundary (the ray's hits outside it are dropped: "Out of bounds"). After a planting the game takes the next seed of the kind out of the bag as the new moving placeable.
- **The garden's boundary** here is a `HomeDecorationHomesteadBoundary` registered as a decoration provider (`DecorationManager.HomesteadBoundary` itself was null). Beds 0-4 are inside it; the large circular bed (#5, below a ledge) is outside, so nothing can be planted in it.

Evidence, from five game starts on 2026-11-18/19 (Continue on the "MrPlayer Tunnelly 04th Summer" save, Steam transport; bridge tools from a scratch build). Test aids used: `debug_unlock {key: Unlock_Watering_Can_Level_1}` (its "Watering Can Unlocked" tutorial follows), `debug_give` Lettuce, Radish, Snowdrop and Box Pepper seeds, `player_warp {place: Home}`, `debug_next_day`, `debug_time {hour: 11}` for the shops.
- **`garden_status`:** 6 beds (5 small square, water 0 of 3; 1 large circular, 0 of 5, outside the garden), the can (13 of 13, pours 1.5/s), the pond 4 m away, the seeds with their seasons (lettuce Spring/Summer, radish Winter only). After planting: "Lettuce plant", PlantGrowth, 2 days to harvest if watered.
- **Plant, water, days, harvest:**

  | Day | Tool | Result |
  |---|---|---|
  | 04th Summer | `garden_plant {seed: Lettuce, count: 2}` | free spots chosen on bed #1, 0.6 m apart; backpack (pad Y), Seed Bag tab, pick, planting mode, aim, Pick ×2, leave (hold B 0.75 s): planted 2 of 2 in 4.4-6.6 s, Seed Bag 3 → 1 |
  | 04th | `garden_water` | bed #1 0 → 3 (watered); stood 0.5-0.7 m off the bed, poured 0.25-1 s after the press; can 13 → 9.98 |
  | 05th | `debug_next_day` | both CropGrowth; the bed dried 3 → 0 overnight |
  | 05th | `garden_water` | bed #1 0 → 3 again |
  | 06th | `debug_next_day` | both Harvestable |
  | 06th | `garden_harvest` | 2 × Lettuce (quality 1) into the backpack in 6.3 s, the plants gone; the can in hand did not block it |

  The two Lettuce were then sold to Willow (§11).
- **`garden_water {all: true}`:** 5 of 6 beds watered in 61 s with one refill on the way (0.91 → 13 at the pond); the spout lands 0.48-0.5 m ahead of the hobbit. Bed #5 was skipped: "no spot beside bed #5 that the hobbit can reach on foot from here (a complete NavMesh path)" (the path ends 3.7 m short, below a ledge).
- **From the village** (91 m away): `garden_water` walked to the garden (36 s), then watered bed #1.
- **`garden_refill`:** 3.73 → 13 at the pond (6 m); the first tap after walking up did nothing once, the second refilled: the job now taps again when the refill animation has not started within 1.2 s.
- **Refusals** (each in the game's words where the game gives one):
  - out of season: `garden_plant {seed: Radish}` → "Radish Seeds is out of season: planted in Winter; it is Summer"
  - outside the garden: `{bed: 5}` → "bed #5 … is outside the garden (the homestead boundary)"
  - too close: a Snowdrop 0.28 m from a lettuce → the game: "Too close to another plant" (`DECORATION_INVALID_PROMPT_PLANT_PROXIMITY`) on the bed's `SoilCollider`; with `force`, Pick gave the game's own refused-placement event and the seed stayed in the bag
  - not on soil: the moving seed over the lawn → "Seeds must be planted in a Garden Bed" (`DECORATION_INVALID_PROMPT_PLANT_SOIL`, `TerrainCollider`)
  - can't refill / no bed reachable: the job says why and skips
- **What got in the way, and is now handled:** the "Watering Can Unlocked" tutorial and a planting tutorial prompt (the job presses their own buttons first); a story look-at prompt by bed #3 ("My garden.", a monologue) took the hold of Use once (the job now avoids spots where something else is highlighted, and uses such a prompt once if it is on every side; the avoid path was not exercised after the fix); a stand point 0.17 m off a bed's frame got the hobbit stuck (stand points now keep 0.28-0.45 m clear of every bed and need a complete NavMesh path).
- No errors from TOTS_Control in the log. Saves: backup `20261118-232507-before-garden-shops`; the two debug nights autosaved (two old autosaves rotated out); `save_discard_new`, `game_quit`, `save_restore` put the folder back, 17/17 identical, and Steam's cloud log shows it in sync.

- [x] **`GET /garden` / `garden_status`:** beds (water, needed, days held, plants, inside the garden), plants (type, position, stage, progress, `harvestable`, `watered`, bed water, days to harvest if watered, produce, quality, harvests left, `walkTo`), the can, water nearby, the Seed Bag, free planting spots (`spots: true`), garden events (planted, harvested, bed watered, can refilled), and `debug: true` the decoration boundaries.
- [x] **Water** like a player: `garden_water` equips the can (`PlayerHandManager.EquipTool`), stands beside each dry bed with plants (`all`: every dry bed; `full`: to saturation) where the spout lands on its soil, faces it, holds `Interaction/Use` on the pad until the bed counts as watered, and refills at the nearest bank with a tap when the can runs dry. `debug_garden {water}` stays a test aid.
- [x] **Harvest:** `garden_harvest` walks up to each ripe plant (the approach job), checks the highlight, presses Use, reports the produce; it refuses when the produce does not fit the backpack. Untested: a full backpack, a plant that regrows (`m_HarvestCount` > 1), a tool that blocks harvesting.
- [x] **Plant:** `garden_plant` opens the backpack (pad `Interaction/Inventory`), switches to the Seed Bag tab (the screen's `ClickSeedBagTab`), picks the seed (EventSystem select, `PickSlot`), aims the decorate ray at each spot with the aim override, taps `Decorate/Pick`, and leaves decorate mode with a hold of `Decorate/ExitDecorateMode`. The direct `GrowthMediumAspect.Instance.Plant` (no seed used up) was not added: the player's way works.
- [x] **Growth across days:** plant, water, next day, water, next day, harvest (above, with `debug_next_day`). Not tried: real `sleep` nights in between, rain watering the beds, quality above 1 (the season, watering and companion plants decide it).
- Quirk: entering planting mode sets the decorate state's mode to `SharedMeals` (`HomeDecorDecorateGameState.OnEnterAwake` does that for any forced item); `/decorate` reports what the game says.

## 9. Sleeping and the day cycle ★

**How often:** once a day. Quests wait for the next day (`QuestWaitNextDay`, on `DateChangedEvent`), and plants grow once a day.

**Have (2026-11-18):** `time_status` (`GET /time`), the `sleep` tool (`POST /sleep`, polled with `GET /sleep`), and the test aids `debug_time` (time of day, season, weather, clock speed; was `time_set` and `time_speed`) and `debug_next_day` (a later day or a date in a season; was `time_next_day`), §17. `game_wait` waits on any game state and on day transitions (§0). `/state` has `states` and a `time` summary. Code: `Clock.cs` (`Clock`, `DayWatch`, `SleepJob`).

What the game code says:
- **The clock** (`DateTimeManager`) adds a game minute every `GameHourDurationInRealTimeSeconds / 60` real seconds, only while the game state lets time run (roaming; not menus, dialogue or cutscenes). On this install a game hour is **60 real seconds** (the prefab's value; the code's default is 45). Periods in Summer: Dawn 6-9 AM, Morning 9-1, Afternoon 1-5, Evening 5-9 PM, Night 9 PM to midnight.
- **Sleepiness** (`PlayerSleepController`):
  - `Drowsy` from 9 PM.
  - `FallingAsleep` at 11:58 PM: the hobbit puts the tool away and nods off on the spot, input is off, and the clock pauses for 5 s.
  - `PassedOut` at midnight. This starts the `"PassOut"` day transition and queues a mail (`m_FallenAsleepMailKeys[count]`, e.g. `Mail_Sleep_Second_Orlo`). The mail goes once per game session: `m_MailSent` is never reset.
  - The HUD flashes in the last hour (`DoSleepReminder`).
- **Beds** are `DayTransitionTrigger`s, furniture in the player's home. Use only works in the periods in `m_ValidInteractionDayPeriods` (the home's single bed: **Evening and Night**); at other times it plays a bark. Use starts `DoDayTransition("DayTransitionTrigger", 1 day)`.
- **Waking:**
  - After a bed: dawn of the next day (6 AM) when sleeping before 3 PM, else bedtime + 9 h, clamped to Dawn.
  - After passing out: midnight + 9 h = **9 AM**.
  - Both wake the player at the bed's bedside spawn point (`BedSpawnPointProvider`).
- **Sequences** (`DayTransitionGameState`):

  | Sequence | Sub-states |
  |---|---|
  | Bed (`DayTransitionTrigger`) | `TransitionConfirmation`, `RoamingToSequenceFade`, `DateChanging`, `PlayerGoingToSleepCutScene`, `NightCutScene`, `DaySummary`, `NewDayCutScene`, `SequenceToRoamingFade` |
  | `PassOut` | the same without the confirmation, and `PlayerPassingOutCutScne` instead of going to bed |
  | `Debug` | the same without the confirmation or either going-to-bed scene |

  - The date changes when the day summary opens (`DoDateChange`).
  - The game **autosaves when the sequence ends** (`DayTransitionController.cs:193`, `AutoSaveManager.StartAutoSave`).
  - No sub-state allows saving.
- **Skipping time:** the game has its own debug API, used by `DateTimeDebugPanel`:
  - `OverrideTimeWithoutSleepSequence(dateTime)` for a change on the same day;
  - `DoDayTransition("Debug", dateTime)` for another day: the night runs, so day-change logic runs;
  - `GameHourDurationInRealTimeSeconds` for the speed, and `OverrideEnableTiming(false)` to stop the clock.

Evidence, from eight game starts on 2026-11-18 (Continue on the "MrPlayer Tunnelly 04th Summer" save, Multiplayer mod hosting on Steam; bridge tools from a scratch build):
- **`/time` matches the HUD.** The game started at 04th Summer 1390 9:40 AM, Morning (HUD "Morning"). After `time_set {hour: 20}` the HUD said "Evening"; after the night, "Dawn".
  - One bed loaded: `StandardBedSingleTidyGeneric02Variant` at (2.69, 9.46, -61.76), 77 m from the Ivy Bush; Evening and Night only.
  - The save had already passed out once (`timesFallenAsleep: 1`).
- **Refused when too early:** in the Morning, `sleep` answered at once: "sleeping is not allowed yet: it is Morning (04th Summer 1390 9:49 AM), and this bed only works in Evening, Night", with `sleepAllowedFrom` 5:00 PM, in 431 game minutes.
- **A night in bed** (after `time_set {hour: 20}`, from the kitchen, 7 m away):
  - `{confirm: false}` stopped at "Go to sleep? / Would you like to go to sleep and end the day?" (Confirm / Cancel, screenshot). `/modal/cancel` ended it, and `/time` recorded it as `cancelled`.
  - The full `sleep` took 21.2 s, from 8:22 PM on the 4th to **6:00 AM on the 5th, Dawn**.

    | Sub-state | Seconds after Use |
    |---|---|
    | TransitionConfirmation | 0.0 |
    | RoamingToSequenceFade | 0.9 |
    | DateChanging | 1.72 |
    | PlayerGoingToSleepCutScene | 1.74 |
    | NightCutScene (Bywater at night, screenshot) | 1.78 |
    | DaySummary | 7.9 |
    | NewDayCutScene | 13.0 |
    | SequenceToRoamingFade | 20.0 |

  - The day summary read "23% / What a relaxing day!" (village progress; nothing else changed that day). Its Continue became clickable and was pressed 5.1 s after the summary opened.
  - The hobbit woke beside the bed (screenshot: Dawn on the HUD, the bed highlighted, its "Sleep" prompt greyed out). Autosave: `[AutoSave]MrPlayer Tunnelly 05th Summer 1390, 06_00 AM.tots`.
  - The quest step stayed "Find and ask Old Noakes about the missing Book of Rules": nothing on this save waits for a day.
- **Passing out** (`time_set {hour: 23, minute: 50}`, outside the Ivy Bush):
  - `Drowsy` with the HUD reminder at 11:55, `FallingAsleep` at 11:58 (the hobbit asleep on the village path, screenshot), `PassedOut` at midnight.
  - The `PassOut` sequence ran: RoamingToSequenceFade, DateChanging, PlayerPassingOutCutScne, NightCutScene, DaySummary. `game_wait {until: day_transition}` woke at its start.
  - Mail `Mail_Sleep_Second_Orlo` was queued; the count went from 1 to 2.
  - The game then **waits on the day summary until Continue is pressed**. `sleep` followed it: Continue, NewDayCutScene, awake at **9:00 AM on the 6th**, at home beside the bed; autosave 09_00 AM. 55 s in all.
- **`time_next_day`:** 22.5 s, from 9:16 AM on the 6th to 6:00 AM on the 7th; the player stayed where they stood; autosave. `game_wait {until: game_state, state: DaySummary}` answered at the summary.
- **`time_speed`:** `pause` held the clock at 9:46 AM; 6 real seconds per game hour moved it 38 minutes in about 4 s.
- **The final run** (12:45-12:55, after the fixes below):
  - **`sleep` from the Ivy Bush, 77 m away, at 8 PM:** 60.8 s in all. The walk to the bedside spot took 35.9 s (3 road-graph waypoints, in through the front door). The approach saw `LE_Intro_Bed1` highlighted at its first stand point, moved to the one furthest from it, (2.31, 9.46, -62.73), and pressed Use at 6.0 s; then the night (18 s) and the autosave.
  - **`game_wait {until: day_transition_done}`**, started at the NightCutScene, answered 16 s later with the game state `Default`, the player able to move, at 6:00 AM.
  - **`sleep {force: true}` in the Morning** walked up, pressed Use on the bed and failed with: "the night did not start: it is Morning and the bed only works in Evening, Night: Use only played the game's 'not now' bark".
  - **`sleep` from a hill 32 m from the bed** (-24.3, 12.6, -79.8), where the NavMesh path is partial: 54 s, walk 30.7 s by 2 road-graph waypoints, night, autosave.
- **Saves:**
  - The three nights wrote three autosaves, which rotated three old autosaves out (`RotateAutoSaves` keeps five).
  - `save_discard_new` deleted the three new ones while the game ran; then `game_quit` and `save_restore`, which put the three old ones back.
  - Steam deleted all six from the cloud at that exit, and **re-uploaded the three restored ones at the next exit** (Steam's `logs\cloud_log.txt`). After the relaunch, 17/17 files were identical.
  - The final run: backup `20261118-124458-before-sleep-final`; each of its two nights wrote one autosave and rotated one out, and each was rolled back the same way. Whether Steam deletes the rotated file from the cloud depends on whether its exit sync runs before `save_restore` (once it did, once not); one more launch and quit re-uploaded it (12:55). Afterwards 17/17 identical, and Steam's log shows every file uploaded.

Fixed while testing (each was run in game in the final run):
- **Stand points through a wall.** From outside, the approach chose stand points beside the bed but on the far side of the bedroom wall (nearer by path), where nothing is highlighted.
  - `sleep` now walks to the bed's own bedside spawn point first (where the game wakes the player), then approaches the bed.
  - From the Ivy Bush, that walk went in through the front door: 77 m in 36 s, 3 road-graph waypoints. **So the home can be entered on foot on this save** (§1).
- **A story prompt wins the highlight.** Beside the bed, a "look at" prompt (`World_2_2_Lookems/LE_Intro_Bed1/QB_Interact/Interactable`) wins the game's targeting from almost every spot. The game's rule (`ResolveBestTouch`) is priority first, then distance.
  - Of 19 spots tried around the bed, only the two on its far side highlighted the bed.
  - The approach job (shared with `player_interact_with`) now tries up to 8 stand points. Once something else is highlighted, it tries the ones furthest from that thing first. In the final run this took the second stand point every time.
  - It reports such objects with their parents' names.
- **No refusal on a partial path.** A first version refused to start when there was no complete NavMesh path to the bed within 40 m, calling the room a NavMesh island. From the hill 32 m away it refused, but the path there was only long (69 m, 29 corners, ending 10.5 m short at the front door), and the walk got in (95 m, 31 s). A partial path proves nothing, so `reachableOnFoot` is now `true` (a complete path) or `null`, and nothing is refused for it. If the walk to the bedside fails, the error says where to warp. No real island was found near this bed: 137 of 349 points within 36 m gave partial paths, all on the surrounding hill.
- **Failure messages** say why the night did not start: the bed never highlighted (with a warp hint), out of its hours (the bark), or no transition after Use.

- [x] **`GET /time` / `time_status`:**
  - date and time; the day period with the season's period hours; season, weather;
  - whether time runs, and real seconds per game hour;
  - sleepiness: the drowsy, fall-asleep and pass-out times, game minutes (and real seconds) until each, the reminder and the pass-out mails;
  - the day transition running (sequence, sub-state), the last ones with each sub-state's time, and sleepiness changes;
  - the beds loaded nearby: their periods, `sleepAllowedNow`, `sleepAllowedFrom`, a bedside point and `reachableOnFoot` (`true` or unknown).
- [x] **`sleep`:** walk (the bedside spot, then the bed), Use, confirm, wait through every sub-state, press Continue on the summary, and return once the player can move. It reports the summary's text and the autosave file. It follows a night that is already running (passing out, `time_next_day`).
- [x] **Passing out:** `time_status` `sleep.state` (`Drowsy`, `FallingAsleep`, `PassedOut`), `untilPassOut`, the `PassOut` sequence and the `passOuts` count, and the mail; `/state` `time.sleepState`.
- [x] **Skip time without sleeping** (test aids; they change the save): `debug_time` (same day; was `time_set`, `time_speed`), `debug_next_day` (the game's debug night; was `time_next_day`). Dates and seasons: §17.
- [ ] **Not tested:** a walk to the bed that fails (no unreachable bed was found, so the warp hint has not been seen), a bed elsewhere (the home has the only one loaded), a second pass-out in one game session (the game sends no second mail: `m_MailSent`), and a quest that waits for the next day.
- The night's cutscenes cannot be skipped (`DayTransitionCutSceneSubGameState` has no skip), so a night takes 20-55 s. Tried on 2026-11-18 (§13): a 2 s A hold during a pass-out's NightCutScene changed nothing (6.3 s, as a bed night's 6.1 s), and `cutscene_skip` refuses night scenes.

## 10. Mail

**How often:** often. Some quest steps need it (`QuestBehaviourReadSpecificMailFromNPC`; some complete when the mailbox closes).

**Have (2026-11-18):** `mail_status` (`GET /mail`), `mail_check` (walk, open, read, claim, close, report), `mail_open`, `mail_read`, `mail_close`, and the test aids `debug_mail_list` (`GET /debug/mail`) and `debug_mail` (`POST /debug/mail`). Code: `TOTS_Control/Mail.cs`.

What the game code says (`TotS/Mail/`):
- **Delivery.** A letter is queued (`MailState.Queued`) and delivered when the date changes (`MailManager.OnDateChanged` → `DeliverAllQueuedMail`), or at once if its database entry is `Is_Instant_Mail` (every NPC's overflow letter is). At the same moment, letters read and claimed are archived (or deleted when not archivable, like the shared-meal thank-you).
- **The mailbox.** Use on the `Mailbox` opens state `Mailbox` > `MailInspection` (`MailboxUIScreen`). Each letter cell's button runs `MailListUIItem.OnPick` (read from the prefab at runtime: `onClick → OnPick`, EventTrigger `Select → OnSelect`): the first pick reads it (`MailboxUIScreen.ReadMail`: points and unlocks are awarded), the second claims its items (`ClaimMail`). If they do not fit, `Claim` refuses and the screen shows "backpack full" for 2 s.
- **Back** (`MailboxUI/Back`, pad B) closes it on release (`InputButtonDownOrHeld`); the hold (`Cancel`) has no listener on this screen.
- **Rewards by mail** (§5): a reward that does not fit is mailed in the giver's overflow letter (`NPCConfig.MailKeys.MailOverflowKey`, `RewardDeliveryGameState`) when the player answers "Please have the goods delivered", or by a completion dialogue with a full backpack.
- **Passing out** queues `m_FallenAsleepMailKeys[count]` (§9), delivered the same night.
- **A game bug:** `ReadMail` and `ClaimMail` end by refreshing every cell, and the empty placeholder cells (the list always has six) throw a `NullReferenceException` in `MailListUIItem.UpdateMailStateIndicators`. The letter is read or claimed by then; a real click logs the same exception. The harness catches it and notes it in the steps.

Evidence, from four game starts on 2026-11-18 (Continue on the "MrPlayer Tunnelly 04th Summer" save, Multiplayer mod hosting on Steam; bridge tools from a scratch build):
- **`GET /mail`** on the save: 2 unread letters from Orlo Proudfoot, "Fell asleep, did you?" (the first pass-out letter) and "I had fun!", with their texts; the mailbox 68 m away, by the home (-3.4, 9.1, -50.0), its new-mail flag up.
- **`mail_check`** from the Ivy Bush: 31 s. It walked 68 m to the mailbox (third stand point highlighted it), opened it (`Default -> MailInspection`), read both letters, closed it with pad B, and `unread` went from true to false.
  - The first try stopped with a 504: the game's own `NullReferenceException` (above) ended the read routine. Fixed: game calls are guarded.
- **Rewards by mail, as the player gets them** (§5): with the backpack full (10/10) and `debug_reward_queue {reward: Reward_LST_Completion, giver: Old_Noakes}`, Old Noakes said "You've got too much in your Backpack, Tunnelly!"; "Please have the goods delivered" → "Check your postbox next time you're home." Letter "TAKE THEM" (Mail_Overflow_Noakes, instant) arrived at once with Cream and Milk, `canClaim: false`, "Backpack: 2 stack(s) too many".
  - `mail_check` with the backpack still full (47 s): read it, `notClaimed` with the reason, `gameShowedBackpackFull: true`.
  - After making room: `mail_open` (screenshot: "TAKE THEM", "Fell asleep, did you?", "I had fun!"; the letter with Cream and Milk to redeem), `mail_read {mail: "TAKE THEM"}`: **Cream and Milk added** to the Backpack (screenshot: both attachments ticked). `mail_close`: pad B, state `Default`.
- **The next morning** (pass-out at midnight, `sleep` followed the night): the pass-out letter "I think I'm getting strong!" (Mail_Sleep_Second_Orlo) and a letter queued with `debug_mail` the day before arrived; the archive went from 1 to 3 (the read letters archived, the thank-you deleted).
- **`debug_mail {mail: Mail_Meal_Reward_Noakes_1, deliver: true}`**: queued with its reward and delivered at once; `mail_check` (9 s from the home) read 3 letters and claimed **Old Noakes' Spool** (furniture → Storage). `debug_mail {reward, giver}` mailed a reward copy in Noakes' overflow letter; `mail_check` claimed it (Cream, Milk; money +20 at the read and +20 at the claim).
- No errors from TOTS_Control in the log.

- [x] **`GET /mail` / `mail_status`:** letters in the mailbox (sender, title, localised text with its variables, sign-off, date sent, category, state, attachments with quality, awaiting claim, whether the items fit and how many stacks too many), queued letters, the archive, the mailboxes loaded (distance, new-mail flag, why one cannot be used), the open screen (letters, selection, the "backpack full" message, the cells' wiring), and the reads and closes seen (`MailRead`, `MailClosed`).
- [x] **Read and claim** (`POST /mail/read`): select the cell through the EventSystem, then its own `OnPick` (read), and `OnPick` again (claim); letters not on screen go through `ReadMail` / `ClaimMail`.
- [x] **`mail_check`:** walk to the nearest mailbox, Use, read and claim everything, close with pad B (the screen's `OnBack` if that fails), report the letters, the items claimed, what could not be claimed and why, the inventory changes and whether the quests moved.
- [x] **Rewards the backpack cannot take** arrive by mail and are claimed once there is room (above).
- [x] **Test aids:** `debug_mail_list` (219 letters), `debug_mail {mail | reward + giver | deliver}`.
- [ ] **Not reached:** a quest step that waits for a letter (`QuestBehaviourReadSpecificMailFromNPC`), more letters than the list shows at once (they are read through `ReadMail` without the cell; untested), archiving and trashing (`ArchiveTrash`), the Letter Archive tab, shared-meal invitations (the letter desk, §15).

## 11. Shops

**How often:** often (seeds, ingredients, furniture, selling).

**Have (2026-11-19):** `shop_buy` and `shop_sell` (walk to the shopkeeper, open, trade, close, in one call), `shop_status` (`GET /shop`), `shop_open` (`POST /shop/open`, a job polled with `GET /shop/job`), `shop_trade` (`POST /shop/trade`), `shop_page` (`POST /shop/page`), `shop_close` (`POST /shop/close`). The open shop is reported in `/state` (`shop`), `modal_status` (a `shop` blocker that `modal_advance` stops at) and `dialogue_status` (`shop: Buy` on the shop choice, `shop` once the dialogue has turned into the shop). Code: `TOTS_Control/Shops.cs` (`Shops`, `ShopWatch`, `ShopJob`). Since 2026-11-21 (Multiplayer A-04): `shop_trade` / `shop_buy` wait up to `wait` s (default 3) for a purchase another game decides (the coins move when the host answers) and report `pending`; seen with a client buying an Egg (545 ms) and a Washing Brush (527 ms).

**The game's rules** (from the code, `TotS/BuySell`):
- **A shop is open while its NPC works it.** Their scenario operates the shop (`BuySellActivator`), which registers them as its shopkeeper (`NPCHub.IsShopkeep`); only then does their dialogue offer the shop choice (`DialoguePlayer.ShopResponse`, page Buy or Sell). Picking it runs `BuySellController.DoShopDialogueOptionPicked` → `BuySellManager.EnterShop`: game state `BuySell`, `BuySellUIScreen`, always on its Buy page.
- **Buying:** a stock cell's pick (`BuyUIPanel.OnGridItemPicked`) opens the transaction at 1, or shows "can't afford" / "backpack full" and opens nothing. The modal's increment, decrement and max set the quantity; its confirm button runs `BuyUIPanel.CompletePurchase`: money off, each item into its own default inventory (furniture to Storage, seeds to the Seed Bag), stock removed. Stock is random per refresh (`ShopStockHandler`, refresh days per shop).
- **Selling:** the Sell page lists the backpack; `SellUIPanel.CompleteSale` adds the money and destroys the items. Value: `SellableAspect.GetCurrentValue`.
- `BuySellUI/EnterSellMode` / `EnterBuyMode` fire on release; `SelectMax` is a tap (start at max) or a hold (sell all); `BuySellUI/Close` cancels an open transaction, else leaves the shop.
- **`InventoryManager.BoughtItem` / `SoldItem` are never raised:** nothing calls `DoBoughtItem` / `DoSoldItem`. Postfixes on them counted 0 events in every test; the trades are reported from postfixes on `CompletePurchase` / `CompleteSale` instead.

Evidence (2026-11-19, the same game starts as §8):
- **Willow's shop.** At 7:54 AM nobody worked it ("open: false"); after `debug_time {hour: 11}` her scenario was "Work at Shop" and she was registered as the shopkeeper within half a minute.
  - Her first talk is a first-meeting story conversation ("That old Hobbit-hole of yours has seen better days.", choices "I'll be fine." / "I might need some help."). `shop_open` stops there by default and says so; `{menus: first}` answers it. Then her menu: "So you want to trade, then?" | "What have you got for sale?" (`shop: Buy`) | "Goodbye".
  - `GET /shop`: Willow_Took_Shop, owner Willow Took, page Buying, money 220, 20 furniture items (Simple Dining Chair 40 … Simple Wardrobe 360), each with price, stock, `affordable` and the inventory it goes to.
  - Low-level: `shop_trade {item: "Simple Dining Chair", count: 2}`: the modal's max (2), pressed "Buy for 80": 220 → 140, 2 chairs to Storage. `shop_page {page: sell}` (pad tap of `EnterSellMode`), `shop_trade {item: "Wild Beef", mode: sell}`: 140 → 146. `shop_close`: pad `BuySellUI/Close`, state `Default`.
  - `shop_buy {item: "Simple Dining Chair", count: 2, menus: first}` from the garden (53 m): walked, answered the intro, picked the shop choice, open at 51 s; that day's stock had 1 ("asked for 2, the most the game allows is 1"), bought 1: 220 → 180; closed.
  - `shop_sell {item: Lettuce, count: max}`: the two grown lettuces (§8) for 24 each: 180 → 228; open in 4 s (no intro the second time).
  - `shop_buy {item: "Simple Wardrobe"}` with 228: "no transaction opened: it cannot be afforded (the game shows its 'can't afford' warning)"; the shop was closed after.
- **The Village Square** (`player_warp`): seven shops loaded, six worked at 11 AM: Young Tom Cotton, Farmer Cotton, Hobson Hornblower, Nora Burrows, Fosco Burrows, Sandyman. Farmer Cotton sells seeds (Bean 35, Box Pepper 15, Brown Tater 30, Maize 20, Rhubarb 15, Shallot Onion 50, Tomato 40) and garden beds (500-1000). `shop_open {npc: "Farmer Cotton"}` (5.8 s), `shop_trade {item: "Box Pepper Seeds", count: 2}`: one increment with the modal's own handler, "Buy for 30": 228 → 198, 2 seeds into the Seed Bag; `shop_close`.
- **Nobody at work:** `shop_open {npc: Gandalf}` → 409 listing every shop and who works it now.
- No errors from TOTS_Control in the log. No save is written by trading.

- [x] **Enter:** `shop_open` (and `shop_buy` / `shop_sell`) walks up to the shopkeeper (the approach job), continues their dialogue to the shop choice and picks it; done when state `BuySell` is on. `/state`, `modal_status` and `dialogue_status` report it.
- [x] **Buy and sell** on the screen: the page switch is a pad tap (fires on release); the cell is picked with EventSystem select and `PickSlot`; the quantity is set with the modal's own increment and max; confirm is the modal's button (`onClick → OnConfirmTransaction`).
- [x] **Read** stock with prices, sale values, money (`PlayerCurrency`), restock days, the open transaction, and each trade with money before and after (`BoughtItem` / `SoldItem` never fire: above).
- [x] **`shop_buy {item, count}` / `shop_sell {item, count}`:** walk, open, trade, close.
- Not tried: the clothing modal (wearables), `SelectMax` by the pad, the sell-all hold, a full backpack or Seed Bag on a purchase, the ServiceBell (calling a shopkeeper who is away), a shop's own Sell page choice in dialogue.

## 12. Fishing ★

**How often:** occasional, but required. Seen in game: Old Noakes' first quest gives the fishing rod and then says "Catch three fish. Keep them. Or let them go." Released fish count too.

**Have (2026-11-18):** `fish_catch` plays the whole catch inside the plugin (`FishJob.cs`), from equipping the rod to Keep or Release, and reports each catch. The lower-level routes stay: `fishing_reel` (the reeling autopilot alone), `fishing_hook`, the virtual gamepad. `/fishing` reports every catch (name, quality, weight, size, kept or released) and every fish lost. `fishing_fish` reads the game's fish table, and `debug_fish` (was `fishing_debug_fish`) is a test aid that forces the fish. `debug_club {club: fishing, level: 3}` raises the Fishing Club level (§17).

Evidence (2026-11-18, "MrPlayer Tunnelly 04th Summer" save, Summer morning, dry, Fishing Club level 1):
- **The quest, with `fish_catch` alone.** After Old Noakes' talk (which ends at Old Ruby's Pond, location `Pond_Home`), three `fish_catch {count: 1}` calls:
  - Honeyed Chub, Bywater Bleak, Stone Loach, all kept, one cast each, in 17.7 s, 11.2 s and 13.3 s.
  - `quest_status` after each: "Catch three fish" 1/3, then 2/3, then the step was done and "Return to Old Noakes" showed.
  - `inventory` listed each fish in the Backpack.
  - The first call also got past the tutorials on its own. It pressed through the "Fishing Rod Unlocked!" slideshow and performed its tool-wheel action prompt. The wheel was then open, so it picked the rod's slot. Mid-reel it pressed Continue on "Fishing has two parts".
  - An earlier run that day did the same with one `fish_catch {count: 3}`: 3 fish in 3 casts, 49.5 s.
- **Walking to the bank.** From 19 m away, it walked 19.2 m to a bank spot 4.4 m from a shadow, then cast once and caught.
- **A second location.** At the Bridge, a river by the Ivy Bush: Dawn Dace and Ruffe, caught and released in 2 casts.
- **Release.** `keep: false` pressed Release, and the catch report says `released`.
- **Full backpack.** With 10 of 10 stacks used, Keep would open a screen to swap a backpack item out. `fish_catch` stops there with the card still open and says why. A second Stone Loach did not stack with the first. The next `fish_catch {keep: false}` released that fish, then caught another.
- **Low level.** A manual pad cast (camera nudged with the right stick, `A` held 1.5 s, cast effort 0.39), then `fishing_reel {keep: false}`: Hook on the first bite frame, caught in 6.8 s, released.
- **No fish left.** At the cap, `fish_catch` fails at once and names each location's stock: "Pond_Home: 0 shadows, 5 caught this day period of max 5".
- **Harder fish (test aid).** At Fishing Club level 1, normal play only draws the six size-1 fish: strength 1, stamina 1, speed 0.8, 3 s bite window (see below). `fishing_debug_fish` forced the harder ones:
  - Two Pike (strength 1.2, stamina 2, speed 1.5, direction changes every 1-2 s, 1 s bite window), quality 3 and 2: 2 casts, reels of 9.2 s and 8.2 s.
  - Big Beastie (strength 2, stamina 2, size 4, the hardest fish in the table), quality 3, weight 32.3: 1 cast, a 10.8 s reel with 14 side changes.
  - Hook was pressed with the whole 1.00 s window left each time.
- **Frame rate: the loop keeps up.** Every reel ran at 60 fps, pulling correctly on 99-100% of frames. Frames were 17 ms, a few 33 ms, and once 104 ms. The only slow frames (250 ms) were tutorial pauses.
- No errors from TOTS_Control in the log; the game logged its own null references (barks, the view-cone fade during dialogue).

How the job plays it (`FishJob.cs`, `Fishing.cs`):
- [x] **Route:** the virtual gamepad. Equipping and the catch card are the exceptions:
  - equipping uses `PlayerHandManager.EquipTool`, which the tool wheel also calls;
  - the card's buttons are pressed through their `onClick`, which a click or a pad submit also runs.
- [x] **Equip the rod:** the first rod (`ToolAspect.ToolType == FishingRod`) among the wheel's slots. `EquipTool` on the tool already in hand puts it away, so the job only calls it when the rod is not out. With the wheel open, it calls the wheel's own `ToolWheelUIScreen.EquipTool(slot)`, which also closes it. `tool_equip` / `POST /tools/equip` exposes the same helper for any tool. The job's equip was seen working; the route itself was not called.
- [x] **Find fish:** every shadow (`MysteryFishable`) already carries its fish, picked when it spawns (`FishingLocation.ConfigureFish`), and `/fishing` names it. That name is only a hint: when two shadows are close, the one that takes the lure can be the other one.
  - Each location has a cap per day period. Pond_Home has 5 (at most 3 shown) and the Bridge has 7. `/fishing` lists each location's stock.
  - A shadow ignores lures for 5 s after it last reacted to one (`StartFishableApproach`).
- [x] **Where to stand:** the nearest wandering shadow, and a NavMesh spot on a ring around it. The spot must be between the rod's minimum cast + 0.4 m and its maximum − 0.6 m from the fish, and 2.5 m inside the line's length. So 3.4-6.5 m with the Beginner Rod, which casts 3-8 m on a 9 m line.
  - The lane must be fishable water every 0.5 m from the minimum cast to the fish. That is the game's own test (`TryValidateCastLocation`: the nearest valid hit straight down is a `FishingTarget`). Nothing solid may be in the way.
  - The shortest NavMesh path wins, preferring about 4.2 m from the fish: short casts leave the most line.
  - The player's own spot is used when it qualifies.
- [x] **Aim:** the cast leaves along the camera's forward direction (`GetCastForward`).
  - The job turns the camera with the right stick until it is within 8° of the fish, or 14° after 1.5 s. The stick is never under 0.35: smaller values sit in the dead zone, and the camera stalled 9-13° off.
  - While the cast charges, the left stick's x turns the hobbit up to 1° per frame, 20° at most (`TurnDuringCasting`). The job steers onto the fish that way. Casts left facing 0.1-0.4° off.
- [x] **Cast:** hold `A` (`Interaction/Use`). The job watches the cast effort every frame and lets go when it reaches the fish's distance: effort = (distance − min) / (max − min), rising 0.3 per second. Lures landed 0.2-0.3 m from the fish.
  - The pad table from 2026-11-17 still describes holding by time: effort starts about 0.34 s into the hold. 0.49 s gave 0.085 (3.3 m), 1.0 s gave 0.235 (4.2 m), 1.2 s gave 0.31 (4.5 m).
  - Casts that draw nothing in 12 s (`biteTimeout`) are cancelled with `B` and cast again, up to `casts` (6) per fish. A cast that fails (no water where it lands) marks that shadow to skip.
  - A lure on a shadow drew it within about 1 s: NoticeLure, then 1 s later ApproachingLure and NibblingLure. The 2026-11-17 casts about 4 m off drew nothing.
- [x] **Hook:** `Fishing/Hook` is tapped on the first `ReadyForStrike` frame. Pressing while the fish only nibbles scares it off.
- [x] **Reel: in the plugin, every frame.**
  - The left stick goes to the band the game's side rule wants (`UpdateArcAndCheckPullingCorrectly`, `pull.stick` in `/fishing`).
  - The right trigger is held while tension is under `tensionHigh` (55%) of the maximum, looking 0.1 s ahead, and let go until it falls under `tensionLow` (35%). Within 1.5 m of the line's end it reels anyway, below 85%.
  - It stops on catch, snap or escape, and lets go of everything.
  - The game's side rule compares `SignedAngle(LureMoveDir, player.forward)` with the stick's own angle, whatever the camera does:

    | Fish | Stick angle |
    |---|---|
    | Right (>70°) | −20° to 0° |
    | Back-right (30–70°) | −60° to −20° |
    | Behind (±30°) | −120° to −60° |
    | Back-left (−30° to −70°) | −160° to −120° |
    | Left (<−70°) | −180° to −160° |
  - **A trap: Reel is a callback, and `A` is bound to Hook and Reel both.**
    - `InputActionReel` turns reeling on only for a `performed` in a reeling state. The Hook tap's own `A` press fires Reel's `performed` while the state is still ReadyForStrike, so reeling stays off.
    - A trigger pulled in the next frame only takes over the action. It fires no new `performed`, so the game never reeled: 6 fish in a row snapped as they swam past the 9 m line.
    - The fix: the trigger starts let go for 3 frames after the hook. If the game is still not reeling after 4 frames of the trigger held, the job lets go and presses again (`represses` in the report; 0 since the fix). The earlier HTTP loop never hit this, because its first trigger press came 0.2 s later.
  - **Stamina is no obstacle.** Reeling while pulling correctly drains (reel 1 + rod 1) × 1.5 a second (`ApplyStaminaDamage`). Even Big Beastie's 2 is gone in about 0.7 s.
  - After that, tension sets the pace. The line's tension rises 0.75 a second while reeling (maximum 4), recovers 1.5 a second after 0.1 s, and the job reels on 65-83% of frames. The maximum stayed at 53-54% every time. Catches took 2.6-10.8 s.
  - A higher `tensionHigh` should be quicker; not tried.
  - Every fish in the table has `Breakout_Percentages` 0, so no fish broke out and refilled its stamina.
  - The line snaps past `MaxLineTension`, or when the fish gets further than `m_LineLength` (9 m).
- [x] **Keep or release:** the card's Keep or Release button, once both are clickable.
  - The job waits for the game to return to Idle (the stash animation takes about 2 s), then reports the catch with the backpack count.
- [x] **Report the catch:** `FishingWatch` subscribes to `FishingController.FishCaught`, which gives the item type, weight, quality, flavour and location. Postfixes on the controller's stash and release calls mark each catch kept or released.
  - It also logs every state change, and every fish lost and why: tension, line length, a missed bite window, cancelled.
  - `firstOfKind` comes from the controller's bookkeeping.
  - Junk items (`CaughtItem`, no `FishCaught`) are recorded from the state change. **Not seen:** no junk was hooked.
- [x] **Cancel:** pad `B` (the `Interaction/Cancel` callback) ends a cast (`Cancelling` → `Idle`).
- **Tutorials** pause the game. "Fishing Rod Unlocked!" sets timeScale 0. "Fishing has two parts" shows at the first hook as `ModalUI` with timeScale 1, and the fishing state stops updating under it.
  - The job checks cheaply every frame (`Time.timeScale == 0` or state `ModalUI`) and lets go of every input.
  - With `modals: advance` (the default) it presses the screen's own button through the modal helper, at most every 0.6 s, and carries on. A real choice stops it.
  - With `modals: stop` it stops there. **Not exercised:** no modal was left once the tutorials were done.
- **Which fish can bite** (`fishing_fish`, from `FishingLocationsDatabase.GetFinalWeight`):
  - A fish's weight at a location is its base weight × season × fishing club level × weather × day period. A zero anywhere keeps it away.
  - At club level 1, every size-2 fish (carp, bream, trout, eels, perch, tench...) has a club multiplier of 0, and so do the size-3 and size-4 fish (Pike, the salmon, Little Beard, Big Beastie). Size-2 fish need level 2; the bigger ones need level 3.
  - So on this save only Stone Loach, Bywater Bleak, Ruffe, Honeyed Chub and Dawn Dace can be drawn now. Blue-finned Gudgeon has 0 in the Morning.
  - The river locations near the pond (`River_Home_1`, `River_Farm_1`) had a cap of 0 this day period.
  - Harder fish need Fishing Club progress, or the test aid.
- **Skip:** the fishing quest behaviours implement `IQuestSkippable`.
- **Log flood (not from this harness):** after Old Noakes' dialogue starts the quest `MTV_FIS_FishingRod_Equip`, ModdingTools logs `Quest.CompleteInternal: MTV_FIS_FishingRod_Equip` and its pump queue every frame. That is about 1,800 lines/s, and the BepInEx log reached 13 MB in 15 minutes. It began before the rod was equipped and went on until quit. Not investigated: whether the game re-completes that quest every frame, or ModdingTools only logs it.
- [ ] **Not reached:** junk items, rod upgrades, NPC fishing spots (`FishingSpotOperatable`), fishing in rain or at night, `modals: stop`, a walk to a shadow more than 70 m away (only complete NavMesh paths are tried).

## 13. Cutscenes ★

**How often:** occasional. Waiting through them is required; skipping only speeds up tests.

**Have (2026-11-18):** `cutscene_status` (`GET /cutscene`), `cutscene_wait` (`POST /cutscene/wait`, looped), `cutscene_skip` (`POST /cutscene/skip`), `game_wait {until: cutscene | cutscene_done}`, `/state` `cutscene`, `modal_advance {skipCutscenes}`, and the test aid `debug_cutscene_play` (`POST /cutscene/play`). The approach job, the autopilot, `gather` and `debug_story_skip_to` wait cutscenes out. Code: `TOTS_Control/Cutscenes.cs` (`Cutscenes`, `CutsceneWatch`).

What the game code says:
- **Four kinds:**

  | Kind | Played by | Game state | Signal | Player skip |
  |---|---|---|---|---|
  | Quest cutscene | `QuestCutscene` node → `QuestCutSceneGameState.PlayDirector` | `"CutScene"` (priority 200) | `QuestManager.IsQuestCutsceneActive`; the state's `m_Current` handle | only with the node's `m_AllowCutsceneToBeSkipped` |
  | Cutscene manager scene | `CutsceneManager` (the intro scenes, `QuestTriggerCutscene` by name) | `"Cutscene"` (10001) | `CutsceneManager.IsPlayingCutscene` | always |
  | Quest timeline | `QuestTimeline` (and `QuestCutsceneTimelineListener`): a `PlayableDirector` played in the world | none | the director plays; the node completes on `stopped` | none |
  | Credits | `CreditsGameState` | `"Credits"` | the state | hold (see below) |

  The night's scenes (`DayTransitionCutSceneSubGameState`) are a fifth: the day transition's state has no skip input at all.
- **The skip.** `UIInput.CutsceneUIWrapper` only processes the hold while the skip prompt shows: for `CutsceneSkipShowTooltipTime` (4 s) after any button press (`InputSystem.onAnyButtonPress`). The prompt starts hidden (its timer starts at 4 s). Holding `UI/PickHold` (pad A, mouse, `E`) for `UI.ShortHoldTime` (1.5 s) skips: a quest cutscene fades to black for `CutsceneSkipFadeToBlackTime` (0.4 s), then its handle is cancelled and the node completes; a manager scene is cancelled (`CutsceneController.Cancel`, the screen hidden).
- **No quest cutscene in the loaded scenes lets the player skip.** `cutscene_status {all}` lists 23 (the Welcome Neighbour bird and home shots, the shared meal, the desk, the clubs, the wolf, the festival, Young Tom's cow...): every one has `m_AllowCutsceneToBeSkipped` off. Only the cutscene manager's two intro scenes are skippable. No `QuestTimeline` is in the loaded scenes.
- **Quest cutscenes leave movement allowed:** `PlayerMovement.MovementAllowed()` stayed true through `SAM_UnlockDesk_Cutscene`, so the state, not movement, says a cutscene holds the player. The old autopilot walked the hobbit 11 m during one; it now stops steering.
- **Credits (a game bug, untested):** `CreditsGameState.UpdateInput` calls `CutsceneUI.Update()`, not `CreditsUI.Update()`, so the credits' own hold handler never runs and the cutscene wrapper it does run has no credits listener. The hold probably cannot skip the credits; `cutscene_skip {method: direct}` calls `CreditsUIScreen.Skip()`. The credits were not reached.

Evidence, from four game starts on 2026-11-18 ("MrPlayer Tunnelly 04th Summer" save, Multiplayer mod hosting on Steam; bridge tools from a scratch build):
- **A story cutscene, detected live.** Skip-to "A Table of Friends", two meals given, the invitation and shared-meal steps skipped (the shared-meal cutscene was completed by the skip without playing), a night, Nora and Fosco's dialogue; then "Use Nora's key in the writing desk": `player_interact_with` pressed Use on `MainStory/T_P_A1SAM_SharingAMeal/QB_Rules_Interact/Interactable` and reported `Default -> CutScene` with `cutscene: SAM_UnlockDesk_Cutscene` (quest `SAM_Rules_Cutscene`, not skippable). `/cutscene`: duration 5.63 s, state `CutScene`, `questCutsceneActive: true`. It played 5.8 s ("played to the end" in the history) and a dialogue followed; the step became "Bring the Book of Rules to Orlo".
- **Pad presses count for `onAnyButtonPress`:** during a replay, the prompt timer read 7.4 s; an A tap reset it (0.77 s 0.3 s later). The prompt stayed hidden, as the cutscene does not allow skipping, and `cutscene_skip {method: hold}` refused: "cannot be skipped by the player ... Wait for it (cutscene_wait), or ... {method: direct, force: true}".
- **The hold skips** (the desk cutscene replayed with `debug_cutscene_play {allowSkip: true}`): `cutscene_skip {method: hold}`: the prompt showed 0.02 s after the press (screenshot: "(A) Skip"), the game started its fade at 1.52 s, the cutscene ended at 2.02 s.
- **A cutscene manager scene:** `debug_cutscene_play {name: "Intro Cutscene - After Character Customisation"}` (176.6 s; screenshot: Gandalf and the hobbit, "Sleeping! Yes! A very Hobbit thing to do, I'd say."). `game_wait {until: cutscene}` woke at once; `cutscene_skip` (auto → hold): prompt at 0.03 s, ended at 1.55 s; `game_wait {until: cutscene_done}` answered. The cancel left the screen black (the game's cancel hides it and the quest that follows fades it in); the test aid now fades it back in (seen: `FadedIn`).
- **`cutscene_skip {method: direct, force: true}`** on the non-skippable desk cutscene: ended at once (the handle's `Cancel`). Without `force`: refused.
- **The night:** during a pass-out `NightCutScene`, `cutscene_skip` answered "a night's scene: the game has no skip for it", and a 2 s A hold changed nothing: the NightCutScene lasted 6.3 s (a bed night's: 6.1 s).
- **Waiting:**
  - `cutscene_wait` returned 7.3 s after a 5.6 s replay started, listing it ("played to the end", 5.58 s); `{skip: true}` on a skippable replay skipped it by the hold (ended 2.0 s after the press).
  - `game_wait {until: cutscene_done}`: 6.1 s for the 5.6 s replay.
  - `modal_advance` waited for one ("waiting for questCutscene 'SAM_UnlockDesk_Cutscene'", then done after the toasts that followed); `{skipCutscenes: true}` skipped a skippable one ("skipped", 3.9 s in all).
  - **The approach job** (to Old Noakes, 33 m) with a cutscene started 2 s into the walk: "waiting: a cutscene holds the player", the hobbit stood still (same position 4.5 s apart), "the cutscene is over (5.6 s waited in all): carrying on", in reach of Noakes at 31 s.
  - **`debug_story_skip_to`** with a cutscene started 6 s in: "waiting for questCutscene 'SAM_UnlockDesk_Cutscene'", then on with the dialogue at 14.6 s; target reached in 70 s (57 s without).
- Fixed while testing:
  - `modal_advance` ran the 0.4 s modal scan every frame: the game fell to 2-3 fps, a 5.6 s cutscene took 36.8 s, and a 1.75 s hold spanned too few frames to skip. It no longer scans while a cutscene holds the player (those states disable prompts), and otherwise at most every 0.3 s.
  - The autopilot walked the hobbit through a quest cutscene (above).
- No errors from TOTS_Control in the log.

- [x] **Detect:** `/state` `cutscene` (kind, name, quest, skippable, holds the player), `cutscene_status` (time, duration, the skip prompt and its timer, the game's signals, the last 40 cutscenes: how long, how they ended, whether the prompt showed). Quest timelines are found by postfixes on `QuestTimeline.DoActivated` and `QuestCutsceneTimelineListener.DoActivated` (none are in the loaded scenes: untested), and quest cutscene nodes by `QuestCutscene.StartCutscene`. Logged: "Cutscene started/ended".
- [x] **Wait:** `cutscene_wait`, `game_wait cutscene_done`; the approach job, the autopilot (stops steering, timeout paused), `gather` (timeout paused), `debug_story_skip_to` (step and job timers paused) and `modal_advance` wait cutscenes out.
- [x] **Skip:** the player's hold on the virtual pad first, then the game's own cancel (`QuestCutscene.Skip`, `CutsceneController.Cancel`, `CreditsUIScreen.Skip`); a cutscene the player cannot skip only with `{method: direct, force: true}`. Night scenes: no skip (tried).
- [ ] **Not reached:** a quest timeline, the credits, a skippable quest cutscene in the story (none exist in the loaded scenes), the intro scenes in a new game. The desk cutscene teleports the player first (`m_TeleportPlayerBeforeStartingCutscene`): its state began 1.9 s after Use; the teleport itself was not checked.

## 14. Decorating

**How often:** occasional. One story step counts placements (below); otherwise decorating is optional.

**Have (2026-11-19):** `decorate_enter` (`POST /decorate/enter`), `decorate_place` (`POST /decorate/place`), `decorate_move` (`POST /decorate/move`), `decorate_stash` (`POST /decorate/stash`), `decorate_rotate` (`POST /decorate/rotate`), `decorate_cancel` (`POST /decorate/cancel`); the job is polled with `GET /decorate/job` and stopped with `POST /decorate/stop`. `decorate_status` (`GET /decorate`) now also lists what storage holds, the placed items nearby, the storage screen, the rotation snap and the quest steps. `decorate_aim` takes `from: player` (walls) and `from: origin {ox, oy, oz}`. Code: `TOTS_Control/DecorateJob.cs` (`DecorateJobBase`: the steps the decorate and shared-meal jobs share; `DecorateJob`), `Decorate.cs` (status, aim override, events), `Jobs.cs` (`JobBase`).

**The game's rules** (from the code, `TotS/Input/DecorateInput.cs`, `TotS/Placeable.cs`, `TotS/UI/Decoration*`):
- **Enter:** on a gamepad, **hold** Select (`Interaction/GamePadOpenDecorationMode`) past `DecorateLongPressDuration` (0.5 s here); a tap of Select opens the map. `InteractionInput.UpdateDecorate` only runs while roaming. It needs `DecorationManager.CanEnterDecor` (inside the homestead, or at an unlocked shared-meal venue) and `QuestManager.IsFTUEComplete`. The first time, a "Welcome to Home Decoration!" tutorial opens. The mode starts in `Reset`, which waits until every Decorate action is idle, then `DecorationIdleState`.
- **Storage screen:** pad Y (`DecorationUI/Inventory`) opens the category page (Furniture, Decorations, Meals, Garden; `DecorationStorageButton`), A picks a category, the inventory page shows trait tabs (`InventoryFilter`) over a `PooledInventoryGrid` of `GenericUIGridItem` cells. Furniture and decorations come from Storage and Pantry; meals from Backpack and Pantry (at a shared meal, the venue's inventories). Picking a cell runs `DecorationUtils.UnstashAndDecorate`: the item leaves the inventory and is in hand (`Moving`, `MovingStartReason.Unstashed`). Opening storage while moving cancels the move.
- **Place:** tap Pick (A) in `Moving` (Unsure → TwoClick, places on the press). After a placement from storage the game takes the next item of the same type out (chain placement); Cancel (B) puts it back.
- **Rotate:** the triggers (`Decorate/GamepadRotateLeft/Right`) turn the item smoothly (180°/s at full press; the trigger snap code is dead: `GetTriggerRotate` forces `SmoothRotate`). With snapping on (`RotationAngleSnapIndex`, LB cycles it) the angle is quantised; here it was off (free rotation). Keyboard rotate actions only work in mouse-and-keyboard mode.
- **Move:** aim at a placed item in Idle (the touched placeable) and tap Pick (`Moving`, `Default`); place again with Pick. A refused spot at exit, Cancel, or leaving puts it back where it was.
- **Stash:** hold `Decorate/Stash` (dpad down) on the touched item for `HoverStashDuration` (0 s here: the press stashes) or, moving, `MoveStashDuration`. It goes to the item's storage inventory (`InventoryManager.DoStashedPlaceable`). An item with things on it asks whether to stash them all.
- **Leave:** hold Select (`Decorate/ExitDecorateMode`); a held item is cancelled.
- **Validity** (`Placeable.CheckMoveValidity`): furniture ignores colliders that belong to placed items, so it lands on the ground under them and is refused when it overlaps one ("Cannot intersect another object", `DECORATION_INVALID_PROMPT_INTERSECTING_PLACEABLE`); a tall table over a low bench counts as not overlapping. Steep surfaces: "The angle is too steep" (`_ANGLE`). Wall items need a `HomeInteriorWallCollider` ("Must be placed on a wall", `_WALL_OBJECT_ON_GROUND`), unless the item has a ground variant (the painting does: it stood on a table). Decorations on furniture are parented to it. Rays outside the decorate boundary are dropped ("Out of bounds").
- **Quest steps:** `QuestBehaviourPlaceDecoration` counts only placements straight from storage (`OnValidPlacementWithOrigin`, not `Default` moves), of the cost's item or trait. The game's quest-cost data has one: `Quest_TCR_GAR_Place_Deco`, place 1 item with the "Garden Beds" trait, in "Restore the Gardening Club". `decorate_status` lists the cost entries (`questCosts`) and any loaded step with its counter (`questSteps`).

Evidence, from game starts on 2026-11-19 ("MrPlayer Tunnelly" save, Steam transport; bridge tools from a scratch build). Test aids used: `debug_give` (Barrel Bench, Cottage Table, Wooden Lantern, the painting "A Lovely Couple", Single Wall Shelf, 2 each, into Storage), `player_warp {place: Home}`.

| Where | Tool | Result |
|---|---|---|
| Garden | `decorate_enter` | held Select 0.55 s (long press 0.50 s); the game's "Welcome to Home Decoration!" tutorial pressed through; Idle |
| Garden | `decorate_place {item: Barrel Bench, x: 4.6, z: -66, rotation: 90}` | storage (Y), its first-time tutorial, Furniture, the cell; aimed: valid; turned 0° → 88° with the right trigger in 3.3 s; placed (the game's placed event, from storage); the next bench the game took out was put back; Storage 2 → 1 |
| Garden | `decorate_place {item: Cottage Table, same spot}` | the game: "Cannot intersect another object" (`DECORATION_INVALID_PROMPT_INTERSECTING_PLACEABLE`) once a table stood there; not pressed; the table went back to storage |
| Garden | `decorate_move {item: Cottage Table, x: 3.9, z: -70.1, rotation: 45}` | the ray touched it from above, Pick picked it up (moved), aimed, turned 0° → 43°, placed at (3.9, 9.52, -70.1). Three other spots were refused by the game ("Cannot intersect another object" over a bed; "The angle is too steep" on the house's door frame) and the table went back where it was each time |
| Garden | `decorate_stash {item: Barrel Bench}` | touched, dpad down: stashed at once (the game's hover stash time is 0 s); Storage 1 → 2 |
| Garden | `decorate_place {item: Wooden Lantern, x: 3.9, y: 10.4, z: -70.1}` | Decorations category; placed on the table top (y 10.03), parented to the table (`on: Cottage Table`); the screenshot shows it on the table |
| Garden | `decorate_place {item: A Lovely Couple}` (a wall painting) on the table, `force` | the game placed it standing (its ground variant); then `decorate_stash` put it back |
| Home | `decorate_place {item: A Lovely Couple, from: player}` | ray from the player's chest north: placed on the wall at 1.4 m, the wall's own facing (306°) |
| Home | `decorate_place {item: Single Wall Shelf, floor point, force}` | the game: "Must be placed on a wall" (`DECORATION_INVALID_PROMPT_WALL_OBJECT_ON_GROUND`), its refused-placement event; back to storage |
| Home | `decorate_place {item: Single Wall Shelf, x: -3.3, y: 10.9, z: -56.5, from: player}` | placed on the wall (353°) |
| Home | `decorate_cancel` with a table in hand | back to its place |

- [x] **Enter and leave:** `decorate_enter` (the hold of Select; refuses with the reason: `CanEnterDecor`, the first-time tales, busy) and `decorate_leave`, or `leave: true` on any action.
- [x] **Aim:** the override, plus rays from the player (walls) and from any origin; the ground under x, z near the player's height when `y` is left out. `decorate_place` waits eight frames after aiming (the item's normal lerps over a few frames).
- [x] **Furniture actions:** take from storage through its own screen, rotate with the triggers (closed loop on the item's yaw), place, move, stash, cancel. Each reports the game's verdict in its own words and its reason key; a spot the game marks invalid is not tried unless `force`.
- [x] **Report placements:** `decorate_status` events (placed with `from: storage | moved`, `invalidAttempt` with the reason, `stashed`, `moveCanceled`), the touched item, the item in hand with its rotation, placed items nearby (position, rotation, type, locked, quest-blocked, what it stands on).
- [ ] **The quest step** (`Quest_TCR_GAR_Place_Deco`, "Restore the Gardening Club"): not reached. `debug_story_skip_to {quest: "Restore the Gardening Club"}` (after "A Table of Friends", with the act-1 fellowship gate passed by `debug_fellowship {add: 2000}`) stalled twice: at Willow's Windfall Wood hand-in in "Restore the Foraging Club" (the cost choice takes wood from the backpack, which was full; handed in with `dialogue_give` once there was room), then at "The Bywater Clubs", whose hidden `TCR_Progression` step does not move when skipped while the Foraging Club's "Forage 3 things" is to be played. Once its tale is loaded `decorate_status` lists the step (`questSteps`, with its counter), and a garden bed placed from storage (`decorate_place`) is what it counts.
- Not tried: rotation snapping on (LB), an item with things on it stashed (`all`), `PlaceableBlockDecorationTillQuestsComplete` items, styling (pad X), duplicate (dpad right), placing through the camera's own aim without the override.

## 15. Shared meals

**How often:** occasional, and the story needs it. The game's quest-cost data (`QuestCostsDatabase`, listed by `shared_meal_status` as `questCosts`) has these shared-meal steps: "A Table of Friends" (`Quest_SAM_Send_Invite`, `Quest_SAM_Shared_Meal`: Nora and Fosco at Home), "A Written Invitation" (`Quest_AWI_Send_Invite`: Nora and Fosco), the Fishing Club (Old Noakes), "A Taste of Bywater" (`Quest_BSD_Shared_Meal`: Willow, Sandyman, Nora, Young Tom at the Three-Farthing Stone, 4 × The Bywater Dish), and meals with Nefi and Lily, Fosco and Nora, Nora and Orlo (the First Bywater Festival), and Orlo ("The Bywater Wolf").

**Have (2026-11-19):** `shared_meal_status` (`GET /shared-meal`), `shared_meal_invite` (`POST /shared-meal/invite`), `shared_meal_start` (`POST /shared-meal/start`), `shared_meal_place` (`POST /shared-meal/place`), `shared_meal_eat` (`POST /shared-meal/eat`), `shared_meal` (the meal's day in one job, `POST /shared-meal/run`); the job is polled with `GET /shared-meal/job` and stopped with `POST /shared-meal/stop`. Test aid: `debug_shared_meal` (`POST /debug/shared-meal {today | simulate}`). Code: `TOTS_Control/SharedMeal.cs` (`SharedMeals`, `SharedMealWatch`, `SharedMealJob`, built on `DecorateJobBase`).

**The game's rules** (from the code, `TotS/SharedMeals`, `TotS/Mail/LetterDesk*`):
- **Invite:** Use on the letter desk (in the home) opens the Mailbox state; its "Plan a Shared Meal" button shows once a venue is unlocked and refuses (a warning) while a meal is queued. The planner: the venue (pad down/up, A), the guests (A toggles a cell; the desk lists townsfolk met, available and with a craving; disgruntled ones cannot come; exactly the venue's seats), continue (pad Start, `SharedMeals/ConfirmAttendees`), the letter's "Send Invites" (it warns when the backpack and pantry hold fewer meals than guests). `QueueSharedMealForTomorrow` queues the meal; each screen has a first-time tutorial.
- **The day:** the date change activates the venue (its bell) and sends RSVP letters. A missed day cancels the meal and makes the guests disgruntled. Use on the bell opens a start prompt (pauses the game) whose Confirm is greyed when the venue's meal inventories hold fewer meals than guests ("Not enough meals in Backpack, Pantry for guests!"). Confirm fades into `SharedMealGameState`: guests warp to their chairs (seat i is the i-th guest; the player takes the last) and the table setting is decorate mode (mode SharedMeal) with only the Meals category.
- **Dishes:** a meal must land on the venue's `SharedMealTableCollider` ("Must be placed on a shared meal table", `SHAREDMEAL_MUSTBEPLACEDONTABLE`), one per guest. Who eats what is decided by distance (each meal goes to the guest nearest it), so each dish is aimed at its guest's plate (`ChairNPCPairs[i].MealArtPos`). The game predicts each guest's satisfaction (`Participant.MealItemOpinion`): a craved meal or flavour, else by quality (4+ Loved, 2+ Liked).
- **Eat:** Select (`SharedMeals/Start Meal`) on the Edit page with every guest served starts the cutscene; holding A (`UI/PickHold`) while the skip prompt shows skips it. The results screen gives each guest's satisfaction and friendship XP; A finishes the bars, then Continue ends the meal (the meals are eaten). The story's dialogue follows.

Evidence, from game starts on 2026-11-19 (same save). Test aids used: `debug_story_skip_to {quest: "A Table of Friends"}` (from "Finding Your Feet", 58 s), `debug_give` meals into the Pantry (Cream of Mushroom Soup, Hearty Vegetable Pie, Very Good Fish Cakes at quality 3, later a quality-4 Raspberry and Rhubarb Cake), `debug_next_day`, `debug_shared_meal {today: true}` once.

| Step | Tool | Result |
|---|---|---|
| "Prepare two meals for Nora and Fosco" | `debug_give` 3 meals | the step moved to "Use your Writing Desk at home to invite Nora and Fosco to a shared meal" |
| Invite | `shared_meal_invite` (no guests: the quest's) | walked to the desk, Use, "Plan a Shared Meal", venue Home (the only one, 2 seats), Fosco and Nora picked; the first-time tutorials on each screen broke the job's timing at the letter, which was sent with `modal_advance` + `ui_click "Send Invites"`. Queued: Home, 05th Summer, Fosco and Nora; the quest: "Wait until the next day". Fixed (tutorials cleared between screens), then a second invite ran alone: below |
| Next day | `debug_next_day` | 05th Summer; the bell ready; the quest: "Begin the shared meal" |
| The day, one call | `shared_meal` | bell, Use, the start prompt, Confirm, guests seated (2.8 s); Cream of Mushroom Soup on Fosco's plate, Hearty Vegetable Pie on Nora's (Meals category, aimed at each plate, `SharedMealTableCollider`, nearest seat = the guest, predicted Liked); Start Meal (Select); the cutscene skipped 4.4 s in (held A); results; Continue. 17 s in all. Fosco: Liked, +40 XP (friendship level 2); Nora: Liked, +50 XP (level 3). "Begin the shared meal" completed; Nora and Fosco's dialogue; the story moved to "Use Nora's key in the writing desk" |
| Same day, replayed from the autosave | `shared_meal {dishes: [Very Good Fish Cakes, Cream of Mushroom Soup]}` | the given dishes on the guests' plates; the game's pick handler threw after unstashing the last fish cakes (handled), all else as above |
| Second invite | `shared_meal_invite {guests: [Lily Cotton, Young Tom Cotton]}` | (after the desk-key step, which takes over the desk until done) desk, planner, venue (A), both guests (A), continue (pad Start), the letter's warning (fewer meals than guests), Send Invites, desk closed with B; 12.8 s; queued for 06th Summer |
| Refusals | `shared_meal_start` the day before | "the meal is on 06th Summer 1390, not today" |
| | `shared_meal_invite` with a meal queued | "a shared meal is queued already (Home on 06th Summer 1390, with Lily Cotton, Young Tom Cotton)" |
| | `shared_meal_start` with 1 meal for 2 guests (after `debug_shared_meal {today: true}`) | the game's prompt: "Not enough meals in Backpack, Pantry for guests!", Confirm greyed; the prompt cancelled |
| | a dish aimed at the floor (`decorate_place`/`decorate_pick` during the meal) | the game: "Must be placed on a shared meal table" (`SHAREDMEAL_MUSTBEPLACEDONTABLE`), its refused-placement event |
| Second meal | `shared_meal_start`, `shared_meal_place`, `shared_meal_eat` | Lily: Raspberry and Rhubarb Cake (quality 4, the default choice: predicted Loved) → Loved, +75 XP (level 3); Young Tom: Very Good Fish Cakes → Liked, +40 XP (level 2) |

- [x] **Flow:** invite (desk, venue, guests, letter), the day (bell, prompt), dishes, cutscene, results, as a player through the virtual pad and the screens' own buttons; one job per step or `shared_meal` for the day.
- [x] **Dish placement:** the decorate aim override (§14) at each guest's plate; the game's verdict and the seat each dish lands nearest are reported.
- [x] **Reports:** guests (cravings), seats (chair, plate, who sits), dishes (predicted and actual satisfaction), results (XP, friendship level), the quest-cost entries, the meal events (queued, mealPlaced, complete, ended).
- [ ] Not tried: a venue other than Home (the Three-Farthing Stone and others are later unlocks), a missed meal (disgruntled guests), `debug_shared_meal {simulate}`, watching the whole cutscene (`skip: false`), the guest list screen (RB), a meal with a craved dish, more guests than two.
- Gotchas: the first-time tutorials open over each planner screen and the decorate screens (the jobs press through them); during "Use Nora's key in the writing desk" the desk's own Use is replaced by the quest's; the game's start-prompt Confirm handler and the storage cell's pick handler can throw after doing their work (the jobs note it and go on).

## 16. Saves and test runs

**How often:** every test run. Not needed to finish the game, but **do this before the first long run.**

**Have (2026-11-17):** `save_backup`, `save_backups` (list and verify), `save_restore`, `save_discard_new`, `save_checkpoint` and `save_load`, plus `GET /saves`, `POST /saves/save` and `POST /saves/load`. README "Saves" has the routes and the Steam Auto-Cloud procedure.

What the game code says (PC, `SaveFileSystemWin32`):
- Each save is `Saves\<display name>.tots`. A save never overwrites a file: a name that exists gets `_1`, `_2`...
- **Continue loads the newest save by its internal timestamp** (`FrontEndMainMenuPage.OnContinue` takes the first of `GetFiles()`). So any new save, autosave or checkpoint, becomes what Continue loads; "protect the Continue slot" means "remove the saves the run wrote".
- After every save, autosaves beyond the newest five are deleted (`RotateAutoSaves`), so a run can also delete the player's old autosaves.
- `UserPrefs.dat` (beside `Saves\`) holds the last-used save's name and the game's options; backups include it.
- `TotsGameStates.SaveGame(slot)` with slot 1-3 only prefixes the name with `[Slot n]`; PC has no real slots.

Evidence, on the "MrPlayer Tunnelly 04th Summer" save:
- **Backups:** 17 files, 6.1 MB, verified after copying.
  - After every run the folder was compared with the backup: 17/17 identical after five Noakes runs. Getting the rod, the tutorials and fishing are not save points.
- **Checkpoint:** `save_checkpoint {slot: 1}` reused the matching backup and wrote "[Slot 1]MrPlayer Tunnelly 04th Summer 1390, 11_00 AM" (478 KB) at Old Ruby's Pond. `continueLoads` then named it.
- **`save_load` from the world:**
  - To the original save: 11.6 s, player back at the save's start.
  - To the checkpoint: quest step "Ask Farmer Cotton", tutorials skipped.
  - `{host: true}`: through the Load Game button, 12.6 s, and the Multiplayer mod hosted room E9E4B322.
- **Steam Auto-Cloud undid a plain restore.** `save_restore` with the game closed removed the checkpoint and verified 17/17. At the next launch Steam downloaded the checkpoint again, and Continue loaded it. The restored older `UserPrefs.dat` stayed.
- **Steam-safe rollback works.** `save_discard_new` with the game running deleted the checkpoint (after a "pre-discard" backup). After `game_quit` and a relaunch, the folder matched the backup 17/17 and Continue loaded the original save.

Notes:
- **The game cannot see backup folders.** A game launched from the `tots` MCP server could not see folders created under `%LOCALAPPDATA%` (`TOTS_MCP`, or a test folder made outside Claude's sandbox), though it lists the rest of that folder and the scratchpad. Probably the sandbox the game inherits.
  - So `POST /saves/save` takes the backup's checksums in the request (`expect`) instead of reading its `manifest.json`.
  - Files the bridge writes into the game's own folders are real: the backups' copies and restores were checked from outside the sandbox.
- With ModdingTools' Auto Continue Save on, `menu_load_save` still fails at boot (409), but `save_load` works: Auto Continue only acts on the first main menu.
- **Autosave rotation** (2026-11-18, §9): three nights wrote three autosaves, and the game deleted three old autosaves to keep five. The recipe still rolls this back: `save_discard_new` removes the new ones, and `save_restore` (game closed) puts the rotated ones back. Steam deletes the rotated ones from the cloud at the exit after the run, then uploads the restored copies at the exit after the next run. So the cloud is only whole again after one more launch and quit with Steam online.
- **Steam offline:** when the Steam client cannot log on (2026-11-18 12:02, "Service Unavailable"), `TotS.exe` exits at once and asks Steam to start it, Steam does not, and `game_quickstart` fails with "the control server never answered". Steam's `logs\connection_log.txt` shows it. The exit sync then also fails (`cloud_log.txt`: "Failed sync ... login=false"), and the launch request leaves **a Steam dialog open on the desktop** (`console_log.txt`: "LaunchApp waiting for user response to SynchronizingCloud "syncfailed""). Until someone answers it in Steam, every later launch is ignored, even after Steam is back online (seen 12:31-12:41; launches worked again at 12:45, once the dialog was answered).

- [x] **Protect the player's save:** `save_backup` / `save_restore` with SHA-256 manifests. The restore refuses while the game runs and takes a "pre-restore" backup first; `save_discard_new` is the Steam-safe half (see README).
- [x] **Checkpoints:** `save_checkpoint` (only when `canManualSave`; it backs up first if no backup matches the folder) and `save_load {name|index, host}` from the world or the main menu.
- [ ] **Name checkpoints:** the game names saves "<player> <date>", and `[Slot n]` is the only label. A labelled save would need `SaveGameManager.SaveGame(name, Manual)` inside the game's `SaveGameState`.

## 17. Debug tools (test aids)

**How often:** every test that needs a later part of the game. The test save is early in the story: no money to speak of, no tools but the rod, two kitchen stations, the home's rooms locked, Fishing Club level 1.

**Have (2026-11-18):** `GET /debug` / `debug_list` lists every test aid with its routes, its bridge tool and what it changes; every bridge tool is `debug_*` (plus `player_warp` and the save tools). Code: `TOTS_Control/Debug.cs` (`DebugAids`) and `Story.cs` (`StoryMap`, `StorySkipJob`). Each aid calls what the game's own debug panels call (`Decompiled/Assembly-CSharp/TotS/UI/*DebugPanel.cs`):

| Tool | Route | Game call (panel) | Changes |
|---|---|---|---|
| `debug_time` | `POST /time/set`, `/time/speed`, `/debug/season`, `/debug/weather` | `OverrideTimeWithoutSleepSequence`, `GameHourDurationInRealTimeSeconds`, `OverrideEnableTiming`, `SetSeasonOverride`, `SetWeatherConditionOverride` (DateTimeDebugPanel) | the clock: save; speed, season, weather: this session |
| `debug_next_day` | `POST /time/next-day {days}` or `{season, day}` | `DoDayTransition("Debug", date)` (DateTimeDebugPanel) | save (autosaves) |
| `debug_items`, `debug_give`, `debug_remove`, `debug_money` | `GET /debug/items`, `POST /debug/items/give`, `/remove`, `/debug/money` | `ItemManager.CreateItem`, `Inventory.Add`, quality and flavour aspects; `AddCurrency` / `SubtractCurrency` (InventoryDebugPanel) | save |
| `debug_unlocks`, `debug_unlock` | `GET /debug/unlocks`, `POST /debug/unlock` | `UnlockManager.NotifyUnlockRequest` (ToolsDebugPanel, MiscDebugPanel), `DecorationAreaManager.UnlockArea` (HomeProgressionDebugPanel), recipe items into Recipes (InventoryDebugPanel) | save |
| `debug_progress`, `debug_relationship`, `debug_fellowship`, `debug_club` | `GET /debug/progress`, `POST /debug/relationship`, `/fellowship`, `/club` | `RelationshipData.SetLevel / SetXp`, `SetVillagePoints / AddVillagePoints` (RelationshipDebugPanel); `LevelingHandler.SetLevel / SetXp` (ClubDebugPanel) | save |
| `debug_garden` | `POST /debug/garden` | the beds' `Saturate`, `GrowthMedium.AddWater`, `GrowOneDay` (GardeningDebugPanel) | save |
| `debug_story`, `debug_story_skip_to` | `GET /debug/story`, `POST` and `GET /debug/story/skip-to` | `QuestManager.SkipQuest` on the tracked step, repeated (QuestDebugPanel's "simulate") | save |
| `debug_quest_skip`, `debug_tutorials_skip`, `debug_fish`, `debug_reward_queue` | `/quests/skip`, `/tutorials/skip`, `/fishing/debug-fish`, `/rewards/queue` | as before (§2, §6, §12, §5) | save; the fish: this session |
| `player_warp {place}` | `POST /player/warp {place}` | `NavMeshUtils.GetTeleportToPosition` by the `MapLocation`, `WarpActivePlayer` (QuestDebugPanel's teleport) | the position |
| `debug_mail_list`, `debug_mail` | `GET`, `POST /debug/mail` | `MailManager.QueueGenericMail` (InventoryDebugPanel), `QueueRewardMail` with the giver's overflow letter (as `RewardDeliveryGameState`), `DeliverAllQueuedMail` (§10) | save |
| `debug_cutscene_play` | `POST /cutscene/play` | `QuestCutSceneGameState.PlayDirector` with a loaded quest cutscene's timeline (its quest untouched; `allowSkip`), or `CutsceneManager.PlayCutscene` by name (§13) | session |

What the game code says:
- **Unlock keys** come from: the tool upgrades (`InventoryManager.ToolUpgrades`: the watering cans, rods, lantern, shovel), the kitchen stations (`CookingStationConfig.StationUnlockKey`), the home's rooms (`House_UnlockArea_01`-`05`, `DecorationAreaManager`), the garden areas (`GardenAreaUnlockController`), shared-meal places, map places (`MapLocation.UnlockID`), `Unlockable` objects in the loaded scenes (`Unlock_Chickens`, `Unlock_The_Swan`) and the rewards database's unlock keys (MiscDebugPanel's dropdown). Recipes are items in the Recipes inventory.
- **An unlock request for an object not loaded** is kept by `UnlockManager` (`m_UnprocessedUnlockRequests`, saved) and applied when the object is enabled.
- **Season and weather overrides are not saved** (`m_OverridenSeason`, `WeatherController.m_HasWeatherOverride`). The weather override outlasts a night; the season comes back from the date.
- **Clubs:** levels need 0, 150, 450, 1,500 and 3,000 XP (max level 5). `ClubManager.SetXP` ignores its argument (it sets `m_XPToGive`), so the aid calls the `LevelingHandler` as ClubDebugPanel does. Until the clubs feature is unlocked (`IsFeatureUnlocked`, false on this save) the game awards no club XP; the aid sets it anyway.
- **Fellowship:** act 1 ends at 135 village points, act 2 at 235, act 3 at 360 (`RelationshipManager` act gates), once the gate's quest is complete too.
- **The story's order.** The main tales are siblings in one Articy flow container (`FFr_DF017612`, 48 children), chained by output pins and started by hubs, dialogues and conditions, with a "The Bywater Village Campaign" fragment between most of them. A walk of the flow does not give the story's order; their places on the Articy canvas do (top to bottom), so `debug_story` sorts by canvas position. "A Written Invitation" is a side branch: skipping "Finding Your Feet" went to "A Table of Friends" and left it Idle.
- **Garden:** `GardenManager.WaterAllPlantsToSaturation` throws while nothing is planted (its list is still null); the aid does the same per bed without it.

Evidence, from five game starts on 2026-11-18 (Continue on the "MrPlayer Tunnelly 04th Summer" save, Multiplayer mod hosting on Steam; bridge tools from a scratch build over stdio):
- **`GET /debug`** lists 25 aids, each with its tool, routes and "save", "session" or "nothing".
- **Items and money:** `debug_give {item: Carrot, count: 3, quality: 3}` added 3 to the Backpack (7 → 8 of 10 stacks; `/inventory` showed them). `debug_remove` took 2 away, then all the Oil. `debug_money {set: 5000}`: 220 → 5000; `{add: -1234}` from 290 stopped at 0. `debug_items` searches 2,278 item types; a meal and its recipe share a name ("Ripened Raspberry Jam"), so `kind: recipe` or "... Recipe" picks the recipe (the first try, through a bridge that did not pass `kind` on, gave the jam).
- **Unlocks:** the watering can (`Unlock_Watering_Can_Level_1`: the Tools inventory went from 0 to 1 item), the saucepan (`Stir`), `House_UnlockArea_02`, garden area 2 and a recipe, each locked → unlocked. 10 tools, 6 stations, 122 recipes, 5 rooms, 5 garden areas, 7 shared-meal places, 68 map places, 2 objects and 65 reward keys are listed.
  - **Chickens:** `Unlock_Chickens` from the orchard queued the request (the trough was not loaded: unlocked stayed false). At home it unlocked at once: the trough's collider came on, the game's own "Chicken Coop Unlocked" tutorial (3 pages) opened, `modal_advance` closed it, and `storage_open {name: ChickenTrough}` opened "Chicken Trough (0/4)" (screenshot). The gathering session could not use the trough (§5).
- **Clock:** `debug_time {hour: 20, minute: 30, weather: Rainy, realSecondsPerGameHour: 30}` in one call: 9:53 AM → 8:30 PM, Evening, rain. `debug_season Winter` turned the village white (screenshot) while the date stayed 04th Summer; `off` brought Summer back.
- **Dates:** `debug_next_day {season: Autumn, day: 1}` ran the debug night to **01st Autumn 1390, 6:00 AM**: the day summary ("New Recipes Discovered: 4"), "The time has come for a new season!" (screenshot), an autosave. The weather override (rain) was still on after the night.
- **Progress:** `debug_relationship {npc: Old_Noakes, level: 4, met: true}`: level 1 → 4 (XP 0 → 90), met; `{npc: "Lily Cotton", addXp: 200}`: level 1 → 5. `debug_fellowship {villagePoints: 120}`: 31 → 120, act 1 at 89%; `{add: 20}` 46 → 66. `debug_club {club: fishing, level: 3}`: level 1 → 3 (XP 600); `{club: cooking, xp: 500}`: level 2.
- **Garden:** nothing is planted on this save: `{water: true}` found no plants (the game's own call threw: fixed); `{beds: true}` watered 6 beds.
- **Warps:** all 337 map places are registered wherever the player is, the far ones too. `player_warp {place: "Day Dreamer's Orchard"}` (165 m) landed at (-141.75, 11.15, 35.63) (screenshot); `{place: Home}` landed inside the home, 6 m from the chopping board; `{place: "Three-Farthing Stone"}` worked too.
- **Story list:** `debug_story`: 32 main tales in order, "A Warm Welcome" and "The Green Dragon" Complete, "Finding Your Feet" Active, then "A Written Invitation", "A Table of Friends", "The Bywater Village Campaign", "A Big Village Meeting", "The Bywater Clubs" (with its five club tales), "The Bywater Wolf", "A Taste of Bywater", "The Assessor", "Orlo's Big Moment", "The Grey Wanderer", "Orlo's Even Bigger Moment", "The First Bywater Festival", "The Best of Villages".
- **Skip-to:** `debug_story_skip_to {quest: "A Table of Friends"}` from the save's start: 5 skips in 57 s (Old Noakes, Farmer Cotton, Delphinium, Willow, Lily). On the way it continued 20 dialogue lines, pressed the rod and watering-can tutorials, closed the tool wheel the rod tutorial had opened, and cancelled Lily's reward trashing screen (the backpack was full; the reward stayed unclaimed: Crispy Fish Pie recipe and Flour). "A Table of Friends" became Active: "Prepare two meals for Nora and Fosco" (the shared-meal tale, §15).
  - Fixed while testing: the tool wheel (state `ToolWheel`) holds the quests up; the reward states are `RewardRoot` / `RewardItemTrashing`, not `Reward`; a hidden bookkeeping step (`MTV_Progression`) is only skipped when no real step follows within 4 s.
- **Reaching what earlier sessions could not:** stir in `cook` (§7), the chicken trough (§5), and the story past "Finding Your Feet".
- **Renamed tools** (`debug_quest_skip`, `debug_tutorials_skip`, `debug_fish`, `debug_reward_queue`) answered through the bridge as before.
- Saves: backup `20261118-144539-before-debug-tools`. The Autumn night wrote one autosave and rotated one old autosave out; `save_discard_new`, `game_quit`, `save_restore` put it back, and one more launch and quit let Steam re-upload it (`cloud_log.txt`). The folder is 17/17 identical to the backup.

- [x] **List every aid** (`GET /debug`, `debug_list`); every route description and tool description says what it changes.
- [x] **Time of day, date, season, weather, clock speed.**
- [x] **Items by name and count into any inventory, removal, money.**
- [x] **Unlocks:** tools, stations, recipes, rooms, garden areas, shared-meal and map places, chickens and other unlockables.
- [x] **Story:** the main tales in order with their state; skip forward to a named tale with a safety limit.
- [x] **Friendship, fellowship, club levels.**
- [x] **Warp to a named place.**
- [x] **Where dialogue asks for items** (2026-11-18): `debug_handins` (`GET /debug/handins`) and the rewards database `debug_rewards` (`GET /debug/rewards`); `debug_reward_queue {choice: true}` (§3, §6).
- [x] **Act gates** (2026-11-18, §3): skip-to "Restore the Foraging Club" stopped at the act 1 gate ("Increase your Fellowship to become a Local"); `debug_fellowship {villagePoints: 140}`, then skip-to went through "A Big Village Meeting" and "The Bywater Clubs" (9 skips, 242 s). It also stopped at two steps a skip cannot do: meals in the backpack ("Prepare two meals for Nora and Fosco": `debug_give`) and Use on a quest interactable ("Use Nora's key in the writing desk"). It skipped the step "Wait until the next day"; no save was written.
- [ ] **Not tested:** `debug_garden {grow}` (nothing planted on this save), `debug_unlock {all: true}`, decorating with an unlocked room (§14), trades at a higher friendship (§3).

- **Skip-to limits seen 2026-11-19 (§14):** `debug_story_skip_to` stalls at a dialogue hand-in it cannot answer (Willow's Windfall Wood in "Restore the Foraging Club": the cost choice only offers backpack items) and, while it waits there, the game drops to about 3 fps (58 fps again once the job is stopped); it also skips "The Bywater Clubs"' hidden `TCR_Progression` step without effect while a club's own step ("Forage 3 things") waits to be played.

## 18. Extensions: other mods' tools

**How often:** every multiplayer test, and whenever another mod wants its features driven by an agent.

**Have (2026-11-19):** a registration API for other BepInEx plugins and dynamic tools in the bridge (README "Extending"). Code: `TOTS_Control/ModTools.cs`, the prefix route in `Router.cs`, `TOTS_McpBridge/ModTools.cs`; the first user is the Multiplayer mod (`TOTS_Multiplayer/ControlTools.cs`, its `docs/systems/13-control-tools.md`).
- **Registration by convention.** A plugin class declares `RegisterControlTools(Action<IDictionary<string, object>> addTool)`; TOTS_Control finds it through `Chainloader.PluginInfos` (at `Start`, then every 2 s) and calls it once on the main thread. Each tool: `name`, `description`, `handler` (`Func<string, string>` or `Func<string, Task<string>>`, JSON in and out), `inputSchema`, `readOnly`. BCL types only, so the mod needs no reference and runs without TOTS_Control; chosen over a contract assembly, which every mod would have to ship and fence off.
- **Routes.** `GET /mods` from an immutable snapshot on the HTTP thread; `POST /mods/{mod}/{tool}` (and `GET` for read-only tools) on the main thread. Exceptions map to 400 / 409 / 504 / 500; bad registrations are listed as `problems`.
- **Bridge.** `tools/list` adds the mods' tools while the game runs; `tools.listChanged` is declared and `notifications/tools/list_changed` sent when the set differs from what the client last listed (5 s poll; no probe at all while no game process runs). `mod_list` and `mod_call {tool, args}` always work.
- **Multiplayer.** The bridge's own `multiplayer_status` was removed: the mod's `multiplayer_status` replaces it under the same name, and `/state` / `/multiplayer` use it when it is registered (else the old reflection read). Its other tools: `multiplayer_host`, `_join`, `_leave`, `_configure`, `_bot_spawn`, `_bot_remove`.

Evidence, from two game starts on 2026-11-19 (Multiplayer mod on Photon, its `Transport` set from Steam to Photon for the run and back after; the bridge built into a scratch folder and driven over stdio):
- **The bridge picking the tools up.** `tools/list` before the game: 145 tools. `game_launch` answered at 8.8 s; `notifications/tools/list_changed` came at 13.8 s; `tools/list` then had 152 (`mod_list`, `mod_call` and the Multiplayer mod's seven, `multiplayer_status` marked `readOnlyHint`). With no game running, `mod_call` and an unknown tool say the game is not running.
- **Registration.** The log: `Mod tools: Multiplayer 0.1.0 added 7 under /mods/multiplayer/`. `mod_list` showed the mod (version, 7 tools, no problems) and each tool's route, methods and schema.
- **Status.** `multiplayer_status` showed the room `E9E4B322` hosted on Continue (ModdingTools' Auto Continue Save), the local player and `Bot_1` with user and actor ids, the bot's state, and its hobbit's position; `game_status` showed the same in its `multiplayer` part (`source: multiplayer_status`).
- **Room and bots.** `multiplayer_bot_remove {name: Bot_1}` (0.3 s; the hobbit gone), `multiplayer_leave`, `multiplayer_host {room: MCPT1119A}` from inside the world (`localIsHost: true`), `multiplayer_configure {playerName: AgentHost}` (the player list showed the new name), `multiplayer_bot_spawn` (`Bot_2` joined in 3 s, its hobbit in the world 5 s later), `multiplayer_leave`, `multiplayer_bot_remove`.
- **Refusals and errors.** Join inside a world: 409; host while in a room: 409; `mod_call` with `maxPlayers: 999`: 400; GET on `/mods/multiplayer/host`: 405; `/mods/multiplayer/nope`: 404; a forced join of a room nobody hosts: 409 "Game does not exist".
- **A mod defect found and fixed:** leaving the room in-world left the bot's hobbit standing (nothing re-checked hobbits on leaving). Fixed in the Multiplayer mod the same day; on the second start the hobbit went with the leave.
- Saves: backup `20261119-014757-before-mod-tools`; no save was written; the folder is 17/17 identical to the backup after the run.

- [x] **Registration API** with a soft dependency (BCL convention), main-thread handlers, errors as clean responses.
- [x] **`GET /mods`** for the bridge; prefix route `/mods/{mod}/{tool}`.
- [x] **Dynamic tools in the bridge**, `tools.listChanged` and the notification, `mod_list` / `mod_call`.
- [x] **The Multiplayer mod's tools:** status, host, join, leave, configure, bot spawn and removal.
- [x] **A successful join**, 2026-11-19 (two copies of the game, below).
- [ ] **Not tested:** the Steam transport, a mod whose registration has problems or whose handler throws an unexpected exception (only the code paths are there), a client other than the stdio test driver reacting to `list_changed`.

## Two copies of the game (TOTS_Multiplayer backlog H-01)

Done 2026-11-19: `game_launch {instance: 2}` (creates or refreshes `BepInEx_P2`, starts the copy with Steam's launch environment and `--doorstop-target-assembly`), per-instance process tracking by command line, `instance` on `game_quickstart`, `game_quit`, `read_log`, `game_status`, `game_wait`, `game_api`, `mod_call`, and `game_transport` for the Photon switch and back. README "Two copies of the game".

Evidence (one run, the bridge driven over stdio from a test driver): from no game running, `game_transport {transport: Photon, bot: false}`, `game_quickstart` (instance 1 hosted `E9E4B322`, 39 s), `game_launch {instance: 2}` (config refreshed, pid 47780 from the start, server up in 2.2 s), `game_quickstart {join_multiplayer: true}` on the selected instance 2 (in the world after 56 s, the 484,852-byte world from the host); `multiplayer_status` on each listed both players; `game_quit` on instance 2 said it quit and that instance 1 still ran; `read_log` on instance 2 showed the join; `game_quit {instance: 1}` reported exit code 0; `game_transport {restore: true}` left the config byte-identical; saves 17/17.

- [ ] **Not tested:** creating `BepInEx_P2` from nothing in the real game folder (it existed; junction creation and config edits were checked in a scratch folder), starting instance 1 while instance 2 runs (the Steam-environment path for instance 1), `arguments`, an instance 3, `TOTS_CONTROL_PORT` in the launch environment (added after the run).

---

## Where to start

1. ~~**§0 input:** prototype the virtual gamepad.~~ Done (2026-11-17): holds, releases, sticks and callbacks all work through it. Try it on each activity as it comes up.
2. ~~**§2 quests and §5 inventory (read-only).**~~ Done (2026-11-17): `quest_status`, `quest_wait` and `inventory`, checked against the HUD, the tales log and the backpack screen.
3. ~~**§6 modals and §16 saves.**~~ Done (2026-11-17): `modal_status` / `modal_advance` got past the rod, tool-wheel and first-hook tutorials; `tutorials_skip` turns them off (stored in the save). Saves can be backed up, checkpointed, loaded from the world and rolled back, Steam Cloud included. Still open: reward choices (never reached) and gift item picks (§5, §6). Unattended run recipe: `save_backup` → play (with `modal_advance` between steps, or `tutorials_skip`) → `save_discard_new` → `game_quit` → `save_restore`.
4. ~~**§1 walk to a quest target.**~~ Done (2026-11-18): `player_walk_to_objective` and `player_interact_with` played the story's first three objectives (Old Noakes, Farmer Cotton, Delphinium at 146 m) with dialogue tools in between; long walks follow the road graph. The player's home turned out to be open on foot (§9, §5).
5. ~~**§7 cooking and §5 grid picks.**~~ Done (2026-11-18): `cook` made Very Good Fish Cakes end to end, meeting the texture target (quality 3), with chop, frying pan, pickling jar and assembly played on the pad. `grid_list` / `grid_pick` read and pick cells on the cooking screens and the backpack. `quest_skip` moved the story on by one step. Still open: stir (no recipe offered a saucepan or mortar), the first-time cooking tutorial, and grid picks on gifts and shops (storage and rewards: item 8).
6. ~~**§9 sleeping and the day cycle.**~~ Done (2026-11-18): `sleep` went from the bed to the next morning (21 s, day summary confirmed, autosave), followed a pass-out at midnight to 9 AM, and `time_next_day` / `time_set` / `time_speed` move time for tests. `game_wait` waits on any game state. Every night autosaves: back up first and roll back after (item 3).
7. ~~**§12 fishing.**~~ Done (2026-11-18): `fish_catch` caught Old Noakes' three fish from the rod tutorial onwards (quest 1/3, 2/3, done), one cast each. It walked to the bank, fished a second location, released, and stopped on a full backpack. The in-game reeling autopilot held 60 fps and landed a forced Pike and Big Beastie. Harder fish need Fishing Club level 2-3 in normal play (`fishing_fish` says why). Still open: junk items, rod upgrades, rain and night.
8. ~~**§4 gathering and §5 storage, full backpack.**~~ Done (2026-11-18): `world_forageables` lists what can be picked and why the rest cannot (out of season, not grown this refresh, switched off, no room); a bare blackberry bush was a random-activation spawner that grew none this refresh. `gather` picked Hedge Mustard, Sperage, Hops and Pepperwort by name and count, and stopped on a full backpack, whose in-game prompt the approach job reports. `storage_open` / `storage_move` / `storage_close` moved items both ways through the pantry's own screen (quantity picker, categories); a story look-at prompt in front of the pantry has to be used once first. `backpack_choose` answered the reward trashing screen (confirm and cancel) and the fishing swap. Still open: a reward item choice (none on this save), a tool-gated forageable, the chicken trough (not unlocked).
9. ~~**§17 debug tools.**~~ Done (2026-11-18): `debug_list` lists every test aid; `debug_give`, `debug_money`, `debug_unlock`, `debug_time`, `debug_next_day`, `debug_relationship`, `debug_fellowship`, `debug_club`, `debug_garden` and `player_warp {place}` set a test up in seconds, and `debug_story_skip_to` skipped the story from the save's start to "A Table of Friends" in 57 s. With them, stir was played in `cook` (a saucepan jam) and the chicken trough opened. The old test aids are now `debug_*` (see the top of this file).
10. ~~**§3 dialogue hand-ins and §6 reward choices.**~~ Done (2026-11-18): `dialogue_give` gave Willow 3 Windfall Wood in "Restore the Foraging Club" (the quest moved to "Return to Nora"); `dialogue_trade` traded wood for Hazelnut and Walnut; `dialogue_cancel` gave picks back and left trading. `dialogue_status` reports the hand-in screens, blank steps and the exit response, and `dialogue_leave` takes it. No reward in the game's data offers a choice of item: with `debug_reward_queue {choice: true}` the choice opened but the game's panel stayed empty (no item stage), so `modal_advance {choose}` and `backpack_choose` complete or cancel it through the game state. `debug_handins` lists where the story asks for items. Still open: category and meal costs, a restart on cancel.
11. ~~**§13 cutscenes and §10 mail.**~~ Done (2026-11-18): `/state` and `cutscene_status` say what cutscene plays and whether it can be skipped; `cutscene_wait` and `game_wait cutscene_done` wait it out, and the walk, approach, gather and skip-to jobs and `modal_advance` wait through it instead of failing (the old autopilot walked the hobbit through one). `cutscene_skip` holds A on the pad while the prompt shows (it skipped a quest cutscene and the intro scene in 1.5-2 s), then falls back to the game's cancel. No quest cutscene in the game lets the player skip, the night's scenes have no skip, and the credits' hold looks miswired in the game. `mail_check` walked to the mailbox, read the letters, claimed a mailed reward once the backpack had room, and closed it with B. Test aids: `debug_mail`, `debug_cutscene_play`. Still open: a quest timeline, the credits, a quest step that waits for a letter.
12. ~~**§8 gardening and §11 shops.**~~ Done (2026-11-19): `garden_plant` planted lettuces through the Seed Bag tab and decorate mode with the new aim override (§14 can reuse it), `garden_water` watered beds by holding Use and refilled the can at the pond, and after two days (`debug_next_day`, watering in between) `garden_harvest` picked two Lettuce, which `shop_sell` sold to Willow. `shop_buy` bought furniture from Willow and seeds from Farmer Cotton. The game's refusals (out of season, outside the garden, not on soil, too close, can't afford, nobody at work) are reported in its own words. Still open: real `sleep` nights between garden days, rain watering beds, a full backpack at harvest, plants that regrow.
13. ~~**§14 decorating and §15 shared meals.**~~ Done (2026-11-19): `decorate_place` took furniture and decorations out of storage through its own screen, turned them with the triggers and placed them in the garden, on a table and on the home's walls; `decorate_move`, `decorate_stash` and `decorate_cancel` moved, put away and put back placed items; refused spots came back in the game's words ("Cannot intersect another object", "Must be placed on a wall", "The angle is too steep"). "A Table of Friends" was played through its shared meal: `shared_meal_invite` at the letter desk, the next day `shared_meal` rang the bell, set a dish on each guest's plate, started the meal, skipped the cutscene and read the results (Fosco and Nora "Liked", +40 and +50 XP), and the story moved on. Still open: the garden-bed placement step in "Restore the Gardening Club" (the story skip does not reach it), other venues, a missed meal, rotation snapping.
14. **Then by the table** and the gaps noted in each section.

`debug_story_skip_to` (§17) lets tests reach a later point in the story without playing everything before it; `debug_story` lists the targets.
