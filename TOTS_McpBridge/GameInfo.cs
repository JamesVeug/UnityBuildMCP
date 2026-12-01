namespace UnityMcp.Bridge;

/// <summary>What the harness core's MCP server says about this game (the core's seam, UNITY_BUILD_MCP README).</summary>
public static class GameInfo
{
    /// <summary>The MCP server's name, as clients list it (its tools are mcp__tots__*).</summary>
    public const string ServerName = "tots";

    /// <summary>The control plugin's name, for messages.</summary>
    public const string ControlName = "TOTS_Control";

    /// <summary>Where config changes are remembered across bridge processes: %LOCALAPPDATA%\TOTS_MCP (the env variable overrides).</summary>
    public const string StateFolder = "TOTS_MCP";

    public const string StateEnv = "TOTS_MCP_STATE";

    public const string Instructions =
        "Drives a running copy of Tales of the Shire through the TOTS_Control BepInEx plugin (localhost HTTP). " +
        "Typical flow: game_quickstart (launches the game, gets past the title screen and loads a save), then player_info / " +
        "world_find / player_walk_to / screenshot, and read_log for the BepInEx log. game_status is the full state dump. " +
        "Coordinates are Unity world space, metres, y up. Two copies can run at once for multiplayer tests: game_launch {instance: 2} " +
        "starts the second (port 8766) and selects it; game_select_instance switches; game_quit, read_log, game_status, game_wait, " +
        "game_api and mod_call take an `instance` too. game_transport switches the Multiplayer mod to Photon for such a run and back.";
}
