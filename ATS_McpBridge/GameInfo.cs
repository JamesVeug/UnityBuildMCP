namespace UnityMcp.Bridge;

/// <summary>What the harness core's MCP server says about this game (the core's seam, UNITY_BUILD_MCP README).</summary>
public static class GameInfo
{
    /// <summary>The MCP server's name, as clients list it (its tools are mcp__ats__*).</summary>
    public const string ServerName = "ats";

    /// <summary>The control plugin's name, for messages.</summary>
    public const string ControlName = "ATS_Control";

    /// <summary>Where config changes are remembered across bridge processes: %LOCALAPPDATA%\ATS_MCP (the env variable overrides).</summary>
    public const string StateFolder = "ATS_MCP";

    public const string StateEnv = "ATS_MCP_STATE";

    public const string Instructions =
        "Drives a running copy of Against the Storm through the ATS_Control BepInEx plugin (localhost HTTP). " +
        "Typical flow: game_quickstart (launches the game from the mod manager's profile, waits for the main menu, presses Continue and waits " +
        "for the settlement or the world map), then game_status / settlement_status / time_set / screenshot, and read_log for the BepInEx log. " +
        "Two copies can run at once: game_launch {instance: 2} starts the second (port 8776) and selects it; game_select_instance switches; " +
        "game_quit, read_log, game_status, game_wait, game_api and mod_call take an `instance` too.";
}
