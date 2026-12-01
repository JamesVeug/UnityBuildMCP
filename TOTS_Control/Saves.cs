using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using TotS;
using TotS.SaveGame;
using TotS.UI;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// Save files: list them, save a checkpoint (the game's own manual save) and load a save from anywhere, quitting to the
/// main menu first when in the world, as the Lorebook does.
///
/// On PC each save is <c>Saves\&lt;display name&gt;.tots</c> under <c>Application.persistentDataPath</c>. A save never
/// overwrites a file (the game adds _1, _2...), but Continue loads the save with the newest internal timestamp, so any
/// new save, a checkpoint included, becomes what Continue loads. Autosaves beyond the newest five are deleted after
/// every save. So a checkpoint needs a backup of the folder first: the bridge's save_backup writes one with a
/// manifest of checksums, and <c>POST /saves/save</c> refuses unless given a backup whose manifest matches the folder.
/// </summary>
internal static class Saves
{
    public static string DataPath => Application.persistentDataPath;

    public static string SaveFolder => Path.GetFullPath(Path.Combine(DataPath, "Saves"));

    private static string s_LoadStatus;

    private static SaveGameManager.ISaveFileSystem FileSystem()
    {
        if (!SaveGameManager.Exists || SaveGameManager.Instance.FileSystem == null)
        {
            throw new ApiException(409, "the save manager is not up yet");
        }

        return SaveGameManager.Instance.FileSystem;
    }

    private static string FilePath(SaveGameManager.ISaveFile file) => (file as SaveGameManager.SaveFileSystemWin32.SaveFileWin32)?.m_FilePath;

    private static bool CanManualSave() =>
        SaveGameManager.Exists && Singleton<GameStateManager>.TryGetInstance(out _) && SaveGameManager.Instance.CanManualSave();

    public static object List()
    {
        List<SaveGameManager.ISaveFile> files = FileSystem().GetFiles();
        return new
        {
            folder = SaveFolder,
            // FrontEndMainMenuPage.OnContinue loads the first file GetFiles returns: the newest by its internal timestamp
            continueLoads = files.FirstOrDefault(f => f != null)?.DisplayName,
            canManualSave = CanManualSave(),
            saveManagerIdle = SaveGameManager.Instance.IsIdle,
            lastLoad = s_LoadStatus,
            saves = files.Select((f, i) => f == null ? null : new
            {
                index = i,
                name = f.DisplayName,
                type = f.SaveType.ToString(),
                timeStamp = f.TimeStamp.ToString("u"),
                playTimeSeconds = f.PlayTimeSeconds,
                file = FilePath(f),
            }),
        };
    }

    private static SaveGameManager.ISaveFile Find(List<SaveGameManager.ISaveFile> files, HttpRequest request)
    {
        if (request.Has("index"))
        {
            int index = request.Int("index", -1);
            return index >= 0 && index < files.Count ? files[index] : throw new ApiException(404, $"no save at index {index}; see /saves");
        }

        string name = request.Str("name") ?? throw new ApiException(400, "give {name} or {index}");
        return files.FirstOrDefault(f => f != null && string.Equals(f.DisplayName, name, StringComparison.OrdinalIgnoreCase))
               ?? throw new ApiException(404, $"no save named '{name}'; see /saves");
    }

    // ---- save a checkpoint ----

    public sealed class SaveRequest
    {
        public int Slot;
        public HashSet<string> Before;
        public string Backup;
    }

