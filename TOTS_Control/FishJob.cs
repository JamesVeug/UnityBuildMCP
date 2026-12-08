using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TotS;
using TotS.Fishing;
using TotS.Inventory;
using TotS.Items;
using UnityEngine;
using UnityEngine.AI;
using Object = UnityEngine.Object;
using States = TotS.Fishing.FishingController.FishingStates;

namespace UnityMcp.Control;

/// <summary>
/// Watches the fishing minigame every frame, whoever plays it: state changes, every catch (<c>FishingController.FishCaught</c>,
/// or the CaughtItem state for junk), whether it was kept or released (postfixes on the controller's stash and release
/// calls), and every fish lost (line snapped, bite missed, cancelled while hooked).
/// </summary>
internal sealed class FishingWatch : MonoBehaviour
{
    private const int kKeep = 20;

    public static FishingWatch Instance { get; private set; }

    internal sealed class Catch
    {
        public int Number;
        public float At;
        public string Kind;
        public string Name;
        public string Type;
        public ItemType ItemType;
        public int? Quality;
        public float? Weight;
        public int? Size;
        public string Flavour;
        public string Location;
        public bool? FirstOfKind;
        public string Outcome = "pending";
        public float? DecidedAt;

        public object Describe() => new
        {
            number = Number,
            kind = Kind,
            name = Name,
            type = Type,
            quality = Quality,
            weight = Weight.HasValue ? Json.R(Weight.Value) : (float?)null,
            // the shadow size class the game draws (FishableDatabase: 0 small .. 3 large)
            size = Size,
            flavour = Flavour,
            location = Location,
            firstOfKind = FirstOfKind,
            outcome = Outcome,
            secondsAgo = Json.R(Time.realtimeSinceStartup - At),
            inBackpack = FishingWatch.BackpackCount(ItemType),
        };
    }

    private readonly List<Catch> m_Catches = new();
    private readonly List<object> m_Lost = new();
    private readonly List<object> m_States = new();
    private FishingController m_Subscribed;
    private States m_Last = States.Inactive;
    private int m_Number;

    // Last reeling frame, for saying why a line snapped
    private float m_LastTensionRatio;
    private float m_LastDistance;
    private string m_LastFish;

    public int Version { get; private set; }

    private void Awake() => Instance = this;

    private void OnDestroy() => Unsubscribe();

    private void Unsubscribe()
    {
        if (!ReferenceEquals(m_Subscribed, null))
        {
            m_Subscribed.FishCaught -= OnFishCaught;
            m_Subscribed = null;
        }
    }

    internal IReadOnlyList<Catch> Catches => m_Catches;

    internal Catch Latest => m_Catches.Count > 0 ? m_Catches[m_Catches.Count - 1] : null;

    internal int LostCount { get; private set; }

    internal object LatestLost => m_Lost.LastOrDefault();

    private void Update()
    {
        Singleton<FishingController>.TryGetInstance(out FishingController controller);
        if (!ReferenceEquals(controller, m_Subscribed))
        {
            Unsubscribe();
            if (controller != null)
            {
                controller.FishCaught += OnFishCaught;
                m_Subscribed = controller;
                m_Last = controller.m_FishingState;
            }
        }

        if (controller == null)
        {
            return;
        }

        States state = controller.m_FishingState;
        if (state is States.ReelingFish or States.ReelingItem)
        {
            float max = Fishing.MaxTension(controller);
            m_LastTensionRatio = max > 0f ? controller.m_LineTension / max : 0f;
            m_LastDistance = controller.m_CurrentDistance;
            m_LastFish = controller.CurrentFishable != null ? Fishing.FishName(controller.CurrentFishable) : null;
        }

        if (state == m_Last)
        {
            return;
        }

        States from = m_Last;
        m_Last = state;
        Version++;
        Add(m_States, new { t = Json.R(Time.realtimeSinceStartup), from = from.ToString(), to = state.ToString() });

        if (state == States.CaughtItem && controller.CurrentFishable != null)
        {
            ItemType type = controller.CurrentFishable.ItemType;
            Record(new Catch { Kind = "item", ItemType = type, Name = Inventories.ItemName(type), Type = type != null ? type.name : null });
        }

        string lost = (from, state) switch
        {
            (States.ReelingFish or States.ReelingItem, States.Snapped) =>
                m_LastTensionRatio >= 0.97f ? $"line snapped: tension past the line's maximum ({m_LastTensionRatio:P0})"
                : m_LastDistance >= controller.m_LineLength - 0.5f ? $"line snapped: the fish got further than the line's {controller.m_LineLength:0.#} m"
                : $"line snapped (tension {m_LastTensionRatio:P0}, {m_LastDistance:0.0} m away)",
            (States.ReelingFish or States.ReelingItem, States.Cancelling or States.Idle) => "cancelled while hooked",
            (States.ReadyForStrike, States.WaitingForBite) => "bite missed: Hook was not pressed within the bite window",
            (States.ReadyForStrike, States.Cancelling) => "cancelled during the bite",
            _ => null,
        };
        if (lost != null)
        {
            LostCount++;
            Add(m_Lost, new { t = Json.R(Time.realtimeSinceStartup), fish = m_LastFish, why = lost });
        }
    }

    private static void Add(List<object> list, object entry)
    {
        list.Add(entry);
        if (list.Count > kKeep)
        {
            list.RemoveAt(0);
        }
    }

    private void Record(Catch c)
    {
        c.Number = ++m_Number;
        c.At = Time.realtimeSinceStartup;
        m_Catches.Add(c);
        if (m_Catches.Count > kKeep)
        {
            m_Catches.RemoveAt(0);
        }

        Version++;
        ControlPlugin.Log.LogInfo($"fishing: caught {c.Kind} '{c.Name ?? c.Type}'" + (c.Quality.HasValue ? $", quality {c.Quality}" : "") + (c.Weight.HasValue ? $", {c.Weight:0.##}" : ""));
    }

    private void OnFishCaught(FishingController.CaughtFishData data)
    {
        if (data == null)
        {
            return;
        }

        int? size = null;
        try
        {
            size = Singleton<FishingManager>.Instance.FishableDatabase.GetFishSizeBySerialisedID(data.ItemType.SerialisedID);
        }
        catch (Exception)
        {
            // not in the database
        }

        Record(new Catch
        {
            Kind = "fish",
            ItemType = data.ItemType,
            Name = Inventories.ItemName(data.ItemType),
            Type = data.ItemType != null ? data.ItemType.name : null,
            Quality = data.Quality,
            Weight = data.Weight,
            Size = size,
            Flavour = data.Flavour.ToString(),
            Location = data.FishingLocation != null ? data.FishingLocation.FishingLocationID : null,
            // set by the controller's bookkeeping just before FishCaught
            FirstOfKind = m_Subscribed != null ? !m_Subscribed.CaughtBefore : null,
        });
    }

