using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using TotS;
using TotS.BuySell;
using TotS.BuySell.UI;
using TotS.Character.NPCCharacter;
using TotS.Inventory;
using TotS.Items;
using TotS.Speech;
using TotS.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// Shops. A shop (<c>BuySellController</c>) is open while an NPC works it: their scenario operates the shop, which
/// registers them as its shopkeeper (<c>NPCHub.IsShopkeep</c>), and only then does their dialogue offer the shop
/// choices (a <c>ShopResponse</c>: Buy or Sell). Picking one runs <c>BuySellController.DoShopDialogueOptionPicked</c>
/// → <c>BuySellManager.EnterShop</c>: game state "BuySell" with <c>BuySellUIScreen</c>, always on its Buy page.
///
/// On the screen (TotS/BuySell/UI): picking a stock cell (<c>BuyUIPanel</c>) or a backpack cell (<c>SellUIPanel</c>)
/// opens a transaction modal at 1 (<c>BuySellTransactionModal</c>); its increment/decrement and max change the
/// quantity, its confirm button runs <c>BuyUIPanel.CompletePurchase</c> (money off, items into each item's default
/// inventory, stock removed) or <c>SellUIPanel.CompleteSale</c> (money in, items destroyed). BuySellUI/EnterSellMode and
/// EnterBuyMode switch pages on release; BuySellUI/Close cancels the transaction, else leaves the shop.
///
/// <c>InventoryManager.BoughtItem</c> / <c>SoldItem</c> exist but nothing in the game raises them (DoBoughtItem and
/// DoSoldItem have no callers); <see cref="ShopWatch"/> reports trades from the two complete methods instead.
/// </summary>
internal static class Shops
{
    internal static BuySellUIScreen Screen() => Object.FindObjectsOfType<BuySellUIScreen>().FirstOrDefault(s => s != null && s.isActiveAndEnabled);

    internal static bool Open() => Screen() != null;

    internal static int Money() => Singleton<InventoryManager>.TryGetInstance(out InventoryManager m) ? m.PlayerCurrency : 0;

    internal static string Mode(BuySellUIScreen screen) => screen == null ? null : screen.m_BuySellMode.ToString();

    internal static BuySellTransactionModal Modal(BuySellUIScreen screen) =>
        screen == null ? null : screen.GetComponentsInChildren<BuySellTransactionModal>(false).FirstOrDefault(m => m.isActiveAndEnabled);

    internal static string OwnerName(string shopId)
    {
        NPCConfig owner = Clock.Safe(() => BuySellManager.Instance.GetShopOwnerFromShopID(shopId));
        return owner != null ? Clock.Safe(() => owner.DisplayNameLocalized) ?? owner.ID : null;
    }

    internal static int? Price(string shopId, Item item) =>
        item != null && BuySellManager.Instance != null && BuySellManager.Instance.TryGetStockCost(shopId, item, out int cost) ? cost : null;

    /// <summary>The shop's cells on the open page, through the grid scan: name, count, quality, pickable, and the price or sale value.</summary>
    internal static List<Grids.Entry> Cells(BuySellUIScreen screen, string page)
    {
        Component panel = page == "Selling" ? screen.m_SellUIPanel : screen.m_BuyUIPanel;
        return panel == null ? new List<Grids.Entry>() : Grids.Scan().Where(e => e.Kind == "item" && e.Cell != null && e.Cell.transform.IsChildOf(panel.transform)).ToList();
    }

    private static object DescribeCell(Grids.Entry e, string shopId, bool buying)
    {
        IGridItem g = e.Cell as IGridItem;
        Item top = g?.IndexItem != null && g.IndexItem.Count > 0 ? g.IndexItem.Top : null;
        int? price = buying ? Price(shopId, top) : top != null ? Clock.Safe(() => SellableAspect.GetCurrentValue(top)) : null;
        return new
        {
            name = e.Name,
            id = e.Id,
            count = e.Count,
            quality = e.Quality,
            price,
            pickable = e.Pickable,
            affordable = buying && price.HasValue ? Money() >= price.Value : (bool?)null,
            inventory = buying && top != null ? Clock.Safe(() => top.GetAspect<StorageAspect>()?.DefaultInventory) : null,
            selected = e.Selected,
        };
    }

    internal static object Brief()
    {
        BuySellUIScreen screen = Screen();
        if (screen == null)
        {
            return null;
        }

