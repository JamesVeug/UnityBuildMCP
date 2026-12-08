using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TotS;
using TotS.DateTime;
using TotS.Decoration;
using TotS.SaveGame;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// The game's clock and day cycle: <c>DateTimeManager</c> (date, time, day period, season, whether time runs), the
/// player's sleepiness (drowsy at 9 PM, passing out at midnight), the beds (<c>DayTransitionTrigger</c>) and the
/// day transition in progress. Also the test aids that move time without sleeping.
/// </summary>
internal static class Clock
{
    internal static DateTimeManager Manager() => Singleton<DateTimeManager>.TryGetInstance(out DateTimeManager m) ? m : null;

    internal static DateTimeManager Require()
    {
        DateTimeManager manager = Manager();
        if (manager == null)
        {
            throw new ApiException(409, "no DateTimeManager: load a world first");
        }

        return manager;
    }

    // ---- formatting ----

    internal static int Minutes(ShireTime time) => (int)time.TimeSpan.TotalMinutes;

    internal static string Hhmm(int minutesOfDay)
    {
        minutesOfDay = ((minutesOfDay % 1440) + 1440) % 1440;
        int h = minutesOfDay / 60, m = minutesOfDay % 60;
        return $"{(h + 11) % 12 + 1}:{m:00} {(h >= 12 ? "PM" : "AM")}";
    }

    internal static string Hhmm(float hours) => Hhmm(Mathf.RoundToInt(hours * 60f));

    internal static string Text(ShireDateTime dt) => $"{dt.Date.ToStringLong()} {Hhmm(Minutes(dt.Time))}";

    internal static object Stamp(ShireDateTime dt) => new
    {
        text = Text(dt),
        year = dt.Date.Year,
        month = dt.Date.Month,
        monthName = Safe(() => ShireDateTimeConstants.MonthNames[dt.Date.Month]),
        day = dt.Date.Day,
        weekday = Safe(() => ShireDateTimeConstants.DaysOfTheWeek[dt.Date.GetDayOfWeekIndex()]),
        hour = dt.Time.TimeSpan.Hours,
        minute = dt.Time.TimeSpan.Minutes,
        time = Hhmm(Minutes(dt.Time)),
        totalDays = dt.Date.GetTotalDays(),
    };

    /// <summary>Game minutes from <paramref name="from"/> until <paramref name="minutesOfDay"/> on <paramref name="date"/>.</summary>
    private static long MinutesUntil(ShireDateTime from, ShireDate date, int minutesOfDay) =>
        (date.GetTotalDays() - from.Date.GetTotalDays()) * 1440L + minutesOfDay - Minutes(from.Time);

    private static object Until(DateTimeManager manager, long gameMinutes) => new
    {
        gameMinutes,
        // Only while time runs (it stops in menus, dialogue, cutscenes)
        realSeconds = Json.R(gameMinutes * manager.GameHourDurationInRealTimeSeconds / 60f),
    };

    // ---- day periods ----

    private static readonly ShireDateTimeConstants.DayPeriod[] s_Periods =
    {
        ShireDateTimeConstants.DayPeriod.Dawn, ShireDateTimeConstants.DayPeriod.Morning, ShireDateTimeConstants.DayPeriod.Afternoon,
        ShireDateTimeConstants.DayPeriod.Evening, ShireDateTimeConstants.DayPeriod.Night,
    };

    /// <summary>Start and end hour of each day period in a season (the end of Night is the end of the waking day).</summary>
    internal static List<(ShireDateTimeConstants.DayPeriod period, float start, float end)> Periods(DateTimeManager manager, ShireDateTimeConstants.Season season) =>
        s_Periods.Select(p =>
        {
            (float start, float end) = manager.TimeDatabase.GetDayPeriodStartAndEndTimeForSeason(p, season);
            return (p, start, end);
        }).ToList();

    /// <summary>When the next of these periods starts, from now: today if still ahead, else tomorrow.</summary>
    private static object NextStart(DateTimeManager manager, IEnumerable<ShireDateTimeConstants.DayPeriod> periods)
    {
        ShireDateTime now = manager.CurrentDateTime;
        HashSet<ShireDateTimeConstants.DayPeriod> wanted = new(periods);
        (ShireDateTimeConstants.DayPeriod period, long minutes, ShireDate date)? best = null;
        for (int dayOffset = 0; dayOffset <= 1; dayOffset++)
        {
            ShireDate date = now.Date.AddDays(dayOffset);
            foreach (var (period, start, _) in Periods(manager, date.GetSeason()))
            {
                if (!wanted.Contains(period))
                {
                    continue;
                }

                long minutes = MinutesUntil(now, date, Mathf.RoundToInt(start * 60f));
                if (minutes > 0 && (best == null || minutes < best.Value.minutes))
                {
                    best = (period, minutes, date);
                }
            }
        }

        if (best == null)
        {
            return null;
        }

        return new
        {
            period = best.Value.period.ToString(),
            at = Text(now.AddMinutes((int)best.Value.minutes)),
            @in = Until(manager, best.Value.minutes),
        };
    }

    // ---- beds ----

    internal static List<DayTransitionTrigger> Beds() =>
        Object.FindObjectsOfType<DayTransitionTrigger>().Where(b => b != null && b.isActiveAndEnabled).ToList();

    internal static bool AllowedNow(DayTransitionTrigger bed, DateTimeManager manager) =>
        bed.m_ValidInteractionDayPeriods != null && bed.m_ValidInteractionDayPeriods.Contains(manager.CurrentDayPeriod);

