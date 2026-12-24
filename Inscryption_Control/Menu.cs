using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using DiskCardGame;
using GBC;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>The Kaycee's Mod menu: new run, continue, and everything on it by its label.</summary>
internal static class Menu
{
    public const string Scene = "Ascension_Configure";

    /// <summary>Seconds of the game the cursor rests on a deck or a challenge before the click: its cards or its rule appear, and whoever watches sees what is picked.</summary>
    private const float RestSeconds = 0.8f;

    private static AscensionMenuScreens Screens => Singleton<AscensionMenuScreens>.Instance;

    private static RunState SavedRun => AscensionSaveData.Data.currentRun is { playerLives: > 0 } run ? run : null;

    // ---- state ----

    /// <summary>The menu opens on the run's end without making it its current screen.</summary>
    public static bool AtRunEnd => Flow.InMenu && Screens.runEndScreen.activeInHierarchy;

    private static string ScreenName => AtRunEnd ? nameof(AscensionMenuScreens.Screen.RunEnd) : Screens.CurrentScreen.ToString();

    private static void ToStart()
    {
        if (ScreenName != nameof(AscensionMenuScreens.Screen.Start))
        {
            Screens.SwitchToScreen(AscensionMenuScreens.Screen.Start);
        }
    }

    private static List<MainInputInteractable> Clickable() => UnityEngine.Object.FindObjectsOfType<MainInputInteractable>()
        .Where(t => Clicks.CanClick(t) && (t.CursorSelectStarted != null || t.CursorSelectEnded != null || t is AscensionMenuBackButton or AscensionIconInteractable))
        .Where(t => t is not AscensionMenuBackButton || t.GetComponents<MainInputInteractable>().Length == 1) // the retry button carries a second one
        .OrderByDescending(t => Mathf.Round(t.transform.position.y * 10f)).ThenBy(t => t.transform.position.x).ToList();

    private static string Label(MainInputInteractable target)
    {
        switch (target)
        {
            case AscensionMenuBackButton:
                return "back";
            case not null when target.name == "RetryButton":
                return "retry with the same deck and challenges";
            case AscensionStarterDeckIcon deck:
                return deck.Unlocked ? $"starter deck: {DeckName(deck.Info)}" : "starter deck: locked";
            case AscensionIconInteractable icon when icon.Info != null:
                return icon.Unlocked ? $"challenge: {ChallengeName(icon.Info)}{(icon.activatedRenderer.enabled ? " (on)" : "")}" : "challenge: locked";
        }

        string text = string.Join(" ", target.GetComponentsInChildren<PixelText>().Select(t => Words.Clean(t.Text)).Where(t => !string.IsNullOrEmpty(t)));
        return text.Length > 0 ? text : Words.Split(target.name.Replace("(Clone)", ""));
    }

    public static Flow.Moment Moment()
    {
        string cursor = Clicks.CursorBlock();
        if (cursor != null)
        {
            return Flow.Moment.Wait("Menu", cursor);
        }

        int count = Clickable().Count;
        return count == 0 ? Flow.Moment.Wait("Menu", "the screen is opening") : Flow.Moment.Decide("Menu", "menu", $"{ScreenName}/{count}");
    }

    public static Dictionary<string, object> Describe(Glossary _)
    {
        AscensionSaveData data = AscensionSaveData.Data;
        List<MainInputInteractable> clickable = Clickable();
        HashSet<PixelText> onButtons = new(clickable.SelectMany(c => c.GetComponentsInChildren<PixelText>()));
        Dictionary<string, object> menu = new()
        {
            ["screen"] = ScreenName,
            ["options"] = clickable.Select(Label).ToArray(),
            ["text"] = UnityEngine.Object.FindObjectsOfType<PixelText>().Where(t => !onButtons.Contains(t) && t.isActiveAndEnabled)
                .OrderByDescending(t => t.transform.position.y).Select(t => Words.Clean(t.Text)).Where(t => !string.IsNullOrEmpty(t) && t.Trim('-', ' ').Length > 0).Distinct().Take(40).ToArray(),
            ["challengeLevel"] = data.challengeLevel,
        };
        menu["runInProgress"] = SavedRun == null ? null : new
        {
            regionNumber = SavedRun.regionTier + 1,
            candles = SavedRun.playerLives,
            teeth = SavedRun.currency,
            deck = SavedRun.playerDeck.Cards.Select(Cards.DeckName).ToArray(),
        };
        return menu;
    }

