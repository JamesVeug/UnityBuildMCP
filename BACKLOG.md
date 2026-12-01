# Backlog

The ordered tasks toward one goal, each about one session, each with a check to run in the game.

**The goal:** an agent plays a new profile as a new player does, with this harness's tools alone: the tutorial (its two settlements and the world map's part), then the first five settlements from the embark screen to the result screen on at least three difficulties, and can say at any moment what the settlement needs and afterwards why it was won or lost.

Written 2026-11-28 from the game's code (1.11.5R). Nothing here has been built or run: [TODO.md](TODO.md) holds what has been seen working. Tool names are proposals.

**Decided by the user, 2026-11-28:** the tutorial's settlements are extra to the five, and the harness must work with the tutorial, not only skip it. The `T-nn` items are that; [The tutorial](#the-tutorial) says what the game's scripts do.

**A video of the first settlement (the user, 2026-11-29):** "When able to complete a single settlement (tutorial or not) take a video and send it to me." The first settlement played to its result screen by tools (T-02 or B-27, whichever comes first; a `test_force` win does not count) is recorded whole and the file sent to the user. ffmpeg 6.0 with gdigrab is on this machine: `ffmpeg -f gdigrab -framerate N -i title="Against the Storm" out.mp4`, started before the run; a settlement lasts many real minutes even at 3x, so a low frame rate or a sped-up cut keeps the file sendable.

**Mods (the user, 2026-11-29):** "Disable all mods except api and mcp": the tests and the recorded run load only the ATS API and ATS_Control (`only_plugins: ["ATS_API_Devs-API", "ATS_Control"]` on instance 2); the profile's other mods, and the content they add, are left out.

**Two test profiles.** Tools are built and checked on `MCP Test` (tutorial skipped, whatever settlement is at hand). The recorded run is on `MCP Test Tutorial`, a profile that never skips: tutorial 1, tutorial 2, the world map's tutorial, then the five settlements, with tutorials 3 and 4 when the profile unlocks them.

## What a settlement asks of the player

A settlement is won when reputation reaches `ReputationService.GetReputationToWin()` and lost when the queen's impatience (the reputation penalty) reaches `GetReputationPenaltyToLoose()`. Reputation comes from completed orders, races whose resolve stays above their threshold, and solved glade events; time, deaths and villagers leaving raise the impatience. Everything the player does serves one of those.

| The player decides | In the game's code | Item |
|---|---|---|
| Where to settle, the difficulty, the caravan, the embark bonuses | `EmbarkScreen`, `BuildingsPickScreen`, `CaravanPickPanel`, `EmbarkDifficultyPicker` | B-28, B-29 |
| What to build and where; roads, farm fields | `BuildingsPanel`, the `IBuildingRequest`s, `ConstructionService` | B-16, B-17 |
| Who works where | `VillagersService.SetProfession`, `ReleaseFromProfession` | B-18 |
| What each building makes, and how much | `RecipesService`, `WorkshopsService`, the building panels | B-19 |
| Which trees to cut, which glade to open | `NaturalResource.Mark`, `HarvestAreaSelector`, `CampMode`, `GladesService` | B-20 |
| How to solve a glade event | `Relic` (`StartInvestigation`, decisions, goods sets) | B-21 |
| Which orders to take, when to deliver | `OrdersService` | B-22 |
| A blueprint at each reputation reward, a cornerstone each year, which newcomers | `ReputationRewardsService`, `CornerstonesService`, `NewcomersService` | B-23 |
| What the hearth burns, what to sacrifice in the storm | `HearthService`, `Hearth.SetSacrificeEffectLevel` | B-24 |
| What to sell and buy | `TradeService` | B-25 |
| Whom to favour, what to forbid | `ResolveService.FavorRace`, `NeedsService.SetPermision` | B-34 |
| Speed and pause | `TimeScaleService` | done |
| How to pass the tutorial's steps | `GameTutorialController`, `WorldTutorialController`, `TutorialTooltip` | T-01 to T-06 |
| When to leave | `ReputationService.Abandon`, `GameResultPopup` | B-04, B-05 |
| What to upgrade between settlements | `CapitalService`, `CapitalUpgradePopup` | B-30 |

**Difficulties** (`DifficultyModel`): each has an index, modifiers (`AscensionModifierModel[]`), a budget of seasonal effects (the forest mysteries: how many good, how many bad, how costly), a cut in embark points, blight rates and reward multipliers. A new profile has every difficulty up to index 3 unlocked (`MetaStats.highestWonDifficulty` starts at 2; `MetaConditionsService.IsDifficultyUnlocked`), and a win on the highest unlocked one unlocks the next (`MetaStatsGameUpdater`). Their names are in assets: B-08 reads them.

