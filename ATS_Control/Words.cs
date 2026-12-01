using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite.Controller;
using Eremite.Model;
using Eremite.Services;

namespace UnityMcp.Control;

/// <summary>The game's words for the world map's tools (M3): texts by key, rich-text tags taken out, models named as the player sees them.</summary>
internal static class Words
{
    private static readonly Regex Tags = new("<[^>]*>", RegexOptions.Compiled);

    internal static Settings Settings => (MainController.Instance as MainController)?.Settings ?? throw new ApiException(409, "the game's settings are not loaded");

    private static ITextsService Texts => (MainController.Instance as MainController)?.AppServices?.TextsService;

    /// <summary>A text with its tags taken out and its spaces collapsed; null for a missing key.</summary>
    internal static string Clean(string text) =>
        text == null || text.Contains("Missing key<") ? null : Regex.Replace(Tags.Replace(text, ""), @"\s+", " ").Trim();

    /// <summary>A text the game builds, or null when it cannot be built now.</summary>
    internal static string Of(Func<string> text)
    {
        try
        {
            return Clean(text());
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The game's text for a key, formatted as MB.GetText does.</summary>
    internal static string Key(string key, params object[] args) => Of(() =>
    {
        string raw = Texts?.GetLocaText(key);
        return args.Length == 0 || raw == null ? raw : string.Format(raw, args);
    });

    internal static object Currency(MetaCurrency currency) => new
    {
        currency = currency.name,
        displayName = Of(() => Settings.GetMetaCurrency(currency.name).DisplayName) ?? currency.name,
        currency.amount,
    };

    internal static List<object> Currencies(IEnumerable<MetaCurrency> currencies) => currencies.Where(c => !c.IsNone()).Select(Currency).ToList();

    internal static List<object> Currencies(IEnumerable<MetaCurrencyRef> currencies) => (currencies ?? []).Select(c => Currency(c.ToCurrency())).ToList();

    internal static object Effect(EffectModel effect) => effect == null ? null : new
    {
        effect = effect.Name,
        displayName = Of(() => effect.DisplayName),
        description = Of(() => effect.Description),
        positive = effect.IsPositive,
    };

    internal static object Difficulty(DifficultyModel difficulty) => difficulty == null ? null : new
    {
        difficulty = difficulty.Name,
        displayName = Of(difficulty.GetDisplayName),
        difficulty.index,
    };

    internal static string GoodName(string good) => Of(() => Settings.GetGood(good).displayName.Text) ?? good;

    internal static object Good(string good, int amount) => new { good, displayName = GoodName(good), amount };
}
