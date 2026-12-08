using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TotS;
using TotS.Cooking;
using TotS.Input;
using TotS.Inventory;
using TotS.Items;
using TotS.Quests;
using TotS.Scripts.Cooking;
using TotS.Unlock;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// Cooking, read and played. <c>Use</c> on a <see cref="CookingController"/> enters the game state "Cooking", whose
/// sub-states follow each other: RecipeSelect → IngredientSelect → PrepAndCook → CookingResult (→ CookingProficiency)
/// → back to RecipeSelect, until Close. Grids are picked through <see cref="Grids"/>; each preparation step's minigame
/// is played on the virtual gamepad (<see cref="CookJob.Play"/>).
/// </summary>
internal static class Cooking
{
    internal static readonly string[] SubStates = ["RecipeSelect", "IngredientSelect", "PrepAndCook", "CookingResult", "CookingProficiency"];

    /// <summary>The cooking sub-state (RecipeSelect...), "Cooking" between two, or null when not cooking.</summary>
    internal static string SubState()
    {
        List<GameStateManager.GameState> chain = Modals.StateChain();
        int i = chain.FindIndex(s => s.DebugName == "Cooking");
        if (i < 0)
        {
            return null;
        }

        return chain.Skip(i + 1).Select(s => s.DebugName).FirstOrDefault(SubStates.Contains) ?? "Cooking";
    }

    internal static T Screen<T>() where T : Component => Object.FindObjectsOfType<T>().FirstOrDefault(s => s.isActiveAndEnabled());

    private static bool isActiveAndEnabled(this Component c) => c is Behaviour b ? b.isActiveAndEnabled : c != null && c.gameObject.activeInHierarchy;

    internal static string Name(ItemType type) => Grids.ItemName(type);

    private static string Localized(string key)
    {
        string text = string.IsNullOrEmpty(key) ? null : Quests.Localize(key);
        return string.IsNullOrEmpty(text) || text == key ? null : text;
    }

    internal static string TraitName(Trait trait) => trait == null ? null : Localized(trait.DisplayNameKey) ?? trait.EditorName;

