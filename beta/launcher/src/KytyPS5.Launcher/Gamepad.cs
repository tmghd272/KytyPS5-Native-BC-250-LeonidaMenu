using System.Runtime.InteropServices;

namespace KytyPS5;

internal enum PadFamily { Xbox, PlayStation, Nintendo }
internal enum PadAction { Up, Down, Left, Right, Accept, Back, Settings, Library, Previous, Next, Menu, Options }

/// <summary>SDL's mapped controller API supports DualSense, Xbox and standard pads. No render loop.</summary>
internal sealed class Gamepad : IDisposable
{
    private const string Sdl = "libSDL2-2.0.so.0";
    private IntPtr _pad;
    private readonly bool _ready;
    private readonly int? _preferredIndex;
    private uint _previous;
    private long _scanAt;
    private readonly Dictionary<PadAction, long> _repeats = [];
    private readonly Dictionary<PadAction, long> _holdStart = [];
    private bool _stickLeft, _stickRight, _stickUp, _stickDown;
    public bool Connected { get; private set; }
    private int _type;
    public PadFamily Family { get; private set; } = PadFamily.Xbox;
    // Button names as printed on the connected pad (Xbox naming until a pad says otherwise).
    public string AcceptLabel => Family switch { PadFamily.PlayStation => "Cross", PadFamily.Nintendo => "B", _ => "A" };
    public string BackLabel => Family switch { PadFamily.PlayStation => "Circle", PadFamily.Nintendo => "A", _ => "B" };
    public string LibraryLabel => Family switch { PadFamily.PlayStation => "Square", PadFamily.Nintendo => "Y", _ => "X" };
    public string SettingsLabel => Family switch { PadFamily.PlayStation => "Triangle", PadFamily.Nintendo => "X", _ => "Y" };
    public string PreviousLabel => Family switch { PadFamily.PlayStation => "L1", PadFamily.Nintendo => "L", _ => "LB" };
    public string NextLabel => Family switch { PadFamily.PlayStation => "R1", PadFamily.Nintendo => "R", _ => "RB" };
    private bool _startChorded;
    public string OptionsLabel => Family switch { PadFamily.PlayStation => "Options", PadFamily.Nintendo => "+", _ => "Menu" };
    public string MenuLabel => Family switch
    {
        PadFamily.PlayStation => _type == 7 ? "Create + Options" : _type == 4 ? "Share + Options" : "Select + Start",
        PadFamily.Nintendo => "- + +",
        _ => "View + Menu",
    };
    public string Name { get; private set; } = "Controller";
    public Gamepad(int? preferredIndex = null)
    {
        _preferredIndex = preferredIndex;
        try
        {
            SDL_SetHint("SDL_JOYSTICK_HIDAPI_PS5", "1");
            SDL_SetHint("SDL_JOYSTICK_HIDAPI_PS4", "1");
            SDL_SetHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS", "1");
            _ready = SDL_InitSubSystem(0x2200) == 0;
        }
        catch (DllNotFoundException) { }
    }

