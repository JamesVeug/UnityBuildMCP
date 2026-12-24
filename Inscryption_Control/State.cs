using System.Collections.Generic;
using System.Linq;
using DiskCardGame;

namespace UnityMcp.Control;

/// <summary>The state as the player sees it: the phase, what the game waits for, and what is on the table for it.</summary>
internal static class State
{
    public static Dictionary<string, object> Describe(bool rules) => Describe(Flow.Read(), rules);

    public static Dictionary<string, object> Describe(Flow.Moment now, bool rules)
    {
        Glossary glossary = rules ? new Glossary() : null;
        Dictionary<string, object> state = new()
        {
            ["phase"] = now.Phase,
            ["awaiting"] = now.Awaiting,
        };
        if (now.Awaiting != null)
        {
            state["next"] = Hint(now);
        }
        else
        {
            state["busy"] = now.Busy;
        }

        if (Speed.Wanted != 1f)
        {
            state["speed"] = Speed.Wanted;
        }

        if (now.Phase == "Menu")
        {
            state["menu"] = Menu.Describe(glossary);
        }
        else if (Flow.AtTable && Flow.Run != null)
        {
            state["run"] = Run(glossary, full: false);
            switch (now.Phase)
            {
                case "Map":
                    state["map"] = Map.Describe();
                    break;
                case "Battle":
                    state["battle"] = Battle.Describe(glossary);
                    break;
                case "Event":
                    state["event"] = Events.Describe(glossary);
                    break;
            }
        }

        if (glossary?.Entries != null)
        {
            state["rulebook"] = glossary.Entries;
        }

        return state;
    }

    private static RunState s_DeckOf;
    private static List<string> s_Deck;

    /// <summary>The cards that joined, left or changed in the deck since the last call; null when none did.</summary>
    public static object DeckChange()
    {
        RunState run = Flow.AtTable ? Flow.Run : null;
        if (run?.playerDeck == null)
        {
            return null;
        }

        List<string> before = ReferenceEquals(s_DeckOf, run) ? s_Deck : null;
        List<string> now = run.playerDeck.Cards.Select(Cards.Line).ToList();
        s_DeckOf = run;
        s_Deck = now;
        if (before == null)
        {
            return null;
        }

        List<string> added = Without(now, before);
        List<string> gone = Without(before, now);
        if (added.Count + gone.Count == 0)
        {
            return null;
        }

        Dictionary<string, object> change = new();
        Cards.Put(change, "added", added.Count > 0 ? added : null);
        Cards.Put(change, "gone", gone.Count > 0 ? gone : null);
        return change;
    }

    private static List<string> Without(List<string> cards, List<string> others)
    {
        List<string> left = new(cards);
        others.ForEach(c => left.Remove(c));
        return left;
    }

    /// <summary>What to do next, by tool name.</summary>
    public static string Hint(Flow.Moment now) => now.Awaiting switch
    {
        "menu" when Menu.AtRunEnd => "the run is over, menu.text says how it went: menu_click back (after a loss also retry), or run_start",
        "menu" => "run_start or run_continue; menu_click for the rest",
        "path" => "map_go to one of map.choices",
        "draw" => "battle_draw from the deck or the squirrels",
        "main" => $"battle_play_card, battle_use_item, {(Sigils.AnyReady ? "battle_activate_sigil, " : "")}or battle_end_turn (rings the bell: your cards attack)",
        "sacrifice" => "battle_choose the cards to sacrifice, or battle_cancel",
        "slot" => "battle_choose the slot to place the card",
        "target" => Battle.AimingItem ? "battle_choose the target, or battle_cancel" : "battle_choose the target",
        "card" => "battle_choose a card",
        "trade" => "battle_choose the cards to take, one pelt each",
        "choice" => "event_choose one of event.choices",
        _ => "game_status",
    };

    public static Dictionary<string, object> Run(Glossary glossary, bool full)
    {
        RunState run = Flow.Run;
        Dictionary<string, object> summary = new()
        {
            ["region"] = RegionName(),
            ["regionNumber"] = run.regionTier + 1,
            ["candles"] = $"{run.playerLives} of {run.maxPlayerLives}",
            ["teeth"] = run.currency,
            ["deckSize"] = run.playerDeck.Cards.Count,
            ["items"] = run.consumables.Select(ItemsUtil.GetConsumableByName).Where(i => i != null).Select(i => full ? Cards.Item(i, glossary) : (object)Cards.ItemName(i)).ToArray(),
        };
        if (run.totems.Count > 0)
        {
            summary["totem"] = Cards.Totem(run.totems[0].tribe, run.totems[0].ability, glossary);
        }

        if (!full)
        {
            return summary;
        }

        summary["itemSlots"] = run.MaxConsumables;
        summary["deck"] = run.playerDeck.Cards.Select(c => Cards.Describe(c, glossary)).ToArray();
        if (run.playerDeck.Boons.Count > 0)
        {
            summary["boons"] = run.playerDeck.Boons.Select(b => new
            {
                name = Words.Clean(Localization.Translate(b.displayedName)),
                text = Words.Clean(Localization.Translate(b.description)),
            }).ToArray();
        }

        if (run.totemTops.Count + run.totemBottoms.Count > 0)
        {
            summary["totemPieces"] = run.totemTops.Select(t => $"head: {t}").Concat(run.totemBottoms.Select(b => $"base: {Cards.SigilName(b)}")).ToArray();
        }

        summary["challenges"] = AscensionSaveData.Data.activeChallenges.Select(c => Words.Clean(Localization.Translate(AscensionChallengesUtil.GetInfo(c).title))).ToArray();
        return summary;
    }

    private static string RegionName()
    {
        RegionData region = RunState.CurrentMapRegion;
        return region == null ? null : Words.Split(region.name);
    }
}