**What a new profile may not have:** `MetaPerksService` switches trade routes, rainpunk, consumption control, hearth services, house and mine upgrades, haulers and deeds on with progress, and `MetaConditionsService.IsUnlocked` gates buildings, races, traders and effects. B-30's `meta_status` says which the test profile has. Whatever is on moves from After the goal into M4.

## The tutorial

A new profile's first two settlements are tutorial games (`TutorialsConfig.tut1Config`, `tut2Config`: a fixed biome, field, seed and starting goods), started by the world map itself (`WorldTutorialService.CheckForTutorialGame`). After the second, the world map runs its own tutorial once. Tutorials 3 and 4 are started from the world map's tutorials button (`WorldTutorialsHUD`), each once its `requiredMetaReward` is unlocked. A script (`GameTutorialController`, `WorldTutorialController`) moves `TutorialService.Phase` on and waits at gates; after its last phase the settlement is played to its result like any other.

| Part | What the script waits for | Needs |
|---|---|---|
| Tutorial 1 | The camera moved (`CameraController.movementVelocity`), tooltips continued, the first blueprint picked (`RewardsToCollect` at 0), the clock resumed | T-01, B-02, B-23 |
| Tutorial 2 | Tooltips continued, while the script itself changes the first race's resolve, opens the race panel and shows the farming spot | T-01 |
| The world map | The level-up popup closed, tooltips, the first Smoldering City upgrade bought and its screen closed, the cycle end the script forces played through to a new cycle, a field picked | T-01, B-05, B-29, B-30, B-31 |
| Tutorial 3 | Tooltips continued (hostility, the forest mysteries) | T-01, T-05 |
| Tutorial 4 | Tooltips, and engines installed in the workshop the script opens (`Workshop.state.rainpunkUnlocked`) | T-01, T-06 |

A tooltip is continued with its button or the `ContinueTutorial` input (`TutorialTooltip.OnButtonClicked`, which raises `BlackboardService.TutorialTooltipClosed`). While a script runs it holds the clock, the camera, the input or the Back key (`LockTime`, `LockCamera`, `LockInput`, `BlockBack`), and tutorials 1 and 2 hide parts of the HUD (`HideForTutorial`). Finishing a tutorial game grants its rewards (`CheckForGameRewards`).

## Rules for every item

