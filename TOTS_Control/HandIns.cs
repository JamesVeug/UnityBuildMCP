using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Articy.Tots;
using Articy.Tots.Features;
using Articy.Unity;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using TotS;
using TotS.BuySell;
using TotS.BuySell.UI;
using TotS.Character.NPCCharacter;
using TotS.Cooking;
using TotS.Data;
using TotS.Inventory;
using TotS.Items;
using TotS.Quests;
using TotS.Speech;
using TotS.UI;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// Items handed over inside a dialogue. The dialogue screen (<see cref="DialogueUIScreen"/>) switches from its line
/// panel to one of three screens, and the game state stays <c>Dialogue</c>:
/// <list type="bullet">
/// <item><b>Cost choice</b> (mode <c>Gifting</c>, <see cref="GiftUIScreen"/> with a <see cref="CostSelectionUI"/>): a
/// quest asks for items (a meal, a seasonal item, anything with a trait). Each pick from the backpack grid fills one
/// requirement and leaves the backpack at once; Confirm (<see cref="GiftUIScreen.ConfirmGift"/>) gives them. Cancel returns
/// them and follows the cancel branch; a quest with <see cref="QuestRestartDialogueOnCostGiftingCancel"/> then restarts
/// the conversation.</item>
/// <item><b>Trading</b> (mode <c>Trading</c>, <see cref="TradingPanel"/>): a list of trades (<see cref="TradingRewardUIItem"/>);
/// picking one opens the same cost selection for its cost items; Confirm (<see cref="TradingPanel.ConfirmTrade"/>) awards
/// the trade's reward.</item>
/// <item><b>Gifting</b> (mode <c>Gifting</c>, the older <see cref="GiftingPanel"/>): pick one backpack item
/// (<see cref="GiftingPanel.SelectItem"/>) and confirm (<see cref="GiftingPanel.ConfirmGifting"/>). The screen's mode switch
/// never shows this panel in this build; it is handled in case a dialogue still opens it.</item>
/// </list>
/// Cells are picked as the game's own grids pick them (EventSystem select, then the cell's pick method), and buttons are
/// pressed through their onClick.
/// </summary>
[HarmonyPatch]
internal static class HandIns
{
    // ---------------------------------------------------------------- reads

    internal static DialogueUIScreen Screen() =>
        Singleton<DialogueManager>.TryGetInstance(out DialogueManager manager) && manager != null && manager.m_DialogueUIScreen != null &&
        manager.m_DialogueUIScreen.isActiveAndEnabled
            ? manager.m_DialogueUIScreen
            : null;

    private static bool Active(Behaviour b) => b != null && b.isActiveAndEnabled;

    private static string TraitName(Trait t) => t == null ? null : Quests.Localize(t.DisplayNameKey) is { Length: > 0 } s && s != t.DisplayNameKey ? s : t.EditorName;

    /// <summary>The open hand-in screen: costChoice, tradeSelect, tradeCost or gifting; null when none.</summary>
    internal static string Kind(DialogueUIScreen screen)
    {
        if (screen == null)
        {
            return null;
        }

        switch (screen.CurrentMode)
        {
            case DialogueUIScreen.Mode.Gifting:
                if (Active(screen.m_CostChoicePanel))
                {
                    return "costChoice";
                }

                return Active(screen.m_GiftingPanel) ? "gifting" : "costChoice";
            case DialogueUIScreen.Mode.Trading:
                return screen.m_TradingPanel != null && screen.m_TradingPanel.m_TradingState == TradingPanel.TradingState.CostSelect ? "tradeCost" : "tradeSelect";
            default:
                return null;
        }
    }

    private static List<Grids.Entry> Cells(Component grid) =>
        grid == null ? new List<Grids.Entry>() : Grids.Scan().Where(e => e.Kind == "item" && e.Cell.transform.IsChildOf(grid.transform)).ToList();

    private static object Cell(Grids.Entry e) => new { item = e.Name, id = e.Id, count = e.Count, quality = e.Quality, pickable = e.Pickable };

    private static int Picked(CostSelectionUI ui) => ui?.m_RequirementPanel?.m_CostItems?.Count(c => c != null && c.SelectedCostItem != null) ?? 0;

    private static int Wanted(CostSelectionUI ui) => ui?.m_RequirementPanel?.m_CostItems?.Count ?? 0;

    private static object Requirement(CostRequirementUIItem c) => new
    {
        item = c.CostItem != null ? Grids.ItemName(c.CostItem) : null,
        category = c.CostTrait != null ? TraitName(c.CostTrait) : null,
        minQuality = c.MinQuality > 1 ? c.MinQuality : (int?)null,
        flavour = c.FlavourRequired != FlavourProfile.FlavourType.None ? c.FlavourRequired.ToString() : null,
        given = c.SelectedCostItem != null ? Inventories.ItemName(c.SelectedCostItem) : null,
    };

