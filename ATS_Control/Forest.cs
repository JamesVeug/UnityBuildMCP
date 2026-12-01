using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite.Model;
using Eremite.Model.Configs;
using Eremite.Model.State;
using Eremite.Services;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// B-15: the forest: hostility as its HUD tooltip shows it (level, points to the next, each source's points in the game's words),
/// the forest mysteries this settlement drew (which are in force, which each hostility level adds), and the glades still
/// undiscovered (size, danger, distance; what is inside only when an effect lets the player see it).
/// </summary>
internal static class ForestTools
{
    private static readonly Regex Tags = new("<[^>]*>", RegexOptions.Compiled);

    private static string Text(Func<string> text)
    {
        try
        {
            string value = text();
            return string.IsNullOrEmpty(value) || value.Contains("Missing key<") ? null : Regex.Replace(Tags.Replace(value, ""), @"\s+", " ").Trim();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>GET /hostility: level, points and what the next level takes, the multiplier, and each source as the HUD tooltip lists it.</summary>
    public static object Hostility(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        IHostilityService hostility = game.HostilityService;
        HostilityState state = game.StateService.Hostility;
        BiomeHostilityConfig config = game.BiomeService.CurrentBiome.hostility;
        return new
        {
            level = state.level,
            points = state.points,
            forNextLevel = hostility.GetPointsForNextLevel(),
            leftToNextLevel = hostility.GetPointsLeftToNextLevel(),
            maxLevel = hostility.IsMaxLevel(),
            multiplier = Json.R(hostility.GetMultiplier()),
            // The tooltip's line for the resolve penalty each level brings
            resolvePenalty = Text(() => string.Format(TextsGatekeeperText(config.resolveEffectFormatedDescription.key), game.EffectsService.GetResolveFor(config.resolveEffect) * state.level)),
            note = "sources: as the hostility tooltip lists them, in its order: the game's label (how many, points each), and the points they add now",
            sources = config.sources
                .Where(c => state.sources != null && state.sources.ContainsKey(c.source))
                .Select(c =>
                {
                    HostilitySourceState s = state.sources[c.source];
                    return new
                    {
                        source = c.source.ToString(),
                        label = Text(() => string.Format(TextsGatekeeperText(config.GetLabelFor(c.source).key), s.sourceAmount, hostility.GetPointsForEachSource(c.source), config.GetAmountFor(c.source))),
                        count = s.sourceAmount,
                        points = s.points,
                    };
                }).ToList(),
        };
    }

    private static string TextsGatekeeperText(string key) => Eremite.Services.TextsGatekeeper.GetText(key);

    /// <summary>
    /// GET /forest_mysteries: the seasonal effects this settlement drew (HostilityService.All...Effects): each with its season, whether it
    /// helps, the hostility level that brings it, whether that level is reached, and those in force now.
    /// </summary>
    public static object Mysteries(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        IHostilityService hostility = game.HostilityService;
        ISeasonEffectsService seasons = game.SeasonEffectsService;
        HashSet<string> current = new(hostility.CurrentSimpleEffects.Select(e => e.Name).Concat(hostility.CurrentConditionalEffects.Select(e => e.Name)));
        object Row(ISeasonalEffectModel e, string name, bool reached) => new
        {
            mystery = name,
            displayName = Text(() => e.DisplayName),
            description = Text(() => e.Description),
            season = e.Season.ToString(),
            positive = SafeBool(() => e.IsPositive),
            hostilityLevel = SafeInt(() => seasons.GetMinHostility(e)),
            reached,
            // HostilityService.Current... holds those the hostility level has reached; one acts in its own season
            actsNow = current.Contains(name) && e.Season == game.CalendarService.Season,
            charging = SafeBool(() => seasons.IsCharging(name)),
        };

        List<object> all = hostility.AllSimpleEffects.Select(e => Row(e, e.Name, SafeBool(() => seasons.IsReached(e)) == true))
            .Concat(hostility.AllConditionalEffects.Select(e => Row(e, e.Name, SafeBool(() => seasons.IsReached(e)) == true)))
            .ToList();
        return new
        {
            hostilityLevel = game.StateService.Hostility.level,
            season = game.CalendarService.Season.ToString(),
            note = "the forest mysteries this settlement drew: each comes in at its hostility level (reached) and acts in its season (actsNow). " +
                   "positive ones are the settlement's boons, the others its threats",
            mysteries = all,
        };
    }

    /// <summary>GET /glades: the glades still undiscovered: size, danger, distance from the hearth, the middle field; contents only where the player may see them.</summary>
    public static object Glades(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        IGladesService glades = game.GladesService;
        bool info = game.EffectsService.GladeInfo.Value;
        bool dangerInfo = game.EffectsService.DangerousGladeInfo.Value;
        int limit = Math.Max(1, request.Int("limit", 20));
        var list = glades.Glades.Where(g => g != null).Select(g =>
        {
            Vector2Int middle = glades.GetCenterField(g);
            DangerLevel danger = glades.GetDangerLevel(g);
            bool showContents = info && (danger == DangerLevel.None || dangerInfo);
            return new
            {
                glade = g.model,
                fields = g.fields.Count,
                danger = danger.ToString(),
                distance = Json.R(glades.GetDistanceToOrigin(g)),
                middle = new { x = middle.x, y = middle.y },
                contents = showContents
                    ? new
                    {
                        events = g.relics?.Select(r => r.name).ToList(),
                        rewards = g.rewards?.Select(r => r.name).ToList(),
                        deposits = g.deposits?.Select(d => d.model).ToList(),
                        buildings = g.buildings?.Select(b => b.name).ToList(),
                        springs = g.springs?.Count,
                        lakes = g.lakes?.Count,
                        ore = g.ore?.Count,
                    }
                    : null,
            };
        }).OrderBy(g => g.distance).ToList();
        return new
        {
            undiscovered = list.Count,
            byDanger = list.GroupBy(g => g.danger).ToDictionary(g => g.Key, g => g.Count()),
            contentsVisible = info,
            note = "nearest the hearth first; danger: None (small and safe), Negative, Dangerous, Forbidden, as the glade's marker shows it. contents are " +
                   "hidden as they are from the player, unless an effect reveals them (contentsVisible)",
            glades = list.Take(limit).ToList(),
        };
    }

    private static bool? SafeBool(Func<bool> f)
    {
        try
        {
            return f();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static int? SafeInt(Func<int> f)
    {
        try
        {
            return f();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
