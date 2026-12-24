using System;
using System.IO;
using System.Reflection;
using BepInEx;
using DiskCardGame;
using HarmonyLib;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// Keeps this copy of the game off the player's save. The game reads and writes SaveFile.gwsave in the game folder; here
/// its folder is another one. Fails closed: when the move cannot be made, saving is disabled and the game quits.
/// Achievements are not sent to Steam (config Save / Achievements).
/// </summary>
internal static class SaveIsolation
{
    public static string Folder { get; private set; }

    public static bool AchievementsReachSteam { get; private set; }

    /// <summary>Set by the first patch that ran, for the state.</summary>
    public static int Saves { get; private set; }

    public static bool Apply(Harmony harmony, string folder, bool achievements)
    {
        AchievementsReachSteam = achievements;
        try
        {
            Folder = Path.GetFullPath(folder).TrimEnd('\\', '/') + "/";
            Directory.CreateDirectory(Folder);
            string game = Path.GetFullPath(Application.dataPath + "/../").TrimEnd('\\', '/');
            if (string.Equals(game, Path.GetFullPath(Folder).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("the save folder is the game folder: that is where the player's own save is");
            }

            Type self = typeof(SaveIsolation);
            harmony.Patch(AccessTools.PropertyGetter(typeof(SaveManager), "SaveFolderPath"), prefix: new HarmonyMethod(self, nameof(FolderPrefix)));
            harmony.Patch(AccessTools.PropertyGetter(typeof(SaveManager), "SaveFilePath"), prefix: new HarmonyMethod(self, nameof(FilePrefix)));
            // The three methods that touch the file are recompiled by being patched, so none keeps an inlined old path
            harmony.Patch(AccessTools.Method(typeof(SaveManager), nameof(SaveManager.SaveToFile)), prefix: new HarmonyMethod(self, nameof(WriteGuard)));
            harmony.Patch(AccessTools.Method(typeof(SaveManager), nameof(SaveManager.DeleteSaveFile)), prefix: new HarmonyMethod(self, nameof(WriteGuard)));
            harmony.Patch(AccessTools.Method(typeof(SaveManager), nameof(SaveManager.LoadFromFile)), prefix: new HarmonyMethod(self, nameof(WriteGuard)));
            harmony.Patch(AccessTools.Method(typeof(AchievementManager), nameof(AchievementManager.Unlock)), prefix: new HarmonyMethod(self, nameof(AchievementPrefix)));

            string path = SaveManager.SaveFilePath;
            if (!path.StartsWith(Folder, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"the save's path is still {path}");
            }

            // InscryptionAPI writes ModdedSaveFile.gwsave into BepInEx's idea of the game folder: the same folder for it
            typeof(Paths).GetProperty(nameof(Paths.GameRootPath), BindingFlags.Public | BindingFlags.Static)
                .GetSetMethod(true).Invoke(null, [Folder.TrimEnd('/')]);

            ControlPlugin.Log.LogInfo($"Save folder: {Folder}");
            return true;
        }
        catch (Exception e)
        {
            SaveManager.savingDisabled = true;
            ControlPlugin.Log.LogFatal($"Could not move this copy's save away from the player's, so it quits: {e}");
            Application.Quit();
            return false;
        }
    }

    private static bool FolderPrefix(ref string __result)
    {
        __result = Folder;
        return false;
    }

    private static bool FilePrefix(ref string __result)
    {
        __result = Folder + "SaveFile.gwsave";
        return false;
    }

    private static bool WriteGuard(MethodBase __originalMethod)
    {
        if (SaveManager.SaveFilePath.StartsWith(Folder, StringComparison.OrdinalIgnoreCase))
        {
            if (__originalMethod.Name == nameof(SaveManager.SaveToFile))
            {
                Saves++;
            }

            return true;
        }

        ControlPlugin.Log.LogFatal($"{__originalMethod.Name} would have used {SaveManager.SaveFilePath}: blocked");
        return false;
    }

    private static bool AchievementPrefix(Achievement achievementID)
    {
        if (AchievementsReachSteam)
        {
            return true;
        }

        if (SaveManager.SaveFile.unlockedAchievements != null && !SaveManager.SaveFile.unlockedAchievements.Contains(achievementID))
        {
            SaveManager.SaveFile.unlockedAchievements.Add(achievementID);
            ControlPlugin.Log.LogInfo($"Achievement {achievementID}: kept from Steam");
        }

        return false;
    }
}

/// <summary>A new save starts at the game's own title and its first story. This copy is for Kaycee's Mod: the start screen goes straight to its menu.</summary>
[HarmonyPatch(typeof(StartScreenController), "Start")]
internal static class StartInAscension
{
    private static void Prefix()
    {
        if (!SaveFile.IsAscension)
        {
            SaveFile.IsAscension = true;
            SaveManager.SaveToFile(saveActiveScene: false);
        }

        StartScreenController.startedGame = false;
    }
}