    /// <summary>What a cost selection asks for and offers (the quest cost hand-in and a trade's cost both use it).</summary>
    private static object CostSelection(CostSelectionUI ui)
    {
        if (ui == null)
        {
            return null;
        }

        QuestCostsDatabase.QuestCostsDatabaseEntry entry = ui.m_CostDataEntry;
        List<Grids.Entry> cells = Cells(ui.m_BackpackGrid);
        return new
        {
            wants = ui.m_RequirementPanel?.m_CostItems?.Where(c => c != null).Select(Requirement).ToList(),
            given = $"{Picked(ui)}/{Wanted(ui)}",
            ready = ui.m_ConfirmationButton != null && ui.m_ConfirmationButton.IsInteractable(),
            costKey = entry?.QuestBehaviourID,
            // The backpack (and Quest items) grid: what the game lets the player pick is pickable; other stacks are shown greyed out
            offered = cells.Where(c => c.Pickable).Select(Cell).ToList(),
            otherStacks = cells.Count(c => !c.Pickable),
            accepts = ui.m_CostItems?.Select(Grids.ItemName).Distinct().ToList(),
            confirmButton = ui.m_ConfirmationButton != null ? UiButtons.Label(ui.m_ConfirmationButton) : null,
        };
    }

    private static object TradeOption(TradingRewardUIItem t)
    {
        RewardsDatabase.ItemReward reward = t.Reward?.RewardItems?.FirstOrDefault();
        Inventory backpack = Singleton<InventoryManager>.TryGetInstance(out InventoryManager inventories) ? inventories.Backpack : null;
        return new
        {
            item = reward != null ? Grids.ItemName(reward.ItemType) : null,
            count = reward?.Count,
            quality = reward != null && reward.ItemType.HasAspect<QualityAspect>() ? reward.Rarity : (int?)null,
            costs = t.TradeItemCostPairs?.Select(p => new
            {
                item = Grids.ItemName(p.CostItem),
                count = p.CostItemCount,
                have = backpack?.Items.Count(i => i != null && i.ItemType == p.CostItem),
            }).ToList(),
            valid = t.TradeValid,
            why = t.TradeValid ? null : !t.m_HasCostItems ? "the backpack does not hold every cost item" : "no room for the reward",
            category = TraitName(t.CategoryTrait),
        };
    }

    /// <summary>The hand-in part of GET /dialogue: null unless a gifting, trading or cost-choice screen is open.</summary>
    internal static object Describe()
    {
        DialogueUIScreen screen = Screen();
        string kind = Kind(screen);
        if (kind == null)
        {
            return null;
        }

        switch (kind)
        {
            case "costChoice":
            {
                GiftUIScreen gift = screen.m_CostChoicePanel;
                return new
                {
                    screen = kind,
                    npc = gift?.m_NPCName,
                    cancellable = gift != null && !gift.m_NoCancellation,
                    selection = CostSelection(gift?.m_CostSelectionUI),
                    how = "dialogue_give {item | items | auto} picks and confirms; " +
                          (gift != null && gift.m_NoCancellation ? "this one cannot be cancelled" : "dialogue_cancel gives the picks back and takes the cancel branch"),
                };
            }
            case "gifting":
            {
                GiftingPanel panel = screen.m_GiftingPanel;
                return new
                {
                    screen = kind,
                    npc = panel.m_GiftReceiver != null ? panel.m_GiftReceiver.DisplayNameLocalized : null,
                    state = panel.m_State.ToString(),
                    offered = Cells(panel.m_GiftingInventory).Where(c => c.Pickable).Select(Cell).ToList(),
                    how = "dialogue_give {item} picks one item and confirms; dialogue_cancel",
                };
            }
            default:
            {
                TradingPanel trading = screen.m_TradingPanel;
                List<TradingRewardUIItem> options = trading?.m_TradeGrid?.m_TradingUIItems?.Where(t => t != null).ToList() ?? new List<TradingRewardUIItem>();
                RewardsDatabase.ItemReward chosen = trading?.m_CurrentReward?.RewardItems?.FirstOrDefault();
                return new
                {
                    screen = kind,
                    npc = trading?.m_Trader != null ? trading.m_Trader.DisplayNameLocalized : null,
                    trades = options.Select(TradeOption).ToList(),
                    trading = kind == "tradeCost" && chosen != null ? new { item = Grids.ItemName(chosen.ItemType), count = chosen.Count } : null,
                    selection = kind == "tradeCost" ? CostSelection(trading.m_CostSelectionUI) : null,
                    how = kind == "tradeCost"
                        ? "dialogue_give {item | items | auto} pays and confirms; dialogue_cancel goes back to the trade list"
                        : "dialogue_trade {item} picks a trade, pays its costs and confirms; dialogue_cancel leaves trading",
                };
            }
        }
    }

