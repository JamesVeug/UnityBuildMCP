using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using DiskCardGame;
using HarmonyLib;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>Cheats, for testing cards, items and mods without playing up to them. Never part of an honest run.</summary>
internal static class TestAids
{
    // ---- seed ----

    /// <summary>The run's own seed is the clock; one asked for replaces it, and seeds what the game rolls unseeded (regions, map).</summary>
    [HarmonyPatch(typeof(AscensionSaveData), nameof(AscensionSaveData.NewRun))]
    private static class SeedRun
    {
        private static void Prefix()
        {
            if (s_Seed is { } seed)
            {
                UnityEngine.Random.InitState(seed);
            }
        }

        private static void Postfix(AscensionSaveData __instance)
        {
            s_SeededRun = s_Seed != null ? __instance.currentRun : null;
            __instance.currentRunSeed = s_Seed ?? __instance.currentRunSeed;
            s_Seed = null;
        }
    }

    [HarmonyPatch(typeof(MapGenerator), nameof(MapGenerator.GenerateMap))]
    private static class SeedMap
    {
        private static void Prefix()
        {
            if (s_SeededRun != null && AscensionSaveData.Data.currentRunSeed is var seed && Flow.Run != null)
            {
                UnityEngine.Random.InitState(seed + Flow.Run.regionTier * 1000);
            }
        }
    }

    private static int? s_Seed;
    private static object s_SeededRun;

    public static void SeedNextRun(int? seed) => s_Seed = seed;

    // ---- cards and items ----

    private static CardInfo FindCard(string wanted)
    {
        List<CardInfo> all = ScriptableObjectLoader<CardInfo>.AllData;
        CardInfo exact = all.Find(c => string.Equals(c.name, wanted, StringComparison.OrdinalIgnoreCase));
        if (exact != null)
        {
            return CardLoader.GetCardByName(exact.name);
        }

        string key = Words.Key(wanted);
        List<CardInfo> named = all.Where(c => Words.Key(Cards.Name(c)) == key).ToList();
        CardInfo pick = named.Find(c => c.temple == CardTemple.Nature) ?? named.FirstOrDefault();
        if (pick != null)
        {
            return CardLoader.GetCardByName(pick.name);
        }

        string[] near = all.Where(c => Words.Key(Cards.Name(c)).Contains(key) || Words.Key(c.name).Contains(key)).Select(c => $"{Cards.Name(c)} ({c.name})").Distinct().Take(12).ToArray();
        throw new ApiException(404, $"no card '{wanted}'" + (near.Length > 0 ? $". Near: {string.Join(", ", near)}" : ""));
    }

    public static IEnumerator GiveCard(HttpRequest request, Action<HttpResponse> respond)
    {
        CardInfo card = null;
        bool toHand = false;
        string failure = null;
        int status = 409;
        try
        {
            Flow.RequireRun();
            card = FindCard(request.Str("card") ?? throw new ApiException(400, "give 'card': a name"));
            foreach (string sigil in (request.Str("sigils") ?? "").Split([','], StringSplitOptions.RemoveEmptyEntries))
            {
                AbilityInfo info = ScriptableObjectLoader<AbilityInfo>.AllData.Find(a => Words.Key(Cards.SigilName(a.ability)) == Words.Key(sigil) || Words.Key(a.name) == Words.Key(sigil));
                card.Mods.Add(new CardModificationInfo(info != null ? info.ability : throw new ApiException(404, $"no sigil '{sigil}'")));
            }

            toHand = request.Str("to", "deck") == "hand";
            if (toHand)
            {
                Flow.Require("main");
            }
            else
            {
                Flow.Run.playerDeck.AddCard(card);
            }
        }
        catch (ApiException e)
        {
            failure = e.Message;
            status = e.Status;
        }

        if (failure != null)
        {
            respond(HttpResponse.Error(status, failure));
            yield break;
        }

        if (toHand)
        {
            yield return Singleton<CardSpawner>.Instance.SpawnCardToHand(card);
        }

        respond(HttpResponse.Json(new { done = $"TEST AID: put {Cards.Name(card)} into the {(toHand ? "hand" : "deck")}" }));
    }

    public static object GiveItem(HttpRequest request)
    {
        Flow.RequireRun();
        string wanted = request.Str("item") ?? throw new ApiException(400, "give 'item': a name");
        ConsumableItemData item = ItemsUtil.AllConsumables.Find(i => Words.Key(i.name) == Words.Key(wanted) || Words.Key(Cards.ItemName(i)) == Words.Key(wanted)) ??
                                  throw new ApiException(404, $"no item '{wanted}'. Items: {string.Join(", ", ItemsUtil.AllConsumables.Select(Cards.ItemName).Distinct())}");
        if (Flow.Run.consumables.Count >= Flow.Run.MaxConsumables)
        {
            throw new ApiException(409, $"all {Flow.Run.MaxConsumables} item slots are taken");
        }

