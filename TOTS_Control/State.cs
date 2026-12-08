using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TotS;
using TotS.Input;
using TotS.SaveGame;
using TotS.UI;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>Read-only reports on the game. Each part guards itself: the game's singletons come and go with the world.</summary>
internal static class State
{
    public static object Describe()
    {
        return new
        {
            frame = Time.frameCount,
            realtime = Json.R(Time.realtimeSinceStartup),
            timeScale = Time.timeScale,
            systemState = SystemState(),
            gameState = Safe(() => Singleton<GameStateManager>.TryGetInstance(out GameStateManager m) ? m.CurrentState?.DebugName : null),
            // Every awake game state, root first (e.g. ... Default, Cooking, RecipeSelect; the day transition's sub-states)
            states = Safe(() => Modals.StateChain().Select(s => s.DebugName).ToList()),
            // Clock, day period, sleepiness and any day transition running (GET /time has the rest)
            time = Safe(Clock.Summary),
            // A cutscene playing (quest cutscene, the cutscene manager's, the credits, a quest timeline), or null; GET /cutscene has the rest
            cutscene = Safe(Cutscenes.Summary),
            // An open shop screen (state BuySell): shop, owner, page, money; or null. GET /shop has the rest
            shop = Safe(Shops.Brief),
            // Decorate mode (planting is decorate mode with a seed): mode and what is being placed; or null
            decorate = Safe(() => Decorate.Awake() ? new { mode = Decorate.GameState().m_DecorMode.ToString(), moving = Decorate.ItemName(Decorate.Moving()?.MovingPlaceable), placement = PlacementWatch.DescribeLast() } : null),
            saveManagerIdle = Safe(() => SaveGameManager.Exists ? SaveGameManager.Instance.IsIdle : (bool?)null),
            uiHasFocus = Safe(() => InputManager.Instance != null ? InputManager.Instance.UIHasFocus : (bool?)null),
            frontEnd = FrontEnd(),
            scenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).Where(s => s.isLoaded).Select(s => s.name).ToList(),
            player = Player(),
            autopilot = Autopilot.Instance.Describe(),
            multiplayer = Multiplayer(),
        };
    }

    /// <summary>FrontEnd, Loading, InWorld or Undefined (boot / legal screens).</summary>
    public static string SystemState()
    {
        return Safe(() => Singleton<TotsSystemGameStates>.TryGetInstance(out TotsSystemGameStates states) ? states.Current.ToString() : "Booting") ?? "Unknown";
    }

    private static object FrontEnd()
    {
        if (SystemState() != nameof(TotsSystemGameStates.RunningState.FrontEnd))
        {
            return null;
        }

        FrontEndMainMenuPage page = Safe(Api.MainMenu);
        return new
        {
            pressAnyKeyReady = yapmTotsInitialFlow.IsReady(),
            pressAnyKeyBusy = yapmTotsInitialFlow.IsBusy(),
            mainMenu = page != null,
            hasSave = page != null && Safe(page.HasSaveGame),
            buttons = Safe(() => UiButtons.List()),
        };
    }

    public static object Player()
    {
        if (!PlayerManager.TryGetActivePlayer(out TotS.Player player) || player == null)
        {
            return null;
        }

        PlayerMovement movement = player.Movement;
        return new
        {
            name = player.name,
            position = Json.V(player.transform.position),
            rotationY = Json.R(player.transform.eulerAngles.y),
            state = player.State.ToString(),
            canMove = Safe(() => movement.m_CanMove),
            movementAllowed = Safe(movement.MovementAllowed),
            velocity = Json.V(movement.MovementVelocity),
            onNavMesh = Safe(() => movement.NavAgent != null && movement.NavAgent.isOnNavMesh),
            // The game's current map location name and the areas (rooms, interiors) the player is in
            where = Whereabouts.Describe(player),
        };
    }

    // ---- the Multiplayer mod, by reflection so this plugin works with or without it ----

    private static readonly Dictionary<string, Type> s_Types = new();

    private static Type FindType(string fullName)
    {
        if (s_Types.TryGetValue(fullName, out Type cached))
        {
            return cached;
        }

        Type type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(fullName, false)).FirstOrDefault(t => t != null);
        s_Types[fullName] = type;
        return type;
    }

    /// <summary>
    /// The Multiplayer mod's own status tool when it registers one (ModTools), else what reflection can read,
    /// for builds of the mod from before it had tools.
    /// </summary>
    public static object Multiplayer()
    {
        // A throwing status tool falls back to reflection rather than failing GET /state
        Newtonsoft.Json.Linq.JToken own = Safe(() => ModTools.Instance != null ? ModTools.Instance.CallReadOnly(ModTools.RoutePrefix + "multiplayer/status") : null);
        if (own is Newtonsoft.Json.Linq.JObject report)
        {
            report["installed"] = true;
            report["source"] = "multiplayer_status";
            return report;
        }

        Type managerType = FindType("RealtimeService.Scripts.RealtimeManager");
        if (managerType == null)
        {
            return new { installed = false };
        }

        object manager = managerType.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null);
        if (manager == null)
        {
            return new { installed = true, running = false };
        }

        object Get(string property) => Safe(() => managerType.GetProperty(property)?.GetValue(manager, null));

        return new
        {
            installed = true,
            running = true,
            joinedRoom = Get("HasJoinedRoom"),
            room = Json.SimpleMembers(Get("CurrentRoom")),
            localPlayer = Json.SimpleMembers(Get("LocalPlayer")),
            remoteHobbits = RemoteHobbits(),
        };
    }

    private static object RemoteHobbits()
    {
        Type remoteType = FindType("RemotePlayer");
        if (remoteType == null)
        {
            return null;
        }

        return Object.FindObjectsOfType(remoteType, true).OfType<Component>().Select(c => new
        {
            name = c.gameObject.name,
            active = c.gameObject.activeInHierarchy,
            position = Json.V(c.transform.position),
            userID = Safe(() => remoteType.GetField("userID", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)?.GetValue(c) as string),
        }).ToList();
    }

    private static T Safe<T>(Func<T> read)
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