    /// <summary>
    /// Walkable points beside the bed: its valid bedside spawn points (where the player wakes up), else the nearest
    /// NavMesh point within 1.5 m.
    /// </summary>
    internal static List<Vector3> Bedside(DayTransitionTrigger bed)
    {
        List<Vector3> points = new();
        BedSpawnPointProvider provider = bed.m_SpawnPointProvider;
        if (provider != null && provider.m_Colliders != null)
        {
            bool[] valid = provider.SpawnPointValidityState;
            for (int i = 0; i < provider.m_Colliders.Length; i++)
            {
                if (provider.m_Colliders[i] != null && (valid == null || (i < valid.Length && valid[i])))
                {
                    points.Add(provider.m_Colliders[i].transform.position);
                }
            }
        }

        if (points.Count == 0 && NavMesh.SamplePosition(bed.transform.position, out NavMeshHit hit, 1.5f, NavMesh.AllAreas))
        {
            points.Add(hit.position);
        }

        return points;
    }

    /// <summary>
    /// Whether the player can walk to the bed: a complete NavMesh path to a bedside point (true), or unknown (null).
    /// A partial path proves nothing: long or winding paths come back partial (a 69 m one from 32 m away ended at the
    /// home's front door, yet the walk got in by the road graph). Also the bedside point, to walk or warp to.
    /// </summary>
    internal static (bool? reachable, Vector3? bedside) Reach(DayTransitionTrigger bed, Player player)
    {
        List<Vector3> points = Bedside(bed);
        if (points.Count == 0 || player == null)
        {
            return (null, null);
        }

        NavMeshAgent agent = player.Movement != null ? player.Movement.NavAgent : null;
        int mask = agent != null ? agent.areaMask : NavMesh.AllAreas;
        Vector3 from = player.transform.position;
        Vector3 start = NavMesh.SamplePosition(from, out NavMeshHit startHit, 2f, mask) ? startHit.position : from;
        Vector3? first = null;
        foreach (Vector3 point in points)
        {
            if (!NavMesh.SamplePosition(point, out NavMeshHit hit, 1f, mask))
            {
                continue;
            }

            first ??= hit.position;
            NavMeshPath path = new();
            if (NavMesh.CalculatePath(start, hit.position, mask, path) && path.status == NavMeshPathStatus.PathComplete)
            {
                return (true, hit.position);
            }
        }

        return (null, first ?? points[0]);
    }

    internal static object DescribeBed(DayTransitionTrigger bed, DateTimeManager manager, Vector3? from)
    {
        ShireDateTimeConstants.DayPeriod[] valid = bed.m_ValidInteractionDayPeriods ?? Array.Empty<ShireDateTimeConstants.DayPeriod>();
        bool allowed = manager != null && AllowedNow(bed, manager);
        (bool? reachable, Vector3? bedside) = PlayerManager.TryGetActivePlayer(out Player player) && player != null ? Reach(bed, player) : (null, null);
        return new
        {
            name = bed.name,
            path = Json.Path(bed.transform),
            position = Json.V(bed.transform.position),
            distance = from.HasValue ? Json.R(Vector3.Distance(from.Value, bed.transform.position)) : (float?)null,
            // The day periods in which Use on it starts the night (m_ValidInteractionDayPeriods)
            validPeriods = valid.Select(p => p.ToString()).ToList(),
            sleepAllowedNow = allowed,
            // The trigger's own flag, set on each DayPeriodChangedEvent; Use outside these periods only plays a bark
            interactable = bed.m_IsInteractable,
            sleepAllowedFrom = allowed || manager == null ? null : NextStart(manager, valid),
            // A walkable spot beside it (where the player wakes up), and whether the player can walk there now:
            // true = a complete NavMesh path; null = only a partial one, which long or winding walks still manage by the road graph
            bedside = bedside.HasValue ? Json.V(bedside.Value) : null,
            reachableOnFoot = reachable,
        };
    }

    // ---- the day transition in progress ----

    internal static DayTransitionGameState TransitionState() =>
        Singleton<TotsGameStates>.TryGetInstance(out TotsGameStates states) ? states.DayTransitionGameState : null;

    /// <summary>The running day transition's sequence (DayTransitionTrigger, PassOut, Debug, FestivalEndedTrigger) and sub-state, or nulls.</summary>
    internal static (string sequence, string subState) Transition()
    {
        DateTimeManager manager = Manager();
        if (manager == null || manager.m_ActiveDayTransitionController == null)
        {
            return (null, null);
        }

        DayTransitionGameState.DayTransitionSequence sequence = TransitionState()?.m_ActiveSequence;
        return (sequence?.Identifier ?? "?", sequence?.ActiveSubState?.DebugName);
    }

    // ---- GET /time ----

    public static object Describe(HttpRequest request)
    {
        DateTimeManager manager = Require();
        ShireDateTime now = manager.CurrentDateTime;
        Vector3? from = PlayerManager.TryGetActivePlayer(out Player player) && player != null ? player.transform.position : (Vector3?)null;
        DateTimeManager.PlayerSleepController sleep = manager.m_PlayerSleepController;
        (string sequence, string subState) = Transition();

