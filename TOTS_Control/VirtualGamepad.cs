using System;
using System.Collections.Generic;
using System.Linq;
using TotS;
using TotS.Input;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace UnityMcp.Control;

/// <summary>
/// A virtual gamepad: an Input System <see cref="Gamepad"/> added with <see cref="InputSystem.AddDevice{TDevice}(string)"/>
/// and driven with queued state events, so the game reads it exactly like a real pad. Unlike the one-frame patches
/// in <see cref="InputPress"/>, it can hold buttons, release them (<c>wasReleasedThisFrame</c>), and set sticks and
/// triggers that <c>ReadValue</c> and the actions' <c>started/performed/canceled</c> callbacks see.
///
/// The game binds its actions to every device (no pairing), and switches to its GamePad control mode on the first
/// gamepad button press or stick push past 0.5 (<c>ControlModeInput.ActionPerformed</c>). Real keyboard keys, mouse
/// buttons or 50 px of mouse movement switch it back.
///
/// The device is added on first use and removed when the plugin's object is destroyed or the game quits.
/// State changes are queued in <see cref="LateUpdate"/> and processed by the Input System at the start of the next
/// frame, so a press is always seen for at least one frame and a release for at least one frame before the next press.
/// </summary>
public sealed class VirtualGamepad : MonoBehaviour
{
    public const string DeviceName = "TOTSControlGamepad";

    public static VirtualGamepad Instance { get; private set; }

    private enum Kind
    {
        Button,
        LeftTrigger,
        RightTrigger,
        LeftStick,
        RightStick,
    }

    private sealed class Press
    {
        public float Seconds;
        public bool UntilReleased;
        public Action Done;
    }

    /// <summary>One pressable control: a button bit, a trigger pulled fully, or a stick pushed fully one way.</summary>
    private sealed class Key
    {
        public string Name; // control path under the device, as bindings write it: buttonSouth, dpad/up, leftStick/left
        public string[] Aliases;
        public Kind Kind;
        public GamepadButton Button;
        public Vector2 Direction;

        public bool Down;
        public int ChangedFrame = -10;
        public float ReleaseAt;
        public Press Current;
        public readonly Queue<Press> Pending = new();
    }

    private sealed class Axis
    {
        public Vector2 Value;
        public float Until = float.PositiveInfinity;
        public Action Done;
    }

    private readonly List<Key> m_Keys = new();
    private readonly Dictionary<string, Key> m_ByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Axis m_LeftStick = new();
    private readonly Axis m_RightStick = new();
    private readonly Axis m_LeftTrigger = new();
    private readonly Axis m_RightTrigger = new();
    private readonly List<(int Frame, Action Done)> m_Callbacks = new();

    private Gamepad m_Device;
    private bool m_CommandHooked;
    private GamepadState m_LastSent;
    private bool m_HasSent;
    private int m_EventsQueued;

    private void Awake()
    {
        Instance = this;

        Btn("buttonSouth", GamepadButton.South, "a", "south", "cross");
        Btn("buttonEast", GamepadButton.East, "b", "east", "circle");
        Btn("buttonWest", GamepadButton.West, "x", "west", "square");
        Btn("buttonNorth", GamepadButton.North, "y", "north", "triangle");
        Btn("leftShoulder", GamepadButton.LeftShoulder, "lb", "l1");
        Btn("rightShoulder", GamepadButton.RightShoulder, "rb", "r1");
        Btn("start", GamepadButton.Start, "menu", "options");
        Btn("select", GamepadButton.Select, "back", "view", "share");
        Btn("leftStickPress", GamepadButton.LeftStick, "l3", "ls");
        Btn("rightStickPress", GamepadButton.RightStick, "r3", "rs");
        Btn("dpad/up", GamepadButton.DpadUp, "dpadUp");
        Btn("dpad/down", GamepadButton.DpadDown, "dpadDown");
        Btn("dpad/left", GamepadButton.DpadLeft, "dpadLeft");
        Btn("dpad/right", GamepadButton.DpadRight, "dpadRight");
        Add(new Key { Name = "leftTrigger", Aliases = ["lt", "l2"], Kind = Kind.LeftTrigger });
        Add(new Key { Name = "rightTrigger", Aliases = ["rt", "r2"], Kind = Kind.RightTrigger });
        foreach ((string stick, Kind kind) in new[] { ("leftStick", Kind.LeftStick), ("rightStick", Kind.RightStick) })
        {
            Add(new Key { Name = stick + "/up", Aliases = [], Kind = kind, Direction = Vector2.up });
            Add(new Key { Name = stick + "/down", Aliases = [], Kind = kind, Direction = Vector2.down });
            Add(new Key { Name = stick + "/left", Aliases = [], Kind = kind, Direction = Vector2.left });
            Add(new Key { Name = stick + "/right", Aliases = [], Kind = kind, Direction = Vector2.right });
        }
    }