    internal static void Decided(string outcome)
    {
        Catch latest = Instance?.Latest;
        if (latest == null || latest.Outcome != "pending")
        {
            return;
        }

        latest.Outcome = outcome;
        latest.DecidedAt = Time.realtimeSinceStartup;
        Instance.Version++;
        ControlPlugin.Log.LogInfo($"fishing: {latest.Name ?? latest.Type} {outcome}");
    }

    internal static int? BackpackCount(ItemType type)
    {
        if (type == null || !Singleton<InventoryManager>.TryGetInstance(out InventoryManager manager) || manager.Backpack == null)
        {
            return null;
        }

        return manager.Backpack.m_Index.Stacks.Where(s => s != null && s.Count > 0 && s.Top != null && s.Top.ItemType == type).Sum(s => s.Count);
    }

    public object Describe(int limit = 5) => new
    {
        caught = m_Catches.Count,
        lostCount = LostCount,
        catches = m_Catches.AsEnumerable().Reverse().Take(limit).Select(c => c.Describe()).ToList(),
        lost = m_Lost.AsEnumerable().Reverse().Take(limit).ToList(),
        states = m_States.AsEnumerable().Reverse().Take(limit * 2).ToList(),
    };
}

/// <summary>Keep or release, whichever screen or path the game took.</summary>
[HarmonyPatch]
internal static class FishingOutcomePatches
{
    [HarmonyPatch(typeof(FishingController), nameof(FishingController.CaughtFishStashedStart))]
    [HarmonyPatch(typeof(FishingController), nameof(FishingController.CaughtFishBackpackStashedStart))]
    [HarmonyPatch(typeof(FishingController), nameof(FishingController.CaughtFishAutoStashedStart))]
    [HarmonyPatch(typeof(FishingController), nameof(FishingController.CaughtItemStashedStart))]
    [HarmonyPostfix]
    private static void Kept() => FishingWatch.Decided("kept");

    [HarmonyPatch(typeof(FishingController), nameof(FishingController.FishReleaseFromMenuStart))]
    [HarmonyPatch(typeof(FishingController), nameof(FishingController.FishPromptReleaseWithinRangeStart))]
    [HarmonyPostfix]
    private static void Released() => FishingWatch.Decided("released");
}

/// <summary>
/// The fishing job: the whole catch (<c>POST /fishing/catch</c>) or only the reeling autopilot (<c>POST /fishing/reel</c>).
/// Every input goes through the virtual gamepad except equipping the rod (<c>PlayerHandManager.EquipTool</c>) and the
/// catch card's Keep / Release (the buttons' own onClick, which is what a click or a pad submit runs).
///
/// A catch: equip the rod; pick the nearest wandering fish shadow and a NavMesh spot on the bank in casting range of it,
/// with fishable water all the way; walk there; turn the camera (right stick) toward the fish, since the cast follows the
/// camera; hold Use (A) and release it once the cast effort reaches the fish's distance, steering the hobbit onto the
/// fish with the left stick while it charges (<c>TurnDuringCasting</c>); wait for the bite and tap Hook on its first frame;
/// reel; press Keep or Release. Casts that draw nothing are cancelled (B) and cast again.
///
/// Reeling, every frame: the left stick points at the band the game's side rule wants (<see cref="Fishing.TryGetPull"/>),
/// and the right trigger (Reel) is held while the tension is under {high} of the maximum and let go until it falls under
/// {low}; near the end of the line it reels anyway. It stops on catch, snap or escape. Tutorials and other modal screens
/// pause the game: inputs are let go, and the job presses the screen's own button ({modals: "advance"}) or stops.
/// </summary>
internal sealed class FishJob : MonoBehaviour
{
    public static FishJob Instance { get; private set; }

    private sealed class Settings
    {
        public int Count = 1;
        public bool? Keep = true;
        public int Casts = 6;
        public float BiteTimeout = 12f;
        public float Timeout = 180f;
        public bool Run = true;
        public bool AdvanceModals = true;
        public float High = 0.55f;
        public float Low = 0.35f;
        public float MaxWalk = 80f;
    }

    /// <summary>What the reeling autopilot did with one hooked fish.</summary>
    private sealed class ReelRun
    {
        public string Fish;
        public float Start;
        public float End;
        public int Frames;
        public int FramesCorrect;
        public int FramesReeling;
        public int FramesPaused;
        public float MaxDeltaTime;
        public float MaxTension;
        public float StartDistance;
        public float MinDistance = float.MaxValue;
        public float? StaminaStart;
        public float? StaminaMin;
        public int SideChanges;
        public int ReelToggles;
        public int Breakouts;
        public int Represses;
        public string Outcome;
        public readonly List<object> Log = new();

        public object Describe(bool withLog) => new
        {
            fish = Fish,
            outcome = Outcome,
            seconds = Json.R((End > 0f ? End : Time.realtimeSinceStartup) - Start),
            frames = Frames,
            fps = Frames > 0 ? Json.R(Frames / Mathf.Max(0.001f, (End > 0f ? End : Time.realtimeSinceStartup) - Start)) : (float?)null,
            maxFrameSeconds = Json.R(MaxDeltaTime),
            correctShare = Frames > 0 ? Json.R((float)FramesCorrect / Frames) : (float?)null,
            reelingShare = Frames > 0 ? Json.R((float)FramesReeling / Frames) : (float?)null,
            pausedFrames = FramesPaused,
            maxTension = Json.R(MaxTension),
            startDistance = Json.R(StartDistance),
            minDistance = MinDistance < float.MaxValue ? Json.R(MinDistance) : (float?)null,
            staminaStart = StaminaStart,
            staminaMin = StaminaMin,
            sideChanges = SideChanges,
            reelToggles = ReelToggles,
            breakouts = Breakouts,
            // presses of Reel the game missed (no performed callback), pressed again
            represses = Represses,
            log = withLog ? Log.ToList() : null,
        };
    }

    private Coroutine m_Routine;
    private string m_Mode;
    private string m_Phase = "idle";
    private string m_Error;
    private float m_Start;
    private float m_Deadline;
    private readonly List<object> m_Steps = new();
    private readonly List<object> m_Caught = new();
    private readonly List<ReelRun> m_Reels = new();
    private object m_Target;
    private object m_Result;
    private int m_Casts;
    private Settings m_Settings;

    // The outcome of the last sub-step, read by the step that ran it
    private string m_StepFailure;
    private bool m_Hooked;
    private bool m_Landed;

    private void Awake() => Instance = this;

    public bool Running => m_Routine != null;

