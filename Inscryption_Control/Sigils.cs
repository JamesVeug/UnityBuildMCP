using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DiskCardGame;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// Activated sigils: used by a click on their icon on a card in play. The game's own cards here have none, mods bring them. The
/// modding API's patch puts the clickable part on the icon; it is known by its name, so this needs no reference to that API.
/// </summary>
internal static class Sigils
{
    private const string ClickableIcon = "ActivatedAbilityIconInteractable";

    public sealed class Activated
    {
        public string Name;
        public MainInputInteractable Icon;

        /// <summary>What the sigil does, on the card. Null when the card has none for it.</summary>
        public AbilityBehaviour Behaviour;
    }

    /// <summary>The one clicked last: it says how much blood it asks for.</summary>
    private static Activated s_Clicked;

    public static List<Activated> On(PlayableCard card)
    {
        List<Activated> sigils = new();
        if (card == null || card.OpponentCard || card.FaceDown)
        {
            return sigils;
        }

        List<Ability> abilities = Cards.AbilitiesOf(card);
        HashSet<Ability> seen = new();
        foreach (MainInputInteractable icon in card.GetComponentsInChildren<MainInputInteractable>().Where(i => i.GetType().Name == ClickableIcon))
        {
            // An icon that showed an activated sigil stays clickable when the card's sigils change: what it shows now counts
            AbilityIconInteractable shown = icon.GetComponent<AbilityIconInteractable>();
            if (shown == null || !abilities.Contains(shown.Ability) || AbilitiesUtil.GetInfo(shown.Ability) is not { activated: true } || !seen.Add(shown.Ability))
            {
                continue;
            }

            sigils.Add(new Activated
            {
                Name = Cards.SigilName(shown.Ability),
                Icon = icon,
                Behaviour = card.TriggerHandler.triggeredAbilities.Find(t => t.Item1 == shown.Ability)?.Item2,
            });
        }

        return sigils;
    }

    /// <summary>Why a click would only shake the card, or null.</summary>
    public static string WhyNot(Activated sigil)
    {
        if (sigil.Behaviour == null)
        {
            return null;
        }

        ResourcesManager resources = Singleton<ResourcesManager>.Instance;
        List<string> missing = new();
        if (Read(sigil.Behaviour, "EnergyCost") is int energy && energy > resources.PlayerEnergy)
        {
            missing.Add($"{energy} energy, you have {resources.PlayerEnergy}");
        }

        if (Read(sigil.Behaviour, "BonesCost") is int bones && bones > resources.PlayerBones)
        {
            missing.Add($"{bones} bones, you have {resources.PlayerBones}");
        }

        int blood = BloodCost(sigil);
        if (blood > 0)
        {
            BoardManager board = Singleton<BoardManager>.Instance;
            int others = board.GetValueOfSacrifices(board.PlayerSlotsCopy.Where(s => s.Card != null && s.Card != sigil.Behaviour.Card && s.Card.CanBeSacrificed).ToList());
            if (blood > others)
            {
                missing.Add($"{blood} blood, your other cards give {others}");
            }
        }

        if (missing.Count > 0)
        {
            return $"needs {string.Join("; ", missing)}";
        }

        return Read(sigil.Behaviour, "CanAfford") is false ? "you cannot pay for it" : Read(sigil.Behaviour, "CanActivate") is false ? "it can do nothing now" : null;
    }

    /// <summary>The blood that the sigil clicked last asks for.</summary>
    public static int BloodNeeded => s_Clicked?.Behaviour != null ? BloodCost(s_Clicked) : 0;

    private static int BloodCost(Activated sigil) => (Read(sigil.Behaviour, "BloodCost") ?? Read(sigil.Behaviour, "BloodRequired")) as int? ?? 0;

    /// <summary>
    /// A property or a method without parameters, by name: the game's activated sigils and the modding API's have these in common,
    /// but no type that holds them. Null when there is none, or when a mod's own code fails.
    /// </summary>
    private static object Read(AbilityBehaviour behaviour, string member)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        try
        {
            for (Type type = behaviour.GetType(); type != null && type != typeof(AbilityBehaviour); type = type.BaseType)
            {
                MethodInfo method = type.GetProperty(member, flags)?.GetGetMethod(nonPublic: true) ?? type.GetMethod(member, flags, null, Type.EmptyTypes, null);
                if (method != null)
                {
                    return method.Invoke(behaviour, null);
                }
            }
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogWarning($"{behaviour.GetType().Name}.{member}: {(e.InnerException ?? e).Message}");
        }

        return null;
    }

    /// <summary>For the state: the sigils of a card in play that a click uses now, and why the others would do nothing.</summary>
    public static void Describe(PlayableCard card, Dictionary<string, object> face)
    {
        List<(string Name, string Reason)> sigils = On(card).Select(s => (s.Name, WhyNot(s))).ToList();
        List<string> ready = sigils.Where(s => s.Reason == null).Select(s => s.Name).ToList();
        Cards.Put(face, "canActivate", ready.Count > 0 ? ready : null);
        List<string> not = sigils.Where(s => s.Reason != null).Select(s => $"{s.Name}: {s.Reason}").ToList();
        Cards.Put(face, "cannotActivate", not.Count > 0 ? not : null);
    }

    public static bool AnyReady => Singleton<BoardManager>.Instance.PlayerSlotsCopy.Any(s => On(s.Card).Any(a => WhyNot(a) == null));

    public static object Activate(HttpRequest request)
    {
        Flow.RequireRun();
        Flow.Require("main");
        CardSlot slot = Battle.PlayerSlot(request.Has("slot") ? request.Int("slot", 0) : throw new ApiException(400, "give 'slot': the slot of your card, 1 to 4"));
        PlayableCard card = slot.Card;
        if (card == null)
        {
            throw new ApiException(409, $"your slot {slot.Index + 1} is empty");
        }

        string name = Cards.Name(card.Info);
        List<Activated> sigils = On(card);
        if (sigils.Count == 0)
        {
            throw new ApiException(409, $"{name} has no sigil to activate");
        }

        string listed = string.Join(", ", sigils.Select(s => s.Name));
        string wanted = request.Str("sigil");
        Activated sigil = wanted == null
            ? sigils.Count == 1 ? sigils[0] : throw new ApiException(400, $"give 'sigil': {name} has {listed}")
            : sigils.Find(s => Words.Key(s.Name) == Words.Key(wanted)) ?? throw new ApiException(404, $"{name} has no '{wanted}' to activate, but {listed}");
        string reason = WhyNot(sigil);
        if (reason != null)
        {
            throw new ApiException(409, $"{sigil.Name} on {name} cannot be used now: {reason}");
        }

        s_Clicked = sigil;
        Clicks.Click(sigil.Icon, sigil.Name);
        return new { done = $"activated {sigil.Name} on {name} (slot {slot.Index + 1})" };
    }
}
