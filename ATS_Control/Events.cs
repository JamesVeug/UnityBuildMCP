using System;
using System.Collections.Generic;
using System.Linq;
using Eremite.Buildings;
using Eremite.Controller;
using Eremite.Model;
using Eremite.Model.Orders;
using Eremite.Model.State;
using Eremite.Services;
using Eremite.Services.Monitors;
using Eremite.View.Popups;
using UniRx;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// B-06: what happened in the settlement, collected from the game's own observables (and a few values watched each frame),
/// and running the clock until something the agent must answer happens. A settlement's services are new at each load, so
/// the log subscribes again whenever <see cref="State.Game"/> changes; entries keep rising ids across settlements.
/// </summary>
internal static class Events
{
    public sealed class Entry
    {
        public long id;
        public string kind;
        public bool decision;
        public string text;
        public float gameTime;
        public int year;
        public string season;
        public object data;
    }

    /// <summary>The kinds that ask the player for a choice: time_run stops at these by default.</summary>
    public static readonly string[] DecisionKinds =
    {
        "newcomers", "order_new", "order_ready", "blueprint_pick", "cornerstone_pick", "trader_arrived", "glade_revealed", "game_result", "popup",
    };

    public static readonly string[] AllKinds =
    {
        "settlement", "season", "year", "building_finished", "order_new", "order_picked", "order_ready", "order_completed", "order_failed", "newcomers",
        "newcomers_picked", "trader_arrived", "trader_left", "glade_revealed", "glade_event_solved", "villager_new", "villager_lost",
        "reputation", "impatience", "alert", "news", "popup", "blueprint_pick", "cornerstone_pick", "game_result",
    };

    private const int Capacity = 3000;
    private static readonly List<Entry> s_Log = new();
    private static long s_NextId = 1;

    private static IGameServices s_Watched;
    private static CompositeDisposable s_Subscriptions;
    private static int s_LastReputation;
    private static int s_LastImpatience;
    private static int s_LastBlueprints;
    private static bool s_HadCornerstonePick;
    private static HashSet<string> s_AlertTexts = new();
    private static HashSet<Eremite.Model.Orders.OrderState> s_ReadyOrders = new();
    private static HashSet<News> s_SeenNews = new();
    private static bool s_NewsPrimed;

    public static long LastId => s_NextId - 1;

    private static void Add(string kind, string text, object data = null)
    {
        IGameServices game = s_Watched;
        Entry entry = new()
        {
            id = s_NextId++,
            kind = kind,
            decision = DecisionKinds.Contains(kind),
            text = text,
            gameTime = game != null ? Json.R(game.GameTimeService.Time) : 0f,
            year = game?.CalendarService.Year ?? 0,
            season = game?.CalendarService.Season.ToString(),
            data = data,
        };
        s_Log.Add(entry);
        if (s_Log.Count > Capacity)
        {
            s_Log.RemoveRange(0, s_Log.Count - Capacity);
        }

        Run.OnEvent(entry);
    }

    private static string Display(Building b) => b == null ? null : (string.IsNullOrEmpty(b.DisplayName) ? b.ModelName : b.DisplayName);

    /// <summary>Called every frame: subscribes to a newly loaded settlement's services and watches the values that have no event.</summary>
    public static void Update()
    {
        IGameServices game = State.Game;
        if (game != s_Watched)
        {
            s_Subscriptions?.Dispose();
            s_Subscriptions = null;
            s_Watched = game;
            if (game != null)
            {
                Subscribe(game);
            }
        }

        if (game == null)
        {
            Run.OutsideSettlement();
            return;
        }

        int reputation = Mathf.FloorToInt(game.ReputationService.Reputation.Value);
        if (reputation != s_LastReputation)
        {
            Add("reputation", $"Reputation {reputation} of {game.ReputationService.GetReputationToWin()}", new { reputation, toWin = game.ReputationService.GetReputationToWin() });
            s_LastReputation = reputation;
        }

        int impatience = Mathf.FloorToInt(game.ReputationService.ReputationPenalty.Value);
        if (impatience != s_LastImpatience)
        {
            Add("impatience", $"Impatience {impatience} of {game.ReputationService.GetReputationPenaltyToLoose()}", new { impatience, toLose = game.ReputationService.GetReputationPenaltyToLoose() });
            s_LastImpatience = impatience;
        }

        int blueprints = game.ReputationRewardsService.RewardsToCollect.Value;
        if (blueprints > s_LastBlueprints)
        {
            Add("blueprint_pick", $"A blueprint to pick ({blueprints} waiting)", new { waiting = blueprints });
        }

        s_LastBlueprints = blueprints;

        bool cornerstone = game.CornerstonesService.GetCurrentPick() != null;
        if (cornerstone && !s_HadCornerstonePick)
        {
            Add("cornerstone_pick", "A cornerstone to pick");
        }

        s_HadCornerstonePick = cornerstone;
        if (MainThread.Frame % 30 == 0)
        {
            CheckOrdersReady(game);
        }

        Fast.Tick(game);
        Run.Tick(game);
    }