    private void Btn(string name, GamepadButton button, params string[] aliases) =>
        Add(new Key { Name = name, Aliases = aliases, Kind = Kind.Button, Button = button });

    private void Add(Key key)
    {
        m_Keys.Add(key);
        m_ByName[key.Name] = key;
        foreach (string alias in key.Aliases)
        {
            m_ByName[alias] = key;
        }
    }

    private void OnDestroy() => RemoveDevice();

    private void OnApplicationQuit() => RemoveDevice();

    // ---- device ----

    public bool Present => m_Device != null && m_Device.added;

    private Gamepad Ensure()
    {
        if (Present)
        {
            return m_Device;
        }

        if (!m_CommandHooked)
        {
            // Must be in place before AddDevice: the Input System asks once and caches the answer
            unsafe
            {
                InputSystem.onDeviceCommand += OnDeviceCommand;
            }

            m_CommandHooked = true;
        }

        m_Device = InputSystem.AddDevice<Gamepad>(DeviceName);
        m_HasSent = false;
        ControlPlugin.Log.LogInfo($"Virtual gamepad added: {m_Device.name} (id {m_Device.deviceId}, runs in background: {m_Device.canRunInBackground})");
        return m_Device;
    }

    /// <summary>
    /// With the game set to run in the background, the Input System disables every device that cannot run in the
    /// background when the window loses focus, and drops its events. A virtual device has no native backend to
    /// answer the query, so answer it here: the pad keeps working while another window has focus.
    /// </summary>
    private static unsafe long? OnDeviceCommand(InputDevice device, InputDeviceCommand* command)
    {
        if (device == null || command == null || !device.name.StartsWith(DeviceName, StringComparison.Ordinal))
        {
            return null;
        }

        if (command->type == QueryCanRunInBackground.Type)
        {
            ((QueryCanRunInBackground*)command)->canRunInBackground = true;
            return InputDeviceCommand.GenericSuccess;
        }

        return null;
    }

    public void RemoveDevice()
    {
        if (m_Device != null)
        {
            if (m_Device.added)
            {
                InputSystem.RemoveDevice(m_Device);
                ControlPlugin.Log.LogInfo("Virtual gamepad removed");
            }

            m_Device = null;
        }

        if (m_CommandHooked)
        {
            unsafe
            {
                InputSystem.onDeviceCommand -= OnDeviceCommand;
            }

            m_CommandHooked = false;
        }

        ClearAll();
        FlushCallbacks(all: true);
    }

    // ---- per frame ----

    private void LateUpdate()
    {
        int frame = Time.frameCount;
        FlushCallbacks(all: false);

        if (m_Device == null)
        {
            return;
        }

        if (!m_Device.added)
        {
            ControlPlugin.Log.LogWarning("Virtual gamepad was removed by someone else");
            m_Device = null;
            ClearAll();
            FlushCallbacks(all: true);
            return;
        }

        float now = Time.unscaledTime;
        foreach (Key key in m_Keys)
        {
            Step(key, now, frame);
        }

        Expire(m_LeftStick, now, frame);
        Expire(m_RightStick, now, frame);
        Expire(m_LeftTrigger, now, frame);
        Expire(m_RightTrigger, now, frame);

        GamepadState state = Build();
        if (!m_HasSent || !Same(state, m_LastSent))
        {
            InputSystem.QueueStateEvent(m_Device, state);
            m_LastSent = state;
            m_HasSent = true;
            m_EventsQueued++;
        }
    }