    public string Phase => m_Phase;

    private static VirtualGamepad Pad => VirtualGamepad.Instance;

    private void Log(string step)
    {
        m_Steps.Add(new { t = Json.R(Time.realtimeSinceStartup - m_Start), step });
        if (m_Steps.Count > 120)
        {
            m_Steps.RemoveAt(0);
        }

        ControlPlugin.Log.LogInfo("fishing: " + step);
    }

    private static Settings Read(HttpRequest request, string mode)
    {
        Settings s = new()
        {
            Count = Mathf.Clamp(request.Int("count", 1), 1, 20),
            Casts = Mathf.Clamp(request.Int("casts", 6), 1, 30),
            BiteTimeout = Mathf.Clamp(request.Float("biteTimeout", 12f), 3f, 60f),
            Run = request.Bool("run", true),
            High = Mathf.Clamp(request.Float("tensionHigh", 0.55f), 0.1f, 0.95f),
            Low = Mathf.Clamp(request.Float("tensionLow", 0.35f), 0f, 0.9f),
            MaxWalk = Mathf.Clamp(request.Float("maxWalk", 80f), 0f, 400f),
        };
        string modals = (request.Str("modals") ?? "advance").Trim().ToLowerInvariant();
        s.AdvanceModals = modals switch
        {
            "advance" => true,
            "stop" => false,
            _ => throw new ApiException(400, "modals is advance (press the screen's own button and carry on) or stop"),
        };
        if (s.Low >= s.High)
        {
            throw new ApiException(400, $"tensionLow ({s.Low}) must be under tensionHigh ({s.High})");
        }

        s.Keep = request.Has("keep") ? request.Bool("keep", true) : mode == "catch" ? true : null;
        s.Timeout = Mathf.Clamp(request.Float("timeout", mode == "catch" ? 120f + 60f * s.Count : 60f), 5f, 1800f);
        return s;
    }

    private void Begin(string mode, Settings settings, string first)
    {
        if (m_Routine != null)
        {
            throw new ApiException(409, $"a fishing job ({m_Mode}) is already running: GET /fishing/job, or POST /fishing/stop");
        }

        if (CookJob.Instance != null && CookJob.Instance.Running)
        {
            throw new ApiException(409, "the cook job is running");
        }

        m_Mode = mode;
        m_Settings = settings;
        m_Steps.Clear();
        m_Caught.Clear();
        m_Reels.Clear();
        m_Target = null;
        m_Result = null;
        m_Error = null;
        m_Casts = 0;
        m_Start = Time.realtimeSinceStartup;
        m_Deadline = m_Start + settings.Timeout;
        m_Phase = "starting";
        Log(first);
    }

    /// <summary>POST /fishing/catch.</summary>
    public object StartCatch(HttpRequest request)
    {
        FishingController c = Fishing.Controller();
        RequirePlayer();
        Settings s = Read(request, "catch");
        Begin("catch", s, $"catching {s.Count} fish; {(s.Keep == true ? "keep" : "release")}; up to {s.Casts} casts each; state {c.m_FishingState}");
        m_Routine = StartCoroutine(Guarded(RunCatch(c, s)));
        return Describe(request);
    }

    /// <summary>POST /fishing/reel.</summary>
    public object StartReel(HttpRequest request)
    {
        FishingController c = Fishing.Controller();
        States state = c.m_FishingState;
        bool card = state is States.CaughtFish or States.CaughtItem;
        if (card && !request.Has("keep"))
        {
            throw new ApiException(409, $"the catch card is open ({state}): give {{keep: true|false}} to answer it");
        }

        if (!card && state is not (States.ReelingFish or States.ReelingItem or States.ReadyForStrike or States.WaitingForBite or States.PlayingCast))
        {
            throw new ApiException(409, $"nothing to reel: the fishing state is {state}. Cast first (or use POST /fishing/catch for the whole catch)");
        }

        Settings s = Read(request, "reel");
        Begin("reel", s, $"reeling from state {state}" + (s.Keep.HasValue ? $", then {(s.Keep.Value ? "keep" : "release")}" : ", leaving the catch card open"));
        m_Routine = StartCoroutine(Guarded(RunReelOnly(c, s)));
        return Describe(request);
    }

    public object Stop()
    {
        if (m_Routine != null)
        {
            StopCoroutine(m_Routine);
            m_Routine = null;
            ReleaseInputs();
            if (Autopilot.Instance.Current == Autopilot.Status.Walking)
            {
                Autopilot.Instance.Stop("fishing job stopped");
            }

            m_Phase = "stopped";
            Log("stopped by request");
        }

        return Describe(null);
    }

    public object Describe(HttpRequest request)
    {
        bool full = request != null && request.Bool("log", false);
        return new
        {
            mode = m_Mode,
            phase = m_Phase,
            running = m_Routine != null,
            error = m_Error,
            seconds = m_Phase == "idle" ? (float?)null : Json.R(Time.realtimeSinceStartup - m_Start),
            casts = m_Casts,
            target = m_Target,
            caught = m_Caught.ToList(),
            reels = m_Reels.Select((r, i) => r.Describe(full || i == m_Reels.Count - 1)).ToList(),
            steps = m_Steps.ToList(),
            result = m_Result,
        };
    }

    private static Player RequirePlayer() =>
        PlayerManager.TryGetActivePlayer(out Player player) && player != null ? player : throw new ApiException(409, "no active player: load a world first");

    private static void ReleaseInputs()
    {
        VirtualGamepad pad = Pad;
        if (pad == null || !pad.Present)
        {
            return;
        }

        pad.SetTrigger(false, 0f);
        pad.SetTrigger(true, 0f);
        pad.CentreStick(true);
        pad.CentreStick(false);
        try
        {
            if (pad.Busy("Interaction/Use"))
            {
                pad.ReleaseButton("Interaction/Use");
            }
        }
        catch (Exception)
        {
            // no binding: nothing held
        }
    }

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
                if (e is not ApiException)
                {
                    ControlPlugin.Log.LogError(e);
                }

