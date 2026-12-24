using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using DiskCardGame;
using HarmonyLib;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>A card battle: the table as the player sees it, and the player's moves, each through the click that makes it.</summary>
internal static class Battle
{
    /// <summary>What an item or a sigil asks to aim at (BoardManager.ChooseTarget): which slots count.</summary>
    [HarmonyPatch(typeof(BoardManager), nameof(BoardManager.ChooseTarget))]
    private static class TargetWatch
    {
        private static void Prefix(List<CardSlot> validTargets) => s_Targets = validTargets;
    }

    private static List<CardSlot> s_Targets;

    private static BoardManager Board => Singleton<BoardManager>.Instance;

    private static TurnManager Turn => Singleton<TurnManager>.Instance;

    private static PlayerHand Hand => Singleton<PlayerHand>.Instance;

    private static CombatBell Bell => (Board as BoardManager3D)?.Bell;

    // ---- what the game waits for ----

    private static bool Targeting => s_Targets != null && s_Targets.Exists(s => s != null && s.CursorSelectStarted != null) &&
                                     Singleton<InteractionCursor>.Instance.CursorTypeIsForced && !Board.ChoosingSlot && !Board.ChoosingSacrifices;

    /// <summary>What aims is an item, not a sigil: only an item goes back by looking away.</summary>
    public static bool AimingItem => Singleton<ItemsManager>.Instance.ActivatingItem;

    private static bool Trading => Singleton<ViewManager>.Instance.Controller.controlMode == ViewController.ControlMode.TraderCardsForPeltsPhase;

    public static Flow.Moment Moment()
    {
        if (Turn == null || Board == null || Hand == null || Turn.Opponent == null)
        {
            return Flow.Moment.Wait("Battle", "the battle is being set up");
        }

        if (Turn.GameEnded)
        {
            return Flow.Moment.Wait("Battle", "the battle is over");
        }

        string cursor = Clicks.CursorBlock();
        if (cursor != null)
        {
            return Flow.Moment.Wait("Battle", cursor);
        }

        if (Targeting || Board.ChoosingSacrifices || Board.ChoosingSlot || Trading || Events.PickableCards().Count > 0)
        {
            List<Choice> choices = Choices(null, out string kind);
            return choices.Count > 0 ? Flow.Moment.Decide("Battle", kind, Choice.Signature(choices)) : Flow.Moment.Wait("Battle", "a choice is opening");
        }

        if (Turn.GameEnding)
        {
            return Flow.Moment.Wait("Battle", "the battle is ending");
        }

        if (Turn.IsPlayerDrawPhase)
        {
            CardDrawPiles3D piles = CardDrawPiles3D.Instance;
            return piles != null && (piles.Pile.CanDrawFromPile || piles.SidePile.CanDrawFromPile)
                ? Flow.Moment.Decide("Battle", "draw", $"{Turn.TurnNumber}/{Hand.CardsInHand.Count}")
                : Flow.Moment.Wait("Battle", "the draw phase is starting");
        }

        if (Turn.IsPlayerMainPhase && Turn.PlayerCanInitiateCombat && !Hand.PlayingLocked && !Hand.ChoosingSlot && !Singleton<ItemsManager>.Instance.ActivatingItem &&
            Singleton<GlobalTriggerHandler>.Instance.StackSize == 0 && !Turn.playerInitiatedCombat && Singleton<ViewManager>.Instance.Controller.LockState == ViewLockState.Unlocked)
        {
            return Flow.Moment.Decide("Battle", "main", $"{Turn.TurnNumber}/{Hand.CardsInHand.Count}/{Board.CardsOnBoard.Count}/{Singleton<ResourcesManager>.Instance.PlayerBones}/{Singleton<ResourcesManager>.Instance.PlayerEnergy}");
        }

        return Flow.Moment.Wait("Battle", Turn.IsPlayerTurn ? "your turn is being played out" : Turn.IsSetupPhase ? "the battle is being set up" : "the opponent's turn");
    }

    // ---- pending choices ----

    private static string SlotName(CardSlot slot) =>
        (Board.PlayerSlotsCopy.Contains(slot) ? "your" : "opponent's") + $" slot {slot.Index + 1}" + (slot.Card != null ? $": {Cards.Name(slot.Card.Info)} {slot.Card.Attack}/{slot.Card.Health}" : " (empty)");

