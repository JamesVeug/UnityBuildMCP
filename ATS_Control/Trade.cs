using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite;
using Eremite.Buildings;
using Eremite.Buildings.UI.Trade;
using Eremite.Model;
using Eremite.Model.State;
using Eremite.Model.Trade;
using Eremite.Services;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// B-25: the trader. Read: who is here (and until when) or coming (and when, whether the arrival can be forced and at what impatience),
/// what the trader sells and buys at what value, the perks for sale, whether trading is blocked. Acted on through the trader panel the
/// trading post opens: the offers set as its sliders set them (TradingGoodsPanel.SetNewOffer), its bar's verdict, its Confirm; a perk
/// bought with its slot's click; the empty panel's force button.
/// </summary>
internal static class TradeTools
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

    private static object Status(IGameServices game)
    {
        ITradeService t = game.TradeService;
        TraderVisitState visit = t.GetCurrentMainVisit();
        bool here = t.IsMainTraderInTheVillage();
        TraderModel trader = visit != null ? t.GetTrader(visit) : null;
        TraderModel nextTrader = !here ? Safe(t.GetNextMainTrader) : null;
        return new
        {
            tradingPost = t.HasAnyTradePost(),
            blocked = t.IsTradingBlocked() ? Text(t.GetTradeBlockDesc) ?? "blocked" : null,
            currency = Settings.tradeCurrency.Name,
            currencyInStorage = game.StorageService.Main.GetAmount(Settings.tradeCurrency.Name),
            here = here ? Offer(game, visit, includeLeaving: true) : null,
            coming = !here && visit != null ? new
            {
                trader = trader?.Name,
                displayName = trader != null ? Text(() => trader.displayName.Text) : null,
                arrivesIn = Json.R(t.GetTimeLeftTo(visit)),
                canForce = t.CanForceArrival(),
                forcePrice = Json.R(t.GetForceArrivalPrice()),
                forceNote = "forcing adds the price to the queen's impatience",
            } : null,
            next = nextTrader != null && (visit == null || here) ? Text(() => nextTrader.displayName.Text) : null,
            // Traders that came with a building, such as a glade event whose panel is a trader's (the Golden Treasure Stag): trader_* with {relic}
            glades = ((TradeService)t).State.extraVisits.Where(v => v != null && game.BuildingsService.Relics.ContainsKey(v.sourceId)).Select(v => new
            {
                relic = v.sourceId,
                name = Text(() => game.BuildingsService.Relics[v.sourceId].DisplayName),
                trader = Text(() => t.GetTrader(v).displayName.Text),
            }).ToList(),
            note = "trader_trade {sell: [{good, amount}], buy: [{good, amount}]} through the trader panel; values are in the trade currency (amber). " +
                   "A glade event whose panel is a trader's (glades): the same tools with {relic: id}",
        };
    }

    /// <summary>What a visit sells, buys and offers, as the trader panel shows it.</summary>
    private static object Offer(IGameServices game, TraderVisitState visit, bool includeLeaving)
    {
        ITradeService t = game.TradeService;
        TraderModel trader = t.GetTrader(visit);
        return new
        {
            trader = trader?.Name,
            displayName = Text(() => trader.displayName.Text),
            leavesIn = includeLeaving ? Json.R(t.GetStayingTimeLeft(visit)) : (float?)null,
            sells = visit.goods.Where(g => g.amount > 0).Select(g => new { good = g.name, displayName = GoodName(g.name), amount = g.amount, priceEach = Json.R(t.GetBuyValueInCurrency(g.name, 1)) }).ToList(),
            perks = visit.offeredEffects.Select((e, i) => new
            {
                perk = i,
                effect = e.effect,
                displayName = Text(() => Settings.GetEffect(e.effect).DisplayName),
                description = Text(() => Settings.GetEffect(e.effect).Description),
                price = Mathf.RoundToInt(t.GetValueInCurrency(e)),
                sold = e.sold ? true : (bool?)null,
            }).ToList(),
            buys = t.GetVillageOffer(visit).Select(g => new { good = g.name, displayName = GoodName(g.name), inStorage = g.amount, valueEach = Json.R(t.GetValueInCurrency(g.name, 1)) }).ToList(),
        };
    }

    /// <summary>A glade event's trader ({relic}: its id), whose click opens the trader panel instead of the glade event panel.</summary>
    private static (Relic relic, TraderVisitState visit) RelicVisit(IGameServices game, HttpRequest request)
    {
        if (!request.Has("relic"))
        {
            return (null, null);
        }

        int id = request.Int("relic", 0);
        Relic relic = game.BuildingsService.Relics.TryGetValue(id, out Relic r) && r != null ? r : throw new ApiException(404, $"no glade event with id {id} (relics_list)");
        TraderVisitState visit = game.TradeService.FindVisitBySource(id) ?? throw new ApiException(409, $"glade event {id} has no trader (trader_status' glades)");
        return (relic, visit);
    }

    private static T Safe<T>(Func<T> f) where T : class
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

    /// <summary>GET /trader: who is here or coming, what they sell and buy and at what value, the perks for sale.</summary>
    public static object Get(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        (Relic relic, TraderVisitState visit) = RelicVisit(game, request);
        return relic == null ? Status(game) : new { relic = relic.Id, name = Text(() => relic.DisplayName), offer = Offer(game, visit, includeLeaving: false) };
    }

    /// <summary>The trader panel, opened as a click on the trading post (or on a glade event with a trader, {relic}) opens it.</summary>
    private static IEnumerator OpenPanel(IGameServices game, Action<TraderPanel> opened, Relic relic = null)
    {
        Building building = relic != null ? relic : game.BuildingsService.TradingPosts.Values.FirstOrDefault(p => p != null && p.IsFinished());
        if (building == null)
        {
            opened(null);
            yield break;
        }

        game.GameInputService.Focus(building, pick: true);
        for (int i = 0; i < 10; i++)
        {
            yield return null;
        }

        TraderPanel panel = TraderPanel.Instance;
        TraderVisitState wanted = relic != null ? game.TradeService.FindVisitBySource(relic.Id) : null;
        opened(panel != null && panel.visit != null && (wanted == null || panel.visit == wanted) ? panel : null);
    }

    private static Dictionary<string, int> Amounts(JToken list, string what)
    {
        Dictionary<string, int> result = new();
        if (list is not JArray array)
        {
            return result;
        }

        foreach (JToken item in array)
        {
            string good = item["good"]?.ToString() ?? throw new ApiException(400, $"{what}: [{{good, amount}}]");
            result[Data.FindGood(good).Name] = item["amount"]?.ToObject<int>() ?? throw new ApiException(400, $"{what}: [{{good, amount}}]");
        }

        return result;
    }

    /// <summary>
    /// POST /trader/trade: {sell} and {buy} ([{good, amount}]) set on the trader panel's two offers as its sliders set them, then its Confirm
    /// if its bar accepts the trade (the village's offer worth at least the trader's). Exactly those amounts move both ways.
    /// </summary>
    public static IEnumerator Trade(HttpRequest request, Action<HttpResponse> respond)
    {
        IGameServices game;
        Dictionary<string, int> sell, buy;
        Relic relic;
        try
        {
            game = State.RequireGame();
            Profiles.RequireTestProfile(request, "trading");
            ConstructionTools.RequireInput();
            relic = RelicVisit(game, request).relic;
            if (relic == null && !game.TradeService.IsMainTraderInTheVillage())
            {
                throw new ApiException(409, "no trader in the village (trader_status)");
            }

            if (game.TradeService.IsTradingBlocked())
            {
                throw new ApiException(409, "trading is blocked: " + Text(game.TradeService.GetTradeBlockDesc));
            }

            sell = Amounts(request.Json["sell"], "sell");
            buy = Amounts(request.Json["buy"], "buy");
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        TraderPanel panel = null;
        yield return OpenPanel(game, p => panel = p, relic);
        try
        {
            if (panel == null)
            {
                throw new ApiException(409, relic != null ? "the glade event's trader panel did not open (is it under the fog?)" : "the trader panel did not open (a trading post must be built)");
            }

            foreach (KeyValuePair<string, int> s in sell)
            {
                TradingGood g = panel.villagePanel.Offer.goods.TryGetValue(s.Key, out TradingGood x) ? x : throw new ApiException(409, $"the trader does not buy {s.Key}");
                if (s.Value > g.Sum)
                {
                    throw new ApiException(409, $"only {g.Sum} {s.Key} to sell");
                }

                panel.villagePanel.SetNewOffer(g, s.Value);
            }

            foreach (KeyValuePair<string, int> b in buy)
            {
                TradingGood g = panel.traderPanel.Offer.goods.TryGetValue(b.Key, out TradingGood x) ? x : throw new ApiException(409, $"the trader does not sell {b.Key}");
                if (b.Value > g.Sum)
                {
                    throw new ApiException(409, $"the trader has only {g.Sum} {b.Key}");
                }

                panel.traderPanel.SetNewOffer(g, b.Value);
            }

            panel.UpdateOffer();
            float ratio = game.TradeService.GetTradeRatio(panel.villagePanel.Offer, panel.traderPanel.Offer);
            float give = game.TradeService.GetValueInCurrency(panel.villagePanel.Offer), get = game.TradeService.GetBuyValueInCurrency(panel.traderPanel.Offer);
            if (!panel.traderBar.IsAccepted() || !((TradeService)game.TradeService).CanCompleteTrade(panel.villagePanel.Offer, panel.traderPanel.Offer))
            {
                panel.Cancel();
                throw new ApiException(409, $"the trader refuses: the village's offer is worth {Json.R(give)}, the trader's {Json.R(get)} (ratio {Json.R(ratio)})");
            }

            Dictionary<string, int> before = sell.Keys.Concat(buy.Keys).Distinct().ToDictionary(g => g, g => game.StorageService.Main.GetAmount(g));
            panel.Cofirm();
            panel.Cancel();
            respond(HttpResponse.Json(new
            {
                traded = true,
                worth = new { given = Json.R(give), received = Json.R(get) },
                storage = before.ToDictionary(kv => kv.Key, kv => new { before = kv.Value, now = game.StorageService.Main.GetAmount(kv.Key) }),
            }));
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
        }
    }

    /// <summary>POST /trader/perk: perk {perk} (index in trader_status) bought with its slot's click, if the storage holds its price.</summary>
    public static IEnumerator Perk(HttpRequest request, Action<HttpResponse> respond)
    {
        IGameServices game;
        TraderEffectState effect;
        Relic relic;
        try
        {
            game = State.RequireGame();
            Profiles.RequireTestProfile(request, "buying a perk");
            ConstructionTools.RequireInput();
            (relic, TraderVisitState relicVisit) = RelicVisit(game, request);
            TraderVisitState visit = relicVisit ?? (game.TradeService.IsMainTraderInTheVillage() ? game.TradeService.GetCurrentMainVisit() : throw new ApiException(409, "no trader in the village"));
            int index = request.Int("perk", -1);
            effect = index >= 0 && index < visit.offeredEffects.Count ? visit.offeredEffects[index] : throw new ApiException(400, $"perk {index}: there are {visit.offeredEffects.Count}");
            int price = Mathf.RoundToInt(game.TradeService.GetValueInCurrency(effect));
            if (effect.sold)
            {
                throw new ApiException(409, "already bought");
            }

            if (!game.StorageService.GetStorage().IsAvailable(new Good(Settings.tradeCurrency.Name, price)))
            {
                throw new ApiException(409, $"it costs {price} {GoodName(Settings.tradeCurrency.Name)}; the storage holds {game.StorageService.Main.GetAmount(Settings.tradeCurrency.Name)}");
            }
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        TraderPanel panel = null;
        yield return OpenPanel(game, p => panel = p, relic);
        if (panel == null)
        {
            respond(HttpResponse.Error(409, "the trader panel did not open"));
            yield break;
        }

        panel.traderPanel.OnEffectClicked(effect);
        panel.Cancel();
        respond(HttpResponse.Json(new { bought = effect.effect, sold = effect.sold, currencyLeft = game.StorageService.Main.GetAmount(Settings.tradeCurrency.Name) }));
    }

    /// <summary>POST /trader/call: the empty trader panel's force button: the trader hurried here, its price added to the impatience.</summary>
    public static IEnumerator Call(HttpRequest request, Action<HttpResponse> respond)
    {
        IGameServices game;
        try
        {
            game = State.RequireGame();
            Profiles.RequireTestProfile(request, "calling the trader");
            ConstructionTools.RequireInput();
            if (!game.TradeService.CanForceArrival())
            {
                throw new ApiException(409, game.TradeService.IsStormTooCloseToForce() ? "the storm is too close to call the trader" : "the trader cannot be called now (already forced, near, or too costly)");
            }
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        TradingPost post = game.BuildingsService.TradingPosts.Values.FirstOrDefault(p => p != null && p.IsFinished());
        if (post == null)
        {
            respond(HttpResponse.Error(409, "no trading post built"));
            yield break;
        }

        game.GameInputService.Focus(post, pick: true);
        for (int i = 0; i < 10; i++)
        {
            yield return null;
        }

        EmptyTraderPanel empty = Resources.FindObjectsOfTypeAll<EmptyTraderPanel>().FirstOrDefault(c => c != null && c.gameObject.scene.IsValid() && c.gameObject.activeInHierarchy);
        if (empty == null)
        {
            respond(HttpResponse.Error(409, "the trader panel's waiting page did not open"));
            yield break;
        }

        empty.ForceArrival();
        TraderPanel.Instance?.Cancel();
        respond(HttpResponse.Json(Status(game)));
    }
}