        BuySellController c = screen.m_Controller;
        BuySellTransactionModal modal = Modal(screen);
        return new
        {
            open = true,
            shop = c != null ? c.ShopNameID : null,
            owner = c != null ? OwnerName(c.ShopNameID) : null,
            page = Mode(screen),
            transaction = modal != null ? $"{Clock.Safe(() => Inventories.ItemName(modal.m_SelectedItems.Top))} ×{modal.m_CurrentQuantitySelected} of {modal.m_MaxValue}" : null,
            money = Money(),
        };
    }

    /// <summary>The shops in the loaded world: where, who runs them now, and who owns them.</summary>
    internal static List<object> World(Vector3? from) => Object.FindObjectsOfType<BuySellController>()
        .Where(c => c != null && c.isActiveAndEnabled)
        .OrderBy(c => from.HasValue ? Autopilot.Flat(from.Value, c.transform.position) : 0f)
        .Select(c => (object)new
        {
            shop = c.ShopNameID,
            owner = OwnerName(c.ShopNameID),
            position = Json.V(c.transform.position),
            distance = from.HasValue ? Json.R(Autopilot.Flat(from.Value, c.transform.position)) : (float?)null,
            shopkeepers = (c.m_Shopkeepers ?? new List<NPCHub>()).Where(h => h != null).Select(h => new
            {
                name = Clock.Safe(() => h.NPCInfo?.Version?.DisplayNameLocalized) ?? h.name,
                position = Json.V(h.transform.position),
                distance = from.HasValue ? Json.R(Autopilot.Flat(from.Value, h.transform.position)) : (float?)null,
            }).ToList(),
            open = c.m_Shopkeepers != null && c.m_Shopkeepers.Any(h => h != null),
            restocksInDays = Clock.Safe(() => BuySellManager.Instance.GetDaysUntilRefresh(c.ShopNameID)),
        }).ToList();

    public static object Describe(HttpRequest request)
    {
        Vector3? from = PlayerManager.TryGetActivePlayer(out Player player) && player != null ? player.transform.position : (Vector3?)null;
        BuySellUIScreen screen = Screen();
        object open = null;
        if (screen != null)
        {
            BuySellController c = screen.m_Controller;
            string shopId = c != null ? c.ShopNameID : null;
            BuySellTransactionModal modal = Modal(screen);
            string page = Mode(screen);
            bool buying = page == "Buying";
            open = new
            {
                shop = shopId,
                owner = OwnerName(shopId),
                page,
                money = Money(),
                restocksInDays = Clock.Safe(() => BuySellManager.Instance.GetDaysUntilRefresh(shopId)),
                cells = Cells(screen, page).Select(e => DescribeCell(e, shopId, buying)).ToList(),
                transaction = modal == null ? null : new
                {
                    item = Clock.Safe(() => Inventories.ItemName(modal.m_SelectedItems.Top)),
                    quantity = modal.m_CurrentQuantitySelected,
                    max = modal.m_MaxValue,
                    each = modal.m_ItemValue,
                    total = modal.m_ItemValue * modal.m_CurrentQuantitySelected,
                    buttons = modal.GetComponentsInChildren<Button>(false).Select(b => new { label = UiButtons.Label(b), calls = Calls(b) }).ToList(),
                },
                backpack = buying ? null : Forageables.Backpack(),
            };
        }

        return new
        {
            open,
            shops = World(from),
            trades = ShopWatch.Trades,
            boughtItemEvents = ShopWatch.BoughtEvents,
            soldItemEvents = ShopWatch.SoldEvents,
            note = "InventoryManager.BoughtItem / SoldItem are never raised by the game (no caller of DoBoughtItem / DoSoldItem); trades come from BuyUIPanel.CompletePurchase / SellUIPanel.CompleteSale",
            gameState = Modals.StateChain().LastOrDefault()?.DebugName,
            job = ShopJob.Instance != null && ShopJob.Instance.Phase != "idle" ? ShopJob.Instance.Summary() : null,
        };
    }

    internal static List<string> Calls(Button b)
    {
        List<string> calls = new();
        if (b == null)
        {
            return calls;
        }

        for (int i = 0; i < b.onClick.GetPersistentEventCount(); i++)
        {
            calls.Add(b.onClick.GetPersistentMethodName(i));
        }

        return calls;
    }

