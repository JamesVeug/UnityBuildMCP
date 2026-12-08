using System;
using System.Collections.Generic;
using System.Linq;
using Articy.Tots;
using Articy.Tots.Features;
using Articy.Unity;
using Articy.Unity.Interfaces;
using TotS;
using TotS.Quests;
using TotS.Speech;
using TotS.UI;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// The story's tales in order, read from the Articy database: every object with a task-tracker root feature (what
/// the tales log and the HUD tracker show: acts, primary and secondary tales, relationship tales, discoveries,
/// moments), ordered by their place on the Articy canvas, top to bottom then left to right, container by container.
/// The main tales are siblings in one flow container, chained by output pins and started by hubs and conditions, and
/// laid out down the canvas in story order. A walk of the flow (input pins lead to a container's children, output pins
/// to what follows, jumps to their target) records what leads to each tale, for the diagnostics.
/// </summary>
internal static class StoryMap
{
    internal sealed class Tale
    {
        public ulong Id;
        public string Technical;
        public string NameKey;
        public QuestType Type;
        public int Order;
        public ulong ParentTale;
        public ArticyObject Object;
    }

    private static List<Tale> s_Tales;
    private static int s_Visited;
    /// <summary>Who leads to each node: "in:X" (X's input pin: X contains it), "out:X" (X's output pin: it follows X), "jump:X".</summary>
    private static readonly Dictionary<ulong, List<string>> s_From = new();

    internal static List<Tale> Tales()
    {
        if (s_Tales != null)
        {
            return s_Tales;
        }

        List<(ArticyObject obj, TaskTrackerRootFeature feature)> roots = new();
        foreach (ArticyObject obj in ArticyDatabase.Objects)
        {
            if (obj is IObjectWithFeatureTaskTrackerRoot withRoot)
            {
                TaskTrackerRootFeature feature = withRoot.GetFeatureTaskTrackerRoot();
                if (feature != null && !DialogueUtils.IsEffectivelyEmpty(Clock.Safe(() => feature.TaskTrackerDisplayName)))
                {
                    roots.Add((obj, feature));
                }
            }
        }

        // Walk the flow from the top of every tale's hierarchy
        Dictionary<ulong, int> order = new();
        List<ArticyObject> tops = new();
        foreach ((ArticyObject obj, _) in roots)
        {
            ArticyObject top = obj;
            for (int guard = 0; guard < 64 && top.Parent != null; guard++)
            {
                top = top.Parent;
            }

            if (!tops.Contains(top))
            {
                tops.Add(top);
            }
        }

        Stack<ArticyObject> stack = new();
        for (int i = tops.Count - 1; i >= 0; i--)
        {
            stack.Push(tops[i]);
        }

        while (stack.Count > 0)
        {
            ArticyObject o = stack.Pop();
            if (o == null || order.ContainsKey(o.Id))
            {
                continue;
            }

            order[o.Id] = order.Count;
            List<ArticyObject> next = new();
            void From(ArticyObject target, string via)
            {
                if (target == null)
                {
                    return;
                }

                if (!s_From.TryGetValue(target.Id, out List<string> list))
                {
                    s_From[target.Id] = list = new List<string>();
                }

                if (list.Count < 8)
                {
                    list.Add(via + ":" + (o.TechnicalName ?? Quests.Hex(o.Id)));
                }
            }

            if (o is IInputPinsOwner inputs)
            {
                foreach (IInputPin pin in inputs.GetInputPins() ?? new List<IInputPin>())
                {
                    foreach (IOutgoingConnection c in pin.GetOutgoingConnections() ?? new List<IOutgoingConnection>())
                    {
                        next.Add(c.Target);
                        From(c.Target, "in");
                    }
                }
            }

            foreach (ArticyObject child in Clock.Safe(() => o.Children) ?? new List<ArticyObject>())
            {
                next.Add(child);
            }

            if (o is IOutputPinsOwner outputs)
            {
                foreach (IOutputPin pin in outputs.GetOutputPins() ?? new List<IOutputPin>())
                {
                    foreach (IOutgoingConnection c in pin.GetOutgoingConnections() ?? new List<IOutgoingConnection>())
                    {
                        next.Add(c.Target);
                        From(c.Target, "out");
                    }
                }
            }

            if (o is Jump jump && jump.Target != null)
            {
                next.Add(jump.Target);
                From(jump.Target, "jump");
            }

            for (int i = next.Count - 1; i >= 0; i--)
            {
                if (next[i] != null && !order.ContainsKey(next[i].Id))
                {
                    stack.Push(next[i]);
                }
            }
        }

        s_Visited = order.Count;
        HashSet<ulong> taleIds = new(roots.Select(r => r.obj.Id));
        List<Tale> tales = roots.Select(r =>
        {
            ulong parentTale = 0;
            for (ArticyObject p = r.obj.Parent; p != null; p = p.Parent)
            {
                if (taleIds.Contains(p.Id))
                {
                    parentTale = p.Id;
                    break;
                }
            }

            return new Tale
            {
                Id = r.obj.Id,
                Technical = r.obj.TechnicalName,
                NameKey = r.feature.LocaKey_TaskTrackerDisplayName,
                Type = r.feature.QuestType,
                Order = order.TryGetValue(r.obj.Id, out int index) ? index : int.MaxValue,
                ParentTale = parentTale,
                Object = r.obj,
            };
        }).ToList();

        // Story order: the designers lay each flow out on the Articy canvas top to bottom (then left to right). The flow
        // walk alone does not give it: the main tales are siblings in one container, started by hubs and conditions
        Dictionary<ulong, List<Vector2>> keys = tales.ToDictionary(t => t.Id, t => CanvasKey(t.Object));
        tales.Sort((a, b) => CompareKeys(keys[a.Id], keys[b.Id]));
        s_Tales = tales;
        return tales;
    }

