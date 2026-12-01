using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eremite;
using Eremite.Buildings;
using Eremite.Controller;
using Eremite.Model;
using Eremite.Services;
using Eremite.View.Popups.Recipes;
using System.Collections;
using Eremite.WorldMap;

namespace UnityMcp.Control;

/// <summary>
/// B-08: the game's data (Settings): buildings, goods, races, recipes, effects, difficulties and biomes, each in the game's
/// words, with whether the profile has it unlocked (MetaConditionsService) and whether this settlement has it.
/// Read anywhere the game's settings are loaded; the profile's and the settlement's parts are null where there is none.
/// </summary>
internal static class Data
{
    private static readonly Regex Tags = new("<[^>]*>", RegexOptions.Compiled);

    // An icon standing alone in brackets names a thing ("gifted woodworkers (<sprite name=woodworking>)"): kept as its name
    private static readonly Regex BracketedSprite = new(@"\(\s*<sprite name=""?([^"">]+)""?>\s*\)", RegexOptions.Compiled);

    private static Settings Settings => MainController.Instance?.Settings ?? throw new ApiException(409, $"the game's settings are not loaded yet (phase: {State.Phase()})");

    private static IMetaServices Meta => State.MetaReady ? MetaController.Instance.MetaServices : null;

    // ---- text ----

