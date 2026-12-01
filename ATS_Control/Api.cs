using System;
using System.Collections;
using System.Linq;
using Eremite.View.Menu;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>The control API. Every route is listed by <c>GET /</c>.</summary>
internal static class Api
{
    public static void Register(Router router, MainThread mainThread)
    {
        router.Add("GET", "/", "List the routes", (_, respond) => respond(HttpResponse.Json(new
        {
            plugin = ControlPlugin.PLUGIN_NAME,
            version = ControlPlugin.PLUGIN_VERSION,
            routes = router.Routes.Select(r => new { method = r.Method, path = r.Path, description = r.Description }),
        })), offMainThread: true);

        router.Add("GET", "/health", "Answers from the HTTP thread, even while the game is frozen; 'frame' stops advancing if it is",
            (_, respond) => respond(HttpResponse.Json(new { ok = true, frame = MainThread.Frame, version = ControlPlugin.PLUGIN_VERSION })),
            offMainThread: true);

        // ---- state ----
        router.Add("GET", "/state", "Where the game is: phase (Starting, Loading, Menu, WorldMap, Game), scene, loading screen, game version, " +
                                    "what Continue would load, and in a settlement its year, season, reputation, villagers and buildings", _ => State.Describe());
        router.Add("GET", "/settlement", "The settlement: calendar, reputation (sources, rate) and impatience (limit, rate, grace period) with the HUD bars' words, difficulty, biome, villagers by race, buildings by kind, and the goods in the main storage " +
                                         "({goods: <part of a name>} filters them)", State.Settlement);

        // ---- other mods' tools (ModTools.cs; README 'Extending') ----
        ModTools modTools = ModTools.Instance;
        router.Add("GET", "/mods", "Tools other BepInEx plugins registered (RegisterControlTools): each with its MCP name, route, description and input schema; " +
                                   "plus each mod's registration problems. Answers from the HTTP thread",
            (_, respond) => respond(HttpResponse.Json(modTools.Describe())), offMainThread: true);
        router.AddPrefix("POST", ModTools.RoutePrefix, ModTools.RoutePrefix + "{mod}/{tool}", "Call a mod's tool with the JSON body as its arguments (GET /mods lists them)", modTools.Handle);
        router.AddPrefix("GET", ModTools.RoutePrefix, ModTools.RoutePrefix + "{mod}/{tool}", "Call a read-only mod tool, with query values as its arguments", modTools.Handle);

        // ---- menu ----
        router.Add("POST", "/menu/continue", "Press the main menu's Continue (LoadGameButton): loads the settlement in progress, or opens the world map when there is none. " +
                                             "Returns at once; poll /state", _ => Continue());

        // ---- profiles, tutorial ----
        router.Add("GET", "/profiles", "The game's profiles: which is in use, whether it is a test profile ('MCP Test...'), each one's folder and whether it holds progress or a settlement, " +
                                       "and the profile the game will open at its next start", _ => Profiles.Describe());
        router.Add("POST", "/profiles/test", "From the main menu: switch to the harness's test profile ({name: 'MCP Test'}; made if missing), reloading the menu. " +
                                             "The switch is not written, so the game still opens the player's own profile next time",
            (request, respond) => mainThread.Run(Profiles.UseTest(request, respond)));
        router.Add("POST", "/profiles/select", "From the main menu: switch to a profile by {name} or {id}, reloading the menu (not written, as /profiles/test)",
            (request, respond) => mainThread.Run(Profiles.Select(request, respond)));
        router.Add("POST", "/profiles/reset", "TEST AID (deletes that profile's saves): from the main menu, wipe a test profile's progress and settlement with the game's own Clear " +
                                              "({name} or {id}; default the one in use). Refused for any profile not named 'MCP Test...'",
            (request, respond) => mainThread.Run(Profiles.Reset(request, respond)));
        router.Add("GET", "/tutorial", "The profile's tutorial: active, its phase and persistent phase, what the script waits for (in words), which tutorial settlement this is, " +
                                       "the tooltip on screen (its text, pages, whether its button shows), what the script holds (clock, camera, input, Back), " +
                                       "the HUD parts it hides, and each tutorial game: locked (the game's reason) and finished", Tutorial.Status);
        router.Add("GET", "/tutorial/texts", "Every tutorial tooltip the loaded scene holds (a settlement: all four tutorial games'; the world map: its own), " +
                                             "by phase, in the game's words", Tutorial.Texts);
        router.Add("POST", "/tutorial/continue", "Press the tutorial tooltip's button, as the ContinueTutorial key does: the next page, or the tooltip closed (which the script " +
                                                 "may wait for). Waits {timeout: 10} s for the button while the text types", (request, respond) => mainThread.Run(Tutorial.Continue(request, respond)));
        router.Add("POST", "/tutorial/start", "TEST AID (changes the profile's progress): from the world map, start tutorial {tutorial} (1 to 4 or its name) through the " +
                                              "tutorials button's slot and its question. Refused with the slot's tooltip while locked. Answers once the load has started",
            (request, respond) => mainThread.Run(Tutorial.Start(request, respond)));
        router.Add("POST", "/tutorial/reset", "TEST AID: the game's reset of the tutorial (TutorialService.ResetTutorial: back to its first phase, the tutorial towns cleared), " +
                                              "from the main menu or the world map. Refused off a test profile unless {force: true}", Tutorial.Reset);
        router.Add("POST", "/tutorial/skip", "TEST AID (changes the profile's progress): the options screen's Skip tutorial (TutorialService.SkipTutorial). " +
                                             "Refused off a test profile unless {force: true}", Profiles.SkipTutorial);

        // ---- world map ----
        router.Add("GET", "/world", "On the world map (B-28): the cycle as its calendar shows it (year, years left, can it end, the seals), then the fields a settlement can be " +
                                    "started on now, nearest the last town first ({limit: 30}, {biome} filters): biome, least difficulty, ring and distance from the last town, " +
                                    "the modifiers within one field, the rewards as the field's tooltip prices them; the towns and the embark screen's field", World.Status);
        router.Add("GET", "/world/field", "On the world map (B-28): one field {x, y, z} as its embark panel shows it: the biome's words, reputation to win and impatience to lose, " +
                                          "experience, rewards, deposits and trees, the field's effects with their sources, the cycle's effects and goals, the seasonal effects; " +
                                          "at {difficulty} (default: the one its tooltip uses). Why it cannot be picked, if not", World.Field);
        router.Add("GET", "/world/cycle", "On the world map (B-31): the cycle (year, years left, can it end, the seals, what its end gives, the last phase of an end seen) and ui_status",
            World.CycleStatus);
        router.Add("POST", "/world/cycle/end", "TEST AID (changes the profile's progress) (B-31): end the cycle as the player does: the calendar's button, the end's popup confirmed, " +
                                               "its animation and the new map played through (up to {timeout: 25} s). Refused before the storm unless {early: true}, and off a test profile " +
                                               "unless {force: true}", (request, respond) => mainThread.Run(World.CycleEnd(request, respond)));
        router.Add("POST", "/world/embark", "TEST AID (changes the profile's progress): start a settlement as the player does: the field's click (the open embark screen's field, " +
                                            "or {x, y, z}, or the nearest that can be picked, {biome} filters), then the embark screen's Embark button with what it shows (embark_set " +
                                            "first to choose), its question about unspent points confirmed. Refused as the button is off or while modifier rewards wait. " +
                                            "{preview: true} only opens the screen. Refused off a test profile unless {force: true}. Returns once the load has started; poll /state",
            (request, respond) => mainThread.Run(Embark.Start(request, respond)));

        // ---- the embark screen (B-29) ----
        router.Add("GET", "/embark", "The open embark screen: the field, the difficulties (as the dropdown shows them, which can be picked), the caravans (villagers, goods, " +
                                     "effects), the embark points (base, bonus, used, left, picks), what they buy (goods and effects offered and picked, each with its cost), " +
                                     "the town's name, the modifier rewards to pick, and whether Embark can be pressed and why not", Embark.Status);
        router.Add("POST", "/embark/open", "On the world map: open the embark screen for the field at {x, y, z} (or the nearest that can be picked, {biome} filters), as a click " +
                                           "on it; returns embark_status", (request, respond) => mainThread.Run(Embark.OpenRoute(request, respond)));
        router.Add("POST", "/embark/set", "TEST AID: the open embark screen's choices through its own controls: {difficulty} (name, display name or index; the dropdown), " +
                                          "{caravan} (index), {pick} and {unpick} (goods or effects by name, a list or comma-separated; each slot's button), {name} (the town's " +
                                          "name typed) or {random_name: true} (the dice). Refused as the screen refuses (points, picks)",
            (request, respond) => mainThread.Run(Embark.Set(request, respond)));
        router.Add("POST", "/embark/cancel", "The embark screen's Cancel, its question confirmed when points were spent", (request, respond) => mainThread.Run(Embark.Cancel(request, respond)));
        router.Add("POST", "/modifier_reward/pick", "TEST AID: on the world map, pick {reward} for the cycle's negative modifiers in its popup (the one the Embark button opens " +
                                                    "while any wait), through the slot's button", (request, respond) => mainThread.Run(Embark.PickModifierReward(request, respond)));

        // ---- progress and the Smoldering City (B-30) ----
        router.Add("GET", "/meta", "The profile's progress: level and experience, the meta currencies (now and this cycle), the highest difficulty won and the highest unlocked, " +
                                   "settlements played, and the features and bonuses MetaPerksService has on (trade routes, rainpunk, consumption control, haulers, embark points...)",
            Capital.MetaStatus);
        router.Add("GET", "/capital", "On the world map: the Smoldering City's structures and upgrades (price, rewards, required level, bought, can it be bought and why not); " +
                                      "by default the bought ones and each structure's next, {all: true} every one", Capital.Status);
        router.Add("POST", "/capital/buy", "TEST AID (changes the profile's progress): buy {upgrade} as the player does: into the citadel, its upgrades popup, the upgrade's " +
                                           "preview and its Buy button, then back out to the world map unless {stay: true}. Refused with the preview's reason. Off a test profile " +
                                           "unless {force: true}", (request, respond) => mainThread.Run(Capital.Buy(request, respond)));
        router.Add("POST", "/capital/leave", "Out of the Smoldering City to the world map, its upgrades popup closed first, as its close button does",
            (request, respond) => mainThread.Run(Capital.LeaveRoute(request, respond)));

        // ---- time ----
        router.Add("GET", "/time", "In a settlement: the game speed (scale, paused, the game's speeds) and the clock", _ => State.TimeStatus());
        router.Add("POST", "/time", "In a settlement: {pause: true|false} or {scale} (one of the game's speeds: 0, 1, 1.5, 2, 3) through the game's TimeScaleService, " +
                                    "as the speed buttons do. Refused silently while the game locks time (a popup); {force: true} pauses even where pausing is blocked", State.SetTime);

        // ---- leaving a settlement, its result (B-04, B-05) ----
        router.Add("POST", "/settlement/save_quit", "In a settlement: the game menu's Save & Quit (the settlement saved, then the main menu); returns once the menu is up. " +
                                                    "In the tutorial the game saves nothing there: refused unless {force: true}",
            (request, respond) => mainThread.Run(Session.SaveQuit(request, respond)));
        router.Add("POST", "/settlement/abandon", "TEST AID (ends the settlement as lost): the game menu's Abandon, its question confirmed; returns the result screen. " +
                                                  "Refused off a test profile unless {force: true}, and in a tutorial settlement",
            (request, respond) => mainThread.Run(Session.Abandon(request, respond)));
        router.Add("GET", "/result", "In a finished settlement: the result screen: won or lost, the game's words for it, experience, currencies gained, the score, its buttons",
            (_, respond) => mainThread.Run(Session.Result(respond)));
        router.Add("POST", "/result/continue", "The result screen's answer: {to: world} (default) its button back to the world map, waiting for the map; {to: keep_playing} " +
                                               "its Continue of a won settlement, the question confirmed. Returns ui_status (the world map's own popups)",
            (request, respond) => mainThread.Run(Session.Continue(request, respond)));

        // ---- test aids (B-03): the game's own debug console commands ----
        router.Add("POST", "/test/force", "TEST AID: in a settlement, {what}: trader (trader.arrive; {trader} names one), newcomers (newcomers.arrive), win (game.win: fills " +
                                          "the reputation bar), lose (game.loose: the abandon), orders or relics ({on}: debug.orders / debug.relics, every order or glade event " +
                                          "ready to complete). Refused off a test profile unless {force: true}", TestAids.Force);
        router.Add("POST", "/test/goods", "TEST AID: {good} (name, console id or display name) and {amount} into the main storage (good.add), or out with a negative " +
                                          "amount (good.remove). Refused off a test profile unless {force: true}", TestAids.Goods);
        router.Add("GET", "/test/commands", "The game's debug console commands (Quantum Console): name, parameters, description. {filter}", TestAids.Commands);
        router.Add("POST", "/test/command", "TEST AID: run one of the game's debug console commands, as typed into its console ({command}). " +
                                            "Refused off a test profile unless {force: true}", TestAids.Command);

        // ---- camera ----
        router.Add("GET", "/camera", "In a settlement: where the camera looks (a field: x and y), its rotation and zoom (0 far out, 1 close in), its target, " +
                                     "the fields at the screen's centre and corners, the map's size, and who holds the camera (a tutorial script)", CameraTools.Status);
        router.Add("POST", "/camera", "In a settlement: glide to {x, y} (a field) or {building} (id, or part of its name) through the game's focus request, as a click on " +
                                      "a glade's indicator does; and/or set {zoom} (0..1) and {rotation} (degrees about the vertical); or {reset: true}, the camera reset key. " +
                                      "Waits for the glide ({timeout: 15} s), then frees the camera. Refused while a tutorial script holds the camera unless {force: true}",
            (request, respond) => mainThread.Run(CameraTools.Look(request, respond)));

        // ---- events, running the clock (B-06) ----
        router.Add("GET", "/events", "What happened in the settlement, oldest first: {since} (an event id), {kinds} (a comma list, 'decision'), {limit: 100}. " +
                                     "Each: id, kind, whether it asks for a decision, the text, game time, year and season", Events.List);
        router.Add("POST", "/time/run", "In a settlement: run the clock at {speed: 3} until an event of {until} (a comma list of kinds; default 'decision') or " +
                                        "{max_game_seconds: 240} of game time, then pause. Answers at once; GET /time/run says when it has stopped", Events.Run.Start);
        router.Add("POST", "/time/fast", "In a settlement: TEST AID, never in a recorded settlement: the clock faster than the game's top speed: {scale} above 3, up to 20 " +
                                         "(Unity's time scale, the game's at 3). Over a year at 8x the villagers ate about a quarter less than at 3x (B-07). " +
                                         "Any change of speed or a pause ends it; {scale: 0} too", Fast.Post);
        router.Add("GET", "/time/run", "The run of the clock: active, the game time, what stopped it and the event", _ => Events.Run.Status());
        router.Add("POST", "/time/run/stop", "End the run of the clock and pause", _ => Events.Run.Stop());

        // ---- the game's data (B-08) ----
        router.Add("GET", "/data/buildings", "The game's buildings: the build menu's (or {all}), {category}, {type}, {here: true} only those this settlement's build menu offers; " +
                                             "each with cost, size, workplaces, what it makes, unlocked on the profile and here, how many are placed. {name} gives one in detail " +
                                             "(description, tags, recipes, house places and needs)", Data.Buildings);
        router.Add("GET", "/data/goods", "The game's goods by category ({category}, {all}): eatable, fuel, trade values, the amount stored here. {name} gives one in detail " +
                                         "(description, the buildings that make and use it, the races that need it)", Data.Goods);
        router.Add("GET", "/data/races", "Each race ({name} for one, {all}): needs with what serves them, specialities (building tags) with their effects, resolve, racial buildings, " +
                                         "unlocked on the profile, revealed here and how many villagers", Data.Races);
        router.Add("GET", "/data/recipes", "The recipes that make a {good}, use an {ingredient}, or belong to a {building}: inputs (each slot's alternatives), output, grade, " +
                                           "base time, with the buildings that have each; in a settlement also the workshops the game's recipes popup lists", Data.Recipes);
        router.Add("POST", "/data/recipes/popup", "In a settlement: open the game's recipes popup searched for a {good}, as a click on its HUD slot does, and return its rows " +
                                                  "as shown (goods, workshops). Close it with /ui/popup/close",
            (request, respond) => mainThread.Run(Data.OpenRecipesPopup(request, respond)));
        router.Add("GET", "/data/effect", "An effect (perk, cornerstone, modifier, building or villager effect) by {name}: model name, display name or part of one; " +
                                          "its text, kind, rarity, unlocked on the profile, held here. A list when several match", Data.Effect);
        router.Add("GET", "/data/difficulties", "Each difficulty: the modifiers it adds over the one below in the game's words ({name} for one with all its modifiers), " +
                                                "forest mysteries, embark points penalty, multipliers, unlocked on the profile, this settlement's", Data.Difficulties);
        router.Add("GET", "/effects", "In a settlement (B-09): the conditions the HUD's modifiers panel lists (field modifiers, world events, the biome's, the difficulty's) " +
                                      "and the perks in force ({hidden: true} adds those the HUD does not show), each with its text, stacks and where it came from", Rules.Effects);
        // ---- buildings (B-11) ----
        router.Add("GET", "/buildings", "In a settlement: every building ({building} filters, {roads: true} lists roads too): id, name with its number, type, field, size, rotation, " +
                                        "construction (goods delivered and needed), workers, idle, asleep", BuildingTools.List);
        router.Add("GET", "/building", "In a settlement: one building ({id}, or {building} when one matches) as its panel shows it: workers with their tasks in the game's words, " +
                                       "recipes (on, limit), storage, range, camp mode, the hearth's fire and hub level, a house's residents, construction", BuildingTools.Status);
        router.Add("POST", "/building/open", "In a settlement: open a building's panel ({id} or {building}) as a click on it does, the camera asked to look at it; " +
                                            "returns /building. Close it with /ui/popup/close or the Back key", (request, respond) => mainThread.Run(BuildingTools.Open(request, respond)));

        // ---- building (B-16) ----
        router.Add("GET", "/build/options", "In a settlement: what the build menu offers now by category ({category} filters): cost with what the storage holds, size, " +
                                            "built, limit, whether its slot can be picked and why not", ConstructionTools.Options);
        router.Add("POST", "/build/place", "In a settlement: place a build-menu {building} with its lowest corner at the field {x, y} ({rotation: 0..3}, default the last used " +
                                           "for it) through the game's own placing code, as a construction site; refused with the menu's or the field's reason. " +
                                           "Changes the settlement: test profiles only unless {force: true}", ConstructionTools.Place);
        router.Add("GET", "/build/find_spot", "In a settlement: the nearest fields where a build-menu {building} fits ({rotation}, else 0 and 1), around {near} (a building id " +
                                              "or name; default the main hearth) or {near_x, near_y}, within {radius: 12}, {count: 5}, {next_to_road}", ConstructionTools.FindSpot);
        router.Add("POST", "/build/move", "In a settlement: move building {id} to the field {x, y} ({rotation: 0..3}, default its own) through the game's own mover, " +
                                          "as its move button and a click on the field do; refused with the field's reason. " +
                                          "Changes the settlement: test profiles only unless {force: true}", ConstructionTools.Move);
        router.Add("POST", "/build/remove", "In a settlement: remove building {id}, or every building in {x, y, w, h} ({building} filters: Path for roads), as the destruction " +
                                            "mode's clicks do, each question confirmed; returns the goods refunded. " +
                                            "Changes the settlement: test profiles only unless {force: true}", (request, respond) => mainThread.Run(ConstructionTools.Remove(request, respond)));
        router.Add("POST", "/road/place", "In a settlement: a road from {x, y} to {to_x, to_y} along the path the game's road planner draws for that drag, or one field, " +
                                          "or {fields: [[x, y], ...]} as one click each; {road} names a road the menu offers (default the plain path). " +
                                          "Test profiles only unless {force: true}", (request, respond) => mainThread.Run(RoadTools.Place(request, respond)));
        router.Add("POST", "/field/place", "In a settlement: farm fields over the rectangle {x, y, w, h} as a drag of the farm field does (free grass under no fog); " +
                                           "returns the farms whose area holds them. Test profiles only unless {force: true}", RoadTools.PlaceFields);
        router.Add("POST", "/build/priority", "In a settlement: construction site {id}'s {priority} (-5 to 5), as its panel's buttons; {all: true} for every site of that building. " +
                                              "Test profiles only unless {force: true}", ConstructionTools.Priority);

        // ---- workers (B-18) ----
        router.Add("POST", "/workers/assign", "In a settlement: {race} into building {id}'s worker slots ({count: 1} empty ones from {slot: 0}; a {slot} held by another race " +
                                              "is given to {race}), as the slots' clicks with a race picked; without {race} the speciality race first. " +
                                              "Test profiles only unless {force: true}", (request, respond) => mainThread.Run(WorkerTools.Assign(request, respond)));
        router.Add("POST", "/workers/unassign", "In a settlement: building {id}'s worker in {slot} freed (a right click on the slot), or {all: true}. " +
                                                "Test profiles only unless {force: true}", WorkerTools.Unassign);
        router.Add("POST", "/workers/woodcutters", "In a settlement: the woodcutters' HUD button: {action}: add (right click), remove_one (middle), remove_all (left). " +
                                                   "Test profiles only unless {force: true}", WorkerTools.Woodcutters);

        // ---- production (B-19) ----
        router.Add("POST", "/recipe/set", "In a settlement: building {id}'s {recipe} (model name or the good it makes) as its panel's recipe slot sets it: {on}, {priority} " +
                                          "(0..3), {limit} (a workshop's local limit, 0 none) or {global_limit: true}, {ingredient} with {allowed} / {ingredient_priority}. The priority and " +
                                          "{allowed} are clicks in the building's panel (opened for them and closed after: the plus and minus, the ingredients menu); " +
                                          "{ingredient_priority} is written as the modifier-click writes it. " +
                                          "Test profiles only unless {force: true}", (request, respond) => mainThread.Run(ProductionTools.Set(request, respond)));
        router.Add("POST", "/recipe/global_limit", "In a settlement: the recipes popup's global limit for {good} ({limit}, 0 none), taken by every workshop recipe following it. " +
                                                   "Test profiles only unless {force: true}", ProductionTools.GlobalLimit);
        router.Add("POST", "/camp/mode", "In a settlement: camp {id}'s cutting {mode} (None, OnlyMarked, NoGlades, NoGladesAndOnlyMarked, OnlyMarkedGlades); {all: true} " +
                                         "for every camp. Test profiles only unless {force: true}", ProductionTools.CampMode);
        router.Add("POST", "/building/sleep", "In a settlement: building {id} put to sleep or woken ({sleep}), as its shortcut does. Test profiles only unless {force: true}",
            ProductionTools.Sleep);

        // ---- rainpunk (T-06) ----
        router.Add("GET", "/rainpunk", "In a settlement: every workshop with engines ({id} for one) as its panel's Rainpunk tab shows it: installed or the install price, " +
                                       "water, blight bar and cysts, each engine's level and perks", RainpunkTools.Status);
        router.Add("POST", "/rainpunk/install", "In a settlement: workshop {id}'s engines installed with its Rainpunk tab's button (panel and tab opened as clicks do). " +
                                                "Test profiles only unless {force: true}", (request, respond) => mainThread.Run(RainpunkTools.Install(request, respond)));

        // ---- trees and glades (B-20) ----
        router.Add("POST", "/trees/mark", "In a settlement: every tree in {x, y, w, h} ({good} for one kind, as the harvest panel picks) marked for cutting, or {unmark: true}; " +
                                          "{skip_glade_edge}. Test profiles only unless {force: true}", TreeTools.Mark);
        router.Add("POST", "/glade/path", "In a settlement: the fewest trees between the open land and a glade ({x, y} in or near it, else the nearest of {danger: None}), " +
                                          "marked ({mark: false} only lists them), with the camps in range of each. Test profiles only unless {force: true}", TreeTools.GladePath);

        // ---- glade events (B-21) ----
        router.Add("GET", "/relics", "In a settlement: the glade events ({id} for one, {all} with those under the fog) as their panel shows them: danger, decisions with goods " +
                                     "sets, rewards and working time, the effects while unsolved and the next step, workers, progress", RelicTools.List);
        router.Add("POST", "/relic/start", "In a settlement: glade event {id}'s {decision} and {goods: [{set, good}]} picked in its panel, then its Start (refused with the " +
                                           "button's tooltip). Test profiles only unless {force: true}", (request, respond) => mainThread.Run(RelicTools.Start(request, respond)));
        router.Add("POST", "/relic/cancel", "In a settlement: glade event {id}'s work stopped by its panel's Cancel. Test profiles only unless {force: true}",
            (request, respond) => mainThread.Run(RelicTools.Cancel(request, respond)));

        // ---- orders (B-22) ----
        router.Add("GET", "/orders", "In a settlement: every order slot as the orders popup shows it (not yet come, to pick with its options once drawn, running with " +
                                     "objectives, rewards and time left, completed, failed) and when the next comes", OrderTools.Status);
        router.Add("POST", "/order/options", "In a settlement: order {slot}'s Pick button: its options drawn, as the pick popup lists them. Test profiles only unless {force: true}",
            OrderTools.Options);
        router.Add("POST", "/order/pick", "In a settlement: the pick popup's choice of {option} for order {slot}. Test profiles only unless {force: true}", OrderTools.PickOption);
        router.Add("POST", "/order/deliver", "In a settlement: running order {slot}'s Deliver button, once every objective is done. Test profiles only unless {force: true}",
            OrderTools.Deliver);
        router.Add("POST", "/order/track", "In a settlement: running order {slot}'s track toggle ({on})", OrderTools.Track);

        // ---- picks (B-23) ----
        router.Add("GET", "/picks", "In a settlement: everything waiting for a choice: blueprints (options, reroll), the year's cornerstone (options, rerolls, the decline's " +
                                    "payoff), newcomers (groups, or when the next come)", PickTools.Status);
        router.Add("POST", "/pick/blueprint", "In a settlement: a blueprint chosen ({option} or {name}) in the reputation rewards popup, or {reroll: true}. " +
                                              "Test profiles only unless {force: true}", (request, respond) => mainThread.Run(PickTools.Blueprint(request, respond)));
        router.Add("POST", "/pick/cornerstone", "In a settlement: the cornerstone chosen ({option} or {name}) in its popup, {decline: true} for its payoff, or {reroll: true}; " +
                                                "at the cornerstone limit {remove} names the one the game's removal popup takes off. " +
                                                "Test profiles only unless {force: true}", (request, respond) => mainThread.Run(PickTools.Cornerstone(request, respond)));
        router.Add("POST", "/pick/wildcard", "In a settlement: the wildcard popup's {buildings} (as many as picks wait) clicked, then its Confirm. Test profiles only unless {force: true}",
            (request, respond) => mainThread.Run(PickTools.Wildcard(request, respond)));

        // ---- payments and the game's questions (B-35) ----
        router.Add("GET", "/payments", "In a settlement: each payment as the payments popup shows it: the goods asked, due date and time left, the penalty, can it be paid, " +
                                       "automatic payment", PaymentTools.Status);
        router.Add("POST", "/payments/pay", "In a settlement: {payment} paid with its slot's Pay button. Test profiles only unless {force: true}",
            (request, respond) => mainThread.Run(PaymentTools.Act(request, respond, pay: true)));
        router.Add("POST", "/payments/auto", "In a settlement: {payment}'s automatic payment set to {mode} (None, Instant, End) with its slot's dropdown. " +
                                             "Test profiles only unless {force: true}", (request, respond) => mainThread.Run(PaymentTools.Act(request, respond, pay: false)));
        router.Add("POST", "/ui/decision", "The game's question on screen (DecisionPopup) answered with its Confirm ({confirm: true}) or Cancel ({confirm: false}) button; " +
                                           "without {confirm} it says what it asks", (request, respond) => mainThread.Run(PaymentTools.Decision(request, respond)));
        router.Add("POST", "/pick/newcomers", "In a settlement: newcomers {group} chosen in the newcomers popup. Test profiles only unless {force: true}",
            (request, respond) => mainThread.Run(PickTools.NewcomersPick(request, respond)));

        // ---- the hearth (B-24) and the trader (B-25) ----
        router.Add("GET", "/hearth", "In a settlement: the main hearth ({id} another) as its panel shows it: fire, fuels (allowed, priority, burning time), firekeepers, " +
                                     "hub level and the next one's requirements, sacrifices (good per minute, level, maximum)", HearthTools.Status);
        router.Add("POST", "/hearth/fuel", "In a settlement: fuel {good} {allowed} and/or its {priority} (0..3), as the fuels panel sets them. " +
                                           "Test profiles only unless {force: true}", HearthTools.Fuel);
        router.Add("POST", "/hearth/sacrifice", "In a settlement: sacrifice {recipe} at {level} (0 stops it), as its button's picker sets it. " +
                                                "Test profiles only unless {force: true}", HearthTools.Sacrifice);
        router.Add("GET", "/trader", "In a settlement: the trader: here (what they sell and buy, at what value, the perks for sale, when they leave) or coming (when, " +
                                     "whether the arrival can be forced and at what impatience); whether trading is blocked", TradeTools.Get);
        router.Add("POST", "/trader/trade", "In a settlement: {sell} and {buy} ([{good, amount}]) set on the trader panel's offers, then its Confirm if its bar accepts. " +
                                            "Test profiles only unless {force: true}", (request, respond) => mainThread.Run(TradeTools.Trade(request, respond)));
        router.Add("POST", "/trader/perk", "In a settlement: the trader's {perk} (index) bought with its slot's click. Test profiles only unless {force: true}",
            (request, respond) => mainThread.Run(TradeTools.Perk(request, respond)));
        router.Add("POST", "/trader/call", "In a settlement: the empty trader panel's force button (its price goes to the impatience). Test profiles only unless {force: true}",
            (request, respond) => mainThread.Run(TradeTools.Call(request, respond)));

        // ---- run records (B-26) ----
        router.Add("GET", "/settlement/summary", "In a settlement: its record: biome, difficulty, races, time, result, reputation by source, the impatience at its worst, " +
                                                 "villagers lost, orders, glades and glade events, buildings, cornerstones, trade, and the score as the result screen counts it", RecordTools.Summary);

        // ---- villagers, resolve, needs (B-12) ----
        router.Add("GET", "/villagers", "In a settlement: villagers by race ({race} for one): count, free (no job), homeless, by profession", VillagerTools.Villagers);
        router.Add("GET", "/resolve", "In a settlement: each race's resolve as its race panel shows it: resolve, target, reputation threshold and rate, every effect with " +
                                      "villagers and average impact, favoured, leaving", VillagerTools.Resolve);
        router.Add("GET", "/needs", "In a settlement: each race's needs: allowed, villagers with it met, goods for it, average impact on resolve", VillagerTools.Needs);

        // ---- resolve levers (B-34) and the outlook (B-33) ----
        router.Add("GET", "/resolve/levers", "In a settlement: per race ({race} for one): resolve against its threshold, the race panel's favour button (can it be pressed, " +
                                             "its tooltip, the resolve it gives and costs, the cooldown), each need with met, allowed, impact and what serves it here; " +
                                             "consumption control and the raw food permits", LeverTools.Levers);
        router.Add("POST", "/resolve/favor", "In a settlement: press {race}'s favour button on its race panel ({stop: true}: the favoured race's), as a click does. " +
                                             "Refused as the button is greyed (cooldown, one race only, blocked)", (request, respond) => mainThread.Run(LeverTools.FavorRace(request, respond)));
        router.Add("POST", "/needs/permit", "In a settlement with consumption control: {race, need, on} one race's permit, {need, on} every race's, or {raw_food, on}, " +
                                            "as the consumption popup's toggles", LeverTools.Permit);
        router.Add("GET", "/outlook", "In a settlement: what waits for a decision now, and every deadline soonest first: the season's change and the next storm with its " +
                                      "forest mysteries, orders (next slot, a timed order's limit), glade events (next effects, work done), the trader, newcomers, the next " +
                                      "cornerstone, races losing villagers, food, fuel and the fire, the impatience's limit at its rate", OutlookTools.Outlook);

        // ---- goods and trends (B-13) ----
        router.Add("GET", "/goods", "In a settlement: the goods in store by category ({category}) with made and used per minute (the trends' last 30 ticks of 10 s), " +
                                    "food and fuel with the minutes they last; {good} for one good's amounts and operations tick by tick with their sources", GoodsTools.Status);
        router.Add("POST", "/goods/trends_popup", "In a settlement: open the game's trends popup on a {good} and pick the recent graph's segment for {tick} " +
                                                  "(default the latest); returns the operations panel's rows as shown", (request, respond) => mainThread.Run(GoodsTools.OpenTrendsPopup(request, respond)));

        // ---- alerts and news (B-14) ----
        router.Add("GET", "/alerts", "In a settlement: the alerts the game's monitors show on the HUD (no firekeeper, starvation, a cornerstone to pick...): severity, " +
                                     "text, description; {dismissed: true} keeps dismissed ones", AlertTools.Alerts);
        router.Add("GET", "/news", "In a settlement: the game's news log, newest first ({limit: 30}), with the building it concerns", AlertTools.News);

        // ---- the forest (B-15) ----
        router.Add("GET", "/hostility", "In a settlement: hostility as its HUD tooltip shows it: level, points and those to the next, multiplier, the resolve penalty, " +
                                        "each source with the game's label and its points", ForestTools.Hostility);
        router.Add("GET", "/forest_mysteries", "In a settlement: the forest mysteries this settlement drew: season, positive, the hostility level that brings each, " +
                                               "reached, in force now", ForestTools.Mysteries);
        router.Add("GET", "/glades", "In a settlement: the glades still undiscovered, nearest first ({limit: 20}): size, danger, distance, middle field; contents " +
                                     "only where an effect reveals them", ForestTools.Glades);

        // ---- the map (B-10) ----
        router.Add("GET", "/map", "In a settlement: the map's size, the hearth and main storage (fields), the open area's box (land with no tree and no fog), glades still undiscovered", MapTools.Status);
        router.Add("GET", "/map/text", "In a settlement: an area ({x, y, w, h}; default the open area) drawn as text, north at the top, with a legend: terrain, fog, trees, " +
                                       "deposits, lakes, springs, ore, roads, a letter per kind of building", MapTools.Text);
        router.Add("GET", "/map/fields", "In a settlement: each field of a small area ({x, y, w: 10, h: 10}, at most 600): terrain, fog, what stands on it, whether it is empty", MapTools.Fields);
        router.Add("GET", "/map/resources", "In a settlement: the resources under no fog: trees by kind (count, reachable, marked, charges), deposits, ore, lakes, springs", MapTools.Resources);
        router.Add("GET", "/data/biomes", "Each biome ({name} for one, {all} with the internal ones): seasons, its effects, tree and deposit goods, wanted goods, this settlement's", Data.Biomes);

        // ---- UI ----
        router.Add("GET", "/ui","Every open popup, top first (class, title, its texts and buttons, whether it pauses the game, how it would be closed), and what holds the game: " +
                                 "the clock's locks (TimeScaleService), the input's and the Back key's (InputService), what the Back key would trigger next, the loading screen, " +
                                 "the tutorial's phase", Ui.Status);
        router.Add("POST", "/ui/popup/close", "Close {popup} (a class name or part of one; default the top one) through its own Back, as the Back key, its back button " +
                                              "or a click outside it does, and wait for it to go. Refused for a popup that must be answered with one of its buttons",
            (request, respond) => mainThread.Run(Ui.Close(request, respond)));
        router.Add("GET", "/ui/buttons", "Active UI buttons with their labels, interactable flags and hierarchy paths. {text} filters by label or path", Buttons);
        router.Add("POST", "/ui/click", "Click a button by {text} (its label; exact match first, then substring) or {path}, waiting up to {timeout: 10} s (max 25) " +
                                        "for it to appear and become clickable. {force: true} clicks even if not interactable",
            (request, respond) => mainThread.Run(ClickWhenReady(request, respond)));

        // ---- capture / process ----
        router.Add("GET", "/screenshot", "The rendered frame as an image. {maxWidth: 1280, format: jpg|png, quality: 75}",
            (request, respond) => mainThread.Run(Screenshot.Capture(request, respond)));
        router.Add("POST", "/record/start", "Record the rendered frames as JPGs, one every {interval: 1} real seconds, {width: 960} wide, into {folder} " +
                                            "(default %TEMP%\\ats-recording\\<time>): for a video of a run", request => Recorder.Start(request, mainThread));
        router.Add("POST", "/record/stop", "Stop the recording; returns its folder and frame count", _ => Recorder.Stop());
        router.Add("GET", "/record", "The recording: active, folder, frames", _ => Recorder.Status());
        router.Add("POST", "/game/single_instance/release", "TEST AID: close this copy's single-instance mutex (Unity's Force Single Instance), so one more copy of the game can start " +
                                                            "beside it; game_launch does it for every running copy before it starts another", _ => SingleInstance.Release());
        router.Add("POST", "/game/quit", "Quit the game. If this session switched profiles, the profile the game started on is first made the one it opens next (startProfile)", (_, respond) =>
        {
            // The player's next start must open their own profile, whatever the tests switched to
            string startProfile = null;
            try
            {
                startProfile = Profiles.RestoreStartProfile();
            }
            catch (Exception e)
            {
                ControlPlugin.Log.LogError(e);
            }

            respond(HttpResponse.Json(new { quitting = true, startProfile }));
            mainThread.Run(QuitNextFrame());
        });
    }