    /// <summary>The shop choices in the open dialogue: index among the choices, and the page each opens.</summary>
    internal static List<(int index, string page, string text)> DialogueChoices()
    {
        List<(int, string, string)> found = new();
        DialoguePanel panel = Object.FindObjectsOfType<DialoguePanel>().FirstOrDefault(p => p.isActiveAndEnabled);
        if (panel == null)
        {
            return found;
        }

        List<DialogueResponseUI> choices = panel.m_Responses.Where(r => r != null && r.ResponseType != DialogueManager.ResponseType.Empty).ToList();
        for (int i = 0; i < choices.Count; i++)
        {
            string page = ShopPage(choices[i]);
            if (page != null)
            {
                found.Add((i, page, choices[i].Response));
            }
        }

        return found;
    }

    /// <summary>"Buy" or "Sell" when a dialogue choice is a shop response (DialoguePlayer.ShopResponse), else null.</summary>
    internal static string ShopPage(DialogueResponseUI choice)
    {
        object response = Clock.Safe(() => choice.m_Response);
        if (response == null || response.GetType().Name != "ShopResponse")
        {
            return null;
        }

        return Clock.Safe(() => Traverse.Create(response).Field("m_OpenPage").GetValue()?.ToString()) ?? "Buy";
    }

    // ---- on the open screen ----

    /// <summary>POST /shop/page {page: buy | sell}: tap BuySellUI/EnterBuyMode or EnterSellMode on the pad (they fire on release).</summary>
    internal static IEnumerator SetPage(BuySellUIScreen screen, string want, List<string> steps)
    {
        string page = want.StartsWith("s", StringComparison.OrdinalIgnoreCase) ? "Selling" : "Buying";
        if (Mode(screen) == page)
        {
            yield break;
        }

        string action = page == "Selling" ? "BuySellUI/EnterSellMode" : "BuySellUI/EnterBuyMode";
        VirtualGamepad.Instance.Tap(action, 0.05f);
        float until = Time.realtimeSinceStartup + 1.5f;
        while (Mode(screen) != page && Time.realtimeSinceStartup < until)
        {
            yield return null;
        }

        if (Mode(screen) != page)
        {
            steps.Add($"a tap of {action} did not switch the page; the screen's own {(page == "Selling" ? "OnEnterSellMode" : "OnEnterBuyMode")}");
            if (page == "Selling")
            {
                screen.OnEnterSellMode();
            }
            else
            {
                screen.OnEnterBuyMode();
            }
        }
        else
        {
            steps.Add($"{action} (pad, on release): page {page}");
        }

        yield return null;
        yield return null;
    }

    public static IEnumerator Page(HttpRequest request, Action<HttpResponse> respond)
    {
        BuySellUIScreen screen = Screen();
        if (screen == null)
        {
            respond(HttpResponse.Error(409, "no shop is open (talk to a shopkeeper and pick the shop choice: POST /shop/open)"));
            yield break;
        }

        List<string> steps = new();
        yield return SetPage(screen, request.Str("page") ?? "sell", steps);
        respond(HttpResponse.Json(new { page = Mode(screen), steps }));
    }