    // ---- what a run can start with ----

    private static List<AscensionStarterDeckIcon> DeckIcons => Screens.starterDeckSelectScreen.GetComponentInChildren<AscensionChooseStarterDeckScreen>(true).deckIcons;

    private static List<AscensionIconInteractable> ChallengeIcons => Screens.selectChallengesScreen.GetComponentInChildren<AscensionChallengeScreen>(true).icons;

    private static string DeckName(StarterDeckInfo deck) => Words.Clean(Localization.Translate(string.IsNullOrEmpty(deck.title) ? deck.name : deck.title));

    private static string ChallengeName(AscensionChallengeInfo challenge) => Words.Clean(Localization.Translate(challenge.title));

    private static bool Is(string wanted, params string[] names) => names.Any(n => n != null && Words.Key(n) == Words.Key(wanted));

    public static object Options()
    {
        RequireMenu();
        AscensionSaveData data = AscensionSaveData.Data;
        Glossary glossary = new();
        return new
        {
            challengeLevel = data.challengeLevel,
            pointsForLevel = AscensionSaveData.GetChallengePointsForLevel(data.challengeLevel),
            about = "winning a run with at least pointsForLevel challenge points raises the challenge level, which unlocks more decks and challenges",
            starterDecks = DeckIcons.Where(d => d.Info != null).Select(d => d.Unlocked
                ? (object)new { name = DeckName(d.Info), won = data.conqueredStarterDecks.Contains(d.Info.name), cards = d.Info.cards.Select(c => Cards.Describe(c, glossary)).ToArray() }
                : new { name = "locked" }).ToArray(),
            challenges = ChallengeIcons.Where(i => i.Info != null && i.Unlocked).GroupBy(i => i.Info.challengeType).Select(g => new
            {
                name = ChallengeName(g.First().Info),
                points = g.First().Info.pointValue,
                times = g.Count(),
                about = Words.Clean(Localization.Translate(g.First().Info.description)),
                won = data.conqueredChallenges.Contains(g.Key),
            }).ToArray(),
            lockedChallenges = ChallengeIcons.Count(i => i.Info != null && !i.Unlocked),
            rulebook = glossary.Entries,
        };
    }

    private static void RequireMenu()
    {
        if (!Flow.InMenu)
        {
            throw new ApiException(409, "not in the Kaycee's Mod menu (menu_open goes there)");
        }
    }

    // ---- moves ----

    public static object Click(HttpRequest request)
    {
        RequireMenu();
        List<MainInputInteractable> targets = Clickable();
        List<Choice> choices = targets.Select(t => new Choice { Kind = "menu", Label = Label(t), Act = () => Clicks.Click(t, Label(t)) }).ToList();
        return Choice.Pick(choices, request.Str("option"));
    }

    /// <summary>To the menu from wherever the game is, as "return to menu" in the pause menu does: the run stays as last saved, which is on arrival at the map.</summary>
    public static object Open()
    {
        if (Flow.InMenu)
        {
            return new { done = "already in the menu" };
        }

        GoToMenu();
        return new { done = "going to the menu; a run in progress is kept as it was on the map" };
    }

    public static void GoToMenu()
    {
        // The game saves on arrival at the map; one that waits there is that save, but for a new run's first map, which it has not saved yet
        if (Flow.AtTable && Flow.Run != null && Flow.Read() is { Phase: "Map", Awaiting: not null })
        {
            SaveManager.SaveToFile();
        }

        AudioController.Instance?.StopAllLoops();
        SceneLoader.Load(Scene);
        Time.timeScale = 1f;
        FrameLoopManager.Instance.SetIterationDisabled(disabled: false);
    }

    private static IEnumerator Until(Func<bool> condition, float seconds, Action<bool> result)
    {
        float deadline = Time.unscaledTime + seconds;
        while (Time.unscaledTime < deadline)
        {
            if (condition())
            {
                result(true);
                yield break;
            }

            yield return null;
        }

        result(false);
    }

    /// <summary>A screen is open and this on it can be clicked.</summary>
    private static bool Ready(AscensionMenuScreens.Screen screen, MainInputInteractable target) => Flow.InMenu && Screens.CurrentScreen == screen && Clicks.CanClick(target);

