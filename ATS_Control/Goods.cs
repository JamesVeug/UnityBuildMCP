using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite.Model;
using Eremite.Model.State;
using Eremite.Services;
using Eremite.View.Trends;
using TMPro;

namespace UnityMcp.Control;

/// <summary>
/// B-13: the goods in store with what was made and used per minute, read from the game's trends (TrendsService: the amount every
/// 10 s for 30 minutes, every storage operation for the last 30 ticks), and how long food and fuel last at that rate.
/// </summary>
internal static class GoodsTools
{
    private const int OperationTicks = 30; // TrendsService.operationsHistory
    private const float TickSeconds = 10f; // TrendsService.updateInterval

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

    /// <summary>The ticks the operations cover (fewer early in a settlement), and the seconds they span.</summary>
    private static (int ticks, float seconds) Window(TrendsState trends)
    {
        int ticks = Math.Max(1, Math.Min(trends.totalTicks, OperationTicks));
        return (ticks, ticks * TickSeconds);
    }

    private static List<StorageOperation> Operations(TrendsState trends, string good) =>
        trends.goodsOperations.TryGetValue(good, out List<StorageOperation> list) ? list : new List<StorageOperation>();

    /// <summary>The operations a rate counts: all but the settlement's starting goods (a one-off at its start, not a flow).</summary>
    private static IEnumerable<StorageOperation> Flow(IEnumerable<StorageOperation> ops) => ops.Where(o => o.type != StorageOperationType.InitialCaravan);

    private static float PerMinute(int amount, float seconds) => Json.R(amount * 60f / seconds);

    /// <summary>Food and the hearth's fuel over the trends' window: stored, eaten or burned, per minute.</summary>
    internal sealed class Supply
    {
        public int FoodStored, Eaten, FuelStored, Burned;
        public float EatenPerMinute, BurnedPerMinute;
        public List<GoodModel> Fuels;

        public float? FoodMinutesLeft => Eaten > 0 ? Json.R(FoodStored / EatenPerMinute) : null;
        public float? FuelMinutesLeft => Burned > 0 ? Json.R(FuelStored / BurnedPerMinute) : null;
    }

    /// <summary>Food: what the villagers eat (the game's AllFood); fuel: what the hearth may burn (its allowed fuels).</summary>
    internal static Supply Supplies(IGameServices game)
    {
        TrendsState trends = game.StateService.Trends;
        (int _, float seconds) = Window(trends);
        GoodModel[] food = game.GoodsService.AllFood ?? [];
        List<GoodModel> fuels = (game.GoodsService.Fuels ?? []).Where(f => SafeBool(() => game.HearthService.CanBeBurned(f.Name)) == true).ToList();
        Supply s = new()
        {
            FoodStored = game.GoodsService.CountStoredFood(),
            Eaten = -food.Sum(f => Operations(trends, f.Name).Where(o => o.amount < 0 && o.type == StorageOperationType.Consumption).Sum(o => o.amount)),
            Fuels = fuels,
            FuelStored = fuels.Sum(f => game.StorageService.GetAmount(f.Name)),
            Burned = -fuels.Sum(f => Operations(trends, f.Name).Where(o => o.amount < 0 && o.type == StorageOperationType.HearthFire).Sum(o => o.amount)),
        };
        s.EatenPerMinute = s.Eaten * 60f / seconds;
        s.BurnedPerMinute = s.Burned * 60f / seconds;
        return s;
    }

