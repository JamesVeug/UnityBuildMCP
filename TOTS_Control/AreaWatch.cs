using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TotS.Areas;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// Watches the game's trigger area detectors for a visitor entering one it is already inside, where the game's
/// <see cref="AreaDetectorAggregator"/> throws "Multiple detector entries attempted" (the Multiplayer mod's BUG-67). Each
/// (detector, visitor) pair keeps its last few events (entered or left through which collider, at which frame), each
/// detector and visitor when it was last switched off; a repeated entry is logged with that history and both sides'
/// colliders, and kept for GET /areas/detector-watch. Only the game's own calls are watched; nothing is changed.
/// </summary>
[HarmonyPatch]
internal static class AreaWatch
{
    private const int HistoryLength = 8;
    private const int MaxRepeats = 40;
    private const int MaxPairs = 4000;

    private static readonly Dictionary<(int detector, int visitor), List<string>> PairHistory = new();
    private static readonly Dictionary<int, List<string>> ObjectHistory = new();
    private static readonly List<object> Repeats = new();
    private static int s_RepeatCount;
    private static int s_Entries;

    public static object Describe(HttpRequest request)
    {
        // The detectors that can do it: a trigger detector with more than one collider gets an OnTriggerEnter from each one
        var multi = UnityEngine.Object.FindObjectsOfType<TriggerAreaDetector>()
            .Select(d => (detector: d, colliders: d.GetComponents<Collider>()))
            .Where(d => d.colliders.Length > 1)
            .Select(d => new
            {
                detector = Json.Path(d.detector.transform),
                scene = d.detector.gameObject.scene.name,
                area = d.detector.m_Area != null ? d.detector.m_Area.name : null,
                colliders = d.colliders.Select(c => $"{c.GetType().Name} #{c.GetInstanceID()} bounds {c.bounds.min:F2}..{c.bounds.max:F2}").ToList(),
            })
            .ToList();
        object result = new
        {
            repeats = s_RepeatCount, entriesWatched = s_Entries, pairs = PairHistory.Count, kept = Repeats.ToList(),
            detectorsLoaded = UnityEngine.Object.FindObjectsOfType<TriggerAreaDetector>().Length, detectorsWithSeveralColliders = multi,
        };
        if (request.Bool("clear", false))
        {
            Repeats.Clear();
            s_RepeatCount = 0;
        }

        return result;
    }

    [HarmonyPatch(typeof(TriggerAreaDetector), nameof(TriggerAreaDetector.OnTriggerEnter))]
    [HarmonyPrefix]
    private static void Enter_Prefix(TriggerAreaDetector __instance, Collider other)
    {
        try
        {
            Area area = __instance.m_Area;
            IEnumerable<AreaVisitor> visitors = area != null && other != null ? FindAreaVisitor.FindAll(other) : null;
            if (visitors == null)
            {
                return;
            }

            foreach (AreaVisitor visitor in visitors)
            {
                if (visitor == null || !area.IsVisitorCorrectType(visitor))
                {
                    continue;
                }

                s_Entries++;
                string inOwn = Inside(area, visitor, __instance) ? area.name : null;
                string inDependent = area.m_DependentArea != null && Inside(area.m_DependentArea, visitor, __instance) ? area.m_DependentArea.name : null;
                string what = $"{Time.frameCount} enter via {Collider(other)}";
                if (inOwn != null || inDependent != null)
                {
                    Report(__instance, area, visitor, other, inOwn ?? inDependent, what);
                }

                Add(__instance, visitor, what);
            }
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogDebug("AreaWatch (enter): " + e.Message);
        }
    }

    [HarmonyPatch(typeof(TriggerAreaDetector), nameof(TriggerAreaDetector.OnTriggerExit))]
    [HarmonyPrefix]
    private static void Exit_Prefix(TriggerAreaDetector __instance, Collider other)
    {
        try
        {
            Area area = __instance.m_Area;
            IEnumerable<AreaVisitor> visitors = area != null && other != null ? FindAreaVisitor.FindAll(other) : null;
            if (visitors == null)
            {
                return;
            }

            foreach (AreaVisitor visitor in visitors)
            {
                if (visitor != null && area.IsVisitorCorrectType(visitor))
                {
                    Add(__instance, visitor, $"{Time.frameCount} exit via {Collider(other)}{(Inside(area, visitor, __instance) ? "" : " (was not recorded inside)")}");
                }
            }
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogDebug("AreaWatch (exit): " + e.Message);
        }
    }

    [HarmonyPatch(typeof(TriggerAreaDetector), nameof(TriggerAreaDetector.OnDisable))]
    [HarmonyPrefix]
    private static void DetectorDisabled_Prefix(TriggerAreaDetector __instance) => AddObject(__instance, $"{Time.frameCount} detector switched off");

