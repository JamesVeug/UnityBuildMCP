using System;
using System.Collections.Generic;
using System.Linq;
using DiskCardGame;

namespace UnityMcp.Control;

/// <summary>The rulebook on the table: sigils, items, boons and tribes, looked up by name.</summary>
internal static class Rulebook
{
    /// <summary>As the game's own book has it (RuleBookInfo): the sigils of Kaycee's Mod cards are in it once such a card is unlocked.</summary>
    private static bool IsListed(List<AbilityMetaCategory> categories, Func<bool> isUnlocked) =>
        categories.Contains(AbilityMetaCategory.Part1Rulebook)
        || (categories.Contains(AbilityMetaCategory.AscensionUnlocked) && SaveFile.IsAscension && isUnlocked());

    public static object Look(HttpRequest request)
    {
        string wanted = Words.Key(request.Str("name", ""));
        List<(string Kind, string Name, string Text)> entries = new();
        foreach (AbilityInfo info in ScriptableObjectLoader<AbilityInfo>.AllData.Where(a => IsListed(a.metaCategories, () => AscensionUnlockSchedule.AbilityIsUnlocked(a.ability))))
        {
            entries.Add(("sigil", Cards.SigilName(info.ability), Cards.SigilText(info.ability)));
        }

        foreach (StatIconInfo info in ScriptableObjectLoader<StatIconInfo>.AllData.Where(a => IsListed(a.metaCategories, () => AscensionUnlockSchedule.StatIconUnlocked(a.iconType))))
        {
            entries.Add(("power sigil", Localization.Translate(info.rulebookName), Cards.Rule(info.rulebookDescription)));
        }

        foreach (ConsumableItemData item in ItemsUtil.AllConsumables.Where(i => i.rulebookCategory == AbilityMetaCategory.Part1Rulebook && !string.IsNullOrEmpty(i.rulebookName)))
        {
            entries.Add(("item", Cards.ItemName(item), Cards.Rule(Localization.Translate(item.rulebookDescription ?? ""))));
        }

        foreach (BoonData boon in ScriptableObjectLoader<BoonData>.AllData.Where(b => !string.IsNullOrEmpty(b.displayedName)))
        {
            entries.Add(("boon", Localization.Translate(boon.displayedName), Localization.Translate(boon.description)));
        }

        entries = entries.Where(e => !string.IsNullOrEmpty(e.Name)).OrderBy(e => e.Kind).ThenBy(e => e.Name).ToList();
        if (wanted.Length == 0)
        {
            return entries.GroupBy(e => e.Kind).ToDictionary(g => g.Key, g => g.Select(e => Words.Clean(e.Name)).Distinct().ToArray());
        }

        List<(string Kind, string Name, string Text)> found = entries.Where(e => Words.Key(e.Name).Contains(wanted)).ToList();
        return found.Count == 0
            ? throw new ApiException(404, $"nothing in the rulebook is called '{request.Str("name")}' (without a name: the list)")
            : found.Take(12).Select(e => new { kind = e.Kind, name = Words.Clean(e.Name), text = Words.Clean(e.Text) }).ToArray();
    }
}
