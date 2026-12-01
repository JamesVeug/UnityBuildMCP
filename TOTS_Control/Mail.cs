using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TotS;
using TotS.Character.NPCCharacter;
using TotS.Data;
using TotS.Inventory;
using TotS.Items;
using TotS.Mail;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using WW;
using Object = UnityEngine.Object;

namespace UnityMcp.Control;

/// <summary>
/// Mail (<see cref="MailManager"/>, a static instance): letters arrive Queued and are delivered when the date changes
/// (the next morning), or at once for "instant" mail. Use on the player's <see cref="Mailbox"/> opens the mailbox screen
/// (state <c>Mailbox</c> &gt; <c>MailInspection</c>, <see cref="MailboxUIScreen"/>). A letter's first pick reads it
/// (<c>MailboxUIScreen.ReadMail</c>: points and unlocks are awarded), the second claims its items
/// (<c>ClaimMail</c>; refused with the game's "backpack full" message when they do not fit). Back closes it on release.
/// Read and claimed letters are archived at the next delivery.
/// </summary>
internal static class Mail
{
    internal static MailManager Manager()
    {
        if (MailManager.Instance == null)
        {
            throw new ApiException(409, "no mail manager: load a world first");
        }

        MailEvents.Hook();
        return MailManager.Instance;
    }

    internal static MailboxUIScreen Screen() => Object.FindObjectsOfType<MailboxUIScreen>().FirstOrDefault(s => s != null && s.isActiveAndEnabled);

