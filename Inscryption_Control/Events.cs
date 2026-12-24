using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DiskCardGame;
using HarmonyLib;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// The map's events (cards to pick, stones, campfire, trapper, ...). All of them come down to a few things on the table that can
/// be clicked, so one list of choices serves them all: what is clickable now, named after the part it plays in the event. An event
/// this does not know (a mod's) still lists what can be clicked.
/// </summary>
internal static class Events
{
    [HarmonyPatch(typeof(SpecialNodeHandler), nameof(SpecialNodeHandler.StartSpecialNodeSequence))]
    private static class EventWatch
    {
        private static void Prefix(SpecialNodeData nodeData) => s_Event = nodeData;
    }

    private static SpecialNodeData s_Event;
    private static float s_NextFlip;

    // ---- which part of the event an object plays ----

    private sealed class Role
    {
        public object Sequencer;
        public string Field;
        public int Index;
    }

    private static readonly List<(FieldInfo Field, FieldInfo[] Parts)> s_Sequencers = Sequencers();

    private static List<(FieldInfo, FieldInfo[])> Sequencers()
    {
        List<(FieldInfo, FieldInfo[])> sequencers = new();
        foreach (FieldInfo field in typeof(SpecialNodeHandler).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (!typeof(MonoBehaviour).IsAssignableFrom(field.FieldType))
            {
                continue;
            }

            List<FieldInfo> parts = new();
            for (Type type = field.FieldType; type != null && type != typeof(MonoBehaviour); type = type.BaseType)
            {
                parts.AddRange(type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .Where(f => typeof(MainInputInteractable).IsAssignableFrom(f.FieldType) ||
                                (f.FieldType.IsGenericType && typeof(IList).IsAssignableFrom(f.FieldType) && typeof(MainInputInteractable).IsAssignableFrom(f.FieldType.GetGenericArguments()[0]))));
            }

            sequencers.Add((field, parts.ToArray()));
        }

        return sequencers;
    }