        object sleepInfo = null;
        if (sleep != null)
        {
            int drowsy = Minutes(sleep.m_PlayerDrowsyTime);
            int fallAsleep = Minutes(sleep.m_TimeAtWhichPlayerBeginsFallingAsleep);
            int passOut = Minutes(sleep.m_TimeAtWhichPlayerPassesOut);
            ShireDate passOutDate = sleep.m_NextPassOutDate;
            long untilPassOut = MinutesUntil(now, passOutDate, passOut);
            // Drowsiness starts on the evening before the pass-out date when pass-out is after midnight
            ShireDate drowsyDate = drowsy > passOut ? passOutDate.AddDays(-1) : passOutDate;
            long untilDrowsy = MinutesUntil(now, drowsyDate, drowsy);
            string[] mailKeys = sleep.m_FallenAsleepMailKeys ?? Array.Empty<string>();
            int fallen = sleep.NumberOfTimesPlayerHasFallenAsleep;
            sleepInfo = new
            {
                // Normal, Drowsy (9 PM on), FallingAsleep (the hobbit nods off on the spot), PassedOut (the PassOut night runs)
                state = sleep.SleepState.ToString(),
                enabled = manager.EnablePlayerSleep,
                drowsyAt = Hhmm(drowsy),
                fallsAsleepAt = Hhmm(fallAsleep),
                passesOutAt = $"{Hhmm(passOut)} on {passOutDate.ToStringLong()}",
                untilDrowsy = untilDrowsy > 0 ? Until(manager, untilDrowsy) : null,
                untilPassOut = Until(manager, untilPassOut),
                // The HUD flashes in the last hour before passing out
                reminder = sleep.DoSleepReminder,
                timesFallenAsleep = fallen,
                passOutMailSent = sleep.m_MailSent,
                nextPassOutMail = mailKeys.Length > 0 ? mailKeys[Mathf.Clamp(fallen, 0, mailKeys.Length - 1)] : null,
                sleepHours = sleep.SleepDuration,
            };
        }

        List<DayTransitionTrigger> beds = Beds();
        return new
        {
            now = Stamp(now),
            dayPeriod = manager.CurrentDayPeriod.ToString(),
            progressThroughPeriod = Json.R(manager.GetProgressThroughCurrentDayPeriod()),
            season = manager.CurrentSeason.ToString(),
            seasonOverridden = manager.IsSeasonOverriden,
            weather = manager.CurrentWeatherCondition.ToString(),
            // Time only runs in states that allow it (roaming); menus, dialogue and cutscenes stop it
            timeIsRunning = manager.TimeIsRunning,
            timeStoppedByOverride = manager.TimeRunningOverrideActive,
            realSecondsPerGameHour = Json.R(manager.GameHourDurationInRealTimeSeconds),
            periods = Periods(manager, now.Date.GetSeason()).Select(p => new { period = p.period.ToString(), from = Hhmm(p.start), to = Hhmm(p.end) }).ToList(),
            sleep = sleepInfo,
            dayTransition = sequence == null ? null : new { sequence, subState },
            transitions = DayWatch.Instance.Describe(),
            beds = beds.OrderBy(b => from.HasValue ? Vector3.Distance(from.Value, b.transform.position) : 0f)
                .Take(request.Int("limit", 10))
                .Select(b => DescribeBed(b, manager, from)).ToList(),
            bedsNote = beds.Count == 0 ? "no bed (DayTransitionTrigger) is loaded near the player: beds are home furniture, loaded with the home" : null,
        };
    }

    /// <summary>A short summary for /state.</summary>
    public static object Summary()
    {
        DateTimeManager manager = Manager();
        if (manager == null)
        {
            return null;
        }

        (string sequence, string subState) = Transition();
        return new
        {
            now = Text(manager.CurrentDateTime),
            dayPeriod = manager.CurrentDayPeriod.ToString(),
            season = manager.CurrentSeason.ToString(),
            running = manager.TimeIsRunning,
            sleepState = manager.m_PlayerSleepController?.SleepState.ToString(),
            dayTransition = sequence == null ? null : new { sequence, subState },
        };
    }

    // ---- test aids: move time without sleeping ----

    private static void RequireNoTransition(DateTimeManager manager)
    {
        if (manager.m_ActiveDayTransitionController != null)
        {
            (string sequence, string subState) = Transition();
            throw new ApiException(409, $"a day transition is running ({sequence}, {subState}): finish it first (POST /sleep follows it)");
        }
    }

    /// <summary>POST /time/set: the debug panel's same-day change, DateTimeManager.OverrideTimeWithoutSleepSequence.</summary>
    public static object Set(HttpRequest request)
    {
        DateTimeManager manager = Require();
        RequireNoTransition(manager);
        ShireDateTime before = manager.CurrentDateTime;
        int target;
        if (request.Has("addMinutes") || request.Has("addHours"))
        {
            target = Minutes(before.Time) + request.Int("addMinutes", 0) + request.Int("addHours", 0) * 60;
        }
        else if (request.Has("hour"))
        {
            target = request.Int("hour", 0) * 60 + request.Int("minute", 0);
        }
        else
        {
            throw new ApiException(400, "give {hour, minute} (0-23, 0-59) or {addMinutes} / {addHours}");
        }

        if (target < 0 || target >= 1440)
        {
            throw new ApiException(400, $"{Hhmm(target)} is on another day: /time/set stays on {before.Date.ToStringLong()} (0:00-23:59). " +
                                        "To move to another day use POST /time/next-day, which runs the game's night so day-change logic (quests, plants, autosave) runs");
        }

