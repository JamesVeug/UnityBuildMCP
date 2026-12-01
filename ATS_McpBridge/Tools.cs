using System.Text.Json.Nodes;

namespace UnityMcp.Bridge;

/// <summary>The MCP tools. Each one is a thin wrapper over an ATS_Control route, plus a few that work on the process and log.</summary>
public sealed partial class Tools
{
    private sealed record Tool(string Name, string Description, JsonObject Schema, Func<JsonObject, Task<JsonObject>> Run);

    private sealed record Prop(string Name, string Type, string Description, bool Required = false, string[]? Enum = null, string ItemType = "string");

    private readonly Game m_Game;
    private readonly Dictionary<string, Tool> m_Tools = new();

    public Tools(Game game)
    {
        m_Game = game;
        Mods = new ModTools(game);

        // ---- process ----
        // Several copies of the game can run at once (instances; Game.cs): 1 is the mod manager profile's BepInEx on port 8775,
        // n >= 2 runs from BepInEx_Pn beside it on 8774 + n. Tools without `instance` act on the selected one (game_select_instance).
        Prop instanceProp = new("instance", "integer", "Which copy of the game: 1 = the profile's own BepInEx (port 8775), 2 = the second copy (8776, BepInEx_P2), and so on. " +
                                                        "Default: the selected instance (game_select_instance).");

        Prop excludeProp = new("exclude_plugins", "array", "Instance 2 or more, when it is started: plugins of the profile to leave out of this copy, by folder or file name or a part " +
                                                            "of one (e.g. a mod that breaks the game's current version). Its plugins folder then holds a junction to each of the others. " +
                                                            "Without it the copy runs every plugin of the profile.");
        Prop onlyProp = new("only_plugins", "array", "Instance 2 or more, when it is started: run only these plugins of the profile, by exact folder or file name " +
                                                      "(e.g. [\"ATS_API_Devs-API\", \"ATS_Control\"]: the playthrough's set, the user's choice 2026-11-29). " +
                                                      "Combines with exclude_plugins. Without either the copy runs every plugin of the profile.");

        Add("game_quickstart",
            "Get into the game from wherever it is: launch it if needed, wait for the main menu, switch to the test profile, then press Continue and wait for what it loads: " +
            "the settlement in progress, or the world map when there is none. Returns the steps taken and the state. Works on any instance and selects it.",
            QuickStart,
            excludeProp,
            onlyProp,
            new Prop("stay_in_menu", "boolean", "Stop at the main menu instead of pressing Continue (default false)."),
            new Prop("test_profile", "boolean", "Switch to the harness's test profile at the main menu first (default true). false stays on the profile in use: the player's own."),
            new Prop("profile", "string", "Which test profile (a name starting 'MCP Test'; default 'MCP Test'). 'MCP Test Tutorial' is the one that never skips the tutorial."),
            instanceProp,
            new Prop("timeout", "number", "Seconds to allow overall (default 300)."));

        Add("game_launch", "Start a copy of the game (Against the Storm.exe) if that instance is not running, select it, and wait for its control server to answer. " +
                           "The game starts as the mod manager starts it: Doorstop pointed at the profile's BepInEx, with Steam's launch environment. " +
                           "Instance 2 or more first creates or refreshes its folder BepInEx_Pn in the profile (junctions to BepInEx's core, plugins and patchers; " +
                           "its own config, with control port 8774 + n). Reports the process id.", Launch,
            instanceProp,
            excludeProp,
            onlyProp,
            new Prop("wait", "boolean", "Wait for the control server (default true)."),
            new Prop("timeout", "number", "Seconds to wait (default 180)."),
            new Prop("arguments", "string", "Extra command-line arguments for the game."));

        Add("game_quit", "Quit one instance through its control server (default: the selected one) and report when that process has exited, and which instances still run; " +
                         "with force, kill it if it has not exited after 20 seconds (or if the server does not answer). Other instances are left alone.", Quit,
            instanceProp,
            new Prop("force", "boolean", "Kill the process if a clean quit does not work (default false)."));

        Add("game_status", "Full state dump: the instances (process ids, ports, which is selected), then for the selected instance (or `instance`) its phase " +
                           "(Starting / Loading / Menu / WorldMap / Game), scene, loading screen, game version, what Continue would load, and the settlement in brief.", Status,
            instanceProp);

        Add("game_wait", "Wait until a condition holds, then return the state. `loaded` waits for any of Menu, WorldMap or Game with no loading screen.", Wait,
            new Prop("until", "string", "Condition to wait for.", true, ["server", "main_menu", "world_map", "in_game", "loaded", "loading"]),
            instanceProp,
            new Prop("timeout", "number", "Seconds (default 120)."));

        Add("game_select_instance", "Point later calls at another copy of the game: instance 1 (port 8775), 2 (8776, launched by game_launch {instance: 2}), and so on. " +
                                    "game_launch and game_quickstart select the instance they start.", SelectInstance,
            new Prop("instance", "integer", "Instance number."),
            new Prop("port", "integer", "Or the control server's port (instance n is on 8774 + n)."));

        Add("read_log", "Tail of an instance's BepInEx log (the plugins' and the game's Unity log): BepInEx\\LogOutput.log in the mod manager's profile for instance 1, " +
                        "BepInEx_Pn\\LogOutput.log for instance n. Default: the selected instance.", ReadLog,
            instanceProp,
            new Prop("lines", "integer", "How many lines (default 80)."),
            new Prop("filter", "string", "Only lines containing this text (case-insensitive)."));

        // ---- menu ----
        Add("menu_continue", "Press Continue on the main menu: loads the settlement in progress, or opens the world map when there is none. Returns at once; " +
                             "follow with game_wait {until: loaded}.", _ => Post("/menu/continue"));

        // ---- profiles, tutorial ----
        Add("profile_list", "The game's profiles: which is in use, whether it is a test profile (named 'MCP Test...'), each one's folder and whether it holds progress or a settlement, " +
                            "and the profile the game will open at its next start.", _ => Get("/profiles"));
        Add("profile_use_test", "From the main menu: switch to the harness's test profile (made if missing) and reload the menu. Tests play there, never on the player's own profile. " +
                                "The switch is not written to disk, and game_quit makes the player's profile the one the game opens next.",
            args => Post("/profiles/test", Pick(args, "name")),
            new Prop("name", "string", "The test profile's name; it must start with 'MCP Test' (default 'MCP Test'). Use another for a second copy of the game."));
        Add("profile_select", "From the main menu: switch to a profile by name or id and reload the menu (not written to disk).",
            args => Post("/profiles/select", Pick(args, "name", "id")),
            new Prop("name", "string", "The profile's name as profile_list shows it."),
            new Prop("id", "string", "Or its id."));
        Add("profile_reset", "TEST AID (deletes that profile's saves): from the main menu, wipe a test profile's progress and settlement with the game's own Clear, back to a new profile. " +
                             "Refused for any profile not named 'MCP Test...'.",
            args => Post("/profiles/reset", Pick(args, "name", "id")),
            new Prop("name", "string", "The test profile's name (default: the one in use)."),
            new Prop("id", "string", "Or its id."));
        Add("tutorial_status", "The profile's tutorial: active, its phase, what the tutorial's script waits for in words, which tutorial settlement this is, the tooltip on " +
                               "screen (text, pages, whether its button shows), what the script holds (clock, camera, input, Back), and each tutorial game: locked (the game's " +
                               "reason) and finished. The harness never moves the phase: pass each gate as a player does.", _ => Get("/tutorial"));
        Add("tutorial_texts", "Every tutorial tooltip the loaded scene holds, by phase, in the game's words: in a settlement all four tutorial games' " +
                              "(the same HUD carries them), on the world map its own tutorial's. What the tutorial says, for the playbook.", _ => Get("/tutorial/texts"));
        Add("tutorial_continue", "Press the tutorial tooltip's button, as its Continue key does: the next page, or the tooltip closed (a gate the script often waits for). " +
                                 "Waits for the button while the text types. Returns tutorial_status.",
            args => Post("/tutorial/continue", Pick(args, "timeout")),
            new Prop("timeout", "number", "Seconds to wait for the button (default 10, max 25)."));
        Add("tutorial_start", "TEST AID (changes the profile's progress): from the world map, start a tutorial settlement as the player does: the tutorials " +
                              "button's panel, the tutorial's slot, the game's question confirmed; then waits for the settlement to load. Refused with the slot's " +
                              "tooltip while it is locked (tutorial_status' games say which are). Refused off a test profile unless forced.",
            TutorialStart,
            new Prop("tutorial", "string", "1 to 4, its name (Tutorial 3) or its title (Hostility & Trade).", true),
            new Prop("force", "boolean", "Allow it on a profile that is not a test profile."),
            new Prop("timeout", "number", "Seconds to wait for the settlement (default 180)."));
        Add("tutorial_reset", "TEST AID: the game's reset of the tutorial (back to its first phase, the tutorial towns cleared), for another run. From the main menu or the " +
                              "world map; refused off a test profile unless forced.",
            args => Post("/tutorial/reset", Pick(args, "force")),
            new Prop("force", "boolean", "Allow it on a profile that is not a test profile."));
        Add("tutorial_skip", "TEST AID (changes the profile's progress): the options screen's Skip tutorial. A new profile is in the tutorial, which limits the world map. " +
                             "Refused off a test profile unless forced.",
            args => Post("/tutorial/skip", Pick(args, "force")),
            new Prop("force", "boolean", "Skip it on a profile that is not a test profile."));

        // ---- world map ----
        Add("world_status", "On the world map: the cycle as its calendar shows it (year, years left, whether it can end, the seals), then the fields a settlement can be " +
                            "started on now, nearest the last town first: biome, least difficulty, ring and distance from the last town, the modifiers within one field, " +
                            "the rewards as the field's tooltip prices them; the towns, and the embark screen's field when it is open.",
            args => Get("/world", Pick(args, "limit", "biome")),
            new Prop("limit", "integer", "How many fields to list (default 30)."),
            new Prop("biome", "string", "Only fields whose biome (name or display name) contains this."));
        Add("world_field", "On the world map: one field as its embark panel shows it: the biome's words, reputation to win and impatience to lose, experience, rewards, " +
                           "deposits and trees, the field's effects with their sources (modifiers, the biome, world events), the cycle's effects and goals, the seasonal " +
                           "effects at a difficulty; why it cannot be picked, if not.",
            args => Get("/world/field", Pick(args, "x", "y", "z", "difficulty")),
            new Prop("x", "integer", "The field's cubic x, from world_status.", true),
            new Prop("y", "integer", "Cubic y.", true),
            new Prop("z", "integer", "Cubic z.", true),
            new Prop("difficulty", "string", "Read at this difficulty (name, display name or index; default the one its tooltip uses)."));
        Add("world_cycle", "On the world map: the cycle (year, years left, can it end, the seals, what its end gives, the last phase of a cycle end seen) and ui_status.",
            _ => Get("/world/cycle"));
        Add("world_cycle_end", "TEST AID (changes the profile's progress): end the cycle as the player does: the calendar's button, the end's popup confirmed, its animation " +
                               "and the new map played through. Refused before the storm unless early, and off a test profile unless forced.",
            CycleEnd,
            new Prop("early", "boolean", "End it before the storm (years still left)."),
            new Prop("force", "boolean", "On a profile that is not a test profile."));
        Add("world_embark", "TEST AID (changes the profile's progress): start a settlement as the player does: the field's click (the open embark screen's field, or the one " +
                            "given, or the nearest that can be picked), then the embark screen's Embark button with what it shows (choose with embark_set first), its " +
                            "question about unspent points confirmed; then waits for the settlement to load. Refused as the button is off (the tutorial's tooltips, " +
                            "points overspent) or while modifier rewards wait (modifier_reward_pick). Refused off a test profile unless forced.",
            Embark,
            new Prop("x", "integer", "The field's cubic position (with y and z), from world_status. Default: the open embark screen's field, else the nearest that can be picked."),
            new Prop("y", "integer", "Cubic y."),
            new Prop("z", "integer", "Cubic z."),
            new Prop("biome", "string", "Or the nearest field whose biome name contains this."),
            new Prop("preview", "boolean", "Only open the embark screen for the field."),
            new Prop("force", "boolean", "Embark on a profile that is not a test profile."),
            new Prop("timeout", "number", "Seconds to wait for the settlement (default 180)."));

        // ---- the embark screen (B-29) ----
        Add("embark_status", "The open embark screen: the field, the difficulties as its dropdown shows them (which can be picked, each one's modifier and seasonal " +
                             "effects), the caravans (villagers by race, goods, effects), the embark points (base, bonus, used, left, picks of at most 5), what they buy " +
                             "(goods and effects offered and picked, with costs), the town's name, modifier rewards to pick, and whether Embark can be pressed and why not.",
            _ => Get("/embark"));
        Add("embark_open", "On the world map: open the embark screen for a field, as a click on it does; returns embark_status. The world map's tutorial waits for this " +
                           "at EmbarkIntro.",
            args => Post("/embark/open", Pick(args, "x", "y", "z", "biome")),
            new Prop("x", "integer", "The field's cubic x, from world_status. Default: the nearest field that can be picked."),
            new Prop("y", "integer", "Cubic y."),
            new Prop("z", "integer", "Cubic z."),
            new Prop("biome", "string", "Or the nearest field whose biome name contains this."));
        Add("embark_set", "TEST AID: choose on the open embark screen through its own controls: the difficulty (its dropdown), a caravan, goods and effects bought with " +
                          "embark points (each slot's button: pick from the offer, unpick from the picked), the town's name. Refused as the screen refuses. Returns " +
                          "what was done and embark_status.",
            args => Post("/embark/set", Pick(args, "difficulty", "caravan", "pick", "unpick", "name", "random_name", "force")),
            new Prop("difficulty", "string", "Name, display name or index, from embark_status."),
            new Prop("caravan", "integer", "The caravan's index, from embark_status."),
            new Prop("pick", "array", "Goods or effects to buy, by name or display name."),
            new Prop("unpick", "array", "Picked goods or effects to give back."),
            new Prop("name", "string", "The town's name, typed."),
            new Prop("random_name", "boolean", "Draw another name (the dice)."),
            new Prop("force", "boolean", "On a profile that is not a test profile."));
        Add("embark_cancel", "Close the embark screen with its Cancel (its question confirmed when points were spent).",
            _ => Post("/embark/cancel", new JsonObject()));
        Add("modifier_reward_pick", "TEST AID: pick a reward for the cycle's negative modifiers in its popup (the Embark button opens it while any wait; embark_status lists " +
                                    "the options), through the slot's button.",
            args => Post("/modifier_reward/pick", Pick(args, "reward", "force")),
            new Prop("reward", "string", "The reward's name or display name.", true),
            new Prop("force", "boolean", "On a profile that is not a test profile."));

        // ---- progress and the Smoldering City (B-30) ----
        Add("meta_status", "The profile's progress: level and experience, the meta currencies (now and this cycle), the highest difficulty won and unlocked, settlements " +
                           "played, and the features and bonuses MetaPerksService has on (trade routes, rainpunk, consumption control, haulers, embark points, caravans...).",
            _ => Get("/meta"));
        Add("capital_status", "On the world map: the Smoldering City's structures and their upgrades: price, rewards in the game's words, required level, bought, whether " +
                              "it can be bought and why not. By default the bought ones and each structure's next.",
            args => Get("/capital", Pick(args, "all")),
            new Prop("all", "boolean", "Every upgrade of every structure."));
        Add("capital_buy", "TEST AID (changes the profile's progress): buy a Smoldering City upgrade as the player does: into the citadel, its upgrades popup, the upgrade's " +
                           "preview and its Buy button, then back out to the world map (the world map's tutorial waits for that). Refused with the game's reason.",
            args => Post("/capital/buy", Pick(args, "upgrade", "stay", "force")),
            new Prop("upgrade", "string", "The upgrade's name or display name, from capital_status (a structure's display name means its next level).", true),
            new Prop("stay", "boolean", "Stay in the citadel afterwards."),
            new Prop("force", "boolean", "On a profile that is not a test profile."));
        Add("capital_leave", "Out of the Smoldering City to the world map (its upgrades popup closed first), as its close button does.",
            _ => Post("/capital/leave", new JsonObject()));

        // ---- settlement ----
        Add("settlement_status", "The settlement being played: calendar (year, season, seconds to the next season); reputation with its target, its sources so far " +
                                 "(orders, resolve, glade events) and the rate from resolve; the queen's impatience with its limit, rate per minute, minutes to the " +
                                 "limit at that rate and the grace period (both bars' HUD tooltips in the game's words); difficulty and biome; villagers by race, " +
                                 "buildings by kind, and the goods in the main storage. effects_status lists the rules in force.",
            args => Get("/settlement", Pick(args, "goods")),
            new Prop("goods", "string", "Only goods whose name contains this."));
        Add("effects_status", "In a settlement: the rules in force. The conditions the HUD's modifiers panel lists (the field's modifiers, world events, the biome's " +
                              "effects, the difficulty's modifiers) and every perk on the HUD's perks bar (cornerstones, rewards, ...), each with its text in the game's " +
                              "words, stacks, whether it helps, and its source where the settlement's state says it.",
            args => Get("/effects", Pick(args, "hidden")),
            new Prop("hidden", "boolean", "Also the perks the HUD does not show."));

        Add("time_status", "In a settlement: the game speed (scale, paused, whether pausing is blocked, the game's speeds) and the clock.", _ => Get("/time"));
        Add("time_set", "In a settlement: pause, unpause or set the game speed through the game's own TimeScaleService, as the speed buttons do. " +
                        "Nothing changes while the game locks time (a popup that stops the game).",
            args => Post("/time", Pick(args, "pause", "scale", "force")),
            new Prop("pause", "boolean", "true pauses, false unpauses (back to the speed before the pause)."),
            new Prop("scale", "number", "The speed: 0 (paused), 1, 1.5, 2 or 3."),
            new Prop("force", "boolean", "Pause even where the game blocks pausing."));

        // ---- the game's data (B-08) ----
        Prop allProp = new("all", "boolean", "Also the game's internal models (inactive, not in the build menu, a DLC not owned).");
        Add("data_buildings", "The game's buildings: by default the build menu's, each with category, type, size, base cost, workplaces, what it makes, " +
                              "whether the profile has it unlocked, whether this settlement's build menu offers it (unlockedHere) and how many are placed. " +
                              "With `name`, one building in detail: description, terrain, tags (specialisations), recipes (and this settlement's if effects changed them), " +
                              "a house's places and the needs it serves, storage and range. Works on the menu, the world map and in a settlement.",
            args => Get("/data/buildings", Pick(args, "name", "category", "type", "here", "all")),
            new Prop("name", "string", "One building: model name, display name or part of one."),
            new Prop("category", "string", "Only this build-menu category (part of its name, e.g. Industry, Food, Housing)."),
            new Prop("type", "string", "Only this kind: Workshop, Camp, Farm, GathererHut, House, Institution, Storage, Mine, ..."),
            new Prop("here", "boolean", "Only what this settlement's build menu offers."),
            allProp);
        Add("data_goods", "The game's goods by category: eatable, fuel (burning seconds), trader's sell and buy values, the amount in the main storage. With `name`, " +
                          "one good in detail: the game's description, the buildings that make and use it, the races that need it.",
            args => Get("/data/goods", Pick(args, "name", "category", "all")),
            new Prop("name", "string", "One good: model name, display name or part of one."),
            new Prop("category", "string", "Only this category (part of its name)."),
            allProp);
        Add("data_races", "Each race: its needs (complex foods, services, housing) with the buildings that serve each, its specialities (building tags it works better at) " +
                          "with their effects, initial resolve, racial buildings, and whether the profile has it, it is in this settlement and how many villagers.",
            args => Get("/data/races", Pick(args, "name", "all")),
            new Prop("name", "string", "One race (adds its description)."),
            allProp);
        Add("data_recipes", "Recipes by what they make (`good`), what they use (`ingredient`) or a `building`: inputs (one list per slot, each slot's alternatives), output, " +
                            "grade (stars 0-3), base seconds, and the buildings that have each with whether the profile and this settlement have them. In a settlement " +
                            "`recipesPopup` lists the workshops the game's recipes popup shows (standing ones with their switches and limits, then unlocked ones).",
            args => Get("/data/recipes", Pick(args, "good", "ingredient", "building", "all")),
            new Prop("good", "string", "The good made: model name, display name or part of one."),
            new Prop("ingredient", "string", "Or a good used as an ingredient."),
            new Prop("building", "string", "Or one building's recipes."),
            allProp);
        Add("recipes_popup", "In a settlement: open the game's recipes popup searched for a good, as a click on its slot in the HUD does, and return its rows as the player " +
                             "sees them (the good, its amount, its workshops: standing ones with their number, unbuilt ones marked). For checking data_recipes against " +
                             "the game's screen; close it with popup_close.",
            args => Post("/data/recipes/popup", Pick(args, "good")),
            new Prop("good", "string", "The good: model name, display name or part of one. Without it, the popup as the HUD's button opens it."));
        Add("data_effect", "An effect by name: a perk, cornerstone, difficulty modifier, building or villager effect. Its text in the game's words, kind, positive, rarity, " +
                           "whether the profile has it unlocked and whether this settlement holds it as a perk. Several matches give a list of names.",
            args => Get("/data/effect", Pick(args, "name", "limit")),
            new Prop("name", "string", "Model name, display name or part of one.", true),
            new Prop("limit", "integer", "How many to list when several match (default 40)."));
        Add("data_difficulties", "Each difficulty: the modifiers it adds over the one below in the game's words, forest mysteries per season (positive, negative), embark " +
                                 "points penalty, blight, reward and score multipliers, unlocked on the profile, this settlement's. With `name`, one with all its modifiers.",
            args => Get("/data/difficulties", Pick(args, "name")),
            new Prop("name", "string", "One difficulty: model name or display name (e.g. 'Prestige 1')."));
        Add("data_biomes", "Each biome: seasons' lengths, its own effects, the goods its trees and deposits give, wanted goods, this settlement's. With `name`, one with descriptions " +
                           "and starting goods.",
            args => Get("/data/biomes", Pick(args, "name", "all")),
            new Prop("name", "string", "One biome: model name, display name or part of one."),
            allProp);

        // ---- buildings (B-11) ----
        Add("buildings_list", "In a settlement: every building, standing or being built: id, name with its number (as the game shows it), type, field, size, rotation; " +
                              "while being built the goods delivered against those needed; workers in and places; idle (the game's flag) and asleep. Roads are counted, " +
                              "listed with roads: true.",
            args => Get("/buildings", Pick(args, "building", "roads")),
            new Prop("building", "string", "Only buildings whose model or display name contains this."),
            new Prop("roads", "boolean", "List the roads too."));
        Add("building_status", "In a settlement: one building as its panel shows it: each workplace's worker with their task in the game's words (the reason a building " +
                               "stands idle), recipes (on or off, limits), production storage, range, camp mode, the hearth's fire, fuel and hub level, a house's residents, " +
                               "construction progress and goods.",
            args => Get("/building", Pick(args, "id", "building")),
            new Prop("id", "integer", "The building's id (buildings_list)."),
            new Prop("building", "string", "Or its model or display name, when only one building matches."));
        Add("building_open", "In a settlement: open a building's panel as a click on it does (the camera asked to look at it), so a screenshot shows it; " +
                             "returns building_status.",
            args => Post("/building/open", Pick(args, "id", "building")),
            new Prop("id", "integer", "The building's id (buildings_list)."),
            new Prop("building", "string", "Or its model or display name, when only one building matches."));

        // ---- building (B-16) ----
        Prop forceProp = new("force", "boolean", "Allow it off a test profile.");
        Add("build_options", "In a settlement: what the build menu offers now, by category: each building's cost (with what the main storage holds), size, how many " +
                             "are built, its limit, whether its slot can be picked (and why not), and what it must stand on (a mine on ore, an extractor on a spring).",
            args => Get("/build/options", Pick(args, "category")),
            new Prop("category", "string", "Only this category (model or display name, or part of one)."));
        Add("build_place", "In a settlement: place a build-menu building as a construction site, its lowest corner at a field, through the game's own placing " +
                           "code (the plan, its placing events, the game's CanBePlaced, then ManualPlacingFinished). Builders then bring its goods and build it. " +
                           "Refused with the build menu's reason (locked, at its limit) or the field's (taken by what, fog, terrain). Test profiles only unless forced.",
            args => Post("/build/place", Pick(args, "building", "x", "y", "rotation", "force")),
            new Prop("building", "string", "Model name or display name (build_options).", true),
            new Prop("x", "integer", "The field of its lowest corner (build_find_spot).", true),
            new Prop("y", "integer", "Field y.", true),
            new Prop("rotation", "integer", "0 to 3; 1 and 3 swap the size. Default: the rotation last placed for it, as the game's plan starts."),
            forceProp);
        Add("build_find_spot", "In a settlement: the nearest fields where a build-menu building fits, found as the pointer finds them (a plan moved over the fields " +
                               "with the game's CanBePlaced), around a building or a field. Each spot is ready for build_place.",
            args => Get("/build/find_spot", Pick(args, "building", "near", "near_x", "near_y", "radius", "count", "rotation", "next_to_road", "out_of_hearth_range")),
            new Prop("building", "string", "Model name or display name.", true),
            new Prop("near", "string", "Around this building (id, or part of its name); default the main hearth."),
            new Prop("near_x", "integer", "Or around this field (with near_y)."),
            new Prop("near_y", "integer", "Field y."),
            new Prop("radius", "integer", "In fields, from the point to the building's middle (default 12, at most 40)."),
            new Prop("count", "integer", "How many spots (default 5, at most 30), nearest first."),
            new Prop("rotation", "integer", "Only this rotation (default: 0 and 1)."),
            new Prop("next_to_road", "boolean", "Only spots a road touches."),
            new Prop("out_of_hearth_range", "boolean", "For a house: also spots outside every lit hearth's range (a house there shelters nobody)."));
        Add("build_move", "In a settlement: move a building or construction site to another field, through the game's own mover (its move button, " +
                          "then a click on the field): paid for as the game pays, its workers sent back to work. Refused where it does not fit. " +
                          "Test profiles only unless forced.",
            args => Post("/build/move", Pick(args, "id", "x", "y", "rotation", "force")),
            new Prop("id", "integer", "The building's id (buildings_list).", true),
            new Prop("x", "integer", "The field of its new lowest corner (build_find_spot).", true),
            new Prop("y", "integer", "Field y.", true),
            new Prop("rotation", "integer", "0..3 (default its own)."),
            forceProp);
        Add("build_remove", "In a settlement: remove a building or construction site, or every one in an area (roads, farm fields), as the destruction mode's " +
                            "clicks do, the game's question confirmed with its own button; returns the goods refunded. Refused where the game refuses it. " +
                            "Test profiles only unless forced.",
            args => Post("/build/remove", Pick(args, "id", "x", "y", "w", "h", "building", "force")),
            new Prop("id", "integer", "The building's id (buildings_list)."),
            new Prop("x", "integer", "Or an area's lowest corner (with y, w, h)."),
            new Prop("y", "integer", "Area y."),
            new Prop("w", "integer", "Area width (default 1)."),
            new Prop("h", "integer", "Area height (default 1)."),
            new Prop("building", "string", "In an area, only these (model or display name, or part: Path for roads, Farm Field)."),
            forceProp);
        Add("road_place", "In a settlement: lay a road as the build menu's road does: a drag from one field to another takes the path the game's road planner " +
                          "draws (its seeker's A* path), the same field twice is one click, or fields lists clicks one by one. Each field the game's request " +
                          "accepts (allowed ground, no fog, empty or a lower road) becomes a road site; the rest come back with why. Test profiles only unless forced.",
            args => Post("/road/place", Pick(args, "x", "y", "to_x", "to_y", "fields", "road", "force")),
            new Prop("x", "integer", "The drag's first field."),
            new Prop("y", "integer", "Field y."),
            new Prop("to_x", "integer", "The drag's last field (default the first)."),
            new Prop("to_y", "integer", "Field y."),
            new Prop("fields", "array", "Instead of a drag: [[x, y], ...], each laid as one click."),
            new Prop("road", "string", "Which road (model or display name); default the build menu's plain path."),
            forceProp);
        Add("field_place", "In a settlement: farm fields over a rectangle, as a drag of the build menu's farm field: only free grass under no fog takes one " +
                           "(map_text's ','). Returns the farms whose working area holds them. Test profiles only unless forced.",
            args => Post("/field/place", Pick(args, "x", "y", "w", "h", "force")),
            new Prop("x", "integer", "The rectangle's lowest corner.", true),
            new Prop("y", "integer", "Corner y.", true),
            new Prop("w", "integer", "Width in fields (default 1, at most 30)."),
            new Prop("h", "integer", "Height in fields (default 1, at most 30)."),
            forceProp);
        Add("build_priority", "In a settlement: a construction site's priority (-5 to 5), as its panel's plus and minus; all: true for every site of that " +
                              "building, as with the modifier key held. Test profiles only unless forced.",
            args => Post("/build/priority", Pick(args, "id", "priority", "all", "force")),
            new Prop("id", "integer", "The site's id (buildings_list).", true),
            new Prop("priority", "integer", "-5 to 5.", true),
            new Prop("all", "boolean", "Every site of the same building."),
            forceProp);

        // ---- workers (B-18) ----
        Add("workers_assign", "In a settlement: put villagers of a race into a building's worker slots, as clicks on its slots with that race picked: the game " +
                              "picks which free villager. count fills that many empty slots from slot on; a single slot held by another race is given to this race. " +
                              "Without race: the race with the building's speciality first, then the one with the most free. Returns the slots and the free villagers " +
                              "by race (speciality marked). Test profiles only unless forced.",
            args => Post("/workers/assign", Pick(args, "id", "race", "count", "slot", "force")),
            new Prop("id", "integer", "The building's id (buildings_list).", true),
            new Prop("race", "string", "Race (model or display name)."),
            new Prop("count", "integer", "How many empty slots to fill (default 1)."),
            new Prop("slot", "integer", "The slot to start from, or the one slot to give to this race (building_status's place)."),
            forceProp);
        Add("workers_unassign", "In a settlement: free a building's worker (a right click on its slot), or all of them. Test profiles only unless forced.",
            args => Post("/workers/unassign", Pick(args, "id", "slot", "all", "force")),
            new Prop("id", "integer", "The building's id.", true),
            new Prop("slot", "integer", "The slot (building_status's place)."),
            new Prop("all", "boolean", "Every worker of the building."),
            forceProp);
        Add("workers_woodcutters", "In a settlement: the woodcutters' HUD button: add one woodcutter to the camp with the fewest (right click, the camps' speciality " +
                                   "race first), remove_one from the camp with the most (middle click), remove_all (left click). Test profiles only unless forced.",
            args => Post("/workers/woodcutters", Pick(args, "action", "force")),
            new Prop("action", "string", "add, remove_one or remove_all.", true),
            forceProp);

        // ---- production (B-19) ----
        Add("recipe_set", "In a settlement: change one of a building's recipes as its panel's recipe slot does: switch it on or off (any building with recipes: " +
                          "workshop, camp, gatherers' hut, farm crop, mine...), its priority (workshops and gatherers' huts, 0 to 3), a workshop recipe's limit " +
                          "(local; 0 none) or back to the global limit, and which ingredients it may use (allowed, priority 0 to 3). The priority and allowed are " +
                          "pressed in the building's panel as a player's clicks (it opens for them and closes again), so a mod hooking those clicks sees them; " +
                          "an ingredient's priority is written as the modifier-click writes it (the harness holds no key). Returns every recipe of the " +
                          "building with its ingredients. Test profiles only unless forced.",
            args => Post("/recipe/set", Pick(args, "id", "recipe", "on", "priority", "limit", "global_limit", "ingredient", "allowed", "ingredient_priority", "force")),
            new Prop("id", "integer", "The building's id (buildings_list).", true),
            new Prop("recipe", "string", "The recipe's model name or the good it makes (building_status's recipes); needed when it has several."),
            new Prop("on", "boolean", "Switch the recipe on or off."),
            new Prop("priority", "integer", "0 to 3."),
            new Prop("limit", "integer", "A workshop recipe's limit: production stops while the storage holds this much (0: no limit)."),
            new Prop("global_limit", "boolean", "Follow the good's global limit again (recipe_global_limit)."),
            new Prop("ingredient", "string", "A good in the recipe's ingredient slots."),
            new Prop("allowed", "boolean", "Whether the recipe may use that ingredient."),
            new Prop("ingredient_priority", "integer", "That ingredient's priority, 0 to 3 (also allows it)."),
            forceProp);
        Add("recipe_global_limit", "In a settlement: the recipes popup's global limit for a good: every workshop recipe making it that follows the global " +
                                   "limit takes it (0: none). Test profiles only unless forced.",
            args => Post("/recipe/global_limit", Pick(args, "good", "limit", "force")),
            new Prop("good", "string", "The good (model or display name).", true),
            new Prop("limit", "integer", "The limit (0: none).", true),
            forceProp);
        Add("camp_mode", "In a settlement: a camp's cutting mode, as its panel's toggles: None (any tree), OnlyMarked, NoGlades (no tree hiding a glade), " +
                         "NoGladesAndOnlyMarked, OnlyMarkedGlades; all: true for every camp. Test profiles only unless forced.",
            args => Post("/camp/mode", Pick(args, "id", "mode", "all", "force")),
            new Prop("id", "integer", "The camp's id.", true),
            new Prop("mode", "string", "None, OnlyMarked, NoGlades, NoGladesAndOnlyMarked or OnlyMarkedGlades.", true),
            new Prop("all", "boolean", "Every camp."),
            forceProp);
        Add("building_sleep", "In a settlement: put a building to sleep or wake it, as its shortcut does (refused where the game says it cannot sleep). " +
                              "Test profiles only unless forced.",
            args => Post("/building/sleep", Pick(args, "id", "sleep", "force")),
            new Prop("id", "integer", "The building's id.", true),
            new Prop("sleep", "boolean", "true to sleep, false to wake (default: the other way round)."),
            forceProp);
        Add("rainpunk_status", "In a settlement: every workshop with engines (or one) as its panel's Rainpunk tab shows it: whether the profile has rainpunk, " +
                               "the engines installed or their install price, the workshop's water (in storage, tanks, in the workshop), the blight bar and cysts, " +
                               "and each engine's level, requested level, water use and perks by level (T-06).",
            args => Get("/rainpunk", Pick(args, "id")),
            new Prop("id", "integer", "A workshop's id; default every workshop with engines."));
        Add("rainpunk_install", "In a settlement: install a workshop's engines with its Rainpunk tab's button, as a click does (the panel and tab opened, the price " +
                                "taken from the main storage). Tutorial 4 waits for this at InstallingEngines, on the panel it opened. Test profiles only unless forced.",
            args => Post("/rainpunk/install", Pick(args, "id", "force")),
            new Prop("id", "integer", "The workshop's id; default the only one with engines."),
            forceProp);

        // ---- trees and glades (B-20) ----
        Add("trees_mark", "In a settlement: mark the trees of an area for cutting, as the harvest panel's selector does (one kind of tree when good is given), " +
                          "or unmark them. Camps in an OnlyMarked mode cut only marked trees (camp_mode). Test profiles only unless forced.",
            args => Post("/trees/mark", Pick(args, "x", "y", "w", "h", "good", "unmark", "skip_glade_edge", "force")),
            new Prop("x", "integer", "The area's lowest corner.", true),
            new Prop("y", "integer", "Corner y.", true),
            new Prop("w", "integer", "Width (default 1, at most 60)."),
            new Prop("h", "integer", "Height (default 1, at most 60)."),
            new Prop("good", "string", "Only trees giving this good (model or display name)."),
            new Prop("unmark", "boolean", "Unmark instead."),
            new Prop("skip_glade_edge", "boolean", "Leave the trees beside a glade alone (the selector's modifier)."),
            forceProp);
        Add("glade_path", "In a settlement: the way to a glade: the fewest trees between the open land and it, marked for cutting (cutting the last, beside the " +
                          "glade, reveals it), with the camps whose range reaches each tree. Then camp_mode OnlyMarked (or OnlyMarkedGlades) so the woodcutters " +
                          "cut these. Test profiles only unless forced (mark: false only lists the trees).",
            args => Post("/glade/path", Pick(args, "x", "y", "danger", "mark", "force")),
            new Prop("x", "integer", "A field in or near the glade (glades_status's middle)."),
            new Prop("y", "integer", "Field y."),
            new Prop("danger", "string", "Without x, y: the nearest glade of this danger (default None, a small safe one; Negative, Dangerous, Forbidden)."),
            new Prop("mark", "boolean", "Mark the trees (default true); false only lists them."),
            forceProp);

        // ---- glade events (B-21) ----
        Add("relics_list", "In a settlement: the glade events (dangerous events, abandoned caches and camps, ruins) as their panel shows them: danger, state, each " +
                           "decision's goods sets (alternatives, the one picked, what the storage holds), rewards and working time, the effects the event lays on " +
                           "the settlement while unsolved and the next step's with its time, workers, progress and time left.",
            args => Get("/relics", Pick(args, "id", "all")),
            new Prop("id", "integer", "One event (its building id)."),
            new Prop("all", "boolean", "Also those still under the fog (by place only)."));
        Add("relic_start", "In a settlement: start a glade event as its panel does: the decision and one good per goods set picked in its slots, then its Start " +
                           "button, refused with the button's own reason (no workers, missing goods, no reward picked...). Workers come from workers_assign " +
                           "first where it has worker slots. Test profiles only unless forced.",
            args => Post("/relic/start", Pick(args, "id", "decision", "goods", "force")),
            new Prop("id", "integer", "The event's id (relics_list).", true),
            new Prop("decision", "string", "The decision's index or part of its label (default the one picked, else the first)."),
            new Prop("goods", "array", "[{set, good}]: the alternative to use for each goods set (default the picked ones)."),
            forceProp);
        Add("relic_cancel", "In a settlement: stop a glade event being worked on with its panel's Cancel: its goods go back to storage. Test profiles only unless forced.",
            args => Post("/relic/cancel", Pick(args, "id", "force")),
            new Prop("id", "integer", "The event's id.", true),
            forceProp);

        // ---- orders (B-22) ----
        Prop slotProp = new("slot", "integer", "The order's slot (orders_status).", true);
        Add("orders_status", "In a settlement: the orders as the orders popup shows its slots: not yet come (and in how long), to pick (its options once drawn), " +
                             "running (each objective's text and progress, whether it can be delivered, rewards, reputation, time left if it can fail, tracked), " +
                             "completed or failed; and when the next order comes.",
            args => Get("/orders"));
        Add("order_options", "In a settlement: press an order slot's Pick button: its options are drawn (as the pick popup lists them: objectives, rewards, " +
                             "reputation, a time limit). Until one is picked no other slot can be. Test profiles only unless forced.",
            args => Post("/order/options", Pick(args, "slot", "force")), slotProp, forceProp);
        Add("order_pick", "In a settlement: choose one of an order's options, as the pick popup's button does. Test profiles only unless forced.",
            args => Post("/order/pick", Pick(args, "slot", "option", "force")),
            slotProp,
            new Prop("option", "integer", "The option's index (order_options).", true),
            forceProp);
        Add("order_deliver", "In a settlement: deliver a running order with its Deliver button once every objective is done (the goods it asks for leave the " +
                             "storage); returns the reputation before and after. Refused with each objective's progress otherwise. Test profiles only unless forced.",
            args => Post("/order/deliver", Pick(args, "slot", "force")), slotProp, forceProp);
        Add("order_track", "In a settlement: a running order's track toggle (shown on the HUD).",
            args => Post("/order/track", Pick(args, "slot", "on")), slotProp, new Prop("on", "boolean", "Track it or not (default: the other way)."));

        // ---- picks (B-23) ----
        Add("picks_status", "In a settlement: everything waiting for the player's choice, in the game's words: blueprints at reputation rewards (each option's " +
                            "building, category and description; the reroll's price), the year's cornerstone (options with their effects, rerolls left, what " +
                            "declining pays), newcomers (each group's villagers and goods, or when the next come).",
            args => Get("/picks"));
        Add("pick_blueprint", "In a settlement: choose a blueprint in the game's reputation rewards popup (opened as its HUD marker opens it), or reroll the " +
                              "options. The popup moves on to the next waiting blueprint or closes. Test profiles only unless forced.",
            args => Post("/pick/blueprint", Pick(args, "option", "name", "reroll", "force")),
            new Prop("option", "integer", "The option's index (picks_status)."),
            new Prop("name", "string", "Or the building's model or display name."),
            new Prop("reroll", "boolean", "Reroll the options instead (where the popup shows the button)."),
            forceProp);
        Add("pick_cornerstone", "In a settlement: choose the year's cornerstone in the game's popup, decline it for its payoff, or reroll. At the cornerstone " +
                                "limit (picks_status' atLimit) the game asks which active cornerstone to remove: name it in 'remove'. Test profiles only unless forced.",
            args => Post("/pick/cornerstone", Pick(args, "option", "name", "decline", "reroll", "remove", "force")),
            new Prop("option", "integer", "The option's index (picks_status)."),
            new Prop("name", "string", "Or the cornerstone's model or display name."),
            new Prop("decline", "boolean", "Decline: take the payoff instead."),
            new Prop("reroll", "boolean", "Reroll the options."),
            new Prop("remove", "string", "At the limit: the active cornerstone the removal popup takes off (model or display name)."),
            forceProp);
        Add("pick_wildcard", "In a settlement: a wildcard blueprint pick (a reward that lets you choose any blueprint of the biome's wildcards): the buildings " +
                             "clicked in the game's wildcard popup, then its Confirm, which takes exactly as many as picks wait (picks_status' wildcardPicks and " +
                             "wildcardOptions). They are unlocked here at once. Test profiles only unless forced.",
            args => Post("/pick/wildcard", Pick(args, "buildings", "building", "force")),
            new Prop("buildings", "array", "The buildings (model or display names), as many as picks wait."),
            new Prop("building", "string", "Or one building, when one pick waits."),
            forceProp);

        // ---- payments and the game's questions (B-35) ----
        Add("payments_status", "In a settlement: each payment (goods an effect asks for by a date, with a penalty if unpaid) as the payments popup shows it: the " +
                               "goods and amount, the store's, due date and seconds left, the penalty in the game's words, whether it can be paid, automatic payment.",
            args => Get("/payments"));
        Add("payment_pay", "In a settlement: pay a payment now with its slot's Pay button in the payments popup. Test profiles only unless forced.",
            args => Post("/payments/pay", Pick(args, "payment", "force")),
            new Prop("payment", "integer", "The payment's index (payments_status).", true),
            forceProp);
        Add("payment_auto", "In a settlement: set a payment's automatic payment with its slot's dropdown: None (by hand), Instant (as soon as the goods are " +
                            "in store), End (at the due date, if they are). Test profiles only unless forced.",
            args => Post("/payments/auto", Pick(args, "payment", "mode", "force")),
            new Prop("payment", "integer", "The payment's index (payments_status).", true),
            new Prop("mode", "string", "None, Instant or End.", true, ["None", "Instant", "End"]),
            forceProp);
        Add("decision_answer", "Answer the game's yes-or-no question on screen (a DecisionPopup: a building's removal, an ethereal cornerstone, keeping a won " +
                               "settlement...) with its Confirm or Cancel button, so the game's code after the answer runs as for a player. Without 'confirm' " +
                               "it returns what the question asks.",
            args => Post("/ui/decision", Pick(args, "confirm")),
            new Prop("confirm", "boolean", "true presses Confirm, false Cancel."));
        Add("pick_newcomers", "In a settlement: choose a group of newcomers in the game's popup: its villagers join and its goods go to storage. Test profiles only unless forced.",
            args => Post("/pick/newcomers", Pick(args, "group", "force")),
            new Prop("group", "integer", "The group's index (picks_status).", true),
            forceProp);

        // ---- the hearth (B-24) and the trader (B-25) ----
        Add("hearth_status", "In a settlement: the hearth as its panel shows it: the fire (on, low, burning time left, last fuel), each fuel (allowed, priority, " +
                             "burning time, in storage), the firekeepers, the hub level and what the next level takes within its range, the sacrifices (good per " +
                             "minute, level, maximum, effect).",
            args => Get("/hearth", Pick(args, "id")),
            new Prop("id", "integer", "Another hearth than the main one."));
        Add("hearth_fuel", "In a settlement: allow or forbid burning a fuel and set its priority (0 to 3), as the hearth's fuels panel does. Test profiles only unless forced.",
            args => Post("/hearth/fuel", Pick(args, "good", "allowed", "priority", "force")),
            new Prop("good", "string", "The fuel (model or display name).", true),
            new Prop("allowed", "boolean", "May it burn."),
            new Prop("priority", "integer", "0 to 3."),
            forceProp);
        Add("hearth_sacrifice", "In a settlement: set a hearth sacrifice's level (0 stops it), as its button's picker does: it burns its good every minute while on " +
                                "and its effect stacks per level (against the storm's hostility, for one). Test profiles only unless forced.",
            args => Post("/hearth/sacrifice", Pick(args, "id", "recipe", "level", "force")),
            new Prop("recipe", "string", "The sacrifice (model or display name, or its good).", true),
            new Prop("level", "integer", "0 to its maximum.", true),
            new Prop("id", "integer", "Another hearth than the main one."),
            forceProp);
        Add("trader_status", "In a settlement: the trader: here (what they sell with the price of each, what they buy from the village with the value of each, " +
                             "the perks for sale with prices, when they leave) or coming (when, whether the arrival can be forced and the impatience it costs), " +
                             "and whether trading is blocked. Trading needs a trading post. 'glades' lists glade events whose panel is a trader's (the Golden " +
                             "Treasure Stag): with 'relic' this reads that trader instead.",
            args => Get("/trader", Pick(args, "relic")),
            new Prop("relic", "integer", "A glade event's id whose click opens a trader panel (trader_status' glades)."));
        Add("trader_trade", "In a settlement: trade with the trader through the trader panel: the goods to sell and to buy set on its offers, then its Confirm if " +
                            "its bar accepts (the village's goods worth at least the trader's). Returns the storage before and after. With 'relic', the glade " +
                            "event's trader. Test profiles only unless forced.",
            args => Post("/trader/trade", Pick(args, "sell", "buy", "relic", "force")),
            new Prop("sell", "array", "[{good, amount}] from the village."),
            new Prop("buy", "array", "[{good, amount}] from the trader."),
            new Prop("relic", "integer", "A glade event's trader instead of the trading post's (trader_status' glades)."),
            forceProp);
        Add("trader_buy_perk", "In a settlement: buy one of the trader's perks with amber, as its slot's click does; with 'relic', one of a glade event's trader. " +
                               "Test profiles only unless forced.",
            args => Post("/trader/perk", Pick(args, "perk", "relic", "force")),
            new Prop("perk", "integer", "The perk's index (trader_status).", true),
            new Prop("relic", "integer", "A glade event's trader instead of the trading post's."),
            forceProp);
        Add("trader_call", "In a settlement: call the trader early with the trader panel's force button; its price goes to the queen's impatience. Test profiles only unless forced.",
            args => Post("/trader/call", Pick(args, "force")), forceProp);

        // ---- run records (B-26) ----
        Add("settlement_summary", "In a settlement (also on its result screen): its record for RUNS.md: biome, difficulty, races, years, the result, reputation " +
                                  "by source, the impatience at its worst, villagers died, left and exiled, orders completed and failed, glades discovered and " +
                                  "glade events solved, buildings constructed by kind, cornerstones, trade value, and the score as the result screen counts it.",
            args => Get("/settlement/summary"));

        // ---- villagers, resolve, needs (B-12) ----
        Prop raceProp = new("race", "string", "One race (model, display or plural name); default every race present.");
        Add("villagers_status", "In a settlement: villagers by race: how many, free (no job), homeless, and how many in each profession.",
            args => Get("/villagers", Pick(args, "race")), raceProp);
        Add("resolve_status", "In a settlement: each race's resolve as the HUD's race panel shows it: resolve and the target it moves toward, the threshold above " +
                              "which it gives reputation and the reputation per minute now, every resolve effect on it (villagers touched, average impact, text), " +
                              "favoured, and how close it is to villagers leaving.",
            args => Get("/resolve", Pick(args, "race")), raceProp);
        Add("needs_status", "In a settlement: each race's needs (complex foods, services, housing, clothing): allowed (consumption control), villagers with it met, " +
                            "the goods in store for it, and its average impact on the race's resolve, as the race panel's slots show them.",
            args => Get("/needs", Pick(args, "race")), raceProp);

        // ---- resolve levers (B-34) ----
        Add("resolve_levers", "In a settlement: what can raise each race's resolve. Per race: resolve, target and the threshold for reputation; the race panel's favour " +
                              "button (can it be pressed, its tooltip, the resolve it gives the race and costs every other, the cooldown); each need with villagers that " +
                              "have it met, allowed, average and max impact, the goods in store, and what serves it here (buildings standing, unlocked but not built); " +
                              "consumption control (unlocked, blocked) and the raw food permits.",
            args => Get("/resolve/levers", Pick(args, "race")), raceProp);
        Add("resolve_favor", "In a settlement: press a race's favour button on its race panel, as a click does: the race gains resolve, every other race loses some " +
                             "(resolve_levers' favor says how much); pressed on the favoured race ({stop: true}) it ends, and a cooldown follows. Pressing another race " +
                             "while one is favoured ends that favour first (the cooldown then keeps the new one off). Refused with the button's tooltip when greyed.",
            args => Post("/resolve/favor", Pick(args, "race", "stop")),
            new Prop("race", "string", "The race to favour (model, display or plural name)."),
            new Prop("stop", "boolean", "End the present favour instead."));
        Add("needs_permit", "In a settlement, once consumption control is unlocked (a Smoldering City upgrade): forbid or allow a need's goods as the consumption " +
                            "popup's toggles do: {race, need, on} one race, {need, on} every race that has it, {raw_food, on} whether villagers may eat a raw food " +
                            "(keep it for cooking). A race denied what others get feels it as unfair treatment.",
            args => Post("/needs/permit", Pick(args, "race", "need", "raw_food", "on")),
            new Prop("race", "string", "One race; leave out for every race."),
            new Prop("need", "string", "The need (model name, its display name or its good)."),
            new Prop("raw_food", "string", "A raw food instead of a need (Eggs, Meat, Berries...)."),
            new Prop("on", "boolean", "true allows, false forbids.", true));

        // ---- the outlook (B-33) ----
        Add("outlook", "In a settlement: everything on a clock in one list. 'now': decisions waiting (picks, orders to pick or deliver, a race heading for its leaving " +
                       "threshold, the fire out, the storm on). 'coming': each deadline in game seconds, soonest first: the season's change and the next storm with " +
                       "the forest mysteries they bring, an order slot opening or a timed order failing, a glade event's next effects and its work done, the trader " +
                       "arriving or leaving, newcomers, the next cornerstone, a race's next villager leaving, food and fuel running out at the recent rate, the " +
                       "impatience reaching its limit at its present rate, and the win from resolve alone at its rate.",
            args => Get("/outlook"));

        // ---- goods and trends (B-13) ----
        Add("goods_status", "In a settlement: every good in store by category with its amount and what was made and used per minute over the last 5 minutes (the " +
                            "game's trends); food stored, eaten per minute and minutes left; the hearth's allowed fuels stored, burned per minute and minutes left. " +
                            "With `good`: that good's amount every 10 s and its storage operations tick by tick, each with the game's words for its source.",
            args => Get("/goods", Pick(args, "good", "category")),
            new Prop("good", "string", "One good in detail: model name, display name or part of one."),
            new Prop("category", "string", "Only this category (part of its name)."));
        Add("trends_popup", "In a settlement: open the game's trends popup on a good and pick a tick on its recent graph, as clicks do, and return the operations " +
                            "panel's rows as the player sees them: for checking goods_status against the game's screen. Close it with popup_close.",
            args => Post("/goods/trends_popup", Pick(args, "good", "tick")),
            new Prop("good", "string", "The good.", true),
            new Prop("tick", "integer", "A trend tick from goods_status {good} (default the latest)."));

        // ---- alerts and news (B-14) ----
        Add("alerts", "In a settlement: what needs attention, in the game's words: the alerts its monitors show on the HUD (no firekeeper, starvation, low food, " +
                      "a camp with nothing to cut, unresolved glade events, a cornerstone to choose, ...), most severe first, each with its HUD line and tooltip.",
            args => Get("/alerts", Pick(args, "dismissed")),
            new Prop("dismissed", "boolean", "Also the alerts the player dismissed."));
        Add("news", "In a settlement: the game's news log, newest first, each with its text and the building it concerns.",
            args => Get("/news", Pick(args, "limit")),
            new Prop("limit", "integer", "How many (default 30)."));

        // ---- the forest (B-15) ----
        Add("hostility_status", "In a settlement: the forest's hostility as its HUD tooltip shows it: level, points and what the next level takes, the multiplier, " +
                                "the resolve penalty per level, and each source (years, glades opened, woodcutters, villagers, the burning hearth, ...) with the " +
                                "game's label and the points it adds.", _ => Get("/hostility"));
        Add("forest_mysteries", "In a settlement: the forest mysteries (seasonal effects) this settlement drew: each with its text, season, whether it helps, the " +
                                "hostility level that brings it, whether that level is reached and whether it acts now.", _ => Get("/forest_mysteries"));
        Add("glades_status", "In a settlement: the glades still undiscovered, nearest the hearth first: size in fields, danger (None, Negative, Dangerous, " +
                             "Forbidden), distance, middle field (for map_text); what is inside only when an effect lets the player see it.",
            args => Get("/glades", Pick(args, "limit")),
            new Prop("limit", "integer", "How many (default 20)."));

        // ---- the map (B-10) ----
        Prop mapX = new("x", "integer", "The area's lowest field x.");
        Prop mapY = new("y", "integer", "The area's lowest field y.");
        Prop mapW = new("w", "integer", "Its width in fields.");
        Prop mapH = new("h", "integer", "Its height in fields.");
        Add("map_status", "In a settlement: the map's size, the hearth and the main storage with their fields, the open area (the land with no tree and no fog: the starting glade, opened glades, cut forest) as a box, " +
                          "how many glades are still undiscovered. Fields are the game's grid (x, y), as camera_look and map_text take them.",
            _ => Get("/map"));
        Add("map_text", "In a settlement: an area of the map drawn as text, north (+y) at the top, rows labelled with y and two header rows giving x, with a legend: sand " +
                        "and grass (buildable; grass fertile), water, fog, trees (marked ones upper case), deposits, lakes, springs, ore, roads, glade events, and a letter " +
                        "per kind of building (lower case while being built). The way to see where things are and where they fit. Default: the open area.",
            args => Get("/map/text", Pick(args, "x", "y", "w", "h")), mapX, mapY, mapW, mapH);
        Add("map_fields", "In a settlement: each field of a small area (default 10 x 10, at most 600 fields): terrain, fog, the building, tree, deposit, lake, spring or ore " +
                          "on it with ids and charges, and whether it is empty.",
            args => Get("/map/fields", Pick(args, "x", "y", "w", "h")), mapX, mapY, mapW, mapH);
        Add("map_resources", "In a settlement: the resources the player can see (under no fog): trees by kind (count, reachable, marked, charges, extra goods), deposits, ore, " +
                             "lakes and springs with their fields, charges left and whether villagers can reach them.",
            _ => Get("/map/resources"));

        // ---- events, running the clock ----
        Add("events", "What happened in the settlement, oldest first, from the game's own events: seasons and years, buildings finished, orders new / picked / " +
                      "completed / failed, newcomers, the trader arriving and leaving, glades revealed and their events solved, villagers new and gone, each " +
                      "reputation and impatience point, alerts, news, popups opened, a blueprint or cornerstone to pick, the result. decision: true marks what asks for a choice.",
            args => Get("/events", Pick(args, "since", "kinds", "limit")),
            new Prop("since", "integer", "Only events after this id (the 'last' of an earlier call)."),
            new Prop("kinds", "string", "A comma list of kinds, or 'decision' for those asking for a choice."),
            new Prop("limit", "integer", "At most this many, the latest (default 100)."));
        Add("time_fast", "TEST AID, never in a recorded settlement: run the clock faster than the game's top speed (Unity's time scale above 3, the game's own at 3), " +
                         "to reach a moment for a check sooner. Over a year at 8x the calendar, reputation, impatience, villagers and events matched 3x, but the " +
                         "villagers ate about a quarter less food: the playthrough runs at 3x. Any change of speed or a pause ends it.",
            args => Post("/time/fast", Pick(args, "scale")),
            new Prop("scale", "number", "Above 3, up to 20; 0 or 3 ends it.", true));
        Add("time_run", "In a settlement: run the clock until something happens that needs the player (by default any decision: newcomers, an order to pick, a " +
                        "blueprint or cornerstone to pick, the trader, a glade revealed, the result, a popup), then come back paused, with the events on the way. " +
                        "Also stops at max_game_seconds, or when a popup or script takes the clock (ui_status says what).",
            TimeRun,
            new Prop("until", "string", "A comma list of event kinds (see events), 'decision' (default) or 'any'."),
            new Prop("speed", "number", "The game's speed: 1, 1.5, 2 or 3 (default 3)."),
            new Prop("max_game_seconds", "number", "Stop after this much game time (default 240; a season is several minutes)."),
            new Prop("timeout", "number", "Real seconds to wait before stopping it (default 600)."));

        // ---- leaving a settlement, its result ----
        Add("settlement_save_quit", "In a settlement: the game menu's Save & Quit: the settlement is saved and the main menu opens; menu_continue goes back in. " +
                                    "Refused in the tutorial (the game saves nothing there) unless forced.",
            SaveQuit,
            new Prop("force", "boolean", "In the tutorial: quit anyway, abandoning the tutorial settlement."));
        Add("settlement_abandon", "TEST AID (ends the settlement as lost, which counts on the profile): the game menu's Abandon with its question confirmed. " +
                                  "Returns result_status. On a won settlement played on, the same button is Move On: back to the world map (waits for it, returns ui_status). " +
                                  "Refused off a test profile unless forced, and in a tutorial settlement.",
            Abandon,
            new Prop("force", "boolean", "Allow it on a profile that is not a test profile."));
        Add("result_status", "In a finished settlement: the result screen: won or lost, the game's header and text for it, experience gained, meta currencies, " +
                             "the score by part, and its buttons (back to the world map; keep playing a won one).",
            _ => Get("/result"));
        Add("result_continue", "Answer the result screen: back to the world map (waits for it, then returns ui_status with the world map's own popups, such as a " +
                               "level-up or rewards, to read and close with popup_close), or keep playing a won settlement.",
            ResultContinue,
            new Prop("to", "string", "world (default) or keep_playing.", false, ["world", "keep_playing"]));

        // ---- test aids ----
        Add("test_force", "TEST AID, never in a recorded settlement: make something happen now through the game's own debug console. trader: the next trader " +
                          "arrives (needs a trading post to trade); newcomers: the newcomers arrive; win: the reputation bar filled; lose: the abandon; orders / relics: " +
                          "every order / glade event ready to complete while on. Refused off a test profile unless forced.",
            args => Post("/test/force", Pick(args, "what", "trader", "on", "force")),
            new Prop("what", "string", "What to force.", true, ["trader", "newcomers", "win", "lose", "orders", "relics"]),
            new Prop("trader", "string", "trader: the trader's name (default the next main one)."),
            new Prop("on", "boolean", "orders, relics: on (default) or off."),
            new Prop("force", "boolean", "Allow it on a profile that is not a test profile."));
        Add("test_goods", "TEST AID, never in a recorded settlement: put goods into the main storage, or take them out with a negative amount (the debug console's good.add / good.remove).",
            args => Post("/test/goods", Pick(args, "good", "amount", "force")),
            new Prop("good", "string", "The good's name (e.g. '[Mat Raw] Wood'), console id, display name, or a part of one.", true),
            new Prop("amount", "integer", "How many; negative takes them out.", true),
            new Prop("force", "boolean", "Allow it on a profile that is not a test profile."));
        Add("test_command", "TEST AID: run any of the game's debug console commands (Quantum Console), as typed into its console, e.g. 'season.next' or 'reputation.add 2'. " +
                            "test_commands lists them. Refused off a test profile unless forced.",
            args => Post("/test/command", Pick(args, "command", "force")),
            new Prop("command", "string", "The command line.", true),
            new Prop("force", "boolean", "Allow it on a profile that is not a test profile."));
        Add("test_commands", "The game's debug console commands: name, parameters, description.",
            args => Get("/test/commands", Pick(args, "filter")),
            new Prop("filter", "string", "Only commands whose name or description contains this."));

        // ---- camera ----
        Add("camera_status", "In a settlement: where the camera looks (a field: x and y, as world x and z), its rotation and zoom (0 far out, 1 close in), " +
                             "the fields at the screen's centre and corners (what a screenshot shows), the map's size, and who holds the camera (a tutorial script).",
            _ => Get("/camera"));
        Add("camera_look", "In a settlement: move the camera so a screenshot shows a place. It glides to a field or a building through the game's own focus request " +
                           "(as a click on a glade's indicator does) and waits until it arrives, then frees the camera; zoom and rotation are set at once. " +
                           "Returns camera_status. Refused while a tutorial script holds the camera, unless forced.",
            args => Post("/camera", Pick(args, "x", "y", "building", "zoom", "rotation", "reset", "force", "timeout")),
            new Prop("x", "integer", "The field to look at: x (world x)."),
            new Prop("y", "integer", "The field to look at: y (world z)."),
            new Prop("building", "string", "Or a building: its id, or its name or a part of it (e.g. 'Storage', 'Hearth')."),
            new Prop("zoom", "number", "0 = as far out as the game allows, 1 = as close in."),
            new Prop("rotation", "number", "Degrees about the vertical."),
            new Prop("reset", "boolean", "The game's camera reset (its key): back to the settlement's start, no target."),
            new Prop("force", "boolean", "Move it even while a tutorial script holds the camera."),
            new Prop("timeout", "number", "Seconds to wait for the glide (default 15, max 25)."));

        // ---- UI ----
        Add("ui_status", "Every open popup, top first: its class, a guessed title, its texts and buttons, whether it pauses the game, and how popup_close would close it " +
                         "(null: it must be answered with one of its buttons). Also lists panels that act as popups without being one (a new settlement's " +
                         "SeasonEffectsInitialPanel, the forest mysteries). Then what holds the game: the clock's locks and pause (in a settlement), the input's locks, " +
                         "the Back key's targets (next first), the loading screen, and the tutorial's phase. Call it when a tool is refused or the clock does not run.",
            _ => Get("/ui"));
        Add("popup_close", "Close a popup through its own Back, as the Back key, its close button or a click outside it does, and wait for it to go. " +
                           "Returns ui_status afterwards. Refused for a popup that must be answered (ui_status shows back: null); answer those with ui_click.",
            args => Post("/ui/popup/close", Pick(args, "popup")),
            new Prop("popup", "string", "The popup's class name from ui_status, or part of it (default: the top one)."));
        Add("ui_list_buttons", "Active UI buttons with their labels, interactable flags and hierarchy paths. A settlement's HUD has hundreds: filter with `text`.",
            args => Get("/ui/buttons", Pick(args, "text")),
            new Prop("text", "string", "Only buttons whose label or path contains this."));
        Add("ui_click", "Click a UI button by its label (exact match first, then substring) or by hierarchy path. Waits (default 10 s) for the button to " +
                        "appear and become clickable.",
            args => Post("/ui/click", Pick(args, "text", "path", "force", "timeout")),
            new Prop("text", "string", "The button's label."),
            new Prop("path", "string", "The button's hierarchy path from ui_list_buttons, when labels are ambiguous or empty (icon buttons)."),
            new Prop("timeout", "number", "Seconds to wait for it to be clickable (default 10, max 25; 0 = fail at once)."),
            new Prop("force", "boolean", "Click even if the button is not interactable."));

        // ---- other mods' tools ----
        Add("mod_list", "Tools that other mods (BepInEx plugins) add through ATS_Control, with their input schemas and each mod's registration problems. " +
                        "They are also listed as tools of their own while the game runs; use mod_call if your client has not picked them up.",
            ModList);
        Add("mod_call", "Call a tool another mod registered (see mod_list) by its name, with its arguments; on the selected instance or the one given.",
            ModCall,
            new Prop("tool", "string", "The tool's name from mod_list.", true),
            new Prop("args", "object", "Its arguments, as its input schema in mod_list describes."),
            instanceProp);

        // ---- capture / raw ----
        Add("screenshot", "Capture the game's rendered frame and return it as an image. Also saved to a file whose path is returned.", Screenshot,
            new Prop("maxWidth", "integer", "Downscale to this width (default 1280)."),
            new Prop("format", "string", "jpg (default) or png.", false, ["jpg", "png"]),
            new Prop("quality", "integer", "JPEG quality 1-100 (default 75)."));
        Add("record_start", "Start recording the game's rendered frames as JPG files, one every interval real seconds (whether or not its window is on top), " +
                            "for a video of a run: join them afterwards with ffmpeg -framerate N -i frame_%05d.jpg.",
            args => Post("/record/start", Pick(args, "interval", "width", "folder")),
            new Prop("interval", "number", "Real seconds between frames (default 1)."),
            new Prop("width", "integer", "Frame width (default 960)."),
            new Prop("folder", "string", "Where to write the frames (default %TEMP%\\ats-recording\\<time>)."));
        Add("record_stop", "Stop recording the game's frames; returns the folder and how many frames were written.", args => Post("/record/stop"));
        Add("record_status", "The frame recording: active, folder, frames written.", args => Get("/record"));

        Add("game_api", "Call any ATS_Control route directly (GET / lists them), on the selected instance or the one given. For things the other tools do not cover.", Raw,
            new Prop("method", "string", "HTTP method.", true, ["GET", "POST"]),
            new Prop("path", "string", "Route path, e.g. /state.", true),
            new Prop("body", "object", "JSON body (POST), or query values (GET)."),
            instanceProp,
            new Prop("port", "integer", "Or the control server's port (8775 = instance 1, 8776 = instance 2)."));

        // The tools every game's harness has (UNITY_BUILD_MCP main: Core/Bridge/CoreTools.cs)
        AddCoreTools();
    }