    /// <summary>Canvas positions from the top of the hierarchy down to the object.</summary>
    private static List<Vector2> CanvasKey(ArticyObject obj)
    {
        List<Vector2> key = new();
        for (ArticyObject o = obj; o != null && key.Count < 16; o = o.Parent)
        {
            key.Insert(0, o is IObjectWithPosition positioned ? Clock.Safe(() => positioned.Position) : Vector2.zero);
        }

        return key;
    }

    private static int CompareKeys(List<Vector2> a, List<Vector2> b)
    {
        for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
        {
            int c = a[i].y.CompareTo(b[i].y);
            if (c == 0)
            {
                c = a[i].x.CompareTo(b[i].x);
            }

            if (c != 0)
            {
                return c;
            }
        }

        return a.Count.CompareTo(b.Count); // a container before what it holds
    }

    internal static string Name(Tale t) => Quests.Localize(t.NameKey) ?? t.Technical;

    internal static QuestState State(QuestManager quests, ulong id) => quests.LazyGetQuestState(id);

    private static bool IsMain(Tale t) => t.Type is QuestType.Act or QuestType.PrimaryTale;

    /// <summary>GET /debug/story {all, type, name, limit: 200}.</summary>
    public static object Describe(HttpRequest request)
    {
        QuestManager quests = DebugAids.Require<QuestManager>("quest manager");
        bool all = request.Bool("all", false);
        bool debug = request.Bool("debug", false);
        string type = request.Str("type");
        string name = request.Str("name");
        int limit = Mathf.Clamp(request.Int("limit", 200), 1, 5000);
        List<Tale> tales = Tales();
        Dictionary<ulong, Tale> byId = tales.ToDictionary(t => t.Id);
        string Act(Tale t)
        {
            for (Tale p = t; p != null; p = byId.TryGetValue(p.ParentTale, out Tale up) ? up : null)
            {
                if (p.Type == QuestType.Act)
                {
                    return Name(p);
                }
            }

            return null;
        }

