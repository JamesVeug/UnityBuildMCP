namespace UnityMcp.Bridge;

/// <summary>What the harness core's MCP server says about this game (the core's seam, README).</summary>
public static class GameInfo
{
    /// <summary>The MCP server's name, as clients list it (its tools are mcp__inscryption__*).</summary>
    public const string ServerName = "inscryption";

    /// <summary>The control plugin's name, for messages.</summary>
    public const string ControlName = "Inscryption_Control";

    /// <summary>Where config changes are remembered across bridge processes: %LOCALAPPDATA%\Inscryption_MCP (the env variable overrides).</summary>
    public const string StateFolder = "Inscryption_MCP";

    public const string StateEnv = "INSCRYPTION_MCP_STATE";

    public const string Instructions =
        "Plays Inscryption's Kaycee's Mod through the Inscryption_Control BepInEx plugin (localhost HTTP), on a save of its own: the player's save is never touched. " +
        "Typical flow: game_launch (starts the game and waits for the Kaycee's Mod menu), run_options and run_start, then follow `state.next`, which names the tool for " +
        "the decision the game waits for: map_go on the map, event_choose in events, battle_draw / battle_play_card / battle_use_item / battle_end_turn in battles; " +
        "game_quit at the end (the run is kept, as it was on the map). Every action returns once the game waits for the next decision, with what was said meanwhile and the new state. " +
        "People may be watching the game: `commentary` puts your plan on a panel in it, and `thought` on a move says why you make it (run_start has deck_thought and challenges_thought). " +
        "The state holds only what a player can see. Tools named test_* are cheats for trying out cards and mods: use them only when the user asks for a test, not to win a run.";
}
