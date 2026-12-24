using UnityEngine;

namespace UnityMcp.Control;

/// <summary>How fast the game runs. The game sets its time scale to 1 itself (pause menu, scene changes), so the chosen speed is put back every frame.</summary>
internal static class Speed
{
    public const float Max = 10f;

    public static float Wanted { get; private set; } = 1f;

    public static void Set(float speed)
    {
        if (speed < 0.1f || speed > Max)
        {
            throw new ApiException(400, $"speed: 0.1 to {Max}");
        }

        Wanted = speed;
        if (Time.timeScale > 0f)
        {
            Time.timeScale = speed;
        }
    }

    public static void Update()
    {
        // 0 is the pause menu's: left alone
        if (Time.timeScale > 0f && !Mathf.Approximately(Time.timeScale, Wanted))
        {
            Time.timeScale = Wanted;
        }
    }
}