        ShireDateTime after = new(before.Date, new ShireTime(target / 60, target % 60));
        manager.OverrideTimeWithoutSleepSequence(after, updateWeatherCondition: false);
        return new
        {
            before = Text(before),
            now = Stamp(manager.CurrentDateTime),
            dayPeriod = manager.CurrentDayPeriod.ToString(),
            note = "test aid: the new time is written into the next save (back up first)",
        };
    }

    /// <summary>POST /time/speed: real seconds per game hour (the debug panel's slider), and pausing the clock.</summary>
    public static object Speed(HttpRequest request)
    {
        DateTimeManager manager = Require();
        if (request.Has("realSecondsPerGameHour"))
        {
            float seconds = request.Float("realSecondsPerGameHour", 45f);
            if (seconds < 0.5f || seconds > 3600f)
            {
                throw new ApiException(400, "realSecondsPerGameHour must be 0.5..3600 (the game's default is 45)");
            }

            manager.GameHourDurationInRealTimeSeconds = seconds;
        }

        if (request.Has("pause"))
        {
            manager.OverrideEnableTiming(!request.Bool("pause", false));
        }

        return new
        {
            realSecondsPerGameHour = Json.R(manager.GameHourDurationInRealTimeSeconds),
            timeIsRunning = manager.TimeIsRunning,
            paused = manager.TimeRunningOverrideActive,
            note = "test aid: lasts until the world is reloaded; the clock it moves is saved",
        };
    }

    /// <summary>
    /// POST /time/next-day: the debug panel's "go to tomorrow", DoDayTransition("Debug", date): fade, the night
    /// cutscene, the day summary, the new-day shot, then the autosave, but no bed, confirmation or going-to-bed scene.
    /// The sleep job follows it and confirms the summary.
    /// </summary>
    public static object NextDay(HttpRequest request)
    {
        DateTimeManager manager = Require();
        RequireNoTransition(manager);
        if (!PlayerManager.TryGetActivePlayer(out Player player) || player == null)
        {
            throw new ApiException(409, "no active player: load a world first");
        }

        int days = request.Int("days", 1);
        if (request.Has("season") || request.Has("day"))
        {
            // The next date (from tomorrow, up to a year ahead) in that season, on that day of its month (1-14)
            ShireDateTimeConstants.Season? season = null;
            if (request.Has("season"))
            {
                if (!Enum.TryParse(request.Str("season"), true, out ShireDateTimeConstants.Season parsed))
                {
                    throw new ApiException(400, "season must be one of " + string.Join(", ", Enum.GetNames(typeof(ShireDateTimeConstants.Season))));
                }

                season = parsed;
            }

            int day = request.Int("day", 1);
            ShireDate today = manager.CurrentDateTime.Date;
            days = 0;
            for (int d = 1; d <= 400 && days == 0; d++)
            {
                ShireDate candidate = today.AddDays(d);
                if ((!season.HasValue || candidate.GetSeason() == season.Value) && candidate.Day == day)
                {
                    days = d;
                }
            }

            if (days == 0)
            {
                throw new ApiException(400, $"no date with day {day}" + (season.HasValue ? $" in {season}" : "") + " within a year (days run 1-14 in each season's month)");
            }
        }
        else if (days < 1 || days > 112)
        {
            throw new ApiException(400, "days must be 1..112");
        }

        ShireDate date = manager.CurrentDateTime.Date.AddDays(days);
        int dawn = Mathf.RoundToInt(manager.TimeDatabase.GetDayPeriodStartAndEndTimeForSeason(ShireDateTimeConstants.DayPeriod.Dawn, date.GetSeason()).Item1 * 60f);
        int minutes = request.Has("hour") ? request.Int("hour", 0) * 60 + request.Int("minute", 0) : dawn;
        if (minutes < 0 || minutes >= 1440)
        {
            throw new ApiException(400, "hour must be 0-23 and minute 0-59");
        }

        ShireDateTime target = new(date, new ShireTime(minutes / 60, minutes % 60));
        bool teleport = request.Bool("teleport", false);
        bool teleportBefore = manager.TeleportPlayerOnDebugSequence;
        manager.OverrideTeleportPlayerOnDebugSequence(teleport);
        try
        {
            // The teleport location (the player's own spot, or the wake-up spot by a bed at home) is taken now
            manager.DoDayTransition(DayTransitionGameState.sDebugSequenceIdentifier, target);
        }
        finally
        {
            manager.OverrideTeleportPlayerOnDebugSequence(teleportBefore);
        }

        if (manager.m_ActiveDayTransitionController == null)
        {
            throw new ApiException(500, "the game did not start a day transition (no DayTransitionController prefab?)");
        }

        return SleepJob.Instance.Follow(request, $"started the game's debug day transition to {Text(target)}" + (teleport ? " (teleporting to the wake-up spot)" : " (staying put)"));
    }

    internal static T Safe<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception)
        {
            return default;
        }
    }
}

/// <summary>
/// Watches the day transitions every frame: which sequence ran, each sub-state with its time, the date before and
/// after, and the player's sleepiness changes (Drowsy, FallingAsleep, PassedOut). Pass-outs show up here as a
/// "PassOut" sequence.
/// </summary>
internal sealed class DayWatch : MonoBehaviour
{
    internal sealed class Record
    {
        public string Sequence;
        public float Start;
        public string From;
        public string To;
        public float Seconds;
        public bool Finished;
        public string Ended;
        public readonly List<(string subState, float at)> SubStates = new();
        public string Last => SubStates.Count > 0 ? SubStates[SubStates.Count - 1].subState : null;

