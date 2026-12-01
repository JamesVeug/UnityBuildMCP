using System;
using System.Collections.Generic;
using System.Linq;
using Eremite.Controller;
using Eremite.Services;
using UniRx;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityMcp.Control;

/// <summary>Where the game is (menu, world map, settlement, loading) and what the settlement holds.</summary>
internal static class State
{
    /// <summary>The game's scenes by build index (Eremite.Controller.Scenes).</summary>
    private static string SceneName(int index) => index switch
    {
        Scenes.MenuIndex => "Menu",
        Scenes.GameIndex => "Game",
        2 => "Transition",
        Scenes.WorldMapIndex => "WorldMap",
        Scenes.IntroIndex => "Intro",
        Scenes.IronmanCutsceneIndex => "IronmanCutscene",
        Scenes.CreditsIndex => "Credits",
        _ => "Scene" + index,
    };

    private static MainController Main => MainController.Instance as MainController;

    /// <summary>The loading screen covers the game while anything holds it (a scene load, the settlement's services loading).</summary>
    public static bool LoadingScreenUp()
    {
        MainController main = Main;
        return main != null && main.refs != null && main.refs.loadingScreen != null && main.refs.loadingScreen.IsLocked();
    }

    // ---- scene loads ----
    // The game's scene loads can overlap: with mods that change texts at start, LanguageMenuReloader reloads the menu
    // several times, each load still running when the next begins, and between two of them the menu looks ready (no
    // loading screen, services up) while a load in flight is about to replace it. Seen 2026-11-28: a profile switch made
    // in that gap had the next menu's services read the old profile's progress. So the loads are counted.

    private static MainController s_Watched;
    private static int s_LoadsStarted;
    private static int s_LoadsFinished;
    private static float s_LastLoadEvent = -100f;

    /// <summary>Called every frame: subscribes to the main controller's scene load events as soon as it exists.</summary>
    public static void WatchSceneLoads()
    {
        MainController main = Main;
        if (main != null && main != s_Watched)
        {
            s_Watched = main;
            s_LoadsStarted = 0;
            s_LoadsFinished = 0;
            main.OnSceneLoadingStarted.Subscribe(_ =>
            {
                s_LoadsStarted++;
                s_LastLoadEvent = Time.realtimeSinceStartup;
            });
            main.OnSceneLoadingFinished.Subscribe(_ =>
            {
                s_LoadsFinished++;
                s_LastLoadEvent = Time.realtimeSinceStartup;
            });
        }

        // A load that never reports its end (cancelled, or it threw) must not leave the game looking busy for good
        if (s_LoadsStarted > s_LoadsFinished && Time.realtimeSinceStartup - s_LastLoadEvent > 120f)
        {
            ControlPlugin.Log.LogWarning($"{s_LoadsStarted - s_LoadsFinished} scene load(s) never finished: no longer counted");
            s_LoadsFinished = s_LoadsStarted;
        }
    }

    public static int SceneLoadsInFlight => Mathf.Max(0, s_LoadsStarted - s_LoadsFinished);

    /// <summary>No scene load in flight, and none ended in the last second (a load fades the loading screen out after its end).</summary>
    public static bool SceneLoadsSettled => SceneLoadsInFlight == 0 && Time.realtimeSinceStartup - s_LastLoadEvent > 1f;

    public static bool AppReady => Main != null && Main.AppServices != null && Main.AppServices.Loaded;

    public static bool MetaReady => MetaController.Instance != null && MetaController.Instance.MetaServices != null && MetaController.Instance.MetaServices.Loaded;

    /// <summary>The settlement's services, once they have loaded; null in the menu, on the world map and while loading.</summary>
    public static IGameServices Game =>
        GameController.IsGameActive && GameController.Instance != null && GameController.Instance.GameServices != null && GameController.Instance.GameServices.Loaded
            ? GameController.Instance.GameServices
            : null;

    public static IGameServices RequireGame() => Game ?? throw new ApiException(409, $"not in a settlement (phase: {Phase()})");

    /// <summary>Starting, Loading, Menu, WorldMap, Game, or another scene's name.</summary>
    public static string Phase()
    {
        if (!AppReady)
        {
            return "Starting";
        }

        int scene = SceneManager.GetActiveScene().buildIndex;
        if (LoadingScreenUp() || scene == 2 || !SceneLoadsSettled)
        {
            return "Loading";
        }

        if (scene == Scenes.GameIndex)
        {
            return Game != null ? "Game" : "Loading";
        }

        if (scene == Scenes.MenuIndex || scene == Scenes.WorldMapIndex)
        {
            return MetaReady ? SceneName(scene) : "Loading";
        }

        return SceneName(scene);
    }

    public static object Describe()
    {
        Scene scene = SceneManager.GetActiveScene();
        bool metaReady = MetaReady;
        IGameServices game = Game;
        return new
        {
            phase = Phase(),
            scene = SceneName(scene.buildIndex),
            sceneIndex = scene.buildIndex,
            loadingScreen = LoadingScreenUp(),
            sceneLoadsInFlight = SceneLoadsInFlight,
            appReady = AppReady,
            metaReady,
            version = Application.version,
            frame = Time.frameCount,
            timeScale = Json.R(Time.timeScale),
            focused = Application.isFocused,
            popups = AppReady ? Ui.OpenNames() : new List<string>(),
            profile = AppReady ? Main.AppServices.ProfilesService.GetProfileDisplayName() : null,
            onTestProfile = Profiles.OnTestProfile,
            tutorialActive = metaReady && MetaController.Instance.MetaServices.TutorialService.IsActive(),
            save = metaReady ? Save() : null,
            settlement = game != null ? Brief(game) : null,
        };
    }