        var rows = tales
            .Where(t => type != null ? string.Equals(t.Type.ToString(), type, StringComparison.OrdinalIgnoreCase) : all || IsMain(t))
            .Where(t => name == null || Name(t).IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 || t.Technical.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
            .ToList();

        Tale current = rows.FirstOrDefault(t => t.Type == QuestType.PrimaryTale && State(quests, t.Id) == QuestState.Active);
        return new
        {
            total = rows.Count,
            current = current != null ? new { name = Name(current), technicalName = current.Technical } : null,
            counts = rows.GroupBy(t => State(quests, t.Id).ToString()).ToDictionary(g => g.Key, g => g.Count()),
            tales = rows.Take(limit).Select((t, i) => new
            {
                index = i,
                name = Name(t),
                technicalName = t.Technical,
                id = Quests.Hex(t.Id),
                type = t.Type.ToString(),
                act = t.Type == QuestType.Act ? null : Act(t),
                state = State(quests, t.Id).ToString(),
                parent = byId.TryGetValue(t.ParentTale, out Tale parent) ? parent.Technical : null,
                flow = debug ? Flow(t) : null,
            }),
            flowNodesWalked = s_Visited,
            note = "Order: the tales' places on the Articy canvas, top to bottom, which follows the story. state: Idle (not started), Active, Complete, Cancelled. " +
                   "{debug: true} adds each tale's place in the flow (path, what leads to it, canvas position). " +
                   "debug_story_skip_to {quest} skips forward to one of these",
        };
    }

    /// <summary>Diagnostics: where a tale sits in the Articy hierarchy and what leads to it.</summary>
    private static object Flow(Tale t)
    {
        List<string> path = new();
        for (ArticyObject p = t.Object.Parent; p != null && path.Count < 8; p = p.Parent)
        {
            path.Insert(0, $"{p.TechnicalName} [{p.GetType().Name}]");
        }

        ArticyObject parent = t.Object.Parent;
        return new
        {
            objectType = t.Object.GetType().Name,
            order = t.Order,
            path,
            siblingIndex = parent != null ? Clock.Safe(() => parent.Children.IndexOf(t.Object)) : -1,
            siblings = parent != null ? Clock.Safe(() => parent.Children.Count) : 0,
            from = s_From.TryGetValue(t.Id, out List<string> from) ? from : null,
            position = Clock.Safe(() => (t.Object as IObjectWithPosition)?.Position.ToString()),
        };
    }

    /// <summary>A tale by name or technical name, or any Articy quest node by technical name or hex id.</summary>
    internal static (ArticyObject obj, string name) Find(string text)
    {
        List<Tale> tales = Tales();
        Tale tale = tales.FirstOrDefault(t => string.Equals(t.Technical, text, StringComparison.OrdinalIgnoreCase) || string.Equals(Name(t), text, StringComparison.OrdinalIgnoreCase));
        if (tale == null)
        {
            List<Tale> partial = tales.Where(t => Name(t).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 || t.Technical.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (partial.Count > 1)
            {
                // Prefer the main story when a name is shared
                List<Tale> main = partial.Where(IsMain).ToList();
                partial = main.Count > 0 ? main : partial;
            }

            if (partial.Count > 1)
            {
                throw new ApiException(409, $"'{text}' matches {partial.Count} tales: " + string.Join(", ", partial.Take(20).Select(t => $"{Name(t)} ({t.Technical}, {t.Type})")));
            }

            tale = partial.FirstOrDefault();
        }

        if (tale != null)
        {
            return (tale.Object, Name(tale));
        }

        ArticyObject obj = Clock.Safe(() => ArticyDatabase.GetObject(text));
        if (obj == null && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            ulong.TryParse(text.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out ulong id))
        {
            obj = Clock.Safe(() => ArticyDatabase.GetObject(id));
        }

        if (obj == null)
        {
            throw new ApiException(404, $"no tale or quest node '{text}' (GET /debug/story lists the tales; ?all=true for every kind)");
        }

        return (obj, obj.TechnicalName);
    }
}

/// <summary>
/// POST /debug/story/skip-to: skips the tracked tale's current step with the game's own skip (QuestManager.SkipQuest),
/// waits for the quests to move on, and repeats until the target quest is active (or complete), with a safety limit.
/// Tutorials and other modals are pressed through and open dialogue is continued (first choice) on the way.
/// </summary>
internal sealed class StorySkipJob : MonoBehaviour
{
    public static StorySkipJob Instance { get; private set; }