    /// <summary>A text as the player reads it, without the rich-text tags (sprites, colours); null if the game cannot make it here.</summary>
    private static string Text(Func<string> text)
    {
        try
        {
            string value = text();
            if (value == null || value.Contains("Missing key<"))
            {
                return null; // the game's placeholder for a text it has not got
            }

            value = BracketedSprite.Replace(value, "($1)");
            return Regex.Replace(Tags.Replace(value, ""), @"[ \t]{2,}", " ").Trim();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string Text(LocaText text) => text == null || text.IsNone() ? null : Text(() => text.Text);

    private static bool? Safe(Func<bool> check)
    {
        try
        {
            return check();
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---- finding a model by the agent's words ----

    /// <summary>
    /// The models the query names: its exact model name or display name (case aside), else every one whose name or display name
    /// contains it.
    /// </summary>
    private static List<T> Matching<T>(IEnumerable<T> models, string query, Func<T, string> displayName) where T : SO
    {
        List<T> all = models.Where(m => m != null).ToList();
        List<T> exact = all.Where(m => string.Equals(m.Name, query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count == 0)
        {
            exact = all.Where(m => string.Equals(Text(() => displayName(m)), query, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (exact.Count > 0)
        {
            return exact;
        }

        List<T> part = all.Where(m => m.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      (Text(() => displayName(m)) ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        if (part.Count > 0)
        {
            return part;
        }

        // Apostrophes and spaces vary between how an agent writes a name and the game's ("Small Herbalists Camp", "Small Herbalists' Camp")
        static string Bare(string s) => new((s ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        string bare = Bare(query);
        List<T> bareExact = all.Where(m => Bare(m.Name) == bare || Bare(Text(() => displayName(m))) == bare).ToList();
        return bareExact.Count > 0 ? bareExact : all.Where(m => Bare(m.Name).Contains(bare) || Bare(Text(() => displayName(m))).Contains(bare)).ToList();
    }

    /// <summary>The one model the query names; several or none is an error that lists what was meant.</summary>
    private static T One<T>(IEnumerable<T> models, string query, Func<T, string> displayName, string what) where T : SO
    {
        List<T> found = Matching(models, query, displayName);
        if (found.Count == 1)
        {
            return found[0];
        }

        if (found.Count == 0)
        {
            throw new ApiException(404, $"no {what} matches '{query}' (by model name or display name)");
        }

        // Several share the display name (a ruin, an inactive copy): prefer the one the player can have, then the build menu's
        List<T> active = found.Where(m => m is not IModel model || model.IsActive).ToList();
        if (active.Count == 1)
        {
            return active[0];
        }

        List<T> inMenu = active.Where(m => m is BuildingModel { isInShop: true }).ToList();
        if (inMenu.Count == 1)
        {
            return inMenu[0];
        }

        throw new ApiException(409, $"{found.Count} {what}s match '{query}': " +
                                    string.Join(", ", found.Take(25).Select(m => $"{m.Name} ({Text(() => displayName(m))})")) + (found.Count > 25 ? ", ..." : ""));
    }

    /// <summary>The building model a query names (exact model name, then display name preferring the active, build-menu one), for the act tools.</summary>
    internal static BuildingModel FindBuilding(string query) => One(Settings.Buildings, query, b => b.displayName.Text, "building");

    /// <summary>The good a query names, for the act tools.</summary>
    internal static GoodModel FindGood(string query) => One(Settings.Goods, query, g => g.displayName.Text, "good");

    // ---- shared shapes ----

    private static object Good(GoodRef g) => g?.good == null ? null : new { good = g.good.Name, displayName = Text(g.good.displayName), amount = g.amount };

    private static object Good(GoodModel g) => g == null ? null : new { good = g.Name, displayName = Text(g.displayName) };

    /// <summary>The recipes a building has by its model (what a new settlement starts it with).</summary>
    internal static RecipeModel[] BaseRecipes(BuildingModel model) => model switch
    {
        WorkshopModel m => m.recipes,
        BlightPostModel m => m.recipes,
        CampModel m => m.recipes,
        FarmModel m => m.recipes,
        GathererHutModel m => m.recipes,
        FishingHutModel m => m.recipes,
        MineModel m => m.recipes,
        CollectorModel m => m.recipes,
        RainCatcherModel m => m.recipes,
        InstitutionModel m => m.recipes,
        _ => Array.Empty<RecipeModel>(),
    } ?? Array.Empty<RecipeModel>();

    /// <summary>
    /// The recipes this settlement gives a building (RecipesService's table: the base ones plus any an effect added or took away),
    /// read without the service's own getter, which writes a missing building into the table.
    /// </summary>
    internal static List<RecipeModel> RecipesHere(IGameServices game, BuildingModel model)
    {
        if (game != null && game.StateService.Buildings.recipes.TryGetValue(model.Name, out List<string> names))
        {
            return names.Select(n => Settings.GetRecipe(n)).Where(r => r != null).ToList();
        }

        return BaseRecipes(model).ToList();
    }

    /// <summary>What a recipe makes and takes, in the game's words.</summary>
    private static object Recipe(RecipeModel recipe)
    {
        object produces = null;
        object inputs = null;
        object extra = null;
        object need = null;
        float? time = null;
        switch (recipe)
        {
            case WorkshopRecipeModel r:
                produces = Good(r.producedGood);
                inputs = r.requiredGoods?.Select(set => set.goods.Select(Good).ToList()).ToList(); // each slot: its alternatives
                time = r.productionTime;
                break;
            case CampRecipeModel r:
                produces = Good(r.refGood);
                time = r.productionTime;
                break;
            case GathererHutRecipeModel r:
                produces = Good(r.refGood);
                time = r.productionTime;
                break;
            case FishingHutRecipeModel r:
                produces = Good(r.refGood);
                time = r.productionTime;
                break;
            case FarmRecipeModel r:
                produces = Good(r.producedGood);
                time = r.plantingTime + r.harvestTime;
                extra = new { plantingTime = Json.R(r.plantingTime), harvestTime = Json.R(r.harvestTime) };
                break;
            case MineRecipeModel r:
                produces = Good(r.producedGood);
                time = r.productionTime;
                extra = r.extraProduction?.Select(e => new { good = e.good?.Name, displayName = Text(e.good?.displayName), e.amount, chance = Json.R(e.chance) }).ToList();
                break;
            case CollectorRecipeModel r:
                produces = Good(r.producedGood);
                time = r.productionTime;
                break;
            case RainCatcherRecipeModel r:
                produces = new { good = r.water?.good?.Name, displayName = Text(r.water?.displayName), r.amount };
                time = r.productionTime;
                break;
            case InstitutionRecipeModel r:
                need = r.servedNeed == null ? null : new { need = r.servedNeed.Name, displayName = Text(() => r.servedNeed.DisplayName) };
                inputs = r.requiredGoods == null ? null : new[] { r.requiredGoods.goods.Select(Good).ToList() };
                extra = new { goodConsumed = r.isGoodConsumed };
                break;
        }

        return new
        {
            recipe = recipe.Name,
            kind = recipe.GetType().Name.Replace("RecipeModel", ""),
            grade = recipe.grade?.Name,
            stars = recipe.grade?.level,
            produces,
            servesNeed = need,
            inputs,
            seconds = time.HasValue ? Json.R(time.Value) : (float?)null,
            extra,
        };
    }

    internal static string RecipeGood(RecipeModel recipe) => recipe switch
    {
        WorkshopRecipeModel r => r.producedGood?.good?.Name,
        CampRecipeModel r => r.refGood?.good?.Name,
        GathererHutRecipeModel r => r.refGood?.good?.Name,
        FishingHutRecipeModel r => r.refGood?.good?.Name,
        FarmRecipeModel r => r.producedGood?.good?.Name,
        MineRecipeModel r => r.producedGood?.good?.Name,
        CollectorRecipeModel r => r.producedGood?.good?.Name,
        RainCatcherRecipeModel r => r.water?.good?.Name,
        _ => null,
    };

    private static IEnumerable<GoodModel> RecipeIngredients(RecipeModel recipe) => recipe switch
    {
        WorkshopRecipeModel r => r.requiredGoods?.SelectMany(s => s.goods).Select(g => g.good) ?? [],
        InstitutionRecipeModel r => r.requiredGoods?.goods.Select(g => g.good) ?? [],
        _ => [],
    };

    private static bool ShownToPlayer(BuildingModel b) => b.isActive && Safe(b.HasAccessTo) != false;

    // ---- the profile's and the settlement's view of a building ----

    private static bool? UnlockedOnProfile(BuildingModel b) => Meta == null ? null : Safe(() => Meta.MetaConditionsService.IsUnlocked(b));

    private static bool? UnlockedHere(IGameServices game, BuildingModel b) => game == null ? null : game.GameContentService.IsUnlocked(b);

    private static int? Placed(IGameServices game, BuildingModel b) => game == null ? null : game.BuildingsService.GetBuildingAmount(b);

    // ---- buildings ----

    /// <summary>GET /data/buildings: every building the player can have (or {all}), or one in detail ({name}).</summary>
    public static object Buildings(HttpRequest request)
    {
        Settings settings = Settings;
        IGameServices game = State.Game;
        string name = request.Str("name");
        if (name != null)
        {
            return BuildingDetail(One(settings.Buildings, name, b => b.displayName.Text, "building"), game);
        }

        bool all = request.Bool("all", false);
        bool here = request.Bool("here", false);
        string category = request.Str("category");
        string type = request.Str("type");
        List<BuildingModel> list = settings.Buildings
            .Where(b => b != null && (all || (ShownToPlayer(b) && b.isInShop)))
            .Where(b => !here || UnlockedHere(game, b) == true)
            .Where(b => category == null || Contains(b.category?.Name, category) || Contains(Text(() => b.category.displayName.Text), category))
            .Where(b => type == null || string.Equals(b.Type.ToString(), type, StringComparison.OrdinalIgnoreCase))
            // Decorations are many and matter only for a hub's level: listed when asked for by type or category
            .Where(b => all || type != null || category != null || here || b.Type != BuildingType.Decoration)
            .OrderBy(b => b.category?.order ?? 999).ThenBy(b => b.Order)
            .ToList();

        // One compact row each (a list of ~150): costs and products as text, empty fields left out
        return new
        {
            count = list.Count,
            note = (all ? "every building model, the game's internal ones included" : "the build menu's buildings the game has (active, DLC owned), decorations only with {type: Decoration}") +
                   ". cost: the base cost (effects may change it); makes: what its recipes produce. unlockedOnProfile: the profile has it (MetaConditionsService); " +
                   "unlockedHere: this settlement's build menu offers it (essential, or its blueprint taken); placed: how many stand or are being built. " +
                   "data_buildings {name} for one in detail",
            inSettlement = game != null,
            buildings = list.Select(b => Row(
                ("name", b.Name),
                ("displayName", Text(b.displayName)),
                ("category", Text(() => b.category.displayName.Text)),
                ("type", b.Type.ToString()),
                ("size", $"{b.size.x}x{b.size.y}"),
                ("cost", Goods(b.requiredGoods)),
                ("workplaces", b.HasWorkplaces ? b.WorkplacesCount : null),
                ("makes", string.Join(", ", BaseRecipes(b).Select(RecipeGood).Where(g => g != null).Distinct().Select(g => Text(() => settings.GetGood(g).displayName.Text) ?? g))),
                ("unlockedOnProfile", UnlockedOnProfile(b)),
                ("unlockedHere", UnlockedHere(game, b)),
                ("placed", Placed(game, b))
            )).ToList(),
        };
    }

    /// <summary>Goods as one line of text: "10 Wood, 3 Parts".</summary>
    private static string Goods(IEnumerable<GoodRef> goods) =>
        goods == null ? null : string.Join(", ", goods.Where(g => g?.good != null).Select(g => $"{g.amount} {Text(g.good.displayName) ?? g.good.Name}"));

    /// <summary>A JSON object of the fields that have a value (null and empty text left out).</summary>
    private static Dictionary<string, object> Row(params (string key, object value)[] fields)
    {
        Dictionary<string, object> row = new();
        foreach ((string key, object value) in fields)
        {
            if (value != null && !(value is string s && s.Length == 0))
            {
                row[key] = value;
            }
        }

        return row;
    }

    private static bool Contains(string text, string part) => text != null && text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

    private static object BuildingDetail(BuildingModel b, IGameServices game)
    {
        List<RecipeModel> baseRecipes = BaseRecipes(b).ToList();
        List<RecipeModel> recipesHere = game != null ? RecipesHere(game, b) : null;
        bool recipesChanged = recipesHere != null && !recipesHere.Select(r => r.Name).SequenceEqual(baseRecipes.Select(r => r.Name));
        return new
        {
            name = b.Name,
            displayName = Text(b.displayName),
            description = Text(() => b.Description),
            category = Text(() => b.category.displayName.Text),
            type = b.Type.ToString(),
            active = b.isActive,
            inBuildMenu = b.isInShop,
            dlc = b.dlc.ToString(),
            dlcOwned = Safe(b.HasAccessTo),
            size = new[] { b.size.x, b.size.y },
            terrain = b.allowedTerrains?.Select(t => t.ToString()).ToList(),
            cost = b.requiredGoods?.Select(Good).ToList(),
            requiresConstruction = b.RequiresConstruction,
            maxAmount = b.maxAmount > 0 ? b.maxAmount : (int?)null,
            canRotate = b.canRotate,
            movable = b.movable,
            destroyable = b.destroyable,
            profession = Text(() => b.Profession.displayName.Text),
            workplaces = b.HasWorkplaces ? b.WorkplacesCount : (int?)null,
            tags = b.tags?.Where(t => t != null && t.visible).Select(t => new { tag = t.Name, displayName = Text(t.displayName), text = Text(t.tooltip) }).ToList(),
            recipes = baseRecipes.Select(Recipe).ToList(),
            recipesHere = recipesChanged ? recipesHere.Select(Recipe).ToList() : null,
            house = b is HouseModel h
                ? new
                {
                    places = h.housingPlaces,
                    races = h.housingRaces?.Select(r => Text(r.pluralName)).ToList(),
                    servesNeeds = h.servedNeeds?.Select(n => Text(() => n.DisplayName)).ToList(),
                }
                : null,
            storage = b switch
            {
                WorkshopModel w => w.maxStorage,
                CampModel c => c.maxStorage,
                GathererHutModel g => g.maxStorage,
                _ => (int?)null,
            },
            range = b switch
            {
                CampModel c => c.maxDistance,
                GathererHutModel g => g.maxDistance,
                _ => (float?)null,
            },
            unlockedOnProfile = UnlockedOnProfile(b),
            unlockLevel = Meta == null ? null : (int?)Meta.MetaConditionsService.GetUnlockLevel(b),
            essentialOnProfile = Meta == null ? null : Safe(() => Meta.MetaConditionsService.IsEssential(b)),
            unlockedHere = UnlockedHere(game, b),
            placed = Placed(game, b),
        };
    }

    // ---- goods ----

    /// <summary>GET /data/goods: every good (by category), or one in detail ({name}).</summary>
    public static object Goods(HttpRequest request)
    {
        Settings settings = Settings;
        IGameServices game = State.Game;
        string name = request.Str("name");
        if (name != null)
        {
            return GoodDetail(One(settings.Goods, name, g => g.displayName.Text, "good"), game);
        }

        bool all = request.Bool("all", false);
        string category = request.Str("category");
        List<GoodModel> list = settings.Goods
            .Where(g => g != null && (all || g.isActive))
            .Where(g => category == null || Contains(g.category?.Name, category) || Contains(Text(() => g.category.displayName.Text), category))
            .OrderBy(g => g.category?.order ?? 999).ThenBy(g => g.order)
            .ToList();
        return new
        {
            count = list.Count,
            inSettlement = game != null,
            note = "stored: in the settlement's main storage. sell / buy: the trader's base values",
            goods = list.Select(g => new
            {
                name = g.Name,
                displayName = Text(g.displayName),
                category = Text(() => g.category.displayName.Text),
                eatable = g.eatable ? true : (bool?)null,
                fuel = g.canBeBurned ? Json.R(g.burningTime) : (float?)null,
                sell = Json.R(g.tradingSellValue),
                buy = Json.R(g.tradingBuyValue),
                stored = game?.StorageService.Main.GetAmount(g.Name),
            }),
        };
    }

    private static object GoodDetail(GoodModel g, IGameServices game)
    {
        Settings settings = Settings;
        List<BuildingModel> buildings = settings.Buildings.Where(b => b != null && ShownToPlayer(b)).ToList();
        return new
        {
            name = g.Name,
            displayName = Text(g.displayName),
            description = Text(() => g.SimpleDescription),
            category = Text(() => g.category.displayName.Text),
            consoleId = g.consoleId,
            active = g.isActive,
            eatable = g.eatable,
            eatingFullness = g.eatable ? Json.R(g.eatingFullness) : (float?)null,
            fuel = g.canBeBurned,
            burningSeconds = g.canBeBurned ? Json.R(g.burningTime) : (float?)null,
            sell = Json.R(g.tradingSellValue),
            buy = Json.R(g.tradingBuyValue),
            tags = g.tags?.Where(t => t != null).Select(t => t.Name).ToList(),
            madeBy = buildings.Where(b => BaseRecipes(b).Any(r => RecipeGood(r) == g.Name))
                .Select(b => new { building = b.Name, displayName = Text(b.displayName), unlockedHere = UnlockedHere(game, b) }).ToList(),
            usedBy = buildings.Where(b => BaseRecipes(b).Any(r => RecipeIngredients(r).Contains(g)))
                .Select(b => new { building = b.Name, displayName = Text(b.displayName), unlockedHere = UnlockedHere(game, b) }).ToList(),
            needOf = settings.Races.Where(r => r != null && r.needs.Any(n => n != null && n.referenceGood == g)).Select(r => Text(r.pluralName)).ToList(),
            stored = game?.StorageService.Main.GetAmount(g.Name),
            harvestableHere = game == null ? null : Safe(() => game.BiomeService.CanBeHarvestedOnCurrentBiome(g)),
        };
    }

    // ---- races ----

    /// <summary>GET /data/races: each race's needs and specialities ({name} for one).</summary>
    public static object Races(HttpRequest request)
    {
        Settings settings = Settings;
        IGameServices game = State.Game;
        string name = request.Str("name");
        bool all = request.Bool("all", false);
        IEnumerable<RaceModel> races = name != null
            ? new[] { One(settings.Races, name, r => r.displayName.Text, "race") }
            : settings.Races.Where(r => r != null && (all || (r.isActive && Safe(() => Meta?.DLCsService.HasDLC(r.dlc) ?? true) != false))).OrderBy(r => r.order);
        List<BuildingModel> buildings = settings.Buildings.Where(b => b != null && ShownToPlayer(b)).ToList();

        // Who meets a need: houses that serve it, and service buildings with a recipe for it
        List<string> ServedBy(NeedModel need) => buildings
            .Where(b => (b is HouseModel h && h.servedNeeds != null && h.servedNeeds.Contains(need)) ||
                        (b is InstitutionModel i && i.recipes != null && i.recipes.Any(r => r.servedNeed == need)))
            .Select(b => Text(b.displayName)).Distinct().ToList();

        return new
        {
            inSettlement = game != null,
            note = "needs: what the race wants (a complex food is eaten, a service is used in a service building, housing in a house); specialities: " +
                   "the building tags it works better at, with the effect. revealedHere: the race is in this settlement; villagers: how many",
            races = races.Select(r => new
            {
                name = r.Name,
                displayName = Text(r.displayName),
                plural = Text(r.pluralName),
                description = name != null ? Text(r.description) : null,
                passive = Text(r.passiveEffectDesc),
                resilience = Text(r.resilienceLabel),
                initialResolve = Json.R(r.initialResolve),
                hungerTolerance = r.hungerTolerance,
                needs = r.needs?.Where(n => n != null && n.isVisible).OrderBy(n => n.order).Select(n => new
                {
                    need = n.Name,
                    displayName = Text(() => n.DisplayName),
                    category = Text(() => n.category.displayName.Text),
                    good = n.referenceGood != null ? Text(n.referenceGood.displayName) : null,
                    servedBy = ServedBy(n) is { Count: > 0 } s ? s : null,
                }).ToList(),
                specialities = r.characteristics?.Where(c => c?.tag != null).Select(c => new
                {
                    tag = c.tag.Name,
                    displayName = Text(c.tag.displayName),
                    effect = Text(() => c.effect != null ? c.effect.Description : c.globalEffect != null ? c.globalEffect.Description : null),
                }).ToList(),
                racialBuildings = r.racialBuildings?.Where(b => b != null).Select(b => Text(b.displayName)).ToList(),
                unlockedOnProfile = Meta == null ? null : Safe(() => Meta.MetaConditionsService.IsUnlocked(r)),
                revealedHere = game == null ? null : Safe(() => game.RacesService.IsRevealed(r)),
                villagers = game != null && game.VillagersService.Races.TryGetValue(r.Name, out var v) ? v.Count : (int?)null,
            }),
        };
    }

    // ---- recipes ----

    /// <summary>
    /// GET /data/recipes: the recipes that make a {good}, use an {ingredient}, or belong to a {building}, each with the buildings that have it;
    /// in a settlement also the workshops the game's recipes popup lists for that good.
    /// </summary>
    public static object Recipes(HttpRequest request)
    {
        Settings settings = Settings;
        IGameServices game = State.Game;
        string goodName = request.Str("good");
        string ingredientName = request.Str("ingredient");
        string buildingName = request.Str("building");
        if (goodName == null && ingredientName == null && buildingName == null)
        {
            throw new ApiException(400, "give {good} (what it makes), {ingredient} (what it uses) or {building}");
        }

        List<BuildingModel> buildings = settings.Buildings.Where(b => b != null && (request.Bool("all", false) || ShownToPlayer(b))).ToList();
        if (buildingName != null)
        {
            BuildingModel b = One(settings.Buildings, buildingName, x => x.displayName.Text, "building");
            List<RecipeModel> baseRecipes = BaseRecipes(b).ToList();
            List<RecipeModel> here = game != null ? RecipesHere(game, b) : null;
            return new
            {
                building = b.Name,
                displayName = Text(b.displayName),
                recipes = baseRecipes.Select(Recipe).ToList(),
                recipesHere = here?.Select(Recipe).ToList(),
                unlockedOnProfile = UnlockedOnProfile(b),
                unlockedHere = UnlockedHere(game, b),
                placed = Placed(game, b),
            };
        }

        GoodModel good = goodName != null ? One(settings.Goods, goodName, g => g.displayName.Text, "good") : null;
        GoodModel ingredient = ingredientName != null ? One(settings.Goods, ingredientName, g => g.displayName.Text, "good") : null;
        bool Wanted(RecipeModel r) => (good == null || RecipeGood(r) == good.Name) && (ingredient == null || RecipeIngredients(r).Contains(ingredient));

        // Every recipe the buildings have (by model, or as this settlement changed them), with the buildings that have it
        Dictionary<RecipeModel, List<BuildingModel>> byRecipe = new();
        foreach (BuildingModel b in buildings)
        {
            foreach (RecipeModel r in (game != null ? RecipesHere(game, b) : BaseRecipes(b).ToList()).Where(r => r != null && Wanted(r)))
            {
                if (!byRecipe.TryGetValue(r, out List<BuildingModel> list))
                {
                    byRecipe[r] = list = new List<BuildingModel>();
                }

                list.Add(b);
            }
        }

        return new
        {
            good = good == null ? null : Good(good),
            ingredient = ingredient == null ? null : Good(ingredient),
            inSettlement = game != null,
            note = "each recipe with the buildings that have it" + (game != null ? " in this settlement (effects can add or remove recipes)" : "") +
                   ". inputs: one list per ingredient slot, each slot's alternatives. stars: the recipe's grade (0 to 3), seconds: its base time",
            recipes = byRecipe.OrderByDescending(p => p.Key.grade?.level ?? 0).Select(p => new
            {
                recipe = Recipe(p.Key),
                buildings = p.Value.Select(b => new
                {
                    building = b.Name,
                    displayName = Text(b.displayName),
                    unlockedOnProfile = UnlockedOnProfile(b),
                    unlockedHere = UnlockedHere(game, b),
                    placed = Placed(game, b),
                }).ToList(),
            }).ToList(),
            recipesPopup = game != null ? RecipesPopup(game, good, ingredient) : null,
        };
    }

    /// <summary>
    /// The workshops the game's recipes popup (RecipesSearchBar) lists for a good: those standing, with their own recipes, then the
    /// unlocked ones not built, with the settlement's recipes for them. The popup lists workshops and blight posts only.
    /// </summary>
    private static object RecipesPopup(IGameServices game, GoodModel good, GoodModel ingredient)
    {
        Settings settings = Settings;
        bool Wanted(WorkshopRecipeModel r) => r != null && (good == null || r.producedGood.good == good) &&
                                              (ingredient == null || r.requiredGoods.Any(set => set.goods.Any(g => g.good == ingredient)));

        HashSet<BuildingModel> standing = new();
        List<object> rows = new();
        IEnumerable<IWorkshop> workshops = game.BuildingsService.Workshops.Values.Cast<IWorkshop>().Concat(game.BuildingsService.BlightPosts.Values);
        foreach (IWorkshop workshop in workshops)
        {
            standing.Add(workshop.BaseModel);
            foreach (WorkshopRecipeState state in workshop.Recipes)
            {
                WorkshopRecipeModel recipe = settings.GetWorkshopRecipe(state.model);
                if (Wanted(recipe))
                {
                    rows.Add(new { building = workshop.BaseModel.Name, displayName = Text(workshop.BaseModel.displayName), id = workshop.Base.Id, recipe = recipe.Name, stars = recipe.grade?.level, on = state.active, limit = state.limit });
                }
            }
        }

        foreach (BuildingModel model in settings.workshops.Cast<BuildingModel>().Concat(settings.blightPosts))
        {
            if (standing.Contains(model) || Safe(model.HasAccessTo) == false || !game.GameContentService.IsUnlocked(model))
            {
                continue;
            }

            foreach (RecipeModel recipe in RecipesHere(game, model))
            {
                if (recipe is WorkshopRecipeModel r && Wanted(r))
                {
                    rows.Add(new { building = model.Name, displayName = Text(model.displayName), id = (int?)null, recipe = r.Name, stars = r.grade?.level, on = (bool?)null, limit = (int?)null });
                }
            }
        }

        return rows;
    }

    /// <summary>
    /// POST /data/recipes/popup: open the game's recipes popup searched for a {good}, as a click on the good's slot in the HUD does
    /// (GoodsHUDSlot); then lists the workshops its rows name. Without a good, the popup as the HUD's recipes button opens it.
    /// </summary>
    public static IEnumerator OpenRecipesPopup(HttpRequest request, Action<HttpResponse> respond)
    {
        HttpResponse error = null;
        GoodModel good = null;
        try
        {
            IGameServices game = State.RequireGame();
            string name = request.Str("good");
            good = name != null ? One(Settings.Goods, name, g => g.displayName.Text, "good") : null;
            game.GameBlackboardService.RecipesPopupRequested.OnNext(new RecipesPopupRequest(good, playShowAnim: false));
        }
        catch (ApiException e)
        {
            error = HttpResponse.Error(e.Status, e.Message);
        }

        if (error != null)
        {
            respond(error);
            yield break;
        }

        // The popup builds its rows when shown; give it a few frames
        for (int i = 0; i < 5; i++)
        {
            yield return null;
        }

        // What the popup shows: each good's row (expanded when the search found one) and its workshops, standing (with their #)
        // and not yet built (previews), as the player reads them
        RecipesPopup popup = UnityEngine.Object.FindObjectOfType<RecipesPopup>();
        object rows = popup == null
            ? null
            : popup.GetComponentsInChildren<GlobalRecipeSlot>(false).Select(s => new
            {
                good = Text(() => s.nameText.text),
                amount = Text(() => s.amountText.text),
                workshops = s.GetComponentsInChildren<RecipesPopupWorkshopSlot>(false).Select(w => Text(() => w.buildingNameText.text))
                    .Concat(s.GetComponentsInChildren<RecipesPopupWorkshopPreviewSlot>(false).Select(w => Text(() => w.buildingNameText.text) + " (not built)"))
                    .ToList(),
            }).ToList();
        respond(HttpResponse.Json(new
        {
            opened = popup != null && popup.IsShown(),
            good = good == null ? null : Good(good),
            rows,
            note = "the popup's rows as shown: a good, its amount stored, its workshops (a row lists them once expanded); close it with popup_close",
        }));
    }

    // ---- effects ----

    /// <summary>GET /data/effect: an effect (perk, cornerstone, modifier, ...) by name or display name; a list when several match.</summary>
    public static object Effect(HttpRequest request)
    {
        Settings settings = Settings;
        IGameServices game = State.Game;
        string name = request.Str("name") ?? throw new ApiException(400, "give {name}: an effect's model name, display name, or part of one");
        List<EffectModel> found = Matching(settings.effects, name, e => e.DisplayName);
        if (found.Count == 0)
        {
            throw new ApiException(404, $"no effect matches '{name}' (by model name or display name)");
        }

        if (found.Count > 1)
        {
            int limit = Math.Max(1, request.Int("limit", 40));
            return new
            {
                count = found.Count,
                note = "several match: ask again with one's name",
                effects = found.Take(limit).Select(e => new { name = e.Name, displayName = Text(() => e.DisplayName), kind = e.GetType().Name.Replace("EffectModel", "").Replace("Model", "") }),
            };
        }

        EffectModel effect = found[0];
        return new
        {
            name = effect.Name,
            displayName = Text(() => effect.DisplayName),
            description = Text(() => effect.Description),
            kind = effect.GetType().Name,
            positive = Safe(() => effect.IsPositive),
            rarity = effect.rarity.ToString(),
            label = Text(() => effect.label.displayName.Text),
            amount = Text(effect.GetAmountText),
            perk = effect.IsPerk,
            dlc = effect.dlc.ToString(),
            unlockedOnProfile = Meta == null ? null : Safe(() => Meta.MetaConditionsService.IsUnlocked(effect)),
            perkHere = game != null && effect.IsPerk ? Safe(() => game.PerksService.HasPerk(effect)) : null,
        };
    }

    // ---- difficulties ----

    /// <summary>GET /data/difficulties: each difficulty, the modifiers it adds over the one below (all of them with {name}), unlocked, and this settlement's.</summary>
    public static object Difficulties(HttpRequest request)
    {
        Settings settings = Settings;
        IGameServices game = State.Game;
        string name = request.Str("name");
        DifficultyModel current = game?.BiomeService.Difficulty;
        List<DifficultyModel> list = settings.difficulties.Where(d => d != null).OrderBy(d => d.index).ToList();
        if (name != null)
        {
            list = [One(list, name, d => d.GetRawDisplayName(), "difficulty")];
        }

        object Modifier(AscensionModifierModel m) => new
        {
            modifier = m.Name,
            text = Text(m.shortDesc),
            effect = m.effect?.Name,
            displayName = Text(() => m.effect.DisplayName),
            description = Text(() => m.effect.Description),
        };

        return new
        {
            inSettlement = game != null,
            current = current?.Name,
            highestWon = Meta?.MetaStateService.Stats.highestWonDifficulty,
            note = "a difficulty's modifiers include every lower one's: 'adds' lists the new ones ({name} lists all). positive / negative: forest mysteries per season; " +
                   "embarkPointsPenalty: fewer points to spend on the embark screen",
            difficulties = list.Select((d, i) =>
            {
                AscensionModifierModel[] shown = (d.modifiers ?? []).Where(m => m != null && m.isShown).ToArray();
                DifficultyModel below = name == null && i > 0 ? list[i - 1] : null;
                HashSet<AscensionModifierModel> before = below != null ? new HashSet<AscensionModifierModel>(below.modifiers ?? []) : null;
                return new
                {
                    name = d.Name,
                    index = d.index,
                    displayName = Text(d.GetRawDisplayName),
                    description = Text(d.GetDescription),
                    canBePicked = d.canBePicked,
                    unlockedOnProfile = Meta == null ? null : Safe(() => Meta.MetaConditionsService.IsUnlocked(d)),
                    current = d == current ? true : (bool?)null,
                    positive = d.positiveEffects,
                    negative = d.negativeEffects,
                    embarkPointsPenalty = d.preparationPointsPenalty,
                    blightFootprintRate = Json.R(d.blightFootprintRate),
                    blightCorruptionRate = Json.R(d.blightCorruptionRate),
                    rewardsMultiplier = Json.R(d.rewardsMultiplier),
                    expMultiplier = Json.R(d.expMultiplier),
                    scoreMultiplier = Json.R(d.scoreMultiplier),
                    modifierCount = shown.Length,
                    modifiers = name != null ? shown.Select(Modifier).ToList() : null,
                    adds = name == null ? shown.Where(m => before == null || !before.Contains(m)).Select(Modifier).ToList() : null,
                };
            }).ToList(),
        };
    }

    // ---- biomes ----

    /// <summary>GET /data/biomes: each biome the game has, with its seasons, effects, trees and deposits; {name} for one with its descriptions.</summary>
    public static object Biomes(HttpRequest request)
    {
        Settings settings = Settings;
        IGameServices game = State.Game;
        string name = request.Str("name");
        bool all = request.Bool("all", false);
        BiomeModel current = game?.BiomeService.CurrentBiome;
        IEnumerable<BiomeModel> biomes = name != null
            ? new[] { One(settings.biomes, name, b => b.displayName.Text, "biome") }
            : settings.biomes.Where(b => b != null && (all || b.canBePicked || b.isTutorialBiome || b == current));

        return new
        {
            inSettlement = game != null,
            current = current?.Name,
            note = "seasons: seconds of drizzle, clearance and storm; effects: the biome's own, always on there; trees and deposits: goods its map and glades can give",
            biomes = biomes.Select(b => new
            {
                name = b.Name,
                displayName = Text(b.displayName),
                description = name != null ? Text(b.description) : null,
                soil = Text(b.soilGrade),
                size = Text(b.size),
                canBePicked = b.canBePicked,
                tutorial = b.isTutorialBiome ? true : (bool?)null,
                dlc = b.dlc.ToString(),
                dlcOwned = Safe(b.HasAccessTo),
                current = b == current ? true : (bool?)null,
                seasons = b.seasons == null ? null : new { drizzle = Json.R(b.seasons.DrizzleTime), clearance = Json.R(b.seasons.ClearanceTime), storm = Json.R(b.seasons.StormTime) },
                effects = b.effects?.Where(e => e != null).Select(e => new { effect = e.Name, displayName = Text(() => e.DisplayName), description = name != null ? Text(() => e.Description) : null }).ToList(),
                trees = Safe(() => b.GetTreesGoods() != null) == true ? b.GetTreesGoods().Select(g => Text(g.displayName)).ToList() : null,
                deposits = Safe(() => b.GetDepositsGoods() != null) == true ? b.GetDepositsGoods().Select(g => Text(g.displayName)).ToList() : null,
                wantedGoods = b.wantedGoods?.Where(g => g != null).Select(g => Text(g.displayName)).ToList(),
                initialGoods = name != null ? b.initialGoods?.Select(Good).ToList() : null,
            }),
        };
    }
}