    private static List<Choice> Choices(Glossary glossary, out string kind)
    {
        List<Choice> choices = new();
        Dictionary<string, object> Face(PlayableCard card) => card == null ? null : new Dictionary<string, object> { ["card"] = Cards.Describe(card, glossary, cost: false) };

        if (Board.ChoosingSacrifices)
        {
            kind = "sacrifice";
            choices.AddRange(Board.PlayerSlotsCopy.Where(s => s.Card != null && s.Card.CanBeSacrificed && s.Card != Board.CurrentSacrificeDemandingCard) // a sigil's own card is no blood for it
                .Select(s => Choice.Click("sacrifice", SlotName(s) + (Board.currentSacrifices.Contains(s) ? " (marked; again takes the mark off)" : ""), s)));
        }
        else if (Board.ChoosingSlot)
        {
            kind = "slot";
            if (Board.LastSelectedSlot == null && Board.currentValidSlots != null)
            {
                choices.AddRange(Board.currentValidSlots.Where(Clicks.CanClick).Select(s => Choice.Click("slot", SlotName(s), s)));
            }
        }
        else if (Targeting)
        {
            kind = "target";
            choices.AddRange(s_Targets.Where(s => s != null && s.CursorSelectStarted != null && Clicks.CanClick(s)).Select(s => Choice.Click("target", SlotName(s), s, Face(s.Card))));
        }
        else if (Trading)
        {
            kind = "trade";
            foreach (CardSlot slot in Board.OpponentSlotsCopy)
            {
                if (slot.Card != null && slot.CursorSelectStarted != null && Clicks.CanClick(slot))
                {
                    choices.Add(Choice.Click("trade", $"{Cards.Name(slot.Card.Info)} (opponent's slot {slot.Index + 1})", slot, Face(slot.Card)));
                }
            }

            for (int i = 0; i < Board.OpponentQueueSlots.Count; i++)
            {
                HighlightedInteractable slot = Board.OpponentQueueSlots[i];
                PlayableCard queued = i < Board.OpponentSlotsCopy.Count ? Board.GetCardQueuedForSlot(Board.OpponentSlotsCopy[i]) : null;
                if (queued != null && slot.CursorSelectStarted != null && Clicks.CanClick(slot))
                {
                    choices.Add(Choice.Click("trade", $"{Cards.Name(queued.Info)} (behind slot {i + 1})", slot, Face(queued)));
                }
            }
        }
        else
        {
            kind = "card";
            choices.AddRange(Events.PickableCards().Select(c => Events.CardChoice(c, "card", glossary)));
        }

        return choices;
    }

    // ---- description ----

