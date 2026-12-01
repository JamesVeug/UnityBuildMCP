using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite;
using Eremite.Model;
using Eremite.Model.Effects;
using Eremite.Model.Orders;
using Eremite.Services;

namespace UnityMcp.Control;

/// <summary>
/// B-22: the orders, as the orders popup shows its slots: not yet come (and when), to pick, running (objectives with progress,
/// rewards, time left, tracked), completed or failed. A slot's Pick button draws its options (OrdersService.GetPicksFor, which the
/// pick popup lists); a pick is the popup's choice (OrderPicked); a running order's Deliver button is CompleteOrder once CanComplete.
/// </summary>
internal static class OrderTools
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

    private static object Effect(string name)
    {
        try
        {
            EffectModel e = Settings.GetEffect(name);
            return new { effect = e.Name, displayName = Text(() => e.DisplayName), description = Text(() => e.Description) };
        }
        catch (Exception)
        {
            return new { effect = name };
        }
    }

    private static object Objectives(OrderModel model, OrderState o) => model.GetLogics(o).Select((logic, i) => new
    {
        objective = Text(() => logic.DisplayName),
        text = o.objectives != null && i < o.objectives.Length ? Text(() => logic.GetObjectiveText(o.objectives[i])) : Text(() => logic.Description),
        progress = o.objectives != null && i < o.objectives.Length ? Text(() => logic.GetAmountText(o.objectives[i])) : Text(logic.GetAmountText),
        done = o.objectives != null && i < o.objectives.Length && Safe(() => logic.IsCompleted(o.objectives[i])),
        timed = logic.Timed ? true : (bool?)null,
    }).ToList();

    private static bool Safe(Func<bool> f)
    {
        try
        {
            return f();
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static object Pick(OrderPickState p, int index)
    {
        OrderModel model = Settings.GetOrder(p.model);
        return new
        {
            option = index,
            order = model.Name,
            displayName = Text(() => model.displayName.Text),
            objectives = model.GetLogics(p.setIndex).Select(l => new { objective = Text(() => l.DisplayName), text = Text(() => l.Description), amount = Text(l.GetAmountText) }).ToList(),
            rewards = p.rewards?.Select(Effect).ToList(),
            reputation = model.reputationReward is ReputationEffectModel r ? r.amount : (float?)null,
            timeToFail = model.canBeFailed ? model.timeToFail : (float?)null,
            failed = p.failed ? true : (bool?)null,
        };
    }

    private static object Describe(IGameServices game, OrderState o, int slot) => Json.NoNulls(Full(game, o, slot));

    private static object Full(IGameServices game, OrderState o, int slot)
    {
        float now = game.GameTimeService.Time;
        string state = o.isFailed ? "failed" : o.completed ? "completed" : !o.started ? "not yet" : !o.picked ? "to pick" : "running";
        OrderModel model = o.picked && o.model != null ? Settings.GetOrder(o.model) : null;
        return new
        {
            slot,
            state,
            startsIn = !o.started ? Json.R(Math.Max(0f, o.startTime - now)) : (float?)null,
            tier = o.tierModel,
            options = state == "to pick" && o.picks != null ? o.picks.Select(Pick).ToList() : null,
            optionsNote = state == "to pick" && o.picks == null ? "not drawn yet: order_options draws them (the slot's Pick button)" : null,
            pickLocked = state == "to pick" && game.OrdersService.GetCurrentlyPickedOrder() is { } picking && picking != o ? "another order's options are open: pick that one first" : null,
            order = model?.Name,
            displayName = model != null ? Text(() => model.displayName.Text) : null,
            objectives = model != null ? Objectives(model, o) : null,
            canDeliver = state == "running" ? game.OrdersService.CanComplete(o, model) : (bool?)null,
            rewards = model != null ? o.rewards?.Select(Effect).ToList() : null,
            reputation = model?.reputationReward is ReputationEffectModel r ? r.amount : (float?)null,
            timeLeft = state == "running" && model.canBeFailed ? Json.R(o.timeLeft) : (float?)null,
            tracked = state == "running" ? o.tracked : (bool?)null,
        };
    }

    /// <summary>GET /orders: every order slot as the orders popup shows it, and when the next comes.</summary>
    public static object Status(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        List<OrderState> orders = game.OrdersService.Orders;
        return new
        {
            locked = game.OrdersService.AreOrdersLocked() ? Text(game.OrdersService.GetOrdersLockReason) ?? "locked" : null,
            nextIn = Json.R(game.OrdersService.GetTimeToNewOrders()),
            completed = game.OrdersService.CountSuccessfullyCompletedOrders(),
            note = "slot: order_options draws a slot's options (its Pick button), order_pick chooses one, order_deliver completes a running order once canDeliver; " +
                   "reputation: points it gives",
            orders = orders.Select((o, i) => (o, i)).Where(x => x.o.started).Select(x => Describe(game, x.o, x.i)).ToList(),
            coming = orders.Select((o, i) => (o, i)).Where(x => !x.o.started).Select(x => new { slot = x.i, tier = x.o.tierModel, startsIn = Json.R(Math.Max(0f, x.o.startTime - game.GameTimeService.Time)) }).ToList(),
        };
    }

    private static OrderState Slot(IGameServices game, HttpRequest request)
    {
        int slot = request.Has("slot") ? request.Int("slot", 0) : throw new ApiException(400, "give {slot} (orders_status)");
        List<OrderState> orders = game.OrdersService.Orders;
        return slot >= 0 && slot < orders.Count ? orders[slot] : throw new ApiException(404, $"slot {slot}: there are {orders.Count} (0 to {orders.Count - 1})");
    }

    private static void RequireToPick(IGameServices game, OrderState o)
    {
        if (!o.started || o.picked)
        {
            throw new ApiException(409, !o.started ? "this order has not come yet" : "this order is already picked");
        }

        if (game.OrdersService.GetCurrentlyPickedOrder() is { } picking && picking != o)
        {
            throw new ApiException(409, "another order's options are open: pick that one first (its Pick button is the only one on)");
        }
    }

    /// <summary>POST /order/options: a slot's Pick button: its options drawn (OrdersService.GetPicksFor), as the pick popup lists them.</summary>
    public static object Options(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Profiles.RequireTestProfile(request, "drawing an order's options");
        ConstructionTools.RequireInput();
        OrderState o = Slot(game, request);
        RequireToPick(game, o);
        List<OrderPickState> picks = game.OrdersService.GetPicksFor(o);
        return new { slot = request.Int("slot", 0), options = picks.Select(Pick).ToList(), note = "order_pick {slot, option}" };
    }

    /// <summary>POST /order/pick: the pick popup's choice of {option} for {slot} (OrderPicked); refused where its button is off.</summary>
    public static object PickOption(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Profiles.RequireTestProfile(request, "picking an order");
        ConstructionTools.RequireInput();
        OrderState o = Slot(game, request);
        RequireToPick(game, o);
        List<OrderPickState> picks = game.OrdersService.GetPicksFor(o);
        int option = request.Int("option", 0);
        if (option < 0 || option >= picks.Count)
        {
            throw new ApiException(400, $"option {option}: there are {picks.Count}");
        }

        if (picks[option].failed || !game.OrdersService.CanPickOption(option))
        {
            throw new ApiException(409, picks[option].failed ? "that option is gone (failed)" : "that option cannot be picked now (the game's poll)");
        }

        game.OrdersService.OrderPicked(o, picks[option]);
        return Describe(game, o, request.Int("slot", 0));
    }

    /// <summary>POST /order/deliver: a running order's Deliver button (CompleteOrder) once the game says it can be completed.</summary>
    public static object Deliver(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Profiles.RequireTestProfile(request, "delivering an order");
        ConstructionTools.RequireInput();
        OrderState o = Slot(game, request);
        if (!o.picked || o.completed || o.isFailed)
        {
            throw new ApiException(409, "only a running order can be delivered");
        }

        OrderModel model = Settings.GetOrder(o.model);
        if (!game.OrdersService.CanComplete(o, model))
        {
            throw new ApiException(409, "not every objective is done: " + string.Join("; ", model.GetLogics(o).Select((l, i) => $"{Text(() => l.GetObjectiveText(o.objectives[i]))} {Text(() => l.GetAmountText(o.objectives[i]))}")));
        }

        float before = game.ReputationService.Reputation.Value;
        game.OrdersService.CompleteOrder(o, model);
        return new { delivered = Describe(game, o, request.Int("slot", 0)), reputation = new { before = Json.R(before), now = Json.R(game.ReputationService.Reputation.Value) } };
    }

    /// <summary>POST /order/track: a running order's track toggle.</summary>
    public static object Track(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        OrderState o = Slot(game, request);
        if (!o.picked || o.completed)
        {
            throw new ApiException(409, "only a running order can be tracked");
        }

        bool on = request.Bool("on", !o.tracked);
        if (on != o.tracked)
        {
            game.OrdersService.SwitchOrderTracking(o, on);
        }

        return new { slot = request.Int("slot", 0), tracked = o.tracked };
    }
}