    public static IEnumerator Start(HttpRequest request, Action<HttpResponse> respond)
    {
        // Everything is checked before a run in progress is given up for it
        AscensionStarterDeckIcon deck = null;
        List<AscensionIconInteractable> challenges = new();
        AscensionStartScreen start = null;
        bool continues = false;
        try
        {
            if (Flow.AtTable && Flow.Run != null)
            {
                throw new ApiException(409, "a run is being played. menu_open returns to the menu and keeps it");
            }

            RequireMenu();
            start = Screens.startScreen.GetComponentInChildren<AscensionStartScreen>(true);
            string existing = request.Str("on_existing", "refuse");
            if (SavedRun != null)
            {
                switch (existing)
                {
                    case "continue":
                        continues = true;
                        break;
                    case "abandon":
                        break;
                    default:
                        throw new ApiException(409, $"a run is in progress (region {SavedRun.regionTier + 1}, {SavedRun.playerLives} candles, {SavedRun.playerDeck.Cards.Count} cards). " +
                                                    "Ask the user, then pass on_existing: 'continue' to go on with it, or 'abandon' to give it up for a new one (it counts as a loss)");
                }
            }

            if (!continues)
            {
                deck = FindDeck(request.Str("deck"));
                challenges = FindChallenges(request);
            }
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        if (continues)
        {
            yield return Continue(respond);
            yield break;
        }

        string failure = null;
        string commentary = null;
        IEnumerator Step(AscensionMenuScreens.Screen screen, Func<MainInputInteractable> target, string what, string thought = null, bool rests = false)
        {
            if (failure != null)
            {
                yield break;
            }

            bool ready = false;
            yield return Until(() => Ready(screen, target()), 15f, r => ready = r);
            if (!ready)
            {
                failure = $"{what}: the menu is at {(Flow.InMenu ? Screens.CurrentScreen.ToString() : "no screen")} and it cannot be clicked";
                yield break;
            }

            if (thought != null)
            {
                commentary = Commentary.Think(thought) ?? commentary;
            }

            if (rests)
            {
                target().CursorEnter();
                yield return new WaitForSeconds(RestSeconds);
                yield return new WaitForSecondsRealtime(Commentary.Reading);
            }

            try
            {
                Clicks.Click(target(), what, entered: rests);
            }
            catch (Exception e)
            {
                failure = e.Message;
            }
        }

        Commentary.Clear();
        ToStart();
        bool confirm = SavedRun != null;
        yield return Step(AscensionMenuScreens.Screen.Start, () => start.newRunText, "new run");
        if (confirm)
        {
            yield return Step(AscensionMenuScreens.Screen.NewRunConfirm, () => start.newRunConfirmButton, "give up the old run");
        }

        string why = request.Str("deck_thought", "");
        if (AscensionUnlockSchedule.NumStarterDecksUnlocked(AscensionSaveData.Data.challengeLevel) <= 1)
        {
            commentary = Commentary.Think(why); // no screen to pick one
        }
        else
        {
            yield return Step(AscensionMenuScreens.Screen.StarterDeckSelect, () => deck, "the starter deck", why, rests: true);
        }

        AscensionChallengeScreen screen = Screens.selectChallengesScreen.GetComponentInChildren<AscensionChallengeScreen>(true);
        string about = request.Str("challenges_thought", "");
        foreach (AscensionIconInteractable challenge in challenges)
        {
            yield return Step(AscensionMenuScreens.Screen.SelectChallenges, () => challenge, ChallengeName(challenge.Info), about, rests: true);
            about = null;
        }

        TestAids.SeedNextRun(request.Has("seed") ? request.Int("seed", 0) : null);
        bool enough = false;
        if (failure == null)
        {
            yield return Until(() => Ready(AscensionMenuScreens.Screen.SelectChallenges, screen.continueButton), 15f, r => enough = r);
            enough = AscensionSaveData.Data.ChallengeLevelIsMet() || AscensionSaveData.Data.challengeLevel > 12;
        }

        yield return Step(AscensionMenuScreens.Screen.SelectChallenges, () => screen.continueButton, "start the run", about, rests: true);
        if (!enough)
        {
            AscensionChallengeConfirmScreen lower = Screens.selectChallengesConfirmScreen.GetComponentInChildren<AscensionChallengeConfirmScreen>(true);
            yield return Step(AscensionMenuScreens.Screen.SelectChallengesConfirm, () => lower.continueButton, "start with fewer challenge points than the level asks");
        }

        if (failure != null)
        {
            TestAids.SeedNextRun(null);
            respond(HttpResponse.Error(409, $"no run started: {failure}"));
            yield break;
        }

        respond(HttpResponse.Json(new
        {
            done = $"started a run with the {DeckName(deck.Info)} deck" + (challenges.Count > 0 ? " and " + string.Join(", ", challenges.Select(c => ChallengeName(c.Info))) : ", no challenges"),
            countsForLevel = enough,
            commentary,
        }));
    }

    public static IEnumerator Continue(Action<HttpResponse> respond)
    {
        AscensionStartScreen start = null;
        string failure = null;
        try
        {
            RequireMenu();
            if (SavedRun == null)
            {
                throw new ApiException(409, "no run to continue (run_start)");
            }

            start = Screens.startScreen.GetComponentInChildren<AscensionStartScreen>(true);
            ToStart();
        }
        catch (ApiException e)
        {
            failure = e.Message;
        }

        if (failure == null)
        {
            bool ready = false;
            yield return Until(() => Ready(AscensionMenuScreens.Screen.Start, start.continueRunText), 15f, r => ready = r);
            failure = ready ? null : "'continue' cannot be clicked";
        }

        if (failure == null)
        {
            try
            {
                Clicks.Click(start.continueRunText, "continue");
            }
            catch (ApiException e)
            {
                failure = e.Message;
            }
        }

        respond(failure == null ? HttpResponse.Json(new { done = "continuing the run" }) : HttpResponse.Error(409, failure));
    }

    private static AscensionStarterDeckIcon FindDeck(string wanted)
    {
        List<AscensionStarterDeckIcon> unlocked = DeckIcons.Where(d => d.Info != null && d.Unlocked).ToList();
        string names = string.Join(", ", unlocked.Select(d => DeckName(d.Info)));
        return string.IsNullOrEmpty(wanted)
            ? unlocked.FirstOrDefault() ?? throw new ApiException(409, "no starter deck is unlocked")
            : unlocked.Find(d => Is(wanted, d.Info.name, d.Info.title, DeckName(d.Info))) ??
              (unlocked.Count(d => Words.Key(DeckName(d.Info)).Contains(Words.Key(wanted))) == 1 ? unlocked.Find(d => Words.Key(DeckName(d.Info)).Contains(Words.Key(wanted))) : null) ?? throw new ApiException(404, $"no unlocked starter deck '{wanted}'. Unlocked: {names}");
    }

    private static List<AscensionIconInteractable> FindChallenges(HttpRequest request)
    {
        List<AscensionIconInteractable> found = new();
        if (!request.Has("challenges"))
        {
            return found;
        }

        Newtonsoft.Json.Linq.JToken given = request.Json["challenges"];
        IEnumerable<string> wanted = given is Newtonsoft.Json.Linq.JArray array ? array.Select(t => t.ToString()) : given.ToString().Split([','], StringSplitOptions.RemoveEmptyEntries);
        List<AscensionIconInteractable> icons = ChallengeIcons.Where(i => i.Info != null && i.Unlocked && i.clickable).ToList();
        foreach (string name in wanted)
        {
            AscensionIconInteractable icon = icons.Find(i => !found.Contains(i) && Is(name, ChallengeName(i.Info), i.Info.title, i.Info.challengeType.ToString()));
            found.Add(icon != null ? icon : throw new ApiException(404, $"no unlocked challenge '{name.Trim()}' (or it is named more often than it exists). Unlocked: {string.Join(", ", icons.Select(i => ChallengeName(i.Info)).Distinct())}"));
        }

        return found;
    }

    /// <summary>Every starter deck, challenge, card and item that levels and finds unlock.</summary>
    public static object UnlockAll()
    {
        RequireMenu();
        AscensionSaveData data = AscensionSaveData.Data;
        data.challengeLevel = Math.Max(data.challengeLevel, 13);
        data.itemUnlockEvents ??= new List<StoryEvent>();
        foreach (StoryEvent item in AscensionStoryAndProgressFlags.ITEM_UNLOCK_EVENTS.Where(e => !data.itemUnlockEvents.Contains(e)))
        {
            data.itemUnlockEvents.Add(item);
        }

        SaveManager.SaveToFile(saveActiveScene: false);
        GoToMenu();
        return new { done = $"unlocked every starter deck, challenge, card and item of Kaycee's Mod in this save (challenge level {data.challengeLevel}); the menu reopens" };
    }
}