    public static Dictionary<string, object> Describe(Glossary glossary)
    {
        Dictionary<string, object> battle = new();
        if (Turn == null || Board == null || Turn.Opponent == null || Hand == null)
        {
            return battle;
        }

        LifeManager life = Singleton<LifeManager>.Instance;
        battle["turn"] = Turn.TurnNumber;
        battle["scales"] = new
        {
            balance = life.Balance,
            damageToWin = 5 - life.Balance,
            damageToLose = 5 + life.Balance,
        };
        ResourcesManager resources = Singleton<ResourcesManager>.Instance;
        battle["bones"] = resources.PlayerBones;
        if (resources.PlayerMaxEnergy > 0 || Hand.CardsInHand.Exists(c => c.EnergyCost > 0))
        {
            battle["energy"] = $"{resources.PlayerEnergy} of {resources.PlayerMaxEnergy}"; // only mods bring it here
        }

        battle["opponent"] = Opponent(glossary);

        // Left to right as on the table: the opponent's next cards, the opponent's cards, the player's
        battle["board"] = Board.PlayerSlotsCopy.Select((slot, i) =>
        {
            CardSlot opposite = i < Board.OpponentSlotsCopy.Count ? Board.OpponentSlotsCopy[i] : null;
            PlayableCard queued = opposite != null ? Board.GetCardQueuedForSlot(opposite) : null;
            Dictionary<string, object> column = new() { ["slot"] = i + 1 };
            Cards.Put(column, "queued", queued == null ? null : Cards.Describe(queued, glossary, cost: false));
            Cards.Put(column, "opponent", opposite == null || opposite.Card == null ? null : Cards.Describe(opposite.Card, glossary, cost: false));
            if (slot.Card != null)
            {
                Dictionary<string, object> yours = Cards.Describe(slot.Card, glossary, cost: false);
                Sigils.Describe(slot.Card, yours);
                column["yours"] = yours;
            }

            Cards.Put(column, "cannonAimedAt", CannonAim(slot, opposite));
            return column;
        }).ToArray();

        battle["hand"] = Hand.CardsInHand.Select((card, i) =>
        {
            Dictionary<string, object> face = new() { ["card"] = i + 1 };
            foreach (KeyValuePair<string, object> part in Cards.Describe(card, glossary, cost: true))
            {
                face[part.Key] = part.Value;
            }

            string cannot = WhyNotPlayable(card);
            if (cannot != null)
            {
                face["cannotPlay"] = cannot;
            }

            return face;
        }).ToArray();

        CardDrawPiles3D piles = CardDrawPiles3D.Instance;
        if (piles != null && piles.Deck != null && piles.SideDeck != null)
        {
            battle["piles"] = new { deck = piles.Deck.CardsInDeck, squirrels = piles.SideDeck.CardsInDeck };
        }

        if (Targeting || Board.ChoosingSacrifices || Board.ChoosingSlot || Trading || Events.PickableCards().Count > 0)
        {
            battle["choices"] = Choice.Describe(Choices(glossary, out _));
            if (Board.ChoosingSacrifices)
            {
                PlayableCard demanding = Board.CurrentSacrificeDemandingCard;
                battle["bloodNeeded"] = demanding.OnBoard ? Sigils.BloodNeeded : demanding.Info.BloodCost;
            }
        }

        return battle;
    }

    private static object Opponent(Glossary glossary)
    {
        Opponent opponent = Turn.Opponent;
        Dictionary<string, object> about = new()
        {
            ["kind"] = opponent.OpponentType == global::DiskCardGame.Opponent.Type.Default ? "battle" : Words.Split(opponent.OpponentType.ToString()),
        };
        if (opponent.StartingLives > 1)
        {
            about["candles"] = opponent.NumLives;
        }

        if (opponent is Part1Opponent { totem: not null } part1 && part1.totem.TotemItemData != null)
        {
            TotemItemData totem = part1.totem.TotemItemData;
            about["totem"] = Cards.Totem(totem.top.prerequisites.tribe, totem.bottom.effectParams.ability, glossary);
        }

        if (opponent.OfferingSurrender)
        {
            about["offersSurrender"] = true;
        }

        return about;
    }

    /// <summary>The Royal's cannons: the marks on the slots they fire at after this turn.</summary>
    private static string CannonAim(CardSlot yours, CardSlot opposite)
    {
        if (Singleton<TurnManager>.Instance.SpecialSequencer is not PirateSkullBattleSequencer { targetIcons.Count: > 0 } cannons)
        {
            return null;
        }

        string[] aimed = new[] { cannons.cannonTargetSlots.Contains(yours) ? "yours" : null, cannons.cannonTargetSlots.Contains(opposite) ? "opponent" : null }.Where(a => a != null).ToArray();
        return aimed.Length > 0 ? string.Join(" and ", aimed) : null;
    }

    private static string WhyNotPlayable(PlayableCard card)
    {
        if (card.CanPlay())
        {
            return null;
        }

        ResourcesManager resources = Singleton<ResourcesManager>.Instance;
        if (card.Info.BonesCost > resources.PlayerBones)
        {
            return $"needs {card.Info.BonesCost} bones, you have {resources.PlayerBones}";
        }

        if (card.Info.BloodCost > Board.AvailableSacrificeValue)
        {
            return $"needs {card.Info.BloodCost} blood, your cards give {Board.AvailableSacrificeValue}";
        }

        return card.EnergyCost > resources.PlayerEnergy ? $"needs {card.EnergyCost} energy, you have {resources.PlayerEnergy}" : "no room: every slot stays taken";
    }

