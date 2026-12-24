using System;
using System.Collections;
using DiskCardGame;

namespace UnityMcp.Control;

/// <summary>The game's routes. An action answers as soon as it is made; /wait then says when the next decision is there.</summary>
internal static class Api
{
    public static void Register(Router router, MainThread mainThread)
    {
        void Runs(string path, string description, Func<HttpRequest, Action<HttpResponse>, IEnumerator> run) =>
            router.Add("POST", path, description, (request, respond) => mainThread.Run(run(request, respond)));

        router.Add("GET", "/state", "Where the game is, what it waits for, and what is on the table. {rules: true} adds the rulebook's words for the sigils shown",
            r => State.Describe(r.Bool("rules", true)));
        router.Add("GET", "/wait", "Answers once the game waits for the next decision, or after {timeout: 20} s (max 25) with what it is busy with; 'said' is the dialogue since line {since}",
            (request, respond) => mainThread.Run(Flow.WhenReady(request, respond)));
        router.Add("GET", "/dialogue", "The last {count: 20} lines that were said", r => Dialogue.Last(r.Int("count", 20)));
        router.Add("GET", "/run", "The run in full: deck, items, boons, totem, challenges", _ =>
        {
            if (Flow.Run == null)
            {
                throw new ApiException(409, "no run");
            }

            Glossary glossary = new();
            System.Collections.Generic.Dictionary<string, object> run = State.Run(glossary, full: true);
            run["rulebook"] = glossary.Entries;
            return run;
        });
        router.Add("GET", "/rulebook", "The rulebook: without {name} the list of its entries, with it the entries whose name contains it", Rulebook.Look);

        router.Add("GET", "/menu/options", "What a run can start with: starter decks and challenges, unlocked and not", _ => Menu.Options());
        router.Add("POST", "/menu/click", "Click an option of the menu's screen by its label: {option}", Menu.Click);
        router.Add("POST", "/menu/open", "Go to the Kaycee's Mod menu from anywhere; a run in progress is kept as it was on the map", _ => Menu.Open());
        router.Add("POST", "/menu/unlock_all", "Unlock everything of Kaycee's Mod in this save", _ => Menu.UnlockAll());
        Runs("/run/start", "Start a run: {deck, challenges: [], on_existing: refuse|continue|abandon, seed (TEST AID)}", Menu.Start);
        Runs("/run/continue", "Continue the run in progress", (_, respond) => Menu.Continue(respond));

        router.Add("POST", "/map/go", "Take a path: {choice} (number or kind) or {node}", Map.Go);
        router.Add("POST", "/event/choose", "Choose in the event at hand: {choice} (number or label)", Events.Choose);

        router.Add("POST", "/battle/draw", "Draw this turn's card: {from: deck|squirrels}", Battle.Draw);
        Runs("/battle/play_card", "Play a card: {card (number or name), slot: 1-4, sacrifices: [slots]}", Battle.Play);
        Runs("/battle/use_item", "Use an item: {item, target: slot, side: yours|opponent}", Battle.UseItem);
        router.Add("POST", "/battle/activate_sigil", "Click an activated sigil on a card in play: {slot: 1-4, sigil: its name when the card has several}", Sigils.Activate);
        router.Add("POST", "/battle/end_turn", "Ring the bell", _ => Battle.EndTurn());
        router.Add("POST", "/battle/choose", "Answer a pending choice: {choice}", Battle.Choose);
        router.Add("POST", "/battle/cancel", "Take back a card, item or sigil that is not final yet", _ => Battle.Cancel());
        router.Add("POST", "/battle/accept_surrender", "Take the olive branch the opponent offers", _ => Battle.AcceptSurrender());

        router.Add("POST", "/commentary", "Put a {plan} or a {thought} on the panel for whoever watches; {pause: 0-10}: seconds a move waits at most for it to be read", Commentary.Say);
        router.Add("POST", "/video/start", "Record the picture and the game's own sound into {folder}: video.mkv, audio.wav, moves.txt; {ffmpeg: its path, fps: 30, height: 1080, encoder: ffmpeg's options}",
            r => Video.Start(r, mainThread));
        Runs("/video/stop", "Stop the video; answers once its files are complete", Video.Stop);
        router.Add("GET", "/video", "The video being recorded: seconds, frames, sound", _ => Video.Status());
        router.Add("POST", "/speed", "Game speed: {speed: 0.1-10}", r =>
        {
            Speed.Set(r.Float("speed"));
            return new { speed = Speed.Wanted };
        });

        Runs("/test/give_card", "TEST AID: {card, to: deck|hand, sigils}", TestAids.GiveCard);
        router.Add("POST", "/test/give_item", "TEST AID: {item}", TestAids.GiveItem);
        router.Add("POST", "/test/give_teeth", "TEST AID: {teeth}", TestAids.GiveTeeth);
        Runs("/test/end_battle", "TEST AID: {win: true|false}", TestAids.EndBattle);
        router.Add("POST", "/test/event", "TEST AID: {event, difficulty}", TestAids.Jump);

        router.Add("POST", "/game/quit", "Go back to the menu, which keeps the run as it was on the map, then quit", (_, respond) =>
        {
            respond(HttpResponse.Json(new { quitting = true, run = Flow.Run != null ? "kept" : null }));
            mainThread.Run(Quit());
        });
    }

    private static IEnumerator Quit()
    {
        yield return null;
        if (Flow.AtTable)
        {
            Menu.GoToMenu();
            float deadline = UnityEngine.Time.unscaledTime + 10f;
            while (!Flow.InMenu && UnityEngine.Time.unscaledTime < deadline)
            {
                yield return null;
            }

            yield return new UnityEngine.WaitForSecondsRealtime(0.5f);
        }

        yield return CoreRoutes.QuitNextFrame();
    }
}