    private static int? Quality(Item item)
    {
        try
        {
            return item?.GetAspect<QualityAspect.Instance>()?.Quality;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static object Texture(MealTextureValues v) => v == null ? null : new { chunkySmooth = Json.R(v.ChunkySmooth), crispTender = Json.R(v.CrispTender) };

    internal static object Range(MealTextureIdealRange r) => r == null ? null : new
    {
        chunkySmooth = new[] { Json.R(r.ChunkySmoothRange.x), Json.R(r.ChunkySmoothRange.y) },
        crispTender = new[] { Json.R(r.CrispTenderRange.x), Json.R(r.CrispTenderRange.y) },
    };

    // ---- stations in the world ----

    internal static List<CookingController> Controllers() =>
        Object.FindObjectsOfType<CookingController>().Where(c => c.isActiveAndEnabled).ToList();

    internal static Transform InteractTransform(CookingController c) => c.m_Interactable != null ? c.m_Interactable.transform : c.transform;

    /// <summary>A point to walk up to and face: the chopping board's model (the controller's own transform sits at the world origin).</summary>
    internal static Transform ApproachTransform(CookingController c)
    {
        CookingStation board = null;
        try
        {
            board = c.GetUnlockedCookingStations()?.FirstOrDefault(s => s != null && s.HasInteractionType(CookingInteractionType.Chop))
                    ?? c.GetUnlockedCookingStations()?.FirstOrDefault(s => s != null && s.GetComponentInChildren<Renderer>() != null);
        }
        catch (Exception)
        {
            // no stations registered yet
        }

        // The station models carry their own Interactable (the approach job walks up to an Interactable by path)
        Interactable model = board != null ? board.GetComponentsInChildren<Interactable>().FirstOrDefault(i => i.isActiveAndEnabled && i.GetComponent<Renderer>() != null)
                                             ?? board.GetComponentsInChildren<Interactable>().FirstOrDefault(i => i.isActiveAndEnabled) : null;
        if (model != null)
        {
            return model.transform;
        }

        Renderer renderer = board != null ? board.GetComponentsInChildren<MeshRenderer>().FirstOrDefault() : null;
        return renderer != null ? renderer.transform : InteractTransform(c);
    }

    /// <summary>Every station of a kitchen, locked ones too, with the minigame each action plays (set in the prefabs).</summary>
    internal static List<object> Kitchen(CookingController c)
    {
        List<CookingStation> unlocked = c.GetUnlockedCookingStations() ?? new List<CookingStation>();
        List<CookingStation> children = c.GetComponentsInChildren<CookingStation>(true).ToList();
        IEnumerable<CookingStation> prefabs = c.m_AllAssemblyStations?
            .Where(p => p.StationPrefab != null)
            .Select(p => p.StationPrefab.GetComponent<CookingStation>())
            .Where(s => s != null) ?? Enumerable.Empty<CookingStation>();

        object Describe(CookingStation s, string source)
        {
            CookingStationConfig config = s.StationConfig;
            bool configUnlocked = false;
            try
            {
                configUnlocked = config != null && config.IsUnlocked;
            }
            catch (Exception)
            {
                // no unlock manager
            }

            return new
            {
                name = s.name,
                source,
                type = config != null ? config.CookingInteraction.ToString() : null,
                displayName = config != null ? Localized(config.DisplayNameKey) : null,
                assemblyType = config != null && config.AssemblyType != AssemblyType.Unknown ? config.AssemblyType.ToString() : null,
                active = s.isActiveAndEnabled,
                registered = unlocked.Contains(s),
                unlocked = config == null || string.IsNullOrEmpty(config.StationUnlockKey) || configUnlocked,
                unlockKey = config?.StationUnlockKey,
                seasoningStation = config != null && config.SeasoningStation,
                actions = s.m_AvailableActions?.Select(a => new
                {
                    action = a.Action.ToString(),
                    minigame = a.Interaction == null ? "none" : Kind(a.Interaction),
                    timerSeconds = a.Interaction?.ProgressionSettings?.Timer != null ? Json.R(a.Interaction.ProgressionSettings.Timer.m_TimeSeconds) : (float?)null,
                    autoProgressStation = a.Interaction?.ProgressionSettings?.m_AutoProgressStation,
                    interactionsToComplete = a.Interaction?.ProgressionSettings?.MaxInteractionsToComplete,
                    exitEarlyFrom = a.Interaction?.ProgressionSettings != null && a.Interaction.ProgressionSettings.CanExitEarly ? Json.R(a.Interaction.ProgressionSettings.ExitEarlyMinimumProgressionRequired) : (float?)null,
                    // the texture the step adds: from noProgress (exit at once) to fullProgress (played out)
                    noProgress = Texture(a.Interaction?.MealTextureRanges?.NoProgress),
                    fullProgress = Texture(a.Interaction?.MealTextureRanges?.FullProgress),
                }).ToList(),
            };
        }

        return children.Select(s => Describe(s, "kitchen"))
            .Concat(unlocked.Where(s => s != null && !children.Contains(s)).Select(s => Describe(s, "spawned assembly bowl")))
            .Concat(prefabs.Select(s => Describe(s, "assembly bowl prefab")))
            .ToList();
    }

    /// <summary>
    /// POST /cooking/stations/unlock {type}: a test shortcut, the game's own debug unlock
    /// (MiscDebugPanel.UnlockAllCookingStations: UnlockManager.NotifyUnlockRequest with the station's unlock key).
    /// It changes the save: back up first.
    /// </summary>
    public static object UnlockStation(HttpRequest request)
    {
        CookingManager m = CookingManager.Instance ?? throw new ApiException(409, "no cooking manager: load a world first");
        string types = string.Join(", ", m.CookingStationConfigs.Select(c => c.CookingInteraction));
        string type = request.Str("type") ?? throw new ApiException(400, "give {type}: " + types);
        List<CookingStationConfig> configs = m.CookingStationConfigs
            .Where(c => string.Equals(c.CookingInteraction.ToString(), type, StringComparison.OrdinalIgnoreCase) || string.Equals(c.name, type, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (configs.Count == 0)
        {
            throw new ApiException(404, $"no station type '{type}': {types}");
        }

        foreach (CookingStationConfig config in configs)
        {
            Singleton<UnlockManager>.Instance.NotifyUnlockRequest(config.StationUnlockKey, request.Bool("prompt", false));
        }

        return new
        {
            unlocked = configs.Select(c => new { type = c.CookingInteraction.ToString(), key = c.StationUnlockKey, nowUnlocked = c.IsUnlocked }).ToList(),
            note = "a test shortcut that changes the save; the kitchen registers a station when its object is enabled (GET /cooking?kitchen=true)",
        };
    }

    private static object DescribeController(CookingController c, Vector3? player)
    {
        Transform t = InteractTransform(c);
        return new
        {
            name = c.name,
            path = Json.Path(t),
            position = Json.V(t.position),
            distance = player.HasValue ? Json.R(Vector3.Distance(player.Value, t.position)) : (float?)null,
            interactable = c.m_Interactable != null && c.m_Interactable.isActiveAndEnabled,
            approach = Json.Path(ApproachTransform(c)),
            approachPosition = Json.V(ApproachTransform(c).position),
            stations = c.GetUnlockedCookingStations()?.Where(s => s != null).Select(s => s.StationConfig != null ? s.StationConfig.CookingInteraction.ToString() : s.name).ToList(),
        };
    }

    // ---- interactions ----

    internal static string Kind(CookingInteraction i) => i switch
    {
        CookingTapTapInteraction => "tap",
        CookingHoldInteraction => "hold",
        CookingInteractionDrawCircle => "stir",
        CookingInteractionShake => "shake",
        CookingInstantInteraction => "instant",
        null => null,
        _ => i.GetType().Name,
    };

    /// <summary>The station the player is working at, its current interaction, and the preparation step.</summary>
    internal static bool TryCurrent(out PrepAndCookUIScreen screen, out CookingStation station, out CookingInteraction interaction)
    {
        screen = Screen<PrepAndCookUIScreen>();
        station = screen != null ? screen.m_CurrentStation : null;
        interaction = null;
        if (station == null)
        {
            return false;
        }

        if (!station.GetCookingInteraction(out interaction) && station.m_AvailableActions != null && station.m_AvailableActions.Length > 0)
        {
            interaction = station.m_AvailableActions[0].Interaction;
        }

        return true;
    }

    internal static bool Playing(CookingStation station) => station != null && station.m_CurrentStationState == CookingStation.StationState.Action;

    internal static object DescribeInteraction(CookingInteraction i)
    {
        if (i == null)
        {
            return null;
        }

        bool? auto = null;
        try
        {
            auto = i.IsAutoProgressInteraction;
        }
        catch (Exception)
        {
            // no progression settings
        }

        object detail = i switch
        {
            CookingTapTapInteraction tap => new { taps = tap.m_TapsPerformed, tapsToComplete = tap.ProgressionSettings?.MaxInteractionsToComplete },
            CookingHoldInteraction hold => new { holdState = hold.m_State.ToString(), held = Json.R(hold.m_DurationHeld), holdTimeRequired = Json.R(hold.m_HoldTimeRequired),
                stages = hold.HeldStages?.Select(s => Json.R(s.Duration)).ToList() },
            CookingInteractionDrawCircle circle => (object)new { circles = circle.m_CirclesPerformed, degrees = Json.R(circle.m_DegreesTraveled), station = circle.CookingStation.ToString(),
                circlesToComplete = circle.ProgressionSettings?.MaxInteractionsToComplete },
            CookingInteractionShake shake => new { shakes = shake.m_ShakeCountPerformed, direction = shake.m_Direction.ToString(), shakesToComplete = shake.ProgressionSettings?.MaxInteractionsToComplete },
            _ => null,
        };

        return new
        {
            kind = Kind(i),
            type = i.GetType().Name,
            progress = Json.R(i.InteractionMealTexture?.Progress ?? 0f),
            texture = Texture(i.InteractionMealTexture?.Values),
            concluded = i.Concluded,
            canExitEarly = i.CanExitManually,
            autoProgress = auto,
            detail,
        };
    }

    // ---- status ----

    public static object Describe(HttpRequest request)
    {
        CookingManager manager = CookingManager.Instance;
        Vector3? player = PlayerManager.TryGetActivePlayer(out Player p) && p != null ? p.transform.position : null;
        string sub = SubState();

        object recipe = null;
        if (manager != null && manager.ActiveRecipe != null)
        {
            RecipeAspect aspect = manager.ActiveRecipe.GetAspect<RecipeAspect>();
            recipe = new
            {
                recipe = Name(manager.ActiveRecipe),
                product = Name(aspect?.FinishedProduct),
                category = TraitName(aspect?.RecipeTrait),
                fixedIngredients = aspect?.FixedIngredients?.Select(Name).ToList(),
                ingredientCategories = aspect?.VariableIngredients?.Select(TraitName).ToList(),
                idealTexture = Range(aspect?.IdealTextureRange),
                preparation = aspect?.GetPreparationType.ToString(),
            };
        }

        return new
        {
            cooking = sub != null,
            subState = sub,
            gameState = Modals.StateChain().LastOrDefault()?.DebugName,
            recipe,
            ingredientSelect = sub == "IngredientSelect" ? IngredientSelect() : null,
            prepAndCook = sub == "PrepAndCook" ? PrepAndCook() : null,
            result = sub == "CookingResult" ? Result() : null,
            lastMeals = CookJob.Instance?.Meals,
            autoInteractions = InputManager.Exists ? InputManager.Instance.Options.CookingInteractionsType : (int?)null,
            controlMode = InputManager.Exists ? InputManager.Instance.ControlMode.ToString() : null,
            job = CookJob.Instance?.Summary(),
            stations = request.Bool("stations", sub == null)
                ? Controllers().OrderBy(c => player.HasValue ? Vector3.Distance(player.Value, ApproachTransform(c).position) : 0f).Take(10).Select(c => DescribeController(c, player)).ToList()
                : null,
            kitchen = request.Bool("kitchen", false)
                ? Kitchen(manager?.CurrentCookingController ?? Controllers().OrderBy(c => player.HasValue ? Vector3.Distance(player.Value, ApproachTransform(c).position) : 0f).FirstOrDefault()
                          ?? throw new ApiException(409, "no cooking station is loaded"))
                : null,
        };
    }

    private static object IngredientSelect()
    {
        IngredientSelectUIScreen s = Screen<IngredientSelectUIScreen>();
        if (s == null)
        {
            return null;
        }

        return new
        {
            state = s.m_State.ToString(),
            currentSlot = s.m_CurrentIndex,
            slots = s.m_IngredientSelectUIItems?.Select((slot, i) => new
            {
                index = i,
                wants = slot.m_IngredientType != null ? Name(slot.m_IngredientType) : TraitName(slot.IngredientCategory),
                chosen = slot.SelectedIngredient != null ? Name(slot.SelectedIngredient.ItemType) : null,
                quality = Quality(slot.SelectedIngredient),
            }).ToList(),
            allChosen = s.AllIngredientsChosen(),
            confirmButton = s.m_ConfirmationButton != null && s.m_ConfirmationButton.isActiveAndEnabled,
            pickBlocked = CookingManager.Instance != null && CookingManager.Instance.IsIngredientPickBlocked(),
        };
    }

    private static object PrepAndCook()
    {
        if (!TryCurrent(out PrepAndCookUIScreen s, out CookingStation station, out CookingInteraction interaction) && s == null)
        {
            return null;
        }

        List<Item> ingredients = s.m_AllIngredients;
        RecipeSteps steps = s.RecipeSteps;
        return new
        {
            ingredient = s.m_CurrentIngredientIndex,
            ingredients = ingredients?.Select(i => Name(i.ItemType)).ToList(),
            validStations = s.m_ValidStationInteractions?.Select(t => t.ToString()).ToList(),
            stationSelectOpen = s.m_StationSelectUI != null && s.m_StationSelectUI.activeInHierarchy,
            seasoningOpen = s.m_SeasoningUIGrid != null && s.m_SeasoningUIGrid.gameObject.activeInHierarchy,
            station = station == null ? null : new
            {
                type = station.StationConfig != null ? station.StationConfig.CookingInteraction.ToString() : null,
                name = station.StationConfig != null ? Localized(station.StationConfig.DisplayNameKey) : station.name,
                state = station.m_CurrentStationState.ToString(),
                seasoningStation = station.StationConfig != null && station.StationConfig.SeasoningStation,
            },
            interaction = Playing(station) ? DescribeInteraction(interaction) : null,
            mealTexture = steps != null ? Texture(steps.TotalMealTextureValue()) : null,
            textureInTarget = steps?.TextureScoreIsInTargetRange(),
        };
    }

    private static object Result()
    {
        CookingManager m = CookingManager.Instance;
        CookingResultUIScreen s = Screen<CookingResultUIScreen>();
        if (m == null)
        {
            return null;
        }

        return new
        {
            meal = MealSummary(m),
            backpackButton = s != null && Modals.Clickable(s.m_BackpackStoreButton),
            pantryButton = s != null && Modals.Clickable(s.m_PantryStoreButton),
        };
    }

    internal static object MealSummary(CookingManager m)
    {
        Variation v = m.FinishedVariation;
        return new
        {
            meal = v.ItemType != null ? Name(v.ItemType) : null,
            quality = v.HasQuality ? v.Quality : (int?)null,
            flavour = v.Flavour.ToString(),
            metTextureTarget = m.FinishedMealMetTextureTarget,
            flavourCombo = m.FinishedMealAchievedFlavourCombo,
            bonusStarFlavour = m.BonusStarFlavour,
            bonusStarRecipe = m.BonusStarRecipe,
        };
    }

    // ---- simple steps ----

    /// <summary>POST /cooking/confirm: on the ingredient screen with every slot filled, press the confirmation (cook) button.</summary>
    public static object Confirm(HttpRequest request)
    {
        IngredientSelectUIScreen s = Screen<IngredientSelectUIScreen>() ?? throw new ApiException(409, "the ingredient screen is not open");
        return ConfirmIngredients(s);
    }

    internal static object ConfirmIngredients(IngredientSelectUIScreen s)
    {
        if (!s.AllIngredientsChosen())
        {
            throw new ApiException(409, "not every ingredient slot is filled");
        }

        Button button = s.m_ConfirmationButton;
        if (button == null || !button.isActiveAndEnabled)
        {
            s.ChangeConfirmationClick(); // the confirmation state shows the button
        }

        int listeners = button != null ? button.onClick.GetPersistentEventCount() : 0;
        if (button != null && button.isActiveAndEnabled)
        {
            EventSystem.current?.SetSelectedGameObject(button.gameObject);
        }

        string via;
        if (listeners > 0 && Modals.Clickable(button))
        {
            button.onClick.Invoke();
            via = "m_ConfirmationButton.onClick -> " + string.Join(", ", Enumerable.Range(0, listeners).Select(i => button.onClick.GetPersistentMethodName(i)));
        }
        else
        {
            s.ConfirmEndIngredientSelect();
            via = "IngredientSelectUIScreen.ConfirmEndIngredientSelect";
        }

        return new { confirmed = true, via };
    }

    /// <summary>POST /cooking/store {to: backpack|pantry}: on the result screen, store the meal.</summary>
    public static object Store(HttpRequest request)
    {
        CookingResultUIScreen s = Screen<CookingResultUIScreen>() ?? throw new ApiException(409, "the cooking result screen is not open");
        return StoreMeal(s, request.Str("to", "backpack"));
    }

    internal static object StoreMeal(CookingResultUIScreen s, string to)
    {
        bool pantry = to.Trim().StartsWith("pantry", StringComparison.OrdinalIgnoreCase);
        Button button = pantry ? s.m_PantryStoreButton : s.m_BackpackStoreButton;
        if (!Modals.Clickable(button))
        {
            throw new ApiException(409, $"the {(pantry ? "Pantry" : "Backpack")} button is not clickable" +
                                        (pantry && !Singleton<QuestManager>.Instance.IsFTUEComplete ? " (hidden until the first-time tutorial is complete)" : " (full, or the result is still animating)"));
        }

        EventSystem.current?.SetSelectedGameObject(button.gameObject);
        object meal = MealSummary(CookingManager.Instance);
        int listeners = button.onClick.GetPersistentEventCount();
        button.onClick.Invoke();
        return new
        {
            stored = pantry ? "pantry" : "backpack",
            meal,
            via = listeners > 0 ? "onClick -> " + string.Join(", ", Enumerable.Range(0, listeners).Select(i => button.onClick.GetPersistentMethodName(i))) : "onClick (no persistent listener)",
        };
    }

    /// <summary>POST /cooking/close: on the recipe screen, press Close (CookingUI/Close on the pad) and wait until cooking ends.</summary>
    public static IEnumerator Close(HttpRequest request, Action<HttpResponse> respond)
    {
        if (SubState() == null)
        {
            respond(HttpResponse.Json(new { closed = true, note = "not cooking" }));
            yield break;
        }

        if (SubState() != "RecipeSelect")
        {
            respond(HttpResponse.Error(409, $"close from the recipe screen; now in {SubState()}"));
            yield break;
        }

        VirtualGamepad.Instance.Tap("CookingUI/Close");
        float deadline = Time.realtimeSinceStartup + 5f;
        while (SubState() != null && Time.realtimeSinceStartup < deadline)
        {
            yield return null;
        }

        respond(HttpResponse.Json(new { closed = SubState() == null, gameState = Modals.StateChain().LastOrDefault()?.DebugName }));
    }
}

/// <summary>
/// Plays cooking: one minigame (<see cref="Play"/>) or a whole meal (<see cref="StartCook"/>, a job polled with
/// <see cref="Describe"/>). Also remembers the meals made (<see cref="CookingManager.MealMade"/>).
/// </summary>
internal sealed class CookJob : MonoBehaviour
{
    public static CookJob Instance { get; private set; }

    private const string Select = "CookingUI/Select";
    private const string ExitNow = "CookingUI/ExitStageNow";

    private readonly List<object> m_Meals = new();
    private CookingManager m_Hooked;

    private Coroutine m_Routine;

    public bool Running => m_Routine != null;
    private string m_Phase = "idle";
    private string m_Error;
    private float m_Start;
    private readonly List<object> m_Steps = new();
    private object m_Result;
    private HttpRequest m_Request;

    public IReadOnlyList<object> Meals => m_Meals;

    private void Awake() => Instance = this;

    private void Update()
    {
        CookingManager manager = CookingManager.Instance;
        if (manager != m_Hooked)
        {
            if (m_Hooked != null)
            {
                m_Hooked.MealMade -= OnMealMade;
            }

            m_Hooked = manager;
            if (manager != null)
            {
                manager.MealMade += OnMealMade;
            }
        }
    }

    private void OnMealMade(Variation meal, ItemType recipe, List<Item> ingredients, bool bonusFlavourStar, bool bonusIngredientStar)
    {
        m_Meals.Add(new
        {
            time = DateTime.Now.ToString("HH:mm:ss"),
            meal = Cooking.Name(meal.ItemType),
            quality = meal.HasQuality ? meal.Quality : (int?)null,
            flavour = meal.Flavour.ToString(),
            recipe = Cooking.Name(recipe),
            ingredients = ingredients?.Where(i => i != null).Select(i => Cooking.Name(i.ItemType)).ToList(),
            bonusFlavourStar,
            bonusIngredientStar,
            metTextureTarget = CookingManager.Instance != null && CookingManager.Instance.FinishedMealMetTextureTarget,
        });
        if (m_Meals.Count > 10)
        {
            m_Meals.RemoveAt(0);
        }
    }

    // ---- the minigame player ----

    internal sealed class PlayOptions
    {
        public float Timeout = 25f;
        public float TapInterval = 0.12f;
        public float StirDegreesPerSecond = 720f;
        public float ShakeInterval = 0.1f;
        public float? StopAt; // exit early (ExitStageNow) once progress reaches this
        public Dictionary<string, float> StopAtByStation = new(StringComparer.OrdinalIgnoreCase); // per station type (Chop, Fry...)

        public float? StopFor(string station) => station != null && StopAtByStation.TryGetValue(station, out float v) ? v : StopAt;
    }

    internal static PlayOptions Options(HttpRequest request, JObject json = null, float defaultTimeout = 25f, float maxTimeout = 25f)
    {
        JObject o = json ?? request?.Json ?? new JObject();
        float F(string key, float fallback) => o[key] != null && o[key].Type != JTokenType.Null ? o[key].ToObject<float>() : fallback;
        PlayOptions options = new PlayOptions
        {
            Timeout = Mathf.Clamp(F("timeout", defaultTimeout), 1f, maxTimeout),
            TapInterval = Mathf.Clamp(F("tapInterval", 0.12f), 0.03f, 1f),
            StirDegreesPerSecond = Mathf.Clamp(F("stirSpeed", 720f), 90f, 2000f),
            ShakeInterval = Mathf.Clamp(F("shakeInterval", 0.1f), 0.03f, 1f),
        };

        // stopAt: a progress (0..1) for every station, or {"Chop": 0.2, "Fry": 0.6} per station type
        JToken stop = o["stopAt"];
        if (stop is JObject map)
        {
            foreach (KeyValuePair<string, JToken> pair in map)
            {
                options.StopAtByStation[pair.Key] = Mathf.Clamp01(pair.Value.ToObject<float>());
            }
        }
        else if (stop != null && stop.Type != JTokenType.Null)
        {
            options.StopAt = Mathf.Clamp01(stop.ToObject<float>());
        }

        return options;
    }

    /// <summary>Which stick an action reads on the gamepad (StirGamepad is a Vector2 action).</summary>
    private static bool LeftStickFor(string action)
    {
        InputAction a = InputPress.Actions().FindAction(action, throwIfNotFound: false);
        return a == null || !a.bindings.Any(b => (b.effectivePath ?? "").IndexOf("rightStick", StringComparison.OrdinalIgnoreCase) >= 0);
    }

    /// <summary>Gets a tutorial out of the way (they open at the first meal and pause the game). Choices are left alone.</summary>
    private static float s_NextModalPress;

    internal static string ClearTutorial()
    {
        if (Time.realtimeSinceStartup < s_NextModalPress || !Blocked())
        {
            return null;
        }

        s_NextModalPress = Time.realtimeSinceStartup + 0.3f; // Modals.Scan takes ~0.3 s: never every frame
        Modals.Blocker top = Modals.Scan().FirstOrDefault();
        if (top == null || top.Choice)
        {
            return null;
        }

        if (top.Primary != null && Modals.Clickable(top.Primary))
        {
            string label = UiButtons.Label(top.Primary);
            top.Primary.onClick.Invoke();
            s_NextModalPress = Time.realtimeSinceStartup + 0.3f;
            return $"pressed '{label}' on {top.Kind}" + (top.Title != null ? $" '{top.Title}'" : "");
        }

        if (top.Primary == null && top.Press != null && (top.PressReady == null || top.PressReady()))
        {
            top.Press();
            s_NextModalPress = Time.realtimeSinceStartup + 0.3f;
            return $"performed {top.PressLabel} on {top.Kind}" + (top.Title != null ? $" '{top.Title}'" : "");
        }

        return null;
    }

    /// <summary>
    /// Cheap enough for every frame: tutorials and other modals push the Tutorial / ModalUI game states (and most pause the
    /// game). <see cref="Modals.Scan"/> is far too slow for a per-frame check: run every frame it drops the game to ~3 fps,
    /// which slows timers and makes every frame of a shake a reversal (the game then never updates the shake's progress).
    /// </summary>
    internal static bool Blocked() =>
        Time.timeScale == 0f || Modals.StateChain().Any(s => s.DebugName is "ModalUI" or "Tutorial" or "Reward");

    /// <summary>
    /// Plays the current station's minigame on the virtual gamepad until its preparation step completes, then reports.
    /// tap: taps CookingUI/Select; hold: holds it; stir: turns the StirGamepad stick in circles; shake: flicks that stick
    /// back and forth along the station's axis; instant (and timer-driven stations in Auto mode): waits.
    /// </summary>
    internal IEnumerator Play(PlayOptions options, Action<object> done)
    {
        VirtualGamepad pad = VirtualGamepad.Instance;
        float start = Time.realtimeSinceStartup;
        float deadline = start + options.Timeout;
        List<string> notes = new();

        // Wait for the station to start its action (stations wait 0.5 s after the pick; seasoning stations after the seasoning)
        PrepAndCookUIScreen screen = null;
        CookingStation station = null;
        CookingInteraction interaction = null;
        while (Time.realtimeSinceStartup < deadline)
        {
            string cleared = ClearTutorial();
            if (cleared != null)
            {
                notes.Add(cleared);
            }

            if (Cooking.TryCurrent(out screen, out station, out interaction) && Cooking.Playing(station) && interaction != null)
            {
                break;
            }

            // Nothing will start until a station (or a seasoning) is picked
            bool picking = screen != null && !screen.m_DelayActive &&
                           (screen.m_StationSelectUI != null && screen.m_StationSelectUI.activeInHierarchy ||
                            screen.m_SeasoningUIGrid != null && screen.m_SeasoningUIGrid.gameObject.activeInHierarchy);
            if (picking && Time.realtimeSinceStartup - start > 1.5f || Cooking.SubState() != "PrepAndCook")
            {
                break;
            }

            yield return null;
        }

        if (!Cooking.Playing(station) || interaction == null)
        {
            string waiting = Cooking.SubState() != "PrepAndCook" ? $"not preparing (sub-state {Cooking.SubState() ?? "none"})"
                : screen != null && screen.m_SeasoningUIGrid != null && screen.m_SeasoningUIGrid.gameObject.activeInHierarchy ? "the game waits for a seasoning pick (GET /grid?kind=seasoning)"
                : screen != null && screen.m_StationSelectUI != null && screen.m_StationSelectUI.activeInHierarchy ? "the game waits for a station pick (GET /grid?kind=station)"
                : $"no minigame started within {options.Timeout:0.#}s";
            done(new { played = false, error = waiting, subState = Cooking.SubState(), notes });
            yield break;
        }

        PreparationStep step = screen.m_CurrentPreparationStep;
        string kind = Cooking.Kind(interaction);
        string stationType = station.StationConfig != null ? station.StationConfig.CookingInteraction.ToString() : station.name;
        bool auto = false;
        try
        {
            auto = interaction.IsAutoProgressInteraction;
        }
        catch (Exception)
        {
            // no progression settings
        }

        bool left = LeftStickFor("CookingUI/StirGamepad");
        int presses = 0;
        float angle = 90f;
        float nextFlick = 0f;
        int flickSign = 1;
        int nextFlickFrame = 0;
        bool holding = false;
        float holdStart = 0f;
        float completeSeen = -1f;
        int holdAttempts = 0;
        bool exitPressed = false;
        float maxProgress = 0f;

        bool StepDone() => step != null ? step.StepComplete : !Cooking.Playing(station);
        float? stopAt = options.StopFor(stationType);

        try
        {
            while (!StepDone() && Cooking.SubState() == "PrepAndCook" && Time.realtimeSinceStartup < deadline)
            {
                if (Blocked())
                {
                    // A tutorial pauses the game: let go of everything and get it out of the way
                    string cleared = ClearTutorial();
                    if (cleared != null)
                    {
                        notes.Add(cleared);
                    }

                    yield return null;
                    continue;
                }

                float now = Time.realtimeSinceStartup;
                float progress = interaction.InteractionMealTexture?.Progress ?? 0f;
                maxProgress = Mathf.Max(maxProgress, progress);

                if (stopAt.HasValue && !exitPressed && progress >= stopAt.Value && interaction.CanExitManually && !interaction.Concluded)
                {
                    pad.CentreStick(left);
                    if (holding)
                    {
                        pad.ReleaseButton(Select);
                        holding = false;
                    }

                    pad.Tap(ExitNow);
                    exitPressed = true;
                    notes.Add($"pressed ExitStageNow at progress {progress:0.00}");
                }

                // Timer-driven stations (the frying pan; any station with the Auto setting) fill by themselves, but each
                // tap, circle or shake still takes time off the timer, so keep playing
                if (exitPressed || interaction.Concluded)
                {
                    yield return null;
                    continue;
                }

                switch (interaction)
                {
                    case CookingTapTapInteraction:
                        if (!pad.Busy(Select) && now >= nextFlick)
                        {
                            pad.Tap(Select);
                            presses++;
                            nextFlick = now + options.TapInterval;
                        }

                        break;

                    case CookingHoldInteraction hold:
                        if (!holding)
                        {
                            if (!pad.Busy(Select) && now >= nextFlick)
                            {
                                pad.HoldDown(Select);
                                holding = true;
                                holdStart = now;
                                holdAttempts++;
                                completeSeen = -1f;
                            }
                        }
                        else
                        {
                            // Release a moment after the game counts the hold complete; if the step does not end, hold
                            // again longer (past the sum of every stage, the release rule in OnSelectReleased)
                            if (hold.m_State == CookingHoldInteraction.State.Complete && completeSeen < 0f)
                            {
                                completeSeen = now;
                                notes.Add($"hold complete after {now - holdStart:0.00}s (attempt {holdAttempts})");
                            }

                            float longEnough = holdAttempts == 1 ? 0.3f : hold.m_HoldTimeRequired + 0.5f;
                            if (completeSeen >= 0f && now - completeSeen >= longEnough || now - holdStart > 12f)
                            {
                                pad.ReleaseButton(Select);
                                holding = false;
                                presses++;
                                nextFlick = now + 1.5f; // give the step time to end before holding again
                            }
                        }

                        break;

                    case CookingInteractionDrawCircle:
                        angle += Mathf.Min(options.StirDegreesPerSecond * Time.unscaledDeltaTime, 45f);
                        pad.SetStick(left, new Vector2(Mathf.Cos(angle * Mathf.Deg2Rad), Mathf.Sin(angle * Mathf.Deg2Rad)));
                        break;

                    case CookingInteractionShake shake:
                        // The game only updates a shake's progress on frames without a reversal, so stay on each side a few frames
                        if (now >= nextFlick && Time.frameCount >= nextFlickFrame)
                        {
                            nextFlickFrame = Time.frameCount + 3;
                            Vector2 axis = shake.m_Direction == CookingInteractionShake.Direction.LeftRight ? Vector2.right : Vector2.up;
                            pad.SetStick(left, axis * flickSign);
                            flickSign = -flickSign;
                            presses++;
                            nextFlick = now + options.ShakeInterval;
                        }

                        break;
                }

                yield return null;
            }
        }
        finally
        {
            pad.CentreStick(left);
            if (holding)
            {
                pad.ReleaseButton(Select);
            }
        }

        bool finished = StepDone();
        done(new
        {
            played = finished,
            error = finished ? null : Cooking.SubState() != "PrepAndCook" ? "left PrepAndCook" : $"timed out after {options.Timeout:0.#}s",
            station = stationType,
            kind,
            autoProgress = auto,
            presses,
            seconds = Json.R(Time.realtimeSinceStartup - start),
            progress = Json.R(maxProgress),
            counted = Cooking.DescribeInteraction(interaction) is { } described ? described.GetType().GetProperty("detail")?.GetValue(described) : null,
            exitedEarly = exitPressed,
            stepTexture = Cooking.Texture(step?.StepResult?.MealTextureModification),
            mealTexture = screen != null && screen.RecipeSteps != null ? Cooking.Texture(screen.RecipeSteps.TotalMealTextureValue()) : null,
            notes,
        });
    }

    /// <summary>POST /cooking/play: play the current minigame (waits for it to start), answering when its step completes.</summary>
    public IEnumerator PlayRoute(HttpRequest request, Action<HttpResponse> respond)
    {
        if (m_Routine != null)
        {
            respond(HttpResponse.Error(409, "a cook job is running (POST /cooking/cook/stop)"));
            yield break;
        }

        object result = null;
        yield return StartCoroutine(Play(Options(request), r => result = r));
        respond(HttpResponse.Json(result));
    }

    // ---- the whole meal ----

    public object StartCook(HttpRequest request)
    {
        if (m_Routine != null)
        {
            throw new ApiException(409, "a cook job is already running: GET /cooking/job, or POST /cooking/cook/stop");
        }

        if (!request.Has("recipe") && Cooking.SubState() is null or "RecipeSelect")
        {
            throw new ApiException(400, "give {recipe} (a meal or recipe name; GET /grid?kind=recipe lists the cards on the recipe screen)");
        }

        if (!PlayerManager.TryGetActivePlayer(out Player player) || player == null)
        {
            throw new ApiException(409, "no active player: load a world first");
        }

        m_Request = request;
        m_Steps.Clear();
        m_Result = null;
        m_Error = null;
        m_Phase = "starting";
        m_Start = Time.realtimeSinceStartup;
        m_Routine = StartCoroutine(Guarded(Cook(request)));
        return Describe();
    }

    public object Stop()
    {
        if (m_Routine != null)
        {
            StopCoroutine(m_Routine);
            m_Routine = null;
            VirtualGamepad.Instance.Reset();
            m_Phase = "stopped";
            Log("stopped by request");
        }

        return Describe();
    }

    public object Summary() => m_Phase == "idle" ? null : new { phase = m_Phase, running = m_Routine != null, error = m_Error };

    public object Describe() => new
    {
        phase = m_Phase,
        running = m_Routine != null,
        error = m_Error,
        seconds = m_Phase == "idle" ? (float?)null : Json.R(Time.realtimeSinceStartup - m_Start),
        steps = m_Steps.ToList(),
        result = m_Result,
        subState = Cooking.SubState(),
    };

    private void Log(object step)
    {
        m_Steps.Add(new { t = Json.R(Time.realtimeSinceStartup - m_Start), step });
        ControlPlugin.Log.LogInfo("cook: " + (step is string s ? s : Newtonsoft.Json.JsonConvert.SerializeObject(step)));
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

    /// <summary>Waits (clearing tutorials) until the condition holds; false on timeout.</summary>
    private IEnumerator WaitFor(Func<bool> condition, float seconds, Action<bool> done)
    {
        float deadline = Time.realtimeSinceStartup + seconds;
        while (!condition())
        {
            string cleared = ClearTutorial();
            if (cleared != null)
            {
                Log(cleared);
            }

            if (Time.realtimeSinceStartup >= deadline)
            {
                done(false);
                yield break;
            }

            yield return null;
        }

        done(true);
    }

    private static List<string> Names(JToken token) =>
        token == null || token.Type == JTokenType.Null ? new List<string>()
        : token.Type == JTokenType.Array ? token.Select(t => t.ToString()).ToList()
        : new List<string> { token.ToString() };

    private IEnumerator Cook(HttpRequest request)
    {
        string recipeName = request.Str("recipe");
        List<string> ingredients = Names(request.Json["ingredients"]);
        List<string> stations = Names(request.Json["stations"]);
        List<string> seasonings = Names(request.Json["seasoning"]);
        string store = request.Str("store", "backpack");
        bool close = request.Bool("close", true);
        PlayOptions play = Options(request, request.Json["play"] as JObject, defaultTimeout: 60f, maxTimeout: 180f);
        object lastTexture = null;
        object idealTexture = null;
        bool ok = false;

        // 1. To a station, unless already cooking
        if (Cooking.SubState() == null)
        {
            m_Phase = "walking to a station";
            Vector3 at = PlayerManager.TryGetActivePlayer(out Player player) ? player.transform.position : Vector3.zero;
            CookingController controller = Cooking.Controllers().OrderBy(c => Vector3.Distance(at, Cooking.ApproachTransform(c).position)).FirstOrDefault();
            if (controller == null)
            {
                Fail("no cooking station is loaded near the player (GET /cooking lists them; walk to a kitchen first)");
                yield break;
            }

            Transform target = Cooking.ApproachTransform(controller);
            string path = Json.Path(target);
            Log($"approaching the kitchen at '{path}' ({Vector3.Distance(at, target.position):0.0} m) and pressing Use");
            HttpRequest approach = new HttpRequest { Body = new JObject { ["object"] = path, ["interact"] = true }.ToString() };
            Approach.Instance.Start(approach);
            while (Approach.Instance.Running)
            {
                yield return null;
            }

            yield return WaitFor(() => Cooking.SubState() != null, 8f, r => ok = r);
            if (!ok)
            {
                Fail("the station did not open: " + Newtonsoft.Json.JsonConvert.SerializeObject(Approach.Instance.Describe()));
                yield break;
            }

            Log("cooking opened");
        }

        // 2. Recipe
        if (Cooking.SubState() is "RecipeSelect" or "Cooking")
        {
            m_Phase = "recipe";
            yield return WaitFor(() => Cooking.SubState() == "RecipeSelect" && Grids.Scan().Any(e => e.Kind == "recipe") && !Blocked(), 10f, r => ok = r);
            if (!ok)
            {
                Fail("the recipe screen did not show any recipe cards");
                yield break;
            }

            Grids.Entry card = null;
            RecipeSelectNavBar bar = Object.FindObjectsOfType<RecipeSelectNavBar>().FirstOrDefault(b => b.isActiveAndEnabled);
            int categories = bar != null && bar.m_DisplayTraits != null ? bar.m_DisplayTraits.Count : 1;
            for (int i = 0; i <= categories && card == null; i++)
            {
                card = Grids.Match(Grids.Scan().Where(e => e.Kind == "recipe").ToList(), recipeName, null).FirstOrDefault();
                if (card == null && bar != null && i < categories)
                {
                    bar.MoveNavRight();
                    yield return null;
                    yield return null;
                }
            }

            if (card == null)
            {
                Fail($"no recipe card matches '{recipeName}'");
                yield break;
            }

            if (!card.Pickable)
            {
                Fail($"recipe '{card.Name}' cannot be cooked now ({card.Note})");
                yield break;
            }

            Grids.Select(card);
            yield return null;
            card.PickAction();
            Log($"picked recipe '{card.Name}' ({card.Grid})");
            yield return WaitFor(() => Cooking.SubState() == "IngredientSelect", 5f, r => ok = r);
            if (!ok)
            {
                Fail("picking the recipe did not open the ingredient screen");
                yield break;
            }
        }

        // 3. Ingredients, one slot at a time: the grid shows what fits the current slot
        if (Cooking.SubState() == "IngredientSelect")
        {
            m_Phase = "ingredients";
            IngredientSelectUIScreen screen = null;
            yield return WaitFor(() => (screen = Cooking.Screen<IngredientSelectUIScreen>()) != null && !Blocked(), 5f, r => ok = r);
            if (!ok)
            {
                Fail("the ingredient screen did not open");
                yield break;
            }

            float deadline = Time.realtimeSinceStartup + 30f;
            while (screen != null && screen.m_State != IngredientSelectUIScreen.IngredientSelectState.Confirmation && Time.realtimeSinceStartup < deadline)
            {
                yield return WaitFor(() => !Blocked() && !CookingManager.Instance.IsIngredientPickBlocked(), 5f, r => ok = r);
                int slot = screen.m_CurrentIndex;
                yield return null; // the grid rebuilds for the slot the last pick moved to
                List<Grids.Entry> cells = Grids.Scan().Where(e => e.Kind == "item" && e.Screen == nameof(IngredientSelectUIScreen) && e.Pickable).ToList();
                if (cells.Count == 0)
                {
                    Fail($"nothing in the backpack or pantry fits ingredient slot {slot}");
                    yield break;
                }

                string wanted = slot < ingredients.Count ? ingredients[slot] : null;
                Grids.Entry cell = wanted != null
                    ? Grids.Match(cells, wanted, null).FirstOrDefault()
                    : cells.OrderByDescending(e => e.Quality ?? 0).First();
                if (cell == null)
                {
                    Fail($"no ingredient matching '{wanted}' fits slot {slot}; it takes: {string.Join(", ", cells.Select(c => $"{c.Name} ({c.Quality}*)"))}");
                    yield break;
                }

                Grids.Select(cell);
                yield return null;
                cell.PickAction();
                Log($"slot {slot}: picked '{cell.Name}' ({cell.Quality}*)" + (wanted == null ? ", the best quality offered" : ""));
                yield return null;
                yield return null;
                if (screen.m_IngredientSelectUIItems[slot].SelectedIngredient == null)
                {
                    Fail($"the pick did not fill slot {slot}");
                    yield break;
                }
            }

            if (screen == null || screen.m_State != IngredientSelectUIScreen.IngredientSelectState.Confirmation)
            {
                Fail("not every ingredient slot was filled");
                yield break;
            }

            yield return null;
            object confirmed = Cooking.ConfirmIngredients(screen);
            Log(confirmed);
            yield return WaitFor(() => Cooking.SubState() == "PrepAndCook", 5f, r => ok = r);
            if (!ok)
            {
                Fail("confirming the ingredients did not start preparation");
                yield break;
            }
        }

        // 4. Preparation: for each step pick a station (and a seasoning at a seasoning station), then play its minigame
        m_Phase = "preparing";
        float prepDeadline = Time.realtimeSinceStartup + 300f;
        int stationPicks = 0;
        float nextScan = 0f;
        while (Cooking.SubState() == "PrepAndCook" && Time.realtimeSinceStartup < prepDeadline)
        {
            string cleared = ClearTutorial();
            if (cleared != null)
            {
                Log(cleared);
                yield return null;
                continue;
            }

            if (Blocked())
            {
                yield return null;
                continue;
            }

            Cooking.TryCurrent(out PrepAndCookUIScreen screen, out CookingStation station, out CookingInteraction interaction);
            if (screen != null && screen.RecipeSteps != null)
            {
                lastTexture = Cooking.Texture(screen.RecipeSteps.TotalMealTextureValue());
                idealTexture ??= Cooking.Range(CookingManager.Instance.ActiveRecipe?.GetAspect<RecipeAspect>()?.IdealTextureRange);
            }

            if (Time.realtimeSinceStartup < nextScan)
            {
                yield return null;
                continue;
            }

            nextScan = Time.realtimeSinceStartup + 0.25f;
            List<Grids.Entry> cells = Grids.Scan();

            List<Grids.Entry> stationCells = cells.Where(e => e.Kind == "station" && e.Pickable).ToList();
            if (screen != null && !screen.m_DelayActive && screen.m_StationSelectUI != null && screen.m_StationSelectUI.activeInHierarchy && stationCells.Count > 0)
            {
                // Preference: the first of {stations} offered; else the game's default (the first one shown)
                Grids.Entry pick = stations.Select(s => Grids.Match(stationCells, s, null).FirstOrDefault()).FirstOrDefault(e => e != null) ?? stationCells[0];
                Grids.Select(pick);
                yield return null;
                pick.PickAction();
                stationPicks++;
                Log($"ingredient {screen.m_CurrentIngredientIndex + 1}/{screen.m_AllIngredients?.Count} '{Cooking.Name(screen.m_AllIngredients?[screen.m_CurrentIngredientIndex]?.ItemType)}': " +
                    $"station {pick.Id} (offered: {string.Join(", ", stationCells.Select(c => c.Id))})");
                yield return WaitFor(() => screen == null || !screen.m_StationSelectUI.activeInHierarchy, 3f, r => ok = r);
                continue;
            }

            List<Grids.Entry> seasoningCells = cells.Where(e => e.Kind == "seasoning" && e.Pickable).ToList();
            if (seasoningCells.Count > 0)
            {
                Grids.Entry pick = seasonings.Select(s => Grids.Match(seasoningCells, s, null).FirstOrDefault()).FirstOrDefault(e => e != null) ?? seasoningCells[0];
                Grids.Select(pick);
                yield return null;
                yield return null;
                PrepAndCookSeasoningUIGrid grid = screen != null ? screen.m_SeasoningUIGrid : null;
                if (grid != null && !grid.m_CanProceed)
                {
                    Log($"seasoning '{pick.Name}' would not change this ingredient; taking the first that can");
                    pick = seasoningCells[0];
                    Grids.Select(pick);
                    yield return null;
                    yield return null;
                }

                pick.PickAction();
                Log($"seasoning '{pick.Name}' (offered: {string.Join(", ", seasoningCells.Select(c => c.Name))})");
                yield return WaitFor(() => !Grids.Scan().Any(e => e.Kind == "seasoning"), 3f, r => ok = r);
                continue;
            }

            if (Cooking.Playing(station) && interaction != null)
            {
                object played = null;
                yield return StartCoroutine(Play(play, r => played = r));
                Log(played);
                continue;
            }

            yield return null;
        }

        if (Cooking.SubState() != "CookingResult")
        {
            Fail(Cooking.SubState() == "PrepAndCook" ? "preparation did not finish within 300 s" : $"preparation ended in {Cooking.SubState() ?? "no cooking state"}");
            yield break;
        }

        // 5. The result
        m_Phase = "result";
        CookingResultUIScreen result = null;
        yield return WaitFor(() => (result = Cooking.Screen<CookingResultUIScreen>()) != null && !Blocked() &&
                                   (Modals.Clickable(result.m_BackpackStoreButton) || Modals.Clickable(result.m_PantryStoreButton)), 15f, r => ok = r);
        if (!ok)
        {
            Fail("the result screen's store buttons did not become clickable");
            yield break;
        }

        object meal = Cooking.MealSummary(CookingManager.Instance);
        Log(new { cooked = meal });
        int inventoryVersion = InventoryWatch.Instance != null ? InventoryWatch.Instance.Version : 0;
        yield return null;
        object stored = Cooking.StoreMeal(result, store);
        Log(stored);

        // 6. Back to the recipe screen (or out: before the first-time tutorial is complete, storing ends cooking)
        m_Phase = "closing";
        yield return WaitFor(() => Cooking.SubState() is null or "RecipeSelect" or "CookingProficiency", 10f, r => ok = r);
        if (Cooking.SubState() == "CookingProficiency")
        {
            Log("the cooking proficiency screen opened; pressing Close");
            VirtualGamepad.Instance.Tap("CookingUI/Close");
            yield return WaitFor(() => Cooking.SubState() is null or "RecipeSelect", 5f, r => ok = r);
        }

        if (close && Cooking.SubState() == "RecipeSelect")
        {
            yield return WaitFor(() => !Blocked(), 10f, r => ok = r);
            yield return new WaitForSecondsRealtime(0.3f);
            VirtualGamepad.Instance.Tap("CookingUI/Close");
            yield return WaitFor(() => Cooking.SubState() == null, 5f, r => ok = r);
            Log(ok ? "closed the cooking screen" : "Close did not end cooking");
        }

        m_Result = new
        {
            meal,
            mealTexture = lastTexture,
            idealTexture,
            stored = store,
            stationPicks,
            inventoryChanged = InventoryWatch.Instance != null && InventoryWatch.Instance.Version != inventoryVersion,
            cookingOpen = Cooking.SubState() != null,
        };
        m_Phase = "done";
    }
}