    /// <summary>An order whose objectives are all met (the orders popup's Deliver button lights up): the game raises no event for it.</summary>
    private static void CheckOrdersReady(IGameServices game)
    {
        HashSet<Eremite.Model.Orders.OrderState> ready = new();
        List<Eremite.Model.Orders.OrderState> orders = game.OrdersService.Orders;
        for (int i = 0; i < orders.Count; i++)
        {
            Eremite.Model.Orders.OrderState o = orders[i];
            if (!o.started || !o.picked || o.completed || o.isFailed || o.model == null)
            {
                continue;
            }

            Eremite.Model.Orders.OrderModel model = MainController.Instance.Settings.GetOrder(o.model);
            bool can;
            try
            {
                can = game.OrdersService.CanComplete(o, model);
            }
            catch (Exception)
            {
                can = false;
            }

            if (!can)
            {
                continue;
            }

            ready.Add(o);
            if (!s_ReadyOrders.Contains(o))
            {
                Add("order_ready", $"Order can be delivered: {model.displayName?.Text ?? model.Name} (slot {i})", new { slot = i, order = model.Name });
            }
        }

        s_ReadyOrders = ready;
    }

    private static void Subscribe(IGameServices game)
    {
        CompositeDisposable subs = new();
        s_Subscriptions = subs;
        s_LastReputation = Mathf.FloorToInt(game.ReputationService.Reputation.Value);
        s_LastImpatience = Mathf.FloorToInt(game.ReputationService.ReputationPenalty.Value);
        s_LastBlueprints = game.ReputationRewardsService.RewardsToCollect.Value;
        s_HadCornerstonePick = game.CornerstonesService.GetCurrentPick() != null;
        s_AlertTexts = new HashSet<string>();
        s_SeenNews = new HashSet<News>();
        s_NewsPrimed = false;
        Add("settlement", $"Settlement loaded: {game.BiomeService.CurrentBiome?.Name}, year {game.CalendarService.Year} {game.CalendarService.Season}");

        game.CalendarService.OnSeasonChanged.Subscribe(s => Add("season", $"Season: {s}")).AddTo(subs);
        game.CalendarService.OnYearChanged.Subscribe(y => Add("year", $"Year {y}")).AddTo(subs);
        game.GameBlackboardService.BuildingFinished.Subscribe(b => Add("building_finished", $"{Display(b)} finished",
            new { id = b.Id, building = b.ModelName, x = b.Field.x, y = b.Field.y })).AddTo(subs);

        object Order(OrderState o) => new { id = o.id, model = o.model, options = o.picks?.Count ?? 0, picked = o.picked };
        game.OrdersService.OnOrderStarted.Subscribe(o => Add("order_new", "A new order" + (o.picked ? "" : " to pick"), Order(o))).AddTo(subs);
        game.OrdersService.OnOrderPicked.Subscribe(o => Add("order_picked", $"Order picked: {o.model}", Order(o))).AddTo(subs);
        game.OrdersService.OnOrderCompleted.Subscribe(o => Add("order_completed", $"Order completed: {o.model}", Order(o))).AddTo(subs);
        game.OrdersService.OnOrderFailed.Subscribe(o => Add("order_failed", $"Order failed: {o.model}", Order(o))).AddTo(subs);

        game.NewcomersService.OnNewcomersArrival.Subscribe(_ => Add("newcomers", "Newcomers arrived: a group to pick",
            new { groups = game.NewcomersService.GetCurrentNewcomers()?.Count ?? 0 })).AddTo(subs);
        game.NewcomersService.OnNewcomersPicked.Subscribe(_ => Add("newcomers_picked", "Newcomers picked")).AddTo(subs);

        game.TradeService.OnTraderArrived.Subscribe(v => Add("trader_arrived", $"Trader arrived: {v?.trader}", new { trader = v?.trader })).AddTo(subs);
        game.TradeService.OnTraderDepartured.Subscribe(v => Add("trader_left", $"Trader left: {v?.trader}", new { trader = v?.trader })).AddTo(subs);

        game.GladesService.OnGladeRevealed.Subscribe(g => Add("glade_revealed", $"Glade revealed: {g.model} ({g.dangerLevel})",
            new
            {
                model = g.model, danger = g.dangerLevel.ToString(), fields = g.fields?.Count ?? 0, x = g.fields?.FirstOrDefault().x, y = g.fields?.FirstOrDefault().y,
                // What the player sees once it opens: its glade events, rewards, deposits, ruins, springs, lakes and ore
                contents = new
                {
                    events = g.relics?.Select(r => r.name).ToList(),
                    rewards = g.rewards?.Select(r => r.name).ToList(),
                    deposits = g.deposits?.Select(d => d.model).ToList(),
                    buildings = g.buildings?.Select(b => b.name).ToList(),
                    springs = g.springs?.Count,
                    lakes = g.lakes?.Count,
                    ore = g.ore?.Count,
                },
            })).AddTo(subs);
        game.GameBlackboardService.OnRelicResolved.Subscribe(r => Add("glade_event_solved", $"Glade event solved: {r.ModelName}", new { id = r.Id, model = r.ModelName })).AddTo(subs);

        game.VillagersService.OnNewVillager.Subscribe(v => Add("villager_new", $"A {v.Race} villager joined", new { race = v.Race })).AddTo(subs);
        game.VillagersService.OnVillagerRemoved.Subscribe(v => Add("villager_lost", $"A {v.Race} villager is gone (died or left)", new { race = v.Race })).AddTo(subs);

        game.ReputationService.OnGameResult.Subscribe(won => Add("game_result", won ? "The settlement is won" : "The settlement is lost", new { won })).AddTo(subs);

        game.MonitorsService.Alerts.Subscribe(alerts =>
        {
            HashSet<string> now = new(alerts.Where(a => a != null && !a.dismissed).Select(a => a.text));
            foreach (string text in now.Where(t => !s_AlertTexts.Contains(t)))
            {
                Add("alert", text);
            }

            s_AlertTexts = now;
        }).AddTo(subs);

        // A news item the log has not seen; the property's first value (on subscribe) is the news already there
        game.NewsService.News.Subscribe(news =>
        {
            foreach (News item in Enumerable.Reverse(news ?? new List<News>()).Where(n => n != null && !s_SeenNews.Contains(n)).ToList())
            {
                s_SeenNews.Add(item);
                if (s_NewsPrimed)
                {
                    Add("news", item.content, string.IsNullOrEmpty(item.description) ? null : new { description = item.description });
                }
            }

            s_NewsPrimed = true;
        }).AddTo(subs);

        IServices app = (MainController.Instance as MainController)?.AppServices;
        app?.PopupsService.AnyPopupShown.Subscribe(p => Add("popup", $"Popup: {p.GetType().Name}", new { popup = p.GetType().Name })).AddTo(subs);
    }