    // ---- menu ----

    private static object Continue()
    {
        string phase = State.Phase();
        if (phase != "Menu")
        {
            throw new ApiException(409, $"not in the main menu (phase: {phase})");
        }

        // The menu's own button, so whatever the game (or a mod) hangs on it runs too
        LoadGameButton load = Object.FindObjectsOfType<LoadGameButton>().FirstOrDefault(b => b.isActiveAndEnabled)
                              ?? throw new ApiException(409, "the main menu has no active Continue button (LoadGameButton)");
        if (load.button == null || !load.button.IsInteractable())
        {
            throw new ApiException(409, "the Continue button is not clickable yet (a popup is open, or the menu is still animating in)");
        }

        bool loadsGame = load.HasActiveState();
        load.button.onClick.Invoke();
        return new { pressed = Label(load.button), loading = loadsGame ? "Game" : "WorldMap" };
    }

    // ---- UI ----

    internal static string Label(Button button)
    {
        if (button == null)
        {
            return "(gone)"; // destroyed: its screen closed
        }

        TMP_Text tmp = button.GetComponentInChildren<TMP_Text>();
        if (tmp != null && !string.IsNullOrWhiteSpace(tmp.text))
        {
            return tmp.text.Trim();
        }

        Text text = button.GetComponentInChildren<Text>();
        return text != null ? text.text.Trim() : "";
    }

