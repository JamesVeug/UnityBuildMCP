using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite;
using Eremite.Model;
using Eremite.Model.State;
using Eremite.Services;
using Eremite.View.HUD.Result;

namespace UnityMcp.Control;

/// <summary>
/// B-26: a settlement's record: where and how hard, how long, reputation by source, the impatience at its worst, villagers lost
/// (died, left, exiled), orders, glades and glade events, buildings, cornerstones, trade, and the score as the result screen's
/// score panel counts it (ScoreCalculator). Written into RUNS.md after each settlement played.
/// </summary>
internal static class RecordTools
{
    private static readonly Regex Tags = new("<[^>]*>", RegexOptions.Compiled);

    private static string Text(Func<string> text)
    {
        try
        {
            string value = text();
            return value == null || value.Contains("Missing key<") ? null : Regex.Replace(Tags.Replace(value, ""), @"\s+", " ").Trim();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Settings Settings => Eremite.Controller.MainController.Instance.Settings;

    /// <summary>GET /settlement/summary</summary>
    public static object Summary(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        GameStats stats = game.StateService.Stats;
        GameObjectivesState objectives = game.StateService.GameObjectives;
        IReputationService reputation = game.ReputationService;
        List<ScoreData> score = null;
        try
        {
            score = new ScoreCalculator().GetScore();
        }
        catch (Exception)
        {
            // as the result screen: the calculator may need state a running settlement lacks
        }

        return new
        {
            biome = Text(() => game.BiomeService.CurrentBiome.displayName.Text),
            difficulty = Text(() => game.BiomeService.Difficulty.GetDisplayName()),
            races = game.RacesService.Races.Select(r => r.Name).ToList(),
            calendar = new { year = game.CalendarService.Year, season = game.CalendarService.Season.ToString(), gameTime = Json.R(game.GameTimeService.Time) },
            result = objectives.hasWon ? "won" : objectives.hasLost ? "lost" : "in progress",
            reputation = new
            {
                points = Json.R(reputation.Reputation.Value),
                toWin = reputation.GetReputationToWin(),
                orders = Json.R(reputation.GetReputationGainedFrom(ReputationChangeSource.Order)),
                resolve = Json.R(reputation.GetReputationGainedFrom(ReputationChangeSource.Resolve)),
                gladeEvents = Json.R(reputation.GetReputationGainedFrom(ReputationChangeSource.Relics)),
                other = Json.R(reputation.GetReputationGainedFrom(ReputationChangeSource.Other)),
            },
            impatience = new { now = Json.R(objectives.reputationPenalty), worst = Json.R(stats.maxReputationPenalty), limit = reputation.GetReputationPenaltyToLoose() },
            villagers = new { now = game.VillagersService.Villagers.Count, died = stats.deadVillagers, left = stats.leftVillagers, exiled = stats.exiledVillagers, hungerTaken = stats.hungerGained },
            orders = new { completed = game.OrdersService.CountSuccessfullyCompletedOrders(), failed = game.OrdersService.Orders.Count(o => o.isFailed) },
            glades = new { discovered = game.StatsService.CountDiscoveredGlades(), dangerousOrWorse = game.StatsService.CountDiscoveredGlades(DangerLevel.Dangerous) },
            gladeEvents = stats.relicsResolved.Where(r => r.isGladeEvent).Select(r => r.model).ToList(),
            // The game records each kind of building once, the first time one is finished (GameStats.buildingsConstructed)
            buildingKindsBuilt = stats.buildingsConstructed.Distinct().ToList(),
            hubLevel = stats.maxHubLevel,
            difficultyScoreMultiplier = Json.R(game.BiomeService.Difficulty.scoreMultiplier),
            cornerstones = stats.cornerstonesPicked.Select(c => Text(() => Settings.GetEffect(c).DisplayName) ?? c).ToList(),
            trade = new { valueInAmber = Json.R(stats.tradeValueInAmbers), soldInAmber = Json.R(stats.goodsSoldInAmbers) },
            score = score?.Select(s => new { s.label, s.amount, s.points }).ToList(),
            scoreTotal = score?.Sum(s => s.points),
            note = "score as the result screen's score panel counts it; RUNS.md keeps one record per settlement played",
        };
    }
}