    /// <summary>
    /// POST /shop/trade {item, count: 1 | "max", mode: buy | sell, quality, confirm: true}: on the open shop, switch to the
    /// page, pick the item's cell (EventSystem select, PickSlot), set the quantity on the transaction modal with its own
    /// increment and max, and press its confirm button. Reports money, inventory changes and the trade. In a shared world
    /// (the Multiplayer mod, A-04) a purchase another game decides waits up to {wait: 3} s for the coins to move (pending).
    /// </summary>
    public static IEnumerator Trade(HttpRequest request, Action<HttpResponse> respond)
    {
        BuySellUIScreen screen = Screen();
        if (screen == null)
        {
            respond(HttpResponse.Error(409, "no shop is open (talk to a shopkeeper and pick the shop choice: POST /shop/open)"));
            yield break;
        }

        string item = request.Str("item");
        if (string.IsNullOrEmpty(item))
        {
            respond(HttpResponse.Error(400, "give {item}"));
            yield break;
        }

        string mode = (request.Str("mode") ?? "buy").ToLowerInvariant();
        bool buying = !mode.StartsWith("s");
        string countText = request.Str("count") ?? "1";
        bool max = countText.Equals("max", StringComparison.OrdinalIgnoreCase) || countText.Equals("all", StringComparison.OrdinalIgnoreCase);
        int count = max ? int.MaxValue : Math.Max(1, request.Int("count", 1));
        int? quality = request.Has("quality") ? request.Int("quality", 0) : null;
        List<string> steps = new();
        int moneyBefore = Money();
        int inventoryVersion = InventoryWatch.Instance.Version;
        int tradesBefore = ShopWatch.Count;

        if (Modal(screen) != null)
        {
            steps.Add("a transaction was open: cancelled it (OnCancelTransaction)");
            Modal(screen).OnCancelTransaction();
            yield return null;
        }

        yield return SetPage(screen, buying ? "buy" : "sell", steps);
        string shopId = screen.m_Controller != null ? screen.m_Controller.ShopNameID : null;
        List<Grids.Entry> cells = Cells(screen, Mode(screen));
        List<Grids.Entry> matches = Grids.Match(cells, item, quality);
        if (matches.Count == 0)
        {
            respond(HttpResponse.Error(404, $"no '{item}' on the {(buying ? "shop's stock" : "backpack (sell page)")}: " +
                                            string.Join(", ", cells.Take(40).Select(e => $"{e.Name} ×{e.Count}" + (buying ? $" ({Price(shopId, (e.Cell as IGridItem)?.IndexItem?.Top)})" : "")))));
            yield break;
        }

        Grids.Entry cell = matches.FirstOrDefault(e => e.Pickable) ?? matches[0];
        IGridItem g = cell.Cell as IGridItem;
        Item top = g?.IndexItem != null && g.IndexItem.Count > 0 ? g.IndexItem.Top : null;
        int? price = buying ? Price(shopId, top) : top != null ? Clock.Safe(() => SellableAspect.GetCurrentValue(top)) : null;
        if (!cell.Pickable && !request.Bool("force", false))
        {
            string why = buying && price.HasValue && Money() < price.Value ? $"it costs {price} and the player has {Money()}" : buying ? "the shop marks it not buyable" : "it cannot be sold";
            respond(HttpResponse.Error(409, $"'{cell.Name}' is not pickable: {why}"));
            yield break;
        }

        Grids.Select(cell);
        yield return null;
        cell.PickAction?.Invoke();
        steps.Add($"picked '{cell.Name}' ×{cell.Count} ({(buying ? "price" : "value")} {price}) through the EventSystem and PickSlot");
        BuySellTransactionModal modal = null;
        float until = Time.realtimeSinceStartup + 2f;
        while ((modal = Modal(screen)) == null && Time.realtimeSinceStartup < until)
        {
            yield return null;
        }

        if (modal == null)
        {
            string why = buying && price.HasValue && Money() < price.Value ? "it cannot be afforded (the game shows its 'can't afford' warning)" :
                buying ? "the game refused it (can't afford, or no room: its warning showed)" : "the game did not open the sale";
            respond(HttpResponse.Json(new { traded = false, reason = $"no transaction opened: {why}", steps, money = Money() }));
            yield break;
        }

        yield return null;
        int want = max ? modal.m_MaxValue : Math.Min(count, modal.m_MaxValue);
        if (!max && count > modal.m_MaxValue)
        {
            steps.Add($"asked for {count}, the most the game allows is {modal.m_MaxValue} (stock, money or room)");
        }

        if (want >= modal.m_MaxValue && modal.m_MaxValue > 1)
        {
            modal.OnIncrementValueMax();
            steps.Add($"quantity: the modal's own max ({modal.m_MaxValue})");
        }
        else
        {
            int presses = 0;
            while (modal.m_CurrentQuantitySelected < want && presses < 200)
            {
                modal.OnIncrementValuePressed();
                modal.OnIncrementValueReleased();
                presses++;
            }

            if (presses > 0)
            {
                steps.Add($"quantity: {presses} increment(s) with the modal's own handlers → {modal.m_CurrentQuantitySelected}");
            }
        }

        yield return null;
        int quantity = modal.m_CurrentQuantitySelected;
        int total = quantity * modal.m_ItemValue;
        if (!request.Bool("confirm", true))
        {
            respond(HttpResponse.Json(new { traded = false, pending = true, item = cell.Name, quantity, each = modal.m_ItemValue, total, steps, note = "the transaction is open: confirm with {confirm: true} on the next call, or POST /shop/close to cancel" }));
            yield break;
        }

        Button confirm = modal.GetComponentsInChildren<Button>(false).FirstOrDefault(b => Calls(b).Contains("OnConfirmTransaction"));
        if (confirm != null && confirm.interactable)
        {
            confirm.onClick.Invoke();
            steps.Add($"pressed '{UiButtons.Label(confirm)}' (onClick → OnConfirmTransaction)");
        }
        else
        {
            modal.OnConfirmTransaction();
            steps.Add("confirmed with the modal's OnConfirmTransaction (no confirm button found)");
        }

        float confirmedAt = Time.realtimeSinceStartup;
        until = confirmedAt + 2f;
        while (ShopWatch.Count == tradesBefore && Time.realtimeSinceStartup < until)
        {
            yield return null;
        }

        yield return null;
        yield return null;

        // In a shared world (the Multiplayer mod, A-04) a client's purchase is decided by the host: the game's confirm ran,
        // but the coins and the items move only when the host's answer comes (about half a second). Wait for it.
        bool pending = false;
        if (buying && total > 0 && ShopWatch.Count > tradesBefore && Money() == moneyBefore)
        {
            float wait = Mathf.Clamp(request.Float("wait", 3f), 0f, 20f);
            float waitUntil = Time.realtimeSinceStartup + wait;
            while (Money() == moneyBefore && Time.realtimeSinceStartup < waitUntil)
            {
                yield return null;
            }

            yield return null;
            pending = true;
            steps.Add(Money() != moneyBefore
                ? $"the coins moved {Mathf.RoundToInt((Time.realtimeSinceStartup - confirmedAt) * 1000f)} ms after the confirm (another game confirmed the purchase: pending)"
                : $"the confirm ran but nothing was bought within {wait:0.#} s (another game decides purchases: refused, or no answer yet)");
        }

        bool traded = ShopWatch.Count > tradesBefore && (!buying || total == 0 || Money() != moneyBefore);
        respond(HttpResponse.Json(new
        {
            traded,
            pending,
            reason = traded ? null : "the purchase was not confirmed (refused by the game that decides it, or no answer yet)",
            mode = buying ? "buy" : "sell",
            item = cell.Name,
            quantity,
            each = price,
            total,
            moneyBefore,
            money = Money(),
            trade = ShopWatch.Trades.LastOrDefault(),
            inventoryChanges = InventoryWatch.Instance.Since(inventoryVersion),
            steps,
        }));
    }

