using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using KLab.Monocle.Core;
using SDL3;

namespace KLab.Monocle.App;

/// <summary>
/// Lightweight Win32 Raw Input listener (<c>RIDEV_INPUTSINK</c>) on a message-only window.
/// Feeds strictly physical hardware HID mouse &amp; keyboard packets (<c>hDevice != 0</c>, relative-only)
/// via <see cref="RawInputFilter"/> so software-injected desktop cursor events (e.g. VR overlay
/// <c>SetCursorPos</c>/<c>SendInput</c>) never perturb Monocle's Look Mode, Hand Mode, or VR triggers.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class Win32RawInputBridge : IDisposable
{
    private const int WmInput = 0x00FF;
    private const uint RimTypeMouse = 0;
    private const uint RimTypeKeyboard = 1;
    private const uint RidInput = 0x10000003;
    private const uint RidevInputSink = 0x00000100;
    private const ushort RiKeyBreak = 0x0001;
    private const ushort RiKeyE0 = 0x0002;

    private const uint PmRemove = 0x0001;
    private static readonly nint HwndMessage = new(-3);

    private readonly WndProcDelegate _wndProc;
    private readonly nint _hwnd;
    private readonly ushort _classAtom;
    private readonly bool[] _keyState = new bool[512];
    private SDL.MouseButtonFlags _mouseButtons;
    private bool _forwardMouse;
    private bool _forwardKeyboard;
    private bool _cursorConfined;
    private nint _confinedHwnd;
    private bool _disposed;

    public Action<float, float>? MouseDelta;
    public Action<byte, bool>? MouseButton;
    public Action<float>? MouseWheel;
    public Action<SDL.Scancode, bool>? KeyEvent;

    public bool IsAvailable => _hwnd != nint.Zero && !_disposed;
    public ReadOnlySpan<bool> KeyState => _keyState;
    public SDL.MouseButtonFlags MouseButtons => _mouseButtons;

    public bool AltHeld =>
        _keyState[(int)SDL.Scancode.LAlt] || _keyState[(int)SDL.Scancode.RAlt];

    public bool CtrlHeld =>
        _keyState[(int)SDL.Scancode.LCtrl] || _keyState[(int)SDL.Scancode.RCtrl];

    public Win32RawInputBridge()
    {
        _wndProc = WindowProc;
        string className = $"MonocleRawInputSink_{Environment.ProcessId}_{Guid.NewGuid():N}";
        var wc = new WndClassEx
        {
            cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandleW(null),
            lpszClassName = className,
        };

        _classAtom = RegisterClassExW(ref wc);
        if (_classAtom == 0)
        {
            return;
        }

        _hwnd = CreateWindowExW(
            0,
            className,
            "MonocleRawInputSink",
            0,
            0, 0, 0, 0,
            HwndMessage,
            nint.Zero,
            wc.hInstance,
            nint.Zero);

        if (_hwnd == nint.Zero)
        {
            return;
        }

        RawInputDevice[] devices =
        [
            new RawInputDevice
            {
                usUsagePage = 0x01, // Generic Desktop Controls
                usUsage = 0x02,     // Mouse
                dwFlags = RidevInputSink,
                hwndTarget = _hwnd,
            },
            new RawInputDevice
            {
                usUsagePage = 0x01, // Generic Desktop Controls
                usUsage = 0x06,     // Keyboard
                dwFlags = RidevInputSink,
                hwndTarget = _hwnd,
            },
        ];

        if (!RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RawInputDevice>()))
        {
            DestroyWindow(_hwnd);
            _hwnd = nint.Zero;
        }
    }

    public static uint GetForegroundProcessId()
    {
        nint fg = GetForegroundWindow();
        if (fg == nint.Zero)
        {
            return 0u;
        }

        _ = GetWindowThreadProcessId(fg, out uint pid);
        return pid;
    }

    public void SetForwardingMode(
        bool forwardMouse,
        bool forwardKeyboard,
        bool confineCursor,
        nint confineTargetHwnd = default)
    {
        bool anyBefore = _forwardMouse || _forwardKeyboard;
        bool anyAfter = forwardMouse || forwardKeyboard;

        _forwardMouse = forwardMouse;
        _forwardKeyboard = forwardKeyboard;

        if (!forwardMouse)
        {
            _mouseButtons = 0;
        }

        if (!anyAfter && anyBefore)
        {
            Array.Clear(_keyState);
        }

        SetCursorConfined(confineCursor, confineTargetHwnd);
    }

    public void ReleaseCursorConfinementUnconditionally()
    {
        ClipCursor(nint.Zero);
        _cursorConfined = false;
        _confinedHwnd = nint.Zero;
    }

    public void SetCursorConfined(bool confined, nint targetHwnd = default)
    {
        if (confined)
        {
            nint hwnd = targetHwnd != nint.Zero ? targetHwnd : GetForegroundWindow();
            if (hwnd == nint.Zero || !IsWindowVisible(hwnd) || IsIconic(hwnd))
            {
                return;
            }

            if (!TryGetClientScreenRect(hwnd, out ScreenRect clientRect) ||
                !CursorConfinementPolicy.TryComputeCenterPinRect(in clientRect, out ScreenRect pinRect))
            {
                return;
            }

            // Always verify live OS clip rect: Windows and SDL3 (e.g. WM_LBUTTONUP / WM_ACTIVATE /
            // WM_CAPTURECHANGED) silently clear ClipCursor, and window move/resize shifts the center.
            if (_cursorConfined &&
                _confinedHwnd == hwnd &&
                GetClipCursor(out Rect currentOsClip) &&
                CursorConfinementPolicy.IsClipRectValidForClient(
                    new ScreenRect(currentOsClip.Left, currentOsClip.Top, currentOsClip.Right, currentOsClip.Bottom),
                    in clientRect))
            {
                return;
            }

            var clip = new Rect
            {
                Left = pinRect.Left,
                Top = pinRect.Top,
                Right = pinRect.Right,
                Bottom = pinRect.Bottom,
            };
            if (ClipCursor(ref clip))
            {
                _cursorConfined = true;
                _confinedHwnd = hwnd;
            }
        }
        else if (_cursorConfined)
        {
            ClipCursor(nint.Zero);
            _cursorConfined = false;
            _confinedHwnd = nint.Zero;
        }
    }

    private static bool TryGetClientScreenRect(nint hwnd, out ScreenRect rect)
    {
        if (!GetClientRect(hwnd, out Rect client) || client.Right <= client.Left || client.Bottom <= client.Top)
        {
            rect = default;
            return false;
        }

        var topLeft = new Point { X = client.Left, Y = client.Top };
        var bottomRight = new Point { X = client.Right, Y = client.Bottom };
        if (!ClientToScreen(hwnd, ref topLeft) || !ClientToScreen(hwnd, ref bottomRight))
        {
            rect = default;
            return false;
        }

        rect = new ScreenRect(topLeft.X, topLeft.Y, bottomRight.X, bottomRight.Y);
        return rect.IsValid;
    }

    public void PumpMessages()
    {
        if (_hwnd == nint.Zero || _disposed)
        {
            return;
        }

        while (PeekMessageW(out Msg msg, _hwnd, 0, 0, PmRemove))
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    private nint WindowProc(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        if (msg == WmInput)
        {
            ProcessRawInput(lParam);
            return nint.Zero;
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private unsafe void ProcessRawInput(nint hRawInput)
    {
        if (!_forwardMouse && !_forwardKeyboard)
        {
            return;
        }

        uint size = 0;
        uint headerSize = (uint)Marshal.SizeOf<RawInputHeader>();
        if (GetRawInputData(hRawInput, RidInput, nint.Zero, ref size, headerSize) != 0 || size == 0 || size > 1024)
        {
            return;
        }

        byte* buf = stackalloc byte[(int)size];
        if (GetRawInputData(hRawInput, RidInput, (nint)buf, ref size, headerSize) != size)
        {
            return;
        }

        RawInputHeader header = *(RawInputHeader*)buf;
        if (header.dwType == RimTypeMouse)
        {
            if (!_forwardMouse || size < headerSize + (uint)Marshal.SizeOf<RawMouse>())
            {
                return;
            }

            RawMouse mouse = *(RawMouse*)(buf + headerSize);
            var packet = new RawMousePacket(
                DeviceHandle: header.hDevice,
                Flags: (RawMouseFlags)mouse.usFlags,
                ButtonFlags: (RawMouseButtonFlags)mouse.usButtonFlags,
                ButtonData: mouse.usButtonData,
                LastX: mouse.lLastX,
                LastY: mouse.lLastY);

            if (!RawInputFilter.TryFilterMousePacket(
                    in packet,
                    out int deltaX,
                    out int deltaY,
                    out RawMouseButtonFlags flags,
                    out float wheelNotches))
            {
                return;
            }

            if (deltaX != 0 || deltaY != 0)
            {
                MouseDelta?.Invoke(deltaX, deltaY);
            }

            if ((flags & RawMouseButtonFlags.LeftDown) != 0) EmitMouseButton(SDL.ButtonLeft, SDL.MouseButtonFlags.Left, true);
            if ((flags & RawMouseButtonFlags.LeftUp) != 0) EmitMouseButton(SDL.ButtonLeft, SDL.MouseButtonFlags.Left, false);
            if ((flags & RawMouseButtonFlags.RightDown) != 0) EmitMouseButton(SDL.ButtonRight, SDL.MouseButtonFlags.Right, true);
            if ((flags & RawMouseButtonFlags.RightUp) != 0) EmitMouseButton(SDL.ButtonRight, SDL.MouseButtonFlags.Right, false);
            if ((flags & RawMouseButtonFlags.MiddleDown) != 0) EmitMouseButton(SDL.ButtonMiddle, SDL.MouseButtonFlags.Middle, true);
            if ((flags & RawMouseButtonFlags.MiddleUp) != 0) EmitMouseButton(SDL.ButtonMiddle, SDL.MouseButtonFlags.Middle, false);
            if ((flags & RawMouseButtonFlags.Button4Down) != 0) EmitMouseButton(SDL.ButtonX1, SDL.MouseButtonFlags.X1, true);
            if ((flags & RawMouseButtonFlags.Button4Up) != 0) EmitMouseButton(SDL.ButtonX1, SDL.MouseButtonFlags.X1, false);
            if ((flags & RawMouseButtonFlags.Button5Down) != 0) EmitMouseButton(SDL.ButtonX2, SDL.MouseButtonFlags.X2, true);
            if ((flags & RawMouseButtonFlags.Button5Up) != 0) EmitMouseButton(SDL.ButtonX2, SDL.MouseButtonFlags.X2, false);

            if (wheelNotches != 0f)
            {
                MouseWheel?.Invoke(wheelNotches);
            }
        }
        else if (header.dwType == RimTypeKeyboard)
        {
            if (size < headerSize + (uint)Marshal.SizeOf<RawKeyboard>())
            {
                return;
            }

            RawKeyboard kb = *(RawKeyboard*)(buf + headerSize);
            var kbPacket = new RawKeyboardPacket(header.hDevice, kb.MakeCode, kb.Flags);
            if (!RawInputFilter.IsPhysicalKeyboardPacket(in kbPacket))
            {
                return;
            }

            bool isUp = (kb.Flags & RiKeyBreak) != 0;
            bool isE0 = (kb.Flags & RiKeyE0) != 0;
            SDL.Scancode sc = MapScanCodeToSdlScancode(kb.MakeCode, isE0);
            if (sc == SDL.Scancode.Unknown)
            {
                return;
            }

            int idx = (int)sc;
            if (idx >= 0 && idx < _keyState.Length)
            {
                bool wasDown = _keyState[idx];
                _keyState[idx] = !isUp;
                if (!isUp && wasDown)
                {
                    // Suppress OS key-repeat on KeyDown to match SDL.Key.Repeat == false.
                    return;
                }
            }

            if (_forwardKeyboard)
            {
                KeyEvent?.Invoke(sc, !isUp);
            }
        }
    }

    private void EmitMouseButton(byte sdlButton, SDL.MouseButtonFlags mask, bool down)
    {
        if (down) _mouseButtons |= mask;
        else _mouseButtons &= ~mask;
        MouseButton?.Invoke(sdlButton, down);
    }

    internal static SDL.Scancode MapScanCodeToSdlScancode(ushort makeCode, bool extended)
    {
        if (extended)
        {
            return makeCode switch
            {
                0x1D => SDL.Scancode.RCtrl,
                0x38 => SDL.Scancode.RAlt,
                0x47 => SDL.Scancode.Home,
                0x48 => SDL.Scancode.Up,
                0x49 => SDL.Scancode.Pageup,
                0x4B => SDL.Scancode.Left,
                0x4D => SDL.Scancode.Right,
                0x4F => SDL.Scancode.End,
                0x50 => SDL.Scancode.Down,
                0x51 => SDL.Scancode.Pagedown,
                0x52 => SDL.Scancode.Insert,
                0x53 => SDL.Scancode.Delete,
                0x5B => SDL.Scancode.LGUI,
                0x5C => SDL.Scancode.RGUI,
                _ => SDL.Scancode.Unknown,
            };
        }

        return makeCode switch
        {
            0x01 => SDL.Scancode.Escape,
            0x02 => SDL.Scancode.Alpha1,
            0x03 => SDL.Scancode.Alpha2,
            0x04 => SDL.Scancode.Alpha3,
            0x05 => SDL.Scancode.Alpha4,
            0x06 => SDL.Scancode.Alpha5,
            0x07 => SDL.Scancode.Alpha6,
            0x08 => SDL.Scancode.Alpha7,
            0x09 => SDL.Scancode.Alpha8,
            0x0A => SDL.Scancode.Alpha9,
            0x0B => SDL.Scancode.Alpha0,
            0x0C => SDL.Scancode.Minus,
            0x0D => SDL.Scancode.Equals,
            0x0E => SDL.Scancode.Backspace,
            0x0F => SDL.Scancode.Tab,
            0x10 => SDL.Scancode.Q,
            0x11 => SDL.Scancode.W,
            0x12 => SDL.Scancode.E,
            0x13 => SDL.Scancode.R,
            0x14 => SDL.Scancode.T,
            0x15 => SDL.Scancode.Y,
            0x16 => SDL.Scancode.U,
            0x17 => SDL.Scancode.I,
            0x18 => SDL.Scancode.O,
            0x19 => SDL.Scancode.P,
            0x1A => SDL.Scancode.Leftbracket,
            0x1B => SDL.Scancode.Rightbracket,
            0x1C => SDL.Scancode.Return,
            0x1D => SDL.Scancode.LCtrl,
            0x1E => SDL.Scancode.A,
            0x1F => SDL.Scancode.S,
            0x20 => SDL.Scancode.D,
            0x21 => SDL.Scancode.F,
            0x22 => SDL.Scancode.G,
            0x23 => SDL.Scancode.H,
            0x24 => SDL.Scancode.J,
            0x25 => SDL.Scancode.K,
            0x26 => SDL.Scancode.L,
            0x27 => SDL.Scancode.Semicolon,
            0x28 => SDL.Scancode.Apostrophe,
            0x29 => SDL.Scancode.Grave,
            0x2A => SDL.Scancode.LShift,
            0x2B => SDL.Scancode.Backslash,
            0x2C => SDL.Scancode.Z,
            0x2D => SDL.Scancode.X,
            0x2E => SDL.Scancode.C,
            0x2F => SDL.Scancode.V,
            0x30 => SDL.Scancode.B,
            0x31 => SDL.Scancode.N,
            0x32 => SDL.Scancode.M,
            0x33 => SDL.Scancode.Comma,
            0x34 => SDL.Scancode.Period,
            0x35 => SDL.Scancode.Slash,
            0x36 => SDL.Scancode.RShift,
            0x38 => SDL.Scancode.LAlt,
            0x39 => SDL.Scancode.Space,
            0x3A => SDL.Scancode.Capslock,
            0x3B => SDL.Scancode.F1,
            0x3C => SDL.Scancode.F2,
            0x3D => SDL.Scancode.F3,
            0x3E => SDL.Scancode.F4,
            0x3F => SDL.Scancode.F5,
            0x40 => SDL.Scancode.F6,
            0x41 => SDL.Scancode.F7,
            0x42 => SDL.Scancode.F8,
            0x43 => SDL.Scancode.F9,
            0x44 => SDL.Scancode.F10,
            0x57 => SDL.Scancode.F11,
            0x58 => SDL.Scancode.F12,
            _ => SDL.Scancode.Unknown,
        };
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SetCursorConfined(false);
        if (_hwnd != nint.Zero)
        {
            DestroyWindow(_hwnd);
        }
    }

    private delegate nint WndProcDelegate(nint hwnd, uint msg, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public nint hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint dwType;
        public uint dwSize;
        public nint hDevice;
        public nuint wParam;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct RawMouse
    {
        [FieldOffset(0)] public ushort usFlags;
        [FieldOffset(4)] public uint ulButtons;
        [FieldOffset(4)] public ushort usButtonFlags;
        [FieldOffset(6)] public ushort usButtonData;
        [FieldOffset(8)] public uint ulRawButtons;
        [FieldOffset(12)] public int lLastX;
        [FieldOffset(16)] public int lLastY;
        [FieldOffset(20)] public uint ulExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboard
    {
        public ushort MakeCode;
        public ushort Flags;
        public ushort Reserved;
        public ushort VKey;
        public uint Message;
        public uint ExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WndClassEx lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(
        [In] RawInputDevice[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(
        nint hRawInput, uint uiCommand, nint pData, ref uint pcbSize, uint cbSizeHeader);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessageW(out Msg lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern nint DefWindowProcW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint hWnd, ref Point lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClipCursor(out Rect lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClipCursor(ref Rect lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClipCursor(nint lpRect);
}