    private string m_Phase = "idle";
    private ArticyObject m_Target;
    private string m_TargetName;
    private int m_MaxSkips;
    private float m_StepTimeout;
    private float m_Deadline;
    private float m_Start;
    private bool m_StopAtChoices;
    private string m_Error;
    private readonly List<object> m_Skips = new();
    private readonly List<string> m_Steps = new();
    private IQuest m_Waiting;
    private float m_WaitingSince;
    private int m_WaitingVersion;
    private bool m_Escalated;
    private float m_SettledAt;
    private bool m_CancelTrashing;
    private float m_NextCheck;
    private float m_NextScan;
    private int m_Pressed;
    private float m_LastTick;
    private string m_InCutscene;

    private void Awake() => Instance = this;

    public bool Running => m_Phase == "running";

    private void Log(string step) => m_Steps.Add($"{Time.realtimeSinceStartup - m_Start:F1}s {step}");

    public object Begin(HttpRequest request)
    {
        if (Running)
        {
            throw new ApiException(409, "a skip-to job is already running: POST /debug/story/skip-to/stop first");
        }

        QuestManager quests = DebugAids.Require<QuestManager>("quest manager");
        string text = request.Str("quest") ?? request.Str("name") ?? throw new ApiException(400, "give {quest}: a tale's name or technical name (GET /debug/story), or a quest node's technical name or id");
        (ArticyObject obj, string name) = StoryMap.Find(text);
        QuestState state = quests.LazyGetQuestState(obj.Id);
        if (state == QuestState.Complete)
        {
            throw new ApiException(409, $"'{name}' is already complete: the story is past it (load an earlier save)");
        }

        m_Target = obj;
        m_TargetName = name;
        m_MaxSkips = Mathf.Clamp(request.Int("maxSkips", 40), 1, 500);
        m_StepTimeout = Mathf.Clamp(request.Float("stepTimeout", 20f), 3f, 120f);
        m_Start = Time.realtimeSinceStartup;
        m_Deadline = m_Start + Mathf.Clamp(request.Float("timeout", 600f), 10f, 3600f);
        m_StopAtChoices = string.Equals(request.Str("dialogue"), "stop", StringComparison.OrdinalIgnoreCase);
        m_CancelTrashing = !string.Equals(request.Str("backpackFull"), "stop", StringComparison.OrdinalIgnoreCase);
        m_SettledAt = Time.realtimeSinceStartup;
        m_Error = null;
        m_Skips.Clear();
        m_Steps.Clear();
        m_Waiting = null;
        m_Escalated = false;
        m_Pressed = 0;
        m_LastTick = 0f;
        m_InCutscene = null;
        m_Phase = "running";
        Log($"target {name} ({obj.TechnicalName}), state {state}");
        return Describe();
    }

    public object Stop()
    {
        if (Running)
        {
            m_Phase = "stopped";
            Log("stopped");
        }

        return Describe();
    }

    public object Describe()
    {
        QuestManager quests = Singleton<QuestManager>.TryGetInstance(out QuestManager q) ? q : null;
        return new
        {
            phase = m_Phase,
            running = Running,
            target = m_Target == null ? null : new
            {
                name = m_TargetName,
                technicalName = m_Target.TechnicalName,
                id = Quests.Hex(m_Target.Id),
                state = quests != null ? quests.LazyGetQuestState(m_Target.Id).ToString() : null,
            },
            skips = m_Skips.Count,
            maxSkips = m_MaxSkips,
            pressed = m_Pressed,
            seconds = m_Target == null ? 0f : Json.R(Time.realtimeSinceStartup - m_Start),
            error = m_Error,
            tracked = Tracked(),
            skipped = m_Skips,
            steps = m_Steps.Skip(Math.Max(0, m_Steps.Count - 60)),
        };
    }

