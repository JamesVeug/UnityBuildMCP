using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using TotS;
using TotS.Input;
using TotS.SaveGame;
using TotS.UI;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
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
        router.Add("GET", "/state", "Game state, front end, player, autopilot and multiplayer status", _ => State.Describe());
        router.Add("GET", "/saves", "Save files, newest first (the first is what Continue loads), with type, file path, whether a manual save is allowed now, and the last load's progress", _ => Saves.List());
        router.Add("POST", "/saves/save", "Save a checkpoint: the game's manual save, TotsGameStates.SaveGame({slot: 0..3}; 1-3 prefix the name with [Slot n]). " +
                                          "It becomes what Continue loads, so it needs {backup: <folder from the bridge's save_backup>} matching the save folder, or {force: true}. Answers once written",
            (request, respond) => mainThread.Run(Saves.Save(Saves.CheckSave(request), respond)));
        router.Add("POST", "/saves/load", "Load a save by {name} or {index} from the world or the main menu: quits to the main menu first when in the world. " +
                                          "{host: true} picks it on the Load Game page the Multiplayer mod's Host Game menu opens, so the mod hosts a room (an older mod: the main menu's Load Game page). Returns at once; poll /state", request => Saves.Load(request, mainThread));
        router.Add("GET", "/multiplayer", "Multiplayer mod status: the mod's own multiplayer_status tool (/mods/multiplayer/status) when it registers one, " +
                                          "else read by reflection (room, local player, remote hobbits) for builds without it", _ => State.Multiplayer());

        // ---- other mods' tools (ModTools.cs; README 'Extending') ----
        ModTools modTools = ModTools.Instance;
        router.Add("GET", "/mods", "Tools other BepInEx plugins registered (RegisterControlTools): each with its MCP name, route, description and input schema; " +
                                   "plus each mod's registration problems. Answers from the HTTP thread",
            (_, respond) => respond(HttpResponse.Json(modTools.Describe())), offMainThread: true);
        router.AddPrefix("POST", ModTools.RoutePrefix, ModTools.RoutePrefix + "{mod}/{tool}", "Call a mod's tool with the JSON body as its arguments (GET /mods lists them)", modTools.Handle);
        router.AddPrefix("GET", ModTools.RoutePrefix, ModTools.RoutePrefix + "{mod}/{tool}", "Call a read-only mod tool, with query values as its arguments", modTools.Handle);

        // ---- front end ----
        router.Add("POST", "/menu/proceed", "Dismiss the 'press any key' screen", _ => Proceed());
        router.Add("POST", "/menu/continue", "Press Continue on the main menu (since the Multiplayer mod's Host Game, 1.12, it loads offline; an older mod hosts a room first)", _ => Continue());
        router.Add("POST", "/menu/load", "Load a save by {name} or {index} (from /saves). Loads directly: the Multiplayer mod does NOT host a room", Load);

        // ---- UI ----
        router.Add("GET", "/ui/buttons", "Active UI buttons and their labels", _ => Buttons());
        router.Add("POST", "/ui/click", "Click a button by {text} (its label; exact match first, then substring) or {path}, waiting up to {timeout: 10} s (max 25) " +
                                        "for it to appear and become clickable (tutorial Next is locked ~2 s per page). {force: true} clicks even if not interactable",
            (request, respond) => mainThread.Run(ClickWhenReady(request, respond)));

        // ---- modals, tutorials ----
        router.Add("GET", "/modal", "What is in the player's way, top-most first: tutorial prompts, confirm prompts, other ModalUI, the sleep confirmation and day summary, " +
                                    "reward and gift sequences; with title, text, buttons (label, clickable, selected), choices; plus toasts and the tutorial switch", _ => Modals.Describe());
        router.Add("POST", "/modal/advance", "Get past whatever is in the way: press Next/Close/OK/Continue (waiting for locked buttons) until nothing blocks, up to {timeout: 20} s (max 25). " +
                                             "Stops at a real decision unless {choose} names it (a button label, confirm/cancel/alternate, or the item to take on a reward or gift item choice). Done after {settle: 3} s with nothing in the way " +
                                             "and no toast counting down ({toasts: false} ignores toasts); the next tutorial often opens a moment after one closes. " +
                                             "A cutscene holding the player counts as in the way: it waits for it, or skips a skippable one by the hold with {skipCutscenes: true}",
            (request, respond) => mainThread.Run(Modals.Advance(request, respond)));
        router.Add("POST", "/modal/confirm", "Confirm the open prompt (GenericConfirmPromptUI.ConfirmPrompt, or the sleep confirmation). {alternate: true}: ConfirmAlternatePrompt",
            request => Modals.Answer(request, "confirm"));
        router.Add("POST", "/modal/cancel", "Cancel the open prompt (GenericConfirmPromptUI.CancelPrompt, or the sleep confirmation)", request => Modals.Answer(request, "cancel"));

        // ---- mail ----
        router.Add("GET", "/mail", "The mail: letters in the mailbox (newest first) with sender, title, text, attachments, read, awaiting claim and whether the items fit; letters queued for the " +
                                   "next morning; the archive count ({all: true} lists it); the mailboxes loaded; the open mailbox screen; letters read and closes seen. {text: false} leaves the texts out",
            Mail.Describe);
        router.Add("POST", "/mail/open", "Walk up to the nearest mailbox ({name} filters) and press Use: the approach job (poll GET /player/approach). It opens state Mailbox > MailInspection. " +
                                         "Refused when the mailbox cannot be used, unless {force: true}. {run: true, timeout: 150}", Mail.Open);
        router.Add("POST", "/mail/read", "On the open mailbox screen, read every letter ({mail}: an id, title or sender) with its own pick (the first pick reads: points and unlocks are awarded) " +
                                         "and claim its items with a second pick ({claim: true}). Items that do not fit are not claimed (the game shows 'backpack full'); reported in notClaimed. " +
                                         "Reports the letters, the items claimed, inventory changes and whether the quests moved. {timeout: 20} (max 25)",
            (request, respond) => mainThread.Run(Mail.Read(request, respond)));
        router.Add("POST", "/mail/close", "Close the mailbox: a tap of MailboxUI/Back on the virtual pad (it fires on release), else the screen's OnBack",
            (request, respond) => mainThread.Run(Mail.Close(request, respond)));
        router.Add("GET", "/debug/mail", "The mail database ({name} filters by id, sender or title): each letter's id, title, sender, category, whether it is instant and its reward. Read only", Mail.DebugList);
        router.Add("POST", "/debug/mail", "TEST AID (changes the save): {mail}: queue a letter by id (MailManager.QueueGenericMail; a reward letter queues its reward); {reward, giver}: mail a copy " +
                                          "of a reward in the giver's overflow letter, as when the backpack is full (RewardDeliveryGameState); {deliver: true}: deliver the queued letters now, as the next morning does",
            Mail.DebugSend);

        // ---- cutscenes ----
        router.Add("GET", "/cutscene", "What cutscene plays: quest cutscenes (state CutScene), the cutscene manager's (state Cutscene), the credits, quest timelines (in the world, no state), " +
                                       "a night's scenes; each with its quest, whether the player can skip it, whether it holds the player, time and duration. Also the skip prompt " +
                                       "(shown for 4 s after any button press), the game's signals and the last cutscenes (how long, how they ended). {all: true} lists the cutscenes the loaded scenes hold ({name} filters)",
            Cutscenes.Describe);
        router.Add("POST", "/cutscene/skip", "Skip the cutscene playing. {method: hold} is the player's way: hold UI/PickHold (pad A) 1.5 s while the skip prompt shows (the press shows it); " +
                                             "{method: direct}: the game's own cancel (QuestCutscene.Skip, CutsceneController.Cancel, CreditsUIScreen.Skip); {method: auto} (default): hold, then direct. " +
                                             "A cutscene the player cannot skip, or a quest timeline, needs {method: direct, force: true} (a test aid). {kind} picks one; {timeout: 10}",
            (request, respond) => mainThread.Run(Cutscenes.Skip(request, respond)));
        router.Add("POST", "/cutscene/play", "TEST AID (session; the cutscene may move time or the camera): play a cutscene again to test waiting and skipping. {name}: a loaded quest cutscene " +
                                             "(path or quest name, GET /cutscene {all}) through QuestCutSceneGameState.PlayDirector, its quest untouched; {allowSkip: true} lets the player skip " +
                                             "this run (no quest cutscene in the game allows it). Or a cutscene manager scene by name (the intro scenes)", Cutscenes.Play);
        router.Add("POST", "/cutscene/wait", "Wait until no cutscene plays (and quest timelines, unless {timelines: false}) for {settle: 1} s with the screen faded in, up to {timeout: 20} s (max 25). " +
                                             "Nights are not waited for (game_wait day_transition_done). Reports the cutscenes that started and ended meanwhile",
            (request, respond) => mainThread.Run(Cutscenes.Wait(request, respond)));
        router.Add("GET", "/tutorials", "The game's Skip-tutorials switch (per save) and how many tutorials are still active", _ => TutorialSwitch.Describe() ?? throw new ApiException(409, "the tutorial manager is not up yet"));
        router.Add("POST", "/tutorials/skip", "TEST AID (changes the save): set the game's Skip-tutorials switch {skip: true|false} (Lorebook setting; written into the next save). {sticky: true} re-applies it after every load until set again", TutorialSwitch.Set);

        // ---- player ----
        router.Add("GET", "/player", "Local player position, rotation and movement state", _ => State.Player());
        router.Add("POST", "/player/warp", "TEST AID (moves the player; saved with the next save): teleport to {x, y, z} (optional {rotationY}) or to a loaded map {place} by name " +
                                           "(GET /places; NavMeshUtils.GetTeleportToPosition, as QuestDebugPanel), waiting for the world to stream in", Warp);
        router.Add("POST", "/player/walk", "Walk to {x, y, z} along the NavMesh. Options: {tolerance: 0.5, run: false, timeout: 60, stuckSeconds: 5, far}. " +
                                           "When the NavMesh path is partial, follows the game's road graph. A target with no NavMesh is refused within 40 m, accepted further away " +
                                           "(or with far: true) since its area may not be streamed in yet. Returns at once; poll GET /player/walk", Walk);
        router.Add("GET", "/player/walk", "Autopilot status", _ => Autopilot.Instance.Describe());
        router.Add("POST", "/player/move", "Hold a world direction {x, z} for {seconds} (optional {run}), like holding a stick", Move);
        router.Add("POST", "/player/stop", "Stop the autopilot", _ =>
        {
            Autopilot.Instance.Stop();
            return Autopilot.Instance.Describe();
        });
        router.Add("GET", "/player/interact", "What the interact button would act on now (the highlighted thing in reach) and the interaction state", _ => Interact.Describe());
        router.Add("POST", "/player/interact", "Press the interact button for one frame, like a tap. Needs something in reach in front of the player; {force: true} presses anyway", Interact.Press);
        router.Add("POST", "/player/approach", "Walk up to a target and optionally interact: {npc | object | place | name (any of those) | objective: true (the tracked quest step; {index}) | x, y, z}. " +
                                               "Re-aims at a moving NPC, stops within {tolerance: 0.7 for NPCs and objects, else 1}, turns to face it, checks the game highlights it, and with {interact: true} " +
                                               "presses Use and reports what happened (game state, dialogue, items, quest change). {run: true, timeout: 180, stuckSeconds: 8}. Returns at once; poll GET /player/approach",
            request => Approach.Instance.Start(request));
        router.Add("GET", "/player/approach", "The approach job: phase, target and its live position, steps taken, the autopilot, and the result of the interaction", _ => Approach.Instance.Describe());
        router.Add("POST", "/player/approach/stop", "Stop the approach job (and the walk)", _ => Approach.Instance.Stop());
        router.Add("GET", "/npcs", "NPCs by {name} (localised name, id or object name; all without one), best match then spawned then nearest first: position, whether in the world now, " +
                                   "asleep, where the game says they are, their scenario, and a walkable walkTo point. {limit: 20}", Npcs.Find);
        router.Add("GET", "/places", "Loaded map places (MapLocation: homes, shops, ponds...) by {name}, best match then nearest first, with a walkable walkTo point. {limit: 30}", Targets.ListPlaces);
        router.Add("GET", "/nav/route", "How to get to a target ({npc | object | place | name | objective | x, y, z}): the NavMesh path (complete or partial), the game's road-graph route, " +
                                        "and the map's own guidance path for the pinned marker. {limit: 40} points", Routes.Describe);

        // ---- dialogue / input ----
        router.Add("GET", "/dialogue", "The open dialogue: speaker, line, player line, choices (the exit one marked), the step (typing, choices, line, blank: a node with no text), " +
                                       "whether it is ready for the next press, and the screen's mode; with a gifting, trading or cost-choice screen open, handIn says what the NPC asks for and what can be given", _ => Dialogue.Describe());
        router.Add("POST", "/dialogue/continue", "Press Continue in the dialogue: finishes a typing line, else advances. {choice: index or text} selects a choice first", Dialogue.Continue);
        router.Add("POST", "/dialogue/leave", "Press DialogueUI/Back: answers with the line's exit response (Goodbye, Not now) when it has one and its choices are on screen", Dialogue.Leave);
        router.Add("POST", "/dialogue/give", "On the cost choice (a quest asks for items) or a trade's cost screen: pick {items: [names]} or {item} ({quality}), or {auto: true} (the first stack the game " +
                                             "accepts for each requirement), through the EventSystem and the cell's PickSlot, then press Confirm ({confirm: true}). On the gifting panel: pick one {item} and confirm. " +
                                             "Reports what was given, the next line, inventory changes and whether the quests moved",
            (request, respond) => mainThread.Run(HandIns.Give(request, respond)));
        router.Add("POST", "/dialogue/trade", "On an NPC's trade list: pick the trade for {item} (EventSystem select, then its OnPick, as a click), pay its cost items ({pay: [names]}, else the first stacks " +
                                              "the game accepts) and press Confirm ({confirm: true}). {force: true} picks a trade the game marks invalid (it shows its warning)",
            (request, respond) => mainThread.Run(HandIns.Trade(request, respond)));
        router.Add("POST", "/dialogue/cancel", "Back out of the open gifting, trading or cost-choice screen as its cancel button does: a cost choice gives back its picks and takes the cancel branch " +
                                               "(a quest may restart the conversation: restartedDialogue); a trade's cost screen goes back to the list; the list leaves trading. {undo: true}: take back only the last pick",
            (request, respond) => mainThread.Run(HandIns.Cancel(request, respond)));
        router.Add("GET", "/input/actions", "The game's input action maps and actions, with which maps are enabled", _ => InputPress.List());
        router.Add("POST", "/input/press", "Press an input {action} (Map/Action, e.g. DialogueUI/Back) for one frame, like a tap", InputPress.Press);
        router.Add("POST", "/input/release-stuck", "Let go of the game's mouse and keyboard buttons that read as held (an Input System state event with nothing pressed; nothing is sent to the desktop). " +
                                                   "A stale /Mouse/leftButton keeps the interaction input in Reset, so nothing is highlighted and Use does nothing", Interact.ReleaseStuck);
        router.Add("GET", "/input/action", "Inspect an input {action}: phase, value, pressed, active control, and its started/performed/canceled callback counts since first inspected", InputPress.Inspect);

        // ---- virtual gamepad (real Input System device: holds, releases, sticks, callbacks) ----
        VirtualGamepad pad = VirtualGamepad.Instance;
        router.Add("GET", "/gamepad", "Virtual gamepad state: device, buttons held, sticks, triggers, the game's control mode, button names", _ => pad.Describe());
        router.Add("POST", "/gamepad/press", "Tap a gamepad {button} (buttonSouth, a, dpad/up, select, rightTrigger, leftStick/left...) or the gamepad binding of an {action}. Down for {seconds: 0} (0 = one frame), then up. {wait: true} answers after the release", pad.Tap);
        router.Add("POST", "/gamepad/hold", "Hold a gamepad {button} or {action} for {seconds}, then release; without seconds it stays down until /gamepad/release. {wait: true} answers after the release", pad.Hold);
        router.Add("POST", "/gamepad/release", "Release {button} or {action}, or every button if neither is given", pad.Release);
        router.Add("POST", "/gamepad/stick", "Set a {stick: left|right} to {x, y} (-1..1, y = forward, camera-relative) for {seconds}, or until reset. {wait: true} answers when it recentres", pad.Stick);
        router.Add("POST", "/gamepad/trigger", "Set a {trigger: left|right} to {value: 1} (0..1) for {seconds}, or until reset. {wait: true} answers when it is let go", pad.Trigger);
        router.Add("POST", "/gamepad/reset", "Release every button and centre the sticks and triggers", _ => pad.Reset());
        router.Add("POST", "/gamepad/remove", "Remove the virtual gamepad device (it is added again on the next use)", _ => pad.Remove());

        // ---- fishing ----
        FishJob fish = FishJob.Instance;
        router.Add("GET", "/fishing", "Fishing state: rod (cast range, line), cast effort, tension, distance, the hooked fish (stats, bite window, stamina), which side it pulls to and the stick " +
                                      "that counters it, the nearest fish shadows with the fish each carries, the fishing locations' stock, and the catches (name, quality, weight, kept or released) " +
                                      "and fish lost. {limit: 5}", Fishing.Describe);
        router.Add("POST", "/fishing/catch", "Catch fish as a job: equip the rod, pick the nearest fish shadow and a bank spot in casting range, walk there, turn the camera, cast to its distance, " +
                                             "hook on the bite, reel (stick band + tension hysteresis every frame), press Keep or Release; recast when nothing bites. {count: 1, keep: true, " +
                                             "casts: 6 per fish, biteTimeout: 12, tensionHigh: 0.55, tensionLow: 0.35, modals: advance|stop, maxWalk: 80, run: true, timeout}. Returns at once; poll GET /fishing/job", fish.StartCatch);
        router.Add("POST", "/fishing/reel", "The reeling autopilot on the fish already on the line (hooks first if it is still in the water): every frame, the left stick in the band the game wants " +
                                            "and the right trigger by tension; stops on catch, snap or escape. {keep: true|false} also answers the catch card (else it is left open); " +
                                            "tensionHigh, tensionLow, modals, timeout. Poll GET /fishing/job", fish.StartReel);
        router.Add("GET", "/fishing/job", "The fishing job: phase, target (shadow, its fish, the spot), casts, catches, each reel's stats (frames, fps, pulling-correctly and reeling shares, " +
                                          "max tension, breakouts) with its progress log ({log: true} for every reel's), and the steps", fish.Describe);
        router.Add("GET", "/fishing/fish", "The game's fish table, hardest first: each fish's strength, stamina, speed, erraticness, bite window, breakout point, size and preferences, " +
                                           "and the locations that can draw it now (weight for the current season, weather, day period and fishing club level; loaded or not)", Fishing.FishTable);
        router.Add("POST", "/fishing/debug-fish", "TEST AID: the game's fish debug override: new shadows, and the wandering ones now, carry {fish} (name from /fishing/fish), " +
                                                 "{quality: 1-3} optional; {off: true} clears it", Fishing.DebugFish);
        router.Add("POST", "/fishing/stop", "Stop the fishing job and let go of the virtual gamepad", _ => fish.Stop());
        router.Add("POST", "/tools/equip", "Equip a tool from the tool wheel ({tool}: name or type: FishingRod or rod, WateringCan...) with PlayerHandManager.EquipTool, as the wheel does; " +
                                           "{stash: true} puts it away", Fishing.EquipTool);
        router.Add("POST", "/fishing/hook-on-bite", "Wait (up to {timeout: 20} s) for a bite and tap Hook on the virtual gamepad inside the bite window; answers when hooked", (request, respond) =>
        {
            Fishing.Controller(); // throws (and answers) here, not inside the coroutine
            mainThread.Run(Fishing.HookOnBite(request, respond));
        });

        // ---- quests / inventory (read-only) ----
        router.Add("GET", "/quests", "Tales and their active steps (localised text, progress, target places and characters with positions), the on-screen tracked step, " +
                                     "IsFTUEComplete, and change versions. {all: true} also lists every active quest", Quests.Describe);
        router.Add("POST", "/quests/wait", "Wait until a quest counter moves past {since} (default: its value now), up to {timeout: 20} s (max 25). " +
                                           "{what: tracker (default; tales, steps, step text, progress) | quests (active quest set) | completed (QuestCompletedEvent count)}",
            (request, respond) => Quests.Wait(request, respond, mainThread));
        router.Add("GET", "/inventory", "Every inventory with items (name, count, stacks, quality) and capacity in stacks, money, the equipped tool, and recent changes. " +
                                        "{inventory: id} for one; {empty: true} to list empty ones too; {ids: true} adds each entry's item IDs", Inventories.Describe);
        router.Add("POST", "/quests/skip", "TEST AID (changes the save): skip an active quest by {name} (name, Articy technical name or id), the game's own skip (QuestManager.SkipQuest: each node's IQuestSkippable runs). " +
                                           "{next: true} also skips the nodes after it. Changes the story: back up the saves first", Quests.Skip);

        // ---- icon grids (inventory, storage, cooking, rewards, gifts, shops) ----
        router.Add("GET", "/grid", "The visible grid cells: item (inventory-style GenericUIGridItem grids), recipe, station, seasoning, slot (ingredient slots); " +
                                   "name, count, quality, pickable, selected, grid and screen, plus what each kind's button is wired to. Filters: {kind, grid, screen}", Grids.Describe);
        router.Add("POST", "/grid/pick", "Pick a grid cell by {name} (exact, then substring; {kind, grid, screen, quality} narrow it; {index} among matches): select it through the " +
                                         "EventSystem, then pick it (PickSlot / ConfirmRecipe / OnPick). Recipes in another category are found by cycling categories. {select: true} only selects",
            (request, respond) => mainThread.Run(Grids.Pick(request, respond)));

        // ---- gathering ----
        GatherJob gather = GatherJob.Instance;
        router.Add("GET", "/forageables", "Forageables and pick-ups near the player, nearest first: the item each gives, quality, position, walkTo, and whether Use picks it now " +
                                          "(harvestable, the tool in hand, room in its inventory) with the reason when not (out of season, already picked and when its spawner " +
                                          "refreshes, switched off, a tool needed, no room). {name, radius: 40, limit: 30}; {all: true} lists the unusable ones too; {spawners: true} " +
                                          "adds the spawners in range (what they grow, in season, how many are left)", Forageables.List);
        router.Add("POST", "/gather", "Gather {count: 1} × {item} (any forageable when omitted): the nearest usable one within {radius: 40} m, walk up, Use, check what was added; " +
                                      "repeat until the count is reached or nothing usable is left. Stops on a full backpack. {run: true, maxFailures: 3, stashTool: true, timeout}. " +
                                      "Returns at once; poll GET /gather", request => gather.Start(request));
        router.Add("GET", "/gather", "The gather job: phase, picks (item, quality, inventory, source), skipped objects and why, the current approach, steps", _ => gather.Describe());
        router.Add("POST", "/gather/stop", "Stop the gather job (and its walk)", _ => gather.Stop());

        // ---- garden ----
        router.Add("GET", "/garden", "The garden: beds (water, needed to count as watered, days held, plants, in the garden), plants (stage, progress, harvestable, watered, " +
                                     "days to harvest if watered, produce, walkTo), the watering can (water, capacity, in hand, where the spout lands), water to refill from, " +
                                     "the Seed Bag (in season, no-planting radius), garden events. {spots: true, seed} adds free planting spots per bed by the game's rules", Garden.Describe);
        router.Add("POST", "/garden/water", "Water the dry beds that have plants ({all: true}: every dry bed; {bed}: one, by index or id; {full: true}: to saturation) as a player: " +
                                            "equip the can, stand beside the bed facing it, HOLD Interaction/Use on the virtual pad (a long use) until the bed counts as watered; " +
                                            "refill at the nearest water with a tap of Use when the can runs dry. A job: poll GET /garden/job",
            request => GardenJob.Instance.Start("water", request));
        router.Add("POST", "/garden/refill", "Refill the watering can as a player: walk to the nearest bank where the can sees water ahead, face it, tap Interaction/Use " +
                                             "(the refill animation). A job: poll GET /garden/job", request => GardenJob.Instance.Start("refill", request));
        router.Add("POST", "/garden/harvest", "Harvest ripe plants ({plant}: by name; {count}): walk up, check the highlight, Use (the approach job); reports what was harvested. A job: poll GET /garden/job",
            request => GardenJob.Instance.Start("harvest", request));
        router.Add("POST", "/garden/plant", "Plant {seed} ({count: 1} on free spots of {bed}, or at {x, y, z}) as a player: walk into the garden, open the backpack (pad), " +
                                            "Seed Bag tab, pick the seed (planting mode: state Decorate), aim the decorate ray at each spot (the aim override), tap Decorate/Pick, " +
                                            "then leave decorate mode (hold Decorate/ExitDecorateMode). Refuses with the game's reason (outside the garden, out of season, not on soil, " +
                                            "too close to a plant); {force: true} lets the game show its own refusal. A job: poll GET /garden/job",
            request => GardenJob.Instance.Start("plant", request));
        router.Add("GET", "/garden/job", "The garden job: mode, phase, results (beds watered, refills, harvests, plantings), the spout's measured reach, steps", _ => GardenJob.Instance.Summary());
        router.Add("POST", "/garden/stop", "Stop the garden job (lets go of the pad, stops the walk, clears the aim)", _ => GardenJob.Instance.Stop());

        // ---- decorate mode (planting uses it; furniture too) ----
        router.Add("GET", "/decorate", "Decorate mode: on, mode (Planting, HouseDecoration, SharedMeal), sub-state, whether it can open here, the item in hand (from storage or moved, " +
                                       "type, position, rotation), the rotation snap, the decorate ray's best hit and the touched item, the game's verdict on the placement (valid, reason key " +
                                       "and text), the storage screen (page, categories, tabs, cells), what storage holds ({storage: true}; {meals: true} adds meals), placed items within " +
                                       "{radius: 12} m ({limit: 25}: name, position, rotation, type, locked), quest steps that count placements, the aim override, and placed / refused / " +
                                       "stashed / canceled events", Decorate.Describe);
        router.Add("POST", "/decorate/enter", "Enter decorate mode as a player: hold Select (Interaction/GamePadOpenDecorationMode) past the game's long press (a tap opens the map), " +
                                              "then get past its first-time tutorials. Refuses with the reason (not in the homestead or a shared-meal venue: CanEnterDecor; the " +
                                              "first-time tales not done: IsFTUEComplete; busy). A job: poll GET /decorate/job", request => DecorateJob.Instance.Start("enter", request));
        router.Add("POST", "/decorate/place", "Place {item} from storage at {x, y, z} (y: the floor under x, z) with {rotation} (world yaw) or {rotateBy}: enters decorate mode, opens " +
                                              "storage (pad Y), picks the category ({category}: furniture, decorations, meals, garden; default the item's) and tab, picks the cell (A), " +
                                              "aims the ray (the aim override, {from: above | camera | player}, {height}), turns it with the triggers, taps Pick, and reports the game's " +
                                              "verdict (placed, or its reason). A spot the game marks invalid is not tried ({force: true} presses Pick anyway); the item then goes back " +
                                              "with Cancel. The next item of a kind the game takes out after a placement is put back. {leave: true} leaves decorate mode. A job: poll GET /decorate/job",
            request => DecorateJob.Instance.Start("place", request));
        router.Add("POST", "/decorate/move", "Move a placed {item} (nearest to {nearX, nearZ} or the player) to {x, y, z} with {rotation} / {rotateBy}: aims the ray at it until the " +
                                             "game touches it, Pick (picks it up), aims at the new spot, turns it, Pick. Without x, z it stays put and only turns. A refused spot " +
                                             "puts it back where it was (Cancel). A job: poll GET /decorate/job", request => DecorateJob.Instance.Start("move", request));
        router.Add("POST", "/decorate/stash", "Stash a placed {item} (nearest to {nearX, nearZ} or the player), or the one in hand: aims the ray at it and holds Decorate/Stash " +
                                              "(dpad down) for the game's stash time; {all: true} answers yes when it holds other items. A job: poll GET /decorate/job",
            request => DecorateJob.Instance.Start("stash", request));
        router.Add("POST", "/decorate/rotate", "Turn the item in hand to {rotation} (world yaw, degrees) or by {rotateBy} with the triggers (Decorate/GamepadRotateLeft/Right), " +
                                               "watching it and letting go when it is there (the game's snap step applies). A job: poll GET /decorate/job",
            request => DecorateJob.Instance.Start("rotate", request));
        router.Add("POST", "/decorate/cancel", "Cancel the move of the item in hand (tap Decorate/Cancel, pad B): from storage it goes back to storage, a placed item back where it was. " +
                                               "A job: poll GET /decorate/job", request => DecorateJob.Instance.Start("cancel", request));
        router.Add("GET", "/decorate/job", "The decorate job: mode, phase, outcome or error, results (placements with the game's verdict, stashes), storage before and after, steps",
            _ => DecorateJob.Instance.Summary());
        router.Add("POST", "/decorate/stop", "Stop the decorate job (lets go of the pad, clears the aim)", _ => DecorateJob.Instance.Stop());
        router.Add("POST", "/decorate/aim", "Aim the decorate ray at a point: {x, y, z} (y: the ground there when omitted), {from: above (default: straight down from {height: 1.5} m) | camera | player | origin {ox, oy, oz}}; " +
                                            "{clear: true} gives the aim back to the game. A Harmony prefix on DecorateInput.Touching.FireDumbRaycast; the hits go through the game's own filter. " +
                                            "Cleared when decorate mode ends. Answers after {frames: 3} with the hit and the game's verdict",
            (request, respond) => mainThread.Run(Decorate.Aim(request, respond)));
        router.Add("POST", "/decorate/pick", "Tap Decorate/Pick on the virtual pad (places on the press in GamePad mode) and report what the game did: placed, or refused with its reason",
            (request, respond) => mainThread.Run(Decorate.Pick(request, respond)));
        router.Add("POST", "/decorate/leave", "Leave decorate mode: hold Decorate/ExitDecorateMode past the game's long-press time; the state's own switch if that does not do it",
            (request, respond) => mainThread.Run(Decorate.Leave(request, respond)));

        // ---- shared meals ----
        router.Add("GET", "/shared-meal", "Shared meals: the queued meal (venue, date, today, guests, meals needed and at hand), the phase of a meal in progress (settingTable, " +
                                          "cutscene, results) with its guests (cravings, the dish nearest each, the game's predicted satisfaction), the dishes on the table (nearest " +
                                          "seat), the venue (bell ready, seats with chair and plate positions and who sits there), the unlocked venues, the meals at hand, the " +
                                          "guests the letter desk would list ({guests: false} leaves them out; can invite, craving known, quest guest), the last results " +
                                          "(satisfaction, XP, friendship) and the meal events", SharedMeals.Describe);
        router.Add("POST", "/shared-meal/invite", "Invite guests as a player: walk to the letter desk, Use, its shared-meal button, the {venue} (pad down/up, A; default the " +
                                                  "first), the {guests} (names or ids, exactly the venue's seats; default the quest's guests: A on each cell), continue (Start), " +
                                                  "and the letter's confirm: the game queues the meal for tomorrow (QueueSharedMealForTomorrow). Then closes the desk. " +
                                                  "A job: poll GET /shared-meal/job", request => SharedMealJob.Instance.Start("invite", request));
        router.Add("POST", "/shared-meal/start", "On the meal's day: walk to the venue's bell, Use, and confirm the start prompt (refused with the game's reason when the meals " +
                                                 "at hand are fewer than the guests; {confirm: false} leaves the prompt open); waits for the guests to sit and the table-setting " +
                                                 "decorate mode. A job: poll GET /shared-meal/job", request => SharedMealJob.Instance.Start("start", request));
        router.Add("POST", "/shared-meal/place", "Set the table: for each guest without a dish, take a meal out of storage (pad Y, the Meals category, the cell), aim the " +
                                                 "decorate ray at the guest's plate (the aim override), Pick, and report the game's verdict and the seat it lands nearest. " +
                                                 "{dishes: [names in guest order]}; by default each guest's best dish by the game's own prediction (craving, loved, liked), " +
                                                 "then quality. A job: poll GET /shared-meal/job", request => SharedMealJob.Instance.Start("place", request));
        router.Add("POST", "/shared-meal/eat", "Start the meal (pad Select, SharedMeals/Start Meal, once every guest has a dish), get through the cutscene (skipped the " +
                                               "player's way once it plays: hold A; {skip: false} watches it), and the results screen (A, then Continue): reports each " +
                                               "guest's dish, satisfaction and friendship XP. A job: poll GET /shared-meal/job", request => SharedMealJob.Instance.Start("eat", request));
        router.Add("POST", "/shared-meal/run", "The meal's day in one job: start (the bell), place (one dish per guest), eat (cutscene, results); takes the options of each. " +
                                               "A job: poll GET /shared-meal/job", request => SharedMealJob.Instance.Start("run", request));
        router.Add("GET", "/shared-meal/job", "The shared-meal job: mode, phase, outcome or error, results (invitation, seats, dishes placed with the game's verdict, the meal's results), steps",
            _ => SharedMealJob.Instance.Summary());
        router.Add("POST", "/shared-meal/stop", "Stop the shared-meal job (lets go of the pad, stops the walk, clears the aim)", _ => SharedMealJob.Instance.Stop());
        router.Add("POST", "/debug/shared-meal", "TEST AID (changes the save): {simulate: true} eats the queued meal without playing it (SharedMealManager.SimulateQueuedSharedMeal: " +
                                                 "the backpack's meals handed round, XP added, no letters or new cravings; the quests' own skip uses it); {today: true} moves the " +
                                                 "queued meal to today (QueueSharedMeal with today's date) so the bell rings now", DebugSharedMeal);

        // ---- shops ----
        router.Add("GET", "/shop", "Shops: the open shop screen (shop, owner, page Buying/Selling, money, each cell with price or sale value, affordable, the transaction modal), " +
                                   "the shops in the loaded world with who works them now, trades seen (bought / sold, money before and after)", Shops.Describe);
        router.Add("POST", "/shop/open", "Walk up to a shopkeeper at work ({npc}: name or shop; default the nearest), talk (Use), continue to the shop choice and pick it " +
                                         "({page: buy | sell}); done when state BuySell is on. A job: poll GET /shop/job", request => ShopJob.Instance.Start(request));
        router.Add("GET", "/shop/job", "The shop-open job: phase, steps, the approach", _ => ShopJob.Instance.Summary());
        router.Add("POST", "/shop/stop", "Stop the shop-open job", _ => ShopJob.Instance.Stop());
        router.Add("POST", "/shop/page", "Switch the open shop to {page: buy | sell}: a tap of BuySellUI/EnterBuyMode or EnterSellMode on the pad (they fire on release)",
            (request, respond) => mainThread.Run(Shops.Page(request, respond)));
        router.Add("POST", "/shop/trade", "On the open shop: {item, count: 1 | \"max\", mode: buy | sell, quality, confirm: true}. Switches the page, picks the cell (EventSystem select, " +
                                          "PickSlot: the transaction modal opens at 1), sets the quantity with the modal's own increment / max, presses its confirm button " +
                                          "(BuyUIPanel.CompletePurchase / SellUIPanel.CompleteSale). Reports money before and after, the trade and inventory changes. " +
                                          "A purchase another game decides (the Multiplayer mod's client) waits up to {wait: 3} s for the coins to move (pending)",
            (request, respond) => mainThread.Run(Shops.Trade(request, respond)));
        router.Add("POST", "/shop/close", "Close the shop: BuySellUI/Close on the pad (cancels an open transaction first), else the screen's own close",
            (request, respond) => mainThread.Run(Shops.Close(request, respond)));

        // ---- storage, full backpack, rewards ----
        router.Add("GET", "/storage", "The open storage screen (pantry, trough: side, category, backpack and storage stacks, capacities, the quantity picker) and the storage " +
                                      "furniture loaded nearby", Storage.Describe);
        router.Add("POST", "/storage/open", "Walk up to the nearest storage furniture ({name}: object or inventory name, e.g. Pantry) and press Use; the game enters state Pantry. " +
                                            "Returns at once; poll GET /player/approach, then GET /storage", Storage.Open);
        router.Add("POST", "/storage/move", "Move {item} ({count: 1 | \"all\"}, {quality}) {to: storage | backpack} on the open storage screen with its own handlers: select the " +
                                            "cell, pick it, answer the quantity picker. Storage categories are cycled to find the item. {direct: true}: InventoryManager.Transfer " +
                                            "instead, no screen needed ({inventory: Pantry})", (request, respond) => mainThread.Run(Storage.Move(request, respond)));
        router.Add("POST", "/storage/trash", "Throw away {item} ({count: 1 | \"all\"}, {quality}) {from: storage | backpack} on the open storage screen with its own trash: " +
                                             "select the cell, press Trash, answer the quantity picker. Needs the first-steps quests done (the game hides Trash before). " +
                                             "{wait: 3}: seconds to wait for a throw another game must confirm (Multiplayer)",
            (request, respond) => mainThread.Run(Storage.Trash(request, respond)));
        router.Add("POST", "/storage/close", "Close the storage screen (the screen's own Close)", (request, respond) => mainThread.Run(Storage.Close(request, respond)));
        router.Add("GET", "/backpack/choose", "Which item screen is open: a reward that does not fit (RewardItemTrashing: stacks to throw away), a reward choice (ItemChoice), " +
                                              "or the fishing backpack swap; what it wants and its cells", _ => ItemChoices.Describe());
        router.Add("POST", "/backpack/choose", "Answer the open item screen: pick {items: [names]} or {item} (through the EventSystem and PickSlot), then press its confirm " +
                                               "({confirm: true}). On a full fishing catch card it presses Keep first and swaps the named stack for the fish. {cancel: true} " +
                                               "cancels a trashing (the reward stays unclaimed) or goes back from the swap",
            (request, respond) => mainThread.Run(ItemChoices.Choose(request, respond)));
        router.Add("GET", "/rewards", "Unclaimed rewards (RewardsManager): giver, items and the inventory each goes to, whether they fit, stacks to throw away", _ => Rewards.Describe());
        router.Add("POST", "/rewards/queue", "TEST AID: queue a copy of {reward} for {giver} (RewardsManager.QueueReward, as quests do); the NPC's dialogue then offers it " +
                                             "through their reward dialogue. {choice: true} makes this copy a choice of item (session only: no reward in the game's data offers one), so its reward dialogue opens the ItemChoice screen. Changes the save", Rewards.Queue);

        // ---- cooking ----
        CookJob cook = CookJob.Instance;
        router.Add("GET", "/cooking", "Cooking: sub-state (RecipeSelect, IngredientSelect, PrepAndCook, CookingResult, CookingProficiency), the recipe and its ideal texture, " +
                                      "ingredient slots, the station and its minigame (kind, progress, taps/circles/shakes/hold), the meal texture, the result, the last meals made, " +
                                      "and (when not cooking, or {stations: true}) the cooking stations loaded nearby", Cooking.Describe);
        router.Add("POST", "/cooking/cook", "Cook a whole meal as a job: walk to the nearest station and Use it if not cooking, pick {recipe}, fill the ingredient slots ({ingredients: [names in slot order]}, " +
                                            "else the best quality offered), confirm, then for each step pick a station ({stations: [preferred types, e.g. Fry, Stir]}, else the game's default) and " +
                                            "a seasoning ({seasoning: [names]}, else the first offered), play each minigame on the virtual gamepad ({play: {stopAt, tapInterval, stirSpeed, shakeInterval}}), " +
                                            "store the meal ({store: backpack|pantry}) and {close: true} the screen. Returns at once; poll GET /cooking/job", cook.StartCook);
        router.Add("GET", "/cooking/job", "The cook job: phase, steps taken with times, the result or error", _ => cook.Describe());
        router.Add("POST", "/cooking/cook/stop", "Stop the cook job and release the virtual gamepad", _ => cook.Stop());
        router.Add("POST", "/cooking/play", "Play the current station's minigame on the virtual gamepad until its step completes (waits for it to start): tap (CookingUI/Select), hold, " +
                                            "stir (StirGamepad stick circles), shake (stick flicks), instant (waits). {stopAt: 0..1} exits early (ExitStageNow) at that progress; " +
                                            "{timeout: 25, tapInterval: 0.12, stirSpeed: 720 deg/s, shakeInterval: 0.1}", (request, respond) => mainThread.Run(cook.PlayRoute(request, respond)));
        router.Add("POST", "/cooking/confirm", "On the ingredient screen with every slot filled: press the confirmation (cook) button", Cooking.Confirm);
        router.Add("POST", "/cooking/store", "On the result screen: store the meal {to: backpack (default) | pantry}", Cooking.Store);
        router.Add("POST", "/cooking/stations/unlock", "TEST AID (changes the save; same as POST /debug/unlock {category: station}): unlock a cooking station {type: Stir|Mix|Pickle|Grind|...} with the game's debug unlock (UnlockManager.NotifyUnlockRequest " +
                                                       "with the station's unlock key; {prompt: true} shows the unlock prompt). Changes the save: back up first", Cooking.UnlockStation);
        router.Add("POST", "/cooking/close","On the recipe screen: press Close (CookingUI/Close on the virtual gamepad) and wait until cooking ends",
            (request, respond) => mainThread.Run(Cooking.Close(request, respond)));

        // ---- time, sleep, the day cycle ----
        SleepJob sleep = SleepJob.Instance;
        router.Add("GET", "/time", "The game clock: date and time, day period (Dawn..Night) and their hours, season, weather, whether time runs and how fast; the player's sleepiness " +
                                   "(Normal, Drowsy from 9 PM, FallingAsleep, PassedOut at midnight; time until each; pass-out mails), the day transition running (sequence, sub-state), " +
                                   "the last transitions with each sub-state's time, and the beds (DayTransitionTrigger) loaded nearby with the periods they work in. {limit: 10} beds", Clock.Describe);
        router.Add("POST", "/sleep", "Sleep as a job: walk to the nearest loaded bed ({bed}: name or path) and press Use, confirm 'sleep until morning' ({confirm: false} stops there), " +
                                     "wait through the night's sub-states, press Continue on the day summary, and wait until the player can move on the new day (the game autosaves). " +
                                     "Refused (409) when the bed does not work in the current day period, unless {force}. If a day transition is already running (passing out) it follows that one. " +
                                     "{run: true, timeout: 240}. Returns at once; poll GET /sleep", sleep.Start);
        router.Add("GET", "/sleep", "The sleep job: phase (the sub-state it is in), steps with times, the result (dates before and after, sub-states, the day summary's text, the autosave written)", _ => sleep.Describe());
        router.Add("POST", "/sleep/stop", "Stop the sleep job (the game's night carries on)", _ => sleep.Stop());
        router.Add("POST", "/time/set", "TEST AID (changes the save): set the time of day without sleeping, {hour: 0-23, minute} or {addMinutes | addHours}, on the same date " +
                                        "(DateTimeManager.OverrideTimeWithoutSleepSequence, as the debug panel does). Crossing midnight is refused: use /time/next-day", Clock.Set);
        router.Add("POST", "/time/next-day", "TEST AID (changes the save): skip to another day without a bed: the game's debug day transition (DoDayTransition('Debug')) to {days: 1} " +
                                             "later, or to the next {season} (and {day}: 1-14) up to a year ahead, at {hour, minute} (default: dawn). It plays the night cutscene and day summary and autosaves, like a night in bed; the sleep job " +
                                             "follows it and presses Continue. {teleport: false} (true: wake at the home bed's spot). Poll GET /sleep", Clock.NextDay);
        router.Add("POST", "/time/speed", "TEST AID (this session only): {realSecondsPerGameHour} (game default 45; lasts until the world reloads) and {pause: true|false} (DateTimeManager.OverrideEnableTiming)", Clock.Speed);

        // ---- test aids (debug): GET /debug lists them all ----
        StorySkipJob skipTo = StorySkipJob.Instance;
        router.Add("GET", "/debug", "Every test aid (debug shortcut) with its route, bridge tool and what it changes; " + DebugAids.SaveWarning, _ => DebugAids.Catalogue(router));
        router.Add("GET", "/debug/items", "Search the game's item types by {name} (localised name or id; exact first), {kind: recipe|seed|tool}, {limit: 40}: id, kind, default inventory, stack size", DebugAids.ListItems);
        router.Add("POST", "/debug/items/give", "TEST AID (changes the save): create {count: 1} x {item} (name or id) with {quality: 1-5} and {flavour} into {inventory} (default: the item's own, " +
                                                "e.g. Backpack, Tools, Storage; recipes and seeds always go to theirs): ItemManager.CreateItem + Inventory.Add, as InventoryDebugPanel. Items that do not fit are not added", DebugAids.Give);
        router.Add("POST", "/debug/items/remove", "TEST AID (changes the save): destroy {count: 1 | \"all\"} x {item} ({quality}) from {inventory}, or from every inventory that holds it (Backpack first)", DebugAids.Remove);
        router.Add("POST", "/debug/money", "TEST AID (changes the save): {set: amount} or {add: amount} (negative subtracts): InventoryManager.AddCurrency / SubtractCurrency", DebugAids.Money);
        router.Add("GET", "/debug/unlocks", "Every unlock the game knows by {category: tool|station|recipe|room|garden|sharedMeal|map|object|reward}, {name} filter, {locked: true|false}, {limit: 200}; " +
                                            "per-category counts", DebugAids.ListUnlocks);
        router.Add("POST", "/debug/unlock", "TEST AID (changes the save): unlock by {key} or {name} ({category} narrows it), or a whole {category, all: true}. Tools (watering can and upgrades), kitchen stations, " +
                                            "recipes (the recipe item), home rooms, garden areas, shared-meal places, map places, chickens and other unlockables; {prompt: true} shows the game's unlock prompt", DebugAids.DoUnlock);
        router.Add("POST", "/debug/season", "TEST AID (this session only, not saved): override the season {season: Spring|Summer|Autumn|Winter} without changing the date " +
                                            "(DateTimeManager.SetSeasonOverride, as DateTimeDebugPanel); {off: true} removes it", DebugAids.Season);
        router.Add("POST", "/debug/weather", "TEST AID (this session only, not saved): override the weather {weather: Dry|Rainy|Snowy} (SetWeatherConditionOverride); {off: true} removes it", DebugAids.Weather);
        router.Add("GET", "/debug/progress", "Friendship with every NPC (level, XP, met), fellowship ('Become a Local': act, village points, each act's gate), club levels and XP. {name} filters NPCs", DebugAids.Progress);
        router.Add("POST", "/debug/relationship", "TEST AID (changes the save): set {npc}'s (key such as Old_Noakes, or name; or {all: true}) friendship {level} or {xp}, or {addXp}; {met: true} marks them met " +
                                                  "(RelationshipData.SetLevel / SetXp, as RelationshipDebugPanel). {prompt: true} shows the game's prompts", DebugAids.SetRelationship);
        router.Add("POST", "/debug/fellowship", "TEST AID (changes the save): set {villagePoints} or {add} village points ('Become a Local'; RelationshipManager.SetVillagePoints / AddVillagePoints)", DebugAids.Fellowship);
        router.Add("POST", "/debug/club", "TEST AID (changes the save): set a {club: fishing|cooking|gardening|foraging}'s {level} or {xp}, or {addXp} (LevelingHandler, as ClubDebugPanel)", DebugAids.SetClub);
        router.Add("POST", "/debug/garden", "TEST AID (changes the save): {water: true} waters every plant (WaterAllPlantsToSaturation), {beds: true} every garden bed, {grow: days} grows every planted plant " +
                                            "(GrowOneDay), as GardeningDebugPanel; lists the plants", DebugAids.Garden);
        router.Add("GET", "/debug/handins", "Where the story asks for items in dialogue: every Articy cost hand-in, gifting and trading node with its cost (items, category, count, quality, season), " +
                                             "the NPC, its tale and path; and every NPC's trade list (reward, costs, friendship levels). {kind: cost|gift|trade, name, limit: 100}", HandIns.List);
        router.Add("GET", "/debug/rewards", "The rewards database: each reward's items, whether it offers a choice of item, unlocks, and what it gives besides (friendship XP with its giver, village points, coins, club XP). {choice: true} for the choice rewards, {friendship: true} for those giving friendship XP, {name}, {limit: 60}", HandIns.Rewards);
        router.Add("GET", "/debug/story", "The main story's acts and primary tales in flow order (Articy), with each one's state (Idle, Active, Complete). {all: true} adds secondary and relationship tales, " +
                                          "discoveries and moments; {type}, {name}, {limit: 200}", StoryMap.Describe);
        router.Add("POST", "/debug/story/skip-to", "TEST AID (changes the save): skip forward until {quest} (a tale's name or technical name from GET /debug/story, or a quest node) is active: skips the tracked " +
                                                   "step with QuestManager.SkipQuest, waits for the quests to move, repeats; presses through tutorials, closes the tool wheel and continues dialogue (first choice; " +
                                                   "{dialogue: stop} stops at choices); a reward that does not fit the backpack is cancelled (it stays unclaimed; {backpackFull: stop} stops there). {maxSkips: 40, stepTimeout: 20, timeout: 600}. Returns at once; poll GET /debug/story/skip-to", request => skipTo.Begin(request));
        router.Add("GET", "/debug/story/skip-to", "The skip-to job: phase, target and its state, each skip (what, quest, time), presses, the tracked step, steps", _ => skipTo.Describe());
        router.Add("POST", "/debug/story/skip-to/stop", "Stop the skip-to job (skips already queued still run)", _ => skipTo.Stop());

        // ---- world ----
        router.Add("GET", "/world/find", "Active objects whose name contains {name}; nearest to the player first. {limit: 20}. {interactable: true}: only objects the player can interact with (Interactable)", Find);
        router.Add("GET", "/world/sample", "Nearest NavMesh point to {x, y, z} within {maxDistance: 10}", Sample);
        router.Add("GET", "/world/streaming", "The streamed world (StreamingManager.m_Scenes): every streaming scene with its path, loader state, loaded or not (and whether Unity " +
                                              "lists it, as /state `scenes`), the streaming zones' LoadCount, grid tile, whether it holds world state, its live item counts " +
                                              "while loaded, and its buffer (the state written at its last unload or save): size, items, item ID slots. Totals, and the " +
                                              "scenes the streaming manager and Unity disagree on. {name} filters, {loaded: true|false}, {world: true} only scenes with a " +
                                              "LoadCount, {hash: true} adds a hash of each buffer, {limit: 500}", Streaming.Describe);
        router.Add("GET", "/areas/detector-watch", "Repeated entries of a visitor into a trigger area detector it is already inside (the game's 'Multiple detector " +
                                                   "entries attempted'), each with the detector, area, visitor, both sides' colliders and the pair's last events. " +
                                                   "{clear: true} empties the list after answering", AreaWatch.Describe);

        // ---- capture / process ----
        router.Add("GET", "/screenshot", "The rendered frame as an image. {maxWidth: 1280, format: jpg|png, quality: 75}",
            (request, respond) => mainThread.Run(Screenshot.Capture(request, respond)));
        router.Add("POST", "/game/quit", "Quit the game", (_, respond) =>
        {
            respond(HttpResponse.Json(new { quitting = true }));
            mainThread.Run(QuitNextFrame());
        });
    }

    private static object Proceed()
    {
        bool wasReady = yapmTotsInitialFlow.IsReady();
        yapmTotsInitialFlow.Proceed();
        return new
        {
            wasReady,
            canProceed = yapmTotsInitialFlow.CanProceed(),
            busy = yapmTotsInitialFlow.IsBusy(),
            note = wasReady ? "proceeding" : "the 'press any key' screen was not ready (not shown, busy, or already dismissed)",
        };
    }

    private static object Continue()
    {
        RequireFrontEnd();
        FrontEndMainMenuPage page = MainMenu() ?? throw new ApiException(409, "no main menu page found");
        if (!page.HasSaveGame())
        {
            throw new ApiException(409, "there is no save to continue");
        }

        page.OnContinue();
        return new { started = true, note = "poll /state until systemState is InWorld" };
    }

    private static object Load(HttpRequest request)
    {
        RequireFrontEnd();
        List<SaveGameManager.ISaveFile> files = SaveGameManager.Instance.FileSystem.GetFiles();

        SaveGameManager.ISaveFile file;
        if (request.Has("index"))
        {
            int index = request.Int("index", -1);
            file = index >= 0 && index < files.Count ? files[index] : null;
        }
        else
        {
            string name = request.Str("name") ?? throw new ApiException(400, "give {name} or {index}");
            file = files.FirstOrDefault(f => f != null && string.Equals(f.DisplayName, name, StringComparison.OrdinalIgnoreCase));
        }

        if (file == null)
        {
            throw new ApiException(404, "no such save; see /saves");
        }

        SaveGameManager.Instance.LoadGame(file, reloadWorld: true);
        Singleton<TotsSystemGameStates>.Instance.LoadWorld();
        return new { started = true, save = file.DisplayName, note = "poll /state until systemState is InWorld" };
    }

    private static void RequireFrontEnd()
    {
        if (!Singleton<TotsSystemGameStates>.TryGetInstance(out TotsSystemGameStates states) || states.Current != TotsSystemGameStates.RunningState.FrontEnd)
        {
            throw new ApiException(409, $"not in the front end (state: {State.SystemState()})");
        }

        if (!SaveGameManager.Exists || !SaveGameManager.Instance.IsIdle)
        {
            throw new ApiException(409, "the save manager is busy");
        }
    }

    internal static FrontEndMainMenuPage MainMenu()
    {
        FrontEndMainMenuPage[] pages = Object.FindObjectsOfType<FrontEndMainMenuPage>();
        return pages.Where(p => p.IsMainMenu()).OrderByDescending(p => p.isActiveAndEnabled).FirstOrDefault();
    }

    // ---- UI ----

    internal static string Label(Button button)
    {
        if (button == null)
        {
            return "(gone)"; // destroyed: its screen closed (the press closed it, or an answer over the network did)
        }

        TMP_Text tmp = button.GetComponentInChildren<TMP_Text>();
        if (tmp != null && !string.IsNullOrWhiteSpace(tmp.text))
        {
            return tmp.text.Trim();
        }

        Text text = button.GetComponentInChildren<Text>();
        return text != null ? text.text.Trim() : "";
    }

    internal static object Buttons()
    {
        return Object.FindObjectsOfType<Button>()
            .Where(b => b.isActiveAndEnabled)
            .Select(b => new { label = Label(b), interactable = b.IsInteractable(), path = Json.Path(b.transform) })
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

    // ---- player ----

    private static Vector3 Point(HttpRequest request) => new Vector3(request.Float("x"), request.Float("y"), request.Float("z"));

    private static object Warp(HttpRequest request)
    {
        if (!PlayerManager.TryGetActivePlayer(out Player player) || !Singleton<PlayerManager>.TryGetInstance(out PlayerManager manager))
        {
            throw new ApiException(409, "no active player: load a world first");
        }

        Autopilot.Instance.Stop("warped");
        if (request.Has("place"))
        {
            // QuestDebugPanel.TeleportPlayerButtonPressed: a NavMesh point by the place, facing it
            Target place = Targets.Place(request.Str("place"));
            Vector3 to = NavMeshUtils.GetTeleportToPosition(place.Transform, player.PlayerHub.Collider.height * 0.5f);
            Vector3 look = place.Transform.position - to;
            look.y = 0f;
            manager.WarpActivePlayer(new Location(to, look.sqrMagnitude > 0.01f ? Quaternion.LookRotation(look, Vector3.up) : player.transform.rotation));
            return new
            {
                warping = true,
                place = place.Name,
                to = Json.V(to),
                placePosition = Json.V(place.Transform.position),
                note = "the warp finishes once the scenes there have streamed in; poll /player",
            };
        }

        Quaternion rotation = request.Has("rotationY") ? Quaternion.Euler(0f, request.Float("rotationY"), 0f) : player.transform.rotation;
        manager.WarpActivePlayer(new Location(Point(request), rotation));
        return new { warping = true, note = "the warp finishes once the scenes there have streamed in; poll /player" };
    }

    private static object Walk(HttpRequest request)
    {
        Autopilot.Instance.WalkTo(
            Point(request),
            request.Float("tolerance", 0.5f),
            request.Bool("run", false),
            request.Float("timeout", 60f),
            request.Float("stuckSeconds", 5f),
            request.Bool("far", false));
        return Autopilot.Instance.Describe();
    }

    private static object Move(HttpRequest request)
    {
        Autopilot.Instance.MoveDirection(new Vector2(request.Float("x"), request.Float("z")), request.Float("seconds", 1f), request.Bool("run", false));
        return Autopilot.Instance.Describe();
    }

    // ---- world ----

    private static object Find(HttpRequest request)
    {
        string name = request.Str("name") ?? throw new ApiException(400, "give {name}");
        int limit = Mathf.Clamp(request.Int("limit", 20), 1, 200);
        Vector3? origin = PlayerManager.TryGetActivePlayer(out Player player) ? player.transform.position : (Vector3?)null;

        IEnumerable<Transform> candidates = request.Bool("interactable", false)
            ? Object.FindObjectsOfType<Interactable>().Where(i => i.isActiveAndEnabled).Select(i => i.transform)
            : Object.FindObjectsOfType<Transform>();
        List<Transform> found = candidates
            .Where(t => t.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
            .ToList();

        return new
        {
            total = found.Count,
            objects = found
                .OrderBy(t => origin.HasValue ? Vector3.Distance(origin.Value, t.position) : 0f)
                .Take(limit)
                .Select(t => new
                {
                    name = t.name,
                    path = Json.Path(t),
                    position = Json.V(t.position),
                    distance = origin.HasValue ? Json.R(Vector3.Distance(origin.Value, t.position)) : (float?)null,
                }),
        };
    }

    private static object Sample(HttpRequest request)
    {
        Vector3 point = Point(request);
        float maxDistance = request.Float("maxDistance", 10f);
        if (!NavMesh.SamplePosition(point, out NavMeshHit hit, maxDistance, NavMesh.AllAreas))
        {
            throw new ApiException(404, $"no NavMesh within {maxDistance}m");
        }

        return new { position = Json.V(hit.position), distance = Json.R(hit.distance) };
    }

    private static IEnumerator QuitNextFrame()
    {
        yield return null;
        Application.Quit();
    }

    /// <summary>POST /debug/shared-meal: test aids for shared meals.</summary>
    private static object DebugSharedMeal(HttpRequest request)
    {
        TotS.SharedMeals.SharedMealManager m = SharedMeals.Manager() ?? throw new ApiException(409, "no SharedMealManager: load a world first");
        if (!m.SharedMealQueued || m.QueuedSharedMealLocationConfig == null)
        {
            throw new ApiException(409, "no shared meal is queued (shared_meal_invite)");
        }

        if (request.Bool("today", false))
        {
            TotS.SharedMealLocationConfig venue = m.QueuedSharedMealLocationConfig;
            TotS.Character.NPCCharacter.NPCConfig[] guests = m.QueuedSharedMealAttendees;
            m.SharedMealQueued = false;
            m.QueueSharedMeal(guests, venue, Singleton<TotS.DateTime.DateTimeManager>.Instance.CurrentDateTime.Date, Guid.NewGuid(), receiveLetters: true);
            return new { movedToToday = m.SharedMealQueued, queued = SharedMeals.Describe(new HttpRequest { Body = "{\"guests\": false}" }) };
        }

        if (request.Bool("simulate", false))
        {
            bool? done = null;
            m.SimulateQueuedSharedMeal(ok => done = ok);
            if (done == null && m.Controller != null)
            {
                m.SimulateQueuedSharedMeal(ok => done = ok);
            }

            return new { simulated = done, note = done == null ? "the venue is not loaded, or the first call only set it up: call again near the venue" : null, lastResults = SharedMealWatch.LastResults };
        }

        throw new ApiException(400, "give {simulate: true} or {today: true}");
    }
}