    /// <summary>The tools mods register with ATS_Control. Program polls it and tells the client when the set changes.</summary>
    public ModTools Mods { get; }

    /// <summary>The built-in tools, then the mods' tools (fetched fresh; a mod tool named like a built-in one is left out, mod_call reaches it).</summary>
    public async Task<JsonArray> List()
    {
        JsonArray list = new();
        foreach (Tool tool in m_Tools.Values)
        {
            list.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["inputSchema"] = tool.Schema.DeepClone(),
            });
        }

        await Mods.Refresh(TimeSpan.FromSeconds(2));
        foreach (ModTools.Tool tool in Mods.TakeForListing().Values.Where(t => !m_Tools.ContainsKey(t.Name)).OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            JsonObject entry = new()
            {
                ["name"] = tool.Name,
                ["description"] = $"[{tool.Plugin} mod] {tool.Description}",
                ["inputSchema"] = tool.InputSchema.DeepClone(),
            };
            if (tool.ReadOnly)
            {
                entry["annotations"] = new JsonObject { ["readOnlyHint"] = true };
            }

            list.Add(entry);
        }

        return list;
    }

    public async Task<JsonObject> Call(string name, JsonObject args)
    {
        Func<JsonObject, Task<JsonObject>> run;
        if (m_Tools.TryGetValue(name, out Tool? tool))
        {
            run = tool.Run;
        }
        else if (await FindModTool(name) is { } modTool)
        {
            run = a => CallModTool(modTool, a);
        }
        else
        {
            return Error($"unknown tool '{name}'" + (Mods.Current.Count == 0 ? ". Mods' tools exist only while the game runs with those mods." : ""));
        }

        try
        {
            return await run(args);
        }
        catch (ToolException e)
        {
            return Error(e.Message);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[ats-mcp] {name} failed: {e}");
            return Error($"{e.GetType().Name}: {e.Message}");
        }
    }

    // ---- tool implementations ----

    private async Task<JsonObject> Launch(JsonObject args)
    {
        int instance = Target(args);
        m_Game.Selected = instance;
        string name = InstanceName(instance);
        bool alreadyRunning = m_Game.IsInstanceRunning(instance);
        List<string> steps = [];
        if (alreadyRunning)
        {
            steps.Add($"{name} was already running (pid {Pids(instance)})");
        }
        else
        {
            steps.AddRange(await ReleaseSingleInstance(instance));
            steps.AddRange(StartInstance(instance, Str(args, "arguments"), Strings(args, "exclude_plugins"), Strings(args, "only_plugins")));
        }

        if (!Bool(args, "wait", true))
        {
            return Text(string.Join("\n", steps) + $"\nSelected {name} (port {m_Game.PortOf(instance)}).");
        }

        DateTime deadline = DateTime.UtcNow.AddSeconds(Num(args, "timeout", 180));
        bool up = await WaitFor(() => m_Game.IsServerUp(instance), deadline);
        string pids = Pids(instance);
        steps.Add(up
            ? $"its control server answers at {m_Game.UrlOf(instance)}; process {(pids.Length > 0 ? pids : "not found")}; selected"
            : $"but the control server did not answer at {m_Game.UrlOf(instance)} in time (process {(pids.Length > 0 ? pids : "not running")}). Check read_log {{instance: {instance}}} for ATS_Control.");
        return up ? Text(string.Join("\n", steps)) : Error(string.Join("\n", steps));
    }

    /// <summary>
    /// Two copies at once: the game refuses a second copy while one holds Unity's single-instance mutex, so every copy that
    /// runs is asked to close its own (a test aid of the plugin's) before another starts. Says what it did.
    /// </summary>
    private async Task<List<string>> ReleaseSingleInstance(int starting)
    {
        List<string> steps = new();
        foreach (int other in m_Game.KnownInstances())
        {
            if (other == starting || !m_Game.IsInstanceRunning(other))
            {
                continue;
            }

            try
            {
                JsonNode? reply = await m_Game.Json(other, "POST", "/game/single_instance/release");
                bool released = reply?["released"]?.GetValue<bool>() ?? false;
                steps.Add(released
                    ? $"{InstanceName(other)} closed its single-instance mutex, so this copy can start beside it"
                    : $"{InstanceName(other)} holds no single-instance mutex (closed before)");
            }
            catch (Exception e)
            {
                steps.Add($"{InstanceName(other)} runs and could not be asked to allow another copy ({e.Message}): the game may refuse to start");
            }
        }

        return steps;
    }

    /// <summary>Starts an instance (refreshing BepInEx_Pn first for n &gt;= 2) and says what it did.</summary>
    private List<string> StartInstance(int instance, string? arguments, IReadOnlyList<string>? excludePlugins = null, IReadOnlyList<string>? onlyPlugins = null)
    {
        List<string> steps = new();
        if (!File.Exists(m_Game.ExePath))
        {
            throw new ToolException($"{m_Game.ExePath} not found. Set ATS_PATH to the game folder.");
        }

        if (instance >= 2)
        {
            steps.AddRange(m_Game.PrepareInstance(instance, excludePlugins, onlyPlugins).Select(s => $"BepInEx_P{instance}: {s}"));
        }
        else if (excludePlugins is { Count: > 0 } || onlyPlugins is { Count: > 0 })
        {
            throw new ToolException("exclude_plugins / only_plugins: instance 1 is the player's own profile and runs every plugin in it. Use instance 2 or more.");
        }

        System.Diagnostics.Process? started = m_Game.Launch(instance, arguments);
        steps.Add($"launched {InstanceName(instance)} from {m_Game.BepInExRoot(instance)} with Steam's launch environment (pid {started?.Id})");
        return steps;
    }

    private async Task<JsonObject> Quit(JsonObject args)
    {
        bool force = Bool(args, "force", false);
        int instance = Target(args);
        string name = InstanceName(instance);
        System.Diagnostics.Process[] processes = m_Game.ProcessesOf(instance);
        if (processes.Length == 0)
        {
            return Text($"{Capital(name)} is not running.{StillRunning()}");
        }

        foreach (System.Diagnostics.Process process in processes)
        {
            try
            {
                _ = process.Handle; // keep a handle from now, so the exit code can be read after it exits
            }
            catch (Exception)
            {
                // gone already
            }
        }

        string pids = string.Join(", ", processes.Select(p => p.Id));
        bool asked = false;
        try
        {
            asked = (await m_Game.Call(instance, "POST", "/game/quit")).Ok;
        }
        catch (GameUnreachableException)
        {
            // fall through to force
        }

        if (asked && await WaitFor(() => Task.FromResult(processes.All(Exited)), DateTime.UtcNow.AddSeconds(20)))
        {
            return Text($"{Capital(name)} quit (pid {pids}{ExitCodes(processes)}).{StillRunning()}");
        }

        if (!force)
        {
            return Error((asked
                ? $"Asked {name} to quit, but pid {pids} is still running after 20 s. Use force to kill it."
                : $"{Capital(name)}'s control server did not answer. Use force to kill pid {pids}.") + StillRunning());
        }

        int killed = m_Game.Kill(instance);
        return Text($"Killed {killed} process(es) of {name} (pid {pids}).{StillRunning()}");
    }

    private static bool Exited(System.Diagnostics.Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static string ExitCodes(System.Diagnostics.Process[] processes)
    {
        List<string> codes = new();
        foreach (System.Diagnostics.Process process in processes)
        {
            try
            {
                codes.Add(process.ExitCode.ToString());
            }
            catch (Exception)
            {
                // no handle from before it exited
            }
        }

        return codes.Count > 0 ? ", exit code " + string.Join(", ", codes) : "";
    }

    /// <summary>" Still running: instance 1 (pid 123)." or " No other copy of the game is running."</summary>
    private string StillRunning()
    {
        List<string> running = m_Game.ProcessesWithInstance()
            .GroupBy(p => p.Instance)
            .OrderBy(g => g.Key)
            .Select(g => $"instance {g.Key} (port {m_Game.PortOf(g.Key)}, pid {string.Join(", ", g.Select(p => p.Process.Id))})")
            .ToList();
        return running.Count > 0 ? " Still running: " + string.Join("; ", running) + "." : " No copy of the game is running now.";
    }

    private string Pids(int instance) => string.Join(", ", m_Game.ProcessesOf(instance).Select(p => p.Id));

    private static string InstanceName(int instance) => instance == 1 ? "the game (instance 1)" : $"instance {instance}";

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>The instance a call names (instance, or port), else the selected one.</summary>
    private int Target(JsonObject args)
    {
        if (args["instance"] != null)
        {
            int instance = (int)Num(args, "instance", 0);
            return instance >= 1 ? instance : throw new ToolException("instance: give 1, 2, ...");
        }

        return args["port"] != null ? m_Game.InstanceOfPort((int)Num(args, "port", 0)) : m_Game.Selected;
    }

    private async Task<JsonObject> Status(JsonObject args)
    {
        int instance = Target(args);
        JsonArray instances = new();
        Dictionary<int, List<int>> pids = m_Game.ProcessesWithInstance()
            .GroupBy(p => p.Instance)
            .ToDictionary(g => g.Key, g => g.Select(p => p.Process.Id).ToList());
        foreach (int n in m_Game.KnownInstances())
        {
            List<int> ids = pids.GetValueOrDefault(n) ?? [];
            instances.Add(new JsonObject
            {
                ["instance"] = n,
                ["port"] = m_Game.PortOf(n),
                ["selected"] = n == m_Game.Selected,
                ["running"] = ids.Count > 0,
                ["pids"] = new JsonArray(ids.Select(id => (JsonNode)id).ToArray()),
                ["serverUp"] = ids.Count > 0 && await m_Game.IsServerUp(n),
                ["log"] = m_Game.LogPath(n),
            });
        }

        JsonObject result = new()
        {
            ["instance"] = instance,
            ["processRunning"] = pids.ContainsKey(instance),
            ["controlServer"] = m_Game.UrlOf(instance),
            ["instances"] = instances,
        };

        try
        {
            result["state"] = await m_Game.Json(instance, "GET", "/state");
        }
        catch (ToolException e)
        {
            result["state"] = null;
            result["error"] = e.Message;
        }

        return Json(result);
    }

    private async Task<JsonObject> QuickStart(JsonObject args)
    {
        int instance = Target(args);
        m_Game.Selected = instance;
        DateTime deadline = DateTime.UtcNow.AddSeconds(Num(args, "timeout", 300));
        List<string> steps = new();

        if (!m_Game.IsInstanceRunning(instance))
        {
            steps.AddRange(await ReleaseSingleInstance(instance));
            steps.AddRange(StartInstance(instance, null, Strings(args, "exclude_plugins"), Strings(args, "only_plugins")));
        }
        else
        {
            steps.Add($"{InstanceName(instance)} was already running (pid {Pids(instance)})");
        }

        if (!await WaitFor(() => m_Game.IsServerUp(instance), deadline))
        {
            return Error(Steps(steps, $"the control server did not answer at {m_Game.UrlOf(instance)}. Check read_log for ATS_Control."));
        }

        steps.Add("control server is up");

        JsonNode? state = null;
        async Task<string> Phase()
        {
            state = await m_Game.Json(instance, "GET", "/state");
            return state?["phase"]?.GetValue<string>() ?? "";
        }

        if (!await WaitFor(async () => await Phase() is "Menu" or "WorldMap" or "Game", deadline))
        {
            return Error(Steps(steps, $"the game did not reach the menu (phase: {state?["phase"]}). {state?.ToJsonString()}"));
        }

        string phase = state?["phase"]?.GetValue<string>() ?? "";
        steps.Add($"phase: {phase}, profile: {state?["profile"]}");
        string? wantedProfile = Str(args, "profile");
        if (Bool(args, "test_profile", true) && (wantedProfile != null
                ? !string.Equals(state?["profile"]?.GetValue<string>(), wantedProfile, StringComparison.OrdinalIgnoreCase)
                : state?["onTestProfile"]?.GetValue<bool>() != true))
        {
            if (phase != "Menu")
            {
                return Error(Steps(steps, $"the game is on the player's profile '{state?["profile"]}' and not in the main menu, where profiles change. " +
                                          "Quit to the menu first, or pass test_profile: false to stay on that profile."));
            }

            JsonNode? switched = await m_Game.Json(instance, "POST", "/profiles/test", wantedProfile != null ? new JsonObject { ["name"] = wantedProfile } : new JsonObject());
            steps.Add($"switched to the test profile '{switched?["profile"]}'" + (switched?["created"]?.GetValue<bool>() == true ? " (created)" : ""));
            await Phase();
        }

        if (phase == "Menu" && !Bool(args, "stay_in_menu", false))
        {
            // A profile's first menu opens What's New, which keeps Continue from being clicked: closed through its own Back
            for (int i = 0; i < 3; i++)
            {
                JsonNode? ui = await m_Game.Json(instance, "GET", "/ui");
                if (ui?["popups"] is not JsonArray popups || popups.Count == 0)
                {
                    break;
                }

                await m_Game.Json(instance, "POST", "/ui/popup/close", new JsonObject());
                steps.Add($"closed the menu's popup {popups[0]?["popup"]}");
            }

            // The Continue button unlocks a moment after the menu shows
            JsonNode? pressed = null;
            string? problem = null;
            bool ok = await WaitFor(async () =>
            {
                Game.Reply reply = await m_Game.Call(instance, "POST", "/menu/continue", new JsonObject());
                problem = reply.Ok ? null : Game.ErrorText(reply);
                pressed = reply.Ok ? reply.Json : null;
                return reply.Ok;
            }, DateTime.UtcNow.AddSeconds(20) < deadline ? DateTime.UtcNow.AddSeconds(20) : deadline, 1000);
            if (!ok)
            {
                return Error(Steps(steps, $"Continue could not be pressed: {problem}"));
            }

            steps.Add($"pressed Continue (loading {pressed?["loading"]})");
            await Task.Delay(1500); // the loading screen comes up a moment after the press
            if (!await WaitFor(async () => await Phase() is "WorldMap" or "Game", deadline))
            {
                return Error(Steps(steps, $"the load did not finish (phase: {state?["phase"]}). {state?.ToJsonString()}"));
            }

            steps.Add($"phase: {state?["phase"]}");
        }

        return Text(string.Join("\n", steps) + "\n" + state?.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    private async Task<JsonObject> Embark(JsonObject args)
    {
        JsonNode? started = await m_Game.Json("POST", "/world/embark", Pick(args, "x", "y", "z", "biome", "preview", "force"));
        if (started?["embarked"]?.GetValue<bool>() != true)
        {
            return Json(started);
        }

        DateTime deadline = DateTime.UtcNow.AddSeconds(Num(args, "timeout", 180));
        JsonNode? state = null;
        await Task.Delay(1500); // the loading screen comes up a moment after the press
        bool ok = await WaitFor(async () =>
        {
            state = await m_Game.Json("GET", "/state");
            return state?["phase"]?.GetValue<string>() == "Game";
        }, deadline);
        JsonObject result = new() { ["embark"] = started.DeepClone(), ["inSettlement"] = ok, ["state"] = state?.DeepClone() };
        return ok ? Json(result) : Error("The settlement did not load in time. " + result.ToJsonString());
    }

    /// <summary>A tutorial settlement started from the world map's tutorials button; the route answers once the load has started.</summary>
    private async Task<JsonObject> TutorialStart(JsonObject args)
    {
        JsonNode? started = await m_Game.Json("POST", "/tutorial/start", Pick(args, "tutorial", "force"));
        if (started?["started"]?.GetValue<bool>() != true)
        {
            return Json(started);
        }

        DateTime deadline = DateTime.UtcNow.AddSeconds(Num(args, "timeout", 180));
        JsonNode? state = null;
        await Task.Delay(1500);
        bool ok = await WaitFor(async () =>
        {
            state = await m_Game.Json("GET", "/state");
            return state?["phase"]?.GetValue<string>() == "Game";
        }, deadline);
        JsonObject result = new() { ["start"] = started.DeepClone(), ["inSettlement"] = ok, ["state"] = state?.DeepClone() };
        return ok ? Json(result) : Error("The tutorial settlement did not load in time. " + result.ToJsonString());
    }

    /// <summary>The cycle's end; the route waits up to 25 s for the animation, this waits on for it if needed.</summary>
    private async Task<JsonObject> CycleEnd(JsonObject args)
    {
        JsonNode? ended = await m_Game.Json("POST", "/world/cycle/end", Pick(args, "early", "force"));
        if (ended?["error"] != null || ended?["ended"]?.GetValue<bool>() == true)
        {
            return Json(ended);
        }

        DateTime deadline = DateTime.UtcNow.AddSeconds(60);
        JsonNode? cycle = null;
        bool ok = await WaitFor(async () =>
        {
            cycle = await m_Game.Json("GET", "/world/cycle");
            return cycle?["cycle"]?["lastEndPhase"]?.GetValue<string>() == "AnimationEnded";
        }, deadline);
        JsonObject result = new() { ["end"] = ended?.DeepClone(), ["ended"] = ok, ["now"] = cycle?.DeepClone() };
        return ok ? Json(result) : Error("The cycle's end did not finish in time. " + result.ToJsonString());
    }

    /// <summary>The game menu's Save &amp; Quit; the route answers once the menu's load has started, this waits for the menu.</summary>
    private async Task<JsonObject> SaveQuit(JsonObject args)
    {
        JsonNode? started = await m_Game.Json("POST", "/settlement/save_quit", Pick(args, "force"));
        DateTime deadline = DateTime.UtcNow.AddSeconds(Num(args, "timeout", 120));
        JsonNode? state = null;
        bool ok = await WaitFor(async () =>
        {
            state = await m_Game.Json("GET", "/state");
            return state?["phase"]?.GetValue<string>() == "Menu";
        }, deadline);
        JsonObject result = new() { ["saveQuit"] = started?.DeepClone(), ["inMenu"] = ok, ["state"] = state?.DeepClone() };
        return ok ? Json(result) : Error("The main menu did not come in time. " + result.ToJsonString());
    }

    /// <summary>time_run: the plugin pauses the game at the stop; this waits for it, and pauses on its own timeout.</summary>
    private async Task<JsonObject> TimeRun(JsonObject args)
    {
        JsonNode? started = await m_Game.Json("POST", "/time/run", Pick(args, "until", "speed", "max_game_seconds"));
        long from = started?["from"]?.GetValue<long>() ?? 0;
        DateTime deadline = DateTime.UtcNow.AddSeconds(Num(args, "timeout", 600));
        JsonNode? status = started;
        bool stopped = await WaitFor(async () =>
        {
            status = await m_Game.Json("GET", "/time/run");
            return status?["active"]?.GetValue<bool>() == false;
        }, deadline);
        if (!stopped)
        {
            status = await m_Game.Json("POST", "/time/run/stop");
        }

        JsonNode? events = await m_Game.Json("GET", "/events", new JsonObject { ["since"] = from, ["limit"] = 200 });
        return Json(new JsonObject { ["run"] = status?.DeepClone(), ["timedOut"] = !stopped, ["events"] = events?["events"]?.DeepClone() });
    }

    /// <summary>The game menu's Abandon; on a finished settlement its Move On, which loads the world map: then this waits for it.</summary>
    private async Task<JsonObject> Abandon(JsonObject args)
    {
        JsonNode? answer = await m_Game.Json("POST", "/settlement/abandon", Pick(args, "force"));
        if (answer?["movingOn"]?.GetValue<bool>() != true)
        {
            return Json(answer);
        }

        DateTime deadline = DateTime.UtcNow.AddSeconds(Num(args, "timeout", 120));
        bool ok = await WaitFor(async () => (await m_Game.Json("GET", "/state"))?["phase"]?.GetValue<string>() == "WorldMap", deadline);
        await Task.Delay(2000);
        JsonNode? ui = await m_Game.Json("GET", "/ui");
        JsonObject result = new() { ["movedOn"] = ok, ["ui"] = ui?.DeepClone() };
        return ok ? Json(result) : Error("The world map did not come in time. " + result.ToJsonString());
    }

    /// <summary>The result screen's answer; for the world map the route answers once the load has started, this waits for the map and its popups.</summary>
    private async Task<JsonObject> ResultContinue(JsonObject args)
    {
        JsonNode? started = await m_Game.Json("POST", "/result/continue", Pick(args, "to"));
        if ((Str(args, "to") ?? "world") != "world")
        {
            return Json(started);
        }

        DateTime deadline = DateTime.UtcNow.AddSeconds(Num(args, "timeout", 120));
        bool ok = await WaitFor(async () => (await m_Game.Json("GET", "/state"))?["phase"]?.GetValue<string>() == "WorldMap", deadline);
        await Task.Delay(2000); // the world map's own popups (level up, rewards) open a moment after its load
        JsonNode? ui = await m_Game.Json("GET", "/ui");
        JsonObject result = new() { ["continue"] = started?.DeepClone(), ["onWorldMap"] = ok, ["ui"] = ui?.DeepClone() };
        return ok ? Json(result) : Error("The world map did not come in time. " + result.ToJsonString());
    }

    private async Task<JsonObject> Wait(JsonObject args)
    {
        string until = Str(args, "until") ?? throw new ToolException("give 'until'");
        DateTime deadline = DateTime.UtcNow.AddSeconds(Num(args, "timeout", 120));
        int instance = Target(args);
        JsonNode? last = null;

        async Task<bool> Check()
        {
            if (until == "server")
            {
                return await m_Game.IsServerUp(instance);
            }

            if (!await m_Game.IsServerUp(instance))
            {
                return false;
            }

            last = await m_Game.Json(instance, "GET", "/state");
            string phase = last?["phase"]?.GetValue<string>() ?? "";
            return until switch
            {
                "main_menu" => phase == "Menu",
                "world_map" => phase == "WorldMap",
                "in_game" => phase == "Game",
                "loaded" => phase is "Menu" or "WorldMap" or "Game",
                "loading" => phase == "Loading",
                _ => throw new ToolException($"unknown condition '{until}'"),
            };
        }

        bool ok = await WaitFor(Check, deadline);
        JsonObject result = new() { ["reached"] = ok, ["until"] = until, ["state"] = last?.DeepClone() };
        return ok ? Json(result) : Error("Timed out waiting for " + until + ". " + result.ToJsonString());
    }

    private Task<JsonObject> SelectInstance(JsonObject args)
    {
        if (args["instance"] == null && args["port"] == null)
        {
            throw new ToolException("give instance (1, 2, ...) or port");
        }

        int instance = Target(args);
        m_Game.Selected = instance;
        string pids = Pids(instance);
        return Task.FromResult(Text($"Now talking to {InstanceName(instance)} at {m_Game.BaseUrl} " +
                                    (pids.Length > 0 ? $"(pid {pids})." : "(not running: game_launch or game_quickstart starts it).")));
    }

    private Task<JsonObject> ReadLog(JsonObject args)
    {
        return Task.FromResult(Text(m_Game.ReadLog(Target(args), (int)Num(args, "lines", 80), Str(args, "filter"))));
    }

    private async Task<JsonObject> Screenshot(JsonObject args)
    {
        string format = Str(args, "format") ?? "jpg";
        string query = Query(Pick(args, "maxWidth", "format", "quality"));
        Game.Reply reply = await m_Game.Call("GET", "/screenshot" + query);
        if (!reply.Ok)
        {
            return Error($"screenshot failed: {reply.Status} {Game.ErrorText(reply)}");
        }

        string folder = Path.Combine(Path.GetTempPath(), "ats-screenshots");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, $"ats-{DateTime.Now:yyyyMMdd-HHmmss-fff}.{(format == "png" ? "png" : "jpg")}");
        await File.WriteAllBytesAsync(file, reply.Body);

        return new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(reply.Body), ["mimeType"] = reply.ContentType },
                new JsonObject { ["type"] = "text", ["text"] = $"Saved to {file}" },
            },
        };
    }

    private async Task<ModTools.Tool?> FindModTool(string name)
    {
        if (Mods.Current.TryGetValue(name, out ModTools.Tool? tool))
        {
            return tool;
        }

        await Mods.Refresh(TimeSpan.FromSeconds(3)); // the game may have started since the last look
        return Mods.Current.GetValueOrDefault(name);
    }

    private async Task<JsonObject> CallModTool(ModTools.Tool tool, JsonObject args, int? instance = null)
    {
        Game.Reply reply = await m_Game.Call(instance ?? m_Game.Selected, "POST", tool.Route, args);
        if (!reply.Ok)
        {
            return Error($"{tool.Name} -> {reply.Status}: {Game.ErrorText(reply)}");
        }

        return Json(reply.Json);
    }

    private async Task<JsonObject> ModList(JsonObject args)
    {
        await Mods.Refresh(TimeSpan.FromSeconds(3));
        if (Mods.Listing == null)
        {
            return Text(m_Game.IsRunning
                ? "No mod tools: the control server does not answer GET /mods (still starting, or a ATS_Control from before mod tools)."
                : "No mod tools: the game is not running (they are registered by mods inside the game).");
        }

        return Json(Mods.Listing);
    }

    private async Task<JsonObject> ModCall(JsonObject args)
    {
        string name = Str(args, "tool") ?? throw new ToolException("missing 'tool'");
        if (await FindModTool(name) is not { } tool)
        {
            string known = string.Join(", ", Mods.Current.Keys.OrderBy(k => k, StringComparer.Ordinal));
            return Error($"no mod tool '{name}'. " + (known.Length > 0 ? $"Registered: {known}." : "None are registered (is the game running?)."));
        }

        return await CallModTool(tool, args["args"] as JsonObject ?? new JsonObject(), Target(args));
    }

    private async Task<JsonObject> Raw(JsonObject args)
    {
        string method = (Str(args, "method") ?? "GET").ToUpperInvariant();
        string path = Str(args, "path") ?? "/";
        JsonObject? body = args["body"] as JsonObject;
        int instance = Target(args);

        Game.Reply reply = method == "GET"
            ? await m_Game.Call(instance, "GET", path + Query(body))
            : await m_Game.Call(instance, method, path, body);

        if (reply.ContentType.StartsWith("image/"))
        {
            return new JsonObject
            {
                ["content"] = new JsonArray { new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(reply.Body), ["mimeType"] = reply.ContentType } },
                ["isError"] = !reply.Ok,
            };
        }

        JsonObject result = Text($"{reply.Status}\n{reply.Text}");
        result["isError"] = !reply.Ok;
        return result;
    }

    private async Task<JsonObject> GetOn(int instance, string path, JsonObject? query = null) => Json(await m_Game.Json(instance, "GET", path + Query(query)));

    // ---- helpers ----

    private void Add(string name, string description, Func<JsonObject, Task<JsonObject>> run, params Prop[] props)
    {
        JsonObject properties = new();
        JsonArray required = new();
        foreach (Prop prop in props)
        {
            JsonObject schema = new() { ["type"] = prop.Type, ["description"] = prop.Description };
            if (prop.Type == "array")
            {
                schema["items"] = new JsonObject { ["type"] = prop.ItemType };
            }
            if (prop.Enum != null)
            {
                schema["enum"] = new JsonArray(prop.Enum.Select(e => (JsonNode)e!).ToArray());
            }

            properties[prop.Name] = schema;
            if (prop.Required)
            {
                required.Add(prop.Name);
            }
        }

        JsonObject inputSchema = new() { ["type"] = "object", ["properties"] = properties };
        if (required.Count > 0)
        {
            inputSchema["required"] = required;
        }

        m_Tools[name] = new Tool(name, description, inputSchema, run);
    }

    private async Task<JsonObject> Get(string path, JsonObject? query = null) => Json(await m_Game.Json("GET", path + Query(query)));

    private async Task<JsonObject> Post(string path, JsonObject? body = null) => Json(await m_Game.Json("POST", path, body ?? new JsonObject()));

    private static string Query(JsonObject? values)
    {
        if (values == null || values.Count == 0)
        {
            return "";
        }

        return "?" + string.Join("&", values
            .Where(p => p.Value != null)
            .Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value is JsonValue v && v.TryGetValue(out string? s) ? s : p.Value!.ToJsonString())));
    }

    private static JsonObject Pick(JsonObject args, params string[] keys)
    {
        JsonObject picked = new();
        foreach (string key in keys)
        {
            if (args[key] != null)
            {
                picked[key] = args[key]!.DeepClone();
            }
        }

        return picked;
    }

    private static List<string>? Strings(JsonObject args, string key) =>
        args[key] is JsonArray array ? array.Select(n => n?.ToString() ?? "").Where(s => s.Length > 0).ToList() : null;

    private static string? Str(JsonObject args, string key) =>
        args[key] is JsonValue v ? (v.TryGetValue(out string? s) ? s : v.ToJsonString()) : null;

    private static bool Bool(JsonObject args, string key, bool fallback) =>
        args[key] is JsonValue v ? (v.TryGetValue(out bool b) ? b : v.TryGetValue(out string? s) && bool.TryParse(s, out b) ? b : fallback) : fallback;

    private static double Num(JsonObject args, string key, double fallback) =>
        args[key] is JsonValue v ? (v.TryGetValue(out double d) ? d : v.TryGetValue(out string? s) && double.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out d) ? d : fallback) : fallback;

    private static async Task<bool> WaitFor(Func<Task<bool>> condition, DateTime deadline, int pollMilliseconds = 500)
    {
        while (true)
        {
            try
            {
                if (await condition())
                {
                    return true;
                }
            }
            catch (GameUnreachableException)
            {
                // the server may still be starting, or restarting with the game
            }

            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            await Task.Delay(pollMilliseconds);
        }
    }

    private static string Steps(List<string> steps, string failure) =>
        (steps.Count > 0 ? "Steps: " + string.Join("; ", steps) + ". " : "") + failure;

    private static JsonObject Text(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    private static JsonObject Json(JsonNode? value) => Text(value?.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) ?? "null");

    private static JsonObject Error(string message)
    {
        JsonObject result = Text(message);
        result["isError"] = true;
        return result;
    }
}