        public object Describe() => new
        {
            sequence = Sequence,
            from = From,
            to = To,
            finished = Finished,
            // completed (through SequenceToRoamingFade), or cancelled (left at the confirmation)
            ended = Ended,
            seconds = Json.R(Finished ? Seconds : Time.realtimeSinceStartup - Start),
            subStates = SubStates.Select(s => new { subState = s.subState, at = Json.R(s.at) }).ToList(),
        };
    }

    public static DayWatch Instance { get; private set; }

    public Record Current { get; private set; }
    public Record Last { get; private set; }
    public int Started { get; private set; }
    public int PassOuts { get; private set; }

    private readonly List<string> m_SleepEvents = new();
    private string m_SleepState;
    private DateTimeManager m_Manager;

    private void Awake() => Instance = this;

    private void Update()
    {
        try
        {
            Watch();
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogError(e);
            enabled = false;
        }
    }

    private void Watch()
    {
        DateTimeManager manager = Clock.Manager();
        if (manager != m_Manager)
        {
            // A new world: forget the old one's sleep state (not the transition records)
            m_Manager = manager;
            m_SleepState = null;
        }

        if (manager == null)
        {
            if (Current != null)
            {
                Finish("world unloaded");
            }

            return;
        }

        string sleep = manager.m_PlayerSleepController?.SleepState.ToString();
        if (sleep != m_SleepState)
        {
            if (m_SleepState != null)
            {
                Note($"{Clock.Text(manager.CurrentDateTime)}: sleep state {m_SleepState} -> {sleep}");
            }

            m_SleepState = sleep;
        }

        (string sequence, string subState) = Clock.Transition();
        if (sequence != null && Current == null)
        {
            Current = new Record { Sequence = sequence, Start = Time.realtimeSinceStartup, From = Clock.Text(manager.CurrentDateTime) };
            Started++;
            if (sequence == DayTransitionGameState.sPassOutSequenceIdentifier)
            {
                PassOuts++;
            }

            Note($"{Current.From}: day transition '{sequence}' started");
            ControlPlugin.Log.LogInfo($"Day transition '{sequence}' started at {Current.From}");
        }

        if (Current != null && sequence != null && subState != null && subState != Current.Last)
        {
            Current.SubStates.Add((subState, Time.realtimeSinceStartup - Current.Start));
            ControlPlugin.Log.LogInfo($"Day transition '{Current.Sequence}': {subState} at {Time.realtimeSinceStartup - Current.Start:0.0}s");
        }

        if (sequence == null && Current != null)
        {
            Finish(Current.Last == "SequenceToRoamingFade" ? "completed" : Current.Last == "TransitionConfirmation" ? "cancelled" : $"ended in {Current.Last ?? "?"}");
        }
    }

    private void Finish(string how)
    {
        Record record = Current;
        record.Finished = true;
        record.Ended = how;
        record.Seconds = Time.realtimeSinceStartup - record.Start;
        DateTimeManager manager = Clock.Manager();
        record.To = manager != null ? Clock.Text(manager.CurrentDateTime) : null;
        Note($"{record.To}: day transition '{record.Sequence}' {how} after {record.Seconds:0.0}s");
        ControlPlugin.Log.LogInfo($"Day transition '{record.Sequence}' {how}: {record.From} -> {record.To} in {record.Seconds:0.0}s");
        Last = record;
        Current = null;
    }

    private void Note(string text)
    {
        m_SleepEvents.Add(text);
        if (m_SleepEvents.Count > 12)
        {
            m_SleepEvents.RemoveAt(0);
        }
    }

    public object Describe() => new
    {
        current = Current?.Describe(),
        last = Last?.Describe(),
        started = Started,
        passOuts = PassOuts,
        // Sleepiness changes and transitions seen since the game started, oldest first (last 12)
        events = m_SleepEvents.ToList(),
    };
}

/// <summary>
/// The sleep job: find a bed and walk to it, press Use, confirm "sleep until morning", wait through the night's
/// sub-states, press Continue on the day summary, and wait until the player is roaming on the new day. When a day
/// transition is already running (passing out, or POST /time/next-day) it follows that one instead.
/// </summary>
internal sealed class SleepJob : MonoBehaviour
{
    public static SleepJob Instance { get; private set; }

    private Coroutine m_Routine;
    private string m_Phase = "idle";
    private string m_Error;
    private float m_Start;
    private readonly List<object> m_Steps = new();
    private object m_Result;
    private object m_Bed;

    private void Awake() => Instance = this;

    public bool Running => m_Routine != null;

    private void Log(string step)
    {
        m_Steps.Add(new { t = Json.R(Time.realtimeSinceStartup - m_Start), step });
        ControlPlugin.Log.LogInfo("sleep: " + step);
    }

    private void Begin(string first)
    {
        if (m_Routine != null)
        {
            throw new ApiException(409, "a sleep job is already running: GET /sleep, or POST /sleep/stop");
        }

        m_Steps.Clear();
        m_Result = null;
        m_Error = null;
        m_Bed = null;
        m_Start = Time.realtimeSinceStartup;
        m_Phase = "starting";
        Log(first);
    }

    /// <summary>POST /sleep.</summary>
    public object Start(HttpRequest request)
    {
        DateTimeManager manager = Clock.Require();
        if (!PlayerManager.TryGetActivePlayer(out Player player) || player == null)
        {
            throw new ApiException(409, "no active player: load a world first");
        }

