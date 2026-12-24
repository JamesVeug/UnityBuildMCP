using System.Collections.Generic;
using System.Linq;
using DiskCardGame;

namespace UnityMcp.Control;

/// <summary>What the rulebook says about the sigils, items and boons an answer names, each once.</summary>
internal sealed class Glossary
{
    private readonly SortedDictionary<string, string> m_Entries = new();

    public object Entries => m_Entries.Count > 0 ? m_Entries : null;

    public void Add(string name, string text)
    {
        if (!string.IsNullOrEmpty(name) && !m_Entries.ContainsKey(name))
        {
            m_Entries[name] = Words.Clean(text);
        }
    }
}

/// <summary>Cards as their faces show them.</summary>
internal static class Cards
{
    public static string Name(CardInfo info) => info == null ? null : IsBoon(info) ? BoonName(info.boon) : Words.Clean(info.DisplayedNameLocalized) is { Length: > 0 } name ? name : "a card of static (nameless)";

    /// <summary>
    /// The shapeshifter wears another card's face until it is played. The table's cards carry that face themselves; the deck's own
    /// data names what is under it, which the player does not see: in the deck only the red eyes give it away.
    /// </summary>
    private static bool IsDisguised(CardInfo info) => info.SpecialAbilities.Contains(SpecialTriggeredAbility.Shapeshifter);

    private const string Disguised = "a card with glowing red eyes (its face is a disguise)";

    /// <summary>A card's name in the deck.</summary>
    public static string DeckName(CardInfo info) => IsDisguised(info) ? Disguised : Name(info);

    /// <summary>A boon offered as a card (the bone altar) has no name, cost or numbers.</summary>
    private static bool IsBoon(CardInfo info) => info.boon != BoonData.Type.None;

    private static string BoonName(BoonData.Type type) =>
        BoonsUtil.GetData(type) is { } boon && !string.IsNullOrEmpty(boon.displayedName) ? Words.Clean(Localization.Translate(boon.displayedName)) : $"boon: {Words.Split(type.ToString())}";

    /// <summary>"2 blood", "4 bones", "free".</summary>
    public static string Cost(CardInfo info)
    {
        List<string> parts = new();
        if (info.BloodCost > 0)
        {
            parts.Add($"{info.BloodCost} blood");
        }

        if (info.BonesCost > 0)
        {
            parts.Add($"{info.BonesCost} bone{(info.BonesCost == 1 ? "" : "s")}");
        }

        if (info.EnergyCost > 0)
        {
            parts.Add($"{info.EnergyCost} energy");
        }

        if (info.GemsCost is { Count: > 0 })
        {
            parts.Add(string.Join("+", info.GemsCost.Select(g => g.ToString())) + " gem");
        }

        return parts.Count > 0 ? string.Join(", ", parts) : "free";
    }

    public static string SigilName(Ability ability)
    {
        AbilityInfo info = AbilitiesUtil.GetInfo(ability);
        return info == null || string.IsNullOrEmpty(info.rulebookName) ? ability.ToString() : Localization.Translate(info.rulebookName);
    }

    /// <summary>A sigil's words in the rulebook, with "a card bearing this sigil" where they name the card.</summary>
    public static string Rule(string text)
    {
        string rule = RuleBookPage.ParseCardDefinition(text ?? "").Replace("[creature]", "a card bearing this sigil");
        return rule.Length == 0 ? rule : char.ToUpperInvariant(rule[0]) + rule.Substring(1);
    }

    public static string SigilText(Ability ability)
    {
        AbilityInfo info = AbilitiesUtil.GetInfo(ability);
        return info == null ? null : Rule(info.LocalizedRulebookDescription);
    }

    private static List<string> Sigils(IEnumerable<Ability> abilities, Glossary glossary)
    {
        List<string> names = new();
        foreach (Ability ability in abilities)
        {
            string name = SigilName(ability);
            names.Add(name);
            glossary?.Add(name, SigilText(ability));
        }

        return names.Count > 0 ? names : null;
    }

    private static string StatIcon(CardInfo info, Glossary glossary)
    {
        if (info.SpecialStatIcon == SpecialStatIcon.None)
        {
            return null;
        }

        StatIconInfo icon = StatIconInfo.GetIconInfo(info.SpecialStatIcon);
        string name = icon == null ? info.SpecialStatIcon.ToString() : Localization.Translate(icon.rulebookName);
        glossary?.Add(name, icon == null ? null : Rule(icon.rulebookDescription));
        return name;
    }

    private static List<string> Tribes(CardInfo info) => info.tribes.Count > 0 ? info.tribes.Select(t => t.ToString()).ToList() : null;

    /// <summary>What is special about a card besides its sigils, as a player knows it from its look.</summary>
    private static List<string> Marks(CardInfo info)
    {
        List<string> marks = new();
        if (info.HasTrait(Trait.Terrain))
        {
            marks.Add("terrain (cannot be sacrificed)");
        }

        if (info.HasTrait(Trait.Pelt))
        {
            marks.Add("pelt (trade it with the Trader; cannot be sacrificed)");
        }

        if (info.metaCategories.Contains(CardMetaCategory.Rare))
        {
            marks.Add("rare");
        }

        if (info.Mods.Exists(m => m.fromCardMerge))
        {
            marks.Add("has a sigil from another card");
        }

        if (info.Mods.Exists(m => m.fromDuplicateMerge))
        {
            marks.Add("fused from two");
        }

        return marks.Count > 0 ? marks : null;
    }