    // ---- moves ----

    public static object Draw(HttpRequest request)
    {
        Flow.RequireRun();
        Flow.Require("draw");
        CardDrawPiles3D piles = CardDrawPiles3D.Instance;
        string from = (request.Str("from") ?? throw new ApiException(400, "give 'from': deck or squirrels")).ToLowerInvariant();
        CardPile pile = from switch
        {
            "deck" or "main" => piles.Pile,
            "squirrels" or "squirrel" or "side" => piles.SidePile,
            _ => throw new ApiException(400, "from: deck or squirrels"),
        };
        if (!pile.CanDrawFromPile)
        {
            throw new ApiException(409, $"nothing left in the {from}");
        }

        Clicks.Click(pile, $"the {from} pile");
        return new { done = $"drew from the {from}" };
    }

    public static object EndTurn()
    {
        Flow.RequireRun();
        Flow.Require("main");
        CombatBell bell = Bell ?? throw new ApiException(409, "no bell on this table");
        if (!bell.Pressable)
        {
            bell.ManagedUpdate(); // it learns that it can be rung in its own update
        }

        Clicks.Click(bell, "the bell");
        return new { done = "rang the bell" };
    }

    private static PlayableCard FindInHand(string wanted)
    {
        List<PlayableCard> hand = Hand.CardsInHand;
        string listed = string.Join("; ", hand.Select((c, i) => $"{i + 1}: {Cards.Name(c.Info)}"));
        if (int.TryParse(wanted, out int number))
        {
            return number >= 1 && number <= hand.Count ? hand[number - 1] : throw new ApiException(404, $"no card {number} in the hand. Hand: {listed}");
        }

        string key = Words.Key(wanted);
        List<PlayableCard> matches = hand.Where(c => Words.Key(Cards.Name(c.Info)) == key).ToList();
        if (matches.Count == 0)
        {
            matches = hand.Where(c => Words.Key(Cards.Name(c.Info)).Contains(key)).ToList();
        }

        if (matches.Count == 0)
        {
            throw new ApiException(404, $"no '{wanted}' in the hand. Hand: {listed}");
        }

        // Two of a name with different sigils or numbers are different cards
        if (matches.Select(c => $"{c.Info.name}/{c.Attack}/{c.Health}/{string.Join(",", Cards.AbilitiesOf(c))}").Distinct().Count() > 1)
        {
            throw new ApiException(409, $"'{wanted}' fits more than one card; give its number. Hand: {listed}");
        }

        return matches[0];
    }

    public static CardSlot PlayerSlot(int number)
    {
        List<CardSlot> slots = Board.PlayerSlotsCopy;
        return number >= 1 && number <= slots.Count ? slots[number - 1] : throw new ApiException(400, $"slots are 1 to {slots.Count}, left to right");
    }