    /// <summary>Checks everything that can be checked before the save starts, so the failure is the HTTP answer.</summary>
    public static SaveRequest CheckSave(HttpRequest request)
    {
        if (!Singleton<TotsGameStates>.TryGetInstance(out TotsGameStates _) || State.SystemState() != nameof(TotsSystemGameStates.RunningState.InWorld))
        {
            throw new ApiException(409, $"not in the world (state: {State.SystemState()})");
        }

        if (!SaveGameManager.Instance.IsIdle)
        {
            throw new ApiException(409, "the save manager is busy (a save or load is running)");
        }

        if (!CanManualSave())
        {
            throw new ApiException(409, $"the game does not allow a manual save now (game state: {StateName()}); try again from free roaming");
        }

        string backup = request.Str("backup");
        if (!request.Bool("force", false))
        {
            JObject expect = request.Json["expect"] as JObject;
            if (expect == null && backup == null)
            {
                throw new ApiException(409, "a checkpoint becomes what Continue loads: back the save folder up first and pass the backup's save checksums as " +
                                            "{expect: {\"<file>.tots\": \"<sha256>\", ...}} (or {backup: <folder with manifest.json>}); the bridge's save_checkpoint " +
                                            "tool does both. {force: true} saves without a backup");
            }

            string mismatch = expect != null
                ? CompareWithFiles(expect.Properties().ToDictionary(p => p.Name, p => p.Value.ToString(), StringComparer.OrdinalIgnoreCase))
                : CompareWithManifest(backup);
            if (mismatch != null)
            {
                throw new ApiException(409, $"the backup at {backup} does not match the save folder now ({mismatch}); take a new backup");
            }
        }

        return new SaveRequest
        {
            Slot = Mathf.Clamp(request.Int("slot", 0), 0, 3),
            Before = new HashSet<string>(Directory.Exists(SaveFolder) ? Directory.GetFiles(SaveFolder, "*.tots") : Array.Empty<string>(), StringComparer.OrdinalIgnoreCase),
            Backup = backup,
        };
    }

    private static string StateName() =>
        Singleton<GameStateManager>.TryGetInstance(out GameStateManager m) ? m.CurrentState?.DebugName : null;

