using System;
using System.Collections;
using System.IO;
using System.Linq;
using Cysharp.Threading.Tasks;
using Eremite.Controller;
using Eremite.Services;

namespace UnityMcp.Control;

/// <summary>
/// The game's profiles (each its own progress and settlement) and the harness's test profile. A test must not play on
/// the player's own profile, so the harness has one of its own, named "MCP Test...". The game opens the profile picked
/// last, and writes that only when a profile is changed through its service or by a few screens: the harness switches in
/// memory (the service's own logout and menu reload, without the write), so the player's game still opens on their
/// profile, and <see cref="RestoreStartProfile"/> puts it right before a quit in case a screen wrote the manifest meanwhile.
/// </summary>
internal static class Profiles
{
    public const string TestPrefix = "MCP Test";

    /// <summary>The profile the game started on, once this session has switched away from it.</summary>
    private static ProfileData s_Home;

    private static ProfilesService Service =>
        (MainController.Instance as MainController)?.AppServices?.ProfilesService as ProfilesService
        ?? throw new ApiException(409, "the game's services are not up yet");

    public static bool IsTest(ProfileData profile) => profile?.name != null && profile.name.StartsWith(TestPrefix, StringComparison.OrdinalIgnoreCase);

    public static bool OnTestProfile => State.AppReady && IsTest(Service.Current);

    /// <summary>Refuses a route that changes a profile's progress unless the harness's own profile is in use.</summary>
    public static void RequireTestProfile(HttpRequest request, string what)
    {
        if (!OnTestProfile && !request.Bool("force", false))
        {
            throw new ApiException(409, $"{what} changes the profile's progress and the profile in use ('{Service.GetProfileDisplayName()}') is not a test profile: " +
                                        "switch with POST /profiles/test from the main menu, or pass {force: true}");
        }
    }

    public static object Describe()
    {
        ProfilesService service = Service;
        return new
        {
            current = service.GetProfileDisplayName(),
            onTestProfile = IsTest(service.Current),
            startProfile = s_Home != null ? service.GetProfileDisplayName(s_Home) : service.GetProfileDisplayName(),
            // What game_quit makes the game open next (null: nothing to restore)
            homeProfile = Home(service) is { } home ? service.GetProfileDisplayName(home) : null,
            profiles = service.Manifest.Select(p => new
            {
                id = p.id,
                name = service.GetProfileDisplayName(p),
                current = p == service.Current,
                test = IsTest(p),
                isDefault = service.IsDefault(p),
                ironman = p.isIronman,
                lastPickTime = p.lastPickTime,
                folder = service.GetProfileFolderPath(p),
                hasProgress = File.Exists(Path.Combine(service.GetProfileFolderPath(p), "MetaSave.save")),
                hasSettlement = File.Exists(Path.Combine(service.GetProfileFolderPath(p), GameSaveService.GameSaveFileName)),
            }),
        };
    }