    /// <summary>GET /events: {since} (an id; default 0), {kinds} (comma list), {limit} (default 100, the latest).</summary>
    public static object List(HttpRequest request)
    {
        long since = (long)request.Float("since", 0f);
        HashSet<string> kinds = Kinds(request.Str("kinds"));
        int limit = Mathf.Clamp(request.Int("limit", 100), 1, Capacity);
        List<Entry> found = s_Log.Where(e => e.id > since && (kinds == null || kinds.Contains(e.kind))).ToList();
        return new
        {
            last = LastId,
            count = found.Count,
            events = found.Skip(Math.Max(0, found.Count - limit)).ToList(),
            kinds = AllKinds,
        };
    }

    public static List<Entry> Since(long since) => s_Log.Where(e => e.id > since).ToList();

    /// <summary>A comma list of kinds, "decision" for <see cref="DecisionKinds"/>, "any" or null for all.</summary>
    public static HashSet<string> Kinds(string list)
    {
        if (string.IsNullOrWhiteSpace(list) || list.Trim() == "any")
        {
            return null;
        }

        HashSet<string> kinds = new();
        foreach (string part in list.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0))
        {
            if (part == "decision")
            {
                kinds.UnionWith(DecisionKinds);
            }
            else if (AllKinds.Contains(part))
            {
                kinds.Add(part);
            }
            else
            {
                throw new ApiException(400, $"unknown event kind '{part}': {string.Join(", ", AllKinds)}, or decision / any");
            }
        }