    [HarmonyPatch(typeof(AreaVisitor), nameof(AreaVisitor.OnDisable))]
    [HarmonyPrefix]
    private static void VisitorDisabled_Prefix(AreaVisitor __instance) => AddObject(__instance, $"{Time.frameCount} visitor switched off");

    private static bool Inside(Area area, AreaVisitor visitor, IAreaDetector detector) =>
        area.m_Aggregator != null && area.m_Aggregator.IsVisitorAlreadyDetected(visitor, out AreaDetectorAggregator.VisitorDetectorDetections entry) &&
        entry.InvolvedDetector(detector);

    private static void Report(TriggerAreaDetector detector, Area area, AreaVisitor visitor, Collider other, string insideOf, string what)
    {
        s_RepeatCount++;
        PairHistory.TryGetValue((detector.GetInstanceID(), visitor.GetInstanceID()), out List<string> history);
        ObjectHistory.TryGetValue(detector.GetInstanceID(), out List<string> detectorHistory);
        ObjectHistory.TryGetValue(visitor.GetInstanceID(), out List<string> visitorHistory);
        var report = new
        {
            frame = Time.frameCount,
            time = Json.R(Time.realtimeSinceStartup),
            insideOf,
            detector = Json.Path(detector.transform),
            detectorScene = detector.gameObject.scene.name,
            detectorColliders = detector.GetComponents<Collider>().Select(c => $"{Collider(c)} bounds {c.bounds.min:F2}..{c.bounds.max:F2}").ToList(),
            detectorRigidbody = detector.GetComponent<Rigidbody>() != null,
            area = Json.Path(area.transform),
            areaScene = area.gameObject.scene.name,
            areaType = area.m_Type != null ? area.m_Type.name : null,
            dependentArea = area.m_DependentArea != null ? Json.Path(area.m_DependentArea.transform) : null,
            visitor = Json.Path(visitor.transform),
            visitorType = visitor.Type != null ? visitor.Type.name : null,
            visitorAreas = visitor.Areas.Where(a => a != null).Select(a => a.name).ToList(),
            visitorPosition = Json.V(visitor.transform.position),
            other = Collider(other),
            otherRigidbody = other.attachedRigidbody != null ? Json.Path(other.attachedRigidbody.transform) : null,
            visitorColliders = other.GetComponents<Collider>().Select(Collider).ToList(),
            now = what,
            pairHistory = history?.ToList() ?? new List<string>(),
            detectorHistory = detectorHistory?.ToList() ?? new List<string>(),
            visitorHistory = visitorHistory?.ToList() ?? new List<string>(),
        };

        if (Repeats.Count < MaxRepeats)
        {
            Repeats.Add(report);
        }

        ControlPlugin.Log.LogWarning($"AreaWatch: {report.visitor} ({report.visitorType}) entered {report.detector} ({report.detectorScene}) again, " +
                                     $"already inside {insideOf} ({report.areaType}); {what}; pair: [{string.Join("; ", report.pairHistory)}]; " +
                                     $"detector: [{string.Join("; ", report.detectorHistory)}]; visitor: [{string.Join("; ", report.visitorHistory)}]; " +
                                     $"detector colliders: [{string.Join("; ", report.detectorColliders)}]; visitor's: [{string.Join("; ", report.visitorColliders)}]");
    }

    private static string Collider(Collider collider) =>
        collider == null ? "none" : $"{Json.Path(collider.transform)} {collider.GetType().Name} #{collider.GetInstanceID()}" +
                                    $"{(collider.enabled ? "" : " off")}{(collider.isTrigger ? " trigger" : "")}{(collider.gameObject.activeInHierarchy ? "" : " inactive")}";

    private static void Add(TriggerAreaDetector detector, AreaVisitor visitor, string what)
    {
        if (PairHistory.Count > MaxPairs)
        {
            PairHistory.Clear();
        }

        (int, int) key = (detector.GetInstanceID(), visitor.GetInstanceID());
        if (!PairHistory.TryGetValue(key, out List<string> list))
        {
            PairHistory[key] = list = new List<string>();
        }

        Append(list, what);
    }

    private static void AddObject(UnityEngine.Object obj, string what)
    {
        if (ObjectHistory.Count > MaxPairs)
        {
            ObjectHistory.Clear();
        }

        int key = obj.GetInstanceID();
        if (!ObjectHistory.TryGetValue(key, out List<string> list))
        {
            ObjectHistory[key] = list = new List<string>();
        }

        Append(list, what);
    }

    private static void Append(List<string> list, string what)
    {
        list.Add(what);
        if (list.Count > HistoryLength)
        {
            list.RemoveAt(0);
        }
    }
}