    /// <summary>GET /goods: every good in store by category, made and used per minute, and food and fuel with the minutes they last.</summary>
    public static object Status(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        TrendsState trends = game.StateService.Trends;
        string goodName = request.Str("good");
        if (goodName != null)
        {
            return Detail(game, trends, goodName);
        }

        (int ticks, float seconds) = Window(trends);
        string category = request.Str("category");
        IEnumerable<string> names = game.StorageService.Main.Goods.goods.Where(g => g.Value > 0).Select(g => g.Key)
            .Concat(trends.goodsOperations.Where(p => p.Value.Count > 0).Select(p => p.Key)).Distinct();
        var goods = names.Select(n => Settings.GetGood(n)).Where(g => g != null)
            .Where(g => category == null || (Text(() => g.category.displayName.Text) ?? "").IndexOf(category, StringComparison.OrdinalIgnoreCase) >= 0)
            .Select(g =>
            {
                List<StorageOperation> ops = Flow(Operations(trends, g.Name)).ToList();
                return new
                {
                    model = g,
                    good = g.Name,
                    displayName = Text(() => g.displayName.Text),
                    category = Text(() => g.category.displayName.Text),
                    amount = game.StorageService.GetAmount(g.Name),
                    madePerMinute = PerMinute(ops.Where(o => o.amount > 0).Sum(o => o.amount), seconds),
                    usedPerMinute = PerMinute(-ops.Where(o => o.amount < 0).Sum(o => o.amount), seconds),
                };
            }).ToList();

        Supply s = Supplies(game);
        List<GoodModel> fuels = s.Fuels;
        int foodStored = s.FoodStored, fuelStored = s.FuelStored, eaten = s.Eaten, burned = s.Burned;
        float eatenPerMinute = s.EatenPerMinute, burnedPerMinute = s.BurnedPerMinute;
        return new
        {
            windowSeconds = Json.R(seconds),
            note = "made / used per minute: the storage operations of the last window (the starting goods left out) (the trends popup keeps 30 ticks of 10 s); amount: in the settlement's " +
                   "storage. goods_status {good} lists one good's operations tick by tick with the game's words for their source",
            food = new
            {
                stored = foodStored,
                eatenPerMinute = Json.R(eatenPerMinute),
                minutesLeft = eaten > 0 ? Json.R(foodStored / eatenPerMinute) : (float?)null,
            },
            fuel = new
            {
                allowed = fuels.Select(f => Text(() => f.displayName.Text)).ToList(),
                stored = fuelStored,
                burnedPerMinute = Json.R(burnedPerMinute),
                minutesLeft = burned > 0 ? Json.R(fuelStored / burnedPerMinute) : (float?)null,
            },
            categories = goods.GroupBy(g => g.model.category)
                .OrderBy(c => c.Key?.order ?? 999)
                .Select(c => new
                {
                    category = Text(() => c.Key.displayName.Text),
                    goods = c.OrderBy(g => g.model.order).Select(g => new { g.good, g.displayName, g.amount, g.madePerMinute, g.usedPerMinute }).ToList(),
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

    private static GoodModel FindGood(string name) =>
        Settings.Goods.FirstOrDefault(g => g != null && (string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(Text(() => g.displayName.Text), name, StringComparison.OrdinalIgnoreCase)))
        ?? Settings.Goods.FirstOrDefault(g => g != null && (Text(() => g.displayName.Text) ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
        ?? throw new ApiException(404, $"no good matches '{name}' (data_goods)");

    /// <summary>One good: its amount over the last ticks and its operations tick by tick, each with the game's words for its source.</summary>
    private static object Detail(IGameServices game, TrendsState trends, string name)
    {
        GoodModel good = FindGood(name);
        (int ticks, float seconds) = Window(trends);
        List<StorageOperation> all = Operations(trends, good.Name);
        List<StorageOperation> ops = Flow(all).ToList();
        int[] history = trends.goodsTrends.TryGetValue(good.Name, out int[] h) ? h : null;
        List<int> amounts = new();
        if (history != null)
        {
            // indexPointer is the next slot to write: the latest sample is just before it
            for (int i = Math.Min(trends.totalTicks, OperationTicks); i >= 1; i--)
            {
                amounts.Add(history[((trends.indexPointer - i) % history.Length + history.Length) % history.Length]);
            }
        }

        return new
        {
            good = good.Name,
            displayName = Text(() => good.displayName.Text),
            amount = game.StorageService.GetAmount(good.Name),
            windowSeconds = Json.R(seconds),
            madePerMinute = PerMinute(ops.Where(o => o.amount > 0).Sum(o => o.amount), seconds),
            usedPerMinute = PerMinute(-ops.Where(o => o.amount < 0).Sum(o => o.amount), seconds),
            totalTicks = trends.totalTicks,
            amounts,
            amountsNote = "the amount at each of the last ticks (every 10 s), oldest first, as the trends popup's graphs draw it",
            // Operations since the last tick: the trends file them at the next one
            pending = trends.queuedOperations.Where(o => o.good == good.Name).Select(o => new { amount = o.amount, source = Text(() => game.StorageOperationsService.GetDisplayName(o)), type = o.type.ToString() }).ToList(),
            bySource = all.GroupBy(o => o.type).Select(g => new { type = g.Key.ToString(), amount = g.Sum(o => o.amount) }).OrderBy(x => x.amount).ToList(),
            ticks = all.GroupBy(o => o.trendTick).OrderByDescending(g => g.Key).Select(g => new
            {
                tick = g.Key,
                net = g.Sum(o => o.amount),
                operations = g.GroupBy(o => (o.type, o.ownerModel, o.ownerId)).Select(x => new
                {
                    amount = x.Sum(o => o.amount),
                    source = Text(() => game.StorageOperationsService.GetDisplayName(x.First())),
                    type = x.Key.type.ToString(),
                }).ToList(),
            }).ToList(),
        };
    }

    /// <summary>
    /// POST /goods/trends_popup: open the game's trends popup (as the HUD's button does), select a {good} as a click on its slot does, and
    /// pick the recent graph's segment for {tick} (a trend tick from goods_status {good}); returns the operations panel's rows as shown.
    /// </summary>
    public static IEnumerator OpenTrendsPopup(HttpRequest request, Action<HttpResponse> respond)
    {
        HttpResponse error = null;
        GoodModel good = null;
        int tick = -1;
        try
        {
            IGameServices game = State.RequireGame();
            good = FindGood(request.Str("good") ?? throw new ApiException(400, "give {good}"));
            tick = request.Int("tick", game.StateService.Trends.totalTicks - 1);
            game.GameBlackboardService.TrendsPopupRequested.OnNext(false);
        }
        catch (ApiException e)
        {
            error = HttpResponse.Error(e.Status, e.Message);
        }

        if (error != null)
        {
            respond(error);
            yield break;
        }

        for (int i = 0; i < 5; i++)
        {
            yield return null;
        }

        TrendsPopup popup = UnityEngine.Object.FindObjectOfType<TrendsPopup>();
        if (popup == null)
        {
            respond(HttpResponse.Error(409, "the trends popup did not open"));
            yield break;
        }

        // As a click on the good's slot, then on the recent graph's segment: the panel lists the operations of trendTick == index - 1
        popup.SetGood(good.Name);
        popup.UpdateGraphs(reset: true);
        popup.OnRecentGraphClicked(tick + 1);
        for (int i = 0; i < 3; i++)
        {
            yield return null;
        }

        var rows = popup.operationsPanel.GetComponentsInChildren<StorageOperationSlot>(false)
            .Select(s => new { amount = Text(() => s.counter.text), source = Text(() => s.displayName.text) })
            .ToList();
        respond(HttpResponse.Json(new
        {
            opened = true,
            good = good.Name,
            tick,
            rows,
            note = "the operations panel's rows for that tick as shown; close it with popup_close",
        }));
    }
}
