using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;

[assembly: SupportedOSPlatform("windows")]

namespace UnityMcp.Bridge;

/// <summary>
/// The size and mode of the player's window. Unity keeps them in the registry for every copy of the game together, and writes
/// them when a copy starts with a window of its own: without this the player's next game would start in that small window.
/// They are kept in a file until they are back, so a bridge or a game that was killed does not lose them.
/// </summary>
public sealed class PlayerScreen(string file)
{
    private const string Key = @"Software\Daniel Mullins Games\Inscryption";

    // Each is followed by a hash of its name. "Screenmanager Resolution Width Default" and the like never change
    private static readonly string[] Names =
    [
        "Screenmanager Resolution Width_h", "Screenmanager Resolution Height_h", "Screenmanager Resolution Use Native_h", "Screenmanager Fullscreen mode_h",
    ];

    /// <summary>Before a copy starts. What an earlier copy left to restore is the player's, and is not replaced.</summary>
    public void Keep()
    {
        Restore();
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(Key);
        if (key == null)
        {
            return;
        }

        Dictionary<string, int> values = key.GetValueNames()
            .Where(n => Names.Any(n.StartsWith) && key.GetValue(n) is int)
            .ToDictionary(n => n, n => (int)key.GetValue(n)!);
        File.WriteAllText(file, JsonSerializer.Serialize(values));
    }

    /// <summary>Once a copy is up, and after it has quit.</summary>
    public void Restore()
    {
        if (!File.Exists(file))
        {
            return;
        }

        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Key))
        {
            foreach ((string name, int value) in JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(file))!)
            {
                key.SetValue(name, value, RegistryValueKind.DWord);
            }
        }

        File.Delete(file);
    }
}
