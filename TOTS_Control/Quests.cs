using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Articy.Unity;
using TotS;
using TotS.Character.NPCCharacter;
using TotS.Events;
using TotS.Quests;
using TotS.World;
using UnityEngine;
using UnityEngine.AI;
using WW;
using QuestType = Articy.Tots.QuestType;

namespace UnityMcp.Control;

/// <summary>
/// Read-only quest reporting: the tales the player has (<see cref="TaskTrackerManager"/>'s root trackers), each one's
/// active steps with their localised text, progress, target places and characters, and the quest manager's active
/// quests. <see cref="QuestWatch"/> keeps version counters so a client can wait for a step to change.
///
/// Nothing here changes game state. In particular the step trackers' <c>TaskLocations</c> / <c>TaskCharacters</c>
/// getters are not used: on first use they drop every target whose map location is not registered at that moment
/// (<c>SetTaskLocations</c>), which would change what the game tracks. Their backing dictionaries are read instead.
/// </summary>
internal static class Quests
{
    /// <summary>Articy IDs are 64-bit and lose precision as JSON numbers in many clients; Articy writes them in hex.</summary>
    internal static string Hex(ulong id) => "0x" + id.ToString("X16");

    /// <summary>The localised text for a key, or null when it has none (the game treats an empty text as "no visible step").</summary>
    internal static string Localize(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        try
        {
            string text = ArticyDatabase.Localization.Localize(key);
            return string.IsNullOrEmpty(text) ? null : text;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Resolves Articy tokens ({count}, {total}, global variables) as the game's LocalizedText does.</summary>
    private static string Resolve(string text, Dictionary<string, string> variables)
    {
        if (text == null)
        {
            return null;
        }

        try
        {
            Dictionary<string, object> values = variables?.ToDictionary(p => p.Key, p => (object)p.Value) ?? new Dictionary<string, object>();
            return ArticyExtensions.ResolveWithVariables(text, values);
        }
        catch (Exception)
        {
            return text;
        }
    }

    private static Vector3? PlayerPosition() => PlayerManager.TryGetActivePlayer(out Player player) ? player.transform.position : null;

    private static object Place(Vector3 position, Vector3? from)
    {
        object walkTo = NavMesh.SamplePosition(position, out NavMeshHit hit, 3f, NavMesh.AllAreas) ? Json.V(hit.position) : null;
        return new
        {
            position = Json.V(position),
            distance = from.HasValue ? Json.R(Vector3.Distance(from.Value, position)) : (float?)null,
            // Nearest walkable point within 3 m, for player_walk_to; null when the place is not on (loaded) NavMesh
            walkTo,
        };
    }

    public static object Describe(HttpRequest request)
    {
        if (!Singleton<TaskTrackerManager>.TryGetInstance(out TaskTrackerManager tracker) || !Singleton<QuestManager>.TryGetInstance(out QuestManager quests))
        {
            throw new ApiException(409, "no quest manager: load a world first");
        }

        QuestWatch watch = QuestWatch.Instance;
        watch.Refresh();
        Vector3? from = PlayerPosition();
        ulong pinnedId = tracker.m_PinnedQuestTracker.ArticyID;
        bool all = request.Bool("all", false);

        List<object> tales = new();
        object trackedStep = null;
        foreach (TaskTrackerManager.RootQuestTracker root in tracker.RootTrackers.ToList())
        {
            try
            {
                bool pinned = pinnedId != 0 && root.ArticyID == pinnedId;
                List<TaskTrackerManager.StepQuestTracker> active = root.AllActiveStepChildren.ToList();
                List<object> steps = active.Select(s => Step(s, from)).ToList();

                // The HUD shows the pinned tale's first active step that has text (PinnedTaskTrackerUI.UpdateTrackedVisuals)
                if (pinned)
                {
                    TaskTrackerManager.StepQuestTracker shown = active.FirstOrDefault(s => Localize(s.DescriptionKey) != null);
                    if (shown != null)
                    {
                        trackedStep = new
                        {
                            tale = Localize(root.NameKey),
                            step = Resolve(Localize(shown.DescriptionKey), shown.TaskTrackingProgressValues),
                            progress = Progress(shown),
                        };
                    }
                }

                tales.Add(new
                {
                    id = Hex(root.ArticyID),
                    name = Localize(root.NameKey),
                    description = Localize(root.DescriptionKey),
                    type = root.QuestType.ToString(),
                    pinned,
                    state = root.Quest?.State.ToString(),
                    parentId = root.Parent != null ? Hex(root.Parent.ArticyID) : null,
                    talesLog = TalesLogSection(root),
                    steps,
                    completedSteps = root.AllChildren
                        .OfType<TaskTrackerManager.StepQuestTracker>()
                        .Where(s => !active.Contains(s))
                        .Select(s => Localize(s.DescriptionKey))
                        .Where(t => t != null),
                });
            }
            catch (Exception e)
            {
                tales.Add(new { id = Hex(root.ArticyID), error = e.GetType().Name + ": " + e.Message });
            }
        }

        List<IQuest> activeQuests = quests.GetActiveQuests();
        return new
        {
            versions = watch.Versions(),
            ftueComplete = quests.IsFTUEComplete,
            fellowship = Fellowship(),
            questCutsceneActive = quests.IsQuestCutsceneActive,
            // What the on-screen tracker shows: the pinned tale and its current step
            tracked = trackedStep,
            tales = tales,
            activeQuestCount = activeQuests.Count,
            activeQuests = all
                ? activeQuests.Select(q => new { id = Hex(q.ID), name = q.Name, technicalName = TechnicalName(q.ID) })
                : null,
            note = all ? null : "activeQuests left out; pass all=true for every active quest (id, name, technical name)",
        };
    }

    /// <summary>
    /// Where the Lorebook's tales log shows a tale (LorebookTalesLog.UpdateTasks / CheckActiveDiscoveries): "tales" for
    /// primary, secondary and relationship tales with at least one step; "discoveries" for a discovery with an active
    /// step that has text; null when it is not shown (moments, hidden bookkeeping).
    /// </summary>
    private static string TalesLogSection(TaskTrackerManager.RootQuestTracker root)
    {
        switch (root.QuestType)
        {
            case QuestType.PrimaryTale:
            case QuestType.SecondaryTale:
            case QuestType.Relationship:
                return root.AllChildren.Any() ? "tales" : null;
            case QuestType.Discovery:
                return root.AllChildren.OfType<TaskTrackerManager.StepQuestTracker>()
                    .Any(s => s.Quest != null && s.Quest.State == QuestState.Active && Localize(s.DescriptionKey) != null)
                    ? "discoveries"
                    : null;
            default:
                return null;
        }
    }

    /// <summary>The tales log's fellowship card: the current act and the progress through it.</summary>
    private static object Fellowship()
    {
        if (!Singleton<RelationshipManager>.TryGetInstance(out RelationshipManager relationships))
        {
            return null;
        }

        try
        {
            RelationshipManager.VillagePointGate gate = relationships.CurrentActGate;
            return new
            {
                act = gate.Act,
                title = Localize(gate.ActTitleKey),
                progressPercent = Mathf.Round(relationships.GetCurrentActProgress() * 100f),
                villagePoints = relationships.m_VillagePoints,
            };
        }
        catch (Exception e)
        {
            return new { error = e.GetType().Name + ": " + e.Message };
        }
    }

    /// <summary>
    /// POST /quests/skip {name}: the game's quest skip (<c>QuestManager.SkipQuest</c>, the debug panel's "simulate"):
    /// every active quest node under the match is queued, and on the next quest update each runs its clients'
    /// <c>IQuestSkippable.Skip</c> (warps, items, flags), so the story moves on as if played. {name} matches an active
    /// quest's name, Articy technical name or id (exact first, then substring); {next: true} also skips the nodes after it.
    /// </summary>
    public static object Skip(HttpRequest request)
    {
        if (!Singleton<QuestManager>.TryGetInstance(out QuestManager quests))
        {
            throw new ApiException(409, "no quest manager: load a world first");
        }

        string name = request.Str("name") ?? throw new ApiException(400, "give {name}: an active quest's name, technical name or id (GET /quests?all=true lists them)");
        List<IQuest> active = quests.GetActiveQuests();
        bool Exact(IQuest q) => string.Equals(q.Name, name, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(TechnicalName(q.ID), name, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(Hex(q.ID), name, StringComparison.OrdinalIgnoreCase);
        bool Partial(IQuest q) => (q.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  (TechnicalName(q.ID) ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;
        List<IQuest> matches = active.Where(Exact).ToList();
        if (matches.Count == 0)
        {
            matches = active.Where(Partial).ToList();
        }

        if (matches.Count != 1)
        {
            throw new ApiException(matches.Count == 0 ? 404 : 409, $"'{name}' matches {matches.Count} active quests" +
                (matches.Count > 0 ? ": " + string.Join(", ", matches.Take(20).Select(q => $"{q.Name} ({TechnicalName(q.ID)})")) : "; GET /quests?all=true lists them"));
        }

        IQuest quest = matches[0];
        bool next = request.Bool("next", false);
        quests.SkipQuest(quest, next);
        return new
        {
            skipping = new { id = Hex(quest.ID), name = quest.Name, technicalName = TechnicalName(quest.ID) },
            next,
            queued = quests.m_QuestsToSkip.Count,
            note = "the skip runs on the next quest update; quest_wait / POST /quests/wait reports the change",
        };
    }

    internal static string TechnicalName(ulong id)
    {
        try
        {
            return ArticyDatabase.GetObject(id)?.TechnicalName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static object Progress(TaskTrackerManager.StepQuestTracker step)
    {
        Dictionary<string, string> values = step.TaskTrackingProgressValues;
        if (values == null)
        {
            return null;
        }

        return new
        {
            count = values.TryGetValue("count", out string c) && int.TryParse(c, out int count) ? count : (int?)null,
            total = values.TryGetValue("total", out string t) && int.TryParse(t, out int total) ? total : (int?)null,
            values,
        };
    }

    private static object Step(TaskTrackerManager.StepQuestTracker step, Vector3? from)
    {
        string text = Localize(step.DescriptionKey);
        return new
        {
            id = Hex(step.ArticyID),
            text = Resolve(text, step.TaskTrackingProgressValues),
            key = step.DescriptionKey,
            // Steps without text are bookkeeping: the HUD skips them
            visible = text != null,
            progress = Progress(step),
            locations = Locations(step, from),
            characters = Characters(step, from),
        };
    }

    private static List<object> Locations(TaskTrackerManager.StepQuestTracker step, Vector3? from)
    {
        Dictionary<ulong, MapLocation> dict = step.m_TaskLocationsDict;
        if (dict == null || dict.Count == 0)
        {
            return null;
        }

        Singleton<MapLocationManager>.TryGetInstance(out MapLocationManager manager);
        List<object> result = new();
        foreach (KeyValuePair<ulong, MapLocation> pair in dict)
        {
            MapLocation location = pair.Value;
            if (location == null && manager != null && manager.TryGetMapLocation(pair.Key, out MapLocation found))
            {
                location = found;
            }

            if (location == null)
            {
                result.Add(new { id = Hex(pair.Key), loaded = false });
                continue;
            }

            WorldSystemIdentifier identifier = location.Identifier;
            result.Add(new
            {
                id = Hex(pair.Key),
                name = SafeString(() => identifier != null ? identifier.DisplayNameLocalized : null),
                identifier = identifier != null ? identifier.name : location.name,
                loaded = true,
                place = Place(location.transform.position, from),
            });
        }

        return result;
    }

    private static List<object> Characters(TaskTrackerManager.StepQuestTracker step, Vector3? from)
    {
        Dictionary<string, NPCConfig> dict = step.m_TaskCharactersDict;
        if (dict == null || dict.Count == 0)
        {
            return null;
        }

        Singleton<NPCManager>.TryGetInstance(out NPCManager npcs);
        List<object> result = new();
        foreach (KeyValuePair<string, NPCConfig> pair in dict)
        {
            NPCConfig config = pair.Value;
            if (config == null)
            {
                result.Add(new { id = pair.Key, found = false });
                continue;
            }

            NPCHub hub = null;
            bool spawned = npcs != null && npcs.TryGetNPC(config, out hub) && hub != null;
            Vector3? position = spawned ? hub.transform.position : SafeVector(() => config.Location.Position);
            result.Add(new
            {
                id = pair.Key,
                name = SafeString(() => config.DisplayNameLocalized),
                // Spawned: in the world now, so the position is where they stand. Otherwise their spawn location
                spawned,
                asleep = npcs != null ? SafeBool(() => npcs.NPCIsAsleep(config)) : null,
                hubName = spawned ? hub.name : null,
                place = position.HasValue && position.Value != Vector3.zero ? Place(position.Value, from) : null,
            });
        }

        return result;
    }

    private static string SafeString(Func<string> get)
    {
        try
        {
            return get();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool? SafeBool(Func<bool> get)
    {
        try
        {
            return get();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Vector3? SafeVector(Func<Vector3> get)
    {
        try
        {
            return get();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// POST /quests/wait: answer once a counter moves past {since} (default: its value now), or after {timeout} s (max 25).
    /// {what}: tracker (default: the tales, steps, step text or progress the player sees), quests (the set of active
    /// quests, including hidden bookkeeping ones) or completed (QuestCompletedEvent count).
    /// </summary>
    public static void Wait(HttpRequest request, Action<HttpResponse> respond, MainThread mainThread)
    {
        if (!Singleton<QuestManager>.TryGetInstance(out _))
        {
            throw new ApiException(409, "no quest manager: load a world first");
        }

        string what = (request.Str("what") ?? "tracker").ToLowerInvariant();
        QuestWatch watch = QuestWatch.Instance;
        watch.Refresh();
        Func<int> counter = what switch
        {
            "tracker" => () => watch.TrackerVersion,
            "quests" => () => watch.QuestsVersion,
            "completed" => () => watch.CompletedCount,
            _ => throw new ApiException(400, "what must be tracker, quests or completed"),
        };

        int since = request.Int("since", counter());
        float timeout = Mathf.Clamp(request.Float("timeout", 20f), 0f, 25f);
        mainThread.Run(WaitLoop(what, counter, since, timeout, respond));
    }

    private static IEnumerator WaitLoop(string what, Func<int> counter, int since, float timeout, Action<HttpResponse> respond)
    {
        QuestWatch watch = QuestWatch.Instance;
        float start = Time.unscaledTime;
        while (true)
        {
            watch.Refresh();
            int value = counter();
            bool changed = value != since;
            if (changed || Time.unscaledTime - start >= timeout)
            {
                respond(HttpResponse.Json(new
                {
                    changed,
                    what,
                    since,
                    value,
                    waited = Json.R(Time.unscaledTime - start),
                    versions = watch.Versions(),
                }));
                yield break;
            }

            yield return null;
        }
    }
}

/// <summary>
/// Counts quest changes so a client can wait for one. <see cref="TrackerVersion"/> moves when what the player sees
/// changes (a tale or step starts or ends, a step's text or progress count changes, the pinned tale or FTUE flag
/// changes); <see cref="QuestsVersion"/> when the set of active quests changes. Both come from comparing a
/// signature of that state, recomputed after QuestsChangedEvent / QuestCompletedEvent / QuestProgressionChanged
/// and at least twice a second, so a burst of events with no visible change does not move them.
/// </summary>
internal sealed class QuestWatch : MonoBehaviour
{
    private const int kRecentCount = 10;

    public static QuestWatch Instance { get; private set; }

    public int TrackerVersion { get; private set; }
    public int QuestsVersion { get; private set; }
    public int CompletedCount { get; private set; }

    private int m_ChangedEvents;
    private int m_ProgressEvents;
    private int m_TrackerChangedFrame;
    private float m_TrackerChangedTime;
    private int m_QuestsChangedFrame;

    private string m_TrackerSignature;
    private string m_QuestsSignature;
    private bool m_Dirty = true;
    private int m_RefreshedFrame = -1;
    private float m_NextCheck;

    private TaskTrackerManager m_Subscribed;
    private readonly List<object> m_RecentlyCompleted = new();

    private void Awake()
    {
        Instance = this;
        GameEvents<QuestsChangedEvent>.Listen(OnQuestsChanged);
        GameEvents<QuestCompletedEvent>.Listen(OnQuestCompleted);
    }

    private void OnDestroy()
    {
        GameEvents<QuestsChangedEvent>.Ignore(OnQuestsChanged);
        GameEvents<QuestCompletedEvent>.Ignore(OnQuestCompleted);
        Unsubscribe();
    }

    private void OnQuestsChanged(QuestsChangedEvent _)
    {
        m_ChangedEvents++;
        m_Dirty = true;
    }

    private void OnQuestCompleted(QuestCompletedEvent completed)
    {
        CompletedCount++;
        m_Dirty = true;
        string name = null;
        try
        {
            if (Singleton<QuestManager>.TryGetInstance(out QuestManager quests))
            {
                name = quests.GetQuest(completed.QuestID)?.Name;
            }
        }
        catch (Exception)
        {
            // name stays unknown
        }

        m_RecentlyCompleted.Insert(0, new
        {
            id = Quests.Hex(completed.QuestID),
            name,
            technicalName = Quests.TechnicalName(completed.QuestID),
            count = CompletedCount,
            frame = Time.frameCount,
            time = Json.R(Time.realtimeSinceStartup),
        });
        if (m_RecentlyCompleted.Count > kRecentCount)
        {
            m_RecentlyCompleted.RemoveAt(m_RecentlyCompleted.Count - 1);
        }
    }

    private void OnProgressionChanged()
    {
        m_ProgressEvents++;
        m_Dirty = true;
    }

    private void OnPinnedChanged() => m_Dirty = true;

    private void Unsubscribe()
    {
        if (!ReferenceEquals(m_Subscribed, null))
        {
            m_Subscribed.QuestProgressionChanged -= OnProgressionChanged;
            m_Subscribed.PinnedQuestChanged -= OnPinnedChanged;
            m_Subscribed = null;
        }
    }

    private void Update()
    {
        // The tracker is world-scoped: follow it across world loads
        Singleton<TaskTrackerManager>.TryGetInstance(out TaskTrackerManager tracker);
        if (!ReferenceEquals(tracker, m_Subscribed))
        {
            Unsubscribe();
            if (tracker != null)
            {
                tracker.QuestProgressionChanged += OnProgressionChanged;
                tracker.PinnedQuestChanged += OnPinnedChanged;
                m_Subscribed = tracker;
            }

            m_Dirty = true;
        }

        Refresh();
    }

    /// <summary>Recompute the signatures if an event came in (or every half second), bumping the versions on a change. Once per frame at most.</summary>
    public void Refresh()
    {
        if (m_RefreshedFrame == Time.frameCount || (!m_Dirty && Time.unscaledTime < m_NextCheck))
        {
            return;
        }

        m_RefreshedFrame = Time.frameCount;
        m_Dirty = false;
        m_NextCheck = Time.unscaledTime + 0.5f;

        string tracker = TrackerSignature();
        if (tracker != m_TrackerSignature)
        {
            if (m_TrackerSignature != null)
            {
                TrackerVersion++;
                m_TrackerChangedFrame = Time.frameCount;
                m_TrackerChangedTime = Time.realtimeSinceStartup;
            }

            m_TrackerSignature = tracker;
        }

        string quests = QuestsSignature();
        if (quests != m_QuestsSignature)
        {
            if (m_QuestsSignature != null)
            {
                QuestsVersion++;
                m_QuestsChangedFrame = Time.frameCount;
            }

            m_QuestsSignature = quests;
        }
    }

    private static string TrackerSignature()
    {
        if (!Singleton<TaskTrackerManager>.TryGetInstance(out TaskTrackerManager tracker))
        {
            return "";
        }

        StringBuilder sb = new();
        try
        {
            sb.Append(tracker.m_PinnedQuestTracker.ArticyID).Append('|');
            if (Singleton<QuestManager>.TryGetInstance(out QuestManager quests))
            {
                sb.Append(quests.IsFTUEComplete).Append('|');
            }

            foreach (TaskTrackerManager.RootQuestTracker root in tracker.RootTrackers)
            {
                sb.Append('T').Append(root.ArticyID).Append(':').Append(root.NameKey).Append(';');
                foreach (TaskTrackerManager.StepQuestTracker step in root.AllActiveStepChildren)
                {
                    sb.Append('S').Append(step.ArticyID).Append(':').Append(step.DescriptionKey);
                    Dictionary<string, string> progress = step.TaskTrackingProgressValues;
                    if (progress != null)
                    {
                        foreach (KeyValuePair<string, string> pair in progress)
                        {
                            sb.Append(',').Append(pair.Key).Append('=').Append(pair.Value);
                        }
                    }

                    sb.Append(';');
                }
            }
        }
        catch (Exception e)
        {
            sb.Append("!").Append(e.GetType().Name);
        }

        return sb.ToString();
    }

    private static string QuestsSignature()
    {
        if (!Singleton<QuestManager>.TryGetInstance(out QuestManager quests))
        {
            return "";
        }

        List<ulong> ids = quests.GetActiveQuests().Select(q => q.ID).ToList();
        ids.Sort();
        return string.Join(",", ids);
    }

    public object Versions() => new
    {
        // Moves when the tales, active steps, step text or progress change: wait on this for "objective done"
        version = TrackerVersion,
        versionChangedFrame = m_TrackerChangedFrame,
        versionChangedAt = Json.R(m_TrackerChangedTime),
        // Moves when the set of active quests changes (hidden bookkeeping quests included)
        questsVersion = QuestsVersion,
        questsVersionChangedFrame = m_QuestsChangedFrame,
        completedCount = CompletedCount,
        events = new { questsChanged = m_ChangedEvents, progressChanged = m_ProgressEvents },
        frame = Time.frameCount,
        recentlyCompleted = m_RecentlyCompleted.ToList(),
    };
}
