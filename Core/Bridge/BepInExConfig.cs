using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace UnityMcp.Bridge;

/// <summary>
/// Reads and edits entries of BepInEx .cfg files (<c>[Section]</c> headers, <c>Key = Value</c> lines) in place, leaving
/// every other byte as it was: comments, order, line endings, a byte-order mark. The game reads them at start, so a change
/// applies at the next start; a running game that saves its config writes its own values back.
/// </summary>
public static class BepInExConfig
{
    /// <summary>The entry's value, or null when the file or entry does not exist.</summary>
    public static string? Get(string file, string section, string key)
    {
        if (!File.Exists(file))
        {
            return null;
        }

        string[] lines = Read(file, out _, out _);
        int index = Find(lines, section, key, out _);
        return index >= 0 ? ValueOf(lines[index]) : null;
    }

    /// <summary>Sets the entry, adding it (and its section, and the file) when missing. Returns the old value, or null.</summary>
    public static string? Set(string file, string section, string key, string value)
    {
        bool bom = false;
        string newline = "\r\n";
        List<string> lines = File.Exists(file) ? Read(file, out bom, out newline).ToList() : new List<string>();

        int index = Find(lines, section, key, out int sectionEnd);
        string? old = null;
        if (index >= 0)
        {
            old = ValueOf(lines[index]);
            if (old == value)
            {
                return old;
            }

            lines[index] = key + " = " + value;
        }
        else if (sectionEnd >= 0)
        {
            lines.Insert(sectionEnd, key + " = " + value);
        }
        else
        {
            if (lines.Count > 0 && lines[^1].Length > 0)
            {
                lines.Add("");
            }

            lines.Add($"[{section}]");
            lines.Add("");
            lines.Add(key + " = " + value);
            lines.Add("");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, string.Join(newline, lines), new UTF8Encoding(bom));
        return old;
    }

    private static string[] Read(string file, out bool bom, out string newline)
    {
        byte[] bytes = File.ReadAllBytes(file);
        bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        string text = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        newline = text.Contains("\r\n") ? "\r\n" : "\n";
        return text.Split(newline);
    }

    /// <summary>
    /// The line holding the entry, or -1. <paramref name="sectionEnd"/> is where a new entry of the section goes (after its
    /// last entry), or -1 when the section is missing.
    /// </summary>
    private static int Find(IReadOnlyList<string> lines, string section, string key, out int sectionEnd)
    {
        sectionEnd = -1;
        bool inSection = false;
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i].Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                inSection = string.Equals(line[1..^1].Trim(), section, StringComparison.Ordinal);
                if (inSection)
                {
                    sectionEnd = i + 1;
                }

                continue;
            }

            if (!inSection || line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            int equals = line.IndexOf('=');
            if (equals > 0)
            {
                sectionEnd = i + 1;
                if (string.Equals(line[..equals].Trim(), key, StringComparison.Ordinal))
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static string ValueOf(string line) => line[(line.IndexOf('=') + 1)..].Trim();

    public static string Sha256(string file) => File.Exists(file) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))) : "";
}

/// <summary>
/// Config changes made for a test run (game_transport), with the values they replaced, so they can be put back even from
/// another bridge process. Kept in %LOCALAPPDATA%\<GameInfo.StateFolder>\config-changes.json (env <GameInfo.StateEnv> overrides the folder).
/// </summary>
public sealed class ConfigChanges
{
    private readonly string m_File = Path.Combine(
        Environment.GetEnvironmentVariable(GameInfo.StateEnv) is { Length: > 0 } folder
            ? folder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), GameInfo.StateFolder),
        "config-changes.json");

    private static readonly Lock Gate = new();

    /// <summary>Sets an entry, remembering the value it had before the first change since the last restore.</summary>
    public (string? Old, string? Original) Set(string file, string section, string key, string value)
    {
        lock (Gate)
        {
            JsonObject state = Load();
            JsonObject files = state["files"] as JsonObject ?? new JsonObject();
            state["files"] = files;
            if (files[file] is not JsonObject entry)
            {
                entry = new JsonObject { ["sha256Before"] = BepInExConfig.Sha256(file), ["entries"] = new JsonObject() };
                files[file] = entry;
            }

            JsonObject entries = (JsonObject)entry["entries"]!;
            string id = section + "/" + key;
            string? current = BepInExConfig.Get(file, section, key);
            if (!entries.ContainsKey(id))
            {
                entries[id] = current; // null: the entry did not exist (restore leaves the added line, with the game's default rewritten by BepInEx)
            }

            string? original = entries[id]?.GetValue<string>();
            BepInExConfig.Set(file, section, key, value);
            Save(state);
            return (current, original);
        }
    }

    /// <summary>The remembered originals: file -> (section/key -> value before the run).</summary>
    public JsonObject Remembered()
    {
        lock (Gate)
        {
            return Load()["files"] as JsonObject ?? new JsonObject();
        }
    }

    /// <summary>Puts back every remembered entry of the files under <paramref name="folder"/> and forgets them. Returns what it did.</summary>
    public List<string> Restore(string folder)
    {
        lock (Gate)
        {
            List<string> done = new();
            JsonObject state = Load();
            if (state["files"] is not JsonObject files)
            {
                return done;
            }

            foreach (string file in files.Select(f => f.Key).ToList())
            {
                if (!Path.GetFullPath(file).StartsWith(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                JsonObject entry = (JsonObject)files[file]!;
                List<string> put = new();
                foreach ((string id, JsonNode? value) in (JsonObject)entry["entries"]!)
                {
                    if (value == null)
                    {
                        continue;
                    }

                    int slash = id.IndexOf('/');
                    BepInExConfig.Set(file, id[..slash], id[(slash + 1)..], value.GetValue<string>());
                    put.Add($"{id[(slash + 1)..]} = {value.GetValue<string>()}");
                }

                string before = entry["sha256Before"]?.GetValue<string>() ?? "";
                bool same = before.Length > 0 && before == BepInExConfig.Sha256(file);
                done.Add($"{Path.GetFileName(file)}: {string.Join(", ", put)}" +
                         (same ? " (the file is byte-identical to before the change)" : " (the file differs from before the change: something else changed it too)"));
                files.Remove(file);
            }

            Save(state);
            return done;
        }
    }

    private JsonObject Load()
    {
        try
        {
            return File.Exists(m_File) ? JsonNode.Parse(File.ReadAllText(m_File)) as JsonObject ?? new JsonObject() : new JsonObject();
        }
        catch (Exception)
        {
            return new JsonObject();
        }
    }

    private void Save(JsonObject state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(m_File)!);
        File.WriteAllText(m_File, state.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }
}
