using System;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// A copy that is started with --mute is not heard. The game's own volume options stay as they are: they are in the registry,
/// where the player's game reads them too.
/// </summary>
internal static class Sound
{
    public static readonly bool IsMuted = Array.IndexOf(Environment.GetCommandLineArgs(), "--mute") >= 0;

    public static void Mute() => AudioListener.volume = 0f;
}
