using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Eremite.Model;
using Eremite.Model.State;
using Eremite.Model.Meta;
using Eremite.Services.World;
using Eremite.View.UI;
using Eremite.View.HUD;
using RewardPickSlot = Eremite.View.Menu.Pick.RewardPickSlot;
using Eremite.View.Menu.Pick;
using Eremite.View.Popups;
using Eremite.WorldMap;
using Eremite.WorldMap.UI;
using UniRx;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// B-29: the embark screen (EmbarkScreen) as the player meets it after a click on a field: the difficulty picker (its
/// dropdown, EmbarkDifficultyPicker's rules), the caravans (CaravanPickPanel), the embark points and what they buy
/// (BuildingsPickScreen: goods and effects, each slot's own button), the town's name (TownNamePanel), the rewards for the
/// cycle's negative modifiers (ModifiersRewardsPopup, a CycleEffectsPickPopup) and the screen's Embark button with its
/// question about unspent points.
/// </summary>
internal static class Embark
{
    private static EmbarkScreen Screen(bool open = true)
    {
        _ = World.Services;
        EmbarkScreen screen = Object.FindObjectOfType<EmbarkScreen>() ?? throw new ApiException(409, "the world map has no embark screen");
        if (open && !screen.shown)
        {
            throw new ApiException(409, "the embark screen is not open: embark_open a field first");
        }

        return screen;
    }

    private static EmbarkBonusesState Bonuses => World.Meta.MetaStateService.EmbarkBonuses;