    // ---------------------------------------------------------------- give (cost choice, a trade's cost, gifting)

    private static List<string> Names(HttpRequest request)
    {
        List<string> names = new();
        if (request.Json["items"] is JArray array)
        {
            names.AddRange(array.Select(t => t.ToString()));
        }

        if (request.Has("item"))
        {
            names.Add(request.Str("item"));
        }

        return names;
    }

    private static IEnumerable<string> Persistent(UnityEventBase e)
    {
        for (int i = 0; e != null && i < e.GetPersistentEventCount(); i++)
        {
            Object target = e.GetPersistentTarget(i);
            yield return (target != null ? target.GetType().Name : "null") + "." + e.GetPersistentMethodName(i);
        }
    }

    private sealed class Run
    {
        public readonly List<string> Steps = new();
        public readonly List<string> Given = new();
        public HttpResponse Failure;
        public bool Confirmed;
        public string ConfirmedVia;
    }

    /// <summary>
    /// Picks cells on a cost selection until every requirement is met: the named ones in order, or with {auto} the first
    /// stack the game accepts for each open requirement. A pick the game does not take is reported with what it wants.
    /// </summary>
    private static IEnumerator PickCosts(CostSelectionUI ui, List<string> names, bool auto, int? quality, Run run)
    {
        // The grid gets its index and filter at the end of the frame the screen opened in (CostSelectionUI.SelectDelay).
        // Until then a reused screen still shows the last selection's cells, with that filter: none pickable
        yield return null;
        yield return null;
        for (int i = 0; i < 60 && !Cells(ui.m_BackpackGrid).Any(c => c.Pickable); i++)
        {
            yield return null;
        }

        if (names.Count == 0 && !auto)
        {
            run.Failure = HttpResponse.Error(400, "give {item}, {items: [...]} or {auto: true}: " + Newtonsoft.Json.JsonConvert.SerializeObject(CostSelection(ui)));
            yield break;
        }

        HashSet<string> refused = new();
        int guard = 0;
        while (Picked(ui) < Wanted(ui) && guard++ < 24)
        {
            List<Grids.Entry> cells = Cells(ui.m_BackpackGrid).Where(c => c.Pickable).ToList();
            Grids.Entry cell;
            if (names.Count > 0)
            {
                if (run.Given.Count >= names.Count)
                {
                    break; // every named item given; the rest stays open
                }

                string name = names[run.Given.Count];
                List<Grids.Entry> matches = Grids.Match(cells, name, quality);
                if (matches.Count == 0)
                {
                    run.Failure = HttpResponse.Error(404, $"no pickable '{name}' on the cost screen" + (run.Given.Count > 0 ? $" (given so far: {string.Join(", ", run.Given)})" : "") +
                                                          ". Offered: " + string.Join(", ", cells.Select(c => c.Name + (c.Count > 1 ? $" x{c.Count}" : "") + (c.Quality != null ? $" ({c.Quality}*)" : ""))) +
                                                          (cells.Count == 0 ? "nothing: the backpack holds nothing it accepts" : ""));
                    yield break;
                }

                cell = matches[0];
            }
            else
            {
                cell = cells.FirstOrDefault(c => !refused.Contains(c.Id + "/" + c.Quality));
                if (cell == null)
                {
                    break;
                }
            }

            int before = Picked(ui);
            Grids.Select(cell);
            yield return null;
            cell.PickAction?.Invoke();
            yield return null;
            if (Picked(ui) > before)
            {
                run.Given.Add(cell.Name);
                run.Steps.Add($"gave {cell.Name}" + (cell.Quality != null ? $" ({cell.Quality}*)" : "") + $": {Picked(ui)}/{Wanted(ui)}");
            }
            else if (names.Count > 0)
            {
                run.Failure = HttpResponse.Json(new
                {
                    error = $"the game did not take {cell.Name}: it meets no open requirement (wrong item, quality or flavour)",
                    given = run.Given,
                    selection = CostSelection(ui),
                    steps = run.Steps,
                }, 409);
                yield break;
            }
            else
            {
                refused.Add(cell.Id + "/" + cell.Quality);
                run.Steps.Add($"{cell.Name} was not taken (it meets no open requirement)");
            }
        }

        if (auto && names.Count == 0 && Picked(ui) < Wanted(ui))
        {
            run.Steps.Add($"nothing left in the backpack that the game accepts: {Picked(ui)}/{Wanted(ui)} given");
        }
    }