    /// <summary>A card as such: in the deck, among choices.</summary>
    public static Dictionary<string, object> Describe(CardInfo info, Glossary glossary)
    {
        if (IsDisguised(info))
        {
            return new Dictionary<string, object> { ["name"] = Disguised };
        }

        if (IsBoon(info))
        {
            Dictionary<string, object> boon = new() { ["name"] = Name(info) };
            Put(boon, "boon", Words.Clean(Localization.Translate(BoonsUtil.GetData(info.boon)?.description ?? "")));
            return boon;
        }

        Dictionary<string, object> card = new()
        {
            ["name"] = Name(info),
            ["cost"] = Cost(info),
        };

        string icon = StatIcon(info, glossary);
        card["attack"] = icon != null && StatIconInfo.IconAppliesToAttack(info.SpecialStatIcon) ? icon : info.Attack;
        card["health"] = icon != null && StatIconInfo.IconAppliesToHealth(info.SpecialStatIcon) ? icon : info.Health;
        Put(card, "sigils", Sigils(info.Abilities, glossary));
        Put(card, "tribes", Tribes(info));
        Put(card, "notes", Marks(info));
        return card;
    }

    /// <summary>A card in one line.</summary>
    public static string Line(CardInfo info)
    {
        if (IsDisguised(info))
        {
            return Disguised;
        }

        string sigils = string.Join(", ", info.Abilities.Select(SigilName));
        string icon = StatIcon(info, null);
        string attack = icon != null && StatIconInfo.IconAppliesToAttack(info.SpecialStatIcon) ? icon : info.Attack.ToString();
        string health = icon != null && StatIconInfo.IconAppliesToHealth(info.SpecialStatIcon) ? icon : info.Health.ToString();
        return $"{Name(info)} {attack}/{health} ({Cost(info)}){(sigils.Length > 0 ? $" [{sigils}]" : "")}";
    }

    public static List<Ability> AbilitiesOf(PlayableCard card)
    {
        List<Ability> abilities = new(card.Info.Abilities);
        abilities.AddRange(AbilitiesUtil.GetAbilitiesFromMods(card.TemporaryMods));
        abilities = AbilitiesUtil.RemoveNonDistinctNonStacking(abilities);
        abilities.RemoveAll(a => card.TemporaryMods.Exists(m => m.negateAbilities.Contains(a)));
        return abilities;
    }

    /// <summary>A card in play or in the hand, with the numbers it shows now.</summary>
    public static Dictionary<string, object> Describe(PlayableCard card, Glossary glossary, bool cost)
    {
        if (card.FaceDown && card.OpponentCard)
        {
            return new Dictionary<string, object> { ["name"] = "(face down)" };
        }

        Dictionary<string, object> face = new() { ["name"] = Name(card.Info) };
        if (cost)
        {
            face["cost"] = Cost(card.Info);
        }

        face["attack"] = card.Attack;
        face["health"] = card.Health;
        if (card.MaxHealth != card.Health)
        {
            face["maxHealth"] = card.MaxHealth;
        }

        Put(face, "attackFrom", StatIcon(card.Info, glossary));
        Put(face, "sigils", Sigils(AbilitiesOf(card), glossary));
        Put(face, "tribes", Tribes(card.Info));
        Put(face, "notes", Marks(card.Info));
        if (card.FaceDown)
        {
            face["faceDown"] = true;
        }

        return face;
    }

    public static Dictionary<string, object> Item(ItemData data, Glossary glossary)
    {
        switch (data)
        {
            case ConsumableItemData consumable:
                string name = ItemName(consumable);
                glossary?.Add(name, Rule(Localization.Translate(consumable.rulebookDescription ?? "")));
                return new Dictionary<string, object> { ["name"] = name };
            case TotemItemData totem:
                return Totem(totem.top.prerequisites.tribe, totem.bottom.effectParams.ability, glossary);
            case TotemTopData top:
                return new Dictionary<string, object> { ["name"] = $"totem head: {top.prerequisites.tribe}" };
            case TotemBottomData bottom:
                string sigil = SigilName(bottom.effectParams.ability);
                glossary?.Add(sigil, SigilText(bottom.effectParams.ability));
                return new Dictionary<string, object> { ["name"] = $"totem base: {sigil}" };
            default:
                return new Dictionary<string, object> { ["name"] = Words.Split(data.name) };
        }
    }

    public static string ItemName(ConsumableItemData data) =>
        string.IsNullOrEmpty(data.rulebookName) ? Words.Split(data.name) : Localization.Translate(data.rulebookName);

    public static Dictionary<string, object> Totem(Tribe tribe, Ability ability, Glossary glossary)
    {
        string sigil = SigilName(ability);
        glossary?.Add(sigil, SigilText(ability));
        return new Dictionary<string, object> { ["name"] = "totem", ["tribe"] = tribe.ToString(), ["gives"] = sigil };
    }

    public static void Put(Dictionary<string, object> to, string key, object value)
    {
        if (value != null)
        {
            to[key] = value;
        }
    }
}