    /// <summary>POST /shop/close: BuySellUI/Close on the pad (cancels an open transaction first, as it does), else the screen's own close.</summary>
    public static IEnumerator Close(HttpRequest request, Action<HttpResponse> respond)
    {
        List<string> steps = new();
        yield return CloseRoutine(steps);
        respond(HttpResponse.Json(new { closed = !Open(), steps, gameState = Modals.StateChain().LastOrDefault()?.DebugName, money = Money() }));
    }

    internal static IEnumerator CloseRoutine(List<string> steps)
    {
        for (int i = 0; i < 3 && Open(); i++)
        {
            bool transaction = Modal(Screen()) != null;
            VirtualGamepad.Instance.Tap("BuySellUI/Close", 0.05f);
            float until = Time.realtimeSinceStartup + 1.5f;
            while (Open() && (transaction ? Modal(Screen()) != null : true) && Time.realtimeSinceStartup < until)
            {
                yield return null;
            }

            steps.Add(transaction ? "BuySellUI/Close (pad): cancelled the transaction" : Open() ? "BuySellUI/Close (pad) did not close the shop" : "BuySellUI/Close (pad): left the shop");
            yield return null;
        }

        if (Open())
        {
            Screen().OnClickClose();
            steps.Add("the screen's own close (OnClickClose)");
            for (int i = 0; i < 10 && Open(); i++)
            {
                yield return null;
            }
        }

        // The dialogue that opened the shop has ended; wait for the game to return to the world
        float back = Time.realtimeSinceStartup + 3f;
        while (Modals.StateChain().Any(s => s.DebugName == "BuySell") && Time.realtimeSinceStartup < back)
        {
            yield return null;
        }
    }
}

// ---- trades ----

