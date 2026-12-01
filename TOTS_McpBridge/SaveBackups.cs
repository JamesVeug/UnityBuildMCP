using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UnityMcp.Bridge;

/// <summary>
/// Backs up and restores the game's save data with SHA-256 checksums: every file in <c>Saves\</c> plus
/// <c>UserPrefs.dat</c> (it holds the most-recently-used save name and the game's options). Backups live outside the
/// game's folder, so Steam Auto-Cloud never sees them. Each one has a <c>manifest.json</c>; TOTS_Control's
/// <c>POST /saves/save</c> reads it to check that the folder is backed up before it writes a checkpoint.
/// </summary>
public sealed class SaveBackups
{
    /// <summary>Application.persistentDataPath of the game. Env TOTS_DATA_PATH.</summary>
    public string DataPath { get; } = Environment.GetEnvironmentVariable("TOTS_DATA_PATH") is { Length: > 0 } path
        ? path
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "WetaWorkshop", "TotS");

    /// <summary>Where backups go. Env TOTS_SAVE_BACKUPS.</summary>
    public string BackupRoot { get; } = Environment.GetEnvironmentVariable("TOTS_SAVE_BACKUPS") is { Length: > 0 } root
        ? root
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TOTS_MCP", "save-backups");

    public string SaveFolder => Path.Combine(DataPath, "Saves");

    private const string PrefsFile = "UserPrefs.dat";

    public sealed record Entry(string Path, long Size, string Sha256, DateTime LastWriteUtc);

    // ---- snapshots ----

    /// <summary>The files a backup covers, as they are on disk now (paths relative to DataPath, forward slashes).</summary>
    public List<Entry> Snapshot() => Snapshot(DataPath);

    private static List<Entry> Snapshot(string root)
    {
        List<Entry> entries = new();
        string saves = Path.Combine(root, "Saves");
        if (Directory.Exists(saves))
        {
            foreach (string file in Directory.GetFiles(saves, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
            {
                entries.Add(Describe(root, file));
            }
        }

        string prefs = Path.Combine(root, PrefsFile);
        if (File.Exists(prefs))
        {
            entries.Add(Describe(root, prefs));
        }

        return entries;
    }

    private static Entry Describe(string root, string file)
    {
        FileInfo info = new(file);
        return new Entry(Path.GetRelativePath(root, file).Replace('\\', '/'), info.Length, Sha256(file), info.LastWriteTimeUtc);
    }

    private static string Sha256(string file)
    {
        using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    // ---- manifests ----

    private static JsonObject Manifest(string label, string dataPath, List<Entry> entries) => new()
    {
        ["created"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
        ["label"] = label,
        ["dataPath"] = dataPath,
        ["files"] = new JsonArray(entries.Select(e => (JsonNode)new JsonObject
        {
            ["path"] = e.Path,
            ["size"] = e.Size,
            ["sha256"] = e.Sha256,
            ["lastWriteUtc"] = e.LastWriteUtc.ToString("o"),
        }).ToArray()),
    };

    private static List<Entry> ReadManifest(string backupFolder)
    {
        string path = Path.Combine(backupFolder, "manifest.json");
        if (!File.Exists(path))
        {
            throw new ToolException($"{backupFolder} has no manifest.json");
        }

        JsonNode? manifest = JsonNode.Parse(File.ReadAllText(path));
        return (manifest?["files"] as JsonArray ?? new JsonArray())
            .Select(f => new Entry(f!["path"]!.GetValue<string>(), f["size"]!.GetValue<long>(), f["sha256"]!.GetValue<string>(),
                DateTime.Parse(f["lastWriteUtc"]!.GetValue<string>(), null, System.Globalization.DateTimeStyles.RoundtripKind)))
            .ToList();
    }

    /// <summary>How the files on disk differ from a manifest. <paramref name="savesOnly"/> ignores UserPrefs.dat and steam_autocloud.vdf.</summary>
    public static JsonObject Compare(List<Entry> backup, List<Entry> current, bool savesOnly = false)
    {
        bool Counts(Entry e) => !savesOnly || e.Path.EndsWith(".tots", StringComparison.OrdinalIgnoreCase);
        Dictionary<string, Entry> before = backup.Where(Counts).ToDictionary(e => e.Path, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, Entry> now = current.Where(Counts).ToDictionary(e => e.Path, StringComparer.OrdinalIgnoreCase);

        JsonArray List(IEnumerable<string> paths) => new(paths.Order(StringComparer.OrdinalIgnoreCase).Select(p => (JsonNode)p!).ToArray());
        JsonArray changed = List(before.Keys.Where(p => now.TryGetValue(p, out Entry? e) && !string.Equals(e.Sha256, before[p].Sha256, StringComparison.OrdinalIgnoreCase)));
        JsonArray added = List(now.Keys.Where(p => !before.ContainsKey(p)));
        JsonArray missing = List(before.Keys.Where(p => !now.ContainsKey(p)));
        int unchanged = before.Keys.Count(p => now.TryGetValue(p, out Entry? e) && string.Equals(e.Sha256, before[p].Sha256, StringComparison.OrdinalIgnoreCase));

        return new JsonObject
        {
            ["identical"] = changed.Count == 0 && added.Count == 0 && missing.Count == 0,
            ["unchanged"] = unchanged,
            ["changed"] = changed,
            ["added"] = added,
            ["missing"] = missing,
        };
    }

    // ---- backup ----

    private IEnumerable<string> Folders() =>
        Directory.Exists(BackupRoot)
            ? Directory.GetDirectories(BackupRoot).Where(d => File.Exists(Path.Combine(d, "manifest.json"))).Order(StringComparer.OrdinalIgnoreCase)
            : Enumerable.Empty<string>();

    private static bool IsSafetyCopy(string folder)
    {
        string name = Path.GetFileName(folder);
        return name.Contains("-pre-discard", StringComparison.OrdinalIgnoreCase) || name.Contains("-pre-restore", StringComparison.OrdinalIgnoreCase);
    }

    public string Resolve(string? name)
    {
        List<string> folders = Folders().ToList();
        if (folders.Count == 0)
        {
            throw new ToolException($"there are no backups in {BackupRoot}; take one with save_backup");
        }

        if (string.IsNullOrEmpty(name) || name == "latest")
        {
            // The newest backup someone took: not the safety copies save_discard_new and save_restore make of the folder
            // ("pre-discard" holds the very files a discard deleted, so restoring it would put them back)
            return folders.LastOrDefault(f => !IsSafetyCopy(f)) ?? folders[^1];
        }

        return folders.FirstOrDefault(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase))
               ?? folders.FirstOrDefault(f => string.Equals(f.TrimEnd('\\', '/'), name.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
               ?? throw new ToolException($"no backup named '{name}' in {BackupRoot}");
    }

    public JsonObject Backup(string? label)
    {
        if (!Directory.Exists(SaveFolder))
        {
            throw new ToolException($"{SaveFolder} does not exist");
        }

        string safeLabel = string.IsNullOrWhiteSpace(label) ? "" : "-" + string.Concat(label.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        string folder = Path.Combine(BackupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss") + safeLabel);
        for (int i = 2; Directory.Exists(folder); i++)
        {
            folder = Path.Combine(BackupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss") + safeLabel + "-" + i);
        }

        List<Entry> entries = Snapshot();
        foreach (Entry entry in entries)
        {
            string target = Path.Combine(folder, entry.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(DataPath, entry.Path), target);
            File.SetLastWriteTimeUtc(target, entry.LastWriteUtc);
        }

        File.WriteAllText(Path.Combine(folder, "manifest.json"), Manifest(label ?? "", DataPath, entries).ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        // The copies must hash the same as the originals did (a file the game was writing would differ)
        JsonObject check = Compare(entries, Snapshot(folder));
        if (check["identical"]?.GetValue<bool>() != true)
        {
            throw new ToolException($"the backup in {folder} does not match what was read (a file changed while copying?): {check.ToJsonString()}");
        }

        return new JsonObject
        {
            ["backup"] = Path.GetFileName(folder),
            ["folder"] = folder,
            ["files"] = entries.Count,
            ["bytes"] = entries.Sum(e => e.Size),
            ["verified"] = true,
            ["manifest"] = Path.Combine(folder, "manifest.json"),
        };
    }

    /// <summary>The newest backup whose save files (*.tots) match the folder now, if any.</summary>
    public string? FindMatching()
    {
        List<Entry> current = Snapshot();
        return Folders().Reverse().FirstOrDefault(f => Compare(ReadManifest(f), current, savesOnly: true)["identical"]?.GetValue<bool>() == true);
    }

    /// <summary>A backup's save files as {"name.tots": "sha256"}: what TOTS_Control's POST /saves/save checks the folder against.</summary>
    public JsonObject SaveChecksums(string backupFolder)
    {
        JsonObject files = new();
        foreach (Entry entry in ReadManifest(backupFolder).Where(e => e.Path.StartsWith("Saves/", StringComparison.OrdinalIgnoreCase) &&
                                                                      e.Path.EndsWith(".tots", StringComparison.OrdinalIgnoreCase)))
        {
            files[Path.GetFileName(entry.Path)] = entry.Sha256;
        }

        return files;
    }

    public JsonObject List()
    {
        List<Entry> current = Snapshot();
        JsonArray backups = new();
        foreach (string folder in Folders().Reverse())
        {
            List<Entry> entries = ReadManifest(folder);
            JsonObject vsNow = Compare(entries, current);
            JsonNode? manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
            backups.Add(new JsonObject
            {
                ["backup"] = Path.GetFileName(folder),
                ["created"] = manifest?["created"]?.DeepClone(),
                ["label"] = manifest?["label"]?.DeepClone(),
                ["files"] = entries.Count,
                ["matchesFolderNow"] = vsNow["identical"]?.DeepClone(),
                ["saveFilesMatch"] = Compare(entries, current, savesOnly: true)["identical"]?.DeepClone(),
            });
        }

        return new JsonObject
        {
            ["saveFolder"] = SaveFolder,
            ["backupRoot"] = BackupRoot,
            ["backups"] = backups,
        };
    }

    public JsonObject Verify(string? name)
    {
        string folder = Resolve(name);
        List<Entry> entries = ReadManifest(folder);
        return new JsonObject
        {
            ["backup"] = Path.GetFileName(folder),
            ["backupIntact"] = Compare(entries, Snapshot(folder))["identical"]?.DeepClone(),
            ["folderVsBackup"] = Compare(entries, Snapshot()),
        };
    }

    // ---- discard new saves (Steam-safe) ----

    /// <summary>
    /// Deletes the save files (*.tots) written since a backup, WHILE THE GAME RUNS, after backing the current state up
    /// ("pre-discard"). Steam Auto-Cloud scans the save folder when the game exits and deletes from the cloud what was
    /// deleted locally; a file deleted while the game is closed is downloaded again at the next launch instead.
    /// </summary>
    public JsonObject DiscardNew(string? name, bool gameRunning)
    {
        if (!gameRunning)
        {
            throw new ToolException("the game is not running. Steam Auto-Cloud only takes a deletion it sees during a game session " +
                                    "(it scans when the game exits): launch the game first, discard, then quit it.");
        }

        string folder = Resolve(name);
        HashSet<string> backedUp = ReadManifest(folder).Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<Entry> added = Snapshot().Where(e => e.Path.EndsWith(".tots", StringComparison.OrdinalIgnoreCase) && !backedUp.Contains(e.Path)).ToList();
        if (added.Count == 0)
        {
            return new JsonObject { ["backup"] = Path.GetFileName(folder), ["deleted"] = new JsonArray(), ["note"] = "no save was written since that backup" };
        }

        JsonObject safety = Backup("pre-discard");
        foreach (Entry entry in added)
        {
            File.Delete(Path.Combine(DataPath, entry.Path));
        }

        return new JsonObject
        {
            ["backup"] = Path.GetFileName(folder),
            ["deleted"] = new JsonArray(added.Select(e => (JsonNode)e.Path!).ToArray()),
            ["preDiscardBackup"] = safety["backup"]?.DeepClone(),
            ["next"] = "quit the game (game_quit) so Steam removes them from the cloud too, then save_restore to put back what else changed (UserPrefs.dat, rotated autosaves)",
        };
    }

    // ---- restore ----

    /// <summary>
    /// Puts the backed-up files back and removes save files the backup does not have. The current state is backed up
    /// first ("pre-restore"), so a restore can itself be undone. The game must not be running.
    /// </summary>
    public JsonObject Restore(string? name, bool gameRunning)
    {
        if (gameRunning)
        {
            throw new ToolException("the game is running: quit it first (game_quit). It keeps writing UserPrefs.dat and may autosave while it runs.");
        }

        string folder = Resolve(name);
        List<Entry> entries = ReadManifest(folder);
        JsonObject intact = Compare(entries, Snapshot(folder));
        if (intact["identical"]?.GetValue<bool>() != true)
        {
            throw new ToolException($"the backup {Path.GetFileName(folder)} no longer matches its own manifest; not restoring: {intact.ToJsonString()}");
        }

        List<Entry> before = Snapshot();
        JsonObject diff = Compare(entries, before);
        if (diff["identical"]?.GetValue<bool>() == true)
        {
            return new JsonObject { ["restored"] = Path.GetFileName(folder), ["note"] = "the folder already matches the backup; nothing to do", ["diff"] = diff };
        }

        JsonObject safety = Backup("pre-restore");

        HashSet<string> keep = entries.Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<string> removed = new();
        foreach (Entry extra in before.Where(e => !keep.Contains(e.Path)))
        {
            File.Delete(Path.Combine(DataPath, extra.Path));
            removed.Add(extra.Path);
        }

        foreach (Entry entry in entries)
        {
            string target = Path.Combine(DataPath, entry.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(folder, entry.Path), target, overwrite: true);
            File.SetLastWriteTimeUtc(target, entry.LastWriteUtc);
        }

        JsonObject after = Compare(entries, Snapshot());
        return new JsonObject
        {
            ["restored"] = Path.GetFileName(folder),
            ["verified"] = after["identical"]?.DeepClone(),
            ["undone"] = diff,
            ["preRestoreBackup"] = safety["backup"]?.DeepClone(),
            ["steamCloud"] = removed.Count == 0 ? null :
                "Steam Auto-Cloud downloads saves deleted while the game was closed again at the next launch (seen 2026-11-17). " +
                "If these were uploaded, launch, run save_discard_new, quit, and restore again. Check with save_backups {verify} after the next launch.",
            ["deleted"] = new JsonArray(removed.Select(p => (JsonNode)p!).ToArray()),
        };
    }
}