    private static Dictionary<MainInputInteractable, Role> Roles()
    {
        Dictionary<MainInputInteractable, Role> roles = new();
        SpecialNodeHandler handler = Singleton<SpecialNodeHandler>.Instance;
        if (handler == null)
        {
            return roles;
        }

        foreach ((FieldInfo field, FieldInfo[] parts) in s_Sequencers)
        {
            object sequencer = field.GetValue(handler);
            if (sequencer is not MonoBehaviour behaviour || behaviour == null)
            {
                continue;
            }

            foreach (FieldInfo part in parts)
            {
                object value = part.GetValue(sequencer);
                if (value is MainInputInteractable one && one != null)
                {
                    roles[one] = new Role { Sequencer = sequencer, Field = part.Name };
                }
                else if (value is IList list)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (list[i] is MainInputInteractable item && item != null)
                        {
                            roles[item] = new Role { Sequencer = sequencer, Field = part.Name, Index = i };
                        }
                    }
                }
            }
        }

        return roles;
    }

    // ---- what can be clicked ----

    /// <summary>Cards laid out to pick one from: the deck at a stone, a tutor's search, a boon's draw.</summary>
    public static List<SelectableCard> PickableCards()
    {
        List<SelectableCard> cards = new();
        foreach (SelectableCardArray array in UnityEngine.Object.FindObjectsOfType<SelectableCardArray>())
        {
            cards.AddRange(array.displayedCards.Where(c => c != null && Clicks.CanClick(c)));
        }

        return cards;
    }

    private static bool Ignored(MainInputInteractable target) => target is PlayableCard or MapNode or CombatBell or ConsumableItemSlot or CardSlot or OpenRulebookInteractable or GramophoneInteractable
        or MushroomInteractable or BoneTokenInteractable or HoldableInteractable or StinkbugInteractable or GooDialogueInteractable or DiscoverableObjectInteractable or WolfStatueSlotInteractable or CabinInteractable or MenuSlot;

    private static bool HasEffect(MainInputInteractable target) =>
        target.CursorSelectStarted != null || target.CursorSelectEnded != null || target is ConfirmStoneButton || (target is SelectableCard card && (card.cardSelected != null || card.Flipped));

    private static List<Choice> Choices(Glossary glossary)
    {
        List<Choice> choices = new();

        // Cards laid out over the table hide the rest
        List<SelectableCard> laidOut = PickableCards();
        if (laidOut.Count > 0)
        {
            choices.AddRange(laidOut.Select(c => CardChoice(c, "deck card", glossary)));
            AddBack(choices);
            return choices;
        }

        List<SelectableCardPair> pairs = UnityEngine.Object.FindObjectsOfType<SelectableCardPair>().Where(p => Clicks.CanClick(p) && HasEffect(p)).ToList();
        if (pairs.Count > 0)
        {
            choices.AddRange(pairs.OrderBy(p => p.transform.position.x).Select(p =>
                Choice.Click("deck pair", $"the pair of {Cards.Name(p.LeftCard.Info)}", p, new Dictionary<string, object>
                {
                    ["cards"] = new[] { Cards.Describe(p.LeftCard.Info, glossary), Cards.Describe(p.RightCard.Info, glossary) },
                })));
            AddBack(choices);
            return choices;
        }

        Dictionary<MainInputInteractable, Role> roles = Roles();
        IEnumerable<MainInputInteractable> targets = UnityEngine.Object.FindObjectsOfType<MainInputInteractable>().Where(t => !Ignored(t) && Clicks.CanClick(t) && HasEffect(t));
        foreach (MainInputInteractable target in targets.OrderBy(t => Order(t, roles)).ThenBy(t => t.transform.position.x).ThenBy(t => t.GetInstanceID()))
        {
            roles.TryGetValue(target, out Role role);
            if (role == null && !Belongs(target))
            {
                continue;
            }

            Choice choice = Name(target, role, glossary);
            if (choice != null)
            {
                choices.Add(choice);
            }
        }

        return choices;
    }

    /// <summary>
    /// Whether something no event names is part of this one. The game's own events make only cards and items on the fly; the
    /// rest is scenery (the trapper's loose teeth, the cabin's figurines). A mod's event may use anything that is in sight.
    /// </summary>
    private static bool Belongs(MainInputInteractable target) =>
        target is SelectableCard or SelectableItemSlot || (s_Event != null && s_Event.GetType().Assembly != typeof(SpecialNodeData).Assembly && InSight(target));

    private static bool InSight(MainInputInteractable target)
    {
        Camera camera = Singleton<ViewManager>.Instance.CameraParent.GetComponentInChildren<Camera>();
        if (camera == null)
        {
            return true;
        }

        Vector3 at = camera.WorldToViewportPoint(target.transform.position);
        return at.z is > 0f and < 15f && at.x is > 0f and < 1f && at.y is > 0f and < 1f;
    }

    private static void AddBack(List<Choice> choices)
    {
        ViewManager views = Singleton<ViewManager>.Instance;
        if (views.Controller.LockState != ViewLockState.Locked && ProgressionData.LearnedMechanic(MechanicsConcept.CardMerging) && views.Controller.CurrentControlModeAllowsView(View.CardMergeSlots))
        {
            choices.Add(new Choice { Kind = "back", Label = "back: pick no card", Act = () => Clicks.Look(View.CardMergeSlots) });
        }
    }

    /// <summary>What to pick first, then what confirms, then what leaves.</summary>
    private static int Order(MainInputInteractable target, Dictionary<MainInputInteractable, Role> roles) =>
        target is ConfirmStoneButton ? 1 : roles.TryGetValue(target, out Role role) && role.Field is "purchasedPile" or "rerollInteractable" or "retrieveCardInteractable" or "returnToInventoryInteractable" ? 2 : 0;

    private static Choice Name(MainInputInteractable target, Role role, Glossary glossary)
    {
        switch (target)
        {
            case CardPile pile:
                return role?.Field == "purchasedPile" ? Choice.Click("leave", "leave the trapper", pile) : null; // the other piles only show the deck
            case SelectCardFromDeckSlot slot:
                return Slot(slot, role, glossary);
            case ConfirmStoneButton stone:
                return Choice.Click("confirm", Confirm(role), stone);
            case SelectableItemSlot item:
                return item.Item == null || !item.Selectable ? null : ItemChoice(item, role, glossary);
            case EyeballInteractable:
                return Choice.Click("eyeball", $"eyeball {(role?.Index ?? 0) + 1}", target);
            case SelectableCard card:
                return CardOf(card, role, glossary);
        }

        string label = role?.Field switch
        {
            "rerollInteractable" => "the clover: replace all the cards, once",
            "retrieveCardInteractable" => "pull the card away from the fire",
            "purchaseKnifeInteractable" => $"buy the trapper's knife (an item) for 7 teeth{Short(7)}",
            "returnToInventoryInteractable" => "put the totem pieces back",
            _ => Words.Split(target.name.Replace("(Clone)", "")),
        };
        return Choice.Click(role?.Field switch
        {
            "rerollInteractable" => "reroll",
            "retrieveCardInteractable" => "leave",
            "returnToInventoryInteractable" => "back",
            "purchaseKnifeInteractable" => "buy",
            _ => "other",
        }, label, target);
    }

    private static Choice Slot(SelectCardFromDeckSlot slot, Role role, Glossary glossary)
    {
        string purpose = role?.Sequencer switch
        {
            CardMergeSequencer when role.Field == "sacrificeSlot" => "the card to destroy, for its sigils",
            CardMergeSequencer => "the card that gets the sigils",
            CardRemoveSequencer => "the card to remove from the deck",
            CardStatBoostSequencer campfire => $"the card to warm: {Boost(campfire)}",
            CopyCardSequencer => "the card to have copied",
            DuplicateMergeSequencer => "the two copies to fuse",
            _ => "a card from the deck",
        };
        return slot.Card == null
            ? Choice.Click("pick from deck", $"pick {purpose}", slot)
            : Choice.Click("pick from deck", $"pick another: {purpose} (now {Cards.Name(slot.Card.Info)})", slot, new Dictionary<string, object> { ["card"] = Cards.Describe(slot.Card.Info, glossary) });
    }

    private static string Boost(CardStatBoostSequencer campfire)
    {
        bool attack = campfire.selectionSlot.specificRenderers.Count > 0 && campfire.selectionSlot.specificRenderers[0].material.mainTexture == campfire.attackModSlotTexture;
        return attack ? "+1 power" : "+2 health";
    }

    private static string Confirm(Role role)
    {
        static string On(SelectCardFromDeckSlot slot) => slot == null || slot.Card == null ? "?" : Cards.Name(slot.Card.Info);
        return role?.Sequencer switch
        {
            CardMergeSequencer merge => $"confirm: destroy {On(merge.sacrificeSlot)} and give its sigils to {On(merge.hostSlot)}",
            CardRemoveSequencer remove => $"confirm: remove {On(remove.sacrificeSlot)} from the deck",
            CardStatBoostSequencer campfire when campfire.retrieveCardInteractable.gameObject.activeInHierarchy => $"push your luck: warm {On(campfire.selectionSlot)} again ({Boost(campfire)}), or lose it",
            CardStatBoostSequencer campfire => $"confirm: warm {On(campfire.selectionSlot)} ({Boost(campfire)})",
            CopyCardSequencer copy => $"confirm: have {On(copy.selectionSlot)} copied",
            DuplicateMergeSequencer merge => $"confirm: fuse the two {On(merge.selectionSlot)}",
            _ => "confirm",
        };
    }

    private static Choice ItemChoice(SelectableItemSlot slot, Role role, Glossary glossary)
    {
        Dictionary<string, object> item = Cards.Item(slot.Item.Data, glossary);
        string name = slot.Item.Data is TotemItemData ? $"the totem ({item["tribe"]} cards get {item["gives"]})" : (string)item["name"];
        return role?.Field switch
        {
            "completeTotemSlot" => Choice.Click("confirm", $"keep {name}", slot),
            "inventorySlots" => Choice.Click("totem piece", $"use {name}", slot),
            _ => Choice.Click("item", $"take {name}", slot),
        };
    }

    private static string Short(int price) => Flow.Run.currency < price ? $" (you have {Flow.Run.currency})" : "";

    private static Choice CardOf(SelectableCard card, Role role, Glossary glossary)
    {
        switch (role?.Sequencer)
        {
            case BuyPeltsSequencer trapper when role.Field == "peltsForSale":
                int price = trapper.PeltPrices[Mathf.Clamp(role.Index, 0, 2)];
                return Choice.Click("buy", $"buy {Cards.Name(card.Info)} for {price} teeth{Short(price)}", card);
            case BoulderChoiceSequencer when card.Info != null && card.Info.name == "Boulder":
                return Choice.Click("boulder", $"boulder {role.Index + 1}", card);
            case DeckTrialSequencer trials when role.Index < trials.trialChoices.Count:
                DeckTrialSequencer.Trial trial = trials.trialChoices[role.Index];
                return Choice.Click("trial", $"trial of {Words.Clean(trial.GetTypeStringLocalized())}", card, new Dictionary<string, object> { ["about"] = Words.Clean(string.Format(Localization.Translate(trial.description), trial.threshold)) });
            case TradePeltsSequencer:
                return CardChoice(card, "trade a pelt for", glossary);
        }

        return CardChoice(card, "card", glossary);
    }

    public static Choice CardChoice(SelectableCard card, string kind, Glossary glossary)
    {
        if (card.FaceDown || card.Info == null)
        {
            string label = card.ChoiceInfo switch
            {
                { resourceType: ResourceType.Blood } cost => $"an unseen card that costs {cost.resourceAmount} blood",
                { resourceType: ResourceType.Bone } => "an unseen card that costs bones",
                { CardInfo: null } choice when choice.tribe != Tribe.None => $"an unseen {choice.tribe} card",
                { isDeathcardChoice: true } => "a face-down death card",
                _ => "a face-down card",
            };
            return Choice.Click(kind, label, card);
        }

        return Choice.Click(kind, Cards.Name(card.Info), card, new Dictionary<string, object> { ["card"] = Cards.Describe(card.Info, glossary) });
    }

    // ---- state ----

    public static Flow.Moment Moment()
    {
        string cursor = Clicks.CursorBlock();
        if (cursor != null)
        {
            return Flow.Moment.Wait("Event", cursor);
        }

        if (FaceDownCards().Count > 0)
        {
            return Flow.Moment.Wait("Event", "the cards are being turned over");
        }

        // The old cards can still be clicked for a moment after the clover
        if (UnityEngine.Object.FindObjectsOfType<CardSingleChoicesSequencer>().Any(s => s.choicesRerolled && s.chosenReward == null))
        {
            return Flow.Moment.Wait("Event", "the clover is replacing the cards");
        }

        List<Choice> choices = Choices(null);
        return choices.Count == 0
            ? Flow.Moment.Wait("Event", "nothing to choose yet")
            : Flow.Moment.Decide("Event", "choice", Choice.Signature(choices));
    }

    public static Dictionary<string, object> Describe(Glossary glossary)
    {
        Dictionary<string, object> now = new();
        Cards.Put(now, "kind", s_Event == null ? null : Map.Kind(s_Event));
        Cards.Put(now, "about", s_Event == null ? null : Map.About(s_Event));
        if (s_Event is TradePeltsNodeData && Singleton<SpecialNodeHandler>.Instance is { } handler && handler.tradePeltsSequencer != null)
        {
            now["pelts"] = handler.tradePeltsSequencer.peltCards.Count(p => p != null);
        }

        now["choices"] = Clicks.CursorBlock() == null ? Choice.Describe(Choices(glossary)) : Array.Empty<object>();
        return now;
    }

    /// <summary>Cards dealt face down whose first click only turns them over.</summary>
    private static List<SelectableCard> FaceDownCards() =>
        UnityEngine.Object.FindObjectsOfType<SelectableCard>().Where(c => c.Flipped && Clicks.CanClick(c)).OrderBy(c => c.transform.position.x).ToList();

    /// <summary>Every frame: turns over the cards of an event one after another, since looking costs nothing and is always done first.</summary>
    public static void Update()
    {
        if (Time.unscaledTime < s_NextFlip || !Flow.AtTable || Singleton<GameFlowManager>.Instance.CurrentGameState != GameState.SpecialCardSequence || Dialogue.WaitingForClick)
        {
            return;
        }

        s_NextFlip = Time.unscaledTime + 0.25f;
        if (Clicks.CursorBlock() == null && Singleton<ViewManager>.Instance.Controller.LockState != ViewLockState.Locked)
        {
            SelectableCard card = FaceDownCards().FirstOrDefault();
            if (card != null)
            {
                Clicks.Click(card, "a face-down card");
            }
        }
    }

    public static object Choose(HttpRequest request)
    {
        Flow.RequireRun();
        Flow.Require("choice");
        return Choice.Pick(Choices(null), request.Str("choice"));
    }
}