    private static object Buttons(HttpRequest request)
    {
        string filter = request.Str("text");
        return Object.FindObjectsOfType<Button>()
            .Where(b => b.isActiveAndEnabled)
            .Select(b => new { label = Label(b), interactable = b.IsInteractable(), path = Json.Path(b.transform) })
            .Where(b => filter == null || b.label.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 || b.path.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
            .OrderBy(b => b.path)
            .ToList();
    }

    /// <summary>The one active button the request names, or null with the reason. Several matches is final: waiting will not help.</summary>
    private static Button FindButton(HttpRequest request, out string problem, out bool final)
    {
        Button[] buttons = Object.FindObjectsOfType<Button>().Where(b => b.isActiveAndEnabled).ToArray();
        Button[] matches;
        string path = request.Str("path");
        if (path != null)
        {
            matches = buttons.Where(b => Json.Path(b.transform) == path).ToArray();
        }
        else
        {
            string text = request.Str("text") ?? throw new ApiException(400, "give {text} or {path}");
            matches = buttons.Where(b => string.Equals(Label(b), text, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0)
            {
                matches = buttons.Where(b => Label(b).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
            }
        }

        final = matches.Length > 1;
        problem = matches.Length == 0 ? "no active button matches; see /ui/buttons" :
            matches.Length > 1 ? "several buttons match: " + string.Join(", ", matches.Select(b => $"'{Label(b)}' at {Json.Path(b.transform)}")) + ". Use {path}" : null;
        return matches.Length == 1 ? matches[0] : null;
    }

    /// <summary>Clicks the named button as soon as it exists and is interactable, checking every frame up to the timeout.</summary>
    private static IEnumerator ClickWhenReady(HttpRequest request, Action<HttpResponse> respond)
    {
        bool force = request.Bool("force", false);
        float timeout = Mathf.Clamp(request.Float("timeout", 10f), 0f, 25f);
        float start = Time.realtimeSinceStartup;

        while (true)
        {
            Button button = null;
            string problem = null;
            bool final = false;
            HttpResponse answer = null;
            try
            {
                button = FindButton(request, out problem, out final);
                if (button != null && !button.IsInteractable() && !force)
                {
                    problem = $"'{Label(button)}' is not interactable (locked for a moment, or the menu is still animating in)";
                }
                else if (button != null)
                {
                    string label = Label(button);
                    string path = Json.Path(button.transform);
                    button.onClick.Invoke();
                    answer = HttpResponse.Json(new { clicked = label, path, waited = Json.R(Time.realtimeSinceStartup - start) });
                }
            }
            catch (ApiException e)
            {
                answer = HttpResponse.Error(e.Status, e.Message);
            }
            catch (Exception e)
            {
                ControlPlugin.Log.LogError(e);
                answer = HttpResponse.Error(500, e.Message);
            }

            if (answer == null && (final || Time.realtimeSinceStartup - start >= timeout))
            {
                answer = HttpResponse.Error(button == null && !final ? 404 : 409, problem + (final ? "" : $" (waited {timeout:0.#} s)"));
            }

            if (answer != null)
            {
                respond(answer);
                yield break;
            }

            yield return null;
        }
    }

    private static IEnumerator QuitNextFrame()
    {
        yield return null;
        Application.Quit();
    }
}
