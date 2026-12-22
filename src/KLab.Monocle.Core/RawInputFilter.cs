namespace KLab.Monocle.Core;

/// <summary>
/// Win32 <c>RAWMOUSE.usFlags</c> bitmask used to separate physical relative HID mice from
/// software-injected absolute pointer events (such as VR overlay <c>SendInput</c> / <c>SetCursorPos</c>).
/// </summary>
[Flags]
public enum RawMouseFlags : ushort
{
    MoveRelative = 0x0000,
    MoveAbsolute = 0x0001,
    VirtualDesktop = 0x0002,
    AttributesChanged = 0x0004,
    MoveNoCoalesce = 0x0008,
}

/// <summary>
/// Win32 <c>RAWMOUSE.usButtonFlags</c> bitmask.
/// </summary>
[Flags]
public enum RawMouseButtonFlags : ushort
{
    None = 0x0000,
    LeftDown = 0x0001,
    LeftUp = 0x0002,
    RightDown = 0x0004,
    RightUp = 0x0008,
    MiddleDown = 0x0010,
    MiddleUp = 0x0020,
    Button4Down = 0x0040,
    Button4Up = 0x0080,
    Button5Down = 0x0100,
    Button5Up = 0x0200,
    Wheel = 0x0400,
}

/// <summary>
/// Platform-independent representation of a decoded Win32 <c>WM_INPUT</c> mouse packet.
/// </summary>
public readonly record struct RawMousePacket(
    nint DeviceHandle,
    RawMouseFlags Flags,
    RawMouseButtonFlags ButtonFlags,
    ushort ButtonData,
    int LastX,
    int LastY);

/// <summary>
/// Platform-independent representation of a decoded Win32 <c>WM_INPUT</c> keyboard packet.
/// </summary>
public readonly record struct RawKeyboardPacket(
    nint DeviceHandle,
    ushort MakeCode,
    ushort Flags);

/// <summary>
/// Pure hardware-only filter for Win32 Raw Input packets.
/// Rejects software-injected events (<c>hDevice == 0</c> from <c>SendInput</c>/<c>mouse_event</c>/<c>keybd_event</c>)
/// and absolute/virtual-desktop pointer packets (<c>MOUSE_MOVE_ABSOLUTE</c> / <c>MOUSE_VIRTUAL_DESKTOP</c>)
/// so desktop cursor injection can never perturb Monocle's Look Mode, Hand Mode, or VR triggers.
/// </summary>
public static class RawInputFilter
{
    public const ushort KeyboardOverrunMakeCode = 0x00FF;

    public static bool IsPhysicalMousePacket(in RawMousePacket packet)
    {
        if (packet.DeviceHandle == nint.Zero)
        {
            return false;
        }

        if ((packet.Flags & (RawMouseFlags.MoveAbsolute | RawMouseFlags.VirtualDesktop)) != 0)
        {
            return false;
        }

        return true;
    }

    public static bool TryFilterMousePacket(
        in RawMousePacket packet,
        out int deltaX,
        out int deltaY,
        out RawMouseButtonFlags buttonFlags,
        out float wheelNotches)
    {
        if (!IsPhysicalMousePacket(in packet))
        {
            deltaX = 0;
            deltaY = 0;
            buttonFlags = RawMouseButtonFlags.None;
            wheelNotches = 0f;
            return false;
        }

        deltaX = packet.LastX;
        deltaY = packet.LastY;
        buttonFlags = packet.ButtonFlags;
        wheelNotches = (packet.ButtonFlags & RawMouseButtonFlags.Wheel) != 0
            ? unchecked((short)packet.ButtonData) / 120f
            : 0f;
        return true;
    }

    public static bool IsPhysicalKeyboardPacket(in RawKeyboardPacket packet)
    {
        if (packet.DeviceHandle == nint.Zero)
        {
            return false;
        }

        if (packet.MakeCode == KeyboardOverrunMakeCode)
        {
            return false;
        }

        return true;
    }
}