        if (manager.m_ActiveDayTransitionController != null)
        {
            (string sequence, string subState) = Clock.Transition();
            return Follow(request, $"a day transition is already running ('{sequence}', {subState}): following it");
        }

        // The bed: by name or path, else the nearest one loaded
        List<DayTransitionTrigger> beds = Clock.Beds();
        string name = request.Str("bed");
        Vector3 at = player.transform.position;
        DayTransitionTrigger bed = beds
            .Where(b => name == null || b.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 || Json.Path(b.transform) == name)
            .OrderBy(b => Vector3.Distance(at, b.transform.position))
            .FirstOrDefault();
        if (bed == null)
        {
            throw new ApiException(404, beds.Count == 0
                ? "no bed (DayTransitionTrigger) is loaded near the player. Beds are furniture in the player's home and load with it: go home first (GET /time lists the beds loaded)"
                : $"no loaded bed matches '{name}'; loaded: " + string.Join(", ", beds.Select(b => Json.Path(b.transform))));
        }

        object described = Clock.DescribeBed(bed, manager, at);
        if (!Clock.AllowedNow(bed, manager) && !request.Bool("force", false))
        {
            ShireDateTimeConstants.DayPeriod[] valid = bed.m_ValidInteractionDayPeriods ?? Array.Empty<ShireDateTimeConstants.DayPeriod>();
            throw new ApiException(409, $"sleeping is not allowed yet: it is {manager.CurrentDayPeriod} ({Clock.Text(manager.CurrentDateTime)}), " +
                                        $"and this bed only works in {(valid.Length == 0 ? "no period" : string.Join(", ", valid))}. " +
                                        "Using it now only plays a bark. " + Newtonsoft.Json.JsonConvert.SerializeObject(described));
        }

        Begin($"bed '{Json.Path(bed.transform)}', {Vector3.Distance(at, bed.transform.position):0.0} m away; it is {manager.CurrentDayPeriod}, {Clock.Text(manager.CurrentDateTime)}");
        m_Bed = described;
        m_Routine = StartCoroutine(Guarded(Run(request, bed)));
        return Describe();
    }

    private static string WarpHint(DayTransitionTrigger bed, Player player, Vector3? bedside) =>
        $"The bed is still {Vector3.Distance(player.transform.position, bed.transform.position):0.0} m away. If its room cannot be walked into from here, " +
        (bedside.HasValue ? $"warp beside it (player_warp to {Autopilot.Fmt(bedside.Value)}) and sleep again." : "warp into its room and sleep again.");

    /// <summary>Follow a day transition that is already running (pass-out, debug): confirm the summary, wait for the new day.</summary>
    public object Follow(HttpRequest request, string why)
    {
        Begin(why);
        m_Routine = StartCoroutine(Guarded(Run(request, null)));
        return Describe();
    }

    public object Stop()
    {
        if (m_Routine != null)
        {
            StopCoroutine(m_Routine);
            m_Routine = null;
            if (Approach.Instance.Running)
            {
                Approach.Instance.Stop();
            }

            m_Phase = "stopped";
            Log("stopped by request");
        }

        return Describe();
    }

    public object Describe() => new
    {
        phase = m_Phase,
        running = m_Routine != null,
        error = m_Error,
        seconds = m_Phase == "idle" ? (float?)null : Json.R(Time.realtimeSinceStartup - m_Start),
        bed = m_Bed,
        steps = m_Steps.ToList(),
        result = m_Result,
        time = Clock.Summary(),
    };

    private IEnumerator Guarded(IEnumerator body)
    {
        while (true)
        {
            object current;
            try
            {
                if (!body.MoveNext())
                {
                    break;
                }

                current = body.Current;
            }
            catch (Exception e)
            {
                ControlPlugin.Log.LogError(e);
                Fail(e is ApiException ? e.Message : e.GetType().Name + ": " + e.Message);
                break;
            }

            yield return current;
        }

        m_Routine = null;
    }

    private void Fail(string error)
    {
        m_Error = error;
        m_Phase = "failed";
        Log("failed: " + error);
    }

    private static string GameState() =>
        Singleton<GameStateManager>.TryGetInstance(out GameStateManager m) ? m.CurrentState?.DebugName : null;

    private static string[] SaveFiles() =>
        Directory.Exists(Saves.SaveFolder) ? Directory.GetFiles(Saves.SaveFolder, "*.tots") : Array.Empty<string>();