    private static object Tracked()
    {
        if (!Singleton<TaskTrackerManager>.TryGetInstance(out TaskTrackerManager tracker))
        {
            return null;
        }

        TaskTrackerManager.RootQuestTracker root = tracker.RootTrackers.FirstOrDefault(r => r.ArticyID == tracker.m_PinnedQuestTracker.ArticyID);
        TaskTrackerManager.StepQuestTracker step = root?.AllActiveStepChildren.FirstOrDefault(s => Quests.Localize(s.DescriptionKey) != null);
        return root == null ? null : new { tale = Quests.Localize(root.NameKey), step = step != null ? Quests.Localize(step.DescriptionKey) : null };
    }

    private void Fail(string why)
    {
        m_Error = why;
        m_Phase = "failed";
        Log("failed: " + why);
    }

    private void Update()
    {
        if (!Running || Time.realtimeSinceStartup < m_NextCheck)
        {
            return;
        }

        m_NextCheck = Time.realtimeSinceStartup + 0.25f;
        try
        {
            Tick();
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogError(e);
            Fail(e.GetType().Name + ": " + e.Message);
        }
    }

    private void Tick()
    {
        float now = Time.realtimeSinceStartup;
        if (!Singleton<QuestManager>.TryGetInstance(out QuestManager quests) || !Singleton<TaskTrackerManager>.TryGetInstance(out TaskTrackerManager tracker))
        {
            return; // a load in progress
        }

        QuestState state = quests.LazyGetQuestState(m_Target.Id);
        if (state is QuestState.Active or QuestState.Complete)
        {
            m_Phase = "done";
            Log($"reached: {m_TargetName} is {state}");
            return;
        }

        // A cutscene holds the player: wait it out; its time counts neither against the step's wait nor the timeout
        float dt = m_LastTick > 0f ? Mathf.Min(now - m_LastTick, 1f) : 0f;
        m_LastTick = now;
        Cutscenes.Playing cutscene = Cutscenes.Now(nights: false).FirstOrDefault(p => p.HoldsPlayer);
        if (cutscene != null)
        {
            m_Deadline += dt;
            m_WaitingSince += dt;
            m_SettledAt += dt;
            if (m_InCutscene != cutscene.Key)
            {
                m_InCutscene = cutscene.Key;
                Log($"waiting for {cutscene.Kind} '{cutscene.Name}'" + (cutscene.Quest != null ? $" ({Cutscenes.Safe(() => cutscene.Quest.Name)})" : ""));
            }

            return;
        }

        m_InCutscene = null;
        if (now > m_Deadline)
        {
            Fail("timed out");
            return;
        }

        if (Unblock(now))
        {
            return;
        }

        // Waiting for the last skip to take effect
        if (m_Waiting != null)
        {
            bool moved = !m_Waiting.IsActive || QuestWatch.Instance.QuestsVersion != m_WaitingVersion;
            if (!moved && now - m_WaitingSince < m_StepTimeout)
            {
                return;
            }

            if (!moved)
            {
                if (m_Escalated)
                {
                    Fail($"stuck: skipping '{m_Waiting.Name}' changed nothing in {m_StepTimeout:F0} s (it may wait for something the skip cannot do: an act's village points, a day, a cutscene)");
                    return;
                }

                // Skip the whole tale instead of its step
                m_Escalated = true;
                Log($"'{m_Waiting.Name}' did not move in {m_StepTimeout:F0} s: skipping its tale");
                IQuest tale = TaleOf(tracker, m_Waiting);
                if (tale != null && tale != m_Waiting)
                {
                    SkipNow(quests, tale, "tale");
                }

                return;
            }

            m_Waiting = null;
            m_Escalated = false;
            m_SettledAt = now;
            m_NextCheck = now + 0.75f; // let the next step start and the tracker catch up
            return;
        }

        if (m_Skips.Count >= m_MaxSkips)
        {
            Fail($"safety limit: {m_MaxSkips} skips without reaching '{m_TargetName}' (raise maxSkips if the story list says it is further on)");
            return;
        }

        IQuest next = NextToSkip(tracker, quests, out string why, out bool hidden);
        if (next != null && hidden && now - m_SettledAt < 4f)
        {
            return; // only a step with no text (bookkeeping): the next real step usually starts within a moment
        }

        if (next == null)
        {
            if (now - m_Start > 3f && (m_Skips.Count == 0 || now - m_WaitingSince > m_StepTimeout))
            {
                Fail("nothing to skip: " + why);
            }

            return;
        }

        SkipNow(quests, next, why);
    }

