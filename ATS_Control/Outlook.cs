using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite.Buildings;
using Eremite.Model;
using Eremite.Model.Orders;
using Eremite.Model.State;
using Eremite.Model.Trade;
using Eremite.Services;

namespace UnityMcp.Control;

/// <summary>
/// B-33: everything in a settlement that runs on a clock, soonest first: the season's change and the next storm with the forest
/// mysteries it brings, orders (the next slot, a timed order's limit), glade events (their next effects, their work done), the trader,
/// newcomers, the next cornerstone, races about to lose a villager, food, fuel and the fire, and the queen's impatience at its rate.
/// Each read is the one the game's own HUD or panel shows; the other tools have the detail.
/// </summary>
internal static class OutlookTools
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

    private static T Safe<T>(Func<T> f, T fallback = default)
    {
        try
        {
            return f();
        }
        catch (Exception)
        {
            return fallback;
        }
    }

    private sealed class Entry
    {
        public string Kind;
        public float In;
        public string What;
        public object Detail;
    }

    /// <summary>Seconds from now to the start of a date's quarter (the calendar's quarters are equal parts of a season: CalendarDisplay).</summary>
    private static float SecondsTo(ICalendarService calendar, GameDate date)
    {
        GameDate now = calendar.GameDate;
        float toSeasonStart = now.year == date.year && now.season == date.season
            ? -calendar.GetCurrentSeasonProgressInSec()
            : calendar.GetSecondsLeftTo(new GameDate(date.year, date.season));
        return Math.Max(0f, toSeasonStart + calendar.GetDuration(date.season) * (int)date.quarter / 4f);
    }

    private static object Mystery(ISeasonalEffectModel e) => new
    {
        mystery = e.Name,
        displayName = Text(() => e.DisplayName),
        positive = Safe(() => (bool?)e.IsPositive),
        description = Text(() => e.Description),
    };

    /// <summary>The forest mysteries reached that act in a season (HostilityService.Current...: those the hostility level has reached).</summary>
    private static List<object> MysteriesFor(IGameServices game, Season season) =>
        game.HostilityService.CurrentSimpleEffects.Cast<ISeasonalEffectModel>()
            .Concat(game.HostilityService.CurrentConditionalEffects.Cast<ISeasonalEffectModel>())
            .Where(e => e != null && e.Season == season)
            .Select(Mystery).ToList();

    private static string EffectText(string effect) => Text(() => Settings.GetEffect(effect).DisplayName) ?? effect;

    private static string EffectText(EffectModel effect) => effect == null ? null : Text(() => effect.DisplayName) ?? effect.Name;

    /// <summary>GET /outlook: the decisions waiting now, and everything with a deadline, soonest first.</summary>
    public static object Outlook(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        ICalendarService calendar = game.CalendarService;
        float now = game.GameTimeService.Time;
        List<Entry> coming = new();
        List<object> waiting = new();

        // ---- the calendar: the season's change, the next storm ----
        Season next = calendar.Season == Season.Storm ? Season.Drizzle : calendar.Season + 1;
        float toNextSeason = calendar.GetTimeTillNextSeasonChange();
        coming.Add(new Entry
        {
            Kind = "season",
            In = toNextSeason,
            What = $"{next} begins" + (next == Season.Drizzle ? $" (year {calendar.Year + 1})" : ""),
            Detail = new { season = next.ToString(), mysteries = MysteriesFor(game, next) },
        });
        if (calendar.Season == Season.Storm)
        {
            waiting.Add(new { kind = "storm", what = "the storm is on", mysteries = MysteriesFor(game, Season.Storm) });
        }

        // The season entry above already is the storm when it comes next
        if (next != Season.Storm)
        {
            GameDate storm = new(calendar.Season == Season.Storm ? calendar.Year + 1 : calendar.Year, Season.Storm);
            coming.Add(new Entry
            {
                Kind = "storm",
                In = SecondsTo(calendar, storm),
                What = "the next storm begins",
                Detail = new { lasts = Json.R(calendar.GetDuration(Season.Storm)), mysteries = MysteriesFor(game, Season.Storm) },
            });
        }

        // ---- the queen's impatience and the win ----
        IReputationService reputation = game.ReputationService;
        float perSec = reputation.GetReputationPenaltyPerSec();
        if (reputation.HasReputationPenaltyToLoose())
        {
            coming.Add(new Entry
            {
                Kind = "impatience",
                In = game.StateService.GameObjectives.gracePeriodLeft,
                What = "the impatience is at its limit: the settlement is lost when the grace period runs out",
            });
        }
        else if (perSec > 0f)
        {
            coming.Add(new Entry
            {
                Kind = "impatience",
                In = reputation.GetPenaltyLeftToLoose() / perSec,
                What = "the queen's impatience reaches its limit at this rate",
                Detail = new
                {
                    points = Json.R(reputation.ReputationPenalty.Value),
                    toLose = reputation.GetReputationPenaltyToLoose(),
                    perMinute = Json.R(perSec * 60f),
                },
            });
        }

        float fromResolve = game.ResolveService.GetDisplayableReputationChange();
        if (fromResolve > 0f && !game.StateService.GameObjectives.hasWon)
        {
            coming.Add(new Entry
            {
                Kind = "win",
                In = (reputation.GetReputationToWin() - reputation.Reputation.Value) / fromResolve,
                What = "reputation from resolve alone reaches the win at this rate",
                Detail = new { reputation = Json.R(reputation.Reputation.Value), toWin = reputation.GetReputationToWin(), perMinute = Json.R(fromResolve * 60f) },
            });
        }

        // ---- orders ----
        IOrdersService ordersService = game.OrdersService;
        List<OrderState> orders = ordersService.Orders;
        // The next slots to open (those opening together); orders_status lists the later ones
        var nextSlots = orders.Select((o, i) => (o, i)).Where(x => !x.o.started).GroupBy(x => x.o.startTime).OrderBy(g => g.Key).FirstOrDefault();
        if (nextSlots != null)
        {
            coming.Add(new Entry
            {
                Kind = "order",
                In = Math.Max(0f, nextSlots.Key - now),
                What = $"order slot{(nextSlots.Count() > 1 ? "s" : "")} {string.Join(", ", nextSlots.Select(x => x.i))} open{(nextSlots.Count() > 1 ? "" : "s")} " +
                       $"(tier {string.Join(", ", nextSlots.Select(x => x.o.tierModel).Distinct())})",
                Detail = new { slots = nextSlots.Select(x => x.i).ToList(), later = orders.Count(o => !o.started) - nextSlots.Count() },
            });
        }

        for (int i = 0; i < orders.Count; i++)
        {
            OrderState o = orders[i];
            if (!o.started)
            {
                continue;
            }

            if (o.picked && !o.completed && !o.isFailed && o.model != null)
            {
                OrderModel model = Settings.GetOrder(o.model);
                bool deliverable = Safe(() => ordersService.CanComplete(o, model));
                if (deliverable)
                {
                    waiting.Add(new { kind = "order", what = $"order '{Text(() => model.displayName.Text)}' can be delivered (slot {i})", slot = i });
                }

                if (model.canBeFailed)
                {
                    coming.Add(new Entry
                    {
                        Kind = "order",
                        In = o.timeLeft,
                        What = $"order '{Text(() => model.displayName.Text)}' fails unless delivered",
                        Detail = new { slot = i, canDeliver = deliverable },
                    });
                }
            }
            else if (!o.picked && !o.completed && !o.isFailed)
            {
                waiting.Add(new { kind = "order", what = $"order slot {i} waits for a pick", slot = i });
            }
        }

        // ---- glade events ----
        foreach (Relic r in game.BuildingsService.Relics.Values.Where(r => r != null && !game.GladesService.IsGlade(r.Field) && !r.state.investigationFinished))
        {
            string name = Text(() => r.DisplayName) ?? r.ModelName;
            if (r.model.hasDynamicEffects && !r.IsLastDynamicEffectReached())
            {
                coming.Add(new Entry
                {
                    Kind = "glade_event",
                    In = r.state.nextDynamicEffectChange - now,
                    What = $"glade event '{name}' (id {r.Id}, {r.model.dangerLevel}) brings its next effects",
                    Detail = new
                    {
                        id = r.Id,
                        state = r.state.investigationStarted ? "being worked on" : "waiting",
                        now = r.state.currentDynamicEffect >= 0 ? r.GetCurrentDynamicEffects().Select(EffectText).ToList() : null,
                        next = r.model.effectsTiers[r.state.currentDynamicEffect + 1].effect.Select(EffectText).ToList(),
                        workLeft = r.state.investigationStarted && r.HasWorkingTime() ? Json.R(r.GetExpectedWorkingTimeLeft()) : (float?)null,
                    },
                });
            }

            if (r.state.investigationStarted && r.HasWorkingTime())
            {
                float left = r.GetExpectedWorkingTimeLeft();
                coming.Add(new Entry
                {
                    Kind = "glade_event",
                    In = left,
                    What = $"glade event '{name}' (id {r.Id}) is solved at its workers' pace",
                    Detail = new { id = r.Id, workers = r.CountWorkers(), progress = Json.R(r.state.workProgress) },
                });
            }
        }

        // ---- the trader ----
        ITradeService trade = game.TradeService;
        TraderVisitState visit = Safe(trade.GetCurrentMainVisit);
        if (visit != null)
        {
            TraderModel trader = Safe(() => trade.GetTrader(visit));
            string traderName = trader != null ? Text(() => trader.displayName.Text) : "the trader";
            if (trade.IsMainTraderInTheVillage())
            {
                coming.Add(new Entry { Kind = "trader", In = trade.GetStayingTimeLeft(visit), What = $"{traderName} leaves", Detail = new { tradingPost = trade.HasAnyTradePost() } });
            }
            else
            {
                coming.Add(new Entry { Kind = "trader", In = trade.GetTimeLeftTo(visit), What = $"{traderName} arrives", Detail = new { tradingPost = trade.HasAnyTradePost() } });
            }
        }

        // ---- payments (an effect's goods asked by a date, a penalty if unpaid) ----
        List<PaymentState> payments = game.StateService.Effects.payments;
        for (int i = 0; i < payments.Count; i++)
        {
            PaymentState p = payments[i];
            coming.Add(new Entry
            {
                Kind = "payment",
                In = calendar.GetSecondsLeftTo(p.dueDate),
                What = $"payment {i} of {p.payment.amount} {Text(() => Settings.GetGood(p.payment.name).displayName.Text) ?? p.payment.name} is due " +
                       $"(else {EffectText(p.penaltyModel)})",
                Detail = new { payment = i, canPay = game.PaymentsService.CanPay(p), auto = p.autoPaymentType.ToString() },
            });
        }

        // ---- newcomers, blueprints, the cornerstone ----
        INewcomersService newcomers = game.NewcomersService;
        if (newcomers.AreNewcomersWaitning())
        {
            waiting.Add(new { kind = "newcomers", what = "newcomers wait for a pick (pick_newcomers)" });
        }
        else
        {
            coming.Add(new Entry { Kind = "newcomers", In = newcomers.GetTimeToNextVisit(), What = "newcomers arrive" });
        }

        if (game.ReputationRewardsService.RewardsToCollect.Value > 0)
        {
            waiting.Add(new { kind = "blueprint", what = $"{game.ReputationRewardsService.RewardsToCollect.Value} blueprint pick(s) wait (pick_blueprint)" });
        }

        ICornerstonesService cornerstones = game.CornerstonesService;
        if (cornerstones.GetCurrentPick() is { } pick)
        {
            waiting.Add(new { kind = "cornerstone", what = $"the year {pick.date.year} cornerstone waits for a pick (pick_cornerstone)" });
        }
        else
        {
            GameDate current = calendar.GameDate;
            GameDate last = game.StateService.Cornerstones.lastPickDate;
            SeasonRewardModel nextReward = game.BiomeService.CurrentBiome?.seasons?.SeasonRewards?
                .Where(m => m.Date > current && m.Date > last)
                .OrderBy(m => m.year).ThenBy(m => m.season).ThenBy(m => m.quarter).FirstOrDefault();
            if (nextReward != null)
            {
                coming.Add(new Entry
                {
                    Kind = "cornerstone",
                    In = SecondsTo(calendar, nextReward.Date),
                    What = $"the year {nextReward.year} cornerstone is offered ({nextReward.season}, quarter {(int)nextReward.quarter + 1})",
                });
            }
        }

        // ---- races about to lose villagers ----
        IResolveService resolve = game.ResolveService;
        foreach (string race in game.VillagersService.Races.Where(p => p.Value.Count > 0).Select(p => p.Key))
        {
            RaceModel model = Settings.GetRace(race);
            string raceName = model != null ? Text(() => model.pluralName.Text) ?? race : race;
            if (resolve.IsRaceLeaving(race))
            {
                coming.Add(new Entry
                {
                    Kind = "leaving",
                    In = resolve.GetLeavingTimeLeft(race),
                    What = $"a villager of the {raceName} leaves (resolve at or below the leaving threshold)",
                    Detail = new { race, resolve = resolve.GetRoundedResolveFor(race), target = resolve.PreviewTargetResolveFor(race), progress = Json.R(resolve.GetLeavingProgress(race)) },
                });
            }
            else if (resolve.WillRaceLeave(race))
            {
                waiting.Add(new
                {
                    kind = "leaving",
                    what = $"the {raceName}' resolve is heading to the leaving threshold (target {resolve.PreviewTargetResolveFor(race)}): villagers start leaving when it gets there",
                    race,
                    resolve = resolve.GetRoundedResolveFor(race),
                });
            }
        }

        // ---- finished buildings with no one at work (a glade event's workers are its own decision: relics_list) ----
        List<string> empty = game.BuildingsService.Buildings.Values
            .OfType<ProductionBuilding>()
            .Where(p => p != null && p is not Relic && p is not Hearth && p.IsFinished() && BuildingTools.HasWorkplaces(p) && p.CountWorkers() == 0 && !p.BuildingState.isSleeping)
            .Select(p => $"{Text(() => p.DisplayName) ?? p.ModelName} (id {p.Id})")
            .ToList();
        if (empty.Count > 0)
        {
            waiting.Add(new { kind = "idle", what = $"{empty.Count} finished building(s) with no workers: {string.Join(", ", empty)}", note = "workers_assign, or building_sleep for one not wanted now" });
        }

        // ---- food, fuel and the fire ----
        GoodsTools.Supply supply = GoodsTools.Supplies(game);
        if (supply.FoodMinutesLeft is { } foodMinutes)
        {
            coming.Add(new Entry { Kind = "food", In = foodMinutes * 60f, What = "food in store runs out at the last 5 minutes' rate", Detail = new { stored = supply.FoodStored, eatenPerMinute = Json.R(supply.EatenPerMinute) } });
        }

        if (supply.FuelMinutesLeft is { } fuelMinutes)
        {
            coming.Add(new Entry
            {
                Kind = "fuel",
                In = fuelMinutes * 60f,
                What = "the hearth's allowed fuel in store runs out at the last 5 minutes' rate",
                Detail = new { stored = supply.FuelStored, burnedPerMinute = Json.R(supply.BurnedPerMinute), allowed = supply.Fuels.Select(f => Text(() => f.displayName.Text)).ToList() },
            });
        }

        Hearth hearth = Safe(() => game.BuildingsService.GetMainHearth());
        if (hearth != null && hearth.IsFireOn() && supply.FuelStored == 0)
        {
            coming.Add(new Entry { Kind = "fire", In = hearth.state.burningTimeLeft, What = "the hearth's fire goes out: no allowed fuel in store" });
        }
        else if (hearth != null && !hearth.IsFireOn())
        {
            waiting.Add(new { kind = "fire", what = "the hearth's fire is out" });
        }

        return new
        {
            gameTime = Json.R(now),
            year = calendar.Year,
            season = calendar.Season.ToString(),
            note = "now: what waits for a decision or is already happening; coming: each deadline in game seconds ('in'), soonest first (3x speed: a third in real time). " +
                   "The other tools hold the detail: orders_status, relics_list, trader_status, picks_status, resolve_status, goods_status, forest_mysteries",
            now = waiting,
            coming = coming.Where(e => e.In >= 0f).OrderBy(e => e.In).Select(e => Json.NoNulls(new
            {
                kind = e.Kind,
                @in = Json.R(e.In),
                minutes = Json.R(e.In / 60f),
                what = e.What,
                detail = e.Detail,
            })).ToList(),
        };
    }
}