    /// <summary>What the menu's Continue would do: load the settlement in progress, or open the world map.</summary>
    private static object Save()
    {
        IMetaServices meta = MetaController.Instance.MetaServices;
        bool stored = meta.GameSaveService.IsSaveStored();
        bool active = meta.MetaStateService.Gameplay.hasActiveGame;
        return new
        {
            settlementSaveStored = stored,
            hasActiveGame = active,
            continueLoads = stored && active ? "Game" : "WorldMap",
        };
    }

    private static object Brief(IGameServices game) => new
    {
        year = game.CalendarService.Year,
        season = game.CalendarService.Season.ToString(),
        quarter = game.CalendarService.Quarter.ToString(),
        reputation = Json.R(game.ReputationService.Reputation.Value),
        reputationToWin = game.ReputationService.GetReputationToWin(),
        impatience = Json.R(game.ReputationService.ReputationPenalty.Value),
        impatienceToLose = game.ReputationService.GetReputationPenaltyToLoose(),
        finished = game.ReputationService.IsGameFinished(),
        villagers = game.VillagersService.VillagerCount,
        buildings = game.BuildingsService.Buildings.Count,
        paused = game.TimeScaleService.IsPaused(),
        gameTime = Json.R(game.GameTimeService.Time),
    };

    /// <summary>GET /settlement: the calendar, reputation, villagers by race, buildings by kind and the goods in the main storage.</summary>
    public static object Settlement(HttpRequest request)
    {
        IGameServices game = RequireGame();
        string filter = request.Str("goods");
        Dictionary<string, int> goods = game.StorageService.Main.Goods.goods
            .Where(g => g.Value > 0 && (filter == null || g.Key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0))
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Value);

        return new
        {
            calendar = new
            {
                year = game.CalendarService.Year,
                season = game.CalendarService.Season.ToString(),
                quarter = game.CalendarService.Quarter.ToString(),
                seasonProgress = Json.R(game.CalendarService.GetCurrentSeasonProgress()),
                secondsToNextSeason = Json.R(game.CalendarService.GetTimeTillNextSeasonChange()),
                gameTime = Json.R(game.GameTimeService.Time),
            },
            // B-09: how it is won (reputation) and lost (impatience), and the rules it is played under (effects_status has every effect)
            finished = game.ReputationService.IsGameFinished(),
            reputation = Rules.Reputation(game),
            impatience = Rules.Impatience(game),
            difficulty = Rules.Difficulty(game),
            biome = Rules.Biome(game),
            villagers = new
            {
                count = game.VillagersService.VillagerCount,
                homeless = game.VillagersService.GetHomelessAmount(),
                byRace = game.VillagersService.Races.Where(r => r.Value.Count > 0).ToDictionary(r => r.Key, r => r.Value.Count),
            },
            buildings = new
            {
                count = game.BuildingsService.Buildings.Count,
                underConstruction = game.BuildingsService.Constructions.Count,
                byKind = game.BuildingsService.Buildings.Values
                    .GroupBy(b => b.ModelName)
                    .OrderBy(g => g.Key, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.Count()),
            },
            goodsKinds = goods.Count,
            goods,
        };
    }

    /// <summary>GET /time: the game speed and the clock.</summary>
    public static object TimeStatus()
    {
        IGameServices game = RequireGame();
        ITimeScaleService time = game.TimeScaleService;
        return new
        {
            scale = Json.R(time.Scale.Value),
            unityTimeScale = Json.R(Time.timeScale),
            fast = Fast.Active ? Fast.Scale : (float?)null,
            paused = time.IsPaused(),
            pauseBlocked = time.IsPauseBlocked(),
            speeds = TimeScaleService.Speeds,
            // Something holds the clock (a popup, a tutorial script): a change of speed is refused until it lets go
            heldBy = time is TimeScaleService held && held.IsLocked() ? held.locks.Keys.Select(o => o?.GetType().Name).ToList() : null,
            gameTime = Json.R(game.GameTimeService.Time),
            year = game.CalendarService.Year,
            season = game.CalendarService.Season.ToString(),
            quarter = game.CalendarService.Quarter.ToString(),
        };
    }

    /// <summary>POST /time: {pause: true|false} or {scale} (one of the game's speeds), through the game's own TimeScaleService.</summary>
    public static object SetTime(HttpRequest request)
    {
        IGameServices game = RequireGame();
        ITimeScaleService time = game.TimeScaleService;
        bool force = request.Bool("force", false);
        Fast.Off(); // a speed set here ends time_fast
        if (request.Has("scale"))
        {
            float scale = request.Float("scale");
            if (!TimeScaleService.Speeds.Any(s => Mathf.Approximately(s, scale)))
            {
                throw new ApiException(400, $"scale {scale}: the game's speeds are {string.Join(", ", TimeScaleService.Speeds)}");
            }

            time.Change(scale, userBased: false, force);
        }
        else if (request.Has("pause"))
        {
            if (request.Bool("pause", true))
            {
                time.Change(0f, userBased: false, force);
            }
            else
            {
                time.Unpause();
            }
        }
        else
        {
            throw new ApiException(400, "give {scale} or {pause}");
        }

        return TimeStatus();
    }
}
