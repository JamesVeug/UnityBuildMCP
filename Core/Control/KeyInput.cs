using System;
using System.Collections;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace UnityMcp.Control;

/// <summary>
/// Keyboard keys pressed as a player would, through Unity's Input System: the key goes down as a queued state event (so code
/// reading <c>Keyboard.current[key].wasPressedThisFrame</c>, <c>isPressed</c> or an Input Action bound to it sees a real press)
/// and comes up again after a few frames. A game without the Input System leaves this file out
/// (<c>UnityMcpKeyInput</c> in Control.props). A copy with no keyboard (batch mode) gets a virtual one. Core route,
/// registered by <see cref="Router"/> itself: <c>POST /input/key</c>.
/// </summary>
public static class KeyInput
{
    /// <summary>The core's own routes, added to every game's router as it is made.</summary>
    internal static void Register(Router router)
    {
        router.Add("POST", "/input/key",
            "Press a keyboard key as a player would, through the Input System: {key} (a UnityEngine.InputSystem.Key name, e.g. F8, " +
            "Enter, A, Digit1, Escape; case ignored), held {frames} frames (default 2) then released; {shift, ctrl, alt}: held with it. " +
            "Code that reads the key (wasPressedThisFrame, an action bound to it) sees the press on the next frame",
            Press);
    }

    /// <summary>Keys pressed so far, for a test's before and after.</summary>
    public static int Pressed { get; private set; }

    public static string Last { get; private set; }

    private static object Press(HttpRequest request)
    {
        string name = request.Str("key") ?? throw new ApiException(400, "give {key}, a key name such as F8, Enter, A or Digit1");
        if (!Enum.TryParse(name.Trim(), ignoreCase: true, out Key key) || key == Key.None || key == Key.IMESelected)
        {
            throw new ApiException(400, $"'{name}' is not a key; names are UnityEngine.InputSystem.Key's, e.g. F8, Enter, Space, LeftArrow, Digit1");
        }

        int frames = Math.Max(1, Math.Min(120, request.Int("frames", 2)));
        Key[] held = new[] { ("shift", Key.LeftShift), ("ctrl", Key.LeftCtrl), ("alt", Key.LeftAlt) }
            .Where(m => request.Bool(m.Item1, false)).Select(m => m.Item2).ToArray();

        bool added = false;
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null)
        {
            keyboard = InputSystem.AddDevice<Keyboard>("UnityMcp Keyboard");
            added = true;
        }

        // A window without focus: the Input System's default (ResetAndDisableNonBackgroundDevices) disables the keyboard and
        // drops its events. For the press it ignores focus and the keyboard is on; the game's setting comes back after the release.
        InputSettings settings = InputSystem.settings;
        InputSettings.BackgroundBehavior? restore = null;
        if (!Application.isFocused && settings.backgroundBehavior != InputSettings.BackgroundBehavior.IgnoreFocus)
        {
            restore = settings.backgroundBehavior;
            settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        }

        bool wasEnabled = keyboard.enabled;
        if (!wasEnabled)
        {
            InputSystem.EnableDevice(keyboard);
        }

        Key[] down = held.Concat(new[] { key }).ToArray();
        InputSystem.QueueStateEvent(keyboard, new KeyboardState(down));
        Releaser.Instance.ReleaseAfter(keyboard, frames, restore);
        Pressed++;
        Last = $"{string.Join("+", down)} for {frames} frame(s) at frame {Time.frameCount}";
        return new
        {
            pressed = string.Join("+", down.Select(k => k.ToString())),
            frames,
            keyboard = keyboard.name,
            keyboardAdded = added,
            keyboardWasEnabled = wasEnabled,
            focused = Application.isFocused,
            focusIgnoredForThePress = restore != null,
            frame = Time.frameCount,
            note = "the key is down from the next frame; it is released after the frames given",
        };
    }

    /// <summary>Releases the keyboard's keys a few frames after a press.</summary>
    private sealed class Releaser : MonoBehaviour
    {
        private static Releaser s_Instance;

        public static Releaser Instance
        {
            get
            {
                if (s_Instance == null)
                {
                    GameObject host = new GameObject("UnityMcp.KeyInput");
                    host.hideFlags = HideFlags.HideAndDontSave;
                    DontDestroyOnLoad(host);
                    s_Instance = host.AddComponent<Releaser>();
                }

                return s_Instance;
            }
        }

        public void ReleaseAfter(Keyboard keyboard, int frames, InputSettings.BackgroundBehavior? restore) => StartCoroutine(Release(keyboard, frames, restore));

        private static IEnumerator Release(Keyboard keyboard, int frames, InputSettings.BackgroundBehavior? restore)
        {
            for (int i = 0; i <= frames; i++)
            {
                yield return null;
            }

            if (keyboard != null && keyboard.added)
            {
                InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            }

            if (restore != null)
            {
                yield return null; // the release is processed first
                InputSystem.settings.backgroundBehavior = restore.Value;
            }
        }
    }
}