- Read the game's implementation first (CLAUDE.md, Game code). Each item names where to start.
- Act as the game's own screen does: the same service call or the same button, with the same checks. A tool that the game's screen would refuse is refused with the game's reason.
- A read returns names (the model's `Name`) and the text the game shows the player (display name, description), so the agent learns the game's words.
- Every act tool is `TEST AID`-marked where it changes a profile's progress and calls `Profiles.RequireTestProfile`.
- No tool moves the tutorial's phase itself. The script is passed as a player passes it; `tutorial_skip` is the one exception and is never used on `MCP Test Tutorial`.
- An item is done when its check has been seen in the game, and the README's table and TODO's "Seen working" say so.

## M0: get in, look, get out

**B-01 Popups and what holds the game.** Done 2026-11-28 (TODO). `ui_status`: every open popup (class, title, which is on top), its buttons, whether it or anything else holds the clock (`TimeScaleService.IsLocked`) or the input (`InputService.LockInput`); `popup_close` (the popup's own `Back`). Fixes `/state`'s `popupOpen`. Read first: `PopupsService`, `Popup`, `IBackable`, `TimeScaleService.Lock`. Check: a new settlement's opening popup is listed, closed, and the clock runs.

**B-02 Camera and pictures.** Done 2026-11-28 (TODO). `camera_look {x, y, zoom}` or `{building}`, so a screenshot shows what a read describes. Read first: `Eremite.View.Cameras`, `GameBlackboardService.OnFocusRequested`. Check: a screenshot centred on the main storage.

**B-03 Test aids for the checks.** Done 2026-11-28 (TODO). `test_force {trader | newcomers | win | orders}` through the game's own debug entries (`TradeService.ForceTraderArrival`, `NewcomersService.ForceNewcomersArrival`, `ReputationService.ForceGameWin`), and goods added to the main storage. For checking a tool without waiting half an hour; never used in a recorded settlement (B-26). Check: each one seen once.

**B-04 Leave, come back, abandon.** Done 2026-11-28 (TODO). `settlement_save_quit` (the game menu's quit to the main menu) and `menu_continue` back in; `settlement_abandon` (`ReputationService.Abandon`). Read first: `GameMenuPopup`, `QuitGameButton`, `GameSaveService`. Check: after save, quit and Continue the calendar and goods are the same; an abandon ends on the result screen.

**B-05 The result screen and the way back.** Done 2026-11-28 (TODO). `result_status` (won or lost, the game's text for why, experience, meta currencies, score), `result_continue {to: world | keep_playing}`, then the world map's own popups (`MetaLevelUpPopup`, `MetaRewardsPopup`) read and closed. Read first: `GameResultPopup` (`BackToWorldMap`, `ContinueGame`), `ReputationService.OnGameResult`. Check: a loss (B-04's abandon) and a win (B-03's) each end on the world map with no popup left and the field shown as a town.

**B-06 What happened, and running until it does.** Done 2026-11-28 (TODO). `events {since}`: season and year changes, a building finished, an order new, completed or failed, newcomers, the trader arriving and leaving, a glade revealed, a glade event's timer, a villager dead or gone, reputation and impatience steps, alerts, a popup opened: collected from the services' observables and `NewsService`. `time_run {until, speed, max_game_seconds}`: run and come back paused at the first event of the kinds asked, by default any that needs a decision. This is what keeps a settlement to hundreds of calls instead of thousands. Read first: the `IObservable`s of `OrdersService`, `NewcomersService`, `TradeService`, `GladesService`, `CalendarService`, `GameBlackboardService`. Check: from a new settlement `time_run` returns, paused, at the first order or newcomers.

**B-07 Faster than 3x.** Done 2026-11-28 (TODO): the check failed on food, so the run is planned at 3x and `time_fast` stays a test aid only. The game's speeds are 0, 1, 1.5, 2 and 3 (`TimeScaleService.Speeds`). `time_fast {scale}` sets `Time.timeScale` above that for stretches with nothing to decide. Check: one year at 3x and one at 8x from the same save end with the same calendar, no stuck villagers and goods within a few percent; if not, the aid is dropped and the run is planned at 3x.

**T-01 The tutorial's state and its tooltips.** Done 2026-11-28 (TODO). `tutorial_status` grows: the phase and the persistent phase, which tutorial game this settlement is, each tutorial game with whether it is locked (the game's reason) and finished, the gate the script waits at in words, the open tooltip's text and whether its button shows, what the script holds (clock, camera, input, Back) and what the HUD hides. `tutorial_continue` presses the tooltip's button. `tutorial_reset` (`TutorialService.ResetTutorial`) for another run. `game_quickstart {profile}` takes the profile's name, so `MCP Test Tutorial` reaches its tutorial settlement unskipped. `time_set` and `time_run` report a script's hold on the clock instead of fighting it. Read first: `GameTutorialController`, `WorldTutorialController`, `TutorialTooltip`, `TutorialTextTrigger`, `TutorialUI`, `HideForTutorial`, `TutorialService`. Check: on a new unskipped profile, quickstart reaches tutorial 1 and the status reads `CameraControl` with its text; B-02's camera move takes it to `Impatience` and `tutorial_continue` to `Reputation`.

## M1: read a settlement

Done 2026-11-29 (TODO, "M1's check").

Check for the milestone: from the tools alone, write what the test profile's settlement has, lacks and has coming; then compare with screenshots of the HUD and panels.

**B-08 The game's data.** Done 2026-11-29 (TODO); `recipes_popup` added to read the game's popup for the check. `data_buildings`, `data_goods`, `data_races`, `data_recipes {good | building}`, `data_effect {name}`, `data_difficulties`, `data_biomes`: cost, size, workplaces, tags, recipes (inputs with their alternatives, output, time), each race's needs and specialities, each difficulty's modifiers in the game's words, and whether each is unlocked for this profile and present in this settlement. Read first: `Settings`, `Eremite.Model`, `MetaConditionsService`, `GameContentService`, `RecipesPopup`. Check: `data_recipes {good: planks}` names the buildings the recipes popup shows.

**B-09 Win, loss and the rules in force.** Done 2026-11-29 (TODO). `settlement_status` grows: reputation, its target and its sources so far (`GetReputationGainedFrom`), impatience with its limit and rate, the season's time left, the difficulty, the biome, the modifiers and every active effect and perk with its text and source (`effects_status`). Read first: `ReputationService`, `CalendarService`, `BiomeService`, `ConditionsService`, `PerksService`, `EffectsService`. Check: the figures match the HUD.

**B-10 The map.** Done 2026-11-29 (TODO). `map_status` (size, the hearth, the main storage, the opened area), `map_fields {x, y, w, h}` (buildable, fertile, occupied by what, glade, fog), `map_resources` (trees by kind, deposits with charges left, ore, lakes, springs), and `map_text {x, y, w, h}`: the area as a text grid with a legend, the agent's way to see where things fit. Read first: `MapService`, `ResourcesService`, `DepositsService`, `OreService`, `LakesService`, `SpringsService`. Check: the starting glade's deposits match a screenshot.

**B-11 Buildings.** Done 2026-11-29 (TODO); with `building_open` and the test aid `test_place` for its camp. `buildings_list` (id, kind, place, rotation; under construction with goods delivered and missing; workers; asleep) and `building_status {id}`: what its panel shows for its type (recipes, storage, range, hub level), and why it is idle in the game's words. Read first: `BuildingsService`, `Building`, `ProductionBuilding`, `Eremite.Buildings.UI` (one panel per type), `CommonProblems`. Check: the hearth, the storage and a camp match their panels.

**B-12 Villagers, resolve and needs.** Done 2026-11-29 (TODO). `villagers_status` (per race: number, free, homeless, by profession), `resolve_status` (per race: resolve, where it is heading, the reputation threshold, every effect with its stacks, how close to leaving), `needs_status` (per race and need: allowed, how many have it). Read first: `VillagersService`, `ResolveService`, `NeedsService`, `HousingService`, `RacePanel`. Check: matches the race panel.

**B-13 Goods and trends.** Done 2026-11-29 (TODO); with `trends_popup` to read the game's popup. `goods_status`: every good by category with its amount, made and used per minute (`TrendsService`), and how long food and fuel last at that rate. Read first: `StorageService`, `TrendsService`, `FoodMonitor`. Check: matches the trends popup.

**B-14 Alerts and news.** Done 2026-11-29 (TODO). `alerts`: the game's own monitors (`MonitorsService.Alerts`: no firekeeper, starvation, no trees marked, unresolved glade events, about 40 kinds in `Eremite.Services.Monitors`) with severity and text; `news`: the game's log. The shortest answer to "what needs attention". Check: an alert on the HUD is in the list with the same words.

**B-15 The forest.** Done 2026-11-29 (TODO). `hostility_status` (level, points, points per source, what the next level takes), `forest_mysteries` (the seasonal effects now and those each hostility level adds), `glades_status` (each glade: opened or not, size and danger, distance, what is in it once opened). Read first: `HostilityService`, `SeasonEffectsService`, `GladesService`. Check: matches the hostility tooltip.

## M2: play one, and the tutorial's two

Done 2026-11-29: B-16 to B-26, and both tutorial settlements won by tools alone on `MCP Test Tutorial` (T-02 filmed for the user). B-27 (settlement 1) is M3's, after the world map's tutorial (T-04).

**B-16 Place and remove buildings.** Done 2026-11-29 (TODO): `build_options`, `build_place`, `build_find_spot`, `build_remove` (an id or an area), `build_priority`. `build_options` (what can be built now: category, cost, size, affordable, limits), `build_place {building, x, y, rotation}`, `build_find_spot {building, near, radius}` (the nearest places `CanPlaceOnGrid` accepts), `build_remove {id}`, construction priority. The open question is placing without a pointer: the game's request objects follow the cursor, so find the call that commits a request and drive it with a position. Read first: `BuildingsPanel.OnBuildingClicked` and `CreateRequest`, `BuildingRequest`, `BuildingsInputController`, `ConstructionService`, `Building` where `BuildingPlaced` is raised, `DestroyBuildingButton`. Check: a woodcutters' camp and a house placed by tool are built by the villagers.

**B-17 Roads and farm fields.** Done 2026-11-29 (TODO) for roads: `road_place`, `field_place {x, y, w, h}` (farm fields are 1x1 buildings a farm works within its area, so no farm is named), removal through `build_remove`'s area. `field_place` waits for a map with open grass to be seen. `road_place {from, to}`, `field_place {farm, fields}`, and their removal. Read first: `RoadRequest`, `FieldRequest`, `GroupRequest`, `Farm`, `Farmfield`. Check: a road from the storage to a camp is built.

**B-18 Workers.** Done 2026-11-29 (TODO): `workers_assign`, `workers_unassign`, `workers_woodcutters`. `workers_assign {building, count, race}`, `workers_unassign`, as the workers panel and the woodcutters' HUD do. Read first: `BuildingWorkersPanel`, `WoodcuttersHUD`, `VillagersService.SetProfession`. Check: the HUD's counts follow.

**B-19 Recipes, limits and a building's switches.** Done 2026-11-29 (TODO): `recipe_set`, `recipe_global_limit`, `camp_mode`, `building_sleep`; a farm's crop is its recipe switched (`recipe_set {on}`), seen once a farm stands. `recipe_set {building, recipe, on, priority, ingredients, limit}`, the global limit (`WorkshopsService.SetGlobalLimitFor`), a camp's or hut's targets, a farm's crop, sleep. Read first: `WorkshopPanel`, `WorkshopRecipeLimitPanel`, `RecipePrioPanel`, `CampPanel`, `GathererHutPanel`, `FarmPanel`, `ModeService.SleepButtonClicked`. Check: production stops at a limit set by tool.

**B-20 Trees and the way to a glade.** Done 2026-11-29 (TODO): `trees_mark`, `glade_path`, the camp's mode through B-19's `camp_mode`; `events`' `glade_revealed` carries what the glade holds. `trees_mark {x, y, w, h}` and unmark, a camp's cutting mode (`CampMode`: only marked, no glades), and `glade_path {glade}`: mark the trees between the opened area and one glade. Read first: `HarvestAreaSelector`, `NaturalResource.Mark`, `CampPanel`, `GladesService`. Check: the woodcutters open the small glade chosen, and B-06 reports it with its contents.

**B-21 Glade events.** Done 2026-11-29 (TODO): `relics_list`, `relic_start`, `relic_cancel`. The ruins in a starting clearing are glade events too (Salvage or Rebuild). `relics_list` (each: danger, timer, the decisions with their goods sets and rewards, workers, the effects while unsolved and while worked on, state), `relic_start {id, decision, goods}`, `relic_cancel`; workers through B-18. Find which glade finds are a `Relic` and which are something else (caches, ruins, `Spawner`). Read first: `Relic`, `RelicPreviewDecisionPanel`, `RelicPreviewRequirementsPanel`, `RelicsMonitor`. Check: a small glade's event solved by tool, its reward in the storage.

**B-22 Orders.** Done 2026-11-29 (TODO): `orders_status`, `order_options` (the slot's Pick button draws the options), `order_pick`, `order_deliver`, `order_track`. `orders_status` (each slot: locked, to pick with its options, or running with objectives, progress, reward and time limit; time to the next), `order_pick {order, option}`, `order_complete`, tracking. Read first: `OrdersService` (`OrderPicked`, `CanComplete`, `CompleteOrder`), `OrdersPopup`, `OrderPickPopup`. Check: the first order picked and completed, one reputation point more in B-09.

**B-23 Blueprints, cornerstones and newcomers.** Done 2026-11-29 (TODO): `picks_status`, `pick_blueprint`, `pick_cornerstone`, `pick_newcomers`; a wildcard pick and the cornerstone limit's removal stay B-35's. `picks_status`: everything waiting for a choice, with each option in the game's words. `blueprint_pick` (and reroll), `cornerstone_pick` (reroll, decline for its payoff), `newcomers_pick`. Read first: `ReputationRewardsService` (`GetCurrentPicks`, `RewardPicked`), `CornerstonesService` (`GetCurrentPick`, `Pick`, `Reroll`), `NewcomersService` (`GetCurrentNewcomers`, `PickGroup`). Check: each kind picked once and its HUD marker gone.

**B-24 The hearth.** Done 2026-11-29 (TODO): `hearth_status`, `hearth_fuel`, `hearth_sacrifice`. `hearth_status` (fire, fuel, firekeeper, hub level and what the next takes, sacrifices), `hearth_fuel {good, allowed, priority}`, `hearth_sacrifice {recipe, level}`. Read first: `Hearth`, `HearthService`, `HearthFuelsPanel`, `HearthHubPanel`. Check: a sacrifice set by tool burns its good during a storm and the hostility in B-15 falls.

**B-25 The trader.** Done 2026-11-29 (TODO): `trader_status`, `trader_trade`, `trader_buy_perk`, `trader_call` (its button not yet pressed in a check). `trader_status` (who is here or next and when, their goods and prices, perks for sale, what the village's goods are worth, whether trade is blocked), `trader_trade {sell, buy}`, `trader_buy_perk`, `trader_call`. Needs a trading post. Read first: `TradeService` (`GetVillageOffer`, `ValidateVillageOffer`, `GetTradeRatio`, `CompleteTrade`, `ForceArrival`), `TraderPanel`. Check: a trade moves exactly the offered amounts on both sides.

**B-26 Run records.** Done 2026-11-29 (TODO): `settlement_summary` and `RUNS.md`. `settlement_summary` (biome, difficulty, caravan, years, reputation by source, deaths and leavers, score: `StatsService`, `ProgressScoreService`; the world map's `GamesHistoryPopup` holds the game's own record) and a `RUNS.md`: one section per settlement played, with that summary, the decisions that mattered and what went wrong. Check: the summary of an abandoned settlement matches the result screen.

**T-02 Tutorial 1.** Done 2026-11-29 (RUNS.md, TODO): won by tools alone, recorded, the video sent to the user. The recorded run starts: on `MCP Test Tutorial`, tutorial 1 from its first phase through its gates and on to its result, by tools alone. The camera gate reads the camera controller's velocity, so B-02 must move the camera through the controller. What the hidden HUD and the fixed start make different from an ordinary settlement goes into the record, with the tutorial's own texts.

**T-03 Tutorial 2.** Done 2026-11-29 (RUNS.md, TODO): won by tools alone. Resolve, needs and the farm. The script sets the first race's resolve and opens the race panel itself, so reads taken during it show the script's values. Played to its result, recorded.

## M3: between settlements

Done 2026-11-29: B-28 to B-31, T-04, B-27 and B-32 (TODO, RUNS.md).

**B-28 The world map, read.** Done 2026-11-29 (TODO): `world_status` grows and `world_field` reads one field's panel. `world_status` grows: the cycle (year, years to the storm, the seal), and each field's biome, modifiers, rewards, lowest difficulty, distance and whether a town stands there. Read first: `WorldMapService`, `WorldStateService`, `WorldCalendarService`, `WorldFieldPanel`. Check: matches the field's panel.

**B-29 The embark screen's choices.** Done 2026-11-29 (TODO): `embark_open`, `embark_status`, `embark_set`, `embark_cancel`, `modifier_reward_pick`, and `world_embark` through the Embark button. `embark_status` (the difficulties and which are unlocked, the caravans with races, villagers and goods, the embark points and what they buy, a modifier's reward to pick, the town's name) and `embark_set {difficulty, caravan, picks, name}` before `world_embark`. Read first: `EmbarkScreen`, `BuildingsPickScreen`, `CaravanPickPanel`, `EmbarkDifficultyPicker`, `WorldEmbarkService`. Check: the settlement starts on the chosen difficulty with the chosen caravan's races and the bought goods.

**B-30 Progress and the Smoldering City.** Done 2026-11-29 (TODO): `meta_status`, `capital_status`, `capital_buy`, `capital_leave`; what the upgrade unlocked showed on the embark screen's offer. `meta_status` (level, experience, currencies, highest difficulty won, which features `MetaPerksService` has on), `capital_status` (each upgrade: price, effect, can it be bought), `capital_buy`. Read first: `MetaStateService`, `MetaEconomyService`, `MetaPerksService`, `CapitalService`, `CapitalUpgradePopup`. Check: the first upgrade bought with what the tutorial skip gives, and what it unlocks shows in B-08.

**B-31 The cycle's end.** Done 2026-11-29 (TODO): `world_cycle`, `world_cycle_end`; the aid is the console's `worldMap.finish` (`test_command`). `cycle_status`, and the end's popup read and answered through to the new world map. Read first: `WorldCycleEndPopup`, `Eremite.WorldMap.CycleEnd`, `WorldSealsService`. Check: a cycle end forced on `MCP Test` (`WorldCalendarService.ForceCycleEnd`, which the world map's tutorial also calls; one more of B-03's aids) is played through to a playable new world map.

**T-04 The world map's tutorial.** Done 2026-11-29 (RUNS.md, TODO). It runs as the world map opens after tutorial 2: the level-up popup, the intro, the first upgrade bought (B-30), the forced cycle end played through to the new cycle (B-31), the seals' tooltip, a field picked and the embark screen's tooltips (B-29), to `WorldEnd`. Check: `tutorial_status` says the main tutorial is finished (`IsMainFinished`) and the world map is free.

**B-27 Settlement 1.** Done 2026-11-29 (RUNS.md, TODO): Glademire won on Settler in year 6. On `MCP Test Tutorial` after T-04: the lowest difficulty, any biome, from the embark screen to a win with tools alone, recorded. Whatever had to be done by `ui_click` or `game_api` becomes a new item.

**B-32 Settlement 2.** Done 2026-11-29 (RUNS.md, TODO): Blackburn, Marshlands, won on Settler in year 6. Another biome and caravan, the lowest difficulty again: result, world map, an upgrade, embark with choices, a win, all by tools, recorded.

## M4: harder settlements

Done 2026-11-29: B-33 to B-35, T-05 (tutorial 3 won) and B-36 (settlements 3 and 4 lost on Pioneer and Veteran, each record saying why) (TODO, RUNS.md).

**B-33 What is on a clock.** Done 2026-11-29 (TODO): `outlook`, with payments too; `time_run` also stops at `order_ready`. `outlook`: everything with a deadline in one list: the season's end and the next storm's mysteries, timed orders, glade events' timers and what each step adds, the trader's arrival and departure, newcomers, the next cornerstone, races about to leave, and the time left before the impatience ends the settlement at its present rate. Read first: `Relic.GetNextDynamicEffectsInterval`, `OrdersService`, `ResolveService.GetLeavingTimeLeft`, `ReputationService.GetReputationPenaltyPerSec`. Check: a dangerous glade event's timer in the list matches its panel.

**B-34 Resolve levers.** Done 2026-11-29 (TODO): `resolve_levers`, `resolve_favor`, `needs_permit`. `resolve_favor {race}`, `needs_permit {race, need, on}` (consumption control, if the profile has it), and which houses and services each race wants (from B-08 and B-12). Read first: `ResolveService.FavorRace`, `NeedsService.SetPermision`, `ConsumptionPopup`, `MetaPerksService.IsConsumptionControlEnabled`. Check: a favoured race's resolve target rises as the game's tooltip says.

**B-35 The rest of the popups.** Done 2026-11-29 (TODO): `pick_wildcard`, `pick_cornerstone {remove}`, `payments_status`, `payment_pay`, `payment_auto`, `decision_answer`, the trader tools' `{relic}`; `RewardsPackPopup` closes with `popup_close`, `SeasonalEffectsPickPopup` is the custom game's (after the goal). Each popup in the table below not yet covered: when the game shows it, read, answered. Check: none of them stops a `time_run` without the agent being able to answer it.

**T-05 Tutorial 3.** Done 2026-11-29 (RUNS.md, TODO): tutorial 3 won by tools alone. `tutorial_start {tutorial}`: the tutorials button's slot and its confirmation (`WorldTutorialsHUDSlot.TryStartTutorial`, a `DecisionPopup`), refused with the game's reason while its `requiredMetaReward` is locked. Hostility and the forest mysteries, checked against B-15's reads; played to its result, recorded. Done when the profile has it unlocked (T-01 says).

**B-36 Settlements 3 and 4.** Done 2026-11-29 (RUNS.md, TODO): Harness Hollow lost on Pioneer (10.5 of 14: food, then the fire out in year 7), Harness Ridge lost on Veteran (13.35 of 14: the last point's Tools came too late). The second and third difficulties, recorded. A loss counts if the record says why from the tools' own reads.

## M5: the run

Done 2026-11-29: T-06's tools, B-37 and B-38 (TODO, RUNS.md, PLAYBOOK.md). The goal's acceptance is met: records for the tutorial's two settlements, the world map's tutorial, tutorial 3 and the five settlements (Settler twice, Pioneer, Veteran, Viceroy; two won, three lost with why), tutorial 4 recorded as still locked, and no step needed `ui_click`, `game_api`, a skip or a person.

**T-06 Tutorial 4 and the engines.** Tools done 2026-11-29 (TODO): `rainpunk_status` and `rainpunk_install`, checked in tutorial 4 on `MCP Test` (unlocked there by the console) from `InstallingEngines` to `Tut4End`; not played to its result. On `MCP Test Tutorial` tutorial 4 stays locked: Obsidian Archive VI is out of reach at level 2. `rainpunk_status {building}` and `rainpunk_install {building, engine}`: the least of rainpunk the script needs, the rest stays after the goal. The script opens the workshop's panel, blocks Back and waits for the install; the cysts it spawns for show and removes are read with B-11. Read first: `Eremite.Buildings.UI.Rainpunk`, `RainpunkService`, `Workshop`, `WorkshopPanel`. Check: the script goes on from `InstallingEngines` after the tool's install; played to its result, recorded. Done when the profile has it unlocked.

**B-37 The playbook.** Done 2026-11-29: [PLAYBOOK.md](PLAYBOOK.md), with `tutorial_texts` for the tutorial's words. `PLAYBOOK.md`: what the tutorial said (its texts, from T-01's reads) and what four settlements taught: an opening that works, when to open glades, how each difficulty changed the plan, which reads were needed for which decision. Written from the records, not from memory of the game.

**B-38 Settlement 5 and the acceptance.** Done 2026-11-29 (RUNS.md, TODO): Harness Haven lost on Viceroy at 9.06 of 14 in year 9 (all nine orders; the five other points never came). The highest difficulty then unlocked, played from the playbook, recorded. The goal is met when the records exist for the tutorial's two settlements, the world map's tutorial and the five settlements, at least three difficulties are among the five, tutorials 3 and 4 are played or recorded as still locked on that profile, and no step needed `ui_click`, `game_api`, a skip or a person.

## The game's popups

| Popup | Item |
|---|---|
| `NewcomersPopup`, `ReputationRewardsPopup`, `RewardPickPopup` (cornerstones) | B-23 |
| `OrdersPopup`, `OrderPickPopup` | B-22 |
| `TraderPanel` | B-25 |
| `RecipesPopup` | B-08 |
| `ResolvePopup` | B-12 |
| `TrendsPopup` | B-13 |
| `ConsumptionPopup` | B-34 |
| `GameMenuPopup` | B-04 |
| `GameResultPopup`, `MetaLevelUpPopup`, `MetaRewardsPopup` | B-05 |
| `CapitalUpgradePopup` | B-30 |
| `WorldCycleEndPopup` | B-31 |
| `ModifiersRewardsPopup` (embark) | B-29 |
| `GamesHistoryPopup` | B-26 |
| `TutorialTooltip` (a tooltip, not a popup), the tutorial start's `DecisionPopup` | T-01, T-05 |
| `CornerstonesLimitPickPopup`, `WildcardPopup`, `RewardsPackPopup`, `PaymentsPopup`, `DecisionPopup` | B-35 |
| `CycleEffectsPickPopup` (the embark screen's modifier rewards) | B-29 |
| `SeasonalEffectsPickPopup` (a custom game's forest mysteries) | After the goal |
| `TradeRoutesPopup`, `TraderAssaultPopup`, `BlackMarketPopup`, `PerkCrafterPopup`, `AltarPanel`, `SealPanel`, `WorldEventPopup`, `ModifierPickPopup`, `GoalsPopup`, `HomePopup`, `CustomGamePopup`, `DailyChallengePopup`, the `Ironman...` popups | After the goal |
| `VotingPopup` and the poll panels (Twitch) | Never |

## After the goal

Not needed for five settlements on a new profile, in no order. B-30 says which of the progress-gated ones the test profile already has; those move into M4.

- Trade routes. Rainpunk and blightrot beyond T-06's engine install (water, cysts, blight posts). Hearth services. House, mine and blight post upgrades. Haulers.
- Moving and rotating a placed building. Decorations beyond what a hub level takes.
- Assaulting a trader. The black market, the perk crafter, ports, shrines, the altar, the poro.
- Sealed forests and seal fragments. World events and world modifiers. Deeds. The home.
- Custom games, the daily challenge, the Queen's Hand trial. The DLCs' races and biomes.
- This harness's core shared with TOTS_MCP's in one repository, `UNITY_BUILD_MCP`, with a branch per game (the user, 2026-12-01): written up as H-04 in the Tales of the Shire mod's `docs/BACKLOG.md` (`C:\GitProjects\TOTS_Multiplayer`).

## For the multiplayer mod

Separate from the playthrough, wanted before the mod's first test (from TODO):

- **Two copies at once**, each on its own test profile. Done 2026-11-30 (TODO): the game's single-instance mutex is closed in every running copy before another starts.
- **A fingerprint of the settlement's `GameState`** per part (buildings, actors, goods, effects), to compare two copies: how fast do two copies of one settlement drift apart?

M2's act tools are also the mod's command list: each one is a thing a player does that every other player's game must be told.

## Risks

- **Placing without a pointer** (B-16): solved. The build menu's request only waits for a click; the placing itself (`CanBePlaced`, `ManualPlacingFinished`, a road or field request's `Spawn`) takes a position.
- **The tutorial's gates.** The scripts read real input in places (the camera's velocity, `InputService.WasTriggeredAny`) and hold the clock, camera and input meanwhile. Each gate has to be passed the way the script reads it; a tool that works in an ordinary settlement may be held in a tutorial one, and must say so.
- **Tutorials 3 and 4** start only once the profile has their `requiredMetaReward`; which reward that is lies in assets (T-01 reads it), so they may come during the five settlements or after.
- **Time.** A settlement is long even at 3x, and nine are planned (the tutorial's four and the five). B-06 and B-07 are what make it affordable; if B-07 fails, plan each settlement as several sessions with B-04's save and quit between.
- **Space.** An agent cannot see the map as a player does. `map_text` and `build_find_spot` stand in for that; if layouts come out poor, a helper that proposes a layout is the next item.
- **The mod set.** The playthrough runs with the ATS API and ATS_Control only (the user, 2026-11-29): instance 2 with `only_plugins: ["ATS_API_Devs-API", "ATS_Control"]`. That also leaves out `JamesGames-UseAllRaces` 1.0.0, which breaks every settlement load on 1.11.5R (TODO).