    private IEnumerator Run(HttpRequest request, DayTransitionTrigger bed)
    {
        float timeout = Mathf.Clamp(request.Float("timeout", 240f), 10f, 900f);
        float deadline = m_Start + timeout;
        bool confirm = request.Bool("confirm", true);
        DateTimeManager manager = Clock.Require();
        // When following a transition already running, it began earlier
        string from = DayWatch.Instance.Current?.From ?? Clock.Text(manager.CurrentDateTime);
        HashSet<string> savesBefore = new(SaveFiles(), StringComparer.OrdinalIgnoreCase);

        // 1. Walk to the bed and press Use
        if (bed != null)
        {
            // First to the bedside spot where the game wakes the player: it is on the room's own floor. The approach's
            // stand points alone can pick a spot on the other side of the bedroom wall (nearer by path from outside).
            PlayerManager.TryGetActivePlayer(out Player walker);
            Vector3? bedside = Clock.Reach(bed, walker).bedside;
            if (bedside.HasValue && walker != null && Vector3.Distance(walker.transform.position, bedside.Value) > 1.2f)
            {
                m_Phase = "walking to the bedside";
                Log($"walking to the bedside spot {Autopilot.Fmt(bedside.Value)}, {Vector3.Distance(walker.transform.position, bedside.Value):0.0} m away");
                Autopilot.Instance.WalkTo(bedside.Value, 0.5f, request.Bool("run", true), Mathf.Max(5f, deadline - Time.realtimeSinceStartup), 8f, far: true);
                while (Autopilot.Instance.Current == Autopilot.Status.Walking)
                {
                    if (Time.realtimeSinceStartup > deadline)
                    {
                        Autopilot.Instance.Stop("sleep timed out");
                        Fail("timed out walking to the bed");
                        yield break;
                    }

                    yield return null;
                }

                if (Autopilot.Instance.Current != Autopilot.Status.Arrived)
                {
                    PlayerManager.TryGetActivePlayer(out Player stopped);
                    Fail($"the walk to the bedside ended {Autopilot.Instance.Current}: {Autopilot.Instance.Message}." +
                         (stopped != null ? " " + WarpHint(bed, stopped, bedside) : ""));
                    yield break;
                }

                Log($"at the bedside ({Autopilot.Instance.Message})");
            }

            m_Phase = "walking to the bed";
            HttpRequest approach = new() { Body = new Newtonsoft.Json.Linq.JObject { ["object"] = Json.Path(bed.transform), ["interact"] = true, ["run"] = request.Bool("run", true) }.ToString() };
            Approach.Instance.Start(approach);
            while (Approach.Instance.Running)
            {
                if (Time.realtimeSinceStartup > deadline)
                {
                    Approach.Instance.Stop();
                    Fail("timed out walking to the bed");
                    yield break;
                }

                yield return null;
            }

            // Wait a moment for the transition to start (the Use ends on release)
            float until = Time.realtimeSinceStartup + 4f;
            while (Clock.Transition().sequence == null && Time.realtimeSinceStartup < until)
            {
                yield return null;
            }

            if (Clock.Transition().sequence == null)
            {
                object approachReport = Approach.Instance.Describe();
                bool pressed = Approach.Instance.Pressed;
                string why = !pressed
                    ? "the bed was never highlighted, so Use was not pressed. " + (PlayerManager.TryGetActivePlayer(out Player near) && near != null ? WarpHint(bed, near, Clock.Reach(bed, near).bedside) : "")
                    : !bed.m_IsInteractable
                        ? $"it is {manager.CurrentDayPeriod} and the bed only works in {string.Join(", ", bed.m_ValidInteractionDayPeriods ?? Array.Empty<ShireDateTimeConstants.DayPeriod>())}: Use only played the game's 'not now' bark"
                        : $"Use was pressed on the bed, but no day transition started (game state {GameState()})";
                Fail($"the night did not start: {why}. Approach: " + Newtonsoft.Json.JsonConvert.SerializeObject(approachReport));
                yield break;
            }

            Log($"Use on the bed started '{Clock.Transition().sequence}'");
        }

        // 2. Through the sub-states
        m_Phase = "night";
        string lastSub = null;
        bool confirmed = false;
        float confirmedAt = -1f;
        float pageSeenAt = -1f;
        float summaryPressedAt = -1f;
        string summary = null;
        string sequenceName = Clock.Transition().sequence;
        while (Clock.Transition().sequence != null)
        {
            if (Time.realtimeSinceStartup > deadline)
            {
                Fail($"timed out after {timeout:0} s in {Clock.Transition().subState}");
                yield break;
            }

            string sub = Clock.Transition().subState;
            if (sub != lastSub)
            {
                Log($"sub-state {sub ?? "(none)"} ({GameState()})");
                lastSub = sub;
                m_Phase = sub ?? "night";
            }

            if (sub == "TransitionConfirmation" && !confirmed)
            {
                DayTransitionConfirmationPageUI page = Object.FindObjectsOfType<DayTransitionConfirmationPageUI>().FirstOrDefault(p => p.isActiveAndEnabled);
                if (page != null && pageSeenAt < 0f)
                {
                    // Let the page settle first: a mod may change it in its first frames (the Multiplayer mod's client bed)
                    pageSeenAt = Time.realtimeSinceStartup;
                }

                if (page != null && Time.realtimeSinceStartup - pageSeenAt >= 0.4f)
                {
                    string question = Texts(page.transform);
                    Button sleepButton = SleepButton(page);
                    if (sleepButton != null && !sleepButton.interactable)
                    {
                        // The Sleep button is off from the start: in a Multiplayer room only the host's bed ends the day (G-23)
                        m_Phase = "refused";
                        m_Result = new { refused = true, page = question, note = "the bed's Sleep button is off (in a multiplayer room only the host's bed ends the day); the page was closed with its Cancel" };
                        Log($"the Sleep button is off (\"{question}\"): refused; closing the page");
                        page.CancelDayTransition();
                        yield break;
                    }

                    if (!confirm)
                    {
                        m_Phase = "waiting at the confirmation";
                        m_Result = new { stoppedAt = "TransitionConfirmation", question, note = "answer with POST /modal/confirm or /modal/cancel" };
                        Log($"stopped at the confirmation (\"{question}\"), as asked");
                        yield break;
                    }

                    // What its Sleep button runs (onClick -> ConfirmDayTransition)
                    Log($"confirming \"{question}\"");
                    page.ConfirmDayTransition();
                    confirmed = true;
                    confirmedAt = Time.realtimeSinceStartup;
                }
            }

            // Confirmed, yet still at the question a second later: in a multiplayer room (the Multiplayer mod's shared
            // night) the player waits in bed until every player does. The job waits with it, with no time limit, and goes on
            // through the night when it starts.
            if (sub == "TransitionConfirmation" && confirmed && Time.realtimeSinceStartup - confirmedAt > 1f)
            {
                if (m_Phase != "waiting for the others")
                {
                    DayTransitionConfirmationPageUI waitPage = Object.FindObjectsOfType<DayTransitionConfirmationPageUI>().FirstOrDefault(p => p.isActiveAndEnabled);
                    string says = waitPage != null ? Texts(waitPage.transform) : null;
                    m_Phase = "waiting for the others";
                    m_Result = new { waitingForOthers = true, page = says, note = "the bed was confirmed and the night has not started: waiting in bed for the other players (GET /sleep follows the night once it starts)" };
                    Log($"waiting in bed for the others (\"{says}\")");
                }

                deadline = Time.realtimeSinceStartup + timeout;
            }

            if (sub == "DaySummary")
            {
                DayTransitionSummaryPageUI page = Object.FindObjectsOfType<DayTransitionSummaryPageUI>().FirstOrDefault(p => p.isActiveAndEnabled);
                Button button = page != null ? page.m_ButtonToSelectOnOpen : null;
                bool ready = button != null && button.isActiveAndEnabled && button.IsInteractable();
                if (ready && (summaryPressedAt < 0f || Time.realtimeSinceStartup - summaryPressedAt > 3f))
                {
                    summary ??= Texts(page.transform, 30);
                    Log($"day summary: pressing '{UiButtons.Label(button)}'" + (summaryPressedAt >= 0f ? " again" : "") + $" ({summary?.Replace("\n", " | ")})");
                    button.onClick.Invoke();
                    summaryPressedAt = Time.realtimeSinceStartup;
                }
            }

            yield return null;
        }

        Log($"day transition over: {DayWatch.Instance.Last?.Ended ?? "?"}");
        if (DayWatch.Instance.Last?.Ended == "cancelled")
        {
            Fail("the night was cancelled at the confirmation");
            yield break;
        }

        // 3. Roaming on the new day; the game autosaves as the transition ends
        m_Phase = "waking up";
        while (Time.realtimeSinceStartup < deadline)
        {
            bool canMove = PlayerManager.TryGetActivePlayer(out Player player) && player != null && Clock.Safe(() => player.Movement.MovementAllowed());
            bool saveIdle = !SaveGameManager.Exists || SaveGameManager.Instance.IsIdle;
            if (canMove && saveIdle && Clock.Transition().sequence == null)
            {
                break;
            }

            yield return null;
        }

        manager = Clock.Manager();
        List<string> newSaves = SaveFiles().Where(f => !savesBefore.Contains(f)).Select(Path.GetFileName).ToList();
        bool roaming = PlayerManager.TryGetActivePlayer(out Player p) && p != null && Clock.Safe(() => p.Movement.MovementAllowed());
        m_Result = new
        {
            sequence = sequenceName,
            from,
            to = manager != null ? Clock.Text(manager.CurrentDateTime) : null,
            dayPeriod = manager?.CurrentDayPeriod.ToString(),
            subStates = DayWatch.Instance.Last?.Describe(),
            summary,
            // The game autosaves when the night ends (DayTransitionController.DoDayTransitionSequenceCompleted)
            autosave = newSaves,
            roaming,
            gameState = GameState(),
            player = State.Player(),
            blockers = Modals.Scan().Select(b => new { kind = b.Kind, title = b.Title }).ToList(),
        };

        if (!roaming)
        {
            Fail($"the night is over but the player cannot move after {timeout:0} s (game state {GameState()})");
            yield break;
        }

        m_Phase = "done";
        Log($"awake: {Clock.Text(manager.CurrentDateTime)}, {manager.CurrentDayPeriod}" + (newSaves.Count > 0 ? $"; autosaved {string.Join(", ", newSaves)}" : ""));
    }

    /// <summary>The confirmation page's Sleep button: the one whose onClick runs ConfirmDayTransition.</summary>
    private static Button SleepButton(DayTransitionConfirmationPageUI page)
    {
        foreach (Button button in page.GetComponentsInChildren<Button>(true))
        {
            for (int i = 0; i < button.onClick.GetPersistentEventCount(); i++)
            {
                if (button.onClick.GetPersistentMethodName(i) == nameof(DayTransitionConfirmationPageUI.ConfirmDayTransition))
                {
                    return button;
                }
            }
        }

        return null;
    }

    /// <summary>The visible text under a root outside its buttons, one line per text object.</summary>
    private static string Texts(Transform root, int max = 12)
    {
        List<string> lines = root.GetComponentsInChildren<TMPro.TMP_Text>()
            .Where(t => t.isActiveAndEnabled && t.GetComponentInParent<Button>() == null)
            .Select(t => System.Text.RegularExpressions.Regex.Replace(t.text ?? "", "<.*?>", "").Trim())
            .Where(t => t.Length > 0)
            .Distinct()
            .Take(max)
            .ToList();
        return lines.Count > 0 ? string.Join("\n", lines) : null;
    }
}
