using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using KLab.Monocle.Core;

namespace KLab.Monocle.App;

/// <summary>
/// Dedicated high-priority background message-pump host for a Win32 <c>WH_MOUSE_LL</c> hook.
/// Runs completely off the SDL/D3D11 render thread so render stalls can never trigger Windows'
/// 300 ms <c>LowLevelHooksTimeout</c> silent unhook, and executes strictly lock-free,
/// allocation-free classification via <see cref="PhysicalMouseHookState"/>.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class Win32PhysicalMouseHook : IDisposable
{
    private const int WhMouseLl = 14;
    private const uint WmQuit = 0x0012u;

    private readonly PhysicalMouseHookState _state;
    private readonly LowLevelMouseProc _hookProc; // Strong reference prevents GC collection while hook is live.
    private readonly ManualResetEventSlim _readyEvent = new(false);
    private readonly Thread _hookThread;

    private nint _hookHandle;
    private uint _nativeThreadId;
    private int _isActive;
    private int _disposed;
    private string? _diagnosticError;

    public Win32PhysicalMouseHook(long watchdogTimeoutMs = PhysicalMouseHookState.DefaultWatchdogTimeoutMs)
    {
        _state = new PhysicalMouseHookState(watchdogTimeoutMs);
        _hookProc = HookCallback;
        _hookThread = new Thread(HookThreadMain)
        {
            IsBackground = true,
            Name = "Monocle.PhysicalMouseHook",
            Priority = ThreadPriority.AboveNormal,
        };
        _hookThread.Start();

        if (!_readyEvent.Wait(TimeSpan.FromSeconds(2)))
        {
            _diagnosticError = "Timed out waiting for WH_MOUSE_LL hook thread startup.";
        }
    }

    public bool IsActive => Volatile.Read(ref _isActive) != 0 && Volatile.Read(ref _disposed) == 0;
    public string? DiagnosticError => _diagnosticError;

    public void UpdateCaptureHeartbeat(bool shouldSwallowPhysicalMouse)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _state.UpdateCaptureHeartbeat(shouldSwallowPhysicalMouse, Environment.TickCount64);
    }

    public bool HasRecentInjectedMouseButton(long windowMs = PhysicalMouseHookState.DefaultInjectedClickWindowMs) =>
        IsActive && _state.HasRecentInjectedMouseButton(Environment.TickCount64, windowMs);

    private void HookThreadMain()
    {
        _nativeThreadId = GetCurrentThreadId();
        nint moduleHandle = GetModuleHandleW(null);
        nint handle = SetWindowsHookExW(WhMouseLl, _hookProc, moduleHandle, 0u);
        if (handle == nint.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            _diagnosticError = $"SetWindowsHookExW(WH_MOUSE_LL) failed with Win32 error {err}.";
            Volatile.Write(ref _isActive, 0);
            _readyEvent.Set();
            return;
        }

        Volatile.Write(ref _hookHandle, handle);
        Volatile.Write(ref _isActive, 1);
        _readyEvent.Set();

        try
        {
            while (GetMessageW(out Msg msg, nint.Zero, 0u, 0u) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        finally
        {
            Volatile.Write(ref _isActive, 0);
            _state.UpdateCaptureHeartbeat(false, Environment.TickCount64);
            nint toUnhook = Interlocked.Exchange(ref _hookHandle, nint.Zero);
            if (toUnhook != nint.Zero)
            {
                UnhookWindowsHookEx(toUnhook);
            }
        }
    }

    private unsafe nint HookCallback(int nCode, nuint wParam, nint lParam)
    {
        if (nCode >= 0 && lParam != nint.Zero)
        {
            MsllHookStruct* info = (MsllHookStruct*)lParam;
            PhysicalMouseHookDecision decision = _state.Evaluate(
                wmMessage: (uint)wParam,
                mouseData: info->mouseData,
                llFlags: info->flags,
                nowTickMs: Environment.TickCount64);

            if (decision == PhysicalMouseHookDecision.Swallow)
            {
                return (nint)1;
            }
        }

        return CallNextHookEx(Volatile.Read(ref _hookHandle), nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _state.UpdateCaptureHeartbeat(false, Environment.TickCount64);
        Volatile.Write(ref _isActive, 0);

        uint tid = Volatile.Read(ref _nativeThreadId);
        if (tid != 0u)
        {
            PostThreadMessageW(tid, WmQuit, nuint.Zero, nint.Zero);
        }

        if (_hookThread.IsAlive)
        {
            _hookThread.Join(1000);
        }

        _readyEvent.Dispose();
    }

    private delegate nint LowLevelMouseProc(int nCode, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsllHookStruct
    {
        public Point pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public nuint dwExtraInfo;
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookExW(
        int idHook,
        LowLevelMouseProc lpfn,
        nint hMod,
        uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hhk);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hhk, int nCode, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Msg lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(ref Msg lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessageW(uint idThread, uint msg, nuint wParam, nint lParam);
}
