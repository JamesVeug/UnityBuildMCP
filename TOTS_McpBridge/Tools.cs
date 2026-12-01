using System.Text.Json.Nodes;

namespace UnityMcp.Bridge;

/// <summary>The MCP tools. Each one is a thin wrapper over a TOTS_Control route, plus a few that work on the process and log.</summary>
public sealed partial class Tools
{
    private sealed record Tool(string Name, string Description, JsonObject Schema, Func<JsonObject, Task<JsonObject>> Run);

    private sealed record Prop(string Name, string Type, string Description, bool Required = false, string[]? Enum = null, string ItemType = "string");

    private readonly Game m_Game;
    private readonly SaveBackups m_Saves = new();
    private readonly ConfigChanges m_ConfigChanges = new();
    private readonly Dictionary<string, Tool> m_Tools = new();

    public Tools(Game game)
    {
        m_Game = game;
        Mods = new ModTools(game);

        // ---- process ----
        // Several copies of the game can run at once (instances; Game.cs): 1 is the normal install on port 8765, n >= 2 runs
        // from BepInEx_Pn on 8764 + n. Tools without `instance` act on the selected one (game_select_instance).
        Prop instanceProp = new("instance", "integer", "Which copy of the game: 1 = the normal install (port 8765), 2 = the second copy (8766, BepInEx_P2), and so on. " +
                                                        "Default: the selected instance (game_select_instance).");

        Add("game_quickstart",
            "Get into the world from wherever the game is: launch it if needed, wait for the title screen, dismiss 'press any key', " +
            "then Continue (default), load a named save, or press the Multiplayer button to join the configured room; and wait until the player can move. " +
            "Returns the steps taken and the player's state. Works on any instance (launching instance 2 or more as game_launch does) and selects it.",
            QuickStart,
            new Prop("save", "string", "'continue' (default: the most recent save) or a save's name from list_saves (loads directly, no room)."),
            new Prop("host_multiplayer", "boolean", "With 'continue': once in the world, host it in the Multiplayer mod's room (multiplayer_host) if it is in none. Default true when the mod is installed: since its Host Game (1.12) the main menu's Continue, and ModdingTools' Auto Continue, load offline."),
            new Prop("join_multiplayer", "boolean", "Press the Multiplayer button instead of loading a save, then its menu's Join (joins the room named in the Multiplayer mod's config)."),
            instanceProp,
            new Prop("timeout", "number", "Seconds to allow overall (default 300)."));

        Add("game_launch", "Start a copy of the game (TotS.exe) if that instance is not running, select it, and wait for its control server to answer. " +
                           "Instance 2 or more first creates or refreshes its folder BepInEx_Pn (junctions to BepInEx's core, plugins and patchers; its own " +
                           "config, with control port 8764 + n, Auto Continue off, Photon, no test bot, player name Player<n>, and instance 1's room name) " +
                           "and starts with Steam's launch environment and --doorstop-target-assembly, so it runs beside instance 1. Reports the process id.", Launch,
            instanceProp,
            new Prop("player_name", "string", "Instance 2 or more: the Multiplayer player name to configure (default Player<n>)."),
            new Prop("wait", "boolean", "Wait for the control server (default true)."),
            new Prop("timeout", "number", "Seconds to wait (default 180)."),
            new Prop("arguments", "string", "Extra command-line arguments for TotS.exe. They reach the game for every instance (instance 1 then starts with Steam's launch environment instead of through Steam)."));

        Add("game_quit", "Quit one instance through its control server (default: the selected one) and report when that process has exited, and which instances still run; " +
                         "with force, kill it if it has not exited after 20 seconds (or if the server does not answer). Other instances are left alone.", Quit,
            instanceProp,
            new Prop("force", "boolean", "Kill the process if a clean quit does not work (default false)."));

        Add("game_status", "Full state dump: the instances (process ids, ports, which is selected), then for the selected instance (or `instance`) its system state " +
                           "(FrontEnd / Loading / InWorld), game state, front-end buttons, player, autopilot and multiplayer.", Status,
            instanceProp);

        Add("game_transport", "Switch the Multiplayer mod's Transport in instance 1's config (the user's own, BepInEx\\config\\TOTS.Multiplayer.cfg) for a test " +
                              "run, and put it back afterwards with restore. Two copies on one machine need Photon (one Steam user cannot be two Steam players). " +
                              "The first change remembers the old values (in %LOCALAPPDATA%\\TOTS_MCP, so another session can restore them); restore puts them " +
                              "back and says whether the file is byte-identical to before. Takes effect at the game's next start: switch before game_quickstart " +
                              "and restore after game_quit. No arguments: show the current values and what is remembered. Instances 2 and up always use Photon (game_launch).",
            TransportSwitch,
            new Prop("transport", "string", "Photon or Steam.", false, ["Photon", "Steam"]),
            new Prop("bot", "boolean", "Also set Debug / Spawn Test Bot (the in-process test bot; usually false for a two-copy run)."),
            new Prop("restore", "boolean", "Put back every value changed since the first switch."));

        Add("game_wait", "Wait until a condition holds, then return the state. game_state / game_state_gone wait for a game state (any awake one, " +
                         "e.g. Dialogue, Cooking, Fishing, ModalUI, Tutorial, Mailbox, BuySell, Decorate, or a day-transition sub-state such as " +
                         "TransitionConfirmation, NightCutScene, DaySummary, SequenceToRoamingFade) to appear or to go. day_transition / " +
                         "day_transition_done wait for a night (sleep, passing out, debug_next_day) to start or end. cutscene / cutscene_done wait " +
                         "for a cutscene (quest cutscene, cutscene-manager scene, credits, quest timeline) to start or end; cutscene_wait does more.", Wait,
            new Prop("until", "string", "Condition to wait for.", true, ["server", "front_end", "main_menu", "loading", "in_world", "player_can_move", "walk_done",
                                                                         "game_state", "game_state_gone", "day_transition", "day_transition_done",
                                                                         "cutscene", "cutscene_done"]),
            new Prop("state", "string", "With game_state / game_state_gone: the state's name (case-insensitive; the game's DebugName, as in game_status `states`)."),
            instanceProp,
            new Prop("timeout", "number", "Seconds (default 120)."));

        Add("game_select_instance", "Point later calls at another copy of the game: instance 1 (port 8765), 2 (8766, launched by game_launch {instance: 2}), and so on. " +
                                    "game_launch and game_quickstart select the instance they start.", SelectInstance,
            new Prop("instance", "integer", "Instance number."),
            new Prop("port", "integer", "Or the control server's port (instance n is on 8764 + n)."));

        Add("read_log", "Tail of an instance's BepInEx log (the plugins' and the game's Unity log): BepInEx\\LogOutput.log for instance 1, " +
                        "BepInEx_Pn\\LogOutput.log for instance n. Default: the selected instance.", ReadLog,
            instanceProp,
            new Prop("lines", "integer", "How many lines (default 80)."),
            new Prop("filter", "string", "Only lines containing this text (case-insensitive)."));

        // ---- front end ----
        Add("list_saves", "The save files, newest first (index 0 is what Continue loads), with type (Manual/Automatic), file path, whether the game allows " +
                          "a manual save right now, and the progress of the last save_load.", _ => Get("/saves"));
        Add("menu_press_any_key", "Dismiss the 'press any key' title screen.", _ => Post("/menu/proceed"));
        Add("menu_continue", "Press Continue on the main menu. It loads offline since the Multiplayer mod's Host Game (1.12; an older mod hosts a room first, up to 10 s): host afterwards with mod_call multiplayer_host.", _ => Post("/menu/continue"));
        Add("menu_load_save", "Load a save by name or index (from list_saves). This loads directly, so the Multiplayer mod does not host a room.",
            args => Post("/menu/load", Pick(args, "name", "index")),
            new Prop("name", "string", "Save name."),
            new Prop("index", "integer", "Save index."));

        // ---- UI ----
        Add("ui_list_buttons", "Active UI buttons with their labels, interactable flags and hierarchy paths.", _ => Get("/ui/buttons"));
        Add("ui_click", "Click a UI button by its label (exact match first, then substring) or by hierarchy path. Waits (default 10 s) for the button to " +
                        "appear and become clickable, e.g. a tutorial's Next, which is locked for about 2 s on each page.",
            args => Post("/ui/click", Pick(args, "text", "path", "force", "timeout")),
            new Prop("text", "string", "The button's label, e.g. 'Multiplayer'."),
            new Prop("path", "string", "The button's hierarchy path from ui_list_buttons, when labels are ambiguous."),
            new Prop("timeout", "number", "Seconds to wait for it to be clickable (default 10, max 25; 0 = fail at once)."),
            new Prop("force", "boolean", "Click even if the button is not interactable."));

        // ---- modals, tutorials ----
        Add("modal_status", "What is in the player's way, top-most first: tutorial slideshows and prompts (title, text, page), confirm prompts, " +
                            "other modals, the sleep confirmation and day summary, reward and gift sequences (with the items offered). Each has its " +
                            "buttons (label, clickable now, selected), whether it is a real decision, and what modal_advance would do. Also " +
                            "toasts (UI/PromptController), the game state chain, timeScale and the tutorial switch.",
            _ => Get("/modal"));
        Add("modal_advance", "Get past whatever is in the way, for scripted runs: presses Next / Close / OK / Continue (waiting out the 1-2 s button " +
                             "locks) until nothing blocks, then waits for toasts to clear. It stops at a real decision (a confirm prompt, the " +
                             "sleep confirmation, a reward or gift choice, a full backpack, a modal with several buttons) and reports it, unless " +
                             "`choose` names the answer. On a reward that offers a choice of items (ItemChoice), `choose` is the item to take: it is " +
                             "picked and Confirm pressed. A cutscene that holds the player counts as in the way: it waits for it to end, or skips a " +
                             "skippable one the player's way with `skipCutscenes`. It does not advance dialogue.",
            ModalAdvance,
            new Prop("choose", "string", "Answer for the first decision met: a button label, confirm / cancel / alternate for a prompt, or the item to take on a reward choice. Used once."),
            new Prop("timeout", "number", "Seconds overall (default 60)."),
            new Prop("toasts", "boolean", "Wait for toasts that are counting down to clear too (default true). Toasts parked until the game state changes are not waited for."),
            new Prop("settle", "number", "Seconds with nothing in the way before it counts as done (default 3): the next tutorial can open a second or two after one closes."),
            new Prop("skipCutscenes", "boolean", "Skip skippable cutscenes (hold UI/PickHold) instead of waiting for them."));
        Add("modal_answer", "Answer the open confirm prompt (GenericConfirmPromptUI: ConfirmPrompt / CancelPrompt / ConfirmAlternatePrompt) or the sleep confirmation.",
            args => Str(args, "answer") switch
            {
                "cancel" => Post("/modal/cancel"),
                "alternate" => Post("/modal/confirm", new JsonObject { ["alternate"] = true }),
                _ => Post("/modal/confirm"),
            },
            new Prop("answer", "string", "confirm, cancel or alternate.", true, ["confirm", "cancel", "alternate"]));

        // ---- saves ----
        Add("save_backup", "Copy the game's save data (Saves\\*.tots and steam_autocloud.vdf, plus UserPrefs.dat, which names the last-used save) to " +
                           "a timestamped backup folder outside the game's folders, with SHA-256 checksums in manifest.json, and verify the copies. " +
                           "Safe while the game runs, between saves.",
            args => Task.FromResult(Json(m_Saves.Backup(Str(args, "label")))),
            new Prop("label", "string", "Short label added to the folder name."));
        Add("save_backups", "List the save backups (newest first) and whether each matches the save folder now; with `verify`, compare one backup " +
                            "with the folder file by file (changed, added, missing) and check the backup against its own checksums.",
            args => Task.FromResult(Json(args["verify"] != null ? m_Saves.Verify(Str(args, "verify")) : m_Saves.List())),
            new Prop("verify", "string", "A backup's name, or 'latest' (the newest one taken with save_backup, not a pre-discard or pre-restore copy)."));
        Add("save_restore", "Restore a save backup: the game must NOT be running. Checks the backup against its checksums, backs the current state up " +
                            "('pre-restore'), deletes save files the backup does not have, copies the backup back and verifies it. With Steam " +
                            "Auto-Cloud on, saves it deletes come back from the cloud at the next launch: first run save_discard_new while the " +
                            "game runs, then quit, then restore.",
            args => Task.FromResult(Json(m_Saves.Restore(Str(args, "backup"), m_Game.IsRunning))),
            new Prop("backup", "string", "Backup name from save_backups, or 'latest' (default: the newest one taken with save_backup, not the pre-discard or pre-restore copies these tools make)."));
        Add("save_discard_new", "While the game runs, delete the save files written since a backup (checkpoints, autosaves), after backing them up " +
                                "('pre-discard'). Steam Auto-Cloud removes them from the cloud when the game exits, so they do not come back. " +
                                "Then game_quit and save_restore to put back the rest.",
            args => Task.FromResult(Json(m_Saves.DiscardNew(Str(args, "backup"), m_Game.IsRunning))),
            new Prop("backup", "string", "Backup name from save_backups, or 'latest' (default: the newest one taken with save_backup, not the pre-discard or pre-restore copies these tools make)."));
        Add("save_checkpoint", "Save the game now as a checkpoint (the pause menu's Save, TotsGameStates.SaveGame) and return the new save's name. " +
                               "A new save becomes what Continue loads, so this first makes sure the save folder is backed up (reusing a backup " +
                               "that matches it, else taking one). Only works when the game allows a manual save (free roaming).",
            Checkpoint,
            new Prop("slot", "integer", "0 (default): a plain manual save; 1-3 prefix the name with [Slot n]."),
            new Prop("label", "string", "Label for the backup taken first, if one is needed."));
        Add("save_load", "Load a save by name or index (list_saves) from inside the world or from the main menu: quits to the main menu first if " +
                         "needed (the Lorebook's Quit to Main Menu), loads it, and waits until the player can move. Not affected by " +
                         "ModdingTools' Auto Continue Save, which only acts at boot.",
            SaveLoad,
            new Prop("name", "string", "Save name."),
            new Prop("index", "integer", "Save index."),
            new Prop("host", "boolean", "Pick the save on the Load Game page the Multiplayer mod's Host Game menu opens instead of loading directly, so the mod hosts a room."),
            new Prop("timeout", "number", "Seconds to wait for the player to be able to move (default 240)."));

        // ---- player ----
        Add("player_info", "Local player: position, rotation, state, whether it can move, velocity.", _ => Get("/player"));
        Add("player_warp", "Teleport the player to a point, or to a map place by name (places_find lists the loaded ones; the spot is the game's own " +
                           "teleport point by the place, as its quest debug panel uses), and wait for the area to stream in. A test aid: the game has " +
                           "no fast travel, and the next save keeps the position.", Warp,
            new Prop("x", "number", "World x."),
            new Prop("y", "number", "World y (height)."),
            new Prop("z", "number", "World z."),
            new Prop("place", "string", "Instead of x/y/z: a map place's name or identifier, e.g. 'Old Ruby's Pond', 'Green Dragon', 'Pond_Home'."),
            new Prop("rotationY", "number", "Facing, degrees around y (x/y/z only)."));
        Add("player_walk_to", "Walk the player to a point along the NavMesh, using the game's own movement input (animation, speed and collisions are real). " +
                              "Where the NavMesh path is partial (long walks), it follows the game's road graph node by node; it steps aside " +
                              "from solid things the NavMesh does not know about (signposts, animals). " +
                              "Waits for the walk to end and reports Arrived, Stuck, TimedOut or Failed.", WalkTo,
            new Prop("x", "number", "World x.", true),
            new Prop("y", "number", "World y (height).", true),
            new Prop("z", "number", "World z.", true),
            new Prop("run", "boolean", "Skip (the hobbit's run) instead of walking."),
            new Prop("tolerance", "number", "Arrival radius in metres (default 0.5)."),
            new Prop("timeout", "number", "Seconds before giving up (default 60)."),
            new Prop("wait", "boolean", "Wait for the walk to end (default true); false returns at once."),
            new Prop("far", "boolean", "Accept a target with no NavMesh within 5 m even when it is less than 40 m away (its area may not be streamed in yet)."));
        Add("player_move", "Hold a world-space direction for some seconds, like holding the stick (no pathfinding).", Move,
            new Prop("x", "number", "Direction x.", true),
            new Prop("z", "number", "Direction z.", true),
            new Prop("seconds", "number", "How long (default 1)."),
            new Prop("run", "boolean", "Skip instead of walk."));
        Add("player_stop", "Stop any walk, move or approach in progress.", async _ =>
        {
            await m_Game.Json("POST", "/player/approach/stop", new JsonObject());
            return await Post("/player/stop");
        });
        Add("player_walk_to_objective", "Walk to the current quest objective: the tracked step's character (re-aimed as they move on their schedule) or " +
                                        "place, as quest_status lists them; ends within ~0.7 m of an NPC, facing them and highlighted by the game. " +
                                        "Long walks follow the game's road graph where the NavMesh path is partial. With interact, presses Use " +
                                        "at the end and reports what happened (dialogue opened, game state, items, quest change).",
            args => Approach(Objective(args), Num(args, "timeout", 180)),
            new Prop("index", "integer", "Which of the step's targets (characters first, then places; default 0)."),
            new Prop("interact", "boolean", "Press Use on arrival (talk to them) (default false)."),
            new Prop("run", "boolean", "Skip (run) on the way (default true); slows to a walk for the last few metres."),
            new Prop("tolerance", "number", "Arrival radius in metres (default 0.7 for characters, 1 for places)."),
            new Prop("timeout", "number", "Seconds (default 180)."));
        Add("player_interact_with", "Walk up to an NPC or object and interact in one call: finds it by name (NPC first, then an interactable object, " +
                                    "then a map place), walks there (re-aiming at a moving NPC; objects from a stand point beside them), turns " +
                                    "to face it, checks that the game highlights it, presses Use, and reports what happened: dialogue opened " +
                                    "(first line and choices), game state, items added or removed, quest change. Without interact it only walks up.",
            args => Approach(Target(args, interactDefault: true), Num(args, "timeout", 180)),
            new Prop("name", "string", "NPC name (e.g. 'Farmer Cotton'), interactable object name, or place name."),
            new Prop("npc", "string", "Only search NPCs."),
            new Prop("object", "string", "Only search interactable objects (name or hierarchy path; world_find with interactable lists them)."),
            new Prop("place", "string", "Only search map places (places_find lists them)."),
            new Prop("interact", "boolean", "Press Use on arrival (default true); false = only walk up and face it."),
            new Prop("run", "boolean", "Skip (run) on the way (default true)."),
            new Prop("tolerance", "number", "Arrival radius in metres (default 0.7)."),
            new Prop("timeout", "number", "Seconds (default 180)."));
        Add("npc_find", "Find NPCs by name: the named cast (spawned or not) plus villagers and animals in the world, best match then nearest first. " +
                        "Each has its position, whether it is in the world now, asleep, where the game says they are, their current scenario " +
                        "(schedule activity), and a walkable walkTo point. Without a name, lists the named cast.",
            args => Get("/npcs", Pick(args, "name", "limit", "all")),
            new Prop("name", "string", "Text in the NPC's name, id (e.g. Farmer_Cotton) or object name."),
            new Prop("limit", "integer", "Max results (default 20)."),
            new Prop("all", "boolean", "Without a name: list villagers and animals too."));
        Add("places_find", "Find map places (homes, shops, ponds, quest spots) loaded around the player, by name, with a walkable walkTo point.",
            args => Get("/places", Pick(args, "name", "limit")),
            new Prop("name", "string", "Text in the place's name or identifier."),
            new Prop("limit", "integer", "Max results (default 30)."));
        Add("nav_route", "How to get somewhere, without moving: the NavMesh path (complete or partial, length), the game's road-graph route " +
                         "(the signposted network walks follow when the NavMesh path is partial), and the map's own guidance path.",
            args => Get("/nav/route", Pick(args, "name", "npc", "object", "place", "objective", "index", "x", "y", "z", "limit")),
            new Prop("name", "string", "NPC, object or place name."),
            new Prop("npc", "string", "NPC name."),
            new Prop("object", "string", "Object name."),
            new Prop("place", "string", "Place name."),
            new Prop("objective", "boolean", "The tracked quest step's target."),
            new Prop("index", "integer", "With objective: which target."),
            new Prop("x", "number", "World x."),
            new Prop("y", "number", "World y."),
            new Prop("z", "number", "World z."),
            new Prop("limit", "integer", "Max route points listed (default 40)."));
        Add("player_interact", "Press the interact button once (talk to an NPC, pick up, open), through the game's own input. The game acts on what it " +
                               "highlights just in front of the player, so walk up to the target first: player_walk_to its position with " +
                               "tolerance ~0.7 ends close enough and facing it (1.2 m is at the edge of reach). Returns the target and, a second " +
                               "later, the game state and the dialogue if one opened.", Interact,
            new Prop("peek", "boolean", "Only report what is in reach; do not press."),
            new Prop("force", "boolean", "Press even with nothing in reach or the input busy."));

        // ---- dialogue / input ----
        Add("dialogue_status", "The open dialogue: speaker, line, the player's line, choices (0-based; the exit one marked), the step (typing, choices, " +
                               "line, or blank: a node with no line of its own, while the box keeps the previous one) and whether it is ready. When the " +
                               "NPC asks for items, the line panel is replaced by a gifting, trading or cost-choice screen: `mode` says which and " +
                               "`handIn` what they ask for (each requirement: item or category, quality, flavour), what the backpack offers, and the trades.",
            _ => Get("/dialogue"));
        Add("dialogue_continue", "Advance the open dialogue by one line, pressing Continue as a player would: finishes a line still typing, waits until " +
                                 "the game accepts the next press, presses it (answering with `choice` if given), and returns the next line, or " +
                                 "open=false when the dialogue has ended. A line with choices needs `choice`: without one the tool returns " +
                                 "the choices instead of pressing. Waits through scripted scenes between two dialogues (gameState stays Dialogue).", DialogueContinue,
            new Prop("choice", "string", "The choice to answer with: its 0-based index or part of its text (see dialogue_status)."));
        Add("dialogue_leave", "Leave the conversation: press DialogueUI/Back, which answers with the line's exit response (Goodbye, Not now). Refused " +
                              "when the line has none. Returns the next line, or open=false when the dialogue has ended.", DialogueLeave);
        Add("dialogue_give", "Hand items over in a dialogue. On a cost choice (a quest asks for items: a meal, a seasonal item, anything of a category) " +
                             "or a trade's cost screen, pick the stacks to give (each pick leaves the backpack, as in the game) and press Confirm; " +
                             "on the gifting panel, pick one item and confirm. Picks go through the UI EventSystem and each cell's PickSlot. " +
                             "Returns what was given, the next line, the inventory changes and whether the quests moved.",
            args => Post("/dialogue/give", Pick(args, "items", "item", "auto", "quality", "confirm")),
            new Prop("items", "array", "Item names to give, in order (a name twice gives two stacks)."),
            new Prop("item", "string", "One item to give."),
            new Prop("auto", "boolean", "Give the first stack the game accepts for each open requirement."),
            new Prop("quality", "integer", "Only stacks of this quality."),
            new Prop("confirm", "boolean", "Press Confirm once every requirement is met (default true)."));
        Add("dialogue_trade", "Trade with an NPC from their trade list (opened from their dialogue): pick the trade for `item`, pay its cost items " +
                              "(`pay`, else the first stacks the game accepts) and press Confirm; the reward is added. dialogue_status lists the trades " +
                              "with their costs and why any cannot be made.",
            args => Post("/dialogue/trade", Pick(args, "item", "pay", "confirm", "force")),
            new Prop("item", "string", "The trade's reward (name or part of it). Not needed when its cost screen is already open."),
            new Prop("pay", "array", "Cost items to give, in order (default: the first accepted stacks)."),
            new Prop("confirm", "boolean", "Press Confirm once paid (default true)."),
            new Prop("force", "boolean", "Pick a trade the game marks invalid (it shows its warning)."));
        Add("dialogue_cancel", "Back out of the gifting, trading or cost-choice screen as its cancel button does. A cost choice gives back what was picked " +
                               "and takes the cancel branch; a quest may then restart the conversation (QuestRestartDialogueOnCostGiftingCancel: " +
                               "`restartedDialogue` names it, and the NPC must be talked to again). A trade's cost screen goes back to the list; the " +
                               "list leaves trading.",
            args => Post("/dialogue/cancel", Pick(args, "undo")),
            new Prop("undo", "boolean", "Only take back the last pick (a tap of Cancel)."));
        Add("input_press", "Press one of the game's input actions for one frame, like a tap (e.g. DialogueUI/Back, Interaction/Inventory). " +
                           "game_api GET /input/actions lists the actions and which maps are enabled.",
            args => Post("/input/press", Pick(args, "action")),
            new Prop("action", "string", "Map/Action name, e.g. DialogueUI/Back.", true));
        Add("input_action", "Inspect one input action: phase, value (ReadValue), pressed, the control driving it, and how many started/performed/" +
                            "canceled callbacks it has raised since first inspected (inspect once before a test to start counting).",
            args => Get("/input/action", Pick(args, "action")),
            new Prop("action", "string", "Map/Action name, e.g. Movement/GamepadMove.", true));

        // ---- virtual gamepad ----
        const string padNote = " Real Input System input: the game's actions, ReadValue and callbacks all see it. The game starts in its GamePad " +
                               "control mode and gamepad input keeps it there; real keyboard keys or mouse movement switch it to mouse and keyboard.";
        Add("gamepad_button", "Tap, hold or release a button on the virtual gamepad, by gamepad control name or by the gamepad binding of a game action." +
                              " A tap is down for one frame by default; holds are seen as held (InputButtonPressed), and the release is a real " +
                              "release, so taps the game fires on release (InputButtonDownOrHeld: map open, Back, Buy/Sell switch) work." + padNote,
            args => Post(Flag(args, "release") ? "/gamepad/release" : Flag(args, "hold") ? "/gamepad/hold" : "/gamepad/press",
                         Pick(args, "button", "action", "seconds", "wait")),
            new Prop("button", "string", "Control name: buttonSouth/a, buttonEast/b, buttonWest/x, buttonNorth/y, leftShoulder/lb, rightShoulder/rb, " +
                                         "leftTrigger/lt, rightTrigger/rt, start, select/back, leftStickPress/l3, rightStickPress/r3, dpad/up, " +
                                         "leftStick/left (a stick pushed fully one way), ..."),
            new Prop("action", "string", "Instead of button: a game action (Map/Action, e.g. Interaction/Use); its gamepad binding is pressed."),
            new Prop("hold", "boolean", "Hold instead of tap: down for `seconds`, or until released if seconds is left out."),
            new Prop("release", "boolean", "Release the button (or every button if no button/action is given)."),
            new Prop("seconds", "number", "How long it stays down (tap default 0 = one frame)."),
            new Prop("wait", "boolean", "Answer only after the release has been seen by the game (up to 25 s)."));
        Add("gamepad_stick", "Push a virtual gamepad stick. Left = movement (camera-relative: y=1 walks away from the camera), right = camera." + padNote,
            args => Post("/gamepad/stick", Pick(args, "stick", "x", "y", "seconds", "wait")),
            new Prop("stick", "string", "left (default) or right.", false, ["left", "right"]),
            new Prop("x", "number", "-1..1, right is positive."),
            new Prop("y", "number", "-1..1, up/forward is positive."),
            new Prop("seconds", "number", "Recentre after this long; left out, it stays until gamepad_reset or set again."),
            new Prop("wait", "boolean", "Answer only after it has recentred (up to 25 s)."));
        Add("gamepad_trigger", "Pull a virtual gamepad trigger to a value (right trigger: skip while walking, fishing reel).",
            args => Post("/gamepad/trigger", Pick(args, "trigger", "value", "seconds", "wait")),
            new Prop("trigger", "string", "left or right (default).", false, ["left", "right"]),
            new Prop("value", "number", "0..1 (default 1)."),
            new Prop("seconds", "number", "Let go after this long; left out, it stays until gamepad_reset or set again."),
            new Prop("wait", "boolean", "Answer only after it has been let go (up to 25 s)."));
        Add("gamepad_status", "The virtual gamepad: whether it exists, buttons down, sticks and triggers, timed holds, the game's control mode and the camera yaw.",
            _ => Get("/gamepad"));
        Add("gamepad_reset", "Release every virtual gamepad button and centre its sticks and triggers.", _ => Post("/gamepad/reset"));

        // ---- fishing ----
        Add("fishing_status", "The fishing minigame: state (Idle, Casting, WaitingForBite, ReadyForStrike, ReelingFish, CaughtFish...), the rod (cast " +
                              "range, line), cast effort, line tension and its maximum, distance, the hooked fish (stats, bite window, stamina), `pull` " +
                              "(the fish's side and a left-stick value the game accepts as pulling against it), the nearest fish shadows with the fish " +
                              "each one carries, the fishing locations' stock for this day period, `lastCatch` and `watch` (catches: name, quality, " +
                              "weight, size, kept or released, how many are in the backpack; fish lost and why). The cast follows the camera's forward " +
                              "direction: turn the camera (gamepad_stick right) toward a fish before holding A. fish_catch does the whole catch.",
            args => Get("/fishing", Pick(args, "limit")),
            new Prop("limit", "integer", "How many shadows, catches and losses to list (default 5)."));
        Add("fish_catch", "Catch fish, start to finish: equip the rod if needed, pick the nearest wandering fish shadow and a bank spot in casting range of " +
                          "it (NavMesh, fishable water all the way), walk there, turn the camera toward the fish, cast with the hold that lands on it (the " +
                          "left stick trims the aim while it charges), tap Hook on the first bite frame, reel with the in-game autopilot (left stick in " +
                          "the band the game wants and the right trigger by tension, every frame), then press Keep or Release. Casts that draw nothing " +
                          "are cancelled and cast again; tutorials that pause the game are answered with their own button. Reports each catch (name, " +
                          "quality, weight, kept or released, backpack count) and each reel's stats.", FishCatch,
            new Prop("count", "integer", "How many fish to catch (default 1)."),
            new Prop("keep", "boolean", "Keep the fish (default true) or release it."),
            new Prop("casts", "integer", "Casts allowed per fish before giving up (default 6)."),
            new Prop("biteTimeout", "number", "Seconds to wait for a fish to notice the lure before casting again (default 12)."),
            new Prop("tensionHigh", "number", "Let go of Reel when tension reaches this share of the maximum (default 0.55)."),
            new Prop("tensionLow", "number", "Reel again when tension falls under this share (default 0.35)."),
            new Prop("modals", "string", "advance: press a pausing screen's own button and carry on (default); stop: stop there.", false, ["advance", "stop"]),
            new Prop("maxWalk", "number", "Longest walk to a fishing spot, in metres (default 80)."),
            new Prop("run", "boolean", "Skip (run) on the way (default true)."),
            new Prop("timeout", "number", "Seconds for the whole job (default 120 + 60 per fish)."));
        Add("fishing_reel", "The reeling autopilot alone, on the fish already on the line (it hooks first if the lure is still in the water): every frame the " +
                            "left stick points at the band the game's side rule wants and the right trigger is held by tension. Stops on catch, snap or " +
                            "escape. With `keep` it also answers the catch card; without, the card is left open. With the card already open, `keep` answers it.", FishReel,
            new Prop("keep", "boolean", "Then press Keep (true) or Release (false) on the catch card."),
            new Prop("tensionHigh", "number", "Let go of Reel at this share of the maximum tension (default 0.55)."),
            new Prop("tensionLow", "number", "Reel again under this share (default 0.35)."),
            new Prop("modals", "string", "advance (default) or stop.", false, ["advance", "stop"]),
            new Prop("timeout", "number", "Seconds (default 60)."));
        Add("fishing_job", "The fishing job (fish_catch, fishing_reel): phase, target, casts, catches, each reel's stats and progress log, steps.",
            args => Get("/fishing/job", Pick(args, "log")),
            new Prop("log", "boolean", "Every reel's progress log, not only the last one's."));
        Add("fishing_stop", "Stop the fishing job and let go of the virtual gamepad.", _ => Post("/fishing/stop"));
        Add("fishing_fish", "The game's fish table, hardest first: each fish's strength, stamina, speed, erraticness, bite window, breakout point, size " +
                            "and preferences, and the fishing locations that can draw it now (current season, weather, day period, fishing club level), " +
                            "with whether each location is loaded.", _ => Get("/fishing/fish"));
        Add("tool_equip", "Equip a tool from the tool wheel (PlayerHandManager.EquipTool, as the wheel does), by name or type (FishingRod or rod, " +
                          "WateringCan...), or put it away.",
            args => Post("/tools/equip", Pick(args, "tool", "stash")),
            new Prop("tool", "string", "Tool name or type."),
            new Prop("stash", "boolean", "Put the tool away instead."));
        Add("fishing_hook", "Wait for a bite and press Hook on the virtual gamepad on the first frame the fish bites (pressing while it only nibbles " +
                            "scares it off). Returns hooked=true with state ReelingFish, or why not.",
            args => Post("/fishing/hook-on-bite", Pick(args, "timeout")),
            new Prop("timeout", "number", "Seconds to wait for a bite (default 20, max 25)."));

        // ---- icon grids ----
        Add("grid_list", "The icon grids on screen, by name: `item` cells (inventory-style grids: backpack, storage, cooking ingredients, reward and gift " +
                         "choices, shops), cooking `recipe` cards, prep `station` choices, `seasoning` choices and the recipe's ingredient `slot`s. Each cell " +
                         "has its name, count, quality, whether it can be picked, whether it is selected, its grid and screen; `wiring` shows what each " +
                         "kind's button runs when clicked or selected (set in the prefab).",
            args => Get("/grid", Pick(args, "kind", "grid", "screen")),
            new Prop("kind", "string", "Only this kind of cell.", false, ["item", "recipe", "station", "seasoning", "slot"]),
            new Prop("grid", "string", "Only cells whose grid name contains this (e.g. Storage, Backpack; a recipe's grid is its category)."),
            new Prop("screen", "string", "Only cells on this screen (e.g. IngredientSelect, Storage)."));
        Add("grid_pick", "Pick a grid cell by name, as a player would: select it through the UI EventSystem (highlight, details panel), then pick it " +
                         "(GenericUIGridItem.PickSlot, the recipe card's ConfirmRecipe, the station or seasoning's OnPick). Exact name first, then " +
                         "substring; `kind`, `grid`, `screen` and `quality` narrow it, `index` chooses among matches. A recipe in another category is " +
                         "found by cycling the categories. `select` only selects.",
            args => Post("/grid/pick", Pick(args, "name", "kind", "grid", "screen", "quality", "index", "select", "force")),
            new Prop("name", "string", "The cell's name (item, recipe/meal, station type such as Chop or Fry, seasoning, 'No seasoning') or item type id.", true),
            new Prop("kind", "string", "Only this kind of cell.", false, ["item", "recipe", "station", "seasoning", "slot"]),
            new Prop("grid", "string", "Only cells whose grid name contains this."),
            new Prop("screen", "string", "Only cells on this screen."),
            new Prop("quality", "integer", "Only cells of this quality (stars)."),
            new Prop("index", "integer", "Which of several matches (default 0)."),
            new Prop("select", "boolean", "Only select it (default false)."),
            new Prop("force", "boolean", "Pick even if the game marks it not pickable."));

        // ---- gathering ----
        Add("world_forageables", "Forageables (mushrooms, herbs, berries) and pick-ups near the player, nearest first: the item each gives, its quality, " +
                                 "position and a walkable walkTo point, and whether Use picks it now. The game's rules: it must be harvestable (its spawner " +
                                 "grows it in season and refreshes picked ones every few days; bush berries stay on the bush un-harvestable), the tool in hand " +
                                 "must suit it, and its inventory needs room (else Use shows the 'backpack full' prompt). Unusable ones come with the reason " +
                                 "(out of season, already picked and when it refreshes, spawner switched off, tool, no room); `all` lists them one by one.",
            args => Get("/forageables", Pick(args, "name", "radius", "limit", "all", "spawners")),
            new Prop("name", "string", "Only these: text in the item's name (e.g. 'Blackberry', 'Penny Bun'), type or object name."),
            new Prop("radius", "number", "Search radius in metres (default 40)."),
            new Prop("limit", "integer", "Max results (default 30)."),
            new Prop("all", "boolean", "List the unusable ones too, each with why (default: only usable ones, the others grouped by reason)."),
            new Prop("spawners", "boolean", "Add the spawners in range: what each grows, in season or not, how many are left, when it refreshes."));
        Add("gather", "Gather forageables: find the nearest usable one matching `item`, walk up (a stand point beside it), check the game highlights it, " +
                      "press Use, and confirm what was added (ForageablePicked); repeat until `count` items are picked or nothing usable is left in " +
                      "range. Stops on a full backpack (the game's 'backpack full' prompt) and says why nothing was picked otherwise. Puts away a " +
                      "tool in hand that blocks picking by hand.", Gather,
            new Prop("item", "string", "What to gather (e.g. 'Penny Bun', 'Blackberry'); any forageable when omitted."),
            new Prop("count", "integer", "How many items (default 1)."),
            new Prop("radius", "number", "Search radius in metres (default 40)."),
            new Prop("run", "boolean", "Skip (run) on the way (default true)."),
            new Prop("maxFailures", "integer", "Give up after this many objects in a row gave nothing (default 3)."),
            new Prop("stashTool", "boolean", "Put away a tool in hand that blocks picking (default true)."),
            new Prop("timeout", "number", "Seconds for the whole job (default 60 + 45 per item)."));
        Add("gather_stop", "Stop the gather job and its walk.", _ => Post("/gather/stop"));

        // ---- storage, full backpack, rewards ----
        Add("storage_status", "Storage (the kitchen pantry, the chicken trough): the open storage screen with the backpack's and the storage's stacks " +
                              "(name, count, quality, whether each can move across), capacities, the category shown and the quantity picker; and the " +
                              "storage furniture loaded nearby with what it holds and a walkTo point.",
            args => Get("/storage", Pick(args, "limit")),
            new Prop("limit", "integer", "Max nearby storages (default 10)."));
        Add("storage_open", "Walk up to the nearest storage furniture (by object or inventory name, e.g. 'Pantry') and press Use, then wait for its " +
                            "screen (game state Pantry). It is furniture in the player's home: walk or warp there first.", StorageOpen,
            new Prop("name", "string", "Object or inventory name (default: the nearest storage)."),
            new Prop("run", "boolean", "Skip (run) on the way (default true)."),
            new Prop("timeout", "number", "Seconds (default 120)."));
        Add("storage_move", "Move items between the backpack and the open storage screen with the screen's own handlers: select the cell, pick it " +
                            "(the stack moves across), and answer the quantity picker for stacks of more than one. Storage categories are cycled to " +
                            "find the item. `direct` uses InventoryManager.Transfer instead (no screen needed). In a multiplayer game a client's " +
                            "move waits for the host's answer (`pending` in the result).",
            args => Post("/storage/move", Pick(args, "item", "count", "to", "quality", "direct", "inventory", "wait")),
            new Prop("item", "string", "Item name or type.", true),
            new Prop("to", "string", "Where it goes (default storage).", false, ["storage", "backpack"]),
            new Prop("count", "string", "How many (default 1), or 'all'."),
            new Prop("quality", "integer", "Only stacks of this quality."),
            new Prop("direct", "boolean", "Fallback: InventoryManager.Transfer, no screen."),
            new Prop("inventory", "string", "With direct: the storage inventory (default Pantry)."),
            new Prop("wait", "number", "Seconds to wait for a move another game must confirm before calling it nothing (default 3)."));
        Add("storage_trash", "Throw items away on the open storage screen with its own Trash (select the cell, Trash, the quantity picker). The game " +
                             "offers Trash once the first-steps quests are done. In a multiplayer game a client's throw from the household waits for the " +
                             "host's answer (`pending` in the result).",
            args => Post("/storage/trash", Pick(args, "item", "count", "from", "quality", "wait")),
            new Prop("item", "string", "Item name or type.", true),
            new Prop("from", "string", "Which side (default storage).", false, ["storage", "backpack"]),
            new Prop("count", "string", "How many (default 1), or 'all'."),
            new Prop("quality", "integer", "Only stacks of this quality."),
            new Prop("wait", "number", "Seconds to wait for a throw another game must confirm (default 3)."));
        Add("storage_close", "Close the storage screen (the screen's own Close).", _ => Post("/storage/close"));
        Add("backpack_choose", "Answer a screen that asks for items: a reward that does not fit (RewardItemTrashing: pick the stacks to throw away), " +
                               "a reward choice (ItemChoice: pick the item to take), or the fishing catch with a full backpack (Keep opens the backpack: " +
                               "the picked stack is thrown away for the fish). Picks through the UI EventSystem and PickSlot, then presses confirm. " +
                               "Without items, reports which screen is open and what it offers.", BackpackChoose,
            new Prop("items", "array", "Names of the cells to pick, in order (a name twice picks two stacks)."),
            new Prop("item", "string", "One cell to pick."),
            new Prop("quality", "integer", "Only cells of this quality."),
            new Prop("confirm", "boolean", "Press confirm after the picks (default true)."),
            new Prop("cancel", "boolean", "Cancel a trashing (the reward stays unclaimed), or go back from the fishing swap to the catch card."));
        Add("rewards_status", "Unclaimed rewards: who gives them, the items and the inventory each goes to, whether they fit, and how many stacks would " +
                              "have to be thrown away. Rewards are handed over in the giver's dialogue.", _ => Get("/rewards"));

        // ---- garden ----
        Add("garden_status", "The garden: each bed (water level, the water it needs to count as watered, days held, plants, inside the garden), each plant " +
                             "(stage, progress, harvestable, watered, days to harvest if watered daily, produce, quality, walkTo), the watering can (water, " +
                             "capacity, in hand, where the spout lands while pouring), water nearby to refill from, the Seed Bag (seasons, in season), and " +
                             "garden events (planted, harvested, bed watered, can refilled). `spots` adds free planting spots per bed for a seed.",
            args => Get("/garden", Pick(args, "spots", "seed", "limit", "debug")),
            new Prop("spots", "boolean", "List free planting spots on each bed in the garden, by the game's rules."),
            new Prop("seed", "string", "With spots: the seed (default the first in the Seed Bag)."),
            new Prop("limit", "integer", "Max plants listed (default 60)."),
            new Prop("debug", "boolean", "Add the decoration boundaries (where planting is allowed)."));
        Add("garden_water", "Water the garden as a player: equip the watering can, walk beside each dry bed that has plants, face it, HOLD Use on the " +
                            "virtual pad (the can's long use) until the bed counts as watered, and refill the can at the nearest water with a tap of Use " +
                            "when it runs dry. Reports each bed's water before and after, refills, and where the spout's water lands.",
            args => GardenJob("/garden/water", args, "bed", "all", "full", "run", "timeout", "waterRadius"),
            new Prop("bed", "string", "Only this bed (index or id from garden_status)."),
            new Prop("all", "boolean", "Also water dry beds with nothing planted."),
            new Prop("full", "boolean", "Water to saturation (the days of water a bed holds) instead of just watered."),
            new Prop("run", "boolean", "Skip (run) on the way (default true)."),
            new Prop("timeout", "number", "Seconds for the job (default 300)."));
        Add("garden_refill", "Refill the watering can as a player: walk to the nearest bank where the can sees water ahead, face the water, tap Use (the refill animation).",
            args => GardenJob("/garden/refill", args, "force", "run", "timeout", "waterRadius"),
            new Prop("waterRadius", "number", "How far to look for water (default 150 m)."),
            new Prop("run", "boolean", "Skip (run) on the way (default true)."));
        Add("garden_harvest", "Harvest ripe plants: walk up to each harvestable plant, check the game highlights it, press Use, and report the produce " +
                              "(and seeds) harvested. Puts away a tool in hand that blocks harvesting by hand; refuses when the produce does not fit the backpack.",
            args => GardenJob("/garden/harvest", args, "plant", "count", "run", "timeout"),
            new Prop("plant", "string", "Only plants matching this (plant or produce name)."),
            new Prop("count", "integer", "At most this many plants (default all ripe)."),
            new Prop("run", "boolean", "Skip (run) on the way (default true)."));
        Add("garden_plant", "Plant seeds as a player: walk into the garden beside the spot, open the backpack (pad), Seed Bag tab, pick the seed (planting " +
                            "mode: state Decorate), aim the decorate ray at each spot (the aim override), tap Decorate/Pick, then leave decorate mode. Spots " +
                            "are free spots on a bed (count, bed) or one point (x, y, z). Refuses with the game's reason: outside the garden, out of season, " +
                            "not on a bed's soil, too close to another plant; `force` lets the game show its own refusal.",
            args => GardenJob("/garden/plant", args, "seed", "count", "bed", "x", "y", "z", "force", "leave", "run", "timeout"),
            new Prop("seed", "string", "The seed or the plant (e.g. 'Lettuce Seeds' or 'Lettuce'); default the first seed in the Seed Bag."),
            new Prop("count", "integer", "How many seeds (default 1), on free spots."),
            new Prop("bed", "string", "Only this bed (index or id from garden_status)."),
            new Prop("x", "number", "Plant at this point instead (with y, z)."),
            new Prop("y", "number", "Height of the point (the soil surface)."),
            new Prop("z", "number", "With x."),
            new Prop("force", "boolean", "Go on past our pre-checks and press Pick even where the game marks the spot invalid, to see the game's refusal."),
            new Prop("leave", "boolean", "Leave decorate mode afterwards (default true)."));
        Add("garden_stop", "Stop the garden job (lets go of the pad, stops the walk, clears the aim override).", _ => Post("/garden/stop"));

        // ---- decorate mode (planting is decorate mode with a seed; furniture uses it too) ----
        Add("decorate_status", "Decorate mode: whether it is on and can open here, its mode (Planting, HouseDecoration, SharedMeal), the item in hand (from storage or " +
                               "moved, type, position, rotation), the rotation snap step, the decorate ray's best hit and the item it touches, the game's verdict on the " +
                               "placement (valid, reason key and text), the storage screen (page, categories, tabs, cells), what storage holds, the placed items nearby " +
                               "(name, position, rotation, type, locked), quest steps that count placements, the aim override, and placed / refused / stashed / canceled events.",
            args => Get("/decorate", Pick(args, "radius", "limit", "storage", "meals")),
            new Prop("radius", "number", "Placed items within this many metres of the player (default 12)."),
            new Prop("limit", "integer", "Max placed items listed (default 25)."),
            new Prop("storage", "boolean", "List what storage holds (default true)."),
            new Prop("meals", "boolean", "Also list the meals in the backpack and pantry."));
        Add("decorate_aim", "Aim decorate mode's placement ray at a point (a Harmony prefix on the game's camera-forward raycast; the hits go through the game's " +
                            "own filter). `from: above` (default) casts straight down from `height` above the point; `camera` casts from the camera towards it. " +
                            "`clear` gives the aim back to the game; it is also cleared when decorate mode ends. Returns the hit and the game's verdict.",
            args => Post("/decorate/aim", Pick(args, "x", "y", "z", "from", "height", "clear", "frames", "ox", "oy", "oz")),
            new Prop("x", "number", "Point to aim at."),
            new Prop("y", "number", "Height (default the ground under x, z)."),
            new Prop("z", "number", "Point to aim at."),
            new Prop("from", "string", "Ray origin (default above): straight down from `height` above the point, from the camera, from the player's chest (walls), or from `ox, oy, oz`.", false, ["above", "camera", "player", "origin"]),
            new Prop("ox", "number", "With from=origin: the ray's start x (also oy, oz)."),
            new Prop("oy", "number", "With from=origin: start y."),
            new Prop("oz", "number", "With from=origin: start z."),
            new Prop("height", "number", "With from=above: metres above the point (default 1.5)."),
            new Prop("clear", "boolean", "Remove the override."));
        Add("decorate_pick", "Tap Decorate/Pick on the virtual pad (in GamePad mode it places on the press) and report what the game did: placed, or refused with its reason.",
            args => Post("/decorate/pick", Pick(args, "timeout")));
        Add("decorate_leave", "Leave decorate mode: hold Decorate/ExitDecorateMode past the game's long-press time (the state's own switch if that fails).", _ => Post("/decorate/leave"));
        Add("decorate_enter", "Enter decorate mode as a player: hold Select (a tap opens the map) past the game's long press, then get past its first-time tutorials. " +
                              "Refuses with the reason: not inside the homestead or a shared-meal venue (CanEnterDecor), the first-time tales not done, the player busy.",
            args => JobTool("/decorate/enter", "/decorate/job", "/decorate/stop", args, 60, "timeout", "modals"));
        Add("decorate_place", "Place an item from storage as a player: enter decorate mode, open storage (pad Y), its category and tab, pick the cell (A), aim the " +
                              "decorate ray at x, y, z (the aim override), turn it to `rotation` with the triggers, tap Pick, and report the game's verdict in its own " +
                              "words (placed, or e.g. 'Out of bounds', 'Furniture can't be placed on furniture', 'Must be placed on a wall'). A spot the game marks " +
                              "invalid is not tried (`force` presses Pick anyway) and the item goes back to storage. Stays in decorate mode unless `leave`.",
            args => JobTool("/decorate/place", "/decorate/job", "/decorate/stop", args, 90, "item", "x", "y", "z", "rotation", "rotateBy", "from", "height", "category", "force", "leave", "timeout", "modals"),
            new Prop("item", "string", "The item in storage (name or id), e.g. 'Barrel Bench'.", true),
            new Prop("x", "number", "Where to place it.", true),
            new Prop("y", "number", "Height (default the floor or ground under x, z near the player; give the table top or wall height for those)."),
            new Prop("z", "number", "Where to place it.", true),
            new Prop("rotation", "number", "World yaw in degrees to turn it to before placing."),
            new Prop("rotateBy", "number", "Or turn it by this many degrees."),
            new Prop("from", "string", "Aim the ray from above (default: floors, tables), the camera, or the player (walls).", false, ["above", "camera", "player"]),
            new Prop("height", "number", "With from=above: metres above the point the ray starts (default 1.5)."),
            new Prop("category", "string", "Storage category (default the item's own).", false, ["furniture", "decorations", "meals", "garden"]),
            new Prop("force", "boolean", "Press Pick even where the game marks the spot invalid, to see its refusal."),
            new Prop("leave", "boolean", "Leave decorate mode afterwards (default false)."));
        Add("decorate_move", "Move a placed item as a player: aim the decorate ray at it until the game touches it, Pick (picks it up), aim at x, y, z, turn it, Pick. " +
                             "Without x, z it stays put and only turns. A refused spot puts it back where it was (Cancel) and reports the game's reason.",
            args => JobTool("/decorate/move", "/decorate/job", "/decorate/stop", args, 90, "item", "nearX", "nearZ", "radius", "x", "y", "z", "rotation", "rotateBy", "from", "height", "force", "leave", "timeout"),
            new Prop("item", "string", "The placed item's name (decorate_status lists them); the nearest one to nearX, nearZ or the player."),
            new Prop("nearX", "number", "Pick the one nearest this point (with nearZ)."),
            new Prop("nearZ", "number", "With nearX."),
            new Prop("x", "number", "Where to move it."),
            new Prop("y", "number", "Height (default the floor under x, z)."),
            new Prop("z", "number", "Where to move it."),
            new Prop("rotation", "number", "World yaw to turn it to."),
            new Prop("rotateBy", "number", "Or turn it by this many degrees."),
            new Prop("from", "string", "Aim from above (default), the camera or the player.", false, ["above", "camera", "player"]),
            new Prop("force", "boolean", "Press Pick even where the game marks the spot invalid."),
            new Prop("leave", "boolean", "Leave decorate mode afterwards."));
        Add("decorate_stash", "Put a placed item (or the one in hand) back into storage as a player: aim at it and HOLD Decorate/Stash (dpad down) for the game's stash time. " +
                              "An item with things on it asks whether to stash them all: `all` answers yes.",
            args => JobTool("/decorate/stash", "/decorate/job", "/decorate/stop", args, 60, "item", "nearX", "nearZ", "radius", "all", "leave", "timeout"),
            new Prop("item", "string", "The placed item's name (default the one in hand)."),
            new Prop("nearX", "number", "Pick the one nearest this point (with nearZ)."),
            new Prop("nearZ", "number", "With nearX."),
            new Prop("all", "boolean", "Stash the items on it too when the game asks."),
            new Prop("leave", "boolean", "Leave decorate mode afterwards."));
        Add("decorate_rotate", "Turn the item in hand with the triggers (the game turns it smoothly and snaps to its rotation step), to a world yaw or by an angle.",
            args => JobTool("/decorate/rotate", "/decorate/job", "/decorate/stop", args, 30, "rotation", "rotateBy", "timeout"),
            new Prop("rotation", "number", "World yaw in degrees."),
            new Prop("rotateBy", "number", "Or turn by this many degrees."));
        Add("decorate_cancel", "Cancel the move of the item in hand (tap Decorate/Cancel, pad B): from storage it goes back to storage, a placed item back where it was.",
            args => JobTool("/decorate/cancel", "/decorate/job", "/decorate/stop", args, 20));

        // ---- shared meals ----
        Add("shared_meal_status", "Shared meals: the queued meal (venue, date, today?, guests, meals needed and at hand), a meal in progress (phase settingTable / cutscene / " +
                                  "results; each guest's cravings, the dish nearest them and the game's predicted satisfaction; dishes on the table and their seats), the " +
                                  "venue (bell ready, seats with chair and plate positions), unlocked venues, meals at hand, who the letter desk would list (can invite, " +
                                  "craving known, quest guest), the last results and the meal events.",
            args => Get("/shared-meal", Pick(args, "guests")),
            new Prop("guests", "boolean", "List the invitable townsfolk (default true)."));
        Add("shared_meal_invite", "Invite guests to a shared meal as a player: walk to the letter desk (in the home), Use, its shared-meal button, pick the venue, pick " +
                                  "each guest (exactly the venue's seats; default the quest's guests), continue, confirm the letter. The game queues the meal for tomorrow.",
            args => JobTool("/shared-meal/invite", "/shared-meal/job", "/shared-meal/stop", args, 240, "venue", "guests", "run", "timeout", "modals"),
            new Prop("guests", "array", "Guest names or ids (default: the quest's guests)."),
            new Prop("venue", "string", "Venue name (default the first unlocked)."),
            new Prop("run", "boolean", "Skip (run) on the way (default true)."));
        Add("shared_meal_start", "On the meal's day: walk to the venue's bell, Use, and confirm the start prompt (refused in the game's words when there are fewer meals " +
                                 "than guests); waits for the guests to sit down and the table-setting mode. Reports the guests, their cravings and the seats.",
            args => JobTool("/shared-meal/start", "/shared-meal/job", "/shared-meal/stop", args, 240, "confirm", "run", "timeout", "modals"),
            new Prop("confirm", "boolean", "Confirm the start prompt (default true)."),
            new Prop("run", "boolean", "Skip (run) on the way (default true)."));
        Add("shared_meal_place", "Set the table: for each guest, take a meal out of storage (pad Y, Meals, the cell), aim at the guest's plate, Pick; reports the game's " +
                                 "verdict, the seat each dish lands nearest (the guest who will eat it) and the predicted satisfaction. Default dish per guest: the " +
                                 "best by the game's own prediction (craving, loved, liked), then quality.",
            args => JobTool("/shared-meal/place", "/shared-meal/job", "/shared-meal/stop", args, 180, "dishes", "force", "timeout", "modals"),
            new Prop("dishes", "array", "Meal names in guest order (shared_meal_status lists the guests)."),
            new Prop("force", "boolean", "Press Pick even where the game marks the spot invalid."));
        Add("shared_meal_eat", "Start the meal (pad Select) once each guest has a dish, get through the cutscene (skipped the player's way once it plays, by holding A; " +
                               "`skip: false` watches it), then the results screen (A, Continue). Reports each guest's dish, satisfaction, XP and friendship level.",
            args => JobTool("/shared-meal/eat", "/shared-meal/job", "/shared-meal/stop", args, 360, "skip", "timeout", "modals"),
            new Prop("skip", "boolean", "Skip the cutscene the player's way (default true)."));
        Add("shared_meal", "The meal's day in one call: ring the bell and confirm (shared_meal_start), place one dish per guest (shared_meal_place), eat (cutscene, " +
                           "results). Reports guests, dishes, seats and results.",
            args => JobTool("/shared-meal/run", "/shared-meal/job", "/shared-meal/stop", args, 600, "dishes", "skip", "confirm", "force", "run", "timeout", "modals"),
            new Prop("dishes", "array", "Meal names in guest order (default each guest's best predicted dish)."),
            new Prop("skip", "boolean", "Skip the cutscene the player's way (default true)."),
            new Prop("run", "boolean", "Skip (run) on the way (default true)."));
        Add("debug_shared_meal", "TEST AID, changes the save: `today` moves the queued meal to today so the bell rings now; `simulate` eats the queued meal without " +
                                 "playing it (SharedMealManager.SimulateQueuedSharedMeal, the quests' own skip: backpack meals handed round, XP added, no letters).",
            args => Post("/debug/shared-meal", Pick(args, "today", "simulate")),
            new Prop("today", "boolean", "Move the queued meal to today."),
            new Prop("simulate", "boolean", "Eat the queued meal without playing it."));

        // ---- shops ----
        Add("shop_status", "Shops: the open shop screen (shop, owner, page Buying/Selling, money, each item with its price or sale value, affordable, the " +
                           "transaction being set up) and the shops in the loaded world with who works them now (a shop is only open while its NPC " +
                           "works it), plus the trades seen (bought / sold, money before and after).", _ => Get("/shop"));
        Add("shop_open", "Open a shop: walk up to a shopkeeper at work, talk, continue to their shop choice ('What have you got for sale?') and pick it; " +
                         "waits for the shop screen (state BuySell). If a dialogue is open already it carries on from there.", ShopOpen,
            new Prop("npc", "string", "Shopkeeper or shop (default the nearest shopkeeper at work)."),
            new Prop("page", "string", "Which shop choice to prefer (default buy).", false, ["buy", "sell"]),
            new Prop("menus", "string", "A menu before the shop choice with no shop choice in it (an NPC's first-meeting story talk): stop (default) or answer with its first choice.", false, ["stop", "first"]),
            new Prop("run", "boolean", "Skip (run) on the way (default true)."),
            new Prop("timeout", "number", "Seconds (default 150)."));
        Add("shop_trade", "On the open shop: buy or sell `count` × `item`. Switches the page (BuySellUI/EnterBuyMode or EnterSellMode on the pad), picks the " +
                          "item's cell (the transaction opens at 1), sets the quantity with the transaction's own increment / max, and presses its confirm " +
                          "button. Reports money before and after, the trade and the inventory changes.",
            args => Post("/shop/trade", Pick(args, "item", "count", "mode", "quality", "confirm", "force", "wait")),
            new Prop("item", "string", "Item name.", true),
            new Prop("mode", "string", "buy (default) or sell.", false, ["buy", "sell"]),
            new Prop("count", "string", "How many (default 1), or 'max' (the most the game allows: stock, money, room)."),
            new Prop("quality", "integer", "Only stacks of this quality (selling)."),
            new Prop("confirm", "boolean", "Press confirm (default true); false leaves the transaction open."),
            new Prop("wait", "number", "Seconds to wait for a purchase another game decides (the Multiplayer mod's client; default 3): reported as pending."));
        Add("shop_page", "Switch the open shop to its Buy or Sell page (BuySellUI/EnterBuyMode or EnterSellMode on the pad; they fire on release).",
            args => Post("/shop/page", Pick(args, "page")),
            new Prop("page", "string", "buy or sell.", true, ["buy", "sell"]));
        Add("shop_close", "Close the shop: BuySellUI/Close on the pad (cancels an open transaction first), else the screen's own close.", _ => Post("/shop/close"));
        Add("shop_buy", "Buy from a shop in one call: walk to the shopkeeper at work, open the shop (shop_open), buy `count` × `item` (shop_trade), close it. " +
                        "Reports the money change and what arrived (furniture goes to Storage, seeds to the Seed Bag).",
            args => ShopBuySell(args, "buy"),
            new Prop("item", "string", "Item name.", true),
            new Prop("count", "string", "How many (default 1), or 'max'."),
            new Prop("npc", "string", "Shopkeeper or shop (default the nearest at work)."),
            new Prop("menus", "string", "First-meeting story menus before the shop choice: stop (default) or first.", false, ["stop", "first"]),
            new Prop("close", "boolean", "Close the shop afterwards (default true)."),
            new Prop("wait", "number", "Seconds to wait for a purchase another game decides (the Multiplayer mod's client; default 3)."));
        Add("shop_sell", "Sell to a shop in one call: walk to the shopkeeper at work, open the shop, switch to its Sell page, sell `count` × `item` from the " +
                         "backpack, close it. Reports the money change.",
            args => ShopBuySell(args, "sell"),
            new Prop("item", "string", "Item name.", true),
            new Prop("count", "string", "How many (default 1), or 'max' (the whole stack)."),
            new Prop("quality", "integer", "Only stacks of this quality."),
            new Prop("npc", "string", "Shopkeeper or shop (default the nearest at work)."),
            new Prop("menus", "string", "First-meeting story menus before the shop choice: stop (default) or first.", false, ["stop", "first"]),
            new Prop("close", "boolean", "Close the shop afterwards (default true)."));

        // ---- mail ----
        Add("mail_status", "The mail: the letters in the mailbox, newest first (sender, title, text, attachments, read, items awaiting claim and whether they " +
                           "fit the backpack), the letters queued for the next morning, the archive count (`all` lists it), the mailboxes loaded (distance, " +
                           "new-mail flag), the open mailbox screen, and the letters read and closes seen.",
            args => Get("/mail", Pick(args, "all", "text", "limit")),
            new Prop("all", "boolean", "Also list the archived letters, and the queued letters' texts."),
            new Prop("text", "boolean", "Include the letters' texts (default true)."),
            new Prop("limit", "integer", "Letters per list (default 30)."));
        Add("mail_check", "Check the mail as a player does: walk to the nearest mailbox (by the player's home), press Use, read every letter with its " +
                          "own pick, claim the attached items with a second pick, close the mailbox with Back (pad B), and report each letter " +
                          "(sender, title, text), what arrived in the inventory, what could not be claimed (backpack full) and whether the quests moved.",
            MailCheck,
            new Prop("claim", "boolean", "Claim attached items (default true)."),
            new Prop("mail", "string", "Only letters matching this id, title or sender."),
            new Prop("close", "boolean", "Close the mailbox afterwards (default true)."),
            new Prop("run", "boolean", "Skip (run) on the way (default true)."),
            new Prop("timeout", "number", "Seconds for the walk (default 150)."));
        Add("mail_open", "Walk up to the nearest mailbox and press Use, then wait for the mailbox screen (game state Mailbox).", MailOpen,
            new Prop("name", "string", "Part of the mailbox's hierarchy path (default: the nearest)."),
            new Prop("run", "boolean", "Skip (run) on the way (default true)."),
            new Prop("timeout", "number", "Seconds (default 150)."));
        Add("mail_read", "On the open mailbox screen: read every letter (or those matching `mail`) with its own pick, and claim its items with a second " +
                         "pick. Items that do not fit stay attached; the game shows 'backpack full'.",
            args => Post("/mail/read", Pick(args, "mail", "claim", "timeout")),
            new Prop("mail", "string", "Only letters matching this id, title or sender."),
            new Prop("claim", "boolean", "Claim attached items (default true)."),
            new Prop("timeout", "number", "Seconds (default 20, max 25)."));
        Add("mail_close", "Close the mailbox screen: Back on the virtual pad (it fires on release), or the screen's own OnBack.", _ => Post("/mail/close"));

        // ---- cutscenes ----
        Add("cutscene_status", "What cutscene plays now: quest cutscenes (game state CutScene), the cutscene manager's scenes (state Cutscene), the credits, " +
                               "quest timelines (played in the world with no state), a night's scenes; each with its quest, whether the player can skip it, " +
                               "whether it holds the player, time and duration. Also the skip prompt (it shows for 4 s after any button press), the game's " +
                               "signals and the last cutscenes seen (how long, how they ended). `all` lists the cutscenes the loaded scenes hold.",
            args => Get("/cutscene", Pick(args, "all", "name", "limit")),
            new Prop("all", "boolean", "List the quest cutscenes, quest timelines and quest-triggered scenes of the loaded scenes, with their quests."),
            new Prop("name", "string", "With all: filter by path or quest name."),
            new Prop("limit", "integer", "History entries (default 10)."));
        Add("cutscene_wait", "Wait until the cutscene ends: no quest cutscene, cutscene-manager scene, credits or quest timeline plays for a second, with the " +
                             "screen faded in. Reports the cutscenes that played meanwhile. `skip` skips skippable ones the player's way on the way. " +
                             "Nights are not waited for (game_wait day_transition_done).", CutsceneWait,
            new Prop("skip", "boolean", "Skip the skippable ones (hold UI/PickHold) instead of watching them."),
            new Prop("timelines", "boolean", "Wait for quest timelines too (default true)."),
            new Prop("timeout", "number", "Seconds (default 180)."));
        Add("cutscene_skip", "Skip the cutscene playing. `method: hold` is the player's way: hold UI/PickHold (pad A) 1.5 s while the skip prompt shows (the " +
                             "press itself shows it). `direct` calls the game's own cancel (QuestCutscene.Skip, CutsceneController.Cancel, " +
                             "CreditsUIScreen.Skip). `auto` (default): hold, then direct. A cutscene the player cannot skip, or a quest timeline, needs " +
                             "`method: direct, force: true` (a TEST AID: its quest step completes as if it had played).",
            args => Post("/cutscene/skip", Pick(args, "method", "force", "kind", "timeout")),
            new Prop("method", "string", "How (default auto).", false, ["auto", "hold", "direct"]),
            new Prop("force", "boolean", "With direct: end one the player cannot skip (test aid)."),
            new Prop("kind", "string", "Which, when several play.", false, ["questCutscene", "cutscene", "credits", "questTimeline"]),
            new Prop("timeout", "number", "Seconds to wait for it to end after a direct skip (default 10)."));

        // ---- cooking ----
        Add("cooking_status", "Cooking: the sub-state (RecipeSelect, IngredientSelect, PrepAndCook, CookingResult, CookingProficiency), the recipe with its " +
                              "ingredients and ideal texture, the ingredient slots, the station being worked and its minigame (kind, progress, taps / " +
                              "circles / shakes), the meal's texture so far, the result, the last meals made, and the kitchens loaded nearby. " +
                              "`kitchen` lists every station of the kitchen with the minigame each plays and whether it is unlocked.",
            args => Get("/cooking", Pick(args, "kitchen", "stations")),
            new Prop("kitchen", "boolean", "Also list the kitchen's stations and their minigames."),
            new Prop("stations", "boolean", "Also list the kitchens (CookingController) loaded nearby (default: when not cooking)."));
        Add("cook", "Cook a whole meal: walk to the nearest kitchen and press Use (unless cooking already), pick the recipe, fill the ingredient slots " +
                    "(named ingredients in slot order, else the best quality offered), confirm, then for each preparation step pick a station (the " +
                    "first of `stations` offered, else the game's default) and a seasoning (the first of `seasoning` offered, else the first in " +
                    "the list, 'No seasoning' when allowed), play its minigame on the virtual gamepad (tap, stir, shake; timers are tapped down), " +
                    "store the meal and close. Reports every step and the meal (quality, flavour, texture against the recipe's ideal). " +
                    "The kitchen must be loaded and reachable on foot: from outside the player's home, warp inside first.", Cook,
            new Prop("recipe", "string", "Meal or recipe name, e.g. 'Very Good Fish Cakes' (grid_list kind=recipe on the recipe screen).", true),
            new Prop("ingredients", "array", "Ingredient names in slot order (cooking_status shows the slots); missing ones get the best quality offered."),
            new Prop("stations", "array", "Preferred station types for steps that offer a choice, e.g. ['Fry'] or ['Stir', 'Pickle']."),
            new Prop("seasoning", "array", "Preferred seasonings at seasoning stations, e.g. ['Hedge Mustard']."),
            new Prop("store", "string", "Where the meal goes (default backpack; the Pantry button only exists once the first-time tutorial is done).", false, ["backpack", "pantry"]),
            new Prop("close", "boolean", "Close the cooking screen afterwards (default true)."),
            new Prop("play", "object", "Minigame options: {stopAt: 0..1 or {Chop: 0.3, Fry: 0.6}} exits a step early (ExitStageNow) to steer the " +
                                       "meal's texture; tapInterval (0.12 s), stirSpeed (720 deg/s), shakeInterval (0.1 s), timeout per step (60 s)."),
            new Prop("timeout", "number", "Seconds to wait for the whole meal (default 420)."));
        Add("cooking_play", "Play the current preparation step's minigame on the virtual gamepad until it completes: tap (CookingUI/Select), stir " +
                            "(left-stick circles), shake (left-stick flicks along the station's axis), instant (waits); timer stations such as the " +
                            "frying pan fill by themselves and each tap shortens them. Fails fast when the game waits for a station or seasoning pick.",
            args => Post("/cooking/play", Pick(args, "stopAt", "timeout", "tapInterval", "stirSpeed", "shakeInterval")),
            new Prop("stopAt", "number", "Exit early (ExitStageNow) once the step's progress reaches this (0..1), to steer the texture."),
            new Prop("timeout", "number", "Seconds (default 25, max 25)."),
            new Prop("tapInterval", "number", "Seconds between taps (default 0.12)."),
            new Prop("stirSpeed", "number", "Stick degrees per second when stirring (default 720)."),
            new Prop("shakeInterval", "number", "Seconds between shakes (default 0.1)."));
        Add("cooking_confirm", "On the ingredient screen with every slot filled: press the confirmation (cook) button.", _ => Post("/cooking/confirm"));
        Add("cooking_store", "On the cooking result screen: store the meal in the backpack (default) or the pantry.",
            args => Post("/cooking/store", Pick(args, "to")),
            new Prop("to", "string", "backpack or pantry.", false, ["backpack", "pantry"]));
        Add("cooking_close", "On the recipe screen: press Close (on the virtual gamepad) and wait until cooking ends.", _ => Post("/cooking/close"));

        // ---- time, sleep, the day cycle ----
        Add("time_status", "The game clock: date, time, day period (Dawn, Morning, Afternoon, Evening, Night) with their hours, season, weather, whether " +
                           "time runs (it stops in menus, dialogue and cutscenes) and real seconds per game hour; the player's sleepiness (Normal, Drowsy " +
                           "from 9 PM, FallingAsleep, PassedOut at midnight, with time until each, and the pass-out mail), the day transition running and " +
                           "the last ones with each sub-state's time, and the beds loaded nearby with the day periods they can be used in.",
            args => Get("/time", Pick(args, "limit")),
            new Prop("limit", "integer", "Max beds listed (default 10)."));
        Add("sleep", "Sleep through the night: walk to the nearest loaded bed and press Use, confirm 'sleep until morning', wait through the night's " +
                     "sub-states (TransitionConfirmation, RoamingToSequenceFade, DateChanging, PlayerGoingToSleepCutScene, NightCutScene, DaySummary, " +
                     "NewDayCutScene, SequenceToRoamingFade), press Continue on the day summary, and return once the player can move on the new day. In a multiplayer room (the Multiplayer " +
                     "mod's shared night, G-23) the host's bed ends the day for everyone (every other player is warped beside it and sleeps too), " +
                     "and a client's bed is refused: its page says the host ends the day with Sleep off; the tool then closes the page and returns " +
                     "phase 'refused'. Under the mod's everyone-in-bed rule (G-19; since A-13 the host's Everyone Goes To Bed setting) a confirmed bed waits for the other players: the " +
                     "tool returns at once with phase 'waiting for the others', and the job goes on through the night when it starts (game_api GET /sleep). " +
                     "Reports each sub-state with its time, the dates before and after, the summary's text and the autosave written. Refuses at once " +
                     "when the bed does not work in the current day period, saying when it will. If the player is passing out (a day transition " +
                     "already runs), it follows that one instead. THE GAME AUTOSAVES AT THE END OF EVERY NIGHT: back up the saves first.", Sleep,
            new Prop("bed", "string", "Name or hierarchy path of the bed (time_status lists them; default: the nearest)."),
            new Prop("confirm", "boolean", "Confirm the 'sleep until morning?' question (default true); false stops there (answer with modal_answer)."),
            new Prop("force", "boolean", "Press Use even when the bed's day periods say it will not work (it then only plays a bark)."),
            new Prop("run", "boolean", "Skip (run) on the way (default true)."),
            new Prop("timeout", "number", "Seconds for the whole night (default 240)."));

        // ---- test aids (debug_*): shortcuts to later parts of the game; debug_list lists them with their routes ----
        Add("debug_list", "List every test aid (debug shortcut) with its tool, HTTP routes and what it changes: the save, or only this session. " +
                          "Test aids reach later parts of the game quickly (items, money, unlocks, time, weather, story, friendship, clubs). " +
                          "WHAT THEY CHANGE IS WRITTEN INTO THE NEXT SAVE (a checkpoint, or the autosave after every night): back up first " +
                          "(save_backup) and roll back after (save_discard_new while the game runs, game_quit, save_restore).", _ => Get("/debug"));
        Add("debug_time", "TEST AID: set the clock, any of these in one call: the time of day on the same date (hour/minute or addMinutes/addHours; " +
                          "changes the save; the game's OverrideTimeWithoutSleepSequence, e.g. 20:00 so beds work, 23:55 to pass out); the season " +
                          "(override without changing the date: forageables, fish and the world follow it; this session only); the weather " +
                          "(Dry, Rainy, Snowy; this session only); the clock's speed or pause (this session only). 'off' removes a season or " +
                          "weather override. For another day or date use debug_next_day. Returns the clock.", DebugTime,
            new Prop("hour", "integer", "Hour, 0-23, same date."),
            new Prop("minute", "integer", "Minute, 0-59 (default 0)."),
            new Prop("addMinutes", "integer", "Instead of hour/minute: move the clock by this many minutes (same date)."),
            new Prop("addHours", "integer", "Instead of hour/minute: move the clock by this many hours (same date)."),
            new Prop("season", "string", "Season override, or 'off'.", false, ["Spring", "Summer", "Autumn", "Winter", "off"]),
            new Prop("weather", "string", "Weather override, or 'off'.", false, ["Dry", "Rainy", "Snowy", "off"]),
            new Prop("realSecondsPerGameHour", "number", "Real seconds per game hour, 0.5-3600 (this install: 60)."),
            new Prop("pause", "boolean", "true stops the clock, false lets it run."));
        Add("debug_next_day", "TEST AID, changes the save: skip to a later day without a bed, or to the next date in a season, with the game's own debug " +
                              "day transition (DoDayTransition 'Debug'): fade, night cutscene, day summary, new-day shot and the AUTOSAVE, as after a " +
                              "night in bed, but no confirmation or going-to-bed scene. Day-change logic (quests waiting for the next day, plants, " +
                              "spawner refreshes, the season) runs. Waits like sleep and reports the same.", NextDay,
            new Prop("days", "integer", "Days ahead (default 1, max 112)."),
            new Prop("season", "string", "Instead of days: the next date in this season (with `day`).", false, ["Spring", "Summer", "Autumn", "Winter"]),
            new Prop("day", "integer", "With season (or alone): the day of the month, 1-14 (default 1)."),
            new Prop("hour", "integer", "Wake-up hour, 0-23 (default: dawn)."),
            new Prop("minute", "integer", "Wake-up minute (default 0)."),
            new Prop("teleport", "boolean", "Wake at the home bed's spot, as after sleeping (default false: stay put)."),
            new Prop("timeout", "number", "Seconds (default 240)."));
        Add("debug_items", "Search the game's item types by name (localised name or id): id, kind (recipe, seed, tool, food), the inventory it goes " +
                           "to, stack size; for recipes the meal, ingredients, the stations they can use and the seasons. Use it to find the " +
                           "exact name for debug_give, or a recipe that uses a station (station = Stir finds saucepan recipes).",
            args => Get("/debug/items", Pick(args, "name", "kind", "station", "limit")),
            new Prop("name", "string", "Part of the name or id (exact matches first)."),
            new Prop("kind", "string", "Only this kind.", false, ["recipe", "seed", "tool", "food"]),
            new Prop("station", "string", "Only recipes whose fixed ingredients can use this kitchen station, e.g. Stir (saucepan), Grind, Mix, Pickle, Fry, Chop."),
            new Prop("limit", "integer", "Max listed (default 40)."));
        Add("debug_give", "TEST AID, changes the save: give items by name and count, as the game's inventory debug panel does (ItemManager.CreateItem, " +
                          "Inventory.Add), with a quality (stars) and a flavour. They go to the inventory named, else the item's own (ingredients and " +
                          "forageables: Backpack; tools: Tools; furniture: Storage). Recipes (unlocks the recipe) and seeds always go to their own " +
                          "inventory. Items that do not fit are not added and are counted.",
            args => Post("/debug/items/give", Pick(args, "item", "kind", "count", "quality", "flavour", "inventory")),
            new Prop("item", "string", "Item name or id, e.g. 'Hedge Mustard', 'Carrot', 'Ripened Raspberry Jam Recipe' (debug_items searches). A meal and its recipe share a name: the meal is given unless kind is recipe or the name ends in 'Recipe'.", true),
            new Prop("kind", "string", "Only items of this kind.", false, ["recipe", "seed", "tool", "food"]),
            new Prop("count", "integer", "How many (default 1, max 999)."),
            new Prop("quality", "integer", "Quality in stars, 1-5."),
            new Prop("flavour", "string", "Flavour for meals and ingredients.", false, ["Bitter", "Salty", "Sour", "Spicy", "Sweet"]),
            new Prop("inventory", "string", "Target inventory: Backpack, Pantry, Storage, Tools, SeedBag, Quest... (inventory lists them)."));
        Add("debug_remove", "TEST AID, changes the save: destroy items by name and count, from one inventory or from every inventory that holds them " +
                            "(Backpack first).",
            args =>
            {
                JsonObject body = Pick(args, "item", "kind", "count", "quality", "inventory");
                if (Bool(args, "all", false))
                {
                    body["count"] = "all";
                }

                return Post("/debug/items/remove", body);
            },
            new Prop("item", "string", "Item name or id.", true),
            new Prop("kind", "string", "Only items of this kind.", false, ["recipe", "seed", "tool", "food"]),
            new Prop("count", "integer", "How many (default 1)."),
            new Prop("all", "boolean", "Remove every one."),
            new Prop("quality", "integer", "Only this quality."),
            new Prop("inventory", "string", "Only from this inventory."));
        Add("debug_money", "TEST AID, changes the save: set the player's money, or add to it (negative subtracts).",
            args => Post("/debug/money", Pick(args, "set", "add")),
            new Prop("set", "integer", "New amount."),
            new Prop("add", "integer", "Amount to add (negative subtracts)."));
        Add("debug_unlocks", "Every unlock the game knows, by category, locked or unlocked: tool (watering can and other tools and their upgrades), " +
                             "station (kitchen stations), recipe, room (the home's rooms for decorating), garden (garden areas), sharedMeal (shared-meal " +
                             "places), map (map places), object (chickens and other unlockable things in the loaded world), reward (unlock keys rewards give).",
            args => Get("/debug/unlocks", Pick(args, "category", "name", "locked", "limit")),
            new Prop("category", "string", "Only this category.", false, ["tool", "station", "recipe", "room", "garden", "sharedMeal", "map", "object", "reward"]),
            new Prop("name", "string", "Part of the name or key."),
            new Prop("locked", "boolean", "true: only locked ones; false: only unlocked ones."),
            new Prop("limit", "integer", "Max listed (default 200)."));
        Add("debug_unlock", "TEST AID, changes the save: unlock something with the game's own unlock calls (UnlockManager.NotifyUnlockRequest, as its " +
                            "debug panels do): a tool (e.g. the watering can), a kitchen station (Stir = saucepan, Grind = mortar, Pickle, Mix), a recipe " +
                            "(adds the recipe item), a home room (DecorationAreaManager.UnlockArea), a garden area, a shared-meal place, a map place, " +
                            "chickens and other unlockables. By key, by name (narrowed by category), or a whole category with all.",
            args => Post("/debug/unlock", Pick(args, "key", "name", "category", "all", "prompt")),
            new Prop("key", "string", "The unlock key (debug_unlocks lists them)."),
            new Prop("name", "string", "Name or part of it, e.g. 'Watering Can', 'Stir', 'House_UnlockArea_02'."),
            new Prop("category", "string", "Narrow to a category.", false, ["tool", "station", "recipe", "room", "garden", "sharedMeal", "map", "object", "reward"]),
            new Prop("all", "boolean", "Unlock every match (with category: the whole category)."),
            new Prop("prompt", "boolean", "Show the game's unlock prompt (default false)."));
        Add("debug_progress", "Progress values: friendship with every NPC (level, XP, met), fellowship ('Become a Local': act, village points, each act's " +
                              "gate) and the clubs' levels and XP (fishing, cooking, gardening, foraging).",
            args => Get("/debug/progress", Pick(args, "name")),
            new Prop("name", "string", "Only NPCs whose key or name contains this."));
        Add("debug_relationship", "TEST AID, changes the save: set an NPC's friendship level or XP, add XP, or mark them met (as the game's relationship " +
                                  "debug panel). Friendship levels unlock rewards, relationship tales and gift requests.",
            args => Post("/debug/relationship", Pick(args, "npc", "all", "category", "level", "xp", "addXp", "met", "prompt")),
            new Prop("npc", "string", "The NPC's key (e.g. Old_Noakes) or name."),
            new Prop("all", "boolean", "Every relationship instead (with `category` to narrow it)."),
            new Prop("category", "string", "With all: only this relationship category."),
            new Prop("level", "integer", "New friendship level."),
            new Prop("xp", "integer", "New XP."),
            new Prop("addXp", "integer", "XP to add."),
            new Prop("met", "boolean", "Mark as met."),
            new Prop("prompt", "boolean", "Show the game's prompts (default false)."));
        Add("debug_fellowship", "TEST AID, changes the save: set or add village points (the fellowship, 'Become a Local'). The story's acts are gated " +
                                "by them: an act ends once its points are reached and its gate quest completes.",
            args => Post("/debug/fellowship", Pick(args, "villagePoints", "add")),
            new Prop("villagePoints", "integer", "New total."),
            new Prop("add", "integer", "Points to add (shows the game's prompt)."));
        Add("debug_club", "TEST AID, changes the save: set a club's level or XP, or add XP (as the game's club debug panel). Fishing Club level 2 lets " +
                          "size-2 fish bite, level 3 the biggest ones.",
            args => Post("/debug/club", Pick(args, "club", "level", "xp", "addXp", "prompt")),
            new Prop("club", "string", "The club.", true, ["fishing", "cooking", "gardening", "foraging"]),
            new Prop("level", "integer", "New level."),
            new Prop("xp", "integer", "New XP."),
            new Prop("addXp", "integer", "XP to add."),
            new Prop("prompt", "boolean", "Show the game's prompts (default false)."));
        Add("debug_garden", "TEST AID, changes the save: water every plant, water every garden bed, or grow every planted plant by some days (as the " +
                            "game's gardening debug panel); lists the plants with stage, harvestable and watered.",
            args => Post("/debug/garden", Pick(args, "water", "beds", "grow")),
            new Prop("water", "boolean", "Water every plant to saturation."),
            new Prop("beds", "boolean", "Water every garden bed."),
            new Prop("grow", "integer", "Grow every planted plant by this many days (max 30)."));
        Add("debug_story", "The story's acts and main tales in flow order (read from the game's Articy quest flow), each with its state: Idle (to come), " +
                           "Active, Complete. Use it to choose a target for debug_story_skip_to. `all` adds secondary and relationship tales, " +
                           "discoveries and moments.",
            args => Get("/debug/story", Pick(args, "all", "type", "name", "limit")),
            new Prop("all", "boolean", "Every kind of tale, not just acts and primary tales."),
            new Prop("type", "string", "Only this kind.", false, ["Act", "PrimaryTale", "SecondaryTale", "Relationship", "Discovery", "Moment"]),
            new Prop("name", "string", "Only tales whose name or technical name contains this."),
            new Prop("limit", "integer", "Max listed (default 200)."));
        Add("debug_story_skip_to", "TEST AID, changes the save: skip the story forward until a named quest or tale is active. It skips the tracked tale's " +
                                   "current step with the game's own skip (QuestManager.SkipQuest), waits for the quests to move on, and repeats, up to " +
                                   "maxSkips. It presses through tutorials and other modals and continues dialogue on the way (the first choice, unless " +
                                   "dialogue = stop) and cancels a reward that does not fit the backpack. It stops at a real decision (a reward choice) and when a skip changes nothing (an act waiting for " +
                                   "village points: debug_fellowship). Reports every skip.", StorySkipTo,
            new Prop("quest", "string", "Target: a tale's name or technical name from debug_story, or any quest node's technical name or id.", true),
            new Prop("maxSkips", "integer", "Safety limit (default 40)."),
            new Prop("stepTimeout", "number", "Seconds to wait for one skip to take effect before skipping its whole tale (default 20)."),
            new Prop("dialogue", "string", "continue (default: first choice) or stop at a dialogue choice.", false, ["continue", "stop"]),
            new Prop("backpackFull", "string", "A reward that does not fit the backpack: cancel its trashing screen (default; the reward stays unclaimed and is offered again) or stop.", false, ["cancel", "stop"]),
            new Prop("timeout", "number", "Seconds for the whole job (default 600)."));
        Add("debug_quest_skip", "TEST AID, changes the save: skip one active quest with the game's own skip (QuestManager.SkipQuest): each of its nodes " +
                                "runs its skip action (warps, items, flags) on the next quest update, so the story moves on as if played. To skip " +
                                "several steps up to a target, use debug_story_skip_to.",
            args => Post("/quests/skip", Pick(args, "name", "next")),
            new Prop("name", "string", "An active quest's name, Articy technical name or id (quest_status with all=true lists them).", true),
            new Prop("next", "boolean", "Also skip the nodes after it."));
        Add("debug_tutorials_skip", "TEST AID, changes the save: the game's own Skip-tutorials setting (Lorebook > Settings) on or off in the loaded world. " +
                                    "It is stored IN THE SAVE: the next autosave or checkpoint keeps it, and loading a save sets it from that save. A " +
                                    "few tutorial steps ignore it.",
            args => Post("/tutorials/skip", Pick(args, "skip", "sticky")),
            new Prop("skip", "boolean", "true = skip tutorials, false = show them again (unseen ones come back).", true),
            new Prop("sticky", "boolean", "Re-apply after every save load (checkpoint loads, Continue) until set again or the game quits."));
        Add("debug_fish", "TEST AID (this session only): the game's own fish debug override (FishingManager.FishDebugOverride): every new fish shadow, " +
                          "and the wandering ones now, carry the named fish, e.g. a Pike, which normal play only offers from Fishing Club level 3. " +
                          "`off` clears it.",
            args => Post("/fishing/debug-fish", Pick(args, "fish", "quality", "off")),
            new Prop("fish", "string", "Fish name (fishing_fish lists them)."),
            new Prop("quality", "integer", "Force the quality, 1-3."),
            new Prop("off", "boolean", "Clear the override."));
        Add("debug_handins", "Where the story asks for items in dialogue (read only): every cost hand-in, gifting and trading node in the game's dialogue " +
                             "data, with the cost (items or category, count, quality, by season), the NPC, the tale it belongs to and whether the " +
                             "backpack holds it now; and every NPC's trade list (reward, costs, friendship levels). Use it to choose a " +
                             "debug_story_skip_to target and what to debug_give.",
            args => Get("/debug/handins", Pick(args, "kind", "name", "limit")),
            new Prop("kind", "string", "Only this kind.", false, ["cost", "gift", "trade"]),
            new Prop("name", "string", "Only rows mentioning this (an NPC, item, tale, node)."),
            new Prop("limit", "integer", "Max nodes listed (default 100)."));
        Add("debug_rewards", "The rewards database (read only): each reward's items, whether it offers a choice of item, unlocks, and what it gives " +
                             "besides (friendship XP with its giver, village points, coins, club XP). `choice: true` lists the rewards that offer a " +
                             "choice; queue one with debug_reward_queue to reach the ItemChoice screen. `friendship: true` lists those that raise " +
                             "friendship with their giver.",
            args => Get("/debug/rewards", Pick(args, "choice", "friendship", "name", "limit")),
            new Prop("choice", "boolean", "Only rewards that do (true) or do not (false) offer a choice."),
            new Prop("friendship", "boolean", "Only rewards that give friendship XP to their giver."),
            new Prop("name", "string", "Reward key or item name contains this."),
            new Prop("limit", "integer", "Max listed (default 60)."));
        Add("debug_reward_queue", "TEST AID, changes the save: queue a copy of a reward for an NPC (RewardsManager.QueueReward, as quests do). Talking to " +
                                  "them then offers it, and their reward dialogue hands it over; with a full backpack the game asks which stacks to " +
                                  "throw away (answer with backpack_choose). `choice` makes the copy a choice of item, to reach the ItemChoice screen.",
            args => Post("/rewards/queue", Pick(args, "reward", "giver", "choice")),
            new Prop("reward", "string", "Reward key, e.g. Reward_LST_Completion (Old Noakes' Cream and Milk); debug_rewards lists them.", true),
            new Prop("giver", "string", "The NPC's relationship key, e.g. Old_Noakes.", true),
            new Prop("choice", "boolean", "Make this copy offer a choice of its items (session only, not saved): no reward in the game's data does, so " +
                                          "the ItemChoice screen is otherwise never seen. Pick with modal_advance {choose: item} or backpack_choose."));
        Add("debug_cutscene_play", "TEST AID (this session; a cutscene can move the clock or the camera): play a cutscene again, to test cutscene_wait and " +
                                   "cutscene_skip without replaying the story. `name` is a loaded quest cutscene (its path or quest name; cutscene_status " +
                                   "{all} lists them), played through the game's own QuestCutSceneGameState.PlayDirector with its quest untouched, or a " +
                                   "cutscene manager scene (the intro scenes). `allowSkip` lets the player skip this run: no quest cutscene in the game does.",
            args => Post("/cutscene/play", Pick(args, "name", "allowSkip")),
            new Prop("name", "string", "Quest cutscene path or quest name, or a cutscene manager scene name.", true),
            new Prop("allowSkip", "boolean", "Let the player skip this run (default: the cutscene's own setting)."));
        Add("debug_mail_list", "The mail database (read only): every letter's id, title, sender, category, whether it is instant (in the mailbox at " +
                               "once) or arrives the next morning, and its reward. Use an id with debug_mail.",
            args => Get("/debug/mail", Pick(args, "name", "limit")),
            new Prop("name", "string", "Id, sender or title contains this."),
            new Prop("limit", "integer", "Max listed (default 40)."));
        Add("debug_mail", "TEST AID, changes the save: `mail` queues a letter by id (MailManager.QueueGenericMail, as the game's inventory debug panel; " +
                          "a reward letter queues its reward too); `reward` + `giver` mails a copy of a reward in the giver's overflow letter, as " +
                          "the game does when the backpack is full ('Please have the goods delivered'); `deliver` puts the queued letters in the " +
                          "mailbox now, as the next morning does.",
            args => Post("/debug/mail", Pick(args, "mail", "reward", "giver", "deliver")),
            new Prop("mail", "string", "A letter id from debug_mail_list, e.g. Mail_Meal_Missed_Nefi."),
            new Prop("reward", "string", "A reward key (debug_rewards), mailed with `giver`."),
            new Prop("giver", "string", "The reward's giver, an NPC id such as Old_Noakes."),
            new Prop("deliver", "boolean", "Deliver the queued letters now."));

        // ---- quests / inventory (read-only) ----
        Add("quest_status", "The player's tales and their active steps: localised step text, progress (count/total), target places and characters " +
                            "with positions and a walkable `walkTo` point, plus `tracked` (the pinned tale and step the on-screen tracker shows), " +
                            "IsFTUEComplete and change `versions` (pass versions.version to quest_wait).",
            args => Get("/quests", Pick(args, "all")),
            new Prop("all", "boolean", "Also list every active quest, hidden bookkeeping quests included (id, name, technical name)."));
        Add("quest_wait", "Wait until the quests change, then return quest_status. `what`: tracker (default: a tale or step starts or ends, a step's " +
                          "text or progress count changes), quests (any active quest starts or ends, hidden ones included), or completed (a quest " +
                          "completes). Without `since` it waits for the next change from now.", QuestWait,
            new Prop("what", "string", "Which counter to watch (default tracker).", false, ["tracker", "quests", "completed"]),
            new Prop("since", "integer", "The counter's value to wait past: versions.version, versions.questsVersion or versions.completedCount from quest_status."),
            new Prop("timeout", "number", "Seconds (default 120)."));
        Add("inventory", "The player's inventories (Backpack, Tools, Storage, Pantry, SeedBag, Quest...) with item names, counts, stacks and " +
                         "capacity in stacks (cells), the money, the equipped tool and the tool wheel's slots, and recent item changes " +
                         "(added, removed, transferred, money). Recipes and Wardrobe are only counted unless asked for.",
            args => Get("/inventory", Pick(args, "inventory", "empty", "full", "ids")),
            new Prop("inventory", "string", "Only this inventory, by id (e.g. Backpack, Recipes, Wardrobe)."),
            new Prop("empty", "boolean", "Also list empty inventories."),
            new Prop("full", "boolean", "List the items of Recipes and Wardrobe too."),
            new Prop("ids", "boolean", "Give each entry's item IDs (ItemManager IDs, lowest first), e.g. to check which game made an item (Multiplayer G-09)."));

        // ---- world ----
        Add("world_find", "Find active scene objects whose name contains some text, nearest to the player first (for finding places to walk to).",
            args => Get("/world/find", Pick(args, "name", "limit", "interactable")),
            new Prop("name", "string", "Text in the object's name.", true),
            new Prop("limit", "integer", "Max results (default 20)."),
            new Prop("interactable", "boolean", "Only objects the player can interact with (for player_interact_with)."));
        Add("world_sample_navmesh", "Nearest walkable (NavMesh) point to a position.",
            args => Get("/world/sample", Pick(args, "x", "y", "z", "maxDistance")),
            new Prop("x", "number", "World x.", true),
            new Prop("y", "number", "World y.", true),
            new Prop("z", "number", "World z.", true),
            new Prop("maxDistance", "number", "Search radius (default 10)."));

        // ---- other mods' tools (ModTools): listed as their own tools while the game runs; these two always work ----
        // multiplayer_status is now the Multiplayer mod's own tool (game_status still has a summary; game_api GET /multiplayer for old builds)
        Add("mod_list", "Tools that other mods (BepInEx plugins, e.g. the Multiplayer mod) add through TOTS_Control, with their input schemas and each mod's " +
                        "registration problems. They are also listed as tools of their own (e.g. multiplayer_status) while the game runs; " +
                        "use mod_call if your client has not picked them up.",
            ModList);
        Add("mod_call", "Call a tool another mod registered (see mod_list) by its name, e.g. multiplayer_status, with its arguments; on the selected instance or the one given.",
            ModCall,
            new Prop("tool", "string", "The tool's name from mod_list, e.g. multiplayer_host.", true),
            new Prop("args", "object", "Its arguments, as its input schema in mod_list describes."),
            instanceProp);

        // ---- streamed world and areas (Multiplayer H-03) ----
        Add("world_streaming", "The streamed world of one instance (GET /world/streaming): every streaming scene (World_x_y tiles, interiors, overlays) with " +
                               "its loader state, loaded or not and whether Unity lists it (as game_status `scenes`), the streaming zones' LoadCount, the " +
                               "grid tile, the live item counts while loaded, and its buffer (the state written at its last unload or save: bytes, items, " +
                               "item ID slots, optional hash). Totals, and the scenes the streaming manager and Unity disagree on.",
            args => GetOn(Target(args), "/world/streaming", Pick(args, "name", "loaded", "world", "hash", "limit")),
            new Prop("name", "string", "Only scenes whose name or path contains this (e.g. World_0_)."),
            new Prop("loaded", "boolean", "true: only loaded scenes; false: only the others."),
            new Prop("world", "boolean", "Only scenes the streaming zones load (with a LoadCount)."),
            new Prop("hash", "boolean", "Add a hash of each buffer (equal on two games = the same written state)."),
            new Prop("limit", "integer", "At most this many scenes (default 500)."),
            instanceProp);

        Add("areas_compare", "Multiplayer: read the area table (multiplayer_status `areas`, G-11) and the streamed world (GET /world/streaming) of every " +
                             "running copy in one call, and say whether the tables agree: each client's copy equals the host's (version, areas, who " +
                             "decides each, owner, holders with their roles and claim numbers). Also checks the table against what each client has " +
                             "loaded (every area a client holds is listed with it as a holder, and no other), and lists per copy the world scenes " +
                             "loaded and those loaded there but not on the host. Reads again for up to `settle` seconds while they disagree (a table " +
                             "or claim in flight).", AreasCompare,
            new Prop("instances", "array", "The copies to read, e.g. [1, 2] (default: every running copy whose control server answers).", ItemType: "integer"),
            new Prop("settle", "number", "Seconds to keep reading while they disagree (default 3; 0 reads once)."),
            new Prop("full", "boolean", "Also return each copy's whole areas section (with the decision log) and its world-scene list."));

        // ---- capture / escape hatch ----
        Add("screenshot", "Capture the game's rendered frame and return it as an image. Also saved to a file whose path is returned.", Screenshot,
            new Prop("maxWidth", "integer", "Downscale to this width (default 1280)."),
            new Prop("format", "string", "jpg (default) or png.", false, ["jpg", "png"]),
            new Prop("quality", "integer", "JPEG quality 1-100 (default 75)."));

        Add("game_api", "Call any TOTS_Control route directly (GET / lists them), on the selected instance or the one given. For things the other tools do not " +
                        "cover, e.g. POST /mods/multiplayer/status on instance 2 without switching.", Raw,
            new Prop("method", "string", "HTTP method.", true, ["GET", "POST"]),
            new Prop("path", "string", "Route path, e.g. /state.", true),
            new Prop("body", "object", "JSON body (POST), or query values (GET)."),
            instanceProp,
            new Prop("port", "integer", "Or the control server's port (8765 = instance 1, 8766 = instance 2)."));

        // The tools every game's harness has (UNITY_BUILD_MCP main: Core/Bridge/CoreTools.cs)
        AddCoreTools();
    }

