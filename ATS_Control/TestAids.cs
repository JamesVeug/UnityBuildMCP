using System;
using System.Collections.Generic;
using System.Linq;
using Eremite;
using Eremite.Model;
using Eremite.Services;
using Eremite.Tools.Runtime;
using QFSW.QC;

namespace UnityMcp.Control;

/// <summary>
/// B-03: test aids, for checking a tool without waiting half an hour of game time. All go through the game's own debug
/// console commands (<c>Eremite.Tools.Runtime</c>, run by Quantum Console). Never used in a recorded settlement.
/// </summary>
internal static class TestAids
{
    private static GoodModel FindGood(string key)
    {
        GoodModel[] goods = MainSettings().Goods;
        GoodModel exact = goods.FirstOrDefault(g => string.Equals(g.Name, key, StringComparison.OrdinalIgnoreCase) ||
                                                    string.Equals(g.consoleId, key, StringComparison.OrdinalIgnoreCase) ||
                                                    string.Equals(g.displayName?.Text, key, StringComparison.OrdinalIgnoreCase));
        if (exact != null)
        {
            return exact;
        }

        List<GoodModel> matches = goods.Where(g => g.Name.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                   (g.displayName?.Text ?? "").IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
            .ToList();
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new ApiException(404, $"no good matches '{key}'"),
            _ => throw new ApiException(409, $"several goods match '{key}': {string.Join(", ", matches.Take(20).Select(g => g.Name))}"),
        };
    }

    private static Settings MainSettings() => (Eremite.Controller.MainController.Instance as Eremite.Controller.MainController)?.Settings
                                              ?? throw new ApiException(409, "the game's settings are not loaded");

    /// <summary>POST /test/force: {what: trader | newcomers | win | lose | orders | relics} (and {on} for orders and relics, {trader} for a trader by name).</summary>
    public static object Force(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        string what = request.Str("what") ?? throw new ApiException(400, "give {what}: trader, newcomers, win, lose, orders or relics");
        Profiles.RequireTestProfile(request, $"test_force {what}");

        switch (what.ToLowerInvariant())
        {
            case "trader":
            {
                // trader.arrive: the next main trader (or the one named) arrives at once
                bool hasPost = game.TradeService.HasAnyTradePost();
                string name = request.Str("trader");
                if (name != null)
                {
                    TraderRuntimeTools.ForceTraderArrival(name);
                }
                else
                {
                    TraderRuntimeTools.ForceTraderArrival();
                }

                return new { forced = "trader", command = "trader.arrive", trader = game.TradeService.GetCurrentMainVisit()?.trader, inVillage = game.TradeService.IsMainTraderInTheVillage(), tradingPost = hasPost };
            }
            case "newcomers":
                NewcomersRuntimeTools.ForceTraderArrival(); // newcomers.arrive (the game's name for the method is a copy-paste)
                return new { forced = "newcomers", command = "newcomers.arrive", waiting = game.NewcomersService.AreNewcomersWaitning(), groups = game.NewcomersService.GetCurrentNewcomers()?.Count ?? 0 };
            case "win":
                GameplayRuntimeTools.WinGame(); // game.win: fills the reputation bar
                return new { forced = "win", command = "game.win", reputation = Json.R(game.ReputationService.Reputation.Value), toWin = game.ReputationService.GetReputationToWin() };
            case "lose":
                GameplayRuntimeTools.LooseGame(); // game.loose: the abandon
                return new { forced = "lose", command = "game.loose" };
            case "orders":
            {
                bool on = request.Bool("on", true);
                DebugModesRuntimeTools.Orders = on; // debug.orders: every order ready to complete
                return new { forced = "orders", command = "debug.orders", on };
            }
            case "relics":
            {
                bool on = request.Bool("on", true);
                DebugModesRuntimeTools.Relics = on; // debug.relics: every glade event ready to complete
                return new { forced = "relics", command = "debug.relics", on };
            }
            default:
                throw new ApiException(400, $"unknown {{what}} '{what}': trader, newcomers, win, lose, orders or relics");
        }
    }

    /// <summary>POST /test/goods: {good, amount} into the main storage (good.add), or out of it with a negative amount (good.remove).</summary>
    public static object Goods(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        Profiles.RequireTestProfile(request, "test_goods");
        GoodModel good = FindGood(request.Str("good") ?? throw new ApiException(400, "give {good} (its name, console id or display name) and {amount}"));
        int amount = request.Int("amount", 0);
        int before = game.StorageService.Main.Goods.GetAmount(good.Name);
        if (amount > 0)
        {
            GoodsRuntimeTools.AddGood(good.Name, amount);
        }
        else if (amount < 0)
        {
            if (before < -amount)
            {
                throw new ApiException(409, $"only {before} {good.Name} in the main storage");
            }

            GoodsRuntimeTools.RemoveGood(good.Name, -amount);
        }
        else
        {
            throw new ApiException(400, "give a non-zero {amount}");
        }

        return new { good = good.Name, displayName = good.displayName?.Text, before, after = game.StorageService.Main.Goods.GetAmount(good.Name) };
    }

    /// <summary>GET /test/commands: the game's debug console commands, {filter} by name or description.</summary>
    public static object Commands(HttpRequest request)
    {
        string filter = request.Str("filter");
        QuantumConsoleProcessor.GenerateCommandTable();
        return QuantumConsoleProcessor.GetAllCommands()
            .Where(c => filter == null || c.CommandName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (c.CommandDescription ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
            .OrderBy(c => c.CommandName, StringComparer.Ordinal)
            .Select(c => new { name = c.CommandName, parameters = c.ParameterSignature, description = c.CommandDescription })
            .ToList();
    }

    /// <summary>POST /test/command: run one of the game's debug console commands, as typed into its console.</summary>
    public static object Command(HttpRequest request)
    {
        string command = request.Str("command") ?? throw new ApiException(400, "give {command}, as typed into the game's console (GET /test/commands lists them)");
        Profiles.RequireTestProfile(request, "test_command");
        object result;
        try
        {
            result = QuantumConsoleProcessor.InvokeCommand(command);
        }
        catch (Exception e)
        {
            Exception inner = e.InnerException ?? e;
            throw new ApiException(409, $"{inner.GetType().Name}: {inner.Message}");
        }

        return new { command, result = result?.ToString() };
    }
}
