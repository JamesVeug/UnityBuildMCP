using System;
using System.Collections.Generic;
using Eremite.Services;
using HarmonyLib;

namespace UnityMcp.Control;

/// <summary>
/// Keeps a start of the game from ending in "Loading Error". With mods that change texts at start (the ATS API) the menu
/// loads again while the profile's services are still loading. Objects of the first menu (GameLogo, UpdatesPopup...) had
/// asked to be called when those services are ready, and are destroyed by the reload with their callbacks still
/// registered. When the services finish after that, the first such callback throws inside
/// <c>MetaServices.LoadingCompleted</c>: the load counts as failed, the loading screen stays up and the harness waits for
/// a menu that never comes. Whether a start hits this depends on frame timing (seen 2026-11-30, three starts in a row,
/// with the desktop locked). The callbacks of objects that no longer exist are dropped before the game runs the rest.
/// </summary>
[HarmonyPatch]
internal static class StartupGuard
{
    public static int Dropped { get; private set; }

    public static void Apply()
    {
        try
        {
            Harmony.CreateAndPatchAll(typeof(StartupGuard), ControlPlugin.PLUGIN_GUID + ".startup");
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogWarning($"The startup guard could not be applied: {e.Message}");
        }
    }

    [HarmonyPatch(typeof(MetaServices), nameof(MetaServices.LoadingCompleted))]
    [HarmonyPrefix]
    private static void DropCallbacksOfDestroyedObjects(MetaServices __instance)
    {
        Action callbacks = __instance.loadingCallback;
        if (callbacks == null)
        {
            return;
        }

        Action kept = null;
        List<string> dropped = new List<string>();
        foreach (Delegate callback in callbacks.GetInvocationList())
        {
            // A destroyed Unity object still exists as a C# object, and compares equal to null
            if (callback.Target is UnityEngine.Object target && target == null)
            {
                dropped.Add($"{callback.Method.DeclaringType?.Name}.{callback.Method.Name}");
                continue;
            }

            kept = (Action)Delegate.Combine(kept, callback);
        }

        if (dropped.Count == 0)
        {
            return;
        }

        Dropped += dropped.Count;
        __instance.loadingCallback = kept;
        ControlPlugin.Log.LogWarning($"Startup guard: dropped {dropped.Count} callback(s) of menu objects a reload destroyed before the profile had loaded ({string.Join(", ", dropped)}).");
    }
}