[HarmonyPatch(typeof(BuyUIPanel), "CompletePurchase")]
internal static class BuyUIPanel_CompletePurchase_Patch
{
    private static void Prefix(out int __state) => __state = Shops.Money();

    private static void Postfix(BuyUIPanel __instance, int selectedAmount, IndexItem item, int itemValue, int __state) =>
        ShopWatch.Add("bought", __instance.m_ShopID, item, selectedAmount, itemValue, __state);
}

[HarmonyPatch(typeof(SellUIPanel), "CompleteSale")]
internal static class SellUIPanel_CompleteSale_Patch
{
    private static void Prefix(SellUIPanel __instance, IndexItem item, out (int money, string name) __state) =>
        __state = (Shops.Money(), Clock.Safe(() => Inventories.ItemName(item.Top)));

    // Deconstructed first: BepInEx.Analyzers' Harmony003 reads a field of a value-type parameter as a write to it
    private static void Postfix(SellUIPanel __instance, int selectedAmount, IndexItem item, int itemValue, (int money, string name) __state)
    {
        var (moneyBefore, name) = __state;
        ShopWatch.Add("sold", Clock.Safe(() => __instance.m_ShopID), item, selectedAmount, itemValue, moneyBefore, name);
    }
}

[HarmonyPatch(typeof(InventoryManager), nameof(InventoryManager.DoBoughtItem))]
internal static class InventoryManager_DoBoughtItem_Patch
{
    private static void Postfix() => ShopWatch.BoughtEvents++;
}

[HarmonyPatch(typeof(InventoryManager), nameof(InventoryManager.DoSoldItem))]
internal static class InventoryManager_DoSoldItem_Patch
{
    private static void Postfix() => ShopWatch.SoldEvents++;
}

internal static class ShopWatch
{
    private static readonly List<object> s_Trades = new();
    internal static int Count;
    internal static int BoughtEvents;
    internal static int SoldEvents;

    internal static void Add(string kind, string shop, IndexItem item, int amount, int each, int moneyBefore, string name = null)
    {
        Count++;
        s_Trades.Add(new
        {
            n = Count,
            kind,
            shop,
            item = name ?? Clock.Safe(() => Inventories.ItemName(item.Top)),
            quantity = amount,
            each,
            total = amount * each,
            moneyBefore,
            moneyAfter = Shops.Money(),
            time = Json.R(Time.realtimeSinceStartup),
        });
        if (s_Trades.Count > 30)
        {
            s_Trades.RemoveAt(0);
        }
    }

    internal static List<object> Trades => s_Trades.ToList();
}

/// <summary>
/// POST /shop/open: walk up to a shopkeeper (the approach job, Use), run their dialogue to its shop choice and pick it;
/// done when the shop screen is open (state BuySell). GET /shop/job.
/// </summary>
internal sealed class ShopJob : MonoBehaviour
{
    public static ShopJob Instance { get; private set; }

    private bool m_Running;
    private string m_Phase = "idle";
    private string m_Error;
    private string m_Outcome;
    private float m_Start;
    private float m_End;
    private readonly List<string> m_Steps = new();
    private object m_Approach;
    private Coroutine m_Routine;
    private string m_Menus = "stop";
    private int m_Answered;

    private void Awake() => Instance = this;

    public string Phase => m_Phase;

    public bool Running => m_Running;

    private void Step(string text) => m_Steps.Add($"{Time.realtimeSinceStartup - m_Start:0.0}s {text}");

    public object Start(HttpRequest request)
    {
        if (m_Running)
        {
            throw new ApiException(409, "the shop job is already running: POST /shop/stop first");
        }

        if (Shops.Open())
        {
            return new { alreadyOpen = true, shop = Shops.Brief() };
        }

        if (!PlayerManager.TryGetActivePlayer(out Player player) || player == null)
        {
            throw new ApiException(409, "no active player: load a world first");
        }

        if (Approach.Instance.Running)
        {
            throw new ApiException(409, "the approach job is running: POST /player/approach/stop first");
        }

