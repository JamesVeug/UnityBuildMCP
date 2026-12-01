using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite.Characters.Villagers;
using Eremite.Model;
using Eremite.Services;

namespace UnityMcp.Control;

/// <summary>
/// B-12: the villagers by race (professions, homeless, free), each race's resolve as its HUD race panel shows it (resolve and
/// target, the reputation threshold, every effect with its stacks and average impact, leaving), and the needs (allowed, met).
/// </summary>
internal static class VillagerTools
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

    /// <summary>The races present (with villagers), or the one a request names.</summary>
    private static List<RaceModel> Races(IGameServices game, HttpRequest request)
    {
        string name = request.Str("race");
        List<RaceModel> present = game.VillagersService.Races.Where(r => r.Value.Count > 0).Select(r => Settings.GetRace(r.Key)).Where(r => r != null).ToList();
        if (name == null)
        {
            return present.OrderBy(r => r.order).ToList();
        }

        List<RaceModel> found = Settings.Races.Where(r => r != null && (string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase) ||
                                                                          string.Equals(Text(() => r.displayName.Text), name, StringComparison.OrdinalIgnoreCase) ||
                                                                          string.Equals(Text(() => r.pluralName.Text), name, StringComparison.OrdinalIgnoreCase))).ToList();
        return found.Count > 0 ? found : throw new ApiException(404, $"no race named '{name}'");
    }

    /// <summary>GET /villagers: every race's villagers: how many, free (the default profession), homeless, by profession.</summary>
    public static object Villagers(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        IVillagersService villagers = game.VillagersService;
        string defaultProfession = Settings.DefaultProfession?.Name;
        return new
        {
            total = villagers.VillagerCount,
            free = villagers.GetDefaultProfessionAmount(),
            homeless = villagers.GetHomelessAmount(),
            note = "free: villagers with no job (the game's default profession, haulers by default); homeless: with no house",
            races = Races(game, request).Select(r =>
            {
                List<Villager> list = villagers.Races.TryGetValue(r.Name, out List<Villager> v) ? v : new List<Villager>();
                return new
                {
                    race = r.Name,
                    displayName = Text(() => r.pluralName.Text),
                    count = list.Count,
                    free = villagers.GetDefaultProfessionAmount(r.Name),
                    homeless = villagers.GetHomelessAmount(r.Name),
                    // Grouped by the shown name: two professions can share one (the Cookhouse's and the Smokehouse's are both "Cook"; 2026-11-29)
                    professions = list.Where(x => (x.state.profession ?? "") != defaultProfession)
                        .GroupBy(x => Text(() => Settings.GetProfessionModel(x.state.profession).displayName.Text) ?? x.state.profession ?? "")
                        .ToDictionary(g => g.Key, g => g.Count()),
                };
            }).ToList(),
        };
    }

    /// <summary>
    /// GET /resolve: each race's resolve as the HUD's race panel shows it: resolve and the target it moves to, the threshold above which
    /// it gives reputation (and the reputation it gives now), every resolve effect on it with how many villagers have it and the
    /// average impact, favoured, and how close it is to leaving.
    /// </summary>
    public static object Resolve(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        IResolveService resolve = game.ResolveService;
        return new
        {
            note = "resolve moves toward target; at or above threshold the race gives reputation (reputationPerMinute). effects: each with the villagers " +
                   "it touches and its average impact on the race's target, as the race panel's slots and tooltips show them. leaving: the game's progress " +
                   "toward villagers leaving (0..1) and the seconds left once it has started",
            races = Races(game, request).Select(r =>
            {
                Dictionary<ResolveEffectModel, int> effects = resolve.Effects.TryGetValue(r.Name, out var e) ? e : new Dictionary<ResolveEffectModel, int>();
                int count = game.VillagersService.GetRaceAmount(r.Name);
                return new
                {
                    race = r.Name,
                    displayName = Text(() => r.pluralName.Text),
                    villagers = count,
                    resolve = Json.R(resolve.GetResolveFor(r.Name)),
                    shown = resolve.GetRoundedResolveFor(r.Name),
                    target = resolve.PreviewTargetResolveFor(r.Name),
                    threshold = resolve.GetMinResolveForReputation(r.Name),
                    givesReputation = resolve.IsRaceReputationSource(r.Name),
                    reputationPerMinute = Json.R(resolve.GetDisplayableReputationChange(r.Name) * 60f),
                    favored = resolve.IsFavored(r.Name),
                    leaving = new
                    {
                        progress = Json.R(resolve.GetLeavingProgress(r.Name)),
                        secondsLeft = resolve.IsRaceLeaving(r.Name) ? Json.R(resolve.GetLeavingTimeLeft(r.Name)) : (float?)null,
                        willLeave = resolve.WillRaceLeave(r.Name),
                    },
                    effects = effects.Where(p => p.Value > 0 && p.Key != null)
                        .Select(p => new
                        {
                            effect = p.Key.Name,
                            displayName = Text(() => p.Key.displayName.Text),
                            description = Text(() => p.Key.description.Text),
                            resolve = p.Key.resolve,
                            villagers = p.Value,
                            averageImpact = resolve.GetRoundedAverageResolveImpact(r.Name, p.Key),
                        })
                        .OrderByDescending(x => Math.Abs(x.averageImpact)).ToList(),
                };
            }).ToList(),
        };
    }

    /// <summary>GET /needs: each race's needs: allowed (consumption control), how many villagers have it met, the goods for it, the average impact.</summary>
    public static object Needs(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        IResolveService resolve = game.ResolveService;
        INeedsService needs = game.NeedsService;
        return new
        {
            note = "met: villagers of the race with the need fulfilled, out of villagers; goods: the amount the race panel shows for it (what is in store for it); " +
                   "averageImpact: on the race's resolve, as the race panel's slot shows it; allowed: consumption control's switch",
            races = Races(game, request).Select(r => new
            {
                race = r.Name,
                displayName = Text(() => r.pluralName.Text),
                villagers = game.VillagersService.GetRaceAmount(r.Name),
                needs = r.needs.Where(n => n != null && n.isVisible).Select(n => new
                {
                    need = n.Name,
                    displayName = Text(() => n.DisplayName),
                    category = Text(() => n.category.displayName.Text),
                    good = n.referenceGood != null ? Text(() => n.referenceGood.displayName.Text) : null,
                    allowed = SafeBool(() => needs.IsPermited(r, n)),
                    met = SafeInt(() => needs.CountVillagersWithFulfilled(n, r)),
                    goods = SafeInt(() => n.presentation.GetAmountFor(r)),
                    averageImpact = SafeInt(() => n.HasFallbackEffect
                        ? resolve.GetRoundedAverageResolveImpact(r.Name, n.effect, n.fallbackEffect)
                        : resolve.GetRoundedAverageResolveImpact(r.Name, n.effect)),
                }).ToList(),
            }).ToList(),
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