    private static IEnumerator Confirm(CostSelectionUI ui, Action fallback, string fallbackName, Run run)
    {
        Button button = ui.m_ConfirmationButton;
        if (button == null || !button.IsInteractable())
        {
            run.Failure = HttpResponse.Json(new
            {
                error = $"not every requirement is met ({Picked(ui)}/{Wanted(ui)}): Confirm is locked",
                given = run.Given,
                selection = CostSelection(ui),
                steps = run.Steps,
            }, 409);
            yield break;
        }

        List<string> wiring = Persistent(button.onClick).ToList();
        if (wiring.Count > 0)
        {
            button.onClick.Invoke();
            run.ConfirmedVia = $"pressed '{UiButtons.Label(button)}' ({string.Join(", ", wiring)})";
        }
        else
        {
            fallback();
            run.ConfirmedVia = $"{fallbackName} (the button has no listener set in the prefab)";
        }

        run.Confirmed = true;
        run.Steps.Add(run.ConfirmedVia);
        yield return null;
    }

    private static object After(Run run, string screenBefore, int inventoryVersion, int questVersion, int questsVersion) => new
    {
        screen = screenBefore,
        given = run.Given,
        confirmed = run.Confirmed,
        steps = run.Steps,
        handIn = Describe(),
        dialogue = Dialogue.Describe(),
        inventoryChanges = InventoryWatch.Instance != null ? InventoryWatch.Instance.Since(inventoryVersion) : null,
        questsChanged = QuestWatch.Instance != null && (QuestWatch.Instance.TrackerVersion != questVersion || QuestWatch.Instance.QuestsVersion != questsVersion),
        gameState = Modals.StateChain().LastOrDefault()?.DebugName,
    };

    /// <summary>
    /// POST /dialogue/give {items: [names] | item | auto: true, quality, confirm: true}: on the cost choice (or a trade's
    /// cost screen), pick the stacks to give, then press Confirm; on the gifting panel, pick one item and confirm.
    /// </summary>
    public static IEnumerator Give(HttpRequest request, Action<HttpResponse> respond)
    {
        DialogueUIScreen screen = Screen();
        string kind = Kind(screen);
        if (kind == null || kind == "tradeSelect")
        {
            respond(HttpResponse.Error(409, kind == "tradeSelect"
                ? "the trade list is open: pick a trade first (POST /dialogue/trade {item}), which then asks for its costs"
                : "no gifting, trading or cost-choice screen is open in a dialogue (GET /dialogue shows the mode)"));
            yield break;
        }

        List<string> names = Names(request);
        bool auto = request.Bool("auto", false);
        bool confirm = request.Bool("confirm", true);
        int? quality = request.Has("quality") ? request.Int("quality", 0) : null;
        Run run = new();
        int inv = InventoryWatch.Instance != null ? InventoryWatch.Instance.Version : 0;
        int tracker = QuestWatch.Instance?.TrackerVersion ?? 0;
        int quests = QuestWatch.Instance?.QuestsVersion ?? 0;

        if (kind == "gifting")
        {
            IEnumerator gift = GiveGift(screen.m_GiftingPanel, names, quality, confirm, run);
            while (gift.MoveNext())
            {
                yield return gift.Current;
            }
        }
        else
        {
            CostSelectionUI ui = kind == "costChoice" ? screen.m_CostChoicePanel.m_CostSelectionUI : screen.m_TradingPanel.m_CostSelectionUI;
            IEnumerator pick = PickCosts(ui, names, auto, quality, run);
            while (pick.MoveNext())
            {
                yield return pick.Current;
            }

            if (run.Failure == null && confirm)
            {
                IEnumerator press = kind == "costChoice"
                    ? Confirm(ui, screen.m_CostChoicePanel.ConfirmGift, "GiftUIScreen.ConfirmGift", run)
                    : Confirm(ui, screen.m_TradingPanel.ConfirmTrade, "TradingPanel.ConfirmTrade", run);
                while (press.MoveNext())
                {
                    yield return press.Current;
                }
            }
        }

        if (run.Failure != null)
        {
            respond(run.Failure);
            yield break;
        }

        // The success branch's line (or the next node) arrives a few frames later
        for (int i = 0; i < 20; i++)
        {
            yield return null;
        }

        respond(HttpResponse.Json(After(run, kind, inv, tracker, quests)));
    }