    private static ProfileData Find(HttpRequest request)
    {
        ProfilesService service = Service;
        string id = request.Str("id");
        string name = request.Str("name");
        if (id == null && name == null)
        {
            throw new ApiException(400, "give {name} or {id}");
        }

        ProfileData[] matches = service.Manifest
            .Where(p => id != null
                ? string.Equals(p.id, id, StringComparison.OrdinalIgnoreCase)
                : string.Equals(service.GetProfileDisplayName(p), name, StringComparison.OrdinalIgnoreCase) || string.Equals(p.name, name, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return matches.Length == 1
            ? matches[0]
            : throw new ApiException(404, matches.Length == 0 ? "no such profile; see GET /profiles" : "several profiles have that name: use {id}");
    }

    private static void RequireMenu()
    {
        string phase = State.Phase();
        if (phase != "Menu")
        {
            throw new ApiException(409, $"profiles change from the main menu (phase: {phase})");
        }
    }

    /// <summary>POST /profiles/test: make the test profile if it is missing, and switch to it.</summary>
    public static IEnumerator UseTest(HttpRequest request, Action<HttpResponse> respond)
    {
        ProfileData profile;
        bool created = false;
        try
        {
            RequireMenu();
            ProfilesService service = Service;
            string name = request.Str("name", TestPrefix);
            if (!name.StartsWith(TestPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new ApiException(400, $"a test profile's name starts with '{TestPrefix}'");
            }

            profile = service.Manifest.FirstOrDefault(p => string.Equals(p.name, name, StringComparison.OrdinalIgnoreCase));
            if (profile == null)
            {
                service.CreateNewProfile(name, isIronman: false);
                profile = service.Manifest.Last();
                // Written now, with the player's profile the one picked last: after an earlier switch the test profile in
                // use is the latest pick in memory, and a plain write named it (2026-11-28)
                WriteWithHomeLast(service);
                created = true;
            }
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        yield return Switch(profile, respond, created);
    }

    /// <summary>POST /profiles/select: switch to a profile by {name} or {id}.</summary>
    public static IEnumerator Select(HttpRequest request, Action<HttpResponse> respond)
    {
        ProfileData profile;
        try
        {
            RequireMenu();
            profile = Find(request);
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        yield return Switch(profile, respond, false);
    }

    private static IEnumerator Switch(ProfileData profile, Action<HttpResponse> respond, bool created)
    {
        ProfilesService service = Service;
        if (profile == service.Current)
        {
            respond(HttpResponse.Json(new { profile = service.GetProfileDisplayName(), switched = false, created }));
            yield break;
        }

        if (!State.MetaReady)
        {
            respond(HttpResponse.Error(409, "the profile's services are not up yet"));
            yield break;
        }

        s_Home ??= service.Current;
        string from = service.GetProfileDisplayName();
        int attempts = 0;
        bool early;
        do
        {
            attempts++;
            early = false;
            // The service's own change, without its write of the manifest (ChangeProfile = this, then SaveProfiles).
            // Its callback runs after the old profile's services are gone and before the new profile is set: services
            // that exist at that moment were made by another menu load in flight and have read the old profile's
            // progress, so the change is made again once the menu has settled.
            UniTask logout = service.PerformLogout(profile, _ => early = MetaController.Instance != null);
            float deadline = UnityEngine.Time.realtimeSinceStartup + 30f;
            while (logout.Status == UniTaskStatus.Pending && UnityEngine.Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            if (logout.Status == UniTaskStatus.Faulted)
            {
                respond(HttpResponse.Error(500, "the profile change failed: see the log"));
                yield break;
            }

            // The menu's services load after the scene
            while (State.Phase() != "Menu" && UnityEngine.Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            if (early)
            {
                ControlPlugin.Log.LogWarning($"Profile change to '{service.GetProfileDisplayName(profile)}': the profile's services were made before the change (a menu load in flight); changing again");
            }
        }
        while (early && attempts < 3);

        if (early || State.Phase() != "Menu")
        {
            respond(HttpResponse.Error(500, early
                ? "the profile's services kept loading before the change: the game may hold the wrong profile's progress. Quit without saving (game_quit {force: true})"
                : $"the menu did not come back after the change (phase: {State.Phase()})"));
            yield break;
        }

        respond(HttpResponse.Json(new
        {
            profile = service.GetProfileDisplayName(),
            from,
            switched = true,
            created,
            attempts,
            phase = State.Phase(),
            startProfile = service.GetProfileDisplayName(s_Home),
            folder = service.GetProfileFolderPath(),
        }));
    }

    /// <summary>POST /profiles/reset: wipe a test profile's progress and settlement (the game's own Clear), back to a new profile.</summary>
    public static IEnumerator Reset(HttpRequest request, Action<HttpResponse> respond)
    {
        ProfilesService service;
        ProfileData profile;
        try
        {
            RequireMenu();
            service = Service;
            profile = request.Has("name") || request.Has("id") ? Find(request) : service.Current;
            if (!IsTest(profile))
            {
                throw new ApiException(409, $"'{service.GetProfileDisplayName(profile)}' is not a test profile: only profiles named '{TestPrefix}...' are reset");
            }
        }
        catch (ApiException e)
        {
            respond(HttpResponse.Error(e.Status, e.Message));
            yield break;
        }

        UniTask clear = service.ClearProfile(profile);
        float deadline = UnityEngine.Time.realtimeSinceStartup + 25f;
        while (clear.Status == UniTaskStatus.Pending && UnityEngine.Time.realtimeSinceStartup < deadline)
        {
            yield return null;
        }

        while (State.Phase() != "Menu" && UnityEngine.Time.realtimeSinceStartup < deadline)
        {
            yield return null;
        }

        respond(clear.Status == UniTaskStatus.Faulted
            ? HttpResponse.Error(500, "the reset failed: see the log")
            : HttpResponse.Json(new { reset = service.GetProfileDisplayName(profile), phase = State.Phase() }));
    }

    /// <summary>
    /// Before a quit: make the player's profile the one picked last again and write the manifest, so the player's next
    /// start opens their own profile whatever was written during the tests, also when this game started on a test profile.
    /// </summary>
    public static string RestoreStartProfile()
    {
        if (!State.AppReady)
        {
            return null;
        }

        ProfilesService service = Service;
        if (s_Home == null && !IsTest(service.Current))
        {
            return null; // never switched: nothing of ours to put right
        }

        return WriteWithHomeLast(service);
    }

    /// <summary>
    /// The profile the player's game must open: the one this game started on, unless that was a test profile (the file
    /// named one after a crash or a kill), then the player's own profile picked most recently. Null if there is none.
    /// </summary>
    private static ProfileData Home(ProfilesService service)
    {
        ProfileData start = s_Home ?? service.Current;
        return !IsTest(start)
            ? start
            : service.Manifest.Where(p => !IsTest(p)).OrderByDescending(p => p.lastPickTime).FirstOrDefault();
    }

    /// <summary>Write the manifest with <see cref="Home"/> as the profile picked last (the game opens the latest pick). Returns its name.</summary>
    private static string WriteWithHomeLast(ProfilesService service)
    {
        ProfileData home = Home(service);
        if (home != null)
        {
            home.lastPickTime = Math.Max(service.Manifest.Max(p => p.lastPickTime), (MainController.Instance as MainController).AppServices.TimeService.Time) + 1;
        }

        service.SaveProfiles();
        return home != null ? service.GetProfileDisplayName(home) : null;
    }

    // ---- tutorial ----

    private static ITutorialService Tutorial =>
        State.MetaReady ? MetaController.Instance.MetaServices.TutorialService : throw new ApiException(409, $"the profile's services are not up (phase: {State.Phase()})");

    public static object TutorialStatus()
    {
        ITutorialService tutorial = Tutorial;
        return new
        {
            active = tutorial.IsActive(),
            mainFinished = tutorial.IsMainFinished(),
            phase = tutorial.Phase.Value.ToString(),
            persistentPhase = tutorial.PersistentPhase.Value.ToString(),
        };
    }

    /// <summary>POST /tutorial/skip: the options screen's Skip tutorial (TutorialService.SkipTutorial), without its question.</summary>
    public static object SkipTutorial(HttpRequest request)
    {
        RequireTestProfile(request, "skipping the tutorial");
        ITutorialService tutorial = Tutorial;
        bool wasActive = tutorial.IsActive();
        tutorial.SkipTutorial();
        return new { skipped = true, wasActive, tutorial = TutorialStatus() };
    }
}
