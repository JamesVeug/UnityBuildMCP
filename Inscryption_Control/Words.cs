using System.Text.RegularExpressions;

namespace UnityMcp.Control;

/// <summary>The game's texts without their markup (rich text tags, dialogue codes such as [c:bR]).</summary>
internal static class Words
{
    private static readonly Regex Codes = new(@"<[^>]+>|\[(?:c|w|size|shake|leshy|t|v|e|p|a|n|s|end)?:[^\]]*\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex Camel = new(@"(?<=[a-z0-9])(?=[A-Z])", RegexOptions.Compiled);

    public static string Clean(string text) =>
        string.IsNullOrEmpty(text) ? text : Spaces.Replace(Codes.Replace(text, ""), " ").Trim();

    /// <summary>"CardStatBoost" -> "card stat boost".</summary>
    public static string Split(string name) => Camel.Replace(name, " ").Replace('_', ' ').ToLowerInvariant().Trim();

    /// <summary>For comparing what a caller typed with a name of the game: letters and digits only, lower case.</summary>
    public static string Key(string text) => text == null ? "" : Regex.Replace(text.ToLowerInvariant(), "[^a-z0-9]", "");
}