    /// <summary>The tools mods register with TOTS_Control. Program polls it and tells the client when the set changes.</summary>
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
            return Error($"unknown tool '{name}'" + (Mods.Current.Count == 0 ? ". Mods' tools (such as multiplayer_status) exist only while the game runs with those mods." : ""));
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
            Console.Error.WriteLine($"[tots-mcp] {name} failed: {e}");
            return Error($"{e.GetType().Name}: {e.Message}");
        }
    }

    // ---- tool implementations ----

    private async Task<JsonObject> QuickStart(JsonObject args)
    {
        string save = Str(args, "save") ?? "continue";
        bool join = Bool(args, "join_multiplayer", false);
        bool hostMultiplayer = !join && save.Equals("continue", StringComparison.OrdinalIgnoreCase) && Bool(args, "host_multiplayer", true);
        DateTime deadline = DateTime.UtcNow.AddSeconds(Num(args, "timeout", 300));
        List<string> steps = new();
        int instance = Target(args);
        m_Game.Selected = instance;
        if (instance != 1)
        {
            steps.Add($"instance {instance} (port {m_Game.PortOf(instance)})");
        }

        if (!m_Game.IsInstanceRunning(instance))
        {
            steps.AddRange(StartInstance(instance, null, null));
        }

        if (!await WaitFor(() => m_Game.IsServerUp(instance), deadline))
        {
            return Error(Steps(steps, $"the control server at {m_Game.UrlOf(instance)} never answered; check read_log for TOTS_Control"));
        }

        steps.Add("control server is up");

        bool menuActionDone = false;
        DateTime? inWorldSince = null;
        JsonNode? state = null;
        string lastNote = "";

        while (DateTime.UtcNow < deadline)
        {
            state = await m_Game.Json(instance, "GET", "/state");
            string system = state?["systemState"]?.GetValue<string>() ?? "";

            if (system == "InWorld" && state?["player"] is JsonObject player)
            {
                inWorldSince ??= DateTime.UtcNow;
                bool canMove = player["movementAllowed"]?.GetValue<bool>() == true;
                if (canMove || DateTime.UtcNow - inWorldSince > TimeSpan.FromSeconds(20))
                {
                    steps.Add(canMove ? "in the world; the player can move" : "in the world, but the player still cannot move after 20 s (a popup, dialogue or cutscene?); take a screenshot");
                    if (hostMultiplayer && state?["multiplayer"] is JsonObject multiplayer && multiplayer["installed"]?.GetValue<bool>() == true
                        && multiplayer["active"]?.GetValue<bool>() == true && multiplayer["inRoom"]?.GetValue<bool>() != true)
                    {
                        // Since the Multiplayer mod's Host Game (1.12) Continue loads offline: host from inside the world
                        Game.Reply hosted = await m_Game.Call(instance, "POST", "/mods/multiplayer/host", new JsonObject());
                        steps.Add(hosted.Ok ? "hosted the Multiplayer mod's room (multiplayer_host)" : $"multiplayer_host failed: {hosted.Status} {Game.ErrorText(hosted)}");
                    }

                    return Json(new JsonObject { ["steps"] = new JsonArray(steps.Select(s => (JsonNode)s!).ToArray()), ["player"] = player.DeepClone() });
                }
            }
            else if (system == "FrontEnd" && state?["frontEnd"] is JsonObject frontEnd)
            {
                if (frontEnd["pressAnyKeyReady"]?.GetValue<bool>() == true)
                {
                    await m_Game.Call(instance, "POST", "/menu/proceed");
                    steps.Add("dismissed 'press any key'");
                    await Task.Delay(1000);
                    continue;
                }

                if (!menuActionDone && frontEnd["mainMenu"]?.GetValue<bool>() == true)
                {
                    Game.Reply reply = join
                        ? await m_Game.Call(instance, "POST", "/ui/click", new JsonObject { ["text"] = "Multiplayer" })
                        : save.Equals("continue", StringComparison.OrdinalIgnoreCase)
                            ? await m_Game.Call(instance, "POST", "/menu/continue")
                            : await m_Game.Call(instance, "POST", "/menu/load", new JsonObject { ["name"] = save });

                    if (reply.Ok)
                    {
                        menuActionDone = true;
                        steps.Add(join ? "pressed Multiplayer" : save.Equals("continue", StringComparison.OrdinalIgnoreCase) ? "pressed Continue" : $"loading save '{save}'");
                        if (join)
                        {
                            // Since the Multiplayer mod's 5.9 the button opens its menu (name, room name, Join): press its Join,
                            // which joins the room named in the config. An older mod joins at once and has no Join button.
                            Game.Reply joinReply = await m_Game.Call(instance, "POST", "/ui/click", new JsonObject { ["text"] = "Join", ["timeout"] = 5 });
                            steps.Add(joinReply.Ok ? "pressed the multiplayer menu's Join" : "no multiplayer menu (an older mod joins at once)");
                        }
                    }
                    else if (reply.Status == 409)
                    {
                        lastNote = Game.ErrorText(reply); // usually the menu still animating in: retry
                    }
                    else
                    {
                        return Error(Steps(steps, $"menu action failed: {reply.Status} {Game.ErrorText(reply)}"));
                    }
                }
            }

            await Task.Delay(500);
        }

        return Error(Steps(steps, $"timed out. Last note: {lastNote}. Last state: {state?.ToJsonString()}"));
    }

    private async Task<JsonObject> Launch(JsonObject args)
    {
        int instance = Target(args);
        m_Game.Selected = instance;
        string name = InstanceName(instance);
        bool alreadyRunning = m_Game.IsInstanceRunning(instance);
        List<string> steps = alreadyRunning
            ? [$"{name} was already running (pid {Pids(instance)})"]
            : StartInstance(instance, Str(args, "arguments"), Str(args, "player_name"));

        if (!Bool(args, "wait", true))
        {
            return Text(string.Join("\n", steps) + $"\nSelected {name} (port {m_Game.PortOf(instance)}).");
        }

        DateTime deadline = DateTime.UtcNow.AddSeconds(Num(args, "timeout", 180));
        bool up = await WaitFor(() => m_Game.IsServerUp(instance), deadline);
        string pids = Pids(instance);
        steps.Add(up
            ? $"its control server answers at {m_Game.UrlOf(instance)}; process {(pids.Length > 0 ? pids : "not found")}; selected"
            : $"but the control server did not answer at {m_Game.UrlOf(instance)} in time (process {(pids.Length > 0 ? pids : "not running")}). Check read_log {{instance: {instance}}} for TOTS_Control.");
        return up ? Text(string.Join("\n", steps)) : Error(string.Join("\n", steps));
    }

    /// <summary>Starts an instance (refreshing BepInEx_Pn first for n &gt;= 2) and says what it did.</summary>
    private List<string> StartInstance(int instance, string? arguments, string? playerName)
    {
        List<string> steps = new();
        if (!File.Exists(m_Game.ExePath))
        {
            throw new ToolException($"{m_Game.ExePath} not found. Set TOTS_PATH to the game folder.");
        }

        if (instance >= 2)
        {
            steps.AddRange(m_Game.PrepareInstance(instance, playerName).Select(s => $"BepInEx_P{instance}: {s}"));
        }

        System.Diagnostics.Process? started = m_Game.Launch(instance, arguments);
        steps.Add(started != null
            ? $"launched {InstanceName(instance)} with Steam's launch environment (pid {started.Id})"
            : $"launched {InstanceName(instance)} (through Steam)");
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

    private Task<JsonObject> TransportSwitch(JsonObject args)
    {
        string file = Path.Combine(m_Game.ConfigFolder(1), "TOTS.Multiplayer.cfg");
        List<string> lines = new();
        if (Bool(args, "restore", false))
        {
            if (args["transport"] != null || args["bot"] != null)
            {
                throw new ToolException("give restore on its own");
            }

            List<string> restored = m_ConfigChanges.Restore(m_Game.ConfigFolder(1));
            lines.Add(restored.Count > 0 ? "Restored " + string.Join("; ", restored) + "." : "Nothing to restore: no change is remembered for instance 1's config.");
        }
        else
        {
            if (Str(args, "transport") is { } transport)
            {
                string value = transport.Equals("steam", StringComparison.OrdinalIgnoreCase) ? "Steam"
                    : transport.Equals("photon", StringComparison.OrdinalIgnoreCase) ? "Photon"
                    : throw new ToolException("transport: Photon or Steam");
                (string? old, string? original) = m_ConfigChanges.Set(file, "Multiplayer", "Transport", value);
                lines.Add($"Transport = {value} (was {old ?? "unset"}; restore puts back {original ?? "nothing (it was unset)"}).");
            }

            if (args["bot"] != null)
            {
                string value = Bool(args, "bot", false) ? "true" : "false";
                (string? old, string? original) = m_ConfigChanges.Set(file, "Debug", "Spawn Test Bot", value);
                lines.Add($"Spawn Test Bot = {value} (was {old ?? "unset"}; restore puts back {original ?? "nothing (it was unset)"}).");
            }
        }

        if (lines.Count > 0 && m_Game.IsInstanceRunning(1))
        {
            lines.Add("Instance 1 is running: the change applies at its next start, and if the running game saves its config it writes its own values back.");
        }

        JsonObject result = new()
        {
            ["file"] = file,
            ["transport"] = BepInExConfig.Get(file, "Multiplayer", "Transport"),
            ["spawnTestBot"] = BepInExConfig.Get(file, "Debug", "Spawn Test Bot"),
            ["roomName"] = BepInExConfig.Get(file, "Photon", "Room Name"),
            ["remembered"] = m_ConfigChanges.Remembered().DeepClone(),
        };
        if (lines.Count > 0)
        {
            result["done"] = string.Join(" ", lines);
        }

        return Task.FromResult(Json(result));
    }

    private async Task<JsonObject> Wait(JsonObject args)
    {
        string until = Str(args, "until") ?? throw new ToolException("give 'until'");
        string? wanted = Str(args, "state");
        if (until is "game_state" or "game_state_gone" && string.IsNullOrWhiteSpace(wanted))
        {
            throw new ToolException("give 'state' (a game state name, e.g. DaySummary or Cooking)");
        }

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
            string system = last?["systemState"]?.GetValue<string>() ?? "";
            JsonNode? player = last?["player"];
            return until switch
            {
                "front_end" => system == "FrontEnd",
                "main_menu" => system == "FrontEnd" && last?["frontEnd"]?["mainMenu"]?.GetValue<bool>() == true && last?["frontEnd"]?["pressAnyKeyReady"]?.GetValue<bool>() != true,
                "loading" => system == "Loading",
                "in_world" => system == "InWorld" && player != null,
                "player_can_move" => system == "InWorld" && player?["movementAllowed"]?.GetValue<bool>() == true,
                "walk_done" => last?["autopilot"]?["status"]?.GetValue<string>() != "Walking",
                "game_state" => HasState(last, wanted),
                "game_state_gone" => !HasState(last, wanted),
                "day_transition" => last?["time"]?["dayTransition"] is JsonObject,
                "day_transition_done" => system == "InWorld" && last?["time"] is JsonObject && last?["time"]?["dayTransition"] is null,
                "cutscene" => last?["cutscene"] is JsonObject,
                // The cutscene state can outlive the cutscene by a frame
                "cutscene_done" => system == "InWorld" && last?["cutscene"] is null && !HasState(last, "Cutscene") && !HasState(last, "CutScene") && !HasState(last, "Credits"),
                _ => throw new ToolException($"unknown condition '{until}'"),
            };
        }

        bool ok = await WaitFor(Check, deadline);
        JsonObject result = new() { ["reached"] = ok, ["until"] = until, ["state"] = last?.DeepClone() };
        return ok ? Json(result) : Error("Timed out waiting for " + until + ". " + result.ToJsonString());
    }

    /// <summary>Whether /state shows the game state: the active one, any awake one in the chain, or the day transition's sub-state.</summary>
    private static bool HasState(JsonNode? state, string? wanted)
    {
        if (state == null || wanted == null)
        {
            return false;
        }

        bool Is(JsonNode? node) => node is JsonValue && string.Equals(node.GetValue<string>(), wanted, StringComparison.OrdinalIgnoreCase);
        return Is(state["gameState"])
               || (state["states"] is JsonArray chain && chain.Any(Is))
               || Is(state["time"]?["dayTransition"]?["subState"]);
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

    private async Task<JsonObject> Warp(JsonObject args)
    {
        JsonObject body = Pick(args, "x", "y", "z", "rotationY", "place");
        JsonNode? started = await m_Game.Json("POST", "/player/warp", body);

        double x = Num(args, "x", 0), z = Num(args, "z", 0);
        if (args["place"] != null)
        {
            x = started?["to"]?["x"]?.GetValue<double>() ?? 0;
            z = started?["to"]?["z"]?.GetValue<double>() ?? 0;
        }
        JsonNode? player = null;
        bool arrived = await WaitFor(async () =>
        {
            player = await m_Game.Json("GET", "/player");
            double px = player?["position"]?["x"]?.GetValue<double>() ?? double.NaN;
            double pz = player?["position"]?["z"]?.GetValue<double>() ?? double.NaN;
            return Math.Sqrt((px - x) * (px - x) + (pz - z) * (pz - z)) < 2.0;
        }, DateTime.UtcNow.AddSeconds(20));

        JsonObject result = new() { ["warped"] = arrived, ["place"] = started?["place"]?.DeepClone(), ["player"] = player?.DeepClone() };
        return arrived ? Json(result) : Error("The warp did not land within 2 m of the target in 20 s. " + result.ToJsonString());
    }

    private async Task<JsonObject> WalkTo(JsonObject args)
    {
        JsonObject body = Pick(args, "x", "y", "z", "run", "tolerance", "timeout", "far");
        JsonNode? started = await m_Game.Json("POST", "/player/walk", body);
        if (!Bool(args, "wait", true))
        {
            return Json(started);
        }

        return await WaitForAutopilot(Num(args, "timeout", 60) + 10);
    }

    private static JsonObject Objective(JsonObject args)
    {
        JsonObject body = Pick(args, "index", "interact", "run", "tolerance", "timeout");
        body["objective"] = true;
        return body;
    }

    private static JsonObject Target(JsonObject args, bool interactDefault)
    {
        JsonObject body = Pick(args, "name", "npc", "object", "place", "run", "tolerance", "timeout");
        if (body.Count == 0 || !(body.ContainsKey("name") || body.ContainsKey("npc") || body.ContainsKey("object") || body.ContainsKey("place")))
        {
            throw new ToolException("give name, npc, object or place");
        }

        body["interact"] = Bool(args, "interact", interactDefault);
        return body;
    }

    private Task<JsonObject> Sleep(JsonObject args) =>
        SleepJob("/sleep", Pick(args, "bed", "confirm", "force", "run", "timeout"), Num(args, "timeout", 240));

    private Task<JsonObject> NextDay(JsonObject args) =>
        SleepJob("/time/next-day", Pick(args, "days", "season", "day", "hour", "minute", "teleport", "timeout"), Num(args, "timeout", 240));

    /// <summary>debug_time: the clock aids in one call, in order (time of day, season, weather, speed), then the clock.</summary>
    private async Task<JsonObject> DebugTime(JsonObject args)
    {
        JsonObject changes = new();
        JsonObject time = Pick(args, "hour", "minute", "addMinutes", "addHours");
        if (time.Count > 0)
        {
            changes["timeOfDay"] = await m_Game.Json("POST", "/time/set", time);
        }

        foreach (string key in new[] { "season", "weather" })
        {
            string? value = Str(args, key);
            if (value != null)
            {
                JsonObject body = string.Equals(value, "off", StringComparison.OrdinalIgnoreCase) ? new JsonObject { ["off"] = true } : new JsonObject { [key] = value };
                changes[key] = await m_Game.Json("POST", "/debug/" + key, body);
            }
        }

        JsonObject speed = Pick(args, "realSecondsPerGameHour", "pause");
        if (speed.Count > 0)
        {
            changes["speed"] = await m_Game.Json("POST", "/time/speed", speed);
        }

        JsonNode? clock = await m_Game.Json("GET", "/time?limit=0");
        return Json(new JsonObject
        {
            ["changed"] = changes.Count > 0 ? changes : "nothing: give hour/minute, addMinutes/addHours, season, weather, realSecondsPerGameHour or pause",
            ["now"] = clock?["now"]?.DeepClone(),
            ["dayPeriod"] = clock?["dayPeriod"]?.DeepClone(),
            ["season"] = clock?["season"]?.DeepClone(),
            ["weather"] = clock?["weather"]?.DeepClone(),
            ["timeIsRunning"] = clock?["timeIsRunning"]?.DeepClone(),
            ["realSecondsPerGameHour"] = clock?["realSecondsPerGameHour"]?.DeepClone(),
        });
    }

    /// <summary>debug_story_skip_to: start the plugin's skip-to job and wait for it to end.</summary>
    private async Task<JsonObject> StorySkipTo(JsonObject args)
    {
        double timeout = Num(args, "timeout", 600);
        await m_Game.Json("POST", "/debug/story/skip-to", Pick(args, "quest", "maxSkips", "stepTimeout", "timeout", "dialogue", "backpackFull"));
        JsonNode? job = null;
        await WaitFor(async () =>
        {
            job = await m_Game.Json("GET", "/debug/story/skip-to");
            return job?["running"]?.GetValue<bool>() == false;
        }, DateTime.UtcNow.AddSeconds(timeout + 15), pollMilliseconds: 1000);

        string phase = job?["phase"]?.GetValue<string>() ?? "?";
        if (phase == "done")
        {
            return Json(job);
        }

        if (job?["running"]?.GetValue<bool>() == true)
        {
            await m_Game.Json("POST", "/debug/story/skip-to/stop", new JsonObject());
            return Error("Timed out; the skip-to job was stopped. " + job?.ToJsonString());
        }

        return Error($"Skip-to {phase}: {job?["error"]}. " + job?.ToJsonString());
    }

    /// <summary>Start the plugin's sleep job (or a debug night it follows) and wait for it to end.</summary>
    private async Task<JsonObject> SleepJob(string path, JsonObject body, double timeout)
    {
        await m_Game.Json("POST", path, body);
        JsonNode? job = null;
        await WaitFor(async () =>
        {
            job = await m_Game.Json("GET", "/sleep");
            // In a multiplayer room a confirmed bed waits for the other players (the Multiplayer mod's shared night):
            // return then; the job goes on with the night when it starts (GET /sleep)
            return job?["running"]?.GetValue<bool>() == false || job?["phase"]?.GetValue<string>() == "waiting for the others";
        }, DateTime.UtcNow.AddSeconds(timeout + 15), pollMilliseconds: 1000);

        string phase = job?["phase"]?.GetValue<string>() ?? "?";
        if (phase is "done" or "waiting at the confirmation" or "waiting for the others" or "refused")
        {
            return Json(job);
        }

        if (job?["running"]?.GetValue<bool>() == true)
        {
            await m_Game.Json("POST", "/sleep/stop", new JsonObject());
            return Error("Timed out; the sleep job was stopped (the game's night carries on). " + job?.ToJsonString());
        }

        return Error($"Sleep {phase}: {job?["error"]}. " + job?.ToJsonString());
    }

    private Task<JsonObject> FishCatch(JsonObject args)
    {
        double count = Num(args, "count", 1);
        return FishJob("/fishing/catch", Pick(args, "count", "keep", "casts", "biteTimeout", "tensionHigh", "tensionLow", "modals", "maxWalk", "run", "timeout"),
            Num(args, "timeout", 120 + 60 * count));
    }

    private Task<JsonObject> FishReel(JsonObject args) =>
        FishJob("/fishing/reel", Pick(args, "keep", "tensionHigh", "tensionLow", "modals", "timeout"), Num(args, "timeout", 60));

    /// <summary>Start the plugin's gather job and wait for it to end.</summary>
    private async Task<JsonObject> Gather(JsonObject args)
    {
        double count = Num(args, "count", 1);
        double timeout = Num(args, "timeout", 60 + 45 * count);
        await m_Game.Json("POST", "/gather", Pick(args, "item", "count", "radius", "run", "maxFailures", "stashTool", "timeout"));
        JsonNode? job = null;
        await WaitFor(async () =>
        {
            job = await m_Game.Json("GET", "/gather");
            return job?["running"]?.GetValue<bool>() == false;
        }, DateTime.UtcNow.AddSeconds(timeout + 15), pollMilliseconds: 1000);

        string phase = job?["phase"]?.GetValue<string>() ?? "?";
        if (phase == "done")
        {
            return Json(job);
        }

        if (job?["running"]?.GetValue<bool>() == true)
        {
            await m_Game.Json("POST", "/gather/stop", new JsonObject());
            return Error("Timed out; the gather job was stopped. " + job?.ToJsonString());
        }

        return Error($"Gather {phase}: {job?["error"]}. " + job?.ToJsonString());
    }

    /// <summary>Start a garden job and wait for it to end.</summary>
    private async Task<JsonObject> GardenJob(string route, JsonObject args, params string[] keys)
    {
        double timeout = Num(args, "timeout", 300);
        await m_Game.Json("POST", route, Pick(args, keys));
        JsonNode? job = null;
        await WaitFor(async () =>
        {
            job = await m_Game.Json("GET", "/garden/job");
            return job?["running"]?.GetValue<bool>() == false;
        }, DateTime.UtcNow.AddSeconds(timeout + 15), pollMilliseconds: 1000);

        if (job?["running"]?.GetValue<bool>() == true)
        {
            await m_Game.Json("POST", "/garden/stop", new JsonObject());
            return Error("Timed out; the garden job was stopped. " + job?.ToJsonString());
        }

        JsonNode? garden = await m_Game.Json("GET", "/garden");
        JsonObject result = new()
        {
            ["outcome"] = job?["outcome"]?.DeepClone(),
            ["error"] = job?["error"]?.DeepClone(),
            ["results"] = job?["results"]?.DeepClone(),
            ["spoutReach"] = job?["spoutReach"]?.DeepClone(),
            ["steps"] = job?["steps"]?.DeepClone(),
            ["garden"] = garden?["summary"]?.DeepClone(),
            ["wateringCan"] = garden?["wateringCan"]?.DeepClone(),
        };
        return job?["phase"]?.GetValue<string>() == "done" ? Json(result) : Error("Garden job failed: " + job?["error"] + ". " + result.ToJsonString());
    }

    /// <summary>Start a job route, poll its job until it ends, and return its outcome, results and steps (the decorate and shared-meal jobs).</summary>
    private async Task<JsonObject> JobTool(string route, string jobPath, string stopPath, JsonObject args, double defaultTimeout, params string[] keys)
    {
        double timeout = Num(args, "timeout", defaultTimeout);
        await m_Game.Json("POST", route, Pick(args, keys));
        JsonNode? job = null;
        await WaitFor(async () =>
        {
            job = await m_Game.Json("GET", jobPath);
            return job?["running"]?.GetValue<bool>() == false;
        }, DateTime.UtcNow.AddSeconds(timeout + 15), pollMilliseconds: 700);

        if (job?["running"]?.GetValue<bool>() == true)
        {
            await m_Game.Json("POST", stopPath, new JsonObject());
            return Error("Timed out; the job was stopped. " + job?.ToJsonString());
        }

        JsonObject result = new()
        {
            ["outcome"] = job?["outcome"]?.DeepClone(),
            ["error"] = job?["error"]?.DeepClone(),
            ["results"] = job?["results"]?.DeepClone(),
            ["extra"] = job?["extra"]?.DeepClone(),
            ["steps"] = job?["steps"]?.DeepClone(),
        };
        return job?["phase"]?.GetValue<string>() == "done" ? Json(result) : Error("Failed: " + job?["error"] + ". " + result.ToJsonString());
    }

    private async Task<(JsonNode? job, string? error)> OpenShop(JsonObject args)
    {
        JsonNode? started = await m_Game.Json("POST", "/shop/open", Pick(args, "npc", "page", "menus", "run", "timeout"));
        if (started?["alreadyOpen"]?.GetValue<bool>() == true)
        {
            return (started, null);
        }

        JsonNode? job = null;
        await WaitFor(async () =>
        {
            job = await m_Game.Json("GET", "/shop/job");
            return job?["running"]?.GetValue<bool>() == false;
        }, DateTime.UtcNow.AddSeconds(Num(args, "timeout", 150) + 15), pollMilliseconds: 1000);
        if (job?["running"]?.GetValue<bool>() == true)
        {
            await m_Game.Json("POST", "/shop/stop", new JsonObject());
            return (job, "Timed out opening the shop. " + job?.ToJsonString());
        }

        return job?["phase"]?.GetValue<string>() == "done" ? (job, null) : (job, $"The shop did not open: {job?["error"]}. " + job?.ToJsonString());
    }

    /// <summary>Walk to a shopkeeper, open the shop and wait for its screen.</summary>
    private async Task<JsonObject> ShopOpen(JsonObject args)
    {
        (JsonNode? job, string? error) = await OpenShop(args);
        if (error != null)
        {
            return Error(error);
        }

        JsonNode? shop = await m_Game.Json("GET", "/shop");
        return Json(new JsonObject { ["open"] = shop?["open"]?.DeepClone(), ["job"] = job?.DeepClone() });
    }

    /// <summary>shop_buy / shop_sell: open (walk, talk, shop choice), trade, close.</summary>
    private async Task<JsonObject> ShopBuySell(JsonObject args, string mode)
    {
        (JsonNode? job, string? error) = await OpenShop(args);
        if (error != null)
        {
            return Error(error);
        }

        JsonObject body = Pick(args, "item", "count", "quality", "wait");
        body["mode"] = mode;
        JsonNode? trade = null;
        string? tradeError = null;
        try
        {
            trade = await m_Game.Json("POST", "/shop/trade", body);
        }
        catch (ToolException e)
        {
            tradeError = e.Message;
        }

        JsonNode? closed = null;
        if (Bool(args, "close", true))
        {
            closed = await m_Game.Json("POST", "/shop/close", new JsonObject());
        }

        JsonObject result = new()
        {
            ["traded"] = trade?["traded"]?.DeepClone(),
            ["item"] = trade?["item"]?.DeepClone(),
            ["quantity"] = trade?["quantity"]?.DeepClone(),
            ["each"] = trade?["each"]?.DeepClone(),
            ["total"] = trade?["total"]?.DeepClone(),
            ["moneyBefore"] = trade?["moneyBefore"]?.DeepClone(),
            ["money"] = closed?["money"]?.DeepClone() ?? trade?["money"]?.DeepClone(),
            ["inventoryChanges"] = trade?["inventoryChanges"]?.DeepClone(),
            ["tradeSteps"] = trade?["steps"]?.DeepClone(),
            ["reason"] = trade?["reason"]?.DeepClone(),
            ["pending"] = trade?["pending"]?.DeepClone(),
            ["opened"] = job?["outcome"]?.DeepClone() ?? job?["shop"]?.DeepClone(),
            ["openSteps"] = job?["steps"]?.DeepClone(),
            ["closed"] = closed?["closed"]?.DeepClone(),
        };
        if (tradeError != null)
        {
            return Error($"The trade failed: {tradeError}. " + result.ToJsonString());
        }

        return trade?["traded"]?.GetValue<bool>() == true ? Json(result) : Error("Nothing was traded. " + result.ToJsonString());
    }

    /// <summary>Walk up to a storage, press Use, and wait for its screen.</summary>
    private async Task<JsonObject> StorageOpen(JsonObject args)
    {
        JsonNode? started = await m_Game.Json("POST", "/storage/open", Pick(args, "name", "run", "timeout"));
        if (started?["alreadyOpen"]?.GetValue<bool>() == true)
        {
            return Json(started["storage"]);
        }

        JsonNode? approach = null;
        await WaitFor(async () =>
        {
            approach = await m_Game.Json("GET", "/player/approach");
            string s = approach?["status"]?.GetValue<string>() ?? "";
            return s is "Done" or "Failed";
        }, DateTime.UtcNow.AddSeconds(Num(args, "timeout", 120) + 15), pollMilliseconds: 500);

        JsonNode? storage = null;
        bool open = await WaitFor(async () =>
        {
            storage = await m_Game.Json("GET", "/storage");
            return storage?["open"] != null;
        }, DateTime.UtcNow.AddSeconds(5), pollMilliseconds: 300);

        JsonObject result = new()
        {
            ["approach"] = new JsonObject
            {
                ["status"] = approach?["status"]?.DeepClone(),
                ["message"] = approach?["message"]?.DeepClone(),
                ["steps"] = approach?["steps"]?.DeepClone(),
                ["elapsed"] = approach?["elapsed"]?.DeepClone(),
            },
            ["storage"] = storage?.DeepClone(),
        };
        return open ? Json(result) : Error("The storage screen did not open. " + result.ToJsonString());
    }

    /// <summary>Walk up to the mailbox, press Use, and wait for its screen. Null error on success.</summary>
    private async Task<(JsonObject result, string? error)> OpenMailbox(JsonObject args)
    {
        JsonNode? started = await m_Game.Json("POST", "/mail/open", Pick(args, "name", "run", "timeout"));
        if (started?["alreadyOpen"]?.GetValue<bool>() == true)
        {
            return (new JsonObject { ["alreadyOpen"] = true, ["mail"] = started["mail"]?.DeepClone() }, null);
        }

        JsonNode? approach = null;
        await WaitFor(async () =>
        {
            approach = await m_Game.Json("GET", "/player/approach");
            string s = approach?["status"]?.GetValue<string>() ?? "";
            return s is "Done" or "Failed";
        }, DateTime.UtcNow.AddSeconds(Num(args, "timeout", 150) + 15), pollMilliseconds: 500);

        JsonNode? mail = null;
        bool open = await WaitFor(async () =>
        {
            mail = await m_Game.Json("GET", "/mail?text=false");
            return mail?["screen"] is JsonObject;
        }, DateTime.UtcNow.AddSeconds(6), pollMilliseconds: 300);

        JsonObject result = new()
        {
            ["approach"] = new JsonObject
            {
                ["status"] = approach?["status"]?.DeepClone(),
                ["message"] = approach?["message"]?.DeepClone(),
                ["steps"] = approach?["steps"]?.DeepClone(),
                ["elapsed"] = approach?["elapsed"]?.DeepClone(),
                ["cutsceneWaited"] = approach?["cutsceneWaited"]?.DeepClone(),
            },
            ["screen"] = mail?["screen"]?.DeepClone(),
            ["gameState"] = mail?["gameState"]?.DeepClone(),
        };
        return (result, open ? null : "The mailbox screen did not open. " + result.ToJsonString());
    }

    private async Task<JsonObject> MailOpen(JsonObject args)
    {
        (JsonObject result, string? error) = await OpenMailbox(args);
        return error == null ? Json(result) : Error(error);
    }

    /// <summary>Walk to the mailbox, open it, read and claim everything, close it, and report what arrived.</summary>
    private async Task<JsonObject> MailCheck(JsonObject args)
    {
        JsonNode? before = await m_Game.Json("GET", "/mail?text=false");
        (JsonObject opened, string? error) = await OpenMailbox(args);
        if (error != null)
        {
            return Error(error);
        }

        JsonNode? read = await m_Game.Json("POST", "/mail/read", Pick(args, "mail", "claim"));
        JsonNode? closed = null;
        if (args["close"]?.GetValue<bool>() != false)
        {
            closed = await m_Game.Json("POST", "/mail/close", new JsonObject());
        }

        JsonNode? after = await m_Game.Json("GET", "/mail?text=false");
        return Json(new JsonObject
        {
            ["letters"] = read?["read"]?.DeepClone(),
            ["claimed"] = read?["claimed"]?.DeepClone(),
            ["notClaimed"] = read?["notClaimed"]?.DeepClone(),
            ["inventoryChanges"] = read?["inventoryChanges"]?.DeepClone(),
            ["questsChanged"] = read?["questsChanged"]?.DeepClone(),
            ["note"] = read?["note"]?.DeepClone(),
            ["unreadBefore"] = before?["unread"]?.DeepClone(),
            ["unreadAfter"] = after?["unread"]?.DeepClone(),
            ["awaitingClaimAfter"] = after?["awaitingClaim"]?.DeepClone(),
            ["queuedForTomorrow"] = (after?["queued"] as JsonArray)?.Count,
            ["walk"] = opened["approach"]?.DeepClone(),
            ["readSteps"] = read?["steps"]?.DeepClone(),
            ["closed"] = closed?.DeepClone(),
            ["gameState"] = after?["gameState"]?.DeepClone(),
        });
    }

    /// <summary>Loop /cutscene/wait (25 s per call) until no cutscene plays; with skip, skip skippable ones the player's way.</summary>
    private async Task<JsonObject> CutsceneWait(JsonObject args)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(Num(args, "timeout", 180));
        bool skip = args["skip"]?.GetValue<bool>() == true;
        JsonArray skips = new();
        JsonArray ended = new();
        HashSet<string> tried = new();
        JsonNode? reply = null;
        while (true)
        {
            if (skip)
            {
                JsonNode? status = await m_Game.Json("GET", "/cutscene");
                JsonNode? playing = (status?["now"] as JsonArray)?.FirstOrDefault(p => p?["skippable"]?.GetValue<bool>() == true && p?["kind"]?.GetValue<string>() != "questTimeline");
                string key = playing == null ? "" : playing["kind"] + ":" + playing["name"];
                if (playing != null && tried.Add(key))
                {
                    try
                    {
                        skips.Add(await m_Game.Json("POST", "/cutscene/skip", new JsonObject { ["method"] = "hold" }));
                    }
                    catch (ToolException e)
                    {
                        skips.Add(new JsonObject { ["error"] = e.Message });
                    }
                }
            }

            double left = Math.Clamp((deadline - DateTime.UtcNow).TotalSeconds, 0, skip ? 5 : 25);
            JsonObject body = new() { ["timeout"] = left };
            if (args["timelines"] != null)
            {
                body["timelines"] = args["timelines"]!.DeepClone();
            }

            reply = await m_Game.Json("POST", "/cutscene/wait", body);
            // Each call lists what played during it; a cutscene spanning two calls is kept once, with its latest record
            foreach (JsonNode? e in reply?["cutscenes"] as JsonArray ?? new JsonArray())
            {
                string id = e?["name"] + "@" + e?["started"];
                JsonNode? old = ended.FirstOrDefault(x => x?["name"] + "@" + x?["started"] == id);
                if (old != null)
                {
                    ended.Remove(old);
                }

                ended.Add(e?.DeepClone());
            }

            if (Flag(reply, "done") || DateTime.UtcNow >= deadline)
            {
                break;
            }
        }

        JsonObject result = new()
        {
            ["done"] = Flag(reply, "done"),
            ["cutscenes"] = ended,
            ["skips"] = skips.Count > 0 ? skips : null,
            ["now"] = reply?["now"]?.DeepClone(),
            ["playerCanMove"] = reply?["playerCanMove"]?.DeepClone(),
        };
        return Flag(reply, "done") ? Json(result) : Error("Timed out: a cutscene still plays. " + result.ToJsonString());
    }

    private Task<JsonObject> BackpackChoose(JsonObject args)
    {
        JsonObject body = Pick(args, "items", "item", "quality", "confirm", "cancel");
        return body.ContainsKey("items") || body.ContainsKey("item") || body.ContainsKey("cancel")
            ? Post("/backpack/choose", body)
            : Get("/backpack/choose");
    }

    /// <summary>Start the plugin's fishing job and wait for it to end.</summary>
    private async Task<JsonObject> FishJob(string path, JsonObject body, double timeout)
    {
        await m_Game.Json("POST", path, body);
        JsonNode? job = null;
        await WaitFor(async () =>
        {
            job = await m_Game.Json("GET", "/fishing/job");
            return job?["running"]?.GetValue<bool>() == false;
        }, DateTime.UtcNow.AddSeconds(timeout + 15), pollMilliseconds: 1000);

        string phase = job?["phase"]?.GetValue<string>() ?? "?";
        if (phase is "done" or "lost")
        {
            return Json(job);
        }

        if (job?["running"]?.GetValue<bool>() == true)
        {
            await m_Game.Json("POST", "/fishing/stop", new JsonObject());
            return Error("Timed out; the fishing job was stopped. " + job?.ToJsonString());
        }

        return Error($"Fishing {phase}: {job?["error"]}. " + job?.ToJsonString());
    }

    /// <summary>Start the plugin's approach job and wait for it to end; returns its outcome without the autopilot details.</summary>
    private async Task<JsonObject> Cook(JsonObject args)
    {
        JsonObject body = Pick(args, "recipe", "ingredients", "stations", "seasoning", "store", "close", "play");
        await m_Game.Json("POST", "/cooking/cook", body);
        JsonNode? job = null;
        await WaitFor(async () =>
        {
            job = await m_Game.Json("GET", "/cooking/job");
            return job?["running"]?.GetValue<bool>() == false;
        }, DateTime.UtcNow.AddSeconds(Num(args, "timeout", 420)), pollMilliseconds: 1000);

        string phase = job?["phase"]?.GetValue<string>() ?? "?";
        if (phase == "done")
        {
            return Json(job);
        }

        if (job?["running"]?.GetValue<bool>() == true)
        {
            await m_Game.Json("POST", "/cooking/cook/stop", new JsonObject());
            return Error("Timed out; the cook job was stopped. " + job?.ToJsonString());
        }

        return Error($"Cooking {phase}: {job?["error"]}. " + job?.ToJsonString());
    }

    private async Task<JsonObject> Approach(JsonObject body, double timeout)
    {
        await m_Game.Json("POST", "/player/approach", body);
        JsonNode? status = null;
        await WaitFor(async () =>
        {
            status = await m_Game.Json("GET", "/player/approach");
            string s = status?["status"]?.GetValue<string>() ?? "";
            return s is "Done" or "Failed";
        }, DateTime.UtcNow.AddSeconds(timeout + 15), pollMilliseconds: 500);

        JsonObject result = new()
        {
            ["status"] = status?["status"]?.DeepClone(),
            ["message"] = status?["message"]?.DeepClone(),
            ["target"] = status?["target"]?.DeepClone(),
            ["steps"] = status?["steps"]?.DeepClone(),
            ["touching"] = status?["touching"]?.DeepClone(),
            ["result"] = status?["result"]?.DeepClone(),
            ["elapsed"] = status?["elapsed"]?.DeepClone(),
            ["walk"] = new JsonObject
            {
                ["distanceWalked"] = status?["distanceWalked"]?.DeepClone(),
                ["retargets"] = status?["retargets"]?.DeepClone(),
            },
            ["where"] = status?["where"]?.DeepClone(),
        };
        string state = status?["status"]?.GetValue<string>() ?? "?";
        if (state == "Done")
        {
            return Json(result);
        }

        if (state == "Failed")
        {
            result["autopilot"] = status?["autopilot"]?.DeepClone();
            return Error("Failed: " + status?["message"] + ". " + result.ToJsonString());
        }

        await m_Game.Json("POST", "/player/approach/stop", new JsonObject());
        return Error("Timed out waiting for the approach. " + result.ToJsonString());
    }

    private async Task<JsonObject> Move(JsonObject args)
    {
        await m_Game.Json("POST", "/player/move", Pick(args, "x", "z", "seconds", "run"));
        return await WaitForAutopilot(Num(args, "seconds", 1) + 10);
    }

    private async Task<JsonObject> Interact(JsonObject args)
    {
        if (Bool(args, "peek", false))
        {
            return await Get("/player/interact");
        }

        JsonNode? pressed = await m_Game.Json("POST", "/player/interact", Pick(args, "force"));
        await Task.Delay(1000);
        JsonNode? state = await m_Game.Json("GET", "/state");
        JsonNode? dialogue = await m_Game.Json("GET", "/dialogue");
        return Json(new JsonObject
        {
            ["pressed"] = pressed?.DeepClone(),
            ["gameState"] = state?["gameState"]?.DeepClone(),
            ["dialogue"] = dialogue?.DeepClone(),
        });
    }

    private async Task<JsonObject> DialogueContinue(JsonObject args)
    {
        string? choice = Str(args, "choice");
        JsonNode? dialogue = await m_Game.Json("GET", "/dialogue");
        if (dialogue?["handIn"] is JsonObject)
        {
            return Error("The NPC asks for items: a " + dialogue["handIn"]?["screen"] + " screen is open instead of a line. Answer it with dialogue_give, " +
                         "dialogue_trade or dialogue_cancel. " + dialogue.ToJsonString());
        }

        if (!Flag(dialogue, "open") && dialogue?["gameState"]?.ToString() == "Dialogue")
        {
            // Between two dialogues of one scene: wait for the next to open
            await WaitFor(async () =>
            {
                dialogue = await m_Game.Json("GET", "/dialogue");
                return Flag(dialogue, "open") || dialogue?["gameState"]?.ToString() != "Dialogue";
            }, DateTime.UtcNow.AddSeconds(8), pollMilliseconds: 250);
        }

        if (!Flag(dialogue, "open"))
        {
            return Error("No dialogue is open. " + dialogue?.ToJsonString());
        }

        // Finish a line that is still typing, then wait until the game takes the next press
        bool ready = await WaitFor(async () =>
        {
            dialogue = await m_Game.Json("GET", "/dialogue");
            if (!Flag(dialogue, "open"))
            {
                return true;
            }

            if (Flag(dialogue, "typing"))
            {
                await m_Game.Json("POST", "/dialogue/continue", new JsonObject());
                return false;
            }

            return Flag(dialogue, "ready");
        }, DateTime.UtcNow.AddSeconds(15), pollMilliseconds: 250);

        if (!Flag(dialogue, "open"))
        {
            return Json(dialogue);
        }

        if (!ready)
        {
            return Error("The dialogue did not become ready for the next press within 15 s. " + dialogue?.ToJsonString());
        }

        if (choice == null && dialogue?["choices"] is JsonArray { Count: > 0 })
        {
            return Error("This line has choices: call again with `choice` (0-based index or part of the text). " + dialogue.ToJsonString());
        }

        string before = DialogueKey(dialogue);
        JsonObject body = new();
        if (choice != null)
        {
            body["choice"] = choice;
        }

        await m_Game.Json("POST", "/dialogue/continue", body);

        // Wait for the next line or the end. Right after an answer the panel is briefly empty (pending) while the
        // next line loads; returning then would make the next call skip that line unseen.
        bool next = await WaitFor(async () =>
        {
            dialogue = await m_Game.Json("GET", "/dialogue");
            return !Flag(dialogue, "open") || (!Flag(dialogue, "pending") && DialogueKey(dialogue) != before);
        }, DateTime.UtcNow.AddSeconds(10), pollMilliseconds: 250);

        if (!next)
        {
            return Error("Pressed Continue but no next line came within 10 s. " + dialogue?.ToJsonString());
        }

        // The panel closes while a scripted scene runs between two dialogues (the NPC walks you somewhere, a warp);
        // the game stays in its Dialogue state meanwhile. Wait for the next dialogue rather than report the end.
        if (!Flag(dialogue, "open") && dialogue?["gameState"]?.ToString() == "Dialogue")
        {
            await WaitFor(async () =>
            {
                dialogue = await m_Game.Json("GET", "/dialogue");
                return Flag(dialogue, "open") || dialogue?["handIn"] is JsonObject || dialogue?["gameState"]?.ToString() != "Dialogue";
            }, DateTime.UtcNow.AddSeconds(8), pollMilliseconds: 250);
        }

        return Json(dialogue);
    }

    private async Task<JsonObject> DialogueLeave(JsonObject args)
    {
        JsonNode? dialogue = await m_Game.Json("GET", "/dialogue");
        if (!Flag(dialogue, "open"))
        {
            return Error("No dialogue line is open. " + dialogue?.ToJsonString());
        }

        if (!(dialogue?["choices"] as JsonArray ?? new JsonArray()).Any(c => Flag(c, "exit")))
        {
            return Error("This line has no exit response, so Back does nothing: answer a choice or continue. " + dialogue?.ToJsonString());
        }

        // Finish a line still typing, then wait until its choices are on screen (the game holds them back about half a second)
        await WaitFor(async () =>
        {
            dialogue = await m_Game.Json("GET", "/dialogue");
            if (Flag(dialogue, "typing"))
            {
                await m_Game.Json("POST", "/dialogue/continue", new JsonObject());
                return false;
            }

            return !Flag(dialogue, "open") || Flag(dialogue, "canLeave");
        }, DateTime.UtcNow.AddSeconds(15), pollMilliseconds: 250);

        string before = DialogueKey(dialogue);
        JsonNode? pressed = await m_Game.Json("POST", "/dialogue/leave", new JsonObject());
        await WaitFor(async () =>
        {
            dialogue = await m_Game.Json("GET", "/dialogue");
            return !Flag(dialogue, "open") || (!Flag(dialogue, "pending") && DialogueKey(dialogue) != before);
        }, DateTime.UtcNow.AddSeconds(10), pollMilliseconds: 250);

        return Json(new JsonObject { ["pressed"] = pressed?.DeepClone(), ["dialogue"] = dialogue?.DeepClone() });
    }

    private async Task<JsonObject> QuestWait(JsonObject args)
    {
        string what = Str(args, "what") ?? "tracker";
        DateTime deadline = DateTime.UtcNow.AddSeconds(Num(args, "timeout", 120));

        // A zero-timeout call fixes `since` (the counter now, unless given), so every later call compares against it
        JsonObject body = new() { ["what"] = what, ["timeout"] = 0 };
        if (args["since"] != null)
        {
            body["since"] = args["since"]!.DeepClone();
        }

        JsonNode? reply = await m_Game.Json("POST", "/quests/wait", body);
        int since = reply?["since"]?.GetValue<int>() ?? 0;
        while (!Flag(reply, "changed") && DateTime.UtcNow < deadline)
        {
            double left = Math.Min(25, (deadline - DateTime.UtcNow).TotalSeconds);
            reply = await m_Game.Json("POST", "/quests/wait", new JsonObject { ["what"] = what, ["since"] = since, ["timeout"] = Math.Max(0, left) });
        }

        JsonObject result = new()
        {
            ["changed"] = Flag(reply, "changed"),
            ["what"] = what,
            ["since"] = since,
            ["value"] = reply?["value"]?.DeepClone(),
            ["quests"] = await m_Game.Json("GET", "/quests"),
        };
        return Flag(reply, "changed") ? Json(result) : Error($"Timed out: {what} stayed at {since}. " + result.ToJsonString());
    }

    private async Task<JsonObject> ModalAdvance(JsonObject args)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(Num(args, "timeout", 60));
        string? choose = Str(args, "choose");
        JsonArray steps = new();
        while (true)
        {
            JsonObject body = new() { ["timeout"] = Math.Clamp((deadline - DateTime.UtcNow).TotalSeconds, 1, 25) };
            if (choose != null)
            {
                body["choose"] = choose;
            }

            foreach (string key in new[] { "toasts", "settle", "skipCutscenes" })
            {
                if (args[key] != null)
                {
                    body[key] = args[key]!.DeepClone();
                }
            }

            JsonNode? reply = await m_Game.Json("POST", "/modal/advance", body);
            foreach (JsonNode? step in reply?["steps"] as JsonArray ?? new JsonArray())
            {
                string text = step?.ToString() ?? "";
                steps.Add(text);
                if (text.Contains("(chosen)") || text.StartsWith("answered"))
                {
                    choose = null; // used once
                }
            }

            JsonObject result = new()
            {
                ["done"] = Flag(reply, "done"),
                ["steps"] = steps.DeepClone(),
                ["stoppedBecause"] = reply?["stoppedBecause"]?.DeepClone(),
                ["blockedBy"] = reply?["blockedBy"]?.DeepClone(),
                ["gameState"] = reply?["gameState"]?.DeepClone(),
                ["dialogueOpen"] = reply?["dialogueOpen"]?.DeepClone(),
                ["playerCanMove"] = reply?["playerCanMove"]?.DeepClone(),
            };

            if (Flag(reply, "done"))
            {
                return Json(result);
            }

            string why = reply?["stoppedBecause"]?.ToString() ?? "";
            if ((why.StartsWith("timed out") || why.StartsWith("toasts")) && DateTime.UtcNow < deadline)
            {
                continue;
            }

            return Error("Stopped: " + why + ". " + result.ToJsonString());
        }
    }

    private async Task<JsonObject> Checkpoint(JsonObject args)
    {
        string? backup = m_Saves.FindMatching();
        JsonObject? taken = null;
        if (backup == null)
        {
            taken = m_Saves.Backup(Str(args, "label") ?? "pre-checkpoint");
            backup = taken["folder"]!.GetValue<string>();
        }

        JsonObject body = Pick(args, "slot");
        body["backup"] = Path.GetFileName(backup);
        body["expect"] = m_Saves.SaveChecksums(backup);
        JsonNode? saved = await m_Game.Json("POST", "/saves/save", body);
        return Json(new JsonObject
        {
            ["saved"] = saved?.DeepClone(),
            ["backup"] = Path.GetFileName(backup),
            ["backupTakenNow"] = taken != null,
            ["undo"] = "quit the game, then save_restore {backup: '" + Path.GetFileName(backup) + "'}",
        });
    }

    private async Task<JsonObject> SaveLoad(JsonObject args)
    {
        JsonNode? started = await m_Game.Json("POST", "/saves/load", Pick(args, "name", "index", "host"));
        DateTime deadline = DateTime.UtcNow.AddSeconds(Num(args, "timeout", 240));
        string? last = null;
        DateTime? inWorldSince = null;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(1000);
            JsonNode? saves;
            JsonNode? state;
            try
            {
                saves = await m_Game.Json("GET", "/saves");
                state = await m_Game.Json("GET", "/state");
            }
            catch (ToolException)
            {
                continue; // the save manager may be between worlds
            }

            last = saves?["lastLoad"]?.ToString();
            if (last != null && last.Contains(": failed"))
            {
                return Error("Load failed: " + last);
            }

            if (last != null && last.EndsWith(": in the world") && state?["player"] is JsonObject player)
            {
                inWorldSince ??= DateTime.UtcNow;
                bool canMove = player["movementAllowed"]?.GetValue<bool>() == true;
                if (canMove || DateTime.UtcNow - inWorldSince > TimeSpan.FromSeconds(20))
                {
                    return Json(new JsonObject
                    {
                        ["loaded"] = started?["save"]?.DeepClone(),
                        ["route"] = started?["route"]?.DeepClone(),
                        ["playerCanMove"] = canMove,
                        ["note"] = canMove ? null : "in the world, but the player cannot move after 20 s: modal_status shows what is in the way",
                        ["player"] = player.DeepClone(),
                    });
                }
            }
        }

        return Error($"Timed out loading. Last progress: {last}");
    }

    private static bool Flag(JsonNode? node, string key) => node?[key] is JsonValue v && v.TryGetValue(out bool b) && b;

    /// <summary>What identifies a line: who says what, and the choices offered (not which one is highlighted).</summary>
    private static string DialogueKey(JsonNode? dialogue)
    {
        IEnumerable<string?> choices = (dialogue?["choices"] as JsonArray ?? new JsonArray()).Select(c => c?["text"]?.ToString());
        // node moves with every node the game puts on the panel, so a blank step (same text still shown) counts as a new line
        return $"{dialogue?["node"]}|{dialogue?["speaker"]}|{dialogue?["text"]}|{dialogue?["playerLine"]}|{string.Join("/", choices)}";
    }

    private async Task<JsonObject> WaitForAutopilot(double seconds)
    {
        JsonNode? status = null;
        await WaitFor(async () =>
        {
            status = await m_Game.Json("GET", "/player/walk");
            return status?["status"]?.GetValue<string>() != "Walking";
        }, DateTime.UtcNow.AddSeconds(seconds), pollMilliseconds: 300);

        string state = status?["status"]?.GetValue<string>() ?? "?";
        return state == "Arrived" ? Json(status) : Error($"Walk ended: {state}. " + status?.ToJsonString());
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

        string folder = Path.Combine(Path.GetTempPath(), "tots-screenshots");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, $"tots-{DateTime.Now:yyyyMMdd-HHmmss-fff}.{(format == "png" ? "png" : "jpg")}");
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
                ? "No mod tools: the control server does not answer GET /mods (still starting, or a TOTS_Control from before mod tools)."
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

    // ---- areas_compare: every copy's area table and streamed world in one call ----

    private sealed record AreaRead(int Instance, JsonObject? Status, JsonObject? Streaming, string? StatusError, string? StreamingError)
    {
        public JsonObject? Areas => Status?["areas"] as JsonObject;
        public string Role => Areas?["role"]?.GetValue<string>() ?? "none";
        public string Name => Status?["localPlayer"]?["name"]?.GetValue<string>() ?? Status?["config"]?["playerName"]?.GetValue<string>() ?? "?";
        public int ActorId => Status?["localPlayer"]?["actorId"]?.GetValue<int>() ?? 0;
        public string Label => $"instance {Instance} ({Name})";
    }

    private async Task<JsonObject> AreasCompare(JsonObject args)
    {
        List<int> instances = [];
        if (args["instances"] is JsonArray given)
        {
            foreach (JsonNode? node in given)
            {
                int n = node is JsonValue v && (v.TryGetValue(out int i) || v.TryGetValue(out string? s) && int.TryParse(s, out i)) ? i : 0;
                instances.Add(n >= 1 ? n : throw new ToolException($"instances: {node?.ToJsonString()} is no instance number (1, 2, ...)"));
            }
        }
        else
        {
            foreach (int n in m_Game.ProcessesWithInstance().Select(p => p.Instance).Distinct().OrderBy(n => n))
            {
                if (await m_Game.IsServerUp(n))
                {
                    instances.Add(n);
                }
            }
        }

        instances = instances.Distinct().OrderBy(n => n).ToList();
        if (instances.Count == 0)
        {
            return Error("No copy of the game is running with its control server up (game_launch / game_quickstart).");
        }

        double settle = Math.Clamp(Num(args, "settle", 3), 0, 30);
        bool full = Bool(args, "full", false);
        string route = (await FindModTool("multiplayer_status"))?.Route ?? "/mods/multiplayer/status";
        DateTime deadline = DateTime.UtcNow.AddSeconds(settle);
        for (int reads = 1; ; reads++)
        {
            AreaRead[] read = await Task.WhenAll(instances.Select(n => ReadAreas(n, route)));
            JsonObject result = CompareAreas(read, full, out bool settled);
            if (settled || DateTime.UtcNow >= deadline)
            {
                result["reads"] = reads;
                return Json(result);
            }

            await Task.Delay(500);
        }
    }

    private async Task<AreaRead> ReadAreas(int instance, string statusRoute)
    {
        Task<JsonNode?> status = m_Game.Json(instance, "POST", statusRoute, new JsonObject());
        Task<JsonNode?> streaming = m_Game.Json(instance, "GET", "/world/streaming?world=true");
        string? statusError = null;
        string? streamingError = null;
        JsonObject? statusJson = null;
        JsonObject? streamingJson = null;
        try
        {
            statusJson = await status as JsonObject;
        }
        catch (Exception e) when (e is ToolException or GameUnreachableException)
        {
            statusError = e.Message;
        }

        try
        {
            streamingJson = await streaming as JsonObject;
        }
        catch (Exception e) when (e is ToolException or GameUnreachableException)
        {
            streamingError = e.Message;
        }

        return new AreaRead(instance, statusJson, streamingJson, statusError, streamingError);
    }

    /// <summary>One table entry as text, for comparing: who decides it, the owner, the holders by claim number.</summary>
    private static string EntryKey(JsonNode entry)
    {
        string authority = entry["authorityIsHost"]?.GetValue<bool>() == true ? "host" : entry["owner"]?.GetValue<string>() is { } owner ? "owner " + owner : "none";
        IEnumerable<string> holders = (entry["holders"] as JsonArray ?? [])
            .Where(h => h != null)
            .Select(h => (actor: h!["actorId"]?.GetValue<int>() ?? 0, claim: h["claim"]?.GetValue<int>() ?? 0, text: $"{h["name"]?.GetValue<string>()} (actor {h["actorId"]?.GetValue<int>()}) {h["role"]?.GetValue<string>()} #{h["claim"]?.GetValue<int>()}"))
            .OrderBy(h => h.claim).ThenBy(h => h.actor)
            .Select(h => h.text);
        return $"{authority}; holders: {string.Join(", ", holders)}";
    }

    private static Dictionary<string, (string name, string key, JsonNode node)> Entries(AreaRead read) =>
        (read.Areas?["table"] as JsonArray ?? [])
        .Where(e => e?["key"] != null)
        .ToDictionary(e => e!["key"]!.GetValue<string>(), e => (e!["scene"]?.GetValue<string>() ?? "?", EntryKey(e), (JsonNode)e));

    private static List<string> LoadedWorldScenes(AreaRead read) =>
        (read.Streaming?["list"] as JsonArray ?? [])
        .Where(s => s?["loaded"]?.GetValue<bool>() == true)
        .Select(s => s!["name"]?.GetValue<string>() ?? "?")
        .ToList();

    private JsonObject CompareAreas(AreaRead[] reads, bool full, out bool settled)
    {
        List<string> differences = [];
        List<string> loadDifferences = [];
        foreach (AreaRead read in reads.Where(r => r.StatusError != null))
        {
            differences.Add($"{read.Label}: multiplayer_status failed: {read.StatusError}");
        }

        List<AreaRead> hosts = reads.Where(r => r.Role == "Host").ToList();
        AreaRead? host = hosts.Count == 1 ? hosts[0] : null;
        if (hosts.Count == 0)
        {
            differences.Add("no copy hosts (areas.role Host): nothing to compare with");
        }
        else if (hosts.Count > 1)
        {
            differences.Add($"{hosts.Count} copies say they host: {string.Join(", ", hosts.Select(h => h.Label))}");
        }

        Dictionary<string, (string name, string key, JsonNode node)> hostEntries = host != null ? Entries(host) : new();
        int? hostVersion = host?.Areas?["version"]?.GetValue<int>();
        foreach (AreaRead client in reads.Where(r => r != host && r.StatusError == null))
        {
            if (client.Role != "Client")
            {
                differences.Add($"{client.Label}: area role {client.Role} (not in the room, or not synced yet)");
                continue;
            }

            if (host == null)
            {
                continue;
            }

            int? version = client.Areas?["version"]?.GetValue<int>();
            if (version != hostVersion)
            {
                differences.Add($"{client.Label}: table version {version?.ToString() ?? "none"}, the host's {hostVersion?.ToString() ?? "none"}");
            }

            Dictionary<string, (string name, string key, JsonNode node)> entries = Entries(client);
            foreach ((string key, (string name, string text, JsonNode _)) in hostEntries)
            {
                if (!entries.TryGetValue(key, out var mine))
                {
                    differences.Add($"{client.Label}: lacks {name} (the host's: {text})");
                }
                else if (mine.key != text)
                {
                    differences.Add($"{client.Label}: {name} is {mine.key}; the host's: {text}");
                }
            }

            foreach ((string key, (string name, string text, JsonNode _)) in entries.Where(e => !hostEntries.ContainsKey(e.Key)))
            {
                differences.Add($"{client.Label}: has {name} ({text}), the host's table has not");
            }

            // The table against what this client has loaded: it should hold exactly the areas it has loaded
            HashSet<string> loaded = new((client.Areas?["loadedHere"] as JsonArray ?? []).Select(n => n?.GetValue<string>() ?? "?"), StringComparer.OrdinalIgnoreCase);
            HashSet<string> held = new(hostEntries.Values
                .Where(e => (e.node["holders"] as JsonArray ?? []).Any(h => h?["actorId"]?.GetValue<int>() == client.ActorId))
                .Select(e => e.name), StringComparer.OrdinalIgnoreCase);
            foreach (string scene in loaded.Except(held).OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
            {
                loadDifferences.Add($"{client.Label} has {scene} loaded; the host's table does not list it as a holder");
            }

            foreach (string scene in held.Except(loaded).OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
            {
                loadDifferences.Add($"the host's table lists {client.Label} as holding {scene}, which it has not loaded");
            }
        }

        bool agree = differences.Count == 0 && host != null;
        bool loadsAgree = loadDifferences.Count == 0;
        settled = agree && loadsAgree;

        List<string> hostLoaded = host != null ? LoadedWorldScenes(host) : [];
        JsonArray perInstance = new();
        foreach (AreaRead read in reads)
        {
            List<string> loaded = LoadedWorldScenes(read);
            JsonObject entry = new()
            {
                ["instance"] = read.Instance,
                ["port"] = m_Game.PortOf(read.Instance),
                ["name"] = read.Name,
                ["role"] = read.Role,
                ["actorId"] = read.ActorId,
                ["room"] = read.Status?["room"]?["name"]?.DeepClone(),
                ["tableVersion"] = read.Areas?["version"]?.DeepClone(),
                ["areas"] = (read.Areas?["table"] as JsonArray)?.Count,
                ["areasLoadedHere"] = (read.Areas?["loadedHere"] as JsonArray)?.Count,
                ["streaming"] = read.Streaming == null ? read.StreamingError : new JsonObject
                {
                    ["scenes"] = read.Streaming["scenes"]?.DeepClone(),
                    ["loaded"] = read.Streaming["loaded"]?.DeepClone(),
                    ["worldScenes"] = read.Streaming["worldScenes"]?.DeepClone(),
                    ["withBuffer"] = read.Streaming["withBuffer"]?.DeepClone(),
                    ["notAsUnitySays"] = read.Streaming["notAsUnitySays"]?.DeepClone(),
                },
                ["worldScenesLoaded"] = new JsonArray(loaded.Select(s => (JsonNode)s!).ToArray()),
                ["loadedHereNotOnHost"] = host == null || read == host ? null : new JsonArray(loaded.Except(hostLoaded).Select(s => (JsonNode)s!).ToArray()),
            };
            if (read.StatusError != null)
            {
                entry["statusError"] = read.StatusError;
            }

            if (full)
            {
                entry["areasSection"] = read.Areas?.DeepClone();
                entry["worldScenes"] = read.Streaming?["list"]?.DeepClone();
            }

            perInstance.Add(entry);
        }

        string names = string.Join(" and ", reads.Select(r => r.Label + (r == host ? " (host)" : "")));
        int clientOwned = hostEntries.Values.Count(e => e.node["authorityIsHost"]?.GetValue<bool>() != true && e.node["owner"] != null);
        return new JsonObject
        {
            ["agree"] = agree,
            ["summary"] = agree
                ? $"{names}: the area tables agree (version {hostVersion}, {hostEntries.Count} areas, {clientOwned} owned by a client)" +
                  (loadsAgree ? "; every client's loaded areas are its holdings in the table." : $"; but {loadDifferences.Count} load difference(s), see loadDifferences.")
                : $"{names}: the area tables differ ({differences.Count}), see differences.",
            ["differences"] = new JsonArray(differences.Select(d => (JsonNode)d!).ToArray()),
            ["loadsAgree"] = loadsAgree,
            ["loadDifferences"] = new JsonArray(loadDifferences.Select(d => (JsonNode)d!).ToArray()),
            // The host's table, one line per area
            ["table"] = new JsonArray(hostEntries.Values.OrderBy(e => e.name, StringComparer.OrdinalIgnoreCase)
                .Select(e => (JsonNode)$"{e.name}: {e.key}; host LoadCount {e.node["hostLoadCount"]?.ToJsonString()}"!).ToArray()),
            ["instances"] = perInstance,
            ["note"] = "Buffer versions per area come with G-12 (area state transfer); world_streaming has each copy's buffers.",
        };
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
