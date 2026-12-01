using Eremite.Services;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// B-07: the clock faster than the game's top speed (3x), for stretches with nothing to decide. The game's
/// TimeScaleService stays at 3 and Unity's Time.timeScale is set above it; the game sets Time.timeScale only when its own
/// scale changes (TimeScaleService.ReactToScaleChange), so any change of speed or a pause ends this. Unity caps a frame's
/// delta time (Time.maximumDeltaTime), so at a low frame rate the clock runs slower than asked: the run reports the rate.
/// </summary>
internal static class Fast
{
    private const float GameTop = 3f;
    public const float Max = 20f;

    private static float s_Scale;

    public static bool Active => s_Scale > 0f;

    public static float Scale => s_Scale;

    public static void Set(IGameServices game, float scale)
    {
        game.TimeScaleService.Change(GameTop, userBased: false); // the game's top speed, as its button
        s_Scale = Mathf.Clamp(scale, GameTop, Max);
        Time.timeScale = s_Scale;
    }

    public static void Off()
    {
        if (s_Scale > 0f && State.Game is { } game && Mathf.Approximately(game.TimeScaleService.Scale.Value, GameTop))
        {
            Time.timeScale = GameTop;
        }

        s_Scale = 0f;
    }

    /// <summary>Every frame: keep Unity's scale while the game's stays at its top speed; anything else ends it.</summary>
    public static void Tick(IGameServices game)
    {
        if (!Active)
        {
            return;
        }

        if (game == null || !Mathf.Approximately(game.TimeScaleService.Scale.Value, GameTop))
        {
            s_Scale = 0f;
            return;
        }

        if (!Mathf.Approximately(Time.timeScale, s_Scale))
        {
            Time.timeScale = s_Scale;
        }
    }

    /// <summary>POST /time/fast: {scale} above 3 (to 20), or 0 / 3 to end it.</summary>
    public static object Post(HttpRequest request)
    {
        IGameServices game = State.RequireGame();
        float scale = request.Float("scale", 0f);
        if (scale <= GameTop)
        {
            Off();
            return State.TimeStatus();
        }

        if (game.TimeScaleService is TimeScaleService t && t.IsLocked())
        {
            throw new ApiException(409, "something holds the clock (a popup, a tutorial script): ui_status says what");
        }

        Set(game, scale);
        return State.TimeStatus();
    }
}