    private static IEnumerator GiveGift(GiftingPanel panel, List<string> names, int? quality, bool confirm, Run run)
    {
        if (names.Count != 1)
        {
            run.Failure = HttpResponse.Error(400, "the gifting panel takes one {item}");
            yield break;
        }

        if (panel.m_State == GiftingPanel.State.Selecting)
        {
            List<Grids.Entry> cells = Cells(panel.m_GiftingInventory).Where(c => c.Pickable).ToList();
            List<Grids.Entry> matches = Grids.Match(cells, names[0], quality);
            if (matches.Count == 0)
            {
                run.Failure = HttpResponse.Error(404, $"no pickable '{names[0]}' on the gifting panel. Offered: " + string.Join(", ", cells.Select(c => c.Name)));
                yield break;
            }

            Grids.Select(matches[0]);
            yield return null;
            matches[0].PickAction?.Invoke();
            yield return null;
            if (panel.m_State != GiftingPanel.State.Confirming)
            {
                run.Failure = HttpResponse.Error(409, $"picking {matches[0].Name} did not move the panel to its confirmation (state {panel.m_State})");
                yield break;
            }

            run.Given.Add(matches[0].Name);
            run.Steps.Add($"picked {matches[0].Name} (GiftingPanel.SelectItem)");
        }

        if (confirm)
        {
            GiftingConfirmation confirmation = panel.m_GiftingConfirmation;
            Button button = confirmation != null ? confirmation.m_ConfirmButton : null;
            if (button != null && Persistent(button.onClick).Any())
            {
                button.onClick.Invoke();
                run.ConfirmedVia = $"pressed '{UiButtons.Label(button)}'";
            }
            else
            {
                confirmation.OnConfirm();
                run.ConfirmedVia = "GiftingConfirmation.OnConfirm";
            }

            run.Confirmed = true;
            run.Steps.Add(run.ConfirmedVia);
            yield return null;
        }
    }

    // ---------------------------------------------------------------- trade