    private void SkipNow(QuestManager quests, IQuest quest, string what)
    {
        int queuedBefore = quests.m_QuestsToSkip.Count;
        quests.SkipQuest(quest);
        m_Waiting = quest;
        m_WaitingSince = Time.realtimeSinceStartup;
        m_WaitingVersion = QuestWatch.Instance.QuestsVersion;
        m_Skips.Add(new
        {
            n = m_Skips.Count + 1,
            at = Json.R(Time.realtimeSinceStartup - m_Start),
            what,
            quest = quest.Name,
            technicalName = Quests.TechnicalName(quest.ID),
            queued = quests.m_QuestsToSkip.Count - queuedBefore,
        });
        Log($"skip {m_Skips.Count}: {what} '{quest.Name}'");
    }

    /// <summary>The tale to advance: the one that holds the target if it is running, else the pinned tale, else the first active primary tale.</summary>
    private IQuest NextToSkip(TaskTrackerManager tracker, QuestManager quests, out string why, out bool hidden)
    {
        hidden = false;
        List<TaskTrackerManager.RootQuestTracker> roots = tracker.RootTrackers.Where(r => r.Quest != null && r.Quest.IsActive).ToList();
        HashSet<ulong> ancestors = new();
        for (ArticyObject p = m_Target.Parent; p != null; p = p.Parent)
        {
            ancestors.Add(p.Id);
        }

        TaskTrackerManager.RootQuestTracker root =
            roots.Where(r => ancestors.Contains(r.ArticyID)).OrderByDescending(r => Depth(r)).FirstOrDefault() ??
            roots.FirstOrDefault(r => r.ArticyID == tracker.m_PinnedQuestTracker.ArticyID && r.QuestType == QuestType.PrimaryTale) ??
            roots.FirstOrDefault(r => r.QuestType == QuestType.PrimaryTale);
        if (root == null)
        {
            why = "no primary tale is active (the main story waits on something: an act's village points, a day, a quest outside the tales)";
            return null;
        }

        TaskTrackerManager.StepQuestTracker step = root.AllActiveStepChildren.FirstOrDefault(s => s.Quest != null && s.Quest.IsActive && Quests.Localize(s.DescriptionKey) != null) ??
                                                   root.AllActiveStepChildren.FirstOrDefault(s => s.Quest != null && s.Quest.IsActive);
        string tale = Quests.Localize(root.NameKey) ?? root.Quest.Name;
        if (step != null)
        {
            hidden = Quests.Localize(step.DescriptionKey) == null;
            why = $"step '{Quests.Localize(step.DescriptionKey) ?? step.Quest.Name}' of '{tale}'" + (hidden ? " (no text)" : "");
            return step.Quest;
        }

        why = $"tale '{tale}' (no active step)";
        return root.Quest;
    }

    private static int Depth(TaskTrackerManager.RootQuestTracker r)
    {
        int depth = 0;
        for (TaskTrackerManager.RootQuestTracker p = r.Parent; p != null; p = p.Parent)
        {
            depth++;
        }

        return depth;
    }