    private void Step(Key key, float now, int frame)
    {
        if (key.Down)
        {
            // A press queued in frame N is seen in frame N+1; release no earlier than N+1, so it is seen for a frame
            if (frame > key.ChangedFrame && !key.Current.UntilReleased && now >= key.ReleaseAt)
            {
                key.Down = false;
                key.ChangedFrame = frame;
                Finished(key.Current.Done, frame);
                key.Current = null;
            }
        }
        else if (key.Pending.Count > 0 && frame > key.ChangedFrame)
        {
            Press press = key.Pending.Dequeue();
            key.Down = true;
            key.ChangedFrame = frame;
            key.Current = press;
            key.ReleaseAt = now + press.Seconds;
        }
    }

    private void Expire(Axis axis, float now, int frame)
    {
        if (now >= axis.Until)
        {
            axis.Value = Vector2.zero;
            axis.Until = float.PositiveInfinity;
            Finished(axis.Done, frame);
            axis.Done = null;
        }
    }

    /// <summary>Runs <paramref name="done"/> once the change queued this frame has been processed (next frame).</summary>
    private void Finished(Action done, int frame)
    {
        if (done != null)
        {
            m_Callbacks.Add((frame, done));
        }
    }

    private void FlushCallbacks(bool all)
    {
        if (m_Callbacks.Count == 0)
        {
            return;
        }

        int frame = Time.frameCount;
        List<(int Frame, Action Done)> due = m_Callbacks.Where(c => all || frame > c.Frame).ToList();
        m_Callbacks.RemoveAll(c => all || frame > c.Frame);
        foreach ((int _, Action done) in due)
        {
            try
            {
                done();
            }
            catch (Exception e)
            {
                ControlPlugin.Log.LogError(e);
            }
        }
    }

    private GamepadState Build()
    {
        GamepadState state = new GamepadState();
        Vector2 left = m_LeftStick.Value;
        Vector2 right = m_RightStick.Value;
        float leftTrigger = m_LeftTrigger.Value.x;
        float rightTrigger = m_RightTrigger.Value.x;

        foreach (Key key in m_Keys.Where(k => k.Down))
        {
            switch (key.Kind)
            {
                case Kind.Button:
                    state = state.WithButton(key.Button);
                    break;
                case Kind.LeftTrigger:
                    leftTrigger = 1f;
                    break;
                case Kind.RightTrigger:
                    rightTrigger = 1f;
                    break;
                case Kind.LeftStick:
                    left += key.Direction;
                    break;
                case Kind.RightStick:
                    right += key.Direction;
                    break;
            }
        }

        state.leftStick = Vector2.ClampMagnitude(left, 1f);
        state.rightStick = Vector2.ClampMagnitude(right, 1f);
        state.leftTrigger = Mathf.Clamp01(leftTrigger);
        state.rightTrigger = Mathf.Clamp01(rightTrigger);
        return state;
    }

    private static bool Same(GamepadState a, GamepadState b) =>
        a.buttons == b.buttons && a.leftStick == b.leftStick && a.rightStick == b.rightStick &&
        Mathf.Approximately(a.leftTrigger, b.leftTrigger) && Mathf.Approximately(a.rightTrigger, b.rightTrigger);

    private void ClearAll()
    {
        foreach (Key key in m_Keys)
        {
            if (key.Current != null)
            {
                Finished(key.Current.Done, Time.frameCount);
            }

            foreach (Press press in key.Pending)
            {
                Finished(press.Done, Time.frameCount);
            }

            key.Pending.Clear();
            key.Current = null;
            key.Down = false;
        }

        foreach (Axis axis in new[] { m_LeftStick, m_RightStick, m_LeftTrigger, m_RightTrigger })
        {
            Finished(axis.Done, Time.frameCount);
            axis.Done = null;
            axis.Value = Vector2.zero;
            axis.Until = float.PositiveInfinity;
        }
    }

    // ---- API ----

    private const float MaxWaitSeconds = 25f; // the HTTP server gives a handler 30 s

    private static string KeyNames(VirtualGamepad pad) => string.Join(", ", pad.m_Keys.Select(k => k.Name));

