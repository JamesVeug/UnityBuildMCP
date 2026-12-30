using System.Text.Json.Nodes;

namespace UnityMcp.Bridge;

/// <summary>The MCP tools: thin wrappers over Inscryption_Control's routes, most of which then wait for the game's next decision.</summary>
public sealed partial class Tools
{
    public Tools(Game game)
    {
        m_Game = game;
        Mods = new ModTools(game);

        Prop instanceProp = new("instance", "integer", "Which copy of the game: 1 (port 8795), 2 (8796, with a save of its own), and so on. Default: the selected instance.");
        Prop rulesProp = new("rules", "boolean", "Add the rulebook's words for the sigils and items in the state (default false for actions, true for status tools).");

        Prop thoughtProp = new("thought", "string", "Shown on the panel in the game before the move, for whoever watches: what you do, why, and what worries you, in one or two plain sentences (240 letters). " +
                                                    "At key decisions: each path, each event pick, once per battle turn. Leave it out for routine moves.");

        // ---- process ----
        Add("game_launch",
            "Start Inscryption if it is not running, and wait for the Kaycee's Mod menu. It runs from the harness's own BepInEx folder and save (Run\\ in the repository): the player's " +
            "mod manager profile and save file are not touched. Without `plugins` the game runs unmodded.",
            Launch,
            new Prop("plugins", "array", "Plugins of the player's mod manager profile to run with, by folder name or a part of it that fits only one (what they depend on comes along); " +
                                         "[\"all\"] for every one that is switched on in the mod manager. Default: none, vanilla. Takes effect when the game starts."),
            instanceProp,
            new Prop("wait", "boolean", "Wait for the menu (default true)."),
            new Prop("timeout", "number", "Seconds to wait (default 180)."),
            new Prop("window", "string", $"The size of its window (default {Game.DefaultWindow}); \"player\" for the player's own screen settings, which may be full screen. A video needs 1920x1080."),
            new Prop("sound", "boolean", "Let it be heard (default false). Needed for a video, and to test sounds."),
            new Prop("arguments", "string", "Extra command-line arguments for the game."));
        Add("game_plugins", "The plugins in the player's mod manager profile, which game_launch {plugins} can run with.", _ => Task.FromResult(Text(string.Join("\n", m_Game.ProfilePlugins().Select(p => m_Game.IsOff(p) ? $"{p} (off in the mod manager; game_launch can run with it all the same)" : p)))));
        Add("game_quit", "Quit the game: back to the menu, which keeps a run in progress as it was on arrival at the map (a battle or event in progress starts over), then close it. " +
                         "With force, kill it if it has not exited after 20 seconds.",
            async args =>
            {
                JsonObject answer = await Quit(args);
                m_Game.Screen.Restore();
                return answer;
            },
            instanceProp,
            new Prop("force", "boolean", "Kill the process if a clean quit does not work (default false)."));
        Add("game_status", "The instances, and the selected one's state: phase, what the game waits for and the tool for it (`next`), and what is on the table.", Status, instanceProp);
        Add("game_wait", "Wait until the game waits for a decision, and return the state. Actions do this themselves; use it after one that ran out of time.",
            async args => await Next(null, args),
            new Prop("timeout", "number", "Seconds (default 60)."),
            rulesProp);
        Add("game_speed", "How fast the game runs: 1 is normal (the default), up to 10 for animations that pass quickly. Stays until changed or the game closes.",
            args => Post("/speed", Pick(args, "speed")),
            new Prop("speed", "number", "0.1 to 10.", true));
        Add("game_select_instance", "Point later calls at another copy of the game.", SelectInstance,
            new Prop("instance", "integer", "Instance number."),
            new Prop("port", "integer", "Or the control server's port."));
        Add("read_log", "Tail of an instance's BepInEx log.", ReadLog,
            instanceProp,
            new Prop("lines", "integer", "How many lines (default 80)."),
            new Prop("filter", "string", "Only lines containing this text (case-insensitive)."));

        // ---- menu ----
        Add("menu_open", "Go to the Kaycee's Mod menu from wherever the game is. A run in progress is kept as it was on arrival at the map.", args => Act("/menu/open", args));
        Add("menu_click", "Click an option of the menu's screen, by its label as menu.options lists it: stats, unlocks, the screens after a run ends. Runs start with run_start.",
            args => Act("/menu/click", args, "option"),
            new Prop("option", "string", "The label, or its number in the list.", true));
        Add("menu_unlock_all", "Unlock every starter deck, challenge, card and item of Kaycee's Mod in the harness's save (it is not undone). Only when the user asks: by default they unlock by playing.",
            args => Act("/menu/unlock_all", args));

        // ---- run ----
        Add("run_options", "What a run can start with: the starter decks with their cards, the challenges with their points, and the challenge level.", _ => Get("/menu/options"));
        Add("run_start",
            "Start a Kaycee's Mod run from the menu. The starter deck and challenges are yours to pick unless the user named them. Say why with deck_thought and challenges_thought, for whoever watches. " +
            "With a run in progress it refuses unless on_existing says what to do: ask the user.",
            args => Act("/run/start", args, "deck", "deck_thought", "challenges", "challenges_thought", "on_existing", "seed"),
            new Prop("deck", "string", "Starter deck's name (run_options). Default: the first."),
            new Prop("deck_thought", "string", "Shown on the panel in the game while the deck is picked: why this one, in one or two plain sentences (240 letters)."),
            new Prop("challenges", "array", "Challenges to turn on, by name; one that exists twice may be named twice. Default: none."),
            new Prop("challenges_thought", "string", "Shown while the challenges are picked: why these, or why none, and which one worries you (240 letters)."),
            new Prop("on_existing", "string", "With a run in progress: refuse (default), continue it, or abandon it (it counts as a loss).", false, ["refuse", "continue", "abandon"]),
            new Prop("seed", "integer", "TEST AID: the run's seed, for the same map and offers again on the same save."));
        Add("run_continue", "Continue the run in progress from the menu.", args => Act("/run/continue", args));
        Add("run_status", "The run in full: region, candles, teeth, every card in the deck, items, boons, totem, challenges, with the rulebook's words.", async _ => Compact(await m_Game.Json("GET", "/run")));
        Add("rulebook", "The rulebook: without a name the list of its sigils, items and boons; with one, what it says.", args => Get("/rulebook", Pick(args, "name")),
            new Prop("name", "string", "A sigil, item or boon, or a part of its name."));
        Add("dialogue", "The last lines that were said. The game does not show them, so nothing waits for them.", args => Get("/dialogue", Pick(args, "count")),
            new Prop("count", "integer", "How many (default 20)."));

        Add("commentary", "The panel in the game that tells whoever watches what you plan and think (\"Thinking...\" appears by itself while the game waits for you). Set the plan once a run has started (a new run empties the panel) and when it changes; " +
                          "say here what belongs to no move: how a battle went, the run's result. For a move, use its own `thought`. Without arguments: what is on the panel.",
            args => Post("/commentary", Pick(args, "thought", "plan", "pause")),
            new Prop("plan", "string", "Stays on top until replaced: what you build towards and what comes next, up to 300 letters in 6 lines. Empty takes it away."),
            new Prop("thought", "string", "Goes below the plan, under the earlier ones: one or two plain sentences (240 letters)."),
            new Prop("pause", "number", "Seconds a move waits at most for a new comment to be read, 0 to 10; a short one takes less. Stays until the game closes (default 0: no move waits)."));

        // ---- map and events ----
        Add("map_go", "On the map: take one of the open paths (map.choices; map.ahead shows what lies further).", args => Act("/map/go", args, "choice", "node"),
            new Prop("choice", "string", "The choice's number, or its kind when only one fits (\"campfire\")."),
            new Prop("node", "integer", "Or the node's id."),
            thoughtProp,
            rulesProp);
        Add("event_choose", "In an event (cards to pick, campfire, stones, trapper, trader, woodcarver, ...): choose one of event.choices. An event takes several: pick from the deck, then confirm.",
            args => Act("/event/choose", args, "choice"),
            new Prop("choice", "string", "The choice's number, or its label or a part that only one has.", true),
            thoughtProp,
            rulesProp);

        // ---- battle ----
        Add("battle_status", "The battle as the player sees it: scales, bones, energy (with mods that use it), the board by slot (1 to 4 from the left: the opponent's queued card, its card, yours), the hand with what cannot be played and why, " +
                             "piles, a pending choice; with the rulebook's words.", async _ => Compact(await m_Game.Json("GET", "/state?rules=true")));
        Add("battle_draw", "Draw this turn's card: from your deck, or a squirrel from the side pile.", args => Act("/battle/draw", args, "from"),
            new Prop("from", "string", "Which pile.", true, ["deck", "squirrels"]),
            thoughtProp,
            rulesProp);
        Add("battle_play_card", "Play a card from the hand into one of your slots, with the cards to sacrifice when it costs blood. Checked first: nothing is sacrificed for a play that cannot be made.",
            args => Act("/battle/play_card", args, "card", "slot", "sacrifices"),
            new Prop("card", "string", "Its number in the hand, or its name.", true),
            new Prop("slot", "integer", "Your slot, 1 to 4 from the left: empty, or one you sacrifice.", true),
            new Prop("sacrifices", "array", "Slots of the cards to sacrifice, exactly enough for the blood cost.", false, null, "integer"),
            thoughtProp,
            rulesProp);
        Add("battle_use_item", "Use an item in your turn.", args => Act("/battle/use_item", args, "item", "target", "side"),
            new Prop("item", "string", "Its name.", true),
            new Prop("target", "integer", "For one that is aimed (scissors, hook, ...): the slot, 1 to 4. Left out, battle_choose answers afterwards."),
            new Prop("side", "string", "Whose slot, when both can be aimed at.", false, ["yours", "opponent"]),
            thoughtProp,
            rulesProp);
        Add("battle_activate_sigil", "Use an activated sigil of your card in play, in your turn (mods bring them): board[].yours.canActivate lists those that can be used now, cannotActivate says why the others cannot. " +
                                     "Some then ask for a target or for blood: battle_choose.", args => Act("/battle/activate_sigil", args, "slot", "sigil"),
            new Prop("slot", "integer", "The slot of your card, 1 to 4 from the left.", true),
            new Prop("sigil", "string", "The sigil's name. Needed only when the card has more than one to activate."),
            thoughtProp,
            rulesProp);
        Add("battle_end_turn", "Ring the bell: your cards attack, then the opponent plays. Returns at your next decision.", args => Act("/battle/end_turn", args), thoughtProp, rulesProp);
        Add("battle_choose", "Answer a pending choice in battle.choices: a target, a card a sigil lets you search for, a trade in the Trapper's fight.", args => Act("/battle/choose", args, "choice"),
            new Prop("choice", "string", "The choice's number, or its label or a part that only one has.", true),
            thoughtProp,
            rulesProp);
        Add("battle_cancel", "Take back a card, item or sigil that is not final yet (before its sacrifices are made).", args => Act("/battle/cancel", args));
        Add("battle_accept_surrender", "Take the olive branch when the opponent offers to surrender (battle.opponent.offersSurrender): the battle ends as won, without overkill teeth.",
            args => Act("/battle/accept_surrender", args), thoughtProp);

        // ---- test aids ----
        Add("test_give_card", "TEST AID (a cheat): add a card to the deck, or to the hand in your turn of a battle.", args => Act("/test/give_card", args, "card", "to", "sigils"),
            new Prop("card", "string", "Its name, or a mod's internal name.", true),
            new Prop("to", "string", "deck (default) or hand.", false, ["deck", "hand"]),
            new Prop("sigils", "string", "Extra sigils by name, comma-separated."));
        Add("test_give_item", "TEST AID (a cheat): add an item to a free slot.", args => Act("/test/give_item", args, "item"),
            new Prop("item", "string", "Its name.", true));
        Add("test_give_teeth", "TEST AID (a cheat): add teeth (or take them, below 0).", args => Act("/test/give_teeth", args, "teeth"),
            new Prop("teeth", "integer", "How many.", true));
        Add("test_end_battle", "TEST AID (a cheat): in your turn, tip the scales to win or lose and ring the bell. A boss's first candle only ends its first phase.",
            args => Act("/test/end_battle", args, "win"),
            new Prop("win", "boolean", "true (default) wins, false loses."));
        Add("test_event", "TEST AID (a cheat): from the map, play an event, battle or boss that is not on the path; the place on the map stays.", args => Act("/test/event", args, "event", "difficulty"),
            new Prop("event", "string", "Which.", true,
            [
                "card_choice", "card_choice_cost", "card_choice_tribe", "rare_card", "sigil_transfer", "bone_altar", "campfire", "backpack", "woodcarver", "trapper", "trader", "cave_trial", "boulders",
                "mycologists", "goobert", "battle", "totem_battle", "boss_prospector", "boss_angler", "boss_trapper", "boss_leshy", "boss_royal",
            ]),
            new Prop("difficulty", "integer", "For battles: how strong (default: as in this region)."));

        AddCoreTools(keyInput: false);

        // ---- mods' own tools, raw calls ----
        Add("mod_list", "Tools other BepInEx plugins registered with the control plugin.", ModList, instanceProp);
        Add("mod_call", "Call a mod's registered tool.", ModCall,
            new Prop("tool", "string", "Its name from mod_list.", true),
            new Prop("arguments", "object", "Its arguments."),
            instanceProp);
        Add("game_api", "Raw call to the control plugin's HTTP API (GET / lists the routes).", Raw,
            new Prop("method", "string", "GET or POST.", true, ["GET", "POST"]),
            new Prop("path", "string", "The route, e.g. /state.", true),
            new Prop("body", "object", "JSON body."),
            instanceProp);
    }