    /// <summary>
    /// Null when every *.tots file in the save folder is in the backup's manifest with the same SHA-256, and no other is.
    /// The game may not be able to read the backup folder (a game launched from a sandboxed process does not see new
    /// folders under AppData\Local), so the bridge sends the checksums instead ({expect}).
    /// </summary>
    internal static string CompareWithManifest(string backupFolder)
    {
        string manifestPath = Path.Combine(backupFolder, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            return Directory.Exists(backupFolder)
                ? $"no manifest.json there; the game sees: {string.Join(", ", Directory.GetFileSystemEntries(backupFolder).Select(Path.GetFileName))}"
                : "the game cannot see that folder";
        }

        Dictionary<string, string> backedUp = JObject.Parse(File.ReadAllText(manifestPath))["files"]?
            .Select(f => (path: f["path"]?.ToString().Replace('\\', '/'), sha: f["sha256"]?.ToString()))
            .Where(f => f.path != null && f.path.StartsWith("Saves/", StringComparison.OrdinalIgnoreCase) && f.path.EndsWith(".tots", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => Path.GetFileName(f.path), f => f.sha, StringComparer.OrdinalIgnoreCase) ?? new Dictionary<string, string>();
        return CompareWithFiles(backedUp);
    }

    /// <summary>Null when the save folder's *.tots files are exactly these (file name → SHA-256), else what differs.</summary>
    internal static string CompareWithFiles(Dictionary<string, string> backedUp)
    {
        string[] current = Directory.Exists(SaveFolder) ? Directory.GetFiles(SaveFolder, "*.tots") : Array.Empty<string>();
        foreach (string file in current)
        {
            string name = Path.GetFileName(file);
            if (!backedUp.TryGetValue(name, out string sha))
            {
                return $"'{name}' is not in the backup";
            }

            if (!string.Equals(sha, Sha256(file), StringComparison.OrdinalIgnoreCase))
            {
                return $"'{name}' changed since the backup";
            }
        }

        string missing = backedUp.Keys.FirstOrDefault(k => !current.Any(c => string.Equals(Path.GetFileName(c), k, StringComparison.OrdinalIgnoreCase)));
        return missing != null ? $"'{missing}' is in the backup but no longer in the folder" : null;
    }

    private static string Sha256(string path)
    {
        using SHA256 sha = SHA256.Create();
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
    }

    /// <summary><c>TotsGameStates.SaveGame(slot)</c>, the pause menu's Save; answers once the file is written.</summary>
    public static IEnumerator Save(SaveRequest save, Action<HttpResponse> respond)
    {
        TotsGameStates states = Singleton<TotsGameStates>.Instance;
        states.SaveGame(save.Slot);
        float deadline = Time.realtimeSinceStartup + 20f;
        bool started = false;

        while (Time.realtimeSinceStartup < deadline)
        {
            yield return null;
            bool saving = states.m_SaveGameState.Enabled || !SaveGameManager.Instance.IsIdle;
            started |= saving;
            if (started && !saving)
            {
                break;
            }
        }

        string[] after = Directory.Exists(SaveFolder) ? Directory.GetFiles(SaveFolder, "*.tots") : Array.Empty<string>();
        List<string> created = after.Where(f => !save.Before.Contains(f)).Select(Path.GetFileNameWithoutExtension).ToList();
        List<string> removed = save.Before.Where(f => !after.Contains(f, StringComparer.OrdinalIgnoreCase)).Select(Path.GetFileNameWithoutExtension).ToList();
        bool ok = started && SaveGameManager.Instance.IsIdle && created.Count > 0;

        respond(HttpResponse.Json(new
        {
            saved = ok,
            created,
            removed, // autosaves rotated out (the game keeps the newest five)
            continueLoads = FileSystem().GetFiles().FirstOrDefault(f => f != null)?.DisplayName,
            backup = save.Backup,
            note = ok ? "Continue now loads this save until a newer one is written" :
                started ? "the save ran but no new file appeared in " + SaveFolder : "the game did not start the save within 20 s",
        }, ok ? 200 : 500));
    }

    // ---- load from anywhere ----

    public static object Load(HttpRequest request, MainThread mainThread)
    {
        if (!SaveGameManager.Instance.IsIdle)
        {
            throw new ApiException(409, "the save manager is busy (a save or load is running)");
        }

        string system = State.SystemState();
        if (system != nameof(TotsSystemGameStates.RunningState.InWorld) && system != nameof(TotsSystemGameStates.RunningState.FrontEnd))
        {
            throw new ApiException(409, $"wait until the game is in the world or on the main menu (state: {system})");
        }

        string name = Find(FileSystem().GetFiles(), request).DisplayName;
        bool host = request.Bool("host", false);
        s_LoadStatus = $"'{name}': starting";
        mainThread.Run(LoadRoutine(name, host));
        return new
        {
            started = true,
            save = name,
            route = (system == "InWorld" ? "quit to the main menu (as the Lorebook does), then " : "") +
                    (host ? "Host Game's Load Game page → its button (the Multiplayer mod hosts a room first)" : "load directly (no Multiplayer room)"),
            note = "poll /state until the player can move; /saves shows lastLoad",
        };
    }

    private static IEnumerator LoadRoutine(string name, bool host)
    {
        // The world reload makes a new player object: how the end of the load is told apart from the old world
        int oldPlayer = PlayerManager.TryGetActivePlayer(out TotS.Player before) && before != null ? before.GetInstanceID() : 0;
        if (State.SystemState() == nameof(TotsSystemGameStates.RunningState.InWorld))
        {
            s_LoadStatus = $"'{name}': quitting to the main menu";
            Singleton<TotsGameStates>.Instance.RestartGame();
        }

        // The main menu comes up after the front end loads ("press any key" may show first); give it a second to
        // animate in, as a player would
        float deadline = Time.realtimeSinceStartup + 120f;
        float menuSince = -1f;
        FrontEndMainMenuPage menu = null;
        while (Time.realtimeSinceStartup < deadline)
        {
            yield return null;
            if (State.SystemState() != nameof(TotsSystemGameStates.RunningState.FrontEnd) || !SaveGameManager.Instance.IsIdle)
            {
                menuSince = -1f;
                continue;
            }

            if (yapmTotsInitialFlow.IsReady())
            {
                yapmTotsInitialFlow.Proceed();
                continue;
            }

            menu = Api.MainMenu();
            if (menu == null || !menu.isActiveAndEnabled)
            {
                menuSince = -1f;
            }
            else if (menuSince < 0f)
            {
                menuSince = Time.realtimeSinceStartup;
            }
            else if (Time.realtimeSinceStartup - menuSince >= 1f)
            {
                break;
            }
        }

        if (menu == null || !menu.isActiveAndEnabled)
        {
            s_LoadStatus = $"'{name}': failed: the main menu did not appear within 120 s";
            yield break;
        }

        SaveGameManager.ISaveFile file = FileSystem().GetFiles().FirstOrDefault(f => f != null && f.DisplayName == name);
        if (file == null)
        {
            s_LoadStatus = $"'{name}': failed: the save is gone";
            yield break;
        }

        if (!host)
        {
            s_LoadStatus = $"'{name}': loading";
            SaveGameManager.Instance.LoadGame(file, reloadWorld: true);
            Singleton<TotsSystemGameStates>.Instance.LoadWorld();
        }
        else
        {
            // The player's route, so mods patching LoadGameButton.OnButtonClicked (Multiplayer: host a room) run. Since the
            // Multiplayer mod's 1.12 only the Load Game page its Host Game menu opens hosts: open it that way when the mod has
            // the tool, else (an older mod, or none) the main menu's own Load Game
            JToken hostMenu = null;
            try
            {
                hostMenu = ModTools.Instance?.CallSync("/mods/multiplayer/menu", "{\"open\": true, \"host\": true, \"press\": \"load\"}");
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[TOTS_Control] The Multiplayer mod's Host Game menu could not open the Load Game page: " + e.Message);
            }

            if (hostMenu == null)
            {
                menu.OnLoadGame();
            }

            LoadGameButton button = null;
            float pageDeadline = Time.realtimeSinceStartup + 10f;
            while (button == null && Time.realtimeSinceStartup < pageDeadline)
            {
                yield return null;
                button = Object.FindObjectsOfType<FrontEndLoadGamePage>()
                    .Where(p => p.isActiveAndEnabled && p.m_LoadGameButtons != null)
                    .SelectMany(p => p.m_LoadGameButtons)
                    .FirstOrDefault(b => b != null && b.File != null && b.File.DisplayName == name);
            }

            if (button == null)
            {
                s_LoadStatus = $"'{name}': failed: no Load Game button for it within 10 s";
                yield break;
            }

            s_LoadStatus = $"'{name}': pressed its Load Game button";
            button.OnButtonClicked();
        }

        // Current reads InWorld for a frame or two after LoadWorld, before loading starts: wait for the loading state,
        // then for InWorld with a new player and the save manager idle
        deadline = Time.realtimeSinceStartup + 180f;
        bool sawLoading = false;
        bool done = false;
        while (Time.realtimeSinceStartup < deadline && !done)
        {
            yield return null;
            string system = State.SystemState();
            sawLoading |= system == nameof(TotsSystemGameStates.RunningState.Loading);
            done = sawLoading && system == nameof(TotsSystemGameStates.RunningState.InWorld) && SaveGameManager.Instance.IsIdle &&
                   PlayerManager.TryGetActivePlayer(out TotS.Player player) && player != null && player.GetInstanceID() != oldPlayer;
        }

        s_LoadStatus = done
            ? $"'{name}': in the world"
            : $"'{name}': failed: not in the world 180 s after loading started (state: {State.SystemState()}, saw loading: {sawLoading})";
    }
}