                Fail(e is ApiException ? e.Message : e.GetType().Name + ": " + e.Message);
                break;
            }

            yield return current;
        }

        ReleaseInputs();
        m_Routine = null;
    }

    private void Fail(string error)
    {
        m_Error = error;
        m_Phase = "failed";
        Log("failed: " + error);
    }

    private void CheckDeadline(string doing)
    {
        if (Time.realtimeSinceStartup > m_Deadline)
        {
            throw new ApiException(408, $"timed out after {m_Settings.Timeout:0} s {doing}");
        }
    }

    // ---- pauses: tutorials and other modal screens ----

    private static string GameState() =>
        Singleton<GameStateManager>.TryGetInstance(out GameStateManager m) ? m.CurrentState?.DebugName : null;

    /// <summary>Cheap enough for every frame (never <see cref="Modals.Scan"/> per frame: it takes ~0.3 s).</summary>
    private static bool Paused() => Time.timeScale == 0f || GameState() == "ModalUI";

    private IEnumerator WhilePaused()
    {
        ReleaseInputs();
        string doing = m_Phase;
        m_Phase = "paused: " + (GameState() ?? "timeScale 0");
        Log($"game paused while {doing} (state {GameState()}, timeScale {Time.timeScale})");
        float nextLook = 0f;
        while (Paused())
        {
            CheckDeadline("while the game was paused");
            if (Time.realtimeSinceStartup >= nextLook)
            {
                nextLook = Time.realtimeSinceStartup + 0.6f;
                Modals.Blocker top = Modals.Scan().FirstOrDefault();
                string what = top == null ? "nothing found to press" : $"{top.Kind}" + (top.Title != null ? $" '{top.Title}'" : "") + (top.Text != null ? $": {Short(top.Text)}" : "");
                if (!m_Settings.AdvanceModals)
                {
                    throw new ApiException(409, $"paused by {what}; stopped ({{modals: \"stop\"}}). Answer it (modal_advance), then carry on with POST /fishing/reel or /fishing/catch");
                }

                if (top != null && top.Choice)
                {
                    throw new ApiException(409, $"paused by a choice: {what}. Answer it with modal_answer, then carry on");
                }

                if (top != null && top.Primary != null && Modals.Clickable(top.Primary))
                {
                    top.Primary.onClick.Invoke();
                    Log($"pressed '{UiButtons.Label(top.Primary)}' on {what}");
                }
                else if (top != null && top.Primary == null && top.Press != null && (top.PressReady == null || top.PressReady()))
                {
                    top.Press();
                    Log($"performed {top.PressLabel} on {what}");
                }
            }

            yield return null;
        }

        m_Phase = doing;
        Log("resumed");
    }

    private static string Short(string text)
    {
        text = text.Replace("\n", " / ");
        return text.Length > 120 ? text.Substring(0, 117) + "..." : text;
    }

    // ---- the whole catch ----

    private IEnumerator RunCatch(FishingController c, Settings s)
    {
        IEnumerator step = Equip(c);
        while (step.MoveNext())
        {
            yield return step.Current;
        }

        // Finish whatever the minigame is in the middle of first
        if (c.m_FishingState is not (States.Idle or States.Inactive))
        {
            Log($"the minigame is in {c.m_FishingState}: finishing that first");
            step = Settle(c, s);
            while (step.MoveNext())
            {
                yield return step.Current;
            }
        }

        HashSet<MysteryFishable> skip = new();
        for (int fish = 1; fish <= s.Count; fish++)
        {
            int castsForThisFish = 0;
            bool caught = false;
            while (!caught)
            {
                if (castsForThisFish >= s.Casts)
                {
                    throw new ApiException(409, $"no fish caught in {s.Casts} casts (fish {fish} of {s.Count}). " + Fishing.WhyNoFish(c));
                }

                if (Paused())
                {
                    IEnumerator pause = WhilePaused();
                    while (pause.MoveNext())
                    {
                        yield return pause.Current;
                    }
                }

                // 1. A fish and a spot in casting range of it
                m_Phase = "choosing a fish";
                Player player = RequirePlayer();
                Fishing.Plan plan = Fishing.FindPlan(c, player, s.MaxWalk, skip, out string why);
                if (plan == null)
                {
                    if (skip.Count > 0)
                    {
                        Log("no other fish has a spot; trying the skipped ones again");
                        skip.Clear();
                        plan = Fishing.FindPlan(c, player, s.MaxWalk, skip, out why);
                    }

                    if (plan == null)
                    {
                        throw new ApiException(404, why);
                    }
                }

                m_Target = plan.Describe(player);
                Log(plan.Walk
                    ? $"fish shadow '{plan.Shadow.name}' ({plan.FishName}, quality {plan.Quality}); walking {plan.PathLength:0.0} m to {Autopilot.Fmt(plan.Stand)}, {plan.Range:0.0} m from it"
                    : $"fish shadow '{plan.Shadow.name}' ({plan.FishName}, quality {plan.Quality}) is {plan.Range:0.0} m away: in range from here");

                // 2. Walk there
                if (plan.Walk)
                {
                    m_Phase = "walking to the bank";
                    Autopilot.Instance.WalkTo(plan.Stand, 0.35f, s.Run, Mathf.Max(5f, Mathf.Min(60f, m_Deadline - Time.realtimeSinceStartup)), 6f);
                    bool interrupted = false;
                    while (Autopilot.Instance.Current == Autopilot.Status.Walking)
                    {
                        CheckDeadline("walking to the bank");
                        if (Paused())
                        {
                            Autopilot.Instance.Stop("the game paused");
                            interrupted = true;
                            IEnumerator pause = WhilePaused();
                            while (pause.MoveNext())
                            {
                                yield return pause.Current;
                            }

                            break;
                        }

                        yield return null;
                    }

                    if (interrupted)
                    {
                        continue; // choose again from where the walk stopped
                    }

                    if (Autopilot.Instance.Current != Autopilot.Status.Arrived)
                    {
                        Log($"walk ended {Autopilot.Instance.Current}: {Autopilot.Instance.Message}; choosing another fish");
                        skip.Add(plan.Shadow);
                        castsForThisFish++;
                        continue;
                    }

                    // Let the hobbit come to a stop
                    for (int i = 0; i < 10; i++)
                    {
                        yield return null;
                    }
                }

                if (!plan.Shadow || !plan.Shadow.isActiveAndEnabled)
                {
                    Log("the shadow went away; choosing again");
                    continue;
                }

                // 3-5. Aim, cast, wait for the bite and hook
                castsForThisFish++;
                m_Casts++;
                step = CastAndHook(c, plan, s);
                while (step.MoveNext())
                {
                    yield return step.Current;
                }

                if (!m_Hooked)
                {
                    Log($"cast {castsForThisFish}: {m_StepFailure}");
                    if (!m_Landed)
                    {
                        skip.Add(plan.Shadow); // this spot does not work for this fish: another one next
                    }

                    continue;
                }

                // 6. Reel
                step = Reel(c, s);
                while (step.MoveNext())
                {
                    yield return step.Current;
                }

                if (c.m_FishingState is not (States.CaughtFish or States.CaughtItem))
                {
                    Log($"lost it: {m_StepFailure}");
                    step = WaitForIdle(c, 8f);
                    while (step.MoveNext())
                    {
                        yield return step.Current;
                    }

                    continue;
                }

                // 7. Keep or release
                step = Card(c, s);
                while (step.MoveNext())
                {
                    yield return step.Current;
                }

                caught = true;
                skip.Clear();
            }
        }

        m_Phase = "done";
        m_Result = new
        {
            caught = m_Caught.Count,
            casts = m_Casts,
            seconds = Json.R(Time.realtimeSinceStartup - m_Start),
            fish = m_Caught.ToList(),
        };
        Log($"done: {m_Caught.Count} caught in {m_Casts} casts");
    }

    /// <summary>Hook, reel and (if asked) keep or release, from wherever the minigame is.</summary>
    private IEnumerator RunReelOnly(FishingController c, Settings s)
    {
        IEnumerator step;
        if (c.m_FishingState is States.CaughtFish or States.CaughtItem)
        {
            step = Card(c, s);
            while (step.MoveNext())
            {
                yield return step.Current;
            }

            m_Result = new { caught = true, fish = m_Caught.LastOrDefault() };
            m_Phase = "done";
            yield break;
        }

        if (c.m_FishingState is States.WaitingForBite or States.PlayingCast or States.ReadyForStrike)
        {
            step = WaitForBiteAndHook(c, s, noticeTimeout: s.Timeout);
            while (step.MoveNext())
            {
                yield return step.Current;
            }

            if (!m_Hooked)
            {
                throw new ApiException(409, m_StepFailure);
            }
        }

        step = Reel(c, s);
        while (step.MoveNext())
        {
            yield return step.Current;
        }

        if (c.m_FishingState is not (States.CaughtFish or States.CaughtItem))
        {
            m_Phase = "lost";
            m_Result = new { caught = false, why = m_StepFailure, state = c.m_FishingState.ToString() };
            Log("lost: " + m_StepFailure);
            yield break;
        }

        if (s.Keep.HasValue)
        {
            step = Card(c, s);
            while (step.MoveNext())
            {
                yield return step.Current;
            }

            m_Result = new { caught = true, fish = m_Caught.LastOrDefault() };
        }
        else
        {
            m_Result = new { caught = true, fish = FishingWatch.Instance.Latest?.Describe(), note = "the catch card is open: keep or release (POST /fishing/reel with keep, or ui_click)" };
        }

        m_Phase = "done";
    }

    /// <summary>Get the minigame back to Idle: reel a hooked fish, answer the card, cancel a cast.</summary>
    private IEnumerator Settle(FishingController c, Settings s)
    {
        IEnumerator step;
        switch (c.m_FishingState)
        {
            case States.ReelingFish or States.ReelingItem or States.ReadyForStrike:
                if (c.m_FishingState == States.ReadyForStrike)
                {
                    Pad.Tap("Fishing/Hook");
                    yield return null;
                    yield return null;
                }

                step = Reel(c, s);
                while (step.MoveNext())
                {
                    yield return step.Current;
                }

                if (c.m_FishingState is States.CaughtFish or States.CaughtItem)
                {
                    step = Card(c, s);
                    while (step.MoveNext())
                    {
                        yield return step.Current;
                    }
                }

                break;
            case States.CaughtFish or States.CaughtItem:
                step = Card(c, s);
                while (step.MoveNext())
                {
                    yield return step.Current;
                }

                break;
            case States.WaitingForBite or States.PlayingCast:
                Pad.Tap("Interaction/Cancel");
                break;
        }

        step = WaitForIdle(c, 10f);
        while (step.MoveNext())
        {
            yield return step.Current;
        }
    }

    private IEnumerator WaitForIdle(FishingController c, float seconds)
    {
        float until = Time.realtimeSinceStartup + seconds;
        while (c.m_FishingState != States.Idle && Time.realtimeSinceStartup < until)
        {
            if (Paused())
            {
                IEnumerator pause = WhilePaused();
                while (pause.MoveNext())
                {
                    yield return pause.Current;
                }
            }

            yield return null;
        }

        if (c.m_FishingState != States.Idle)
        {
            throw new ApiException(409, $"the minigame did not return to Idle within {seconds:0} s (state {c.m_FishingState}, game state {GameState()})");
        }
    }

    private IEnumerator Equip(FishingController c)
    {
        if (Paused())
        {
            IEnumerator pause = WhilePaused();
            while (pause.MoveNext())
            {
                yield return pause.Current;
            }
        }

        PlayerHandManager hands = Singleton<PlayerHandManager>.TryGetInstance(out PlayerHandManager h) && h != null
            ? h
            : throw new ApiException(409, "no PlayerHandManager (load a world first)");
        bool rodOut = Fishing.IsRod(hands.CurrentToolItem) && !hands.Stashed;

        // The tool wheel is open (the rod tutorial's action prompt opens it): pick the rod's slot, as the wheel does
        // (ToolWheelUIScreen.EquipTool: PlayerHandManager.EquipTool, then CloseToolWheel)
        if (GameState() == "ToolWheel")
        {
            TotS.UI.ToolWheelUIScreen wheel = Object.FindObjectOfType<TotS.UI.ToolWheelUIScreen>();
            TotS.UI.ToolWheelSlotUIItem slot = wheel != null && wheel.m_ToolSlots != null ? wheel.m_ToolSlots.FirstOrDefault(t => t != null && Fishing.IsRod(t.ToolItem)) : null;
            if (slot != null && !rodOut)
            {
                wheel.EquipTool(slot);
                Log($"the tool wheel was open: picked the rod's slot '{Inventories.ItemName(slot.ToolItem)}' (ToolWheelUIScreen.EquipTool)");
            }
            else
            {
                Singleton<TotsGameStates>.Instance.InteractionGameState.CloseToolWheel();
                Log("the tool wheel was open: closed it");
            }

            for (int i = 0; i < 5; i++)
            {
                yield return null;
            }

            rodOut = Fishing.IsRod(hands.CurrentToolItem) && !hands.Stashed;
        }

        if (rodOut && c.m_FishingState != States.Inactive)
        {
            yield break;
        }

        m_Phase = "equipping the rod";
        Item rod = Fishing.EquipRod(hands);
        Log($"equipped '{Inventories.ItemName(rod)}' (PlayerHandManager.EquipTool)");
        float until = Time.realtimeSinceStartup + 5f;
        while (c.m_FishingState == States.Inactive && Time.realtimeSinceStartup < until)
        {
            yield return null;
        }

        if (c.m_FishingState == States.Inactive)
        {
            throw new ApiException(409, "the rod was equipped but the minigame stayed Inactive");
        }
    }

    // ---- aim, cast, bite ----

    private static float Yaw(Vector3 from, Vector3 to) => Mathf.Atan2(to.x - from.x, to.z - from.z) * Mathf.Rad2Deg;

    private static float CameraYaw() =>
        CameraManager.Instance != null && CameraManager.Instance.MainCameraTransform != null ? CameraManager.Instance.MainCameraTransform.eulerAngles.y : float.NaN;

    private IEnumerator CastAndHook(FishingController c, Fishing.Plan plan, Settings s)
    {
        m_Hooked = false;
        m_Landed = false;
        m_StepFailure = null;
        Player player = RequirePlayer();
        VirtualGamepad pad = Pad;

        // 3. Turn the camera toward the fish: the cast leaves along the camera's forward direction
        m_Phase = "aiming";
        float aimUntil = Time.realtimeSinceStartup + 4f;
        int settled = 0;
        float err = 0f;
        while (Time.realtimeSinceStartup < aimUntil)
        {
            if (Paused())
            {
                IEnumerator pause = WhilePaused();
                while (pause.MoveNext())
                {
                    yield return pause.Current;
                }
            }

            err = Mathf.DeltaAngle(CameraYaw(), Yaw(player.transform.position, plan.FishPosition));
            // Near enough: the left stick trims the hobbit's facing by up to the rod's maxTurn (20 deg) while the cast charges
            if (Mathf.Abs(err) < 8f || (Time.realtimeSinceStartup > aimUntil - 2.5f && Mathf.Abs(err) < 14f))
            {
                pad.CentreStick(false);
                if (++settled >= 2)
                {
                    break;
                }
            }
            else
            {
                settled = 0;
                // Small values sit in the stick's dead zone (and the camera eases in): never under 0.35
                pad.SetStick(false, new Vector2(Mathf.Sign(err) * Mathf.Clamp(Mathf.Abs(err) / 40f, 0.35f, 1f), 0f));
            }

            yield return null;
        }

        pad.CentreStick(false);
        yield return null;
        yield return null;
        err = Mathf.DeltaAngle(CameraYaw(), Yaw(player.transform.position, plan.FishPosition));
        Log($"camera turned to {Mathf.Abs(err):0.0} deg off the fish in {4f - (aimUntil - Time.realtimeSinceStartup):0.0} s");

        // The game's own check: fishable water at the rod's minimum distance along the camera
        float checkUntil = Time.realtimeSinceStartup + 1f;
        while (!SafeCanStartCasting(c) && Time.realtimeSinceStartup < checkUntil)
        {
            yield return null;
        }

        if (!SafeCanStartCasting(c))
        {
            m_StepFailure = $"cannot cast from here (CanStartCasting false: no fishable water {Fishing.MinCast(c):0.#} m ahead along the camera, or not in the default state: {GameState()}); camera {Mathf.Abs(err):0} deg off the fish";
            yield break;
        }

        // 4. Cast: hold Use, steer onto the fish, release at the effort that lands on it
        m_Phase = "casting";
        float min = Fishing.MinCast(c), max = Fishing.MaxCast(c);
        float rate = c.m_FishingRod != null ? c.m_FishingRod.CastEffortIncreaseRate : 0.3f;
        float turnPerFrame = Fishing.TurnPerFrame(c);
        pad.HoldDown("Interaction/Use");
        float startUntil = Time.realtimeSinceStartup + 1.5f;
        while (c.m_FishingState != States.Casting && Time.realtimeSinceStartup < startUntil)
        {
            yield return null;
        }

        if (c.m_FishingState != States.Casting)
        {
            pad.ReleaseButton("Interaction/Use");
            m_StepFailure = $"holding Use did not start a cast (fishing state {c.m_FishingState}, game state {GameState()}): something else may have taken the Use press";
            yield return null;
            yield break;
        }

        float wantedEffort = 0f, distance = 0f, aimError = 0f;
        float castUntil = Time.realtimeSinceStartup + 6f;
        while (c.m_FishingState == States.Casting)
        {
            Vector3 fishAt = plan.FishPosition;
            aimError = Mathf.DeltaAngle(player.transform.eulerAngles.y, Yaw(player.transform.position, fishAt));
            float x = Mathf.Abs(aimError) < 0.4f ? 0f : Mathf.Clamp(aimError / Mathf.Max(0.1f, turnPerFrame), -1f, 1f);
            pad.SetStick(true, new Vector2(x, 0f));

            distance = Fishing.Flat(player.transform.position, fishAt);
            wantedEffort = Mathf.Clamp01((distance - min) / Mathf.Max(0.1f, max - min));
            // The release lands a frame or two later: let go a little early
            if (c.m_CastEffort + rate * Time.deltaTime * 1.5f >= wantedEffort || Time.realtimeSinceStartup > castUntil)
            {
                break;
            }

            yield return null;
        }

        pad.ReleaseButton("Interaction/Use");
        pad.CentreStick(true);
        float effortAtRelease = c.m_CastEffort;

        // Wait for the lure to land
        float landUntil = Time.realtimeSinceStartup + 8f;
        while (c.m_FishingState is States.Casting or States.PlayingCast && Time.realtimeSinceStartup < landUntil)
        {
            yield return null;
        }

        Vector3? lure = c.m_CurrentLure != null ? c.m_CurrentLure.transform.position : null;
        float fromPlayer = lure.HasValue ? Fishing.Flat(player.transform.position, lure.Value) : float.NaN;
        float fromFish = lure.HasValue ? Fishing.Flat(lure.Value, plan.FishPosition) : float.NaN;
        Log($"cast {m_Casts}: effort {effortAtRelease:0.000} for {distance:0.0} m (wanted {wantedEffort:0.000}); facing {aimError:+0.0;-0.0} deg off; " +
            $"lure landed {fromPlayer:0.0} m out, {fromFish:0.0} m from the fish; state {c.m_FishingState}");

        if (c.m_FishingState != States.WaitingForBite)
        {
            m_StepFailure = c.m_FishingState == States.Idle
                ? "the cast failed (the game found no fishable water where it would land, or something in the way)"
                : $"the cast did not land (state {c.m_FishingState})";
            IEnumerator idle = WaitForIdle(c, 8f);
            while (idle.MoveNext())
            {
                yield return idle.Current;
            }

            yield break;
        }

        m_Landed = true;

        // 5. Wait for the bite and hook it
        IEnumerator bite = WaitForBiteAndHook(c, s, s.BiteTimeout);
        while (bite.MoveNext())
        {
            yield return bite.Current;
        }

        if (!m_Hooked && c.m_FishingState is States.WaitingForBite or States.PlayingCast)
        {
            pad.Tap("Interaction/Cancel");
            IEnumerator idle = WaitForIdle(c, 8f);
            while (idle.MoveNext())
            {
                yield return idle.Current;
            }
        }
    }

    private static bool SafeCanStartCasting(FishingController c)
    {
        try
        {
            return c.CanStartCasting();
        }
        catch (Exception)
        {
            return false;
        }
    }

    private IEnumerator WaitForBiteAndHook(FishingController c, Settings s, float noticeTimeout)
    {
        m_Hooked = false;
        m_Phase = "waiting for a bite";
        float start = Time.realtimeSinceStartup;
        float noticeBy = start + noticeTimeout;
        float hardUntil = start + Mathf.Max(noticeTimeout, 30f);
        bool noticed = false;
        string lastBehaviour = null;
        while (true)
        {
            CheckDeadline("waiting for a bite");
            if (Paused())
            {
                IEnumerator pause = WhilePaused();
                while (pause.MoveNext())
                {
                    yield return pause.Current;
                }
            }

            States state = c.m_FishingState;
            if (state == States.ReadyForStrike)
            {
                float left = c.CurrentFishable != null ? c.CurrentFishable.BiteLeniency - (Time.time - c.m_BiteStopWatch) : 0f;
                Pad.Tap("Fishing/Hook");
                float pressed = Time.realtimeSinceStartup;
                while (c.m_FishingState == States.ReadyForStrike && Time.realtimeSinceStartup - pressed < 1f)
                {
                    yield return null;
                }

                m_Hooked = c.m_FishingState is States.ReelingFish or States.ReelingItem;
                Log($"bite after {pressed - start:0.0} s; Hook pressed with {left:0.00} s of the window left: {(m_Hooked ? "hooked" : "not hooked, state " + c.m_FishingState)}");
                if (!m_Hooked)
                {
                    m_StepFailure = $"Hook did not take (state {c.m_FishingState})";
                }

                yield break;
            }

            if (state is not (States.WaitingForBite or States.PlayingCast))
            {
                m_StepFailure = $"the line left the water while waiting (state {state})";
                yield break;
            }

            MysteryFishable shadow = c.CurrentFishingTarget != null ? c.CurrentFishingTarget.LinkedMysteryFishable : null;
            string behaviour = shadow != null ? shadow.m_CurrentFishableBehaviour.ToString() : null;
            if (behaviour != lastBehaviour)
            {
                if (behaviour != null)
                {
                    Log($"shadow '{shadow.name}' under the lure: {behaviour}");
                }

                lastBehaviour = behaviour;
            }

            noticed |= shadow != null && shadow.m_CurrentFishableBehaviour is not (MysteryFishable.FishableBehaviourState.Wandering or MysteryFishable.FishableBehaviourState.Paused);
            float now = Time.realtimeSinceStartup;
            if ((!noticed && now > noticeBy) || now > hardUntil)
            {
                m_StepFailure = noticed ? $"a fish came but did not bite within {now - start:0} s" : $"no fish noticed the lure within {noticeTimeout:0} s";
                yield break;
            }

            yield return null;
        }
    }

    // ---- reel ----

    private IEnumerator Reel(FishingController c, Settings s)
    {
        m_Phase = "reeling";
        VirtualGamepad pad = Pad;
        ReelRun run = new()
        {
            Fish = c.CurrentFishable != null ? Fishing.FishName(c.CurrentFishable) : null,
            Start = Time.realtimeSinceStartup,
            StartDistance = c.m_CurrentDistance,
        };
        m_Reels.Add(run);
        if (m_Reels.Count > 10)
        {
            m_Reels.RemoveAt(0);
        }

        float max = Fishing.MaxTension(c);
        bool reeling = false;
        string lastSide = null;
        int lastTensionBand = -1, lastStaminaBand = -1, lastDistanceBand = -1;
        bool? lastCorrect = null;
        int breakouts = c.m_BreakoutPercentages?.Count ?? 0;
        float lastRatio = 0f;
        int lostBefore = FishingWatch.Instance.LostCount;
        // Reel is a performed/canceled callback (InputActionReel), and A is bound to both Hook and Reel: a trigger pulled in
        // the frame the Hook tap lands is seen while the state is still ReadyForStrike (SetUsingReel(false)), and holding it
        // never fires performed again. So start with the trigger let go, and press again whenever the game does not reel.
        int rearm = 3;
        int pressedFrames = 0;
        bool? lastGameReeling = null;

        void Note(string what) => run.Log.Add(new
        {
            t = Json.R(Time.realtimeSinceStartup - run.Start),
            what,
            tension = Json.R(max > 0f ? c.m_LineTension / max : 0f),
            distance = Json.R(c.m_CurrentDistance),
            stamina = Stamina(c),
            reeling,
            gameReeling = c.m_Reeling,
        });

        Note("hooked");
        while (true)
        {
            States state = c.m_FishingState;
            if (state is not (States.ReelingFish or States.ReelingItem))
            {
                if (state is States.CaughtFish or States.CaughtItem)
                {
                    run.Outcome = "caught";
                }
                else
                {
                    // The watch sees the state change in its own Update: give it a frame or two
                    for (int i = 0; i < 3 && FishingWatch.Instance.LostCount == lostBefore; i++)
                    {
                        yield return null;
                    }

                    run.Outcome = "lost: " + (FishingWatch.Instance.LostCount > lostBefore
                        ? Newtonsoft.Json.JsonConvert.SerializeObject(FishingWatch.Instance.LatestLost)
                        : state.ToString());
                }

                m_StepFailure = run.Outcome;
                break;
            }

            if (Time.realtimeSinceStartup > m_Deadline)
            {
                pad.SetTrigger(false, 0f);
                pad.CentreStick(true);
                throw new ApiException(408, $"timed out reeling after {Time.realtimeSinceStartup - run.Start:0} s");
            }

            if (Paused() || !c.m_GameState.IsAnyFishingGameStateRunning)
            {
                run.FramesPaused++;
                if (Paused())
                {
                    reeling = false;
                    rearm = 3;
                    Note("paused");
                    IEnumerator pause = WhilePaused();
                    while (pause.MoveNext())
                    {
                        yield return pause.Current;
                    }

                    m_Phase = "reeling";
                    Note("resumed");
                }
                else
                {
                    yield return null;
                }

                continue;
            }

            run.Frames++;
            run.MaxDeltaTime = Mathf.Max(run.MaxDeltaTime, Time.unscaledDeltaTime);
            float ratio = max > 0f ? c.m_LineTension / max : 0f;
            run.MaxTension = Mathf.Max(run.MaxTension, ratio);
            run.MinDistance = Mathf.Min(run.MinDistance, c.m_CurrentDistance);
            float? stamina = Stamina(c);
            run.StaminaStart ??= stamina;
            if (stamina.HasValue)
            {
                run.StaminaMin = Mathf.Min(run.StaminaMin ?? 1f, stamina.Value);
            }

            int nowBreakouts = c.m_BreakoutPercentages?.Count ?? 0;
            if (nowBreakouts < breakouts)
            {
                run.Breakouts++;
                Note("the fish broke out (stamina refilled, new direction)");
            }

            breakouts = nowBreakouts;

            if (state == States.ReelingFish)
            {
                // Left stick: the band the side rule wants
                if (Fishing.TryGetPull(c, out string side, out Vector2 stick, out _))
                {
                    pad.SetStick(true, stick);
                    if (side != lastSide)
                    {
                        if (lastSide != null)
                        {
                            run.SideChanges++;
                        }

                        lastSide = side;
                        Note("fish side " + side);
                    }
                }

                // Right trigger: tension hysteresis, looking a tenth of a second ahead at the current rise
                float rise = Time.deltaTime > 0f ? (ratio - lastRatio) / Time.deltaTime : 0f;
                bool nearLineEnd = c.m_CurrentDistance > c.m_LineLength - 1.5f;
                bool want = reeling
                    ? ratio + Mathf.Max(0f, rise) * 0.1f < s.High
                    : ratio <= s.Low;
                if (nearLineEnd && ratio < 0.85f)
                {
                    want = true;
                }

                if (want != reeling)
                {
                    run.ReelToggles++;
                    reeling = want;
                    if (nearLineEnd && want)
                    {
                        Note("reeling: the fish is near the end of the line");
                    }
                }

                if (c.ReelingCorrectly)
                {
                    run.FramesCorrect++;
                }

                if (lastCorrect != c.ReelingCorrectly)
                {
                    lastCorrect = c.ReelingCorrectly;
                    Note(c.ReelingCorrectly ? "pulling correctly" : "not pulling correctly");
                }
            }
            else
            {
                // An item: no tension, no side; just reel it in
                reeling = true;
                pad.CentreStick(true);
            }

            if (reeling && pressedFrames >= 4 && !c.m_Reeling)
            {
                run.Represses++;
                rearm = 2;
                Note("the game did not take the Reel press: letting go and pressing again");
            }

            bool pull = reeling && rearm == 0;
            if (rearm > 0)
            {
                rearm--;
            }

            pad.SetTrigger(false, pull ? 1f : 0f);
            pressedFrames = pull ? pressedFrames + 1 : 0;
            if (c.m_Reeling)
            {
                run.FramesReeling++;
            }

            if (lastGameReeling != c.m_Reeling)
            {
                lastGameReeling = c.m_Reeling;
                Note(c.m_Reeling ? "game reeling" : "game not reeling");
            }

            int tensionBand = Mathf.FloorToInt(ratio * 10f);
            int staminaBand = stamina.HasValue ? Mathf.FloorToInt(stamina.Value * 4f) : -1;
            int distanceBand = Mathf.FloorToInt(c.m_CurrentDistance);
            if (tensionBand != lastTensionBand || staminaBand != lastStaminaBand || distanceBand != lastDistanceBand)
            {
                lastTensionBand = tensionBand;
                lastStaminaBand = staminaBand;
                lastDistanceBand = distanceBand;
                if (run.Log.Count < 150)
                {
                    Note("tick");
                }
            }

            lastRatio = ratio;
            yield return null;
        }

        pad.SetTrigger(false, 0f);
        pad.CentreStick(true);
        run.End = Time.realtimeSinceStartup;
        Note(run.Outcome);
        Log($"reel: {run.Outcome} after {run.End - run.Start:0.0} s; {run.Frames} frames ({run.Frames / Mathf.Max(0.001f, run.End - run.Start):0} fps, slowest {run.MaxDeltaTime * 1000f:0} ms); " +
            $"pulling correctly {(run.Frames > 0 ? (float)run.FramesCorrect / run.Frames : 0f):P0}, reeling {(run.Frames > 0 ? (float)run.FramesReeling / run.Frames : 0f):P0}, max tension {run.MaxTension:P0}, " +
            $"side changes {run.SideChanges}, breakouts {run.Breakouts}");
    }

    private static float? Stamina(FishingController c)
    {
        try
        {
            return c.CurrentFishable != null && c.m_FishingState == States.ReelingFish ? Json.R(c.FishableStaminaPercent) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---- the catch card ----

    private IEnumerator Card(FishingController c, Settings s)
    {
        m_Phase = "catch card";
        bool keep = s.Keep ?? true;
        FishingWatch.Catch latest = FishingWatch.Instance.Latest;
        float until = Time.realtimeSinceStartup + 10f;
        FishingCaughtUI card = null;
        while (Time.realtimeSinceStartup < until)
        {
            if (Paused())
            {
                IEnumerator pause = WhilePaused();
                while (pause.MoveNext())
                {
                    yield return pause.Current;
                }
            }

            if (c.m_FishingState is not (States.CaughtFish or States.CaughtItem))
            {
                break; // items and some fish go on without a card
            }

            card = Object.FindObjectOfType<FishingCaughtUI>();
            if (card != null && Modals.Clickable(card.m_KeepButton) && Modals.Clickable(card.m_ReleaseButton))
            {
                break;
            }

            yield return null;
        }

        if (card != null && Modals.Clickable(card.m_KeepButton) && c.m_FishingState is States.CaughtFish or States.CaughtItem)
        {
            if (keep && !card.m_CanStore)
            {
                throw new ApiException(409, $"the backpack is full: Keep would open the backpack to swap an item out. The card is still open; release (keep: false) or make room. Catch: {Newtonsoft.Json.JsonConvert.SerializeObject(latest?.Describe())}");
            }

            UnityEngine.UI.Button button = keep ? card.m_KeepButton : card.m_ReleaseButton;
            Log($"catch card: pressing '{UiButtons.Label(button)}'");
            button.onClick.Invoke();
        }
        else if (c.m_FishingState is States.CaughtFish or States.CaughtItem)
        {
            throw new ApiException(409, $"the catch card's buttons never became clickable (state {c.m_FishingState}, game state {GameState()})");
        }

        IEnumerator idle = WaitForIdle(c, 10f);
        while (idle.MoveNext())
        {
            yield return idle.Current;
        }

        // Let the stash land in the backpack
        yield return null;
        yield return null;
        latest = FishingWatch.Instance.Latest;
        object described = latest?.Describe();
        m_Caught.Add(described);
        Log($"caught {latest?.Kind} '{latest?.Name ?? latest?.Type}'" + (latest?.Quality != null ? $", quality {latest.Quality}" : "") +
            (latest?.Weight != null ? $", weight {latest.Weight:0.##}" : "") + $": {latest?.Outcome}; the backpack now holds {FishingWatch.BackpackCount(latest?.ItemType)}");
    }
}
