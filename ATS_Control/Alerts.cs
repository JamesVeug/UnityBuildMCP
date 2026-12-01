using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite.Buildings;
using Eremite.Model;
using Eremite.Services;
using Eremite.Services.Monitors;

namespace UnityMcp.Control;

/// <summary>
/// B-14: what needs attention, in the game's words: the alerts its monitors raise on the HUD (MonitorsService: no firekeeper,
/// starvation, a camp with nothing to cut, a cornerstone to choose...) and its news log (NewsService), as the HUD lists them.
/// </summary>
internal static class AlertTools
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

    /// <summary>The alerts in force, as the HUD's alerts list holds them (most severe first, then newest).</summary>
    public static List<MonitorAlert> Current(IGameServices game) =>
        (game.MonitorsService as MonitorsService)?.alerts.Value?.Where(a => a != null).ToList() ?? new List<MonitorAlert>();

    /// <summary>GET /alerts: every alert in force with its severity, text and description; {dismissed: true} keeps the dismissed ones.</summary>
    public static object Alerts(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        bool dismissed = request.Bool("dismissed", false);
        float now = game.GameTimeService.Time;
        List<MonitorAlert> alerts = Current(game).Where(a => dismissed || !a.dismissed)
            .OrderByDescending(a => a.severity).ThenByDescending(a => a.showTime).ToList();
        return new
        {
            count = alerts.Count,
            note = "the game's monitors' alerts, as its HUD alerts list shows them: severity (Critical, Warning, Info), the line on the HUD (text) and " +
                   "its tooltip (description); news has the game's log",
            alerts = alerts.Select(a => new
            {
                severity = a.severity.ToString(),
                text = Text(() => a.text),
                description = Text(() => a.dynamicDescriptionCallback != null ? a.dynamicDescriptionCallback(a) : a.description),
                secondsAgo = Json.R(now - a.showTime),
                dismissed = a.dismissed ? true : (bool?)null,
                canBeDismissed = a.canBeDismissed,
            }).ToList(),
        };
    }

    /// <summary>GET /news: the game's news log, newest first ({limit: 30}), with what each is about.</summary>
    public static object News(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        int limit = Math.Max(1, request.Int("limit", 30));
        float now = game.GameTimeService.Time;
        List<News> news = (game.NewsService as NewsService)?.currentNews.Value?.Where(n => n != null).ToList() ?? new List<News>();
        return new
        {
            count = news.Count,
            note = "the game's news log as its HUD shows it, newest first; about: the building or villager it concerns, when there is one",
            news = news.Take(limit).Select(n => new
            {
                text = Text(() => n.content),
                description = Text(() => n.description),
                secondsAgo = Json.R(now - n.showTime),
                about = About(n.broadcaster),
            }).ToList(),
        };
    }

    private static object About(object broadcaster) => broadcaster switch
    {
        null => null,
        Building b => new { building = b.ModelName, id = b.Id, displayName = Text(() => b.DisplayName) },
        _ => new { kind = broadcaster.GetType().Name },
    };
}