    // ---- actions ----

    /// <summary>Makes a move, then waits for the next decision: what was done, what was said, the state. Its thought comes first, with time to read it.</summary>
    private async Task<JsonObject> Act(string path, JsonObject args, params string[] keys)
    {
        string? note = await Think(args);
        JsonNode? before = await Wait(0, false, null);
        int lastLine = before?["lastLine"]?.GetValue<int>() ?? 0;
        if (before?["reading"]?.GetValue<double>() is { } reading)
        {
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(reading, 0, 10)));
        }

        JsonNode? done;
        try
        {
            done = await m_Game.Json("POST", path, Pick(args, keys));
        }
        catch (ToolException)
        {
            await WaitsAgain();
            throw;
        }

        return await Next(done, args, lastLine, note ?? done?["commentary"]?.GetValue<string>());
    }

    /// <summary>A move was refused: the game goes back to waiting for one, which the panel and a video's cuts are to know.</summary>
    private async Task WaitsAgain()
    {
        try
        {
            await Wait(1, false, null);
        }
        catch (ToolException)
        {
            // the refusal is what counts
        }
    }

    /// <summary>Puts a move's thought on the panel. Returns what is to be said about that, if anything: a comment never stops a move.</summary>
    private async Task<string?> Think(JsonObject args)
    {
        if (string.IsNullOrWhiteSpace(Str(args, "thought")))
        {
            return null;
        }

        try
        {
            return (await m_Game.Json("POST", "/commentary", Pick(args, "thought")))?["note"]?.GetValue<string>();
        }
        catch (ToolException e)
        {
            return $"the thought was not shown: {e.Message}";
        }
    }

    private Task<JsonNode?> Wait(double seconds, bool rules, int? since) => m_Game.Json("GET",
        $"/wait?timeout={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}&rules={(rules ? "true" : "false")}" + (since != null ? $"&since={since}" : ""));

    private async Task<JsonObject> Next(JsonNode? done, JsonObject args, int? since = null, string? commentary = null)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(Num(args, "timeout", 90));
        bool rules = Bool(args, "rules", false);
        JsonNode? answer;
        while (true)
        {
            double left = Math.Clamp((deadline - DateTime.UtcNow).TotalSeconds, 0, 20);
            answer = await Wait(left, rules, since);
            if (answer?["ready"]?.GetValue<bool>() == true || DateTime.UtcNow >= deadline)
            {
                break;
            }
        }

        JsonObject result = new();
        if (done?["done"] is { } what)
        {
            result["done"] = what.DeepClone();
        }

        if (commentary != null)
        {
            result["commentary"] = commentary;
        }

        if (answer?["said"] is { } said)
        {
            result["said"] = said.DeepClone();
        }

        if (answer?["deckChange"] is { } deckChange)
        {
            result["deckChange"] = deckChange.DeepClone();
        }

        if (answer?["ready"]?.GetValue<bool>() != true)
        {
            result["notReady"] = "the game was still busy when the time ran out: game_wait goes on waiting";
        }

        result["state"] = answer?["state"]?.DeepClone();
        return Compact(result);
    }

    /// <summary>One line: a run is hundreds of these answers.</summary>
    private static readonly System.Text.Json.JsonSerializerOptions s_Compact = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static JsonObject Compact(JsonNode? value) => Text(value?.ToJsonString(s_Compact) ?? "null");

    // ---- launching ----

    private async Task<JsonObject> Launch(JsonObject args)
    {
        int instance = Target(args);
        m_Game.Selected = instance;
        string name = InstanceName(instance);
        List<string> steps = new();
        bool running = m_Game.IsInstanceRunning(instance);
        if (running)
        {
            steps.Add($"{name} was already running (pid {Pids(instance)})" + (args["plugins"] != null ? "; `plugins` takes effect at its next start" : ""));
        }
        else
        {
            steps.AddRange(m_Game.PrepareInstance(instance, Strings(args, "plugins") ?? []));
            steps.AddRange(await ReleaseSingleInstance(instance));
            string window = Str(args, "window") ?? Game.DefaultWindow;
            bool sound = Bool(args, "sound", false);
            System.Diagnostics.Process? started = m_Game.Launch(instance, window, sound, Str(args, "arguments"));
            steps.Add($"started {name} (pid {started?.Id}); window: {window}; sound: {(sound ? "on" : "off")}; save: {m_Game.SaveFolder(instance)}");
        }

        if (!Bool(args, "wait", true))
        {
            return Text(string.Join("\n", steps));
        }

        DateTime deadline = DateTime.UtcNow.AddSeconds(Num(args, "timeout", 180));
        DateTime answers = running ? DateTime.UtcNow.AddSeconds(Math.Min(30, Num(args, "timeout", 180))) : deadline;
        bool isUp = await WaitFor(() => m_Game.IsServerUp(instance), answers);
        m_Game.Screen.Restore();
        if (!isUp)
        {
            if (running)
            {
                return Error(Steps(steps, $"it does not answer at {m_Game.UrlOf(instance)}: it is still starting, it hangs, or it was started with another INSCRYPTION_CONTROL_PORT. For a second copy pass instance: 2 and leave that variable alone. See read_log."));
            }

            return Error(Steps(steps, $"the control server did not answer at {m_Game.UrlOf(instance)} ({(Pids(instance) is { Length: > 0 } pids ? $"pid {pids}" : "the game is not running")}). Check read_log."));
        }

        JsonNode? answer = null;
        bool ready = await WaitFor(async () =>
        {
            answer = await Wait(5, false, null);
            return answer?["ready"]?.GetValue<bool>() == true;
        }, deadline);
        JsonObject result = new()
        {
            ["steps"] = new JsonArray(steps.Select(s => (JsonNode)s).ToArray()),
            ["state"] = answer?["state"]?.DeepClone(),
        };
        if (!ready)
        {
            result["notReady"] = "the game was still busy when the time ran out: game_wait goes on waiting";
        }

        return Json(result);
    }
}