    /// <summary>Card, sacrifices and slot in one move: everything is checked first, so nothing is sacrificed for a play that cannot end.</summary>
    public static IEnumerator Play(HttpRequest request, Action<HttpResponse> respond)
    {
        PlayableCard card;
        CardSlot slot;
        List<CardSlot> sacrifices = new();
        string name;
        try
        {
            Flow.RequireRun();
            Flow.Require("main");
            card = FindInHand(request.Str("card") ?? throw new ApiException(400, "give 'card': its number in the hand, or its name"));
            name = Cards.Name(card.Info);
            string cannot = WhyNotPlayable(card);
            if (cannot != null)
            {
                throw new ApiException(409, $"{name}: {cannot}");
            }

            slot = PlayerSlot(request.Has("slot") ? request.Int("slot", 0) : throw new ApiException(400, "give 'slot': 1 to 4, left to right"));
            if (request.Has("sacrifices"))
            {
                Newtonsoft.Json.Linq.JToken given = request.Json["sacrifices"];
                IEnumerable<string> numbers = given is Newtonsoft.Json.Linq.JArray array ? array.Select(t => t.ToString()) : given.ToString().Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
                foreach (string number in numbers)
                {
                    sacrifices.Add(PlayerSlot(int.TryParse(number, out int n) ? n : throw new ApiException(400, "sacrifices: slot numbers")));
                }
            }

            CheckSacrifices(card, name, slot, sacrifices);
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        float deadline = Time.unscaledTime + 20f;
        string failure = Try(() => Clicks.Click(card, name));
        foreach (CardSlot sacrifice in sacrifices)
        {
            while (failure == null && !(Board.ChoosingSacrifices && Clicks.CanClick(sacrifice)) && Time.unscaledTime < deadline)
            {
                yield return null;
            }

            failure ??= Try(() => Clicks.Click(sacrifice, SlotName(sacrifice)));
            yield return null;
        }

        while (failure == null && !(Board.ChoosingSlot && Board.LastSelectedSlot == null && Board.currentValidSlots != null && Board.currentValidSlots.Contains(slot) && Clicks.CanClick(slot)) &&
               Time.unscaledTime < deadline)
        {
            yield return null;
        }

        failure ??= Try(() => Clicks.Click(slot, $"slot {slot.Index + 1}"));
        respond(failure == null
            ? HttpResponse.Json(new { done = $"played {name} in slot {slot.Index + 1}" + (sacrifices.Count > 0 ? $", sacrificing slot{(sacrifices.Count > 1 ? "s" : "")} {string.Join(", ", sacrifices.Select(s => s.Index + 1))}" : "") })
            : HttpResponse.Error(409, $"playing {name} stopped: {failure}. battle_status shows what the game waits for"));
    }

    private static void CheckSacrifices(PlayableCard card, string name, CardSlot slot, List<CardSlot> sacrifices)
    {
        int needed = card.Info.BloodCost;
        if (needed <= 0)
        {
            if (sacrifices.Count > 0)
            {
                throw new ApiException(400, $"{name} costs no blood: leave out 'sacrifices'");
            }

            if (slot.Card != null)
            {
                throw new ApiException(409, $"slot {slot.Index + 1} holds {Cards.Name(slot.Card.Info)}");
            }

            return;
        }

        string offered = string.Join("; ", Board.PlayerSlotsCopy.Where(s => s.Card != null && s.Card.CanBeSacrificed)
            .Select(s => $"slot {s.Index + 1}: {Cards.Name(s.Card.Info)}{(s.Card.HasAbility(Ability.TripleBlood) ? " (3 blood)" : "")}"));
        if (sacrifices.Count == 0)
        {
            throw new ApiException(400, $"{name} costs {needed} blood: give 'sacrifices', the slots of the cards to give up. You have {offered}");
        }

        if (sacrifices.Distinct().Count() != sacrifices.Count)
        {
            throw new ApiException(400, "sacrifices: a slot is named twice");
        }

        int value = 0;
        foreach (CardSlot sacrifice in sacrifices)
        {
            if (sacrifice.Card == null || !sacrifice.Card.CanBeSacrificed)
            {
                throw new ApiException(409, $"slot {sacrifice.Index + 1} has nothing to sacrifice. You have {offered}");
            }

            if (value >= needed)
            {
                throw new ApiException(400, $"{needed} blood is reached before slot {sacrifice.Index + 1}: leave it out");
            }

            value += sacrifice.Card.HasAbility(Ability.TripleBlood) ? 3 : 1;
        }

        if (value < needed)
        {
            throw new ApiException(409, $"{name} costs {needed} blood and those give {value}. You have {offered}");
        }

        bool survives = slot.Card != null && slot.Card.HasAbility(Ability.Sacrificial);
        if (slot.Card != null && (!sacrifices.Contains(slot) || survives))
        {
            throw new ApiException(409, $"slot {slot.Index + 1} {(survives ? "holds a card that survives its sacrifice" : "holds " + Cards.Name(slot.Card.Info))}: choose an empty slot or one you sacrifice");
        }
    }

    private static string Try(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (Exception e)
        {
            return e.Message;
        }
    }

    public static IEnumerator UseItem(HttpRequest request, Action<HttpResponse> respond)
    {
        ConsumableItemSlot slot = null;
        string name = null;
        CardSlot target = null;
        try
        {
            Flow.RequireRun();
            Flow.Require("main");
            string wanted = request.Str("item") ?? throw new ApiException(400, "give 'item': its name");
            List<ConsumableItemSlot> slots = Singleton<ItemsManager>.Instance.consumableSlots.Where(s => s.Item != null).ToList();
            slot = int.TryParse(wanted, out int number)
                ? number >= 1 && number <= slots.Count ? slots[number - 1] : null
                : slots.Find(s => Words.Key(Cards.ItemName((ConsumableItemData)s.Item.Data)).Contains(Words.Key(wanted)) || Words.Key(s.Item.Data.name) == Words.Key(wanted));
            if (slot == null)
            {
                throw new ApiException(404, $"no '{wanted}'. Items: {string.Join("; ", slots.Select((s, i) => $"{i + 1}: {Cards.ItemName((ConsumableItemData)s.Item.Data)}"))}");
            }

            name = Cards.ItemName((ConsumableItemData)slot.Item.Data);
            ConsumableItem item = (ConsumableItem)slot.Item;
            if (!item.CanActivate())
            {
                throw new ApiException(409, item.ExtraActivationPrerequisitesMet() ? $"{name} cannot be used now" : $"{name} has nothing to work on now");
            }

            if (request.Has("target"))
            {
                List<CardSlot> side = item is TargetSlotItem ? ((TargetSlotItem)item).GetValidTargets() : throw new ApiException(400, $"{name} takes no target");
                int index = request.Int("target", 0);
                bool yours = request.Str("side", "").StartsWith("y", StringComparison.OrdinalIgnoreCase);
                List<CardSlot> fits = side.Where(s => s.Index + 1 == index && (!request.Has("side") || s.IsPlayerSlot == yours)).ToList();
                target = fits.Count == 1 ? fits[0] : throw new ApiException(409, $"{name} can go to: {string.Join("; ", side.Select(SlotName))}" + (fits.Count > 1 ? ". Say 'side': yours or opponent" : ""));
            }

            Clicks.Click(slot, name);
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        if (target == null)
        {
            respond(HttpResponse.Json(new { done = $"used {name}" }));
            yield break;
        }

        float deadline = Time.unscaledTime + 15f;
        while (!(Targeting && Clicks.CanClick(target)) && Time.unscaledTime < deadline)
        {
            yield return null;
        }

        string failure = Try(() => Clicks.Click(target, SlotName(target)));
        respond(failure == null
            ? HttpResponse.Json(new { done = $"used {name} on {(target.IsPlayerSlot ? "your" : "opponent's")} slot {target.Index + 1}" })
            : HttpResponse.Error(409, $"{name} is out but not aimed: {failure}"));
    }

    public static object Choose(HttpRequest request)
    {
        Flow.RequireRun();
        Flow.Require("target", "sacrifice", "slot", "card", "trade");
        return Choice.Pick(Choices(null, out _), request.Str("choice"));
    }

    /// <summary>Take back a card or item before it is final, as looking away does.</summary>
    public static object Cancel()
    {
        Flow.RequireRun();
        Flow.Moment now = Flow.Require("target", "sacrifice", "slot");
        if (now.Awaiting == "target")
        {
            if (!AimingItem)
            {
                throw new ApiException(409, "a sigil is aiming, and only an item can be put back: choose its target (battle_choose)");
            }

            Clicks.Look(View.Default);
            return new { done = "put the item back" };
        }

        if (now.Awaiting == "slot" && Hand.ChoosingSlotCard != null && Hand.ChoosingSlotCard.Info.BloodCost > 0)
        {
            throw new ApiException(409, "the sacrifices are made: the card must be placed (battle_choose)");
        }

        bool sigil = now.Awaiting == "sacrifice" && Board.CurrentSacrificeDemandingCard.OnBoard;
        Board.cancelledPlacementWithInput = true;
        return new { done = sigil ? "called the sigil off" : "took the card back" };
    }

    /// <summary>The opponent sometimes offers to give up: accept it.</summary>
    public static object AcceptSurrender()
    {
        Flow.RequireRun();
        Flow.Require("main");
        if (Turn.Opponent is not { OfferingSurrender: true })
        {
            throw new ApiException(409, "the opponent does not offer to surrender");
        }

        Clicks.Click(LeshyAnimationController.Instance.oliveBranchInteractable, "the olive branch");
        return new { done = "took the olive branch" };
    }
}