        string npc = request.Str("npc");
        string page = request.Str("page") ?? "buy";
        m_Menus = (request.Str("menus") ?? "stop").ToLowerInvariant();
        // Already talking to someone (a story line came first, or the caller started the talk): carry on from there
        bool talking = Modals.StateChain().Any(s => s.DebugName == "Dialogue");
        NPCHub keeper = talking ? null : FindKeeper(npc, player.transform.position, out string why) ?? throw new ApiException(409, why);
        m_Running = true;
        m_Phase = "running";
        m_Error = null;
        m_Outcome = null;
        m_Steps.Clear();
        m_Approach = null;
        m_Start = Time.realtimeSinceStartup;
        m_Answered = 0;
        m_Routine = StartCoroutine(Run(keeper, page, request.Bool("run", true), request.Float("timeout", 150f)));
        return Summary();
    }

    /// <summary>A shopkeeper at work now: by name, else the nearest. Says who runs which shop when none matches.</summary>
    internal static NPCHub FindKeeper(string name, Vector3 from, out string why)
    {
        why = null;
        List<(BuySellController shop, NPCHub hub)> keepers = Object.FindObjectsOfType<BuySellController>()
            .Where(c => c != null && c.isActiveAndEnabled && c.m_Shopkeepers != null)
            .SelectMany(c => c.m_Shopkeepers.Where(h => h != null && h.IsShopkeep).Select(h => (c, h)))
            .ToList();
        IEnumerable<(BuySellController shop, NPCHub hub)> pool = keepers;
        if (!string.IsNullOrEmpty(name))
        {
            pool = keepers.Where(k => (Clock.Safe(() => k.hub.NPCInfo?.Version?.DisplayNameLocalized) ?? k.hub.name).IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      k.hub.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      (k.shop.ShopNameID ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      (Shops.OwnerName(k.shop.ShopNameID) ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        NPCHub hub = pool.OrderBy(k => Autopilot.Flat(from, k.hub.transform.position)).Select(k => k.hub).FirstOrDefault();
        if (hub == null)
        {
            List<string> shops = Object.FindObjectsOfType<BuySellController>().Where(c => c != null && c.isActiveAndEnabled)
                .Select(c => $"{c.ShopNameID} (owner {Shops.OwnerName(c.ShopNameID)}): " +
                             (c.m_Shopkeepers != null && c.m_Shopkeepers.Any(h => h != null) ? "run by " + string.Join(", ", c.m_Shopkeepers.Where(h => h != null).Select(h => h.name)) : "nobody at work"))
                .ToList();
            why = (string.IsNullOrEmpty(name) ? "no shopkeeper is at work in the loaded world" : $"no shopkeeper at work matches '{name}'") +
                  ". A shop opens while its NPC's scenario has them work it (npc_find shows scenarios such as 'Work at Store'). Shops: " +
                  (shops.Count > 0 ? string.Join("; ", shops) : "none loaded");
        }

        return hub;
    }

    public object Stop()
    {
        if (m_Running)
        {
            Finish(null, "stopped by request");
        }

        return Summary();
    }

    private void Finish(string outcome, string error = null)
    {
        m_Running = false;
        m_End = Time.realtimeSinceStartup;
        m_Outcome = outcome;
        m_Error = error;
        m_Phase = error == null ? "done" : "failed";
        Step(error == null ? outcome : "failed: " + error);
        if (m_Routine != null)
        {
            StopCoroutine(m_Routine);
            m_Routine = null;
        }

        if (Approach.Instance.Running)
        {
            Approach.Instance.Stop();
        }
    }

    private IEnumerator Run(NPCHub keeper, string page, bool run, float timeout)
    {
        float deadline = Time.realtimeSinceStartup + Mathf.Clamp(timeout, 10f, 600f);
        string name = keeper != null ? Clock.Safe(() => keeper.NPCInfo?.Version?.DisplayNameLocalized) ?? keeper.name : "the NPC in the open dialogue";
        if (keeper != null)
        {
            Target target = new() { Kind = "npc", Name = name, Hub = keeper, Source = "shop" };
            Step($"walking up to {name}, who is working the shop");
            try
            {
                Approach.Instance.Begin(target, interact: true, tolerance: 0.7f, run: run, stuckSeconds: 8f, timeout: Mathf.Min(150f, timeout));
            }
            catch (ApiException e)
            {
                Finish(null, e.Message);
                yield break;
            }

            while (Approach.Instance.Running)
            {
                yield return null;
            }

            m_Approach = Approach.Instance.Summary();
        }
        else
        {
            Step("a dialogue is already open: carrying on to its shop choice");
        }

        // The dialogue: continue lines until the shop choices are on screen, then pick the page's
        int presses = 0;
        while (m_Running && Time.realtimeSinceStartup < deadline)
        {
            if (Shops.Open())
            {
                break;
            }

            DialoguePanel panel = Object.FindObjectsOfType<DialoguePanel>().FirstOrDefault(p => p.isActiveAndEnabled);
            if (panel == null)
            {
                if (presses == 0 && !Modals.StateChain().Any(s => s.DebugName == "Dialogue") && Time.realtimeSinceStartup - m_Start > 3f &&
                    !Approach.Instance.Pressed)
                {
                    Finish(null, $"no dialogue opened with {name}: {Approach.Instance.Message}");
                    yield break;
                }

                yield return null;
                continue;
            }

            List<(int index, string page, string text)> shopChoices = Shops.DialogueChoices();
            if (shopChoices.Count > 0)
            {
                (int index, string p, string text) = shopChoices.FirstOrDefault(c => c.page.StartsWith(page.Substring(0, 1), StringComparison.OrdinalIgnoreCase));
                if (text == null)
                {
                    (index, p, text) = shopChoices[0];
                }

                if (!TryContinue(index.ToString(), out string error))
                {
                    yield return Wait(0.2f);
                    continue;
                }

                Step($"picked the shop choice '{text}' ({p})");
                float until = Time.realtimeSinceStartup + 6f;
                while (!Shops.Open() && Time.realtimeSinceStartup < until)
                {
                    yield return null;
                }

                break;
            }

            // Lines before the menu: continue. A menu with no shop choice: a story conversation came first (an NPC's
            // first meeting), or the NPC is not shopkeeping now. {menus: first} answers it with its first choice (up to 5)
            List<DialogueResponseUI> choices = panel.m_Responses.Where(r => r != null && r.ResponseType != DialogueManager.ResponseType.Empty).ToList();
            if (panel.m_ResponsesEnabled && choices.Count > 0)
            {
                bool hasExit = panel.m_ExitResponse != null;
                if (m_Menus == "first" && m_Answered < 5 && !(hasExit && choices.Count <= 2 && m_Answered > 0))
                {
                    if (TryContinue("0", out _))
                    {
                        m_Answered++;
                        Step($"answered a menu with no shop choice with its first choice '{choices[0].Response}' (menus: first)");
                    }

                    yield return Wait(0.5f);
                    continue;
                }

                Finish(null, $"{name}'s dialogue offers no shop choice: " + string.Join(" | ", choices.Select(c => c.Response)) +
                             (hasExit ? " (it is their menu: the shop is only offered while they work it; dialogue_leave ends the talk)"
                                      : " (a story menu: answer it with dialogue_continue, then POST /shop/open again; or {menus: first})"));
                yield break;
            }

            if (TryContinue(null, out _))
            {
                presses++;
            }

            yield return Wait(0.25f);
        }

        if (!m_Running)
        {
            yield break;
        }

        if (!Shops.Open())
        {
            Finish(null, "the shop did not open" + (Time.realtimeSinceStartup >= deadline ? " (timed out)" : ""));
            yield break;
        }

        yield return Wait(0.3f);
        object brief = Shops.Brief();
        Finish($"the shop is open: {Shops.Screen()?.m_Controller?.ShopNameID}, page {Shops.Mode(Shops.Screen())}, money {Shops.Money()} (state BuySell)");
    }

    private static IEnumerator Wait(float seconds)
    {
        float until = Time.realtimeSinceStartup + seconds;
        while (Time.realtimeSinceStartup < until)
        {
            yield return null;
        }
    }

    private bool TryContinue(string choice, out string error)
    {
        error = null;
        try
        {
            JObject body = new();
            if (choice != null)
            {
                body["choice"] = choice;
            }

            HttpRequest request = new() { Body = body.ToString() };
            Dialogue.Continue(request);
            return true;
        }
        catch (ApiException e)
        {
            error = e.Message;
            return false;
        }
    }

    public object Summary() => new
    {
        running = m_Running,
        phase = m_Phase,
        outcome = m_Outcome,
        error = m_Error,
        elapsed = m_Phase == "idle" ? 0f : Json.R((m_Running ? Time.realtimeSinceStartup : m_End) - m_Start),
        shop = Shops.Brief(),
        approach = m_Running ? Approach.Instance.Summary() : m_Approach,
        steps = m_Steps.ToList(),
    };
}