    /// <summary>A difficulty by its model name, display name or index.</summary>
    internal static DifficultyModel FindDifficulty(string key)
    {
        List<DifficultyModel> all = Words.Settings.difficulties.Where(d => d != null).ToList();
        return all.FirstOrDefault(d => string.Equals(d.Name, key, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(d => string.Equals(Words.Of(d.GetDisplayName), key, StringComparison.OrdinalIgnoreCase))
               ?? (int.TryParse(key, out int index) ? all.FirstOrDefault(d => d.index == index) : null)
               ?? all.FirstOrDefault(d => (Words.Of(d.GetDisplayName) ?? "").IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
               ?? throw new ApiException(404, $"no difficulty matches '{key}': {string.Join(", ", all.Where(d => d.canBePicked).OrderBy(d => d.index).Select(d => Words.Of(d.GetDisplayName)))}");
    }

    private static object Difficulties(EmbarkDifficultyPicker picker)
    {
        DifficultyModel picked = picker.GetPickedDifficulty();
        return picker.GetDifficulties().Select((d, i) => Json.NoNulls(new
        {
            option = i,
            difficulty = d.Name,
            displayName = Words.Of(d.GetDisplayName),
            shownAs = Words.Of(() => picker.GetDisplayNameFor(d)),
            d.index,
            canPick = picker.CanPickDifficulty(d),
            picked = d == picked ? true : (bool?)null,
            modifier = Words.Of(() => d.modifiers.Length == 0 ? null : d.modifiers.Last().shortDesc.Text),
            seasonalEffects = new { positive = d.positiveEffects, negative = d.negativeEffects },
            pointsPenalty = d.preparationPointsPenalty != 0 ? d.preparationPointsPenalty : (int?)null,
            rewardsMultiplier = Json.R(d.rewardsMultiplier),
        })).ToList();
    }

    private static object Caravan(CaravanPickSlot slot, int index, EmbarkCaravanState picked)
    {
        EmbarkCaravanState c = slot.state;
        int revealed = c.villagers.Distinct().Count();
        return Json.NoNulls(new
        {
            caravan = index,
            picked = c == picked ? true : (bool?)null,
            villagers = c.villagers.GroupBy(v => v).Select(g => new { race = g.Key, displayName = Words.Of(() => Words.Settings.GetRace(g.Key).displayName.Text), count = g.Count() }).ToList(),
            unknownRaces = Words.Settings.gameplayRaces > revealed ? Words.Settings.gameplayRaces - revealed : (int?)null,
            goods = c.embarkGoods.Select(g => Words.Good(g.name, g.amount)).ToList(),
            bonusGoods = c.bonusEmbarkGoods.Select(g => Words.Good(g.name, g.amount)).ToList(),
            effects = c.embarkEffects.Concat(c.bonusEmbarkEffects).Select(e => Words.Effect(Words.Settings.GetEffect(e))).ToList(),
        });
    }

    private static ButtonAdv ButtonOf(GoodPickSlot slot) => slot.button;

    private static ButtonAdv ButtonOf(RewardPickSlot slot) => slot.button;

    private static object Points(BuildingsPickScreen pick)
    {
        return new
        {
            basePoints = pick.GetBasePreparationPoints(),
            bonusPoints = pick.GetBonusPreparationPoints(),
            used = pick.CalculatePointsUsed(),
            baseLeft = pick.CalculateBasePointsLeft(),
            totalLeft = pick.CalculateTotalPointsLeft(),
            picks = pick.SumPickedAmount(),
            maxPicks = pick.maxInOffer,
        };
    }

    private static object Offer(BuildingsPickScreen pick)
    {
        bool Can(int cost) => pick.CanPickMore() && pick.CanAfford(cost);
        string Why(int cost) => !pick.CanPickMore() ? $"{pick.maxInOffer} picks at most" : !pick.CanAfford(cost) ? "not enough points" : null;
        return new
        {
            goods = Bonuses.goodsOptions.Select(g => Json.NoNulls(new { pick = g.name, displayName = Words.GoodName(g.name), g.amount, g.cost, canPick = Can(g.cost), why = Why(g.cost) })).ToList(),
            effects = Bonuses.effectsOptions.Select(e => Json.NoNulls(new { pick = e.name, e.cost, canPick = Can(e.cost), why = Why(e.cost), effect = Words.Effect(Words.Settings.GetEffect(e.name)) })).ToList(),
            picked = Bonuses.goodsPicked.Select(g => (object)new { pick = g.name, displayName = Words.GoodName(g.name), g.amount, g.cost })
                .Concat(Bonuses.rewardsPicked.Select(e => (object)new { pick = e.name, e.cost, effect = Words.Effect(Words.Settings.GetEffect(e.name)) }))
                .ToList(),
        };
    }

    private static string WhyNoEmbark(BuildingsPickScreen pick)
    {
        if (pick.confirmButton.CanInteract)
        {
            return null;
        }

        return World.Meta.TutorialService.IsActive() ? "the tutorial is running: its tooltips first (tutorial_status)"
            : pick.CalculateTotalPointsLeft() < 0 ? "more points spent than there are"
            : !pick.IsCaravanPicked() ? "no caravan picked"
            : "the Embark button is off";
    }

    private static object ModifierRewards()
    {
        int left = World.Meta.WorldStateService.Cycle.modifierRewardsToCollect;
        return left <= 0 ? null : new
        {
            toPick = left,
            options = Words.Settings.worldConfig.negativeModifiersRewards.Select(c => new
            {
                reward = c.Name,
                displayName = Words.Of(() => c.DisplayName),
                description = Words.Of(() => c.Description),
                positive = c.IsPositive,
            }).ToList(),
            note = "rewards for the negative modifiers of the cycle's settlements: pick each with modifier_reward_pick before embarking (the Embark button opens their popup)",
        };
    }

    /// <summary>GET /embark</summary>
    public static object Status(HttpRequest request = null)
    {
        EmbarkScreen screen = Screen();
        BuildingsPickScreen pick = screen.pickScreen;
        EmbarkDifficultyPicker picker = screen.difficultyPicker;
        EmbarkCaravanState picked = World.Services.WorldBlackboardService.PickedCaravan.Value;
        List<CaravanPickSlot> slots = screen.fieldPanel.caravans.slots.Where(s => s != null && s.gameObject.activeSelf && s.state != null).ToList();
        return Json.NoNulls(new
        {
            field = World.Describe(screen.field, World.Services.WorldMapService),
            embarking = screen.embarking ? true : (bool?)null,
            difficulties = Difficulties(picker),
            caravans = slots.Select((s, i) => Caravan(s, i, picked)).ToList(),
            points = Points(pick),
            offer = Offer(pick),
            town = new { name = screen.namePanel.isStatic ? Words.Key(screen.namePanel.current) : screen.namePanel.current, typed = !screen.namePanel.isStatic ? true : (bool?)null },
            modifierRewards = ModifierRewards(),
            canEmbark = pick.confirmButton.CanInteract,
            whyNot = WhyNoEmbark(pick),
            unspentQuestion = pick.HasUnspentPointsLeft() ? "points and options are left: Embark asks whether to embark anyway" : null,
            tutorial = World.Meta.TutorialService.IsActive() ? World.Meta.TutorialService.Phase.Value.ToString() : null,
        });
    }

    /// <summary>Opens the embark screen for a field as a click on it does (the map's OnPlayableFieldClicked), and waits for it to show.</summary>
    internal static IEnumerator Open(WorldField field, IWorldServices services, Action<string> failed)
    {
        EmbarkScreen screen = Screen(open: false);
        if (screen.shown && screen.field == field)
        {
            failed(null);
            yield break;
        }

        if (screen.shown)
        {
            failed("the embark screen is open on another field: embark_cancel first");
            yield break;
        }

        services.WorldBlackboardService.OnPlayableFieldClicked.OnNext(field);
        float deadline = Time.realtimeSinceStartup + 10f;
        while (!screen.shown && Time.realtimeSinceStartup < deadline)
        {
            yield return null;
        }

        if (!screen.shown)
        {
            failed("the embark screen did not open for that field");
            yield break;
        }

        // The screen fills its caravans and difficulty as it shows, then animates in
        float settle = Time.realtimeSinceStartup + 1.5f;
        while (Time.realtimeSinceStartup < settle)
        {
            yield return null;
        }

        failed(null);
    }

    /// <summary>The field asked for ({x, y, z}), or the nearest that can be picked ({biome} filters).</summary>
    internal static WorldField PickField(HttpRequest request, IWorldServices services)
    {
        IWorldMapService map = services.WorldMapService;
        if (request.Has("x") && request.Has("y") && request.Has("z"))
        {
            WorldField field = World.FieldAt(request, map);
            string why = World.WhyNotPickable(field, map);
            return why == null ? field : throw new ApiException(409, $"the field at {field.CubicPos} cannot be picked: {why}");
        }

        string biome = request.Str("biome");
        return map.FieldsMap.Values
                   .Where(f => f != null && map.CanBePicked(f))
                   .Where(f => biome == null || f.Biome.Name.IndexOf(biome, StringComparison.OrdinalIgnoreCase) >= 0
                                            || (Words.Of(() => f.Biome.displayName.Text) ?? "").IndexOf(biome, StringComparison.OrdinalIgnoreCase) >= 0)
                   .OrderBy(f => f.CubicPos.CubicDistanceTo(map.FindLastTown().field)).ThenBy(f => f.CubicPos.x).ThenBy(f => f.CubicPos.y)
                   .FirstOrDefault()
               ?? throw new ApiException(409, biome == null ? "no field can be picked" : $"no field of a biome like '{biome}' can be picked; see world_status");
    }

    /// <summary>POST /embark/open {x, y, z | biome}: the click on a field; returns the screen.</summary>
    public static IEnumerator OpenRoute(HttpRequest request, Action<HttpResponse> respond)
    {
        WorldField field;
        IWorldServices services;
        try
        {
            services = World.Services;
            field = PickField(request, services);
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        string failure = null;
        yield return Open(field, services, f => failure = f);
        if (failure != null)
        {
            respond(HttpResponse.Error(409, failure));
            yield break;
        }

        Respond(respond, () => Status());
    }

    private static void Respond(Action<HttpResponse> respond, Func<object> answer)
    {
        try
        {
            respond(HttpResponse.Json(answer()));
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogError(e);
            respond(HttpResponse.Error(500, e.Message));
        }
    }

    private static List<string> Names(HttpRequest request, string key)
    {
        if (request.Has(key) && request.Json[key] is Newtonsoft.Json.Linq.JArray array)
        {
            return array.Select(t => t.ToString()).ToList();
        }

        string one = request.Str(key);
        return one == null ? [] : one.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
    }

    private static bool Matches(string name, string displayName, string key) =>
        string.Equals(name, key, StringComparison.OrdinalIgnoreCase) || string.Equals(displayName, key, StringComparison.OrdinalIgnoreCase);

    private static bool Like(string name, string displayName, string key) =>
        name.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0 || (displayName ?? "").IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>Presses the slot's own button as a click does: refused as the game refuses it (the button off).</summary>
    private static void Press(ButtonAdv button, string what)
    {
        if (!button.CanInteract)
        {
            throw new ApiException(409, $"{what}: its button is off (picks or points used up)");
        }

        button.OnClick.OnNext(Unit.Default);
    }

    /// <summary>One offered or picked good or effect, by its model name or display name (exact first, then a part).</summary>
    private static void Toggle(BuildingsPickScreen pick, string key, bool on, List<string> done)
    {
        List<(string name, string display, ButtonAdv button)> slots = on
            ? pick.goodsOfferSlots.Where(s => s.gameObject.activeSelf && s.state != null).Select(s => (s.state.name, Words.GoodName(s.state.name), ButtonOf(s)))
                .Concat(pick.rewardOfferSlots.Where(s => s.gameObject.activeSelf && s.state != null).Select(s => (s.state.name, Words.Of(() => s.model.DisplayName), ButtonOf(s)))).ToList()
            : pick.goodsPickedSlots.Where(s => s.gameObject.activeSelf && s.state != null).Select(s => (s.state.name, Words.GoodName(s.state.name), ButtonOf(s)))
                .Concat(pick.rewardPickedSlots.Where(s => s.gameObject.activeSelf && s.state != null).Select(s => (s.state.name, Words.Of(() => s.model.DisplayName), ButtonOf(s)))).ToList();
        var match = slots.Where(s => Matches(s.name, s.display, key)).ToList();
        if (match.Count == 0)
        {
            match = slots.Where(s => Like(s.name, s.display, key)).ToList();
        }

        if (match.Count == 0)
        {
            throw new ApiException(404, $"nothing {(on ? "offered" : "picked")} matches '{key}': {string.Join(", ", slots.Select(s => s.display ?? s.name))}");
        }

        Press(match[0].button, (on ? "picking " : "unpicking ") + (match[0].display ?? match[0].name));
        done.Add((on ? "picked " : "unpicked ") + (match[0].display ?? match[0].name));
    }

    /// <summary>
    /// POST /embark/set {difficulty, caravan, pick, unpick, name, random_name}: the screen's own controls: the dropdown's value,
    /// a caravan slot's button, an offer slot's or a picked slot's button, the name field's submit, the dice.
    /// </summary>
    public static IEnumerator Set(HttpRequest request, Action<HttpResponse> respond)
    {
        List<string> done = [];
        try
        {
            Profiles.RequireTestProfile(request, "choosing a settlement's embark");
            EmbarkScreen screen = Screen();
            if (request.Str("difficulty") is string key)
            {
                EmbarkDifficultyPicker picker = screen.difficultyPicker;
                DifficultyModel wanted = FindDifficulty(key);
                int option = picker.GetDifficulties().IndexOf(wanted);
                if (option < 0)
                {
                    throw new ApiException(409, $"{Words.Of(wanted.GetDisplayName)} is not in this field's list (locked beyond the next one, or not pickable)");
                }

                if (!picker.CanPickDifficulty(wanted))
                {
                    throw new ApiException(409, $"{Words.Of(wanted.GetDisplayName)} cannot be picked here: {Words.Of(() => picker.GetDisplayNameFor(wanted))}");
                }

                picker.dropdown.value = option; // the dropdown's onValueChanged: DifficultyChanged, as a pick from its list
                done.Add("difficulty " + Words.Of(picker.GetPickedDifficulty().GetDisplayName));
            }

            if (request.Has("caravan"))
            {
                int index = request.Int("caravan", 0);
                List<CaravanPickSlot> slots = screen.fieldPanel.caravans.slots.Where(s => s != null && s.gameObject.activeSelf && s.state != null).ToList();
                if (index < 0 || index >= slots.Count)
                {
                    throw new ApiException(404, $"no caravan {index}: {slots.Count} on offer (0 to {slots.Count - 1})");
                }

                if (!slots[index].button.interactable)
                {
                    throw new ApiException(409, $"caravan {index} cannot be picked now");
                }

                slots[index].button.onClick.Invoke();
                done.Add("caravan " + index);
            }

            foreach (string name in Names(request, "unpick"))
            {
                Toggle(screen.pickScreen, name, on: false, done);
            }

            foreach (string name in Names(request, "pick"))
            {
                Toggle(screen.pickScreen, name, on: true, done);
            }

            if (request.Bool("random_name", false))
            {
                screen.namePanel.randomButton.onClick.Invoke();
                done.Add("a name drawn");
            }

            if (request.Str("name") is string town)
            {
                screen.namePanel.inputField.text = town;
                screen.namePanel.inputField.onEndEdit.Invoke(town);
                done.Add("named " + town);
            }
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, done.Count > 0 ? $"{e.Message} (done before it: {string.Join("; ", done)})" : e.Message));
            yield break;
        }

        yield return null; // the screen redraws its slots in the click's frame; a frame for the panels that listen
        Respond(respond, () => new { done, embark = Status() });
    }

    /// <summary>POST /embark/cancel: the screen's Cancel, its question (points spent) confirmed.</summary>
    public static IEnumerator Cancel(HttpRequest request, Action<HttpResponse> respond)
    {
        EmbarkScreen screen;
        try
        {
            screen = Screen();
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        bool asked = screen.pickScreen.AnyPointSpent();
        screen.cancelButton.onClick.Invoke();
        if (asked)
        {
            bool confirmed = false;
            yield return Session.Confirm(c => confirmed = c);
        }

        float deadline = Time.realtimeSinceStartup + 5f;
        while (screen.shown && Time.realtimeSinceStartup < deadline)
        {
            yield return null;
        }

        Respond(respond, () => new { closed = !screen.shown, askedAboutPoints = asked, ui = Ui.Status() });
    }

    /// <summary>
    /// POST /modifier_reward/pick {reward}: a reward for the cycle's negative modifiers, in its popup (ModifiersRewardsPopup's
    /// CycleEffectsPickPopup, requested as the Embark button requests it), through the slot's button.
    /// </summary>
    public static IEnumerator PickModifierReward(HttpRequest request, Action<HttpResponse> respond)
    {
        IWorldServices services;
        CycleEffectModel wanted;
        try
        {
            services = World.Services;
            Profiles.RequireTestProfile(request, "picking a modifier reward");
            if (World.Meta.WorldStateService.Cycle.modifierRewardsToCollect <= 0)
            {
                throw new ApiException(409, "no modifier reward to pick");
            }

            string key = request.Str("reward") ?? throw new ApiException(400, "give {reward}: one of embark_status's modifierRewards.options");
            CycleEffectModel[] options = Words.Settings.worldConfig.negativeModifiersRewards;
            wanted = options.FirstOrDefault(c => Matches(c.Name, Words.Of(() => c.DisplayName), key))
                     ?? options.FirstOrDefault(c => Like(c.Name, Words.Of(() => c.DisplayName), key))
                     ?? throw new ApiException(404, $"no reward matches '{key}': {string.Join(", ", options.Select(c => Words.Of(() => c.DisplayName) ?? c.Name))}");
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        CycleEffectsPickPopup popup = Ui.Shown<CycleEffectsPickPopup>().FirstOrDefault();
        if (popup == null)
        {
            services.WorldBlackboardService.ModifiersRewardsPopupRequested.OnNext(Unit.Default);
            float until = Time.realtimeSinceStartup + 5f;
            while ((popup = Ui.Shown<CycleEffectsPickPopup>().FirstOrDefault()) == null && Time.realtimeSinceStartup < until)
            {
                yield return null;
            }
        }

        if (popup == null)
        {
            respond(HttpResponse.Error(409, "the modifier rewards' popup did not open"));
            yield break;
        }

        for (int i = 0; i < 3; i++)
        {
            yield return null;
        }

        CycleEffectsPickSlot slot = popup.slots.FirstOrDefault(s => s != null && s.gameObject.activeInHierarchy && s.model == wanted);
        if (slot == null)
        {
            respond(HttpResponse.Error(409, $"{Words.Of(() => wanted.DisplayName)} is not among the popup's options"));
            yield break;
        }

        int before = World.Meta.WorldStateService.Cycle.modifierRewardsToCollect;
        slot.button.onClick.Invoke();
        for (int i = 0; i < 3; i++)
        {
            yield return null;
        }

        Respond(respond, () => new
        {
            picked = World.Meta.WorldStateService.Cycle.modifierRewardsToCollect < before,
            reward = Words.Of(() => wanted.DisplayName),
            left = World.Meta.WorldStateService.Cycle.modifierRewardsToCollect,
            ui = Ui.Status(),
        });
    }

    /// <summary>
    /// POST /world/embark: start a settlement as the player does: the field's click (unless its embark screen is open), then
    /// the screen's Embark button (BuildingsPickScreen.TryToConfirm), its question about unspent points confirmed. Refused
    /// as the button is off, and while modifier rewards wait to be picked (the button would open their popup).
    /// </summary>
    public static IEnumerator Start(HttpRequest request, Action<HttpResponse> respond)
    {
        WorldField field;
        IWorldServices services;
        EmbarkScreen screen;
        try
        {
            services = World.Services;
            Profiles.RequireTestProfile(request, "starting a settlement");
            screen = Screen(open: false);
            field = screen.shown && !request.Has("x") && request.Str("biome") == null ? screen.field : PickField(request, services);
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        string failure = null;
        yield return Open(field, services, f => failure = f);
        if (failure != null)
        {
            respond(HttpResponse.Error(409, failure));
            yield break;
        }

        if (request.Bool("preview", false))
        {
            Respond(respond, () => new { embarked = false, note = "the embark screen is open; embark_status reads it, world_embark without preview embarks", embark = Status() });
            yield break;
        }

        BuildingsPickScreen pick = screen.pickScreen;
        object refused = null;
        try
        {
            if (World.Meta.WorldStateService.Cycle.modifierRewardsToCollect > 0)
            {
                refused = new { embarked = false, why = "modifier rewards wait to be picked first (modifier_reward_pick)", modifierRewards = ModifierRewards() };
            }
            else if (!pick.confirmButton.CanInteract)
            {
                refused = new { embarked = false, why = WhyNoEmbark(pick) };
            }
        }
        catch (Exception e)
        {
            respond(HttpResponse.Error(500, e.Message));
            yield break;
        }

        if (refused != null)
        {
            respond(HttpResponse.Json(refused));
            yield break;
        }

        object chosen = null;
        try
        {
            chosen = new
            {
                field = World.Describe(field, services.WorldMapService),
                difficulty = Words.Difficulty(screen.GetPickedDifficulty()),
                caravan = screen.fieldPanel.caravans.slots.Where(s => s != null && s.gameObject.activeSelf && s.state != null).ToList().FindIndex(s => s.state == services.WorldBlackboardService.PickedCaravan.Value),
                points = Points(pick),
                picked = Bonuses.goodsPicked.Select(g => Words.GoodName(g.name) + " x" + g.amount).Concat(Bonuses.rewardsPicked.Select(e => Words.Of(() => Words.Settings.GetEffect(e.name).DisplayName) ?? e.name)).ToList(),
                town = screen.namePanel.isStatic ? Words.Key(screen.namePanel.current) : screen.namePanel.current,
            };
        }
        catch (Exception e)
        {
            ControlPlugin.Log.LogError(e);
        }

        bool unspent = pick.HasUnspentPointsLeft();
        pick.confirmButton.OnClick.OnNext(Unit.Default); // the Embark button's click
        bool answered = false;
        if (unspent)
        {
            yield return Session.Confirm(c => answered = c);
        }

        float deadline = Time.realtimeSinceStartup + 5f;
        while (!screen.embarking && Time.realtimeSinceStartup < deadline)
        {
            yield return null;
        }

        Respond(respond, () => new
        {
            embarked = screen.embarking,
            chosen,
            unspentPointsQuestion = unspent ? (answered ? "asked and confirmed" : "asked, but no question came") : null,
            note = screen.embarking ? "loading the settlement; poll /state for phase Game" : "the screen did not embark; ui_status says what is on screen",
        });
    }
}