    private static string NpcName(string id)
    {
        try
        {
            NPCConfig npc = Singleton<NPCManager>.Instance.GetNPCID(id);
            return npc != null ? Quests.Localize(npc.DisplayNameKey) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>A text key localised, with the letter's variables resolved as its LocalizedText does (keys lower-cased).</summary>
    private static string Text(string key, Dictionary<string, ArticyExtensions.VariableValue> variables = null)
    {
        string text = Quests.Localize(key);
        if (text == null)
        {
            return null;
        }

        try
        {
            Dictionary<string, ArticyExtensions.VariableValue> lower = variables?.ToDictionary(p => p.Key.ToLowerInvariant(), p => p.Value) ?? new Dictionary<string, ArticyExtensions.VariableValue>();
            return Clean(ArticyExtensions.ResolveWithVariables(text, lower));
        }
        catch (Exception)
        {
            return Clean(text);
        }
    }

    private static string Clean(string text) =>
        text == null ? null : System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(text, @"<br\s*/?>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "<.*?>", string.Empty).Trim();

    private static object Items(Dictionary<Variation, int> items) =>
        items?.Select(kv => new
        {
            name = Inventories.ItemName(kv.Key.ItemType) ?? kv.Key.ItemType?.name,
            count = kv.Value,
            quality = kv.Key.HasQuality ? kv.Key.Quality : (int?)null,
        }).ToList();

    /// <summary>A letter: who sent it, title, text, attachments and its state.</summary>
    internal static object Describe(IMail mail, bool body = true)
    {
        MailManager.MailParams p = mail.MailParams;
        mail.GetMailContent(out string contentKey, out Dictionary<string, ArticyExtensions.VariableValue> variables);
        RewardsManager.UnclaimedReward reward = (mail as MailManager.MailItem)?.m_Reward;
        Dictionary<Inventory, int> trash = null;
        if (mail.AwaitingClaim && !mail.CanClaim && reward != null)
        {
            trash = Cutscenes.Safe(() => reward.GetNumberOfItemStacksToTrash());
        }

        return new
        {
            id = p.m_MailID,
            title = Text(p.m_MailTitleID) ?? p.m_MailTitleID,
            from = NpcName(p.m_MailSenderID) ?? p.m_MailSenderID,
            senderId = p.m_MailSenderID,
            category = p.m_MailCategoryID,
            sent = $"{p.m_MailSentDate} {Text(p.m_MailSentSeason) ?? p.m_MailSentSeason}",
            state = mail.MailState.ToString(),
            read = mail.MailState is MailState.ActiveRead or MailState.Archived,
            attachments = Items(mail.GetClaimableItems()),
            awaitingClaim = mail.AwaitingClaim,
            canClaim = mail.AwaitingClaim ? mail.CanClaim : (bool?)null,
            claimProblem = mail.AwaitingClaim && !mail.CanClaim
                ? "its items do not fit: " + (trash != null && trash.Count > 0 ? string.Join(", ", trash.Select(kv => $"{kv.Key?.ID}: {kv.Value} stack(s) too many")) : "no room") + " (the game says 'backpack full')"
                : null,
            reward = reward != null ? new { key = reward.RewardKey, giver = reward.RewardGiverRelationshipKey } : null,
            unlocks = mail.HasUnlockIDs,
            archivable = mail.Archivable,
            text = body ? Text(contentKey, variables) ?? contentKey : null,
            signoff = body ? Text(p.m_MailSignoffID) : null,
        };
    }

    // ---- GET /mail ----

    public static object Describe(HttpRequest request)
    {
        MailManager manager = Manager();
        bool all = request.Bool("all", false);
        bool body = request.Bool("text", true);
        int limit = request.Int("limit", 30);
        MailboxUIScreen screen = Screen();
        return new
        {
            unread = manager.CheckForUnreadMail(),
            awaitingClaim = manager.TotalMailWithRewards(),
            // In the mailbox now, newest first (as the mailbox lists them)
            active = manager.m_ActiveMail.AsEnumerable().Reverse().Take(limit).Select(m => Describe(m, body)).ToList(),
            // Sent but not delivered yet: they arrive with the next date change (sleep, or debug_next_day)
            queued = manager.m_QueuedMail.Take(limit).Select(m => Describe(m, all && body)).ToList(),
            archivedCount = manager.m_ArchivedMail.Count,
            archived = all ? manager.m_ArchivedMail.AsEnumerable().Reverse().Take(limit).Select(m => Describe(m, body)).ToList() : null,
            lastDelivery = manager.m_LastDeliveryDate,
            mailboxes = Mailboxes(),
            screen = DescribeScreen(screen),
            gameState = Modals.StateChain().LastOrDefault()?.DebugName,
            history = MailEvents.Recent(),
        };
    }

    private static object Mailboxes()
    {
        Vector3? from = PlayerManager.TryGetActivePlayer(out Player player) && player != null ? player.transform.position : null;
        return Object.FindObjectsOfType<Mailbox>().Where(b => b != null && b.isActiveAndEnabled)
            .OrderBy(b => from.HasValue ? Vector3.Distance(from.Value, b.transform.position) : 0f)
            .Select(b => new
            {
                name = b.name,
                path = Json.Path(b.transform),
                position = Json.V(b.transform.position),
                distance = from.HasValue ? Json.R(Vector3.Distance(from.Value, b.transform.position)) : (float?)null,
                newMailFlag = b.m_NewMailIndicator != null && b.m_NewMailIndicator.activeSelf,
                blocked = Targets.InteractableProblem(b.transform),
            }).ToList();
    }

    private static IEnumerable<string> Persistent(UnityEventBase e)
    {
        for (int i = 0; e != null && i < e.GetPersistentEventCount(); i++)
        {
            Object target = e.GetPersistentTarget(i);
            yield return (target != null ? target.GetType().Name : "null") + "." + e.GetPersistentMethodName(i);
        }
    }

    /// <summary>The letter cells on the open screen, in screen order (top first).</summary>
    private static List<MailListUIItem> Cells(MailboxUIScreen screen) =>
        screen == null ? new List<MailListUIItem>() :
            screen.GetComponentsInChildren<MailListUIItem>().Where(c => c.isActiveAndEnabled && c.MailItem != null && c.m_HasMailContainer != null && c.m_HasMailContainer.activeSelf)
                .OrderByDescending(c => c.transform.position.y).ThenBy(c => c.transform.position.x).ToList();

    private static object DescribeScreen(MailboxUIScreen screen)
    {
        if (screen == null)
        {
            return null;
        }

        List<MailListUIItem> cells = Cells(screen);
        MailListUIItem first = cells.FirstOrDefault();
        EventTrigger trigger = first != null ? first.Button.GetComponent<EventTrigger>() : null;
        return new
        {
            open = true,
            showing = screen.m_CurrentDisplayState.ToString(),
            selected = screen.m_SelectedMailUIItem,
            letters = cells.Select(c => new
            {
                id = c.MailItem.MailParams.m_MailID,
                title = Text(c.MailItem.MailParams.m_MailTitleID),
                state = c.MailItem.MailState.ToString(),
                awaitingClaim = c.MailItem.AwaitingClaim,
                selected = EventSystem.current != null && EventSystem.current.currentSelectedGameObject == c.Button.gameObject,
            }).ToList(),
            emptyMessage = screen.m_MailboxEmptyMessage != null && screen.m_MailboxEmptyMessage.activeSelf,
            backpackFullMessage = screen.m_BackpackFullMessage != null && screen.m_BackpackFullMessage.activeSelf,
            // What a letter's button runs (from the prefab): a click and a pad submit both read, then claim
            wiring = first == null ? null : new
            {
                onClick = Persistent(first.Button.onClick).ToList(),
                eventTrigger = trigger?.triggers?.Select(t => new { eventId = t.eventID.ToString(), calls = Persistent(t.callback).ToList() }).ToList(),
            },
        };
    }

    // ---- POST /mail/open ----

    /// <summary>Walk up to the nearest mailbox and press Use (the approach job; poll GET /player/approach).</summary>
    public static object Open(HttpRequest request)
    {
        if (Screen() != null)
        {
            return new { alreadyOpen = true, mail = Describe(request) };
        }

        Manager();
        if (!PlayerManager.TryGetActivePlayer(out Player player) || player == null)
        {
            throw new ApiException(409, "no active player: load a world first");
        }

        if (Approach.Instance.Running)
        {
            throw new ApiException(409, "the approach job is running: POST /player/approach/stop first");
        }

        string name = request.Str("name");
        Mailbox box = Object.FindObjectsOfType<Mailbox>()
            .Where(b => b != null && b.isActiveAndEnabled && (name == null || Json.Path(b.transform).IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0))
            .OrderBy(b => Autopilot.Flat(player.transform.position, b.transform.position))
            .FirstOrDefault() ?? throw new ApiException(404, "no mailbox is loaded" + (name != null ? $" matching '{name}'" : "") + " (the player's mailbox is by their home: walk or warp there first)");

        string blocked = Targets.InteractableProblem(box.transform);
        if (blocked != null && !request.Bool("force", false))
        {
            throw new ApiException(409, $"the mailbox cannot be used now: {blocked}. {{force: true}} walks up and tries anyway");
        }

        Target target = new() { Kind = "object", Name = box.name, Transform = box.transform, Source = "mailbox" };
        Approach.Instance.Begin(target, interact: true, tolerance: 0.7f, run: request.Bool("run", true), stuckSeconds: 8f, timeout: request.Float("timeout", 150f));
        return Approach.Instance.Describe();
    }

    // ---- POST /mail/read ----

    /// <summary>
    /// On the open mailbox screen: read each letter (or those matching {mail}) with the cell's own pick, and claim its
    /// items with a second pick ({claim: true}). A letter whose items do not fit is picked once more so the game shows its
    /// "backpack full" message, and reported. Letters not on screen (more than the list shows) are read through the screen's
    /// ReadMail / ClaimMail.
    /// </summary>
    public static IEnumerator Read(HttpRequest request, Action<HttpResponse> respond)
    {
        MailboxUIScreen screen = Screen();
        if (screen == null)
        {
            respond(HttpResponse.Error(409, "the mailbox screen is not open: POST /mail/open (Use on the mailbox) first"));
            yield break;
        }

        string match = request.Str("mail");
        bool claim = request.Bool("claim", true);
        float deadline = Time.realtimeSinceStartup + Mathf.Clamp(request.Float("timeout", 20f), 1f, 25f);
        int inventoryBefore = InventoryWatch.Instance.Version;
        QuestWatch.Instance.Refresh();
        int questsBefore = QuestWatch.Instance.TrackerVersion;
        List<string> steps = new();
        List<object> read = new();
        List<object> claimed = new();
        List<object> notClaimed = new();

        if (screen.m_CurrentDisplayState != MailboxUIScreen.DisplayState.ActiveMail)
        {
            screen.OnCycleCategoryLeft();
            steps.Add("switched to the letters tab");
            yield return null;
        }

        bool Matches(IMail m) =>
            match == null ||
            string.Equals(m.MailParams.m_MailID, match, StringComparison.OrdinalIgnoreCase) ||
            (Text(m.MailParams.m_MailTitleID) ?? "").IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0 ||
            (NpcName(m.MailParams.m_MailSenderID) ?? m.MailParams.m_MailSenderID ?? "").IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0;

        // Newest first, as listed
        List<IMail> letters = Manager().ActiveMail.AsEnumerable().Reverse().Where(Matches).ToList();
        if (letters.Count == 0)
        {
            respond(HttpResponse.Json(new
            {
                read, claimed, notClaimed,
                note = match != null ? $"no letter in the mailbox matches '{match}'" : "the mailbox is empty",
                mail = Manager().ActiveMail.Select(m => Describe(m, false)).ToList(),
                steps,
            }));
            yield break;
        }

        foreach (IMail mail in letters)
        {
            if (Time.realtimeSinceStartup > deadline)
            {
                steps.Add("timed out: letters left unread");
                break;
            }

            string title = Text(mail.MailParams.m_MailTitleID) ?? mail.MailParams.m_MailID;
            MailListUIItem cell = Cells(screen).FirstOrDefault(c => c.MailItem == mail);

            // Select it as the pad's navigation would: the screen shows it (SelectMail)
            if (cell != null)
            {
                Game(() => EventSystem.current.SetSelectedGameObject(cell.Button.gameObject), "select", steps);
                yield return null;
                if (screen.m_SelectedMailUIItem < 0 || screen.m_MailListGrid.GetElementAt(screen.m_SelectedMailUIItem)?.IndexItem != mail)
                {
                    Game(cell.OnSelect, "OnSelect", steps);
                    yield return null;
                }
            }

            if (mail.MailState == MailState.ActiveUnread)
            {
                // What the letter's button runs (onClick → OnPick): unread → ReadMail
                Game(cell != null ? cell.OnPick : () => screen.ReadMail(mail), $"reading '{title}'", steps);
                steps.Add($"read '{title}'" + (cell == null ? " (not on screen: MailboxUIScreen.ReadMail)" : ""));
                for (int i = 0; i < 15; i++)
                {
                    yield return null; // the envelope opens
                }
            }
            else
            {
                steps.Add($"'{title}' was already read");
            }

            read.Add(Describe(mail));

            if (claim && mail.AwaitingClaim)
            {
                object items = Items(mail.GetClaimableItems());
                bool fits = mail.CanClaim;
                // Read → ClaimMail; refused with the game's 'backpack full' message when the items do not fit
                Game(cell != null ? cell.OnPick : () => screen.ClaimMail(mail), $"claiming '{title}'", steps);

                for (int i = 0; i < 10; i++)
                {
                    yield return null;
                }

                if (!mail.AwaitingClaim)
                {
                    claimed.Add(new { id = mail.MailParams.m_MailID, title, items });
                    steps.Add($"claimed the items of '{title}'");
                }
                else
                {
                    bool message = screen.m_BackpackFullMessage != null && screen.m_BackpackFullMessage.activeSelf;
                    notClaimed.Add(new { id = mail.MailParams.m_MailID, title, items, why = Describe(mail, false), gameShowedBackpackFull = message });
                    steps.Add($"could not claim '{title}'" + (fits ? "" : ": its items do not fit") + (message ? " (the game shows 'backpack full')" : ""));
                }
            }

            yield return new WaitForSecondsRealtime(0.25f);
        }

        QuestWatch.Instance.Refresh();
        respond(HttpResponse.Json(new
        {
            read,
            claimed,
            notClaimed,
            inventoryChanges = InventoryWatch.Instance.Since(inventoryBefore),
            questsChanged = QuestWatch.Instance.TrackerVersion != questsBefore,
            unreadLeft = Manager().CheckForUnreadMail(),
            awaitingClaimLeft = Manager().TotalMailWithRewards(),
            steps,
        }));
    }

    /// <summary>
    /// Calls into the game's UI. Its ReadMail ends by refreshing every cell's indicators, and the empty placeholder cells
    /// (the list always shows six) throw a NullReferenceException there (MailListUIItem.UpdateMailStateIndicators): the
    /// letter is read by then. A real click logs the same exception (UnityEvent catches it); here it is noted and the run goes on.
    /// </summary>
    private static void Game(Action call, string what, List<string> steps)
    {
        try
        {
            call();
        }
        catch (Exception e)
        {
            string where = e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("TotS."))?.Trim();
            steps.Add($"the game threw {e.GetType().Name} while {what}" + (where != null ? $" ({where})" : "") + "; carried on");
        }
    }

    // ---- POST /mail/close ----

    /// <summary>Close the mailbox as the player does: a tap of MailboxUI/Back on the pad (it fires on release); the screen's OnBack if that did not close it.</summary>
    public static IEnumerator Close(HttpRequest request, Action<HttpResponse> respond)
    {
        if (Screen() == null && !Modals.StateChain().Any(s => s.DebugName == "Mailbox"))
        {
            respond(HttpResponse.Json(new { closed = true, already = true, gameState = Modals.StateChain().LastOrDefault()?.DebugName }));
            yield break;
        }

        string how = "MailboxUI/Back (pad B, released)";
        VirtualGamepad.Instance.Tap("MailboxUI/Back", 0.1f);
        float until = Time.realtimeSinceStartup + 2.5f;
        while (Time.realtimeSinceStartup < until && Modals.StateChain().Any(s => s.DebugName == "Mailbox"))
        {
            yield return null;
        }

        if (Modals.StateChain().Any(s => s.DebugName == "Mailbox"))
        {
            MailboxUIScreen screen = Screen();
            if (screen != null)
            {
                screen.OnBack(); // what Back runs: MailManager.CloseMailState
                how = "MailboxUIScreen.OnBack (the pad's Back did not close it)";
            }
            else
            {
                Manager().CloseMailState();
                how = "MailManager.CloseMailState";
            }

            for (int i = 0; i < 30 && Modals.StateChain().Any(s => s.DebugName == "Mailbox"); i++)
            {
                yield return null;
            }
        }

        bool closed = !Modals.StateChain().Any(s => s.DebugName == "Mailbox");
        respond(HttpResponse.Json(new { closed, how, gameState = Modals.StateChain().LastOrDefault()?.DebugName }, closed ? 200 : 409));
    }

    // ---- test aids: GET /debug/mail, POST /debug/mail ----

    public static object DebugList(HttpRequest request)
    {
        MailManager manager = Manager();
        string name = request.Str("name");
        int limit = request.Int("limit", 40);
        List<MailDatabase.MailDatabaseEntry> entries = (manager.m_MailDatabase?.Entries ?? Enumerable.Empty<MailDatabase.MailDatabaseEntry>()).ToList();
        IEnumerable<MailDatabase.MailDatabaseEntry> matches = entries.Where(e => name == null ||
                                                                                 (e.Mail_ID ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                                                 (e.Sender_ID ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                                                 (Text(e.Title_ID) ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
        List<MailDatabase.MailDatabaseEntry> list = matches.ToList();
        return new
        {
            total = entries.Count,
            matching = list.Count,
            mail = list.Take(limit).Select(e => new
            {
                id = e.Mail_ID,
                title = Text(e.Title_ID),
                from = NpcName(e.Sender_ID) ?? e.Sender_ID,
                category = e.Mail_Category,
                instant = e.Is_Instant_Mail,
                reward = e.HasReward ? e.Reward_ID : null,
            }).ToList(),
            note = "debug_mail {mail} queues one (MailManager.QueueGenericMail; a reward letter queues its reward too). Instant mail arrives at once, the rest at the next date change, or now with {deliver: true}",
        };
    }

    /// <summary>
    /// TEST AID (changes the save): queue a letter by its id (MailManager.QueueGenericMail, as InventoryDebugPanel's
    /// "send mail letter"); {reward, giver} mails a copy of a reward the way a giver does when the backpack is full
    /// (RewardsManager.QueueReward, then QueueRewardMail with the giver's overflow letter, as RewardDeliveryGameState);
    /// {deliver: true} delivers the queued letters now (MailManager.DeliverAllQueuedMail, what the next morning does).
    /// </summary>
    public static object DebugSend(HttpRequest request)
    {
        MailManager manager = Manager();
        List<string> done = new();
        string id = request.Str("mail");
        if (id != null)
        {
            MailDatabase.MailDatabaseEntry entry = manager.m_MailDatabase.GetEntry(id) ??
                                                   manager.m_MailDatabase.Entries.FirstOrDefault(e => string.Equals(e.Mail_ID, id, StringComparison.OrdinalIgnoreCase)) ??
                                                   throw new ApiException(404, $"no letter '{id}' in the mail database (GET /debug/mail lists them)");
            manager.QueueGenericMail(entry.Mail_ID);
            done.Add($"queued '{entry.Mail_ID}'" + (entry.Is_Instant_Mail ? " (instant: in the mailbox now)" : " (arrives at the next date change)") + (entry.HasReward ? $", with reward {entry.Reward_ID}" : ""));
        }

        string rewardKey = request.Str("reward");
        if (rewardKey != null)
        {
            string giver = request.Str("giver") ?? throw new ApiException(400, "give {giver} (an NPC id, e.g. Old_Noakes) with {reward}");
            NPCConfig npc = Singleton<NPCManager>.Instance.GetNPCID(giver) ?? throw new ApiException(404, $"no NPC '{giver}'");
            string overflow = npc.MailKeys.MailOverflowKey;
            if (string.IsNullOrEmpty(overflow))
            {
                throw new ApiException(409, $"{giver} has no overflow letter (MailKeys.MailOverflowKey)");
            }

            RewardsManager rewards = Singleton<RewardsManager>.Instance;
            if (rewards.GetReward(rewardKey) == null)
            {
                throw new ApiException(404, $"no reward '{rewardKey}' in the rewards database (GET /debug/rewards lists the keys)");
            }

            rewards.QueueReward(rewardKey, giver, allowOverrideShowPrompt: true, showPrompt: true, out RewardsManager.UnclaimedReward reward);
            manager.QueueRewardMail(overflow, reward);
            MailDatabase.MailDatabaseEntry entry = manager.m_MailDatabase.GetEntry(overflow);
            done.Add($"mailed reward '{rewardKey}' from {giver} in letter '{overflow}'" + (entry != null && entry.Is_Instant_Mail ? " (instant)" : " (arrives at the next date change)"));
        }

        if (request.Bool("deliver", false))
        {
            int queued = manager.m_QueuedMail.Count;
            manager.DeliverAllQueuedMail();
            done.Add($"delivered {queued} queued letter(s) now");
        }

        if (done.Count == 0)
        {
            throw new ApiException(400, "give {mail} (a letter id), {reward, giver}, and/or {deliver: true}");
        }

        return new { done, unread = manager.CheckForUnreadMail(), active = manager.m_ActiveMail.Count, queued = manager.m_QueuedMail.Count };
    }
}

/// <summary>Letters read and the mailbox closed, from the game's own events (MailRead, MailClosed); hooked every frame the manager exists.</summary>
internal sealed class MailEvents : MonoBehaviour
{
    private static readonly List<object> s_Recent = new();
    private static MailManager s_Hooked;

    private void Update() => Hook();

    /// <summary>Hooks the manager's events once per manager instance.</summary>
    internal static void Hook()
    {
        MailManager manager = MailManager.Instance;
        if (manager == null || manager == s_Hooked)
        {
            return;
        }

        s_Hooked = manager;
        manager.MailRead += item => Add("read", item?.MailParams.m_MailID);
        manager.MailClosed += unread => Add("closed", unread ? "unread mail left" : null);
    }

    private static void Add(string what, string detail)
    {
        s_Recent.Insert(0, new { what, detail, time = Json.R(Time.realtimeSinceStartup) });
        if (s_Recent.Count > 20)
        {
            s_Recent.RemoveAt(s_Recent.Count - 1);
        }
    }

    internal static List<object> Recent()
    {
        Hook();
        return s_Recent.ToList();
    }
}