    /// <summary>The key from {button} (a control name or alias) or {action} (its gamepad binding).</summary>
    private Key KeyFor(HttpRequest request, out string via)
    {
        string button = request.Str("button");
        if (button != null)
        {
            via = null;
            return m_ByName.TryGetValue(button.Trim(), out Key key)
                ? key
                : throw new ApiException(404, $"no gamepad button '{button}'. Names: {KeyNames(this)} (aliases: a b x y lb rb lt rt l3 r3 back start, ...)");
        }

        string name = request.Str("action") ?? throw new ApiException(400, "give {button} (e.g. buttonSouth, a, dpad/up, rightTrigger) or {action} (Map/Action)");
        InputAction action = InputPress.Actions().FindAction(name, throwIfNotFound: false)
                             ?? throw new ApiException(404, $"no input action '{name}' (GET /input/actions lists them)");
        via = InputPress.Name(action);

        const string prefix = "<Gamepad>/";
        IEnumerable<InputBinding> bindings = action.bindings
            .Where(b => !b.isComposite && !string.IsNullOrEmpty(b.effectivePath) && b.effectivePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(b => b.groups != null && b.groups.Split(';').Contains(InputManager.ControlSchemeGamepad));
        foreach (InputBinding binding in bindings)
        {
            if (m_ByName.TryGetValue(binding.effectivePath.Substring(prefix.Length), out Key key))
            {
                return key;
            }
        }

        string all = string.Join(", ", action.bindings.Where(b => !b.isComposite).Select(b => b.effectivePath));
        throw new ApiException(409, $"'{via}' has no gamepad button binding (bindings: {all}). For a stick or value action use /gamepad/stick or /gamepad/trigger");
    }

    private static float Seconds(HttpRequest request, float fallback)
    {
        float seconds = request.Float("seconds", fallback);
        if (seconds < 0f || float.IsNaN(seconds))
        {
            throw new ApiException(400, "seconds must be >= 0");
        }

        return seconds;
    }

    private static bool Wait(HttpRequest request, float seconds)
    {
        bool wait = request.Bool("wait", false);
        if (wait && seconds > MaxWaitSeconds)
        {
            throw new ApiException(400, $"wait only works up to {MaxWaitSeconds}s; poll GET /gamepad instead");
        }

        return wait;
    }

    private void Queue(Key key, Press press)
    {
        Ensure();

        // A new press on a key held until released ends that hold first
        if (key.Down && key.Current.UntilReleased)
        {
            key.Current.UntilReleased = false;
            key.ReleaseAt = 0f;
        }

        key.Pending.Enqueue(press);
    }

    /// <summary>For plugin code: tap a button by control name or alias, or the gamepad binding of a Map/Action name.</summary>
    internal void Tap(string buttonOrAction, float seconds = 0f) => Queue(KeyFor(buttonOrAction), new Press { Seconds = seconds });

    private Key KeyFor(string buttonOrAction)
    {
        HttpRequest request = new HttpRequest();
        request.Body = new Newtonsoft.Json.Linq.JObject { [buttonOrAction.Contains("/") && !m_ByName.ContainsKey(buttonOrAction) ? "action" : "button"] = buttonOrAction }.ToString();
        return KeyFor(request, out _);
    }

    /// <summary>For plugin code: hold a button (or an action's gamepad binding) down until <see cref="ReleaseButton"/>.</summary>
    internal void HoldDown(string buttonOrAction) => Queue(KeyFor(buttonOrAction), new Press { UntilReleased = true });

    internal void ReleaseButton(string buttonOrAction) => ReleaseKey(KeyFor(buttonOrAction));

    /// <summary>For plugin code: down now, or a press still queued.</summary>
    internal bool Busy(string buttonOrAction)
    {
        Key key = KeyFor(buttonOrAction);
        return key.Down || key.Pending.Count > 0;
    }

    /// <summary>For plugin code: set a stick's raw value (until set again or <see cref="CentreStick"/>).</summary>
    internal void SetStick(bool left, Vector2 value)
    {
        Ensure();
        Axis axis = left ? m_LeftStick : m_RightStick;
        Finished(axis.Done, Time.frameCount);
        axis.Done = null;
        axis.Value = Vector2.ClampMagnitude(value, 1f);
        axis.Until = float.PositiveInfinity;
    }

    internal void CentreStick(bool left) => SetStick(left, Vector2.zero);

    /// <summary>For plugin code: set a trigger's value, 0..1 (until set again or reset).</summary>
    internal void SetTrigger(bool left, float value)
    {
        Ensure();
        Axis axis = left ? m_LeftTrigger : m_RightTrigger;
        Finished(axis.Done, Time.frameCount);
        axis.Done = null;
        axis.Value = new Vector2(Mathf.Clamp01(value), 0f);
        axis.Until = float.PositiveInfinity;
    }

    /// <summary>POST /gamepad/press: a tap. Down for {seconds} (default 0: one frame), then up.</summary>
    public void Tap(HttpRequest request, Action<HttpResponse> respond) => PressOrHold(request, respond, hold: false);

    /// <summary>POST /gamepad/hold: down for {seconds}, or until /gamepad/release if seconds is left out.</summary>
    public void Hold(HttpRequest request, Action<HttpResponse> respond) => PressOrHold(request, respond, hold: true);

    private void PressOrHold(HttpRequest request, Action<HttpResponse> respond, bool hold)
    {
        Key key = KeyFor(request, out string via);
        bool untilReleased = hold && !request.Has("seconds");
        float seconds = untilReleased ? 0f : Seconds(request, 0f);
        bool wait = !untilReleased && Wait(request, seconds);

        object Result(string status) => new
        {
            button = key.Name,
            action = via,
            seconds = untilReleased ? (float?)null : seconds,
            until = untilReleased ? "released (POST /gamepad/release)" : null,
            status,
            controlMode = ControlMode(),
        };

        Press press = new Press { Seconds = seconds, UntilReleased = untilReleased };
        if (wait)
        {
            press.Done = () => respond(HttpResponse.Json(Result("released")));
        }

        Queue(key, press);
        if (!wait)
        {
            respond(HttpResponse.Json(Result(key.Pending.Count > 1 || key.Down ? "queued behind earlier presses" : "pressing next frame")));
        }
    }

    /// <summary>POST /gamepad/release: release {button}/{action}, or everything if neither is given.</summary>
    public object Release(HttpRequest request)
    {
        if (!request.Has("button") && !request.Has("action"))
        {
            foreach (Key k in m_Keys)
            {
                ReleaseKey(k);
            }

            return new { released = "all buttons" };
        }

        Key key = KeyFor(request, out _);
        bool wasDown = key.Down;
        ReleaseKey(key);
        return new { released = key.Name, wasDown };
    }

    private void ReleaseKey(Key key)
    {
        foreach (Press press in key.Pending)
        {
            Finished(press.Done, Time.frameCount);
        }

        key.Pending.Clear();
        if (key.Down)
        {
            key.Current.UntilReleased = false;
            key.ReleaseAt = 0f;
        }
    }

    /// <summary>POST /gamepad/stick: {stick: left|right, x, y} in -1..1 (y up = forward), for {seconds} or until reset.</summary>
    public void Stick(HttpRequest request, Action<HttpResponse> respond)
    {
        string which = (request.Str("stick") ?? "left").Trim().ToLowerInvariant();
        Axis axis = which switch
        {
            "left" or "l" => m_LeftStick,
            "right" or "r" => m_RightStick,
            _ => throw new ApiException(400, "stick is left or right"),
        };

        Vector2 value = Vector2.ClampMagnitude(new Vector2(request.Float("x", 0f), request.Float("y", 0f)), 1f);
        SetAxis(request, respond, axis, value, new { stick = which, x = Json.R(value.x), y = Json.R(value.y) });
    }

    /// <summary>POST /gamepad/trigger: {trigger: left|right, value} in 0..1, for {seconds} or until reset.</summary>
    public void Trigger(HttpRequest request, Action<HttpResponse> respond)
    {
        string which = (request.Str("trigger") ?? "right").Trim().ToLowerInvariant();
        Axis axis = which switch
        {
            "left" or "l" or "lt" => m_LeftTrigger,
            "right" or "r" or "rt" => m_RightTrigger,
            _ => throw new ApiException(400, "trigger is left or right"),
        };

        float value = Mathf.Clamp01(request.Float("value", 1f));
        SetAxis(request, respond, axis, new Vector2(value, 0f), new { trigger = which, value = Json.R(value) });
    }

    private void SetAxis(HttpRequest request, Action<HttpResponse> respond, Axis axis, Vector2 value, object what)
    {
        bool timed = request.Has("seconds");
        float seconds = timed ? Seconds(request, 0f) : 0f;
        bool wait = timed && Wait(request, seconds);
        Ensure();

        // A new value replaces the old one; whoever waited on the old one hears now
        Finished(axis.Done, Time.frameCount);
        axis.Done = null;
        axis.Value = value;
        axis.Until = timed ? Time.unscaledTime + seconds : float.PositiveInfinity;

        object Result(string status) => new { set = what, seconds = timed ? seconds : (float?)null, status, controlMode = ControlMode() };
        if (wait)
        {
            axis.Done = () => respond(HttpResponse.Json(Result("reset to neutral")));
        }
        else
        {
            respond(HttpResponse.Json(Result(timed ? "set; returns to neutral after the time" : "set until /gamepad/reset (or set again)")));
        }
    }

    /// <summary>POST /gamepad/reset: release everything and centre sticks and triggers.</summary>
    public object Reset()
    {
        ClearAll();
        return Describe();
    }

    public object Remove()
    {
        bool was = Present;
        RemoveDevice();
        return new { removed = was, controlMode = ControlMode() };
    }

    private static string ControlMode() => InputManager.Exists ? InputManager.Instance.ControlMode.ToString() : null;

    public object Describe()
    {
        float now = Time.unscaledTime;
        Gamepad device = Present ? m_Device : null;
        return new
        {
            present = device != null,
            device = device == null ? null : new
            {
                name = device.name,
                id = device.deviceId,
                enabled = device.enabled,
                canRunInBackground = device.canRunInBackground,
                isCurrent = Gamepad.current == device,
                buttonsDown = device.allControls.OfType<UnityEngine.InputSystem.Controls.ButtonControl>()
                    .Where(c => c.parent == device && c.isPressed).Select(c => c.name),
                leftStick = Json.V(device.leftStick.ReadValue()),
                rightStick = Json.V(device.rightStick.ReadValue()),
                leftTrigger = Json.R(device.leftTrigger.ReadValue()),
                rightTrigger = Json.R(device.rightTrigger.ReadValue()),
            },
            holding = m_Keys.Where(k => k.Down || k.Pending.Count > 0).Select(k => new
            {
                button = k.Name,
                down = k.Down,
                releasesIn = k.Down ? (k.Current.UntilReleased ? "on /gamepad/release" : $"{Mathf.Max(0f, k.ReleaseAt - now):0.##}s") : null,
                queued = k.Pending.Count,
            }),
            sticks = new
            {
                left = Json.V(m_LeftStick.Value),
                leftUntil = AxisUntil(m_LeftStick, now),
                right = Json.V(m_RightStick.Value),
                rightUntil = AxisUntil(m_RightStick, now),
            },
            triggers = new
            {
                left = Json.R(m_LeftTrigger.Value.x),
                leftUntil = AxisUntil(m_LeftTrigger, now),
                right = Json.R(m_RightTrigger.Value.x),
                rightUntil = AxisUntil(m_RightTrigger, now),
            },
            eventsQueued = m_EventsQueued,
            controlMode = ControlMode(),
            cameraYaw = CameraManager.Instance != null && CameraManager.Instance.MainCameraTransform != null ? Json.R(CameraManager.Instance.MainCameraTransform.eulerAngles.y) : (float?)null,
            appFocused = Application.isFocused,
            inputSettings = new
            {
                updateMode = InputSystem.settings.updateMode.ToString(),
                backgroundBehavior = InputSystem.settings.backgroundBehavior.ToString(),
            },
            buttons = m_Keys.Select(k => k.Name),
        };
    }

    private static string AxisUntil(Axis axis, float now) =>
        axis.Value == Vector2.zero ? null : float.IsPositiveInfinity(axis.Until) ? "reset" : $"{Mathf.Max(0f, axis.Until - now):0.##}s";
}