    private static IQuest TaleOf(TaskTrackerManager tracker, IQuest quest)
    {
        foreach (TaskTrackerManager.RootQuestTracker root in tracker.RootTrackers)
        {
            if (root.Quest != null && root.Quest.HasQuestHasChild(quest))
            {
                return root.Quest;
            }
        }

        return null;
    }

    /// <summary>Presses through a tutorial or other modal, or continues the dialogue. True when it acted (or must wait).</summary>
    private bool Unblock(float now)
    {
        string state = Singleton<GameStateManager>.TryGetInstance(out GameStateManager m) ? m.CurrentState?.DebugName : null;
        if (state == "ToolWheel")
        {
            // The rod tutorial's action prompt opens the tool wheel, and quests do not move on while it is open
            Singleton<TotsGameStates>.Instance.InteractionGameState.CloseToolWheel();
            m_Pressed++;
            Log("closed the tool wheel (InteractionGameState.CloseToolWheel)");
            m_NextCheck = now + 0.5f;
            return true;
        }

        if (state == "Dialogue")
        {
            object d = Dialogue.Describe();
            Newtonsoft.Json.Linq.JObject j = Newtonsoft.Json.Linq.JObject.FromObject(d);
            if (j.Value<bool>("open") && j.Value<bool>("ready"))
            {
                bool choices = j.Value<bool>("choicesShown");
                if (choices && m_StopAtChoices)
                {
                    Fail("a dialogue choice: " + j["choices"]);
                    return true;
                }

                try
                {
                    Dialogue.Continue(new HttpRequest { Body = choices ? "{\"choice\": 0}" : "" });
                    m_Pressed++;
                    Log(choices ? $"dialogue: chose '{j["choices"]?[0]?["text"]}'" : $"dialogue: continued '{Trim(j.Value<string>("text"))}'");
                }
                catch (ApiException)
                {
                    // not ready this frame
                }
            }

            m_NextCheck = now + 0.3f;
            return true;
        }

        bool paused = Time.timeScale == 0f || Modals.StateChain().Any(s => s.DebugName is "ModalUI" or "Tutorial" or "DayTransition" ||
                                                                           (s.DebugName ?? "").StartsWith("Reward", StringComparison.Ordinal));
        if (!paused || now < m_NextScan)
        {
            return paused;
        }

        m_NextScan = now + 0.6f;
        Modals.Blocker top = Modals.Scan().FirstOrDefault();
        if (top == null)
        {
            return false;
        }

        if (top.Kind == "rewardItemTrashing" && m_CancelTrashing)
        {
            // A reward that does not fit the backpack: cancel (ItemTrashingPanel.DoClose, as backpack_choose {cancel}); the
            // reward stays unclaimed and its giver offers it again
            ItemTrashingPanel panel = Object.FindObjectsOfType<ItemTrashingPanel>().FirstOrDefault(p => p.isActiveAndEnabled);
            if (panel != null)
            {
                panel.DoClose();
                m_Pressed++;
                Log($"cancelled the reward trashing screen '{Trim(top.Text)}' (backpack full: the reward stays unclaimed)");
                m_NextScan = now + 0.3f;
                return true;
            }
        }

        if (top.Choice)
        {
            Fail($"a decision is on screen: {top.Kind} '{top.Title}' (answer it with modal_advance {{choose}} or backpack_choose, then start again)");
            return true;
        }

        if (top.Primary == null && top.Press != null && (top.PressReady == null || top.PressReady()))
        {
            top.Press();
            m_Pressed++;
            Log($"performed {top.PressLabel} for {top.Kind}");
        }
        else if (Modals.Clickable(top.Primary))
        {
            top.Primary.onClick.Invoke();
            m_Pressed++;
            Log($"pressed '{UiButtons.Label(top.Primary)}' on {top.Kind}" + (top.Title != null ? $" '{top.Title}'" : ""));
        }

        return true;
    }

    private static string Trim(string text) => text == null ? null : text.Length > 60 ? text.Substring(0, 60) + "…" : text;
}