    /// <summary>
    /// POST /dialogue/trade {item, quality, pay: [names] | auto (default), confirm: true, force}: pick a trade on the
    /// trade list (EventSystem select, then the option's OnPick, as a click), then pay its cost items and confirm.
    /// </summary>
    public static IEnumerator Trade(HttpRequest request, Action<HttpResponse> respond)
    {
        DialogueUIScreen screen = Screen();
        string kind = Kind(screen);
        if (kind != "tradeSelect" && kind != "tradeCost")
        {
            respond(HttpResponse.Error(409, "no trade list is open (GET /dialogue shows the mode)"));
            yield break;
        }

        TradingPanel trading = screen.m_TradingPanel;
        string name = request.Str("item");
        bool confirm = request.Bool("confirm", true);
        bool force = request.Bool("force", false);
        List<string> pay = request.Json["pay"] is JArray array ? array.Select(t => t.ToString()).ToList() : new List<string>();
        Run run = new();
        int inv = InventoryWatch.Instance != null ? InventoryWatch.Instance.Version : 0;
        int tracker = QuestWatch.Instance?.TrackerVersion ?? 0;
        int quests = QuestWatch.Instance?.QuestsVersion ?? 0;

        if (kind == "tradeSelect")
        {
            if (string.IsNullOrEmpty(name))
            {
                respond(HttpResponse.Error(400, "give {item}: the trade's reward. " + Newtonsoft.Json.JsonConvert.SerializeObject(Describe())));
                yield break;
            }

            List<TradingRewardUIItem> options = trading.m_TradeGrid.m_TradingUIItems.Where(t => t != null).ToList();
            string Reward(TradingRewardUIItem t) => Grids.ItemName(t.Reward?.RewardItems?.FirstOrDefault()?.ItemType);
            List<TradingRewardUIItem> matches = options.Where(t => string.Equals(Reward(t), name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0)
            {
                matches = options.Where(t => (Reward(t) ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            }

            if (matches.Count == 0)
            {
                respond(HttpResponse.Error(404, $"no trade for '{name}'. Trades: " + string.Join(", ", options.Select(Reward))));
                yield break;
            }

            TradingRewardUIItem option = matches.FirstOrDefault(t => t.TradeValid) ?? matches[0];
            if (!option.TradeValid && !force)
            {
                respond(HttpResponse.Json(new { error = $"the trade for {Reward(option)} cannot be made now ({force}: true presses it anyway: the game shows its warning)", trade = TradeOption(option) }, 409));
                yield break;
            }

            if (option.Button != null && UnityEngine.EventSystems.EventSystem.current != null)
            {
                UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
                UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(option.Button.gameObject);
            }

            yield return null;
            option.OnPick();
            run.Steps.Add($"picked the trade for {Reward(option)} (TradingRewardUIItem.OnPick)");
            for (int i = 0; i < 10 && trading.m_TradingState != TradingPanel.TradingState.CostSelect; i++)
            {
                yield return null;
            }

            if (trading.m_TradingState != TradingPanel.TradingState.CostSelect)
            {
                respond(HttpResponse.Json(new { error = "the cost screen did not open (the game showed a warning: costs missing or no room)", trade = TradeOption(option), steps = run.Steps }, 409));
                yield break;
            }
        }

        CostSelectionUI ui = trading.m_CostSelectionUI;
        IEnumerator pick = PickCosts(ui, pay, auto: pay.Count == 0, null, run);
        while (pick.MoveNext())
        {
            yield return pick.Current;
        }

        if (run.Failure == null && confirm)
        {
            IEnumerator press = Confirm(ui, trading.ConfirmTrade, "TradingPanel.ConfirmTrade", run);
            while (press.MoveNext())
            {
                yield return press.Current;
            }
        }

        if (run.Failure != null)
        {
            respond(run.Failure);
            yield break;
        }

        for (int i = 0; i < 20; i++)
        {
            yield return null;
        }

        respond(HttpResponse.Json(After(run, "trade", inv, tracker, quests)));
    }

    // ---------------------------------------------------------------- cancel

    /// <summary>
    /// POST /dialogue/cancel {undo}: what the cancel button does on the open hand-in screen. A cost choice gives back
    /// what was picked and follows the cancel branch (ForceCancelGift; {undo: true} takes back only the last pick, as a
    /// tap of Cancel does); a trade's cost screen gives back its picks and returns to the trade list; the trade list
    /// leaves trading; the gifting panel goes back from its confirmation, or leaves.
    /// </summary>
    public static IEnumerator Cancel(HttpRequest request, Action<HttpResponse> respond)
    {
        DialogueUIScreen screen = Screen();
        string kind = Kind(screen);
        if (kind == null)
        {
            respond(HttpResponse.Error(409, "no gifting, trading or cost-choice screen is open in a dialogue"));
            yield break;
        }

        bool undo = request.Bool("undo", false);
        int restarts = s_Restarts.Count;
        int inv = InventoryWatch.Instance != null ? InventoryWatch.Instance.Version : 0;
        int tracker = QuestWatch.Instance?.TrackerVersion ?? 0;
        int quests = QuestWatch.Instance?.QuestsVersion ?? 0;
        Run run = new();
        switch (kind)
        {
            case "costChoice":
                GiftUIScreen gift = screen.m_CostChoicePanel;
                if (gift.m_NoCancellation)
                {
                    respond(HttpResponse.Error(409, "this cost choice cannot be cancelled (RemoveCancellation): give what it asks for"));
                    yield break;
                }

                if (undo)
                {
                    gift.CancelGift();
                    run.Steps.Add("GiftUIScreen.CancelGift (a tap of Cancel: takes back the last pick, or cancels when nothing is picked)");
                }
                else
                {
                    gift.ForceCancelGift();
                    run.Steps.Add("GiftUIScreen.ForceCancelGift (a held Cancel: gives back every pick, then the cancel branch)");
                }

                break;
            case "tradeCost":
                if (undo)
                {
                    screen.m_TradingPanel.OnCancel();
                    run.Steps.Add("TradingPanel.OnCancel (takes back the last pick, or back to the trade list)");
                }
                else
                {
                    screen.m_TradingPanel.ForceCancel();
                    run.Steps.Add("TradingPanel.ForceCancel (gives back every pick; back to the trade list)");
                }

                break;
            case "tradeSelect":
                screen.m_TradingPanel.CancelTrading();
                run.Steps.Add("TradingPanel.CancelTrading (leaves trading: the fail branch)");
                break;
            case "gifting":
                GiftingPanel panel = screen.m_GiftingPanel;
                if (panel.m_State == GiftingPanel.State.Confirming)
                {
                    panel.CancelGifConfirmation();
                    run.Steps.Add("GiftingPanel.CancelGifConfirmation (back to the item list)");
                }
                else
                {
                    panel.CancelGiftSelecting();
                    run.Steps.Add("GiftingPanel.CancelGiftSelecting (the fail branch)");
                }

                break;
        }

        // A quest step with QuestRestartDialogueOnCostGiftingCancel starts the conversation over: wait for it to show
        for (int i = 0; i < 90; i++)
        {
            yield return null;
            if (i >= 20 && Kind(Screen()) != kind)
            {
                break;
            }
        }

        respond(HttpResponse.Json(new
        {
            cancelled = kind,
            steps = run.Steps,
            restartedDialogue = s_Restarts.Skip(restarts).ToList(),
            note = s_Restarts.Count > restarts
                ? "the quest restarted the conversation (QuestRestartDialogueOnCostGiftingCancel): talk to the NPC again to be asked once more"
                : null,
            handIn = Describe(),
            dialogue = Dialogue.Describe(),
            inventoryChanges = InventoryWatch.Instance != null ? InventoryWatch.Instance.Since(inv) : null,
            questsChanged = QuestWatch.Instance != null && (QuestWatch.Instance.TrackerVersion != tracker || QuestWatch.Instance.QuestsVersion != quests),
            gameState = Modals.StateChain().LastOrDefault()?.DebugName,
        }));
    }

    // ---------------------------------------------------------------- what the game does on a cancelled cost choice

    private static readonly List<object> s_Restarts = new();

    [HarmonyPatch(typeof(QuestRestartDialogueOnCostGiftingCancel), "QuestActivated")]
    private static class RestartOnCancel
    {
        private static void Postfix(QuestRestartDialogueOnCostGiftingCancel __instance)
        {
            try
            {
                QuestBehaviour first = __instance.m_QuestsToResetOnCancellation?.FirstOrDefault();
                s_Restarts.Add(new
                {
                    frame = Time.frameCount,
                    behaviour = Json.Path(__instance.transform),
                    restarted = first?.Quest != null ? Quests.TechnicalName(first.Quest.ID) : null,
                    reset = __instance.m_QuestsToResetOnCancellation?.Where(q => q?.Quest != null).Select(q => Quests.TechnicalName(q.Quest.ID)).ToList(),
                });
                if (s_Restarts.Count > 20)
                {
                    s_Restarts.RemoveAt(0);
                }
            }
            catch (Exception e)
            {
                ControlPlugin.Log.LogWarning("RestartOnCancel: " + e.Message);
            }
        }
    }

    // ---------------------------------------------------------------- where the story asks for items (test setup)

    private static string Path(ArticyObject obj, int max = 6)
    {
        List<string> path = new();
        for (ArticyObject p = obj?.Parent; p != null && path.Count < max; p = p.Parent)
        {
            path.Insert(0, p.TechnicalName);
        }

        return string.Join("/", path);
    }

    private static string Tale(ArticyObject obj)
    {
        HashSet<ulong> tales = new(StoryMap.Tales().Select(t => t.Id));
        for (ArticyObject p = obj?.Parent; p != null; p = p.Parent)
        {
            if (tales.Contains(p.Id))
            {
                StoryMap.Tale tale = StoryMap.Tales().First(t => t.Id == p.Id);
                return StoryMap.Name(tale) + " (" + tale.Technical + ")";
            }
        }

        return null;
    }

    private static string Npc(ArticyObject obj)
    {
        if (obj == null)
        {
            return null;
        }

        if (Singleton<NPCManager>.TryGetInstance(out NPCManager npcs) && npcs.TryGetNPCID(obj.Id, out NPCConfig config) && config != null)
        {
            return config.DisplayNameLocalized + " (" + config.ID + ")";
        }

        return obj.TechnicalName;
    }

    private static object CostEntry(string key)
    {
        if (!Singleton<QuestCostsManager>.TryGetInstance(out QuestCostsManager costs) || costs.m_Database == null || !costs.m_Database.TryGetQuestCost(key, out QuestCostsDatabase.QuestCostsDatabaseEntry e))
        {
            return null;
        }

        return new
        {
            count = e.ItemCount,
            item = Grids.ItemName(e.UniversalItem),
            spring = Grids.ItemName(e.ItemForSpring),
            summer = Grids.ItemName(e.ItemForSummer),
            autumn = Grids.ItemName(e.ItemForAutumn),
            winter = Grids.ItemName(e.ItemForWinter),
            category = TraitName(e.ItemTrait),
            meal = TraitName(e.ConditionalMealTrait),
            minQuality = e.ItemQualityMin > 1 ? e.ItemQualityMin : (int?)null,
            flavour = e.ConditionFlavour != FlavourProfile.FlavourType.None ? e.ConditionFlavour.ToString() : null,
            haveNow = Clock.Safe(() => costs.CheckCostRequirementInInventory(key)),
        };
    }

    /// <summary>
    /// GET /debug/handins {kind: cost|gift|trade, name, limit: 100}: every dialogue node that asks for items (Articy
    /// CostHandIn, Gifting, Trading fragments) with its cost, the NPC, where it sits and its tale; and the trade lists by NPC.
    /// </summary>
    public static object List(HttpRequest request)
    {
        string kind = request.Str("kind");
        string name = request.Str("name");
        int limit = Mathf.Clamp(request.Int("limit", 100), 1, 1000);
        List<object> nodes = new();
        foreach (ArticyObject obj in ArticyDatabase.Objects)
        {
            object row = null;
            if (obj is IObjectWithFeatureCostHandIn withCost && (kind == null || kind == "cost"))
            {
                CostHandInFeature f = withCost.GetFeatureCostHandIn();
                row = new
                {
                    kind = "cost",
                    node = obj.TechnicalName,
                    costType = f.CostType.ToString(),
                    costKey = f.CostKey,
                    npc = Npc(f.NPCReceivingCost),
                    cancellable = !f.RemoveCancellation,
                    cost = CostEntry(f.CostKey),
                    tale = Tale(obj),
                    path = Path(obj),
                };
            }
            else if (obj is IObjectWithFeatureGifting withGift && (kind == null || kind == "gift"))
            {
                GiftingFeature f = withGift.GetFeatureGifting();
                row = new
                {
                    kind = "gift",
                    node = obj.TechnicalName,
                    npc = Npc(f.GiftReciever),
                    filters = f.Filters?.Select(x => x?.TechnicalName).ToList(),
                    tale = Tale(obj),
                    path = Path(obj),
                };
            }
            else if (obj is IObjectWithFeatureTrading withTrade && (kind == null || kind == "trade"))
            {
                TradingFeature f = withTrade.GetFeatureTrading();
                row = new { kind = "trade", node = obj.TechnicalName, npc = Npc(f.Trader), tale = Tale(obj), path = Path(obj) };
            }

            if (row != null && (name == null || Newtonsoft.Json.JsonConvert.SerializeObject(row).IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                nodes.Add(row);
            }
        }

        object trades = null;
        if ((kind == null || kind == "trade") && BuySellManager.Instance != null && BuySellManager.Instance.m_TradingHandler?.m_TradingDatabase != null)
        {
            trades = BuySellManager.Instance.m_TradingHandler.m_TradingDatabase.Entries
                .GroupBy(e => e.NPCID)
                .Select(g => new
                {
                    npc = g.Key,
                    friendship = Singleton<RelationshipManager>.TryGetInstance(out RelationshipManager relationships) ? Clock.Safe(() => relationships.GetRelationshipData(g.Key).CurrentRelationshipLevel) : (int?)null,
                    trades = g.Select(e =>
                    {
                        RewardsDatabase.RewardsLevel reward = Singleton<RewardsManager>.TryGetInstance(out RewardsManager rewards) ? rewards.GetReward(e.RewardID) : null;
                        return new
                        {
                            reward = e.RewardID,
                            item = Grids.ItemName(reward?.RewardItems?.FirstOrDefault()?.ItemType),
                            levels = $"{e.m_LevelMin}-{e.m_LevelMax}",
                            valid = Clock.Safe(() => e.CheckTradeValid(g.Key)),
                            costs = e.TradeItemCostPairs?.Select(p => $"{p.CostItemCount} x {Grids.ItemName(p.CostItem)}").ToList(),
                        };
                    }).ToList(),
                }).ToList();
        }

        // Quest steps that restart the conversation when a cost choice is cancelled (in the loaded scenes)
        object restartOnCancel = Object.FindObjectsOfType<QuestRestartDialogueOnCostGiftingCancel>(true)
            .Select(b => new
            {
                behaviour = Json.Path(b.transform),
                restarts = b.m_QuestsToResetOnCancellation?.FirstOrDefault()?.Quest is { } q ? Quests.TechnicalName(q.ID) : null,
            }).ToList();

        return new
        {
            total = nodes.Count,
            nodes = nodes.Take(limit).ToList(),
            restartOnCancel,
            trades,
            note = "cost: a quest asks for items (the cost choice screen; dialogue_give). gift: the older gifting panel. trade: the NPC's trade list (dialogue_trade); " +
                   "a trade is offered at friendship levels inside its range. Reach a node with debug_story_skip_to {quest: its tale}; give the items with debug_give.",
        };
    }

    // ---------------------------------------------------------------- reward database (test setup)

    /// <summary>GET /debug/rewards {choice: true, name, limit: 60}: the rewards database, e.g. the rewards that offer a choice of item.</summary>
    public static object Rewards(HttpRequest request)
    {
        RewardsManager rewards = DebugAids.Require<RewardsManager>("rewards manager");
        bool? choice = request.Has("choice") ? request.Bool("choice", true) : null;
        bool friendship = request.Bool("friendship", false);
        string name = request.Str("name");
        int limit = Mathf.Clamp(request.Int("limit", 60), 1, 2000);
        IEnumerable<RewardsDatabase.RewardsLevel> all = rewards.m_Database != null ? rewards.m_Database.Entries : Enumerable.Empty<RewardsDatabase.RewardsLevel>();
        var rows = all.Where(r => r != null && (choice == null || r.ChoiceOfItem == choice) && (!friendship || r.RelationshipPoints > 0))
            .Select(r => new
            {
                reward = r.RewardID,
                choiceOfItem = r.ChoiceOfItem,
                items = r.RewardItems?.Where(i => i != null && i.ItemType != null).Select(i => new { item = Grids.ItemName(i.ItemType), count = i.Count, quality = i.Rarity }).ToList(),
                unlocks = r.UnlockIDs,
                // What AwardPoints gives: friendship XP with the reward's giver, village points, coins, club XP
                friendshipXp = r.RelationshipPoints,
                villagePoints = r.VillagePoints,
                coins = r.Coins,
                clubXp = r.GivesClubReward ? new { club = r.ClubReward.ClubID, xp = r.ClubReward.XPToGive } : null,
            })
            .Where(r => name == null || r.reward.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 || (r.items?.Any(i => (i.item ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) ?? false))
            .ToList();
        return new
        {
            total = rows.Count,
            rewards = rows.Take(limit).ToList(),
            note = "debug_reward_queue {reward, giver} queues one for an NPC; talking to them offers it ('I heard you have something for me?'). " +
                   "A choice reward opens the ItemChoice screen: modal_status lists the items, modal_advance {choose: item} or backpack_choose {item} picks one.",
        };
    }
}