        return kinds;
    }

    // ---- time_run ----

    /// <summary>One run of the clock until an event of the wanted kinds, or a game-time limit; the game is paused at the stop.</summary>
    public static class Run
    {
        private static bool s_Active;
        private static HashSet<string> s_Until;
        private static long s_From;
        private static float s_StartTime;
        private static float s_StopAt;
        private static string s_StoppedBy;
        private static Entry s_StopEvent;
        private static float s_StartedReal;

        public static object Start(HttpRequest request)
        {
            IGameServices game = State.RequireGame();
            ITimeScaleService time = game.TimeScaleService;
            float speed = request.Float("speed", 3f);
            // Only the game's own speeds: faster (time_fast) changed what the villagers ate over a year (B-07, TODO)
            if (!TimeScaleService.Speeds.Any(s => s > 0f && Mathf.Approximately(s, speed)))
            {
                throw new ApiException(400, $"speed {speed}: one of the game's speeds above 0 ({string.Join(", ", TimeScaleService.Speeds.Where(s => s > 0f))})");
            }

            if (time is TimeScaleService locked && locked.IsLocked())
            {
                throw new ApiException(409, $"the clock is held by {string.Join(", ", HeldBy() ?? new List<string>())} (a popup, a tutorial script, the result screen): answer it first; ui_status and tutorial_status say what it waits for");
            }

            if (game.ReputationService.IsGameFinished() && !game.StateService.GameObjectives.finished)
            {
                throw new ApiException(409, "the settlement has ended and its result screen waits: result_continue");
            }

            s_Until = Kinds(request.Str("until", "decision"));
            s_From = LastId;
            s_StartTime = game.GameTimeService.Time;
            s_StopAt = s_StartTime + Mathf.Clamp(request.Float("max_game_seconds", 240f), 1f, 36000f);
            s_StoppedBy = null;
            s_StopEvent = null;
            s_StartedReal = Time.realtimeSinceStartup;
            s_Active = true;
            Fast.Off();
            time.Change(speed, userBased: false); // as the speed buttons; this also unpauses
            return Status();
        }

        public static object Status() => new
        {
            active = s_Active,
            until = s_Until?.ToList(),
            from = s_From,
            gameTimeStart = Json.R(s_StartTime),
            gameTime = State.Game != null ? Json.R(State.Game.GameTimeService.Time) : (float?)null,
            stopAt = Json.R(s_StopAt),
            stoppedBy = s_StoppedBy,
            stopEvent = s_StopEvent,
            realSeconds = Json.R(Time.realtimeSinceStartup - s_StartedReal),
            paused = State.Game?.TimeScaleService.IsPaused(),
            fast = Fast.Active ? Fast.Scale : (float?)null,
            gameSecondsPerRealSecond = Time.realtimeSinceStartup - s_StartedReal > 0.5f
                ? Json.R(((State.Game?.GameTimeService.Time ?? s_StartTime) - s_StartTime) / (Time.realtimeSinceStartup - s_StartedReal))
                : 0f,
            clockHeldBy = HeldBy(),
        };

        private static List<string> HeldBy() =>
            State.Game?.TimeScaleService is TimeScaleService t && t.IsLocked() ? t.locks.Keys.Select(o => o?.GetType().Name).ToList() : null;

        /// <summary>POST /time/run/stop: pause and end the run (the bridge's own timeout).</summary>
        public static object Stop()
        {
            Finish("stopped by the caller", null);
            return Status();
        }

        private static void Finish(string why, Entry entry)
        {
            if (!s_Active)
            {
                return;
            }

            s_Active = false;
            s_StoppedBy = why;
            s_StopEvent = entry;
            IGameServices game = State.Game;
            if (game != null && !game.TimeScaleService.IsPaused())
            {
                game.TimeScaleService.Change(0f, userBased: false, force: true);
            }
        }

        public static void OnEvent(Entry entry)
        {
            if (s_Active && entry.id > s_From && (s_Until == null || s_Until.Contains(entry.kind)))
            {
                Finish(entry.kind, entry);
            }
        }

        public static void Tick(IGameServices game)
        {
            if (!s_Active)
            {
                return;
            }

            if (game.GameTimeService.Time >= s_StopAt)
            {
                Finish("max_game_seconds", null);
            }
            else if (game.TimeScaleService.IsPaused())
            {
                // The game's autopause (the player's settings: a season's start, newcomers, the trader, a glade; the window losing the focus)
                Finish(Application.isFocused ? "the game paused itself (its autopause settings): time_run again to go on" : "the game paused as its window lost the focus (its background autopause)", null);
            }
            else if (game.TimeScaleService is TimeScaleService locked && locked.IsLocked())
            {
                // A popup or a script took the clock: the run cannot go on without an answer
                Finish("clock held by " + string.Join(", ", HeldBy() ?? new List<string>()), null);
            }
        }

        public static void OutsideSettlement()
        {
            if (s_Active)
            {
                s_Active = false;
                s_StoppedBy = "left the settlement";
            }
        }
    }
}