    public List<PadAction> Poll(bool active)
    {
        var result = new List<PadAction>();
        if (!_ready) return result;
        SDL_PumpEvents();
        SDL_GameControllerUpdate();
        SDL_FlushEvents(0, 0xFFFF);
        if (_pad != IntPtr.Zero && SDL_GameControllerGetAttached(_pad) == 0)
        {
            SDL_GameControllerClose(_pad); _pad = IntPtr.Zero; _previous = 0; _repeats.Clear(); _holdStart.Clear();
        }
        var now = Environment.TickCount64;
        if (_pad == IntPtr.Zero && now >= _scanAt)
        {
            _scanAt = now + 1000;
            for (var i = 0; i < SDL_NumJoysticks(); i++)
            {
                if (_preferredIndex is { } preferred && i != preferred) continue;
                if (SDL_IsGameController(i) == 0) continue;
                _pad = SDL_GameControllerOpen(i);
                if (_pad != IntPtr.Zero)
                {
                    Name = Marshal.PtrToStringUTF8(SDL_GameControllerName(_pad)) ?? "Controller";
                    _type = SDL_GameControllerGetType(_pad);
                    Family = _type is 3 or 4 or 7 ? PadFamily.PlayStation : _type is 5 or 11 or 12 or 13 ? PadFamily.Nintendo : PadFamily.Xbox;
                    break;
                }
            }
        }
        Connected = _pad != IntPtr.Zero;
        if (!Connected) return result;
        uint buttons = 0;
        for (var i = 0; i <= 14; i++) if (SDL_GameControllerGetButton(_pad, i) != 0) buttons |= 1u << i;
        var x = SDL_GameControllerGetAxis(_pad, 0);
        var y = SDL_GameControllerGetAxis(_pad, 1);
        // The stick needs a clear push to register and a clear release to stop, and only its stronger direction counts,
        // so a wobbling stick or a diagonal does not press several directions at once.
        var horizontal = Math.Abs(x) >= Math.Abs(y);
        _stickLeft = x < -16000 || (_stickLeft && x < -9000) ; _stickRight = x > 16000 || (_stickRight && x > 9000);
        _stickUp = y < -16000 || (_stickUp && y < -9000); _stickDown = y > 16000 || (_stickDown && y > 9000);
        if (horizontal) { if (_stickLeft) buttons |= 1u << 13; if (_stickRight) buttons |= 1u << 14; }
        else { if (_stickUp) buttons |= 1u << 11; if (_stickDown) buttons |= 1u << 12; }
        // Select + Start (SDL buttons 4 and 6) is one virtual button, 15: the Control centre. Guide / PS is left alone.
        if ((buttons & (1u << 4)) != 0 && (buttons & (1u << 6)) != 0) buttons |= 1u << 15;
        var mapping = new (int, PadAction)[] { (11, PadAction.Up), (12, PadAction.Down),
            (13, PadAction.Left), (14, PadAction.Right), (0, PadAction.Accept), (1, PadAction.Back),
            (2, PadAction.Library), (3, PadAction.Settings), (9, PadAction.Previous), (10, PadAction.Next),
            (15, PadAction.Menu) };
        foreach (var (bit, action) in mapping)
        {
            var held = (buttons & (1u << bit)) != 0;
            if (!active || !held) { _repeats.Remove(action); _holdStart.Remove(action); continue; }
            var vertical = action is PadAction.Up or PadAction.Down;
            if ((_previous & (1u << bit)) == 0)
            {
                result.Add(action); _holdStart[action] = now; _repeats[action] = now + 350;
            }
            else if (action is PadAction.Up or PadAction.Down or PadAction.Left or PadAction.Right &&
                _repeats.TryGetValue(action, out var at) && now >= at)
            {
                // A held direction speeds up the longer it is held, as on the console. Left and Right adjust values, so they stay at one speed.
                var gap = !vertical ? 85 : _holdStart.TryGetValue(action, out var since) && now - since > 800 ? 50 : 75;
                result.Add(action); _repeats[action] = now + gap;
            }
        }
        // Start on its own is the console's Options button; with Select it is the Control centre chord above.
        var start = (buttons & (1u << 6)) != 0;
        if (start && (buttons & (1u << 4)) != 0) _startChorded = true;
        if ((_previous & (1u << 6)) != 0 && !start)
        {
            if (!_startChorded) result.Add(PadAction.Options);
            _startChorded = false;
        }
        _previous = buttons;
        return result;
    }

    public void Dispose()
    {
        if (_pad != IntPtr.Zero) SDL_GameControllerClose(_pad);
        if (_ready) SDL_QuitSubSystem(0x2200);
    }
    [DllImport(Sdl)] private static extern int SDL_InitSubSystem(uint flags);
    [DllImport(Sdl)] private static extern void SDL_QuitSubSystem(uint flags);
    [DllImport(Sdl)] private static extern int SDL_SetHint(string name, string value);
    [DllImport(Sdl)] private static extern void SDL_PumpEvents();
    [DllImport(Sdl)] private static extern void SDL_GameControllerUpdate();
    [DllImport(Sdl)] private static extern void SDL_FlushEvents(uint minimum, uint maximum);
    [DllImport(Sdl)] private static extern int SDL_NumJoysticks();
    [DllImport(Sdl)] private static extern int SDL_IsGameController(int index);
    [DllImport(Sdl)] private static extern IntPtr SDL_GameControllerOpen(int index);
    [DllImport(Sdl)] private static extern void SDL_GameControllerClose(IntPtr pad);
    [DllImport(Sdl)] private static extern int SDL_GameControllerGetAttached(IntPtr pad);
    [DllImport(Sdl)] private static extern byte SDL_GameControllerGetButton(IntPtr pad, int button);
    [DllImport(Sdl)] private static extern short SDL_GameControllerGetAxis(IntPtr pad, int axis);
    [DllImport(Sdl)] private static extern IntPtr SDL_GameControllerName(IntPtr pad);
    [DllImport(Sdl)] private static extern int SDL_GameControllerGetType(IntPtr pad);
}
