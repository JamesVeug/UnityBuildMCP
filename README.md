# ATS_MCP

Lets Claude Code (or any MCP client, or `curl`) drive *Against the Storm*: launch it with the mod manager's profile, get from the main menu to the world map or the settlement in progress, read the settlement's state, set the game speed, click UI buttons, take screenshots and read the log. Built for testing the Against the Storm multiplayer mod without a person at the keyboard. It is a port of TOTS_MCP's core; [TODO.md](TODO.md) lists what has been seen working and [BACKLOG.md](BACKLOG.md) what it still needs, in order.

Two projects:

| Project | Runs | Role |
|---|---|---|
| `ATS_Control` | Inside the game (BepInEx 5 plugin, net48) | Serves a JSON API on `http://127.0.0.1:8775/`. Loopback only. |
| `ATS_McpBridge` | Outside the game (net9.0 console app) | A stdio MCP server that wraps the API as tools, and also launches and quits the game and reads `BepInEx\LogOutput.log`. No package dependencies. |

The plugin depends on no other mod. Other mods add tools of their own without referencing it (see [Extending](#extending-tools-from-other-mods)).

## Paths

The mods are not in the game folder: a mod manager keeps them in a profile folder and starts the game with Doorstop pointed at it. So there are two paths.

| | Build property | Bridge environment variable | Default |
|---|---|---|---|
| The game folder | `ATSPath` | `ATS_PATH` | `C:\Program Files (x86)\Steam\steamapps\common\Against the Storm` |
| The profile folder (holds `BepInEx`) | `ATSProfilePath` | `ATS_PROFILE_PATH` | `%AppData%\Thunderstore Mod Manager\DataFolder\AgainstTheStorm\profiles\Default` |

Set the build properties in a `Directory.Path.props` beside `Directory.Build.props` (git-ignored). The bridge also reads `ATS_CONTROL_PORT` (default 8775).

## Build

```
dotnet build ATS_MCP.slnx -c Release                                          # both projects
dotnet build ATS_Control\ATS_Control.csproj -c Release -p:DeployToGame=true   # also copy the plugin into the profile's BepInEx\plugins\ATS_Control\
```

Deploying with the game running only takes effect at the next start. The bridge's DLL is loaded by every open Claude Code session; the build moves the locked file aside (`MoveLockedOutputAside`), so it works while sessions run, and sessions started afterwards get the new bridge.

## Use from Claude Code

```
claude mcp add ats -- dotnet C:\GitProjects\ATS_MCP\ATS_McpBridge\bin\Release\net9.0\ATS_McpBridge.dll
```

or the same in a project's `.mcp.json` (this repository has one). Without an MCP client (a Claude Code session opened in another repository, or a shell), `scripts/mcp.sh <tool> '<json>'` calls one tool, and `source scripts/dev.sh` gives the helpers for developing and checking the harness on a second copy of the game (`CLAUDE.md`, Testing a change).

### Tools

| Tool | Does |
|---|---|
| `game_quickstart` | Launch if needed, wait for the main menu, switch to the test profile (`profile` names one, made if missing; `test_profile: false` stays on the player's), close the menu's popups, press Continue, wait for the settlement in progress or the world map. `stay_in_menu` stops at the menu. |
| `game_launch`, `game_quit` | Start a copy of the game as the mod manager does (Doorstop pointed at the profile's BepInEx, Steam's launch environment) and select it; quit one cleanly, or kill it with `force`. Both take `instance`; an instance of 2 or more takes `exclude_plugins` and `only_plugins`. A clean quit first makes the player's profile the one the game opens next. |
| `game_status` | The instances, and the selected one's phase (Starting, Loading, Menu, WorldMap, Game), scene, game version, what Continue would load, and the settlement in brief. |
| `game_wait` | Wait for `server`, `main_menu`, `world_map`, `in_game`, `loaded` or `loading`. |
| `game_select_instance` | Point later calls at another copy: `{instance: 2}` or `{port: 8776}`. |
| `read_log` | Tail of the profile's `BepInEx\LogOutput.log`, with a text filter. |
| `menu_continue` | Press the main menu's Continue. |
| `profile_list`, `profile_use_test`, `profile_select`, `profile_reset` | The game's profiles; switch to the harness's test profile (made if missing) or to any profile, from the main menu; wipe a test profile with the game's own Clear. |
| `tutorial_texts` | Every tutorial tooltip the loaded scene holds, by phase, in the game's words (a settlement's HUD carries all four tutorial games'; the world map its own): what the tutorial says, for `PLAYBOOK.md`. |
| `tutorial_status`, `tutorial_continue`, `tutorial_start`, `tutorial_reset`, `tutorial_skip` | The tutorial as its scripts run it: the phase, what the script waits for in words, the tooltip on screen, what the script holds, each tutorial game (locked with the game's reason, finished); the tooltip's button; a tutorial settlement started from the world map's tutorials button (T-05; refused with the slot's tooltip while locked); the game's reset of the tutorial (TEST AID); the options screen's Skip tutorial (a new profile starts in the tutorial settlement). `game_quickstart {profile: 'MCP Test Tutorial'}` reaches tutorial 1 unskipped. |
| `world_status`, `world_field` | On the world map: the cycle as its calendar shows it (year, years left, can it end, the seals), the fields a settlement can be started on nearest the last town first (biome, least difficulty, the modifiers within one field, the rewards as the field's tooltip prices them), the towns of this cycle (won, and lost); one field as its embark panel shows it (the biome's words, reputation to win, impatience to lose, experience, deposits, the field's effects with their sources, the cycle's effects and goals, the seasonal effects at a difficulty). |
| `embark_open`, `embark_status`, `embark_set`, `embark_cancel`, `modifier_reward_pick`, `world_embark` | The embark screen: opened for a field as a click does; read (the difficulties as its dropdown shows them, the caravans, the embark points and what they buy, the town's name, the modifier rewards to pick, whether Embark can be pressed and why not); its choices made through its own controls (the dropdown, a caravan's button, each offer slot's button, the name field, the dice); closed with Cancel; a reward for the cycle's negative modifiers picked in its popup; then its Embark button pressed (its question about unspent points confirmed) and the settlement waited for. |
| `meta_status`, `capital_status`, `capital_buy`, `capital_leave` | The profile's progress (level, experience, the meta currencies, the highest difficulty won and unlocked, the features and bonuses it has on); the Smoldering City's upgrades (price, rewards, required level, why one cannot be bought); one bought as the player does (into the citadel, its upgrades popup, the preview's Buy button, back out); out of the citadel. |
| `world_cycle`, `world_cycle_end` | The cycle and the last phase of a cycle end seen; the cycle ended as the player does (the calendar's button, the end's popup confirmed, the animation and the new map played through). |
| `settlement_status` | Calendar; reputation with its target, sources so far and rate from resolve; the queen's impatience with its limit, rate, minutes to the limit and grace period (both bars' HUD tooltips in the game's words); difficulty and biome; villagers by race, buildings by kind, goods in the main storage. |
| `effects_status` | The rules in force: the HUD's modifiers panel (field modifiers, world events, the biome's, the difficulty's) and perks bar, each with its text, stacks and source (cornerstone, forest mystery, a race's speciality...). |
| `map_status`, `map_text`, `map_fields`, `map_resources` | The settlement's map: size, hearth, main storage, the open area; an area drawn as text with a legend (north up, a letter per kind of building); each field of a small area; the trees, deposits, ore, lakes and springs under no fog with their charges. |
| `buildings_list`, `building_status`, `building_open` | Every building (place, construction goods delivered and needed, workers, idle, asleep); one as its panel shows it (each worker's task in the game's words, recipes, storage, range, the hearth's fire and hub, a house's residents); its panel opened as a click does. |
| `villagers_status`, `resolve_status`, `needs_status` | Villagers by race (free, homeless, professions); each race's resolve as its race panel shows it (target, reputation threshold and rate, every effect with its average impact, leaving); each race's needs (allowed, met, goods, impact). |
| `resolve_levers`, `resolve_favor`, `needs_permit` | B-34: per race, resolve against its threshold, the race panel's favour button (can it be pressed, its tooltip, the resolve it gives and costs, the cooldown) and each need with what serves it here (buildings standing, unlocked but not built, the goods); the favour button pressed (or the favour ended); consumption control's permits for a race's need, every race's, or a raw food, as the consumption popup's toggles. |
| `outlook` | B-33: everything on a clock in one list: decisions waiting now, then each deadline soonest first (the season's change and the next storm with its forest mysteries, order slots opening and timed orders failing, glade events' next effects and work done, the trader, newcomers, the next cornerstone, payments, races losing villagers, food, fuel and the fire, the impatience's limit, the win from resolve alone), and finished buildings with no workers. |
| `build_options`, `build_place`, `build_find_spot`, `build_remove`, `build_priority` | What the build menu offers now (cost with what the storage holds, size, limit, why a slot is dimmed, what a mine or extractor must stand on); a building placed as a construction site through the game's own placing code, refused with the menu's or the field's reason (taken by what, fog, terrain), with a warning for a house outside every hearth's range (it shelters nobody); the nearest fields where it fits, found with the game's own check (a house's within a hearth's range only); a building, or every road or field in an area, removed as the destruction mode does with its question confirmed (goods refunded); a site's construction priority. |
| `build_move` | A building or site moved to another field ({rotation} optional) through the game's own mover, as its move button and a click on the field do: the move paid for, the original lifted, a copy checked with the game's own placing check, then the mover's finish (the original on its new field, its workers sent back to work, a site's construction reset where the game resets it); refused with the field's reason, the move cancelled and refunded as the game cancels it. |
| `road_place`, `field_place` | A road along the path the game's road planner draws for a drag (or field by field); farm fields over a rectangle's free grass, with the farms whose area holds them. Removed with `build_remove`'s area. |
| `recipe_set`, `recipe_global_limit`, `camp_mode`, `building_sleep` | A building's recipe as its panel's slot sets it (on or off, priority, a workshop's local limit or the global one, which ingredients it may use; the priority and an ingredient's allowed are pressed in the building's panel, opened for them and closed after); the recipes popup's global limit for a good; a camp's cutting mode; a building put to sleep or woken. |
| `rainpunk_status`, `rainpunk_install` | T-06, the least of rainpunk tutorial 4 needs: every workshop with engines as its panel's Rainpunk tab shows it (installed or the install price, the water, the blight bar and cysts, each engine's level, water use and perks by level); a workshop's engines installed with the tab's Connect Pipes button. The gauges stay after the goal. |
| `trees_mark`, `glade_path` | Trees marked or unmarked for cutting over an area, as the harvest panel's selector does; the fewest trees between the open land and a glade, marked, with the camps whose range reaches each. |
| `relics_list`, `relic_start`, `relic_cancel` | The glade events (dangerous events, abandoned camps and caches, the ruins to salvage or rebuild) as their panel shows them: decisions with goods sets, rewards, working time, the effects while unsolved and the next step's; started and cancelled through the panel itself, refused with its button's own reason. |
| `orders_status`, `order_options`, `order_pick`, `order_deliver`, `order_track` | The orders as the orders popup shows them (to pick, running with each objective's progress, rewards, reputation, time left; those still to come with when); a slot's options drawn as its Pick button does, one picked, a finished order delivered with its Deliver button, its tracking. |
| `picks_status`, `pick_blueprint`, `pick_cornerstone`, `pick_newcomers`, `pick_wildcard` | Everything waiting for a choice in the game's words: blueprints (and a wildcard pick's options), the year's cornerstone (and what declining pays, the cornerstone limit), newcomers; each chosen (or rerolled, declined) in the game's own popup; at the cornerstone limit the one to remove named in the game's removal popup; a wildcard pick's buildings in its popup (B-35). |
| `payments_status`, `payment_pay`, `payment_auto` | B-35: the payments an effect asks for (goods, due date, penalty) as the payments popup shows them; one paid with its slot's button; its automatic payment set. |
| `hearth_status`, `hearth_fuel`, `hearth_sacrifice` | The hearth as its panel shows it (fire, fuels with priority, firekeepers, the hub level and the next one's requirements, sacrifices); a fuel allowed and prioritised; a sacrifice's level. |
| `trader_status`, `trader_trade`, `trader_buy_perk`, `trader_call` | The trader here (what they sell and buy at what value, perks, when they leave) or coming (when, the price of forcing); a trade through the trader panel, refused with both offers' worth when the bar refuses; a perk bought; the trader called early. With `relic`, a glade event whose click opens a trader panel (the Golden Treasure Stag, B-35). |
| `settlement_summary` | A settlement's record for `RUNS.md`: biome, difficulty, races, time, result, reputation by source, the worst impatience, villagers lost, orders, glades and events, the kinds of buildings built, cornerstones, trade, and the score as the result screen counts it. |
| `workers_assign`, `workers_unassign`, `workers_woodcutters` | Villagers of a race into a building's worker slots as the slots' clicks do (the game picks the villager; the speciality race first when none is named), freed one or all; the woodcutters' HUD button's three clicks. |
| `goods_status`, `trends_popup` | The goods in store by category with made and used per minute (the game's trends, last 5 minutes), food and the hearth's fuel with the minutes they last; one good's amounts and operations tick by tick with their sources; the game's trends popup opened on a good and a tick, its rows read. |
| `alerts`, `news` | What needs attention in the game's words: its monitors' HUD alerts (severity, line, tooltip); its news log. |
| `hostility_status`, `forest_mysteries`, `glades_status` | The forest: hostility as its tooltip lists it (level, points, each source); the forest mysteries this settlement drew (season, the level that brings each, acting now); the undiscovered glades nearest first (size, danger, distance). |
| `events`, `time_run` | What happened in the settlement (seasons, buildings finished, orders (one that can be delivered: `order_ready`), newcomers, the trader, glades, villagers, reputation and impatience points, alerts, news, popups, picks, the result), each marked when it asks for a decision; run the clock until such an event, then come back paused. It also stops where the game pauses itself (its autopause settings: a season's start, newcomers, the trader, a glade) or something takes the clock. |
| `time_status`, `time_set` | The game speed and clock (and what holds it); pause, unpause or set a speed through the game's `TimeScaleService`. |
| `time_fast` | TEST AID, never in a recorded settlement: the clock above 3x. Over a year at 8x the villagers ate about a quarter less food than at 3x (TODO), so the playthrough runs at 3x. |
| `settlement_save_quit`, `settlement_abandon` | The game menu's Save & Quit (the bridge waits for the main menu); its Abandon with the question confirmed (TEST AID; returns the result screen), or on a won settlement played on its Move On. |
| `result_status`, `result_continue` | The result screen: won or lost, the game's words, experience, currencies, score; back to the world map (waits for it and returns its popups) or keep playing a won settlement. |
| `test_force`, `test_goods`, `test_command`, `test_commands` | TEST AIDS through the game's own debug console (Quantum Console): a trader, newcomers, a win, a loss, every order or glade event ready; goods in or out of the main storage; any console command. Never in a recorded settlement. |
| `camera_status`, `camera_look` | Where the settlement's camera looks and what the screen shows (fields at its centre and corners); glide to a field or a building through the game's focus request, set zoom and rotation, or reset. |
| `data_buildings`, `data_goods`, `data_races`, `data_recipes`, `data_effect`, `data_difficulties`, `data_biomes` | The game's data in its own words (the profile's mods' content included), anywhere the game runs: buildings (cost, size, workplaces, recipes), goods, each race's needs and specialities, recipes by good, ingredient or building (each slot's alternatives), an effect's text, each difficulty's modifiers, each biome; with whether the profile has each unlocked and whether this settlement offers or holds it. |
| `recipes_popup` | Open the game's recipes popup for a good, as a click on its HUD slot does, and read its rows: for checking `data_recipes` against the game's screen. |
| `ui_status`, `popup_close`, `decision_answer` | Every open popup (and the panels that act as one, such as a new settlement's forest mysteries) with its texts, buttons and how it closes; what holds the clock, the input and the Back key. Close a popup through its own Back. Answer the game's yes-or-no question (a `DecisionPopup`) with its Confirm or Cancel (B-35). |
| `ui_list_buttons`, `ui_click` | Active UI buttons (label, interactable, path); click one by label or path. |
| `screenshot` | The rendered frame as an image. |
| `hierarchy`, `hierarchy_find` | The scene hierarchy (core): loaded scenes and their roots, an object by path with its children and components; objects found by name or component type. |
| `record_start`, `record_stop`, `record_status` | Record the rendered frames as JPGs every few real seconds (whether or not the game's window is on top), for a video of a run; joined with ffmpeg afterwards. |
| `mod_list`, `mod_call` | Tools other mods registered; call one by name. |
| `game_api` | Call any route directly (`GET /` lists them). |

## The test profile

Tests never play on the player's own game profile. The game has profiles (the main menu's Change Profile), each with its own folder of saves; the harness has its own, named `MCP Test` (any name starting with that is a test profile). `game_quickstart` switches to it at the main menu, and the routes that change a profile's progress (`tutorial_skip`, `world_embark`, `capital_buy`, `world_cycle_end`...) are refused on any other profile unless forced.

The game opens the profile picked last and writes that to `Profiles.save`. The harness switches in memory only (the profile service's own logout and menu reload, without its write), and a clean quit through the harness first marks the profile the game started on as the one picked last; making a test profile writes the file with that profile still the latest pick. After a crash or a kill the file may name the test profile if one of the game's own screens wrote it meanwhile (the result screen, the menu's quit). A game that then starts on a test profile is put right by its next clean quit through the harness, which marks the player's most recently picked profile instead (`profile_list` shows it as `homeProfile`).

A new profile starts in the tutorial: Continue loads the tutorial settlement. `tutorial_skip` at the main menu first gives the open world map.

## Two copies of the game

`game_launch {instance: 2}` creates `BepInEx_P2` beside the profile's `BepInEx` (junctions to its `core`, `plugins` and `patchers`, its own `config` with control port 8776 and its own log) and starts a copy pointed at it. Seen working 2026-11-28, one copy at a time, and two at once on 2026-11-30 (instances 2 and 3, for the multiplayer mod's first run), each on its own test profile: they share the game's save folder and Steam identity.

The game refuses a second copy by itself ("Another instance is already running": it is built with Unity's Force Single Instance, a named mutex the first copy holds). Before `game_launch` or `game_quickstart` starts a copy, every copy already running is asked to close its mutex (`POST /game/single_instance/release`, a test aid: `SingleInstance.cs`), after which one more copy can start. A copy started outside the harness while another runs is still refused.

With `exclude_plugins` (names or parts of names of plugin folders or files) the copy's `plugins` is a real folder holding a junction to each of the profile's plugin folders but those: a copy of the game without a mod that is broken or in the way, the player's profile left as it is. It is rebuilt at each launch of that instance; a launch without the argument links every plugin again.

With `only_plugins` (exact names of plugin folders or files) the copy runs only those: `only_plugins: ["ATS_API_Devs-API", "ATS_Control"]` is the set the playthrough runs on (the user, 2026-11-29), and `scripts/dev.sh` passes it by default. Saves made with other mods' content (their races, buildings) do not load without those mods.

## Extending: tools from other mods

Another BepInEx plugin can give the agent tools for its own features. It needs no reference to ATS_Control: its plugin class declares a method named `RegisterControlTools` taking an `Action<IDictionary<string, object>>`, any visibility, static or instance. ATS_Control finds it through the BepInEx chainloader after the plugin has loaded (and every 2 s for plugins loaded later) and calls it once, on the main thread. Only BCL types cross, so the mod builds and runs without ATS_Control, and players, who do not have it, never call that code.

```csharp
private void RegisterControlTools(Action<IDictionary<string, object>> addTool)
{
    addTool(new Dictionary<string, object>
    {
        ["name"] = "status",                                   // the agent sees <mod>_status
        ["description"] = "What the mod is doing.",
        ["readOnly"] = true,
        ["handler"] = (Func<string, string>)(args => "{\"ok\": true}"),
    });
}
```

| Key | |
|---|---|
| `name` | Required. `a-z`, `0-9` and `_`, starting with a letter. The agent sees `{mod}_{name}`, where `{mod}` is the plugin's name in lower case (other characters become `_`); the route is `/mods/{mod}/{name}`. |
| `description` | Required. What the agent reads to decide when to call it. |
| `handler` | Required. `Func<string, string>`, or `Func<string, Task<string>>` for work that finishes later. Runs on Unity's main thread with the arguments as a JSON object; returns JSON text. It must answer within 30 s. |
| `inputSchema` | Optional. A JSON string holding the arguments' JSON Schema. Default: no arguments. |
| `readOnly` | Optional. The tool changes nothing: it also answers `GET`, and the bridge marks it `readOnlyHint`. |

Errors: `ArgumentException` becomes a 400, `InvalidOperationException` or `NotSupportedException` a 409, `TimeoutException` a 504, anything else a 500 with the exception in the log. A registration mistake is logged and listed under the mod's `problems` in `GET /mods`.

The bridge lists the mods' tools after its own, polls `GET /mods` every 5 s and sends `notifications/tools/list_changed` when the set changes. This is the same convention as TOTS_MCP's.