        Flow.Run.consumables.Add(item.name);
        Singleton<ItemsManager>.Instance.UpdateItems();
        return new { done = $"TEST AID: gave {Cards.ItemName(item)}" };
    }

    public static object GiveTeeth(HttpRequest request)
    {
        Flow.RequireRun();
        Flow.Run.currency = Mathf.Max(0, Flow.Run.currency + request.Int("teeth", 0));
        return new { done = $"TEST AID: {Flow.Run.currency} teeth now" };
    }

    // ---- battle ----

    /// <summary>Tips the scales and rings the bell, so the game ends the battle (or the boss's phase) its own way.</summary>
    public static IEnumerator EndBattle(HttpRequest request, Action<HttpResponse> respond)
    {
        bool win = request.Bool("win", true);
        string failure = null;
        try
        {
            Flow.RequireRun();
            Flow.Require("main");
        }
        catch (ApiException e)
        {
            failure = e.Message;
        }

        if (failure != null)
        {
            respond(HttpResponse.Error(409, failure));
            yield break;
        }

        bool another = win && Singleton<TurnManager>.Instance.Opponent is Part1BossOpponent { NumLives: > 1 };
        LifeManager life = Singleton<LifeManager>.Instance;
        int damage = win ? 5 - life.Balance : 5 + life.Balance;
        yield return life.ShowDamageSequence(damage, damage, toPlayer: !win);
        yield return new WaitForSeconds(0.5f);
        try
        {
            Battle.EndTurn();
        }
        catch (ApiException)
        {
            // The scales alone ended it
        }

        respond(HttpResponse.Json(new { done = $"TEST AID: tipped the scales to {(win ? "win" : "lose")}" + (another ? "; the boss has another candle, so its next phase follows" : "") }));
    }

    // ---- events ----

    private static readonly Dictionary<string, Func<NodeData>> s_Nodes = new()
    {
        ["card_choice"] = () => new CardChoicesNodeData { choicesType = CardChoicesType.Random },
        ["card_choice_cost"] = () => new CardChoicesNodeData { choicesType = CardChoicesType.Cost },
        ["card_choice_tribe"] = () => new CardChoicesNodeData { choicesType = CardChoicesType.Tribe },
        ["rare_card"] = () => new ChooseRareCardNodeData(),
        ["sigil_transfer"] = () => new CardMergeNodeData(),
        ["bone_altar"] = () => new CardRemoveNodeData(),
        ["campfire"] = () => new CardStatBoostNodeData(),
        ["backpack"] = () => new GainConsumablesNodeData(),
        ["woodcarver"] = () => new BuildTotemNodeData(),
        ["trapper"] = () => new BuyPeltsNodeData(),
        ["trader"] = () => new TradePeltsNodeData(),
        ["cave_trial"] = () => new DeckTrialNodeData(),
        ["boulders"] = () => new BoulderChoiceNodeData(),
        ["mycologists"] = () => new DuplicateMergeNodeData(),
        ["goobert"] = () => new CopyCardNodeData(),
        ["battle"] = () => new CardBattleNodeData(),
        ["totem_battle"] = () => new TotemBattleNodeData(),
        ["boss_prospector"] = () => Boss(Opponent.Type.ProspectorBoss),
        ["boss_angler"] = () => Boss(Opponent.Type.AnglerBoss),
        ["boss_trapper"] = () => Boss(Opponent.Type.TrapperTraderBoss),
        ["boss_leshy"] = () => Boss(Opponent.Type.LeshyBoss),
        ["boss_royal"] = () => Boss(Opponent.Type.PirateSkullBoss),
    };

    private static BossBattleNodeData Boss(Opponent.Type type) => new() { bossType = type, specialBattleId = BossBattleSequencer.GetSequencerIdForBoss(type) };

    public static object Jump(HttpRequest request)
    {
        Flow.RequireRun();
        Flow.Require("path");
        string wanted = request.Str("event", "").ToLowerInvariant();
        if (!s_Nodes.TryGetValue(wanted, out Func<NodeData> create))
        {
            throw new ApiException(404, $"events: {string.Join(", ", s_Nodes.Keys)}");
        }

        NodeData node = create();
        if (node is CardBattleNodeData battle)
        {
            battle.difficulty = request.Int("difficulty", Flow.Run.regionTier * 6 + 1);
            if (node is not BossBattleNodeData)
            {
                List<EncounterBlueprintData> encounters = RunState.CurrentMapRegion.encounters;
                battle.blueprint = encounters[UnityEngine.Random.Range(0, encounters.Count)];
            }
        }

        Singleton<GameFlowManager>.Instance.TransitionToGameState(node is CardBattleNodeData ? GameState.CardBattle : GameState.SpecialCardSequence, node);
        return new { done = $"TEST AID: went to {Map.Kind(node)}; the place on the map stays the same" };
    }
}
