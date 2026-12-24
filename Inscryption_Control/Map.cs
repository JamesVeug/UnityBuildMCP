using System.Collections.Generic;
using System.Linq;
using DiskCardGame;

namespace UnityMcp.Control;

/// <summary>The map: the paths that are open from here, and what is ahead as far as the map shows it.</summary>
internal static class Map
{
    /// <summary>The nodes a click moves to now.</summary>
    private static List<MapNode> Choices()
    {
        MapNode at = Singleton<MapNodeManager>.Instance?.ActiveNode;
        return at == null ? new List<MapNode>() : at.connectedNodes.Where(n => n != null && Clicks.CanClick(n)).OrderBy(n => n.Data?.gridX ?? 0).ToList();
    }

    public static Flow.Moment Moment()
    {
        MapNodeManager nodes = Singleton<MapNodeManager>.Instance;
        if (nodes == null || nodes.MovingNodes)
        {
            return Flow.Moment.Wait("Map", "moving");
        }

        if (PaperGameMap.Instance != null && PaperGameMap.Instance.ChangingRegion)
        {
            return Flow.Moment.Wait("Map", "going to the next region");
        }

        if (!Flow.Run.runIntroCompleted || !Singleton<GameMap>.Instance.FullyUnrolled)
        {
            return Flow.Moment.Wait("Map", "the map is unrolling");
        }

        if (Singleton<ViewManager>.Instance.Controller.LockState == ViewLockState.Locked)
        {
            return Flow.Moment.Wait("Map", "the view is locked");
        }

        List<MapNode> choices = Choices();
        return choices.Count == 0
            ? Flow.Moment.Wait("Map", "no path is open yet")
            : Flow.Moment.Decide("Map", "path", string.Join(",", choices.Select(n => n.nodeId)));
    }

    public static Dictionary<string, object> Describe()
    {
        MapNodeManager manager = Singleton<MapNodeManager>.Instance;
        Dictionary<string, object> map = new();
        if (manager == null || manager.ActiveNode == null)
        {
            return map;
        }

        map["choices"] = Choices().Select((n, i) => new { choice = i + 1, node = n.nodeId, kind = Kind(n.Data), about = About(n.Data) }).ToArray();

        // Everything the map shows further on, row by row, left to right, with the paths between: "node: kind -> nodes after it"
        List<string> ahead = new();
        HashSet<MapNode> seen = new();
        List<MapNode> row = manager.ActiveNode.connectedNodes.Where(n => n != null).Distinct().ToList();
        while (row.Count > 0)
        {
            List<MapNode> next = new();
            foreach (MapNode node in row.OrderBy(n => n.Data?.gridX ?? 0))
            {
                if (!seen.Add(node))
                {
                    continue;
                }

                List<MapNode> to = node.connectedNodes.Where(n => n != null && n.Data != null && node.Data != null && n.Data.gridY > node.Data.gridY).OrderBy(n => n.Data.gridX).ToList();
                ahead.Add($"{node.nodeId}: {Kind(node.Data)}" + (to.Count > 0 ? $" -> {string.Join(", ", to.Select(n => n.nodeId))}" : ""));
                next.AddRange(to);
            }

            row = next.Distinct().Where(n => !seen.Contains(n)).ToList();
        }

        map["ahead"] = ahead;
        return map;
    }

    /// <summary>Go to a node: its id, the number of the choice, or its kind when only one matches.</summary>
    public static object Go(HttpRequest request)
    {
        Flow.RequireRun();
        Flow.Require("path");
        List<MapNode> choices = Choices();
        MapNode node;
        if (request.Has("node"))
        {
            node = choices.Find(n => n.nodeId == request.Int("node", -1));
        }
        else
        {
            string wanted = request.Str("choice") ?? (choices.Count == 1 ? "1" : throw new ApiException(400, "give 'choice' (1, 2, ...) or 'node' (its id)"));
            if (int.TryParse(wanted, out int number))
            {
                node = number >= 1 && number <= choices.Count ? choices[number - 1] : null;
            }
            else
            {
                List<MapNode> matches = choices.Where(n => Words.Key(Kind(n.Data)) == Words.Key(wanted)).ToList();
                if (matches.Count == 0)
                {
                    matches = choices.Where(n => Words.Key(Kind(n.Data)).Contains(Words.Key(wanted))).ToList();
                }

                node = matches.Count == 1 ? matches[0] : null;
            }
        }

        if (node == null)
        {
            throw new ApiException(404, "that is not one of the open paths: " + string.Join("; ", choices.Select((n, i) => $"{i + 1}: {Kind(n.Data)} (node {n.nodeId})")));
        }

        string kind = Kind(node.Data);
        Clicks.Click(node, kind);
        return new { done = $"went to {kind} (node {node.nodeId})" };
    }

    public static string Kind(NodeData data) => data switch
    {
        null => "unknown",
        BossBattleNodeData boss => $"boss: {Words.Split(boss.bossType.ToString().Replace("Boss", ""))}",
        TotemBattleNodeData => "totem battle",
        CardBattleNodeData => "battle",
        CardChoicesNodeData { choicesType: CardChoicesType.Random } => "card choice",
        CardChoicesNodeData cards => $"card choice by {cards.choicesType.ToString().ToLowerInvariant()}",
        CardMergeNodeData => "sigil transfer (sacrifice stones)",
        CardRemoveNodeData => "bone altar",
        CardStatBoostNodeData => "campfire",
        GainConsumablesNodeData => "backpack",
        BuildTotemNodeData => "woodcarver",
        BoulderChoiceNodeData => "prospector's boulders",
        BuyPeltsNodeData => "trapper",
        TradePeltsNodeData => "trader",
        DeckTrialNodeData => "cave trial",
        DuplicateMergeNodeData => "mycologists",
        CopyCardNodeData => "goobert",
        ChooseEyeballNodeData => "eyeballs",
        ChooseRareCardNodeData => "rare card choice",
        _ => Words.Split(data.GetType().Name.Replace("NodeData", "")),
    };

    public static string About(NodeData data) => data switch
    {
        BossBattleNodeData => "the region's boss: two candles to put out, then a rare card and the next region",
        TotemBattleNodeData => "a battle in which the opponent's totem gives a tribe a sigil",
        CardBattleNodeData => "a battle; overkill damage pays teeth",
        CardChoicesNodeData { choicesType: CardChoicesType.Cost } => "take one of three unseen cards, known only by cost",
        CardChoicesNodeData { choicesType: CardChoicesType.Tribe } => "take one of three unseen cards, known only by tribe",
        CardChoicesNodeData { choicesType: CardChoicesType.Deathcard } => "take one of three cards, one of them a death card",
        CardChoicesNodeData => "take one of three cards",
        CardMergeNodeData => "destroy one card of the deck to give its sigils to another",
        CardRemoveNodeData => "remove a card from the deck for a boon of bones",
        CardStatBoostNodeData => "raise one card's power or health; a second time is a gamble with the card",
        GainConsumablesNodeData => "take one of three items (a card instead when the item slots are full)",
        BuildTotemNodeData => "take a totem head or base; a head and a base make a totem that gives a tribe a sigil",
        BoulderChoiceNodeData => "break one of three boulders for a card",
        BuyPeltsNodeData => "buy pelts with teeth, to trade with the trader; a knife too",
        TradePeltsNodeData => "trade pelts for cards",
        DeckTrialNodeData => "pick a trial that three cards drawn from the deck must pass, for a card",
        DuplicateMergeNodeData => "fuse two copies of a card into one with both their numbers",
        CopyCardNodeData => "goobert paints a copy of a card, not always a true one",
        _ => null,
    };
}
