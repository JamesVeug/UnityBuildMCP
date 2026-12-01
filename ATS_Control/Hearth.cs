using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite;
using Eremite.Buildings;
using Eremite.Model;
using Eremite.Services;

namespace UnityMcp.Control;

/// <summary>
/// B-24: the hearth as its panel shows it: the fire (burning time left, low, the last fuel), the fuels with whether each may burn and
/// its priority (the fuels panel's toggles and plus/minus, kept in the settlement's preferences by HearthService), the firekeeper, the
/// hub level and what the next one takes (the hub panel's counts within the hearth's range), and the sacrifices (each recipe's good per
/// minute, level, maximum), set as the sacrifice button's picker sets them (Hearth.SetSacrificeEffectLevel).
/// </summary>
internal static class HearthTools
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

    private static string GoodName(string good) => Text(() => Settings.GetGood(good).displayName.Text) ?? good;

    private static Hearth Find(IGameServices game, HttpRequest request)
    {
        if (request.Has("id"))
        {
            int id = request.Int("id", 0);
            return game.BuildingsService.Hearths.TryGetValue(id, out Hearth h) && h != null ? h : throw new ApiException(404, $"no hearth with id {id}");
        }

        return game.BuildingsService.GetMainHearth() ?? throw new ApiException(409, "no hearth");
    }

    private static object Hub(IGameServices game, Hearth h)
    {
        HubTier[] tiers = Settings.hubsTiers;
        int unlocked = Eremite.Controller.MetaController.Instance.MetaServices.MetaPerksService.GetUnlockedHubs();
        int index = h.state.hubIndex;
        HubTier next = index + 1 < unlocked && index + 1 < tiers.Length ? tiers[index + 1] : null;
        int population = game.BuildingsService.Houses.Values.Where(x => x.IsFinished() && h.IsInRange(x)).Sum(x => x.state.residents.Count);
        int institutions = game.BuildingsService.Institutions.Values.Count(x => x.IsFinished() && h.IsInRange(x));
        return new
        {
            level = index + 1,
            unlockedLevels = unlocked,
            next = next == null ? null : new
            {
                level = index + 2,
                population = new { have = population, need = next.minPopulation },
                institutions = next.minInstitutions > 0 ? new { have = institutions, need = next.minInstitutions } : null,
                decorations = next.decorations.Where(d => d.amount > 0).Select(d => new
                {
                    tier = Text(() => d.tier.displayName.Text),
                    have = game.BuildingsService.Decorations.Values.Where(x => x.IsFinished() && x.model.hasDecorationTier && x.model.tier == d.tier && h.IsInRange(x)).Sum(x => x.model.decorationScore),
                    need = d.amount,
                }).ToList(),
            },
            note = next == null ? (index + 1 >= tiers.Length ? "the last level" : "the next level is not unlocked on this profile") : "counted within the hearth's range, as its hub panel counts them",
        };
    }

    private static object Describe(IGameServices game, Hearth h)
    {
        IHearthService service = game.HearthService;
        return new
        {
            id = h.Id,
            hearth = h.ModelName,
            main = h.IsMainHearth(),
            fire = new
            {
                on = h.IsFireOn(),
                low = h.IsFireLow(),
                burningTimeLeft = Json.R(h.state.burningTimeLeft),
                lastFuel = h.state.lastFuel.name != null ? GoodName(h.state.lastFuel.name) : null,
            },
            fuels = Settings.Goods.Where(g => g.canBeBurned).OrderByDescending(g => service.GetPriority(g.Name)).Select(g => new
            {
                good = g.Name,
                displayName = Text(() => g.displayName.Text),
                allowed = service.CanBeBurned(g.Name),
                priority = service.GetPriority(g.Name),
                burningTime = Json.R(game.EffectsService.GetBurningTime(g)),
                inStorage = game.StorageService.Main.GetAmount(g.Name),
            }).ToList(),
            firekeepers = BuildingTools.Workers(game, h),
            hub = Hub(game, h),
            sacrifices = h.state.sacrificeRecipes.Select(s =>
            {
                HearthSacrificeRecipeModel m = h.GetModel(s);
                return new
                {
                    recipe = s.model,
                    displayName = Text(() => m.displayName.Text),
                    description = Text(() => m.description.Text),
                    good = m.goodPerMin.Name,
                    perMinute = m.goodPerMin.amount,
                    inStorage = game.StorageService.Main.GetAmount(m.goodPerMin.Name),
                    level = h.GetEffectLevel(s),
                    maxLevel = h.GetMaxLevelFor(s),
                    effect = Text(() => m.effect.Description),
                };
            }).ToList(),
            stopSacrificesAfterStorm = h.state.stopSacrificeAfterStorm,
            corruption = h.state.corruption > 0 ? Json.R(h.state.corruption) : (float?)null,
        };
    }

    /// <summary>GET /hearth: the main hearth ({id} another) as its panel shows it.</summary>
    public static object Status(HttpRequest request) => Describe(State.RequireGame(), Find(State.RequireGame(), request));

    /// <summary>POST /hearth/fuel: a fuel {good} allowed or not ({allowed}, the fuels panel's toggle) and its {priority} (0 to 3).</summary>
    public static object Fuel(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Profiles.RequireTestProfile(request, "changing the hearth's fuels");
        ConstructionTools.RequireInput();
        GoodModel good = Data.FindGood(request.Str("good") ?? throw new ApiException(400, "give {good}"));
        if (!good.canBeBurned)
        {
            throw new ApiException(409, $"{good.Name} cannot be burned: " + string.Join(", ", Settings.Goods.Where(g => g.canBeBurned).Select(g => g.Name)));
        }

        if (request.Has("allowed") && request.Bool("allowed", true) != game.HearthService.CanBeBurned(good.Name))
        {
            game.HearthService.SetCanBeBurned(good.Name, request.Bool("allowed", true));
        }

        if (request.Has("priority"))
        {
            // The plus and minus step it one at a time between 0 and 3 (HearthFuelPrioPanel)
            game.HearthService.SetPriority(good.Name, Math.Max(0, Math.Min(3, request.Int("priority", 0))));
        }

        return new { good = good.Name, allowed = game.HearthService.CanBeBurned(good.Name), priority = game.HearthService.GetPriority(good.Name) };
    }

    /// <summary>POST /hearth/sacrifice: a sacrifice {recipe} (model, display name or its good) set to {level} (0 stops it) as its button's picker does.</summary>
    public static object Sacrifice(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Profiles.RequireTestProfile(request, "setting a sacrifice");
        ConstructionTools.RequireInput();
        Hearth h = Find(game, request);
        string name = request.Str("recipe") ?? throw new ApiException(400, "give {recipe} (hearth_status's sacrifices) and {level}");
        HearthSacrificeState s = h.state.sacrificeRecipes.FirstOrDefault(r => string.Equals(r.model, name, StringComparison.OrdinalIgnoreCase) ||
                                                                            string.Equals(Text(() => h.GetModel(r).displayName.Text), name, StringComparison.OrdinalIgnoreCase) ||
                                                                            string.Equals(h.GetModel(r).goodPerMin.Name, name, StringComparison.OrdinalIgnoreCase) ||
                                                                            string.Equals(GoodName(h.GetModel(r).goodPerMin.Name), name, StringComparison.OrdinalIgnoreCase))
                                 ?? throw new ApiException(404, $"no sacrifice '{name}': " + string.Join(", ", h.state.sacrificeRecipes.Select(r => r.model)));
        int level = request.Int("level", 1);
        int max = h.GetMaxLevelFor(s);
        if (level < 0 || level > max)
        {
            throw new ApiException(400, $"level {level}: 0 to {max}");
        }

        // The button's picker (HearthEffectButton.OnValueChanged): starting one takes level 1 first and needs its good in storage
        if (level > 0 && !h.IsSacrificeEffectEnabled(s))
        {
            if (!h.HaveGoodsFor(s))
            {
                throw new ApiException(409, $"no {GoodName(h.GetModel(s).goodPerMin.Name)} in storage to start this sacrifice");
            }

            h.SetSacrificeEffectLevel(s, 1);
        }

        if (level != h.GetEffectLevel(s))
        {
            h.SetSacrificeEffectLevel(s, level);
        }

        return new { recipe = s.model, level = h.GetEffectLevel(s), maxLevel = max, active = s.active };
    }
}
