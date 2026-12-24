using System.ComponentModel;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KLab.Monocle.Core;

public static class ShmConstants
{
    public const string DefaultShmName = @"Local\MonocleDriverState";
    public const string ShmEnvVar = "MONOCLE_DRIVER_SHM";
    public const string HostRunningEventName = @"Local\MonocleHostRunning";
    public const string ForceDriverEnvVar = "MONOCLE_FORCE_DRIVER";

    public const uint Magic = 0x4D4E434Cu; // 'MNCL'
    public const uint Version = 1u;
    public const int RegionSize = 2624;
    public const int HapticRingCapacity = 64;
    public const int HapticRingMask = HapticRingCapacity - 1;

    public const int HeaderOffset = 0;
    public const int HostOffset = 64;
    public const int TelemetryOffset = 448;
    public const int HapticsOffset = 576;

    // ShmPose::flags
    public const uint PoseFlagConnected = 1u << 0;
    public const uint PoseFlagProximity = 1u << 1;

    // ShmControllerInput::buttonsMask
    public const uint BtnSystemClick = 1u << 0;
    public const uint BtnMenuClick = 1u << 1;
    public const uint BtnPrimaryClick = 1u << 2;
    public const uint BtnSecondaryClick = 1u << 3;
    public const uint BtnJoystickClick = 1u << 4;
    public const uint BtnThumbRestTouch = 1u << 5;
    public const uint BtnTriggerClick = 1u << 6;
    public const uint BtnTriggerTouch = 1u << 7;
    public const uint BtnGripClick = 1u << 8;
    public const uint BtnGripTouch = 1u << 9;
    public const uint BtnPrimaryTouch = 1u << 10;
    public const uint BtnSecondaryTouch = 1u << 11;
    public const uint BtnJoystickTouch = 1u << 12;
    public const uint BtnExplicitFingerCurls = 1u << 13;

    // ShmTelemetryBlock::driverFlags
    public const uint DriverFlagActive = 1u << 0;
    public const uint DriverFlagHmdConnected = 1u << 1;
    public const uint DriverFlagLeftConnected = 1u << 2;
    public const uint DriverFlagRightConnected = 1u << 3;
    public const uint DriverFlagDashboardActive = 1u << 4;
    public const uint DriverFlagSceneAppActive = 1u << 5;
    public const uint DriverFlagDashboardOrHomeActive = 1u << 6;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public unsafe struct ShmPose
{
    public fixed double Pos[3];
    public fixed double Rot[4]; // x, y, z, w
    public fixed float Vel[3];
    public fixed float AngVel[3];
    public uint Flags;
    public uint Reserved;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public unsafe struct ShmControllerInput
{
    public float Trigger;
    public float Grip;
    public float JoystickX;
    public float JoystickY;
    public uint ButtonsMask;
    public fixed float FingerCurls[5]; // thumb, index, middle, ring, pinky
    public uint Reserved0;
    public uint Reserved1;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct ShmHostBlock
{
    public ulong SeqLock;
    public ulong TimestampUs;
    public ShmPose Hmd;
    public ShmPose LeftHand;
    public ShmPose RightHand;
    public ShmControllerInput LeftInput;
    public ShmControllerInput RightInput;
    public uint UserActivitySeq;
    public uint Reserved;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public unsafe struct ShmTelemetryBlock
{
    public ulong PresentFrameCount;
    public ulong VsyncFrameCount;
    public ulong SharedTextureHandle;
    public uint TextureWidth;
    public uint TextureHeight;
    public uint EyeWidth;
    public uint EyeHeight;
    public uint RefreshRateMilliHz;
    public uint HmdObjectId;
    public uint LeftObjectId;
    public uint RightObjectId;
    public float HorizontalFovDeg;
    public uint DriverFlags;
    public ulong HapticWriteIndex;
    public ulong DriverHeartbeatTick;
    public ulong DriverHeartbeatUs;
    public fixed byte Reserved[40];
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct ShmHapticEvent
{
    public ulong Sequence;
    public ulong TimestampUs;
    public uint Hand; // 0 = Left, 1 = Right
    public float DurationSec;
    public float FrequencyHz;
    public float Amplitude;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public unsafe struct ShmHeader
{
    public uint Magic;
    public uint Version;
    public uint StructSize;
    public uint Reserved0;
    public ulong DriverPid;
    public ulong HostPid;
    public uint DesiredDisplayWidth;
    public uint DesiredDisplayHeight;
    public uint DesiredRefreshRateMilliHz;
    public uint Reserved1;
    public fixed byte Reserved[16];
}

[StructLayout(LayoutKind.Explicit, Size = ShmConstants.RegionSize)]
public struct MonocleShmRegion
{
    [FieldOffset(ShmConstants.HeaderOffset)]
    public ShmHeader Header;

    [FieldOffset(ShmConstants.HostOffset)]
    public ShmHostBlock Host;

    [FieldOffset(ShmConstants.TelemetryOffset)]
    public ShmTelemetryBlock Telemetry;

    [FieldOffset(ShmConstants.HapticsOffset)]
    public ShmHapticEvent Haptics;
}

/// <summary>
/// Lock-free shared-memory transport matching driver/Monocle.Driver/src/monocle_shm.h (2624 bytes).
/// Supports Windows named shared memory, cross-platform file-backed mappings, and in-memory buffers for tests.
/// </summary>
public sealed unsafe class MonocleSharedMemory : IDisposable
{
    private readonly MemoryMappedFile? _mmf;
    private readonly MemoryMappedViewAccessor? _accessor;
    private readonly GCHandle _pinnedHandle;
    private readonly byte[]? _backingBuffer;
    private byte* _basePtr;
    private bool _accessorAcquired;
    private bool _disposed;
    private ulong _lastReadHapticSequence;

    public string Name { get; }

    private MonocleSharedMemory(
        string name,
        MemoryMappedFile? mmf,
        MemoryMappedViewAccessor? accessor,
        byte[]? backingBuffer,
        GCHandle pinnedHandle,
        byte* basePtr,
        bool accessorAcquired,
        bool initializeHeader)
    {
        Name = name;
        _mmf = mmf;
        _accessor = accessor;
        _backingBuffer = backingBuffer;
        _pinnedHandle = pinnedHandle;
        _basePtr = basePtr;
        _accessorAcquired = accessorAcquired;

        if (initializeHeader)
        {
            InitializeHeaderIfNeeded();
        }
    }

    public static string ResolveShmName(string? shmName = null)
    {
        string? envName = Environment.GetEnvironmentVariable(ShmConstants.ShmEnvVar);
        if (!string.IsNullOrWhiteSpace(shmName))
        {
            return shmName.Trim();
        }
        if (!string.IsNullOrWhiteSpace(envName))
        {
            return envName.Trim();
        }
        return ShmConstants.DefaultShmName;
    }

    /// <summary>
    /// Opens or creates the Windows named shared-memory section (default: Local\MonocleDriverState).
    /// </summary>
    public static MonocleSharedMemory OpenOrCreateNamed(string? shmName = null, bool initializeHeader = true)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Named shared memory sections are only supported on Windows. Use CreateInMemory or OpenFileBacked on non-Windows platforms.");
        }

        string resolved = ResolveShmName(shmName);
        MemoryMappedFile mmf = MemoryMappedFile.CreateOrOpen(resolved, ShmConstants.RegionSize, MemoryMappedFileAccess.ReadWrite);
        MemoryMappedViewAccessor? accessor = null;
        byte* ptr = null;
        try
        {
            accessor = mmf.CreateViewAccessor(0, ShmConstants.RegionSize, MemoryMappedFileAccess.ReadWrite);
            accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
            return new MonocleSharedMemory(resolved, mmf, accessor, null, default, ptr, accessorAcquired: true, initializeHeader);
        }
        catch
        {
            if (ptr is not null && accessor is not null)
            {
                accessor.SafeMemoryMappedViewHandle.ReleasePointer();
            }
            accessor?.Dispose();
            mmf.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Opens or creates a cross-platform file-backed memory-mapped shared region.
    /// </summary>
    public static MonocleSharedMemory OpenFileBacked(string filePath, bool initializeHeader = true)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("File path is required.", nameof(filePath));
        }

        string fullPath = Path.GetFullPath(filePath);
        string? parentDir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        using (var fs = new FileStream(fullPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            if (fs.Length < ShmConstants.RegionSize)
            {
                fs.SetLength(ShmConstants.RegionSize);
            }
        }

        var fileStream = new FileStream(fullPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        MemoryMappedFile? mmf = null;
        MemoryMappedViewAccessor? accessor = null;
        byte* ptr = null;
        try
        {
            mmf = MemoryMappedFile.CreateFromFile(
                fileStream,
                mapName: null,
                capacity: ShmConstants.RegionSize,
                access: MemoryMappedFileAccess.ReadWrite,
                inheritability: HandleInheritability.None,
                leaveOpen: false);
            accessor = mmf.CreateViewAccessor(0, ShmConstants.RegionSize, MemoryMappedFileAccess.ReadWrite);
            accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
            return new MonocleSharedMemory(fullPath, mmf, accessor, null, default, ptr, accessorAcquired: true, initializeHeader);
        }
        catch
        {
            if (ptr is not null && accessor is not null)
            {
                accessor.SafeMemoryMappedViewHandle.ReleasePointer();
            }
            accessor?.Dispose();
            mmf?.Dispose();
            if (mmf is null)
            {
                fileStream.Dispose();
            }
            throw;
        }
    }

    /// <summary>
    /// Creates an in-memory pinned 2624-byte shared region suitable for cross-platform testing.
    /// Passing the same byte[] buffer to two instances simulates host + driver sharing one region.
    /// </summary>
    public static MonocleSharedMemory CreateInMemory(byte[]? backingBuffer = null, bool initializeHeader = true)
    {
        byte[] buffer = backingBuffer ?? new byte[ShmConstants.RegionSize];
        if (buffer.Length < ShmConstants.RegionSize)
        {
            throw new ArgumentException($"Backing buffer must be at least {ShmConstants.RegionSize} bytes.", nameof(backingBuffer));
        }

        GCHandle handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        byte* ptr = (byte*)handle.AddrOfPinnedObject();
        return new MonocleSharedMemory("in-memory", null, null, buffer, handle, ptr, accessorAcquired: false, initializeHeader);
    }

    public byte[]? BackingBuffer => _backingBuffer;

    public ShmHeader ReadHeader()
    {
        ThrowIfDisposed();
        MonocleShmRegion* region = RegionPtr;
        Thread.MemoryBarrier();
        return region->Header;
    }

    public void InitializeHeaderIfNeeded()
    {
        ThrowIfDisposed();
        MonocleShmRegion* region = RegionPtr;
        if (Volatile.Read(ref region->Header.Magic) != ShmConstants.Magic ||
            Volatile.Read(ref region->Header.Version) != ShmConstants.Version ||
            Volatile.Read(ref region->Header.StructSize) != ShmConstants.RegionSize)
        {
            new Span<byte>(_basePtr, ShmConstants.RegionSize).Clear();
            region->Header.Version = ShmConstants.Version;
            region->Header.StructSize = ShmConstants.RegionSize;
            region->Header.Reserved0 = 0;
            Thread.MemoryBarrier();
            Volatile.Write(ref region->Header.Magic, ShmConstants.Magic);
        }

        Volatile.Write(ref region->Header.HostPid, (ulong)Environment.ProcessId);
    }

    /// <summary>
    /// Writes desired virtual HMD display dimensions and refresh rate into the SHM header
    /// so the native driver picks them up consistently on activation.
    /// </summary>
    public void WriteDesiredDisplayConfig(DisplayConfig config)
    {
        ThrowIfDisposed();
        MonocleShmRegion* region = RegionPtr;
        uint width = (uint)Math.Clamp(config.RenderWidth, 640, 7680);
        uint height = (uint)Math.Clamp(config.RenderHeight, 480, 4320);
        uint milliHz = (uint)Math.Round(Math.Clamp(config.RefreshRateHz, 45f, 240f) * 1000.0);
        Volatile.Write(ref region->Header.DesiredDisplayWidth, width);
        Volatile.Write(ref region->Header.DesiredDisplayHeight, height);
        Volatile.Write(ref region->Header.DesiredRefreshRateMilliHz, milliHz);
        Thread.MemoryBarrier();
    }

    /// <summary>
    /// Publishes a host pose/input snapshot using a lock-free SeqLock protocol:
    /// odd sequence -> write payload -> memory barrier -> even sequence.
    /// </summary>
    public void WriteHostState(in MonocleSnapshot snapshot, ulong timestampUs = 0, uint userActivitySeq = 0)
    {
        var block = new ShmHostBlock
        {
            TimestampUs = timestampUs != 0 ? timestampUs : GetMonotonicMicroseconds(),
            Hmd = ToShmPose(snapshot.HmdPose),
            LeftHand = ToShmPose(snapshot.LeftHandPose),
            RightHand = ToShmPose(snapshot.RightHandPose),
            LeftInput = ToShmControllerInput(snapshot.LeftInput),
            RightInput = ToShmControllerInput(snapshot.RightInput),
            UserActivitySeq = userActivitySeq,
            Reserved = 0,
        };
        WriteHostBlock(in block);
    }

    public void WriteHostBlock(in ShmHostBlock block)
    {
        ThrowIfDisposed();
        MonocleShmRegion* region = RegionPtr;

        ulong currentSeq = Volatile.Read(ref region->Host.SeqLock);
        ulong oddSeq = (currentSeq & 1UL) == 0UL ? currentSeq + 1UL : currentSeq + 2UL;

        Volatile.Write(ref region->Host.SeqLock, oddSeq);
        Thread.MemoryBarrier();

        region->Host.TimestampUs = block.TimestampUs != 0 ? block.TimestampUs : GetMonotonicMicroseconds();
        region->Host.Hmd = block.Hmd;
        region->Host.LeftHand = block.LeftHand;
        region->Host.RightHand = block.RightHand;
        region->Host.LeftInput = block.LeftInput;
        region->Host.RightInput = block.RightInput;
        region->Host.UserActivitySeq = block.UserActivitySeq;
        region->Host.Reserved = block.Reserved;

        Thread.MemoryBarrier();
        Volatile.Write(ref region->Host.SeqLock, oddSeq + 1UL);
    }

    /// <summary>
    /// Reads a torn-free host block snapshot using the SeqLock protocol.
    /// </summary>
    public bool TryReadHostBlock(out ShmHostBlock block, int maxSpins = 64)
    {
        ThrowIfDisposed();
        MonocleShmRegion* region = RegionPtr;

        for (int attempt = 0; attempt < maxSpins; attempt++)
        {
            ulong seq1 = Volatile.Read(ref region->Host.SeqLock);
            if ((seq1 & 1UL) != 0UL)
            {
                Thread.SpinWait(4);
                continue;
            }

            Thread.MemoryBarrier();
            ShmHostBlock candidate = region->Host;
            Thread.MemoryBarrier();

            ulong seq2 = Volatile.Read(ref region->Host.SeqLock);
            if (seq1 == seq2)
            {
                block = candidate;
                return true;
            }
        }

        block = default;
        return false;
    }

    public MonocleTelemetrySnapshot ReadTelemetry()
    {
        ThrowIfDisposed();
        MonocleShmRegion* region = RegionPtr;
        Thread.MemoryBarrier();
        ShmTelemetryBlock t = region->Telemetry;
        return new MonocleTelemetrySnapshot(
            PresentFrameCount: Volatile.Read(ref region->Telemetry.PresentFrameCount),
            VsyncFrameCount: Volatile.Read(ref region->Telemetry.VsyncFrameCount),
            SharedTextureHandle: Volatile.Read(ref region->Telemetry.SharedTextureHandle),
            TextureWidth: (int)t.TextureWidth,
            TextureHeight: (int)t.TextureHeight,
            EyeWidth: (int)t.EyeWidth,
            EyeHeight: (int)t.EyeHeight,
            RefreshRateMilliHz: t.RefreshRateMilliHz,
            HmdObjectId: t.HmdObjectId,
            LeftObjectId: t.LeftObjectId,
            RightObjectId: t.RightObjectId,
            HorizontalFovDegrees: t.HorizontalFovDeg,
            DriverFlags: Volatile.Read(ref region->Telemetry.DriverFlags),
            HapticWriteIndex: Volatile.Read(ref region->Telemetry.HapticWriteIndex),
            DriverPid: Volatile.Read(ref region->Header.DriverPid),
            DriverHeartbeatTick: Volatile.Read(ref region->Telemetry.DriverHeartbeatTick),
            DriverHeartbeatUs: Volatile.Read(ref region->Telemetry.DriverHeartbeatUs));
    }

    public void WriteTelemetry(in ShmTelemetryBlock telemetry)
    {
        ThrowIfDisposed();
        MonocleShmRegion* region = RegionPtr;
        region->Telemetry = telemetry;
        Thread.MemoryBarrier();
    }

    /// <summary>
    /// Appends a haptic event into the 64-slot lock-free ring buffer (driver/test producer side).
    /// </summary>
    public ulong PushHapticEvent(HandSide hand, float durationSeconds, float frequencyHz, float amplitude, ulong timestampUs = 0)
    {
        ThrowIfDisposed();
        MonocleShmRegion* region = RegionPtr;

        ulong currentWrite = Volatile.Read(ref region->Telemetry.HapticWriteIndex);
        ulong nextSequence = currentWrite + 1UL;
        int slotIndex = (int)((nextSequence - 1UL) & (ulong)ShmConstants.HapticRingMask);
        ShmHapticEvent* slot = GetHapticSlotPtr(slotIndex);

        // Invalidate sequence during write so readers never observe a half-written slot.
        Volatile.Write(ref slot->Sequence, 0UL);
        Thread.MemoryBarrier();

        slot->TimestampUs = timestampUs != 0 ? timestampUs : GetMonotonicMicroseconds();
        slot->Hand = (uint)hand;
        slot->DurationSec = durationSeconds;
        slot->FrequencyHz = frequencyHz;
        slot->Amplitude = amplitude;

        Thread.MemoryBarrier();
        Volatile.Write(ref slot->Sequence, nextSequence);
        Volatile.Write(ref region->Telemetry.HapticWriteIndex, nextSequence);
        return nextSequence;
    }

    /// <summary>
    /// Reads all haptic events in the 64-slot ring with sequence strictly greater than <paramref name="afterSequence"/>,
    /// ordered by ascending sequence number.
    /// </summary>
    public IReadOnlyList<HapticVibrationEvent> ReadHapticEventsSince(ulong afterSequence, out ulong latestSequence)
    {
        ThrowIfDisposed();
        latestSequence = afterSequence;

        MonocleShmRegion* region = RegionPtr;
        ulong writeIndex = Volatile.Read(ref region->Telemetry.HapticWriteIndex);
        if (writeIndex <= afterSequence)
        {
            return Array.Empty<HapticVibrationEvent>();
        }

        var collected = new List<HapticVibrationEvent>(ShmConstants.HapticRingCapacity);
        for (int i = 0; i < ShmConstants.HapticRingCapacity; i++)
        {
            ShmHapticEvent* slot = GetHapticSlotPtr(i);
            for (int retry = 0; retry < 4; retry++)
            {
                ulong seq1 = Volatile.Read(ref slot->Sequence);
                if (seq1 == 0UL || seq1 <= afterSequence)
                {
                    break;
                }

                Thread.MemoryBarrier();
                ulong ts = slot->TimestampUs;
                uint handRaw = slot->Hand;
                float duration = slot->DurationSec;
                float freq = slot->FrequencyHz;
                float amp = slot->Amplitude;
                Thread.MemoryBarrier();

                ulong seq2 = Volatile.Read(ref slot->Sequence);
                if (seq1 == seq2)
                {
                    HandSide hand = handRaw == (uint)HandSide.Left ? HandSide.Left : HandSide.Right;
                    collected.Add(new HapticVibrationEvent(seq1, ts, hand, duration, freq, amp));
                    if (seq1 > latestSequence)
                    {
                        latestSequence = seq1;
                    }
                    break;
                }
            }
        }

        if (collected.Count > 1)
        {
            collected.Sort(static (a, b) => a.Sequence.CompareTo(b.Sequence));
        }

        return collected;
    }

    /// <summary>
    /// Incrementally drains new haptic events since the previous drain call on this instance.
    /// </summary>
    public IReadOnlyList<HapticVibrationEvent> DrainNewHapticEvents()
    {
        IReadOnlyList<HapticVibrationEvent> events = ReadHapticEventsSince(_lastReadHapticSequence, out ulong latest);
        _lastReadHapticSequence = latest;
        return events;
    }

    public static ShmPose ToShmPose(Pose pose)
    {
        ShmPose shm = default;
        shm.Pos[0] = pose.Position.X;
        shm.Pos[1] = pose.Position.Y;
        shm.Pos[2] = pose.Position.Z;

        Quaternion q = Quaternion.Normalize(pose.Rotation);
        shm.Rot[0] = q.X;
        shm.Rot[1] = q.Y;
        shm.Rot[2] = q.Z;
        shm.Rot[3] = q.W;

        shm.Vel[0] = pose.LinearVelocity.X;
        shm.Vel[1] = pose.LinearVelocity.Y;
        shm.Vel[2] = pose.LinearVelocity.Z;

        shm.AngVel[0] = pose.AngularVelocity.X;
        shm.AngVel[1] = pose.AngularVelocity.Y;
        shm.AngVel[2] = pose.AngularVelocity.Z;

        uint flags = 0;
        if (pose.Connected) flags |= ShmConstants.PoseFlagConnected;
        if (pose.Proximity) flags |= ShmConstants.PoseFlagProximity;
        shm.Flags = flags;
        shm.Reserved = 0;
        return shm;
    }

    public static Pose FromShmPose(in ShmPose shm)
    {
        fixed (ShmPose* p = &shm)
        {
            var pos = new Vector3((float)p->Pos[0], (float)p->Pos[1], (float)p->Pos[2]);
            var rot = Quaternion.Normalize(new Quaternion((float)p->Rot[0], (float)p->Rot[1], (float)p->Rot[2], (float)p->Rot[3]));
            var vel = new Vector3(p->Vel[0], p->Vel[1], p->Vel[2]);
            var angVel = new Vector3(p->AngVel[0], p->AngVel[1], p->AngVel[2]);
            bool connected = (p->Flags & ShmConstants.PoseFlagConnected) != 0;
            bool proximity = (p->Flags & ShmConstants.PoseFlagProximity) != 0;
            return new Pose(pos, rot, connected, vel, angVel, proximity);
        }
    }

    public static ShmControllerInput ToShmControllerInput(ControllerInputState input)
    {
        ShmControllerInput shm = default;
        shm.Trigger = Math.Clamp(input.Trigger, 0f, 1f);
        shm.Grip = Math.Clamp(input.Grip, 0f, 1f);
        shm.JoystickX = Math.Clamp(input.JoystickX, -1f, 1f);
        shm.JoystickY = Math.Clamp(input.JoystickY, -1f, 1f);
        shm.ButtonsMask = input.ToButtonsMask();

        shm.FingerCurls[0] = Math.Clamp(input.FingerCurls.Thumb, 0f, 1f);
        shm.FingerCurls[1] = Math.Clamp(input.FingerCurls.Index, 0f, 1f);
        shm.FingerCurls[2] = Math.Clamp(input.FingerCurls.Middle, 0f, 1f);
        shm.FingerCurls[3] = Math.Clamp(input.FingerCurls.Ring, 0f, 1f);
        shm.FingerCurls[4] = Math.Clamp(input.FingerCurls.Pinky, 0f, 1f);
        shm.Reserved0 = 0;
        shm.Reserved1 = 0;
        return shm;
    }

    public static ControllerInputState FromShmControllerInput(in ShmControllerInput shm)
    {
        fixed (ShmControllerInput* p = &shm)
        {
            uint m = p->ButtonsMask;
            var curls = new FingerCurls(
                Thumb: p->FingerCurls[0],
                Index: p->FingerCurls[1],
                Middle: p->FingerCurls[2],
                Ring: p->FingerCurls[3],
                Pinky: p->FingerCurls[4],
                Explicit: (m & ShmConstants.BtnExplicitFingerCurls) != 0);

            return new ControllerInputState(
                Trigger: p->Trigger,
                Grip: p->Grip,
                JoystickX: p->JoystickX,
                JoystickY: p->JoystickY,
                SystemClick: (m & ShmConstants.BtnSystemClick) != 0,
                MenuClick: (m & ShmConstants.BtnMenuClick) != 0,
                PrimaryClick: (m & ShmConstants.BtnPrimaryClick) != 0,
                SecondaryClick: (m & ShmConstants.BtnSecondaryClick) != 0,
                JoystickClick: (m & ShmConstants.BtnJoystickClick) != 0,
                TriggerClick: (m & ShmConstants.BtnTriggerClick) != 0,
                GripClick: (m & ShmConstants.BtnGripClick) != 0,
                ThumbRestTouch: (m & ShmConstants.BtnThumbRestTouch) != 0,
                TriggerTouch: (m & ShmConstants.BtnTriggerTouch) != 0,
                GripTouch: (m & ShmConstants.BtnGripTouch) != 0,
                PrimaryTouch: (m & ShmConstants.BtnPrimaryTouch) != 0,
                SecondaryTouch: (m & ShmConstants.BtnSecondaryTouch) != 0,
                JoystickTouch: (m & ShmConstants.BtnJoystickTouch) != 0,
                FingerCurls: curls);
        }
    }

    public static ulong GetMonotonicMicroseconds() =>
        (ulong)(Stopwatch.GetTimestamp() * 1_000_000.0 / Stopwatch.Frequency);

    private MonocleShmRegion* RegionPtr => (MonocleShmRegion*)_basePtr;

    private ShmHapticEvent* GetHapticSlotPtr(int slotIndex) =>
        (ShmHapticEvent*)(_basePtr + ShmConstants.HapticsOffset + slotIndex * Unsafe.SizeOf<ShmHapticEvent>());

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_accessorAcquired && _accessor is not null)
        {
            _accessor.SafeMemoryMappedViewHandle.ReleasePointer();
            _accessorAcquired = false;
        }
        _accessor?.Dispose();
        _mmf?.Dispose();
        if (_pinnedHandle.IsAllocated)
        {
            _pinnedHandle.Free();
        }
        _basePtr = null;
    }
}

/// <summary>
/// Tracks native driver liveness from shared-memory flags, per-frame heartbeat ticks, and driver PID survival.
/// Ensures stale shared texture handles are invalidated within &lt;= 0.2s if SteamVR/vrserver exits or crashes.
/// </summary>
public sealed class DriverLivenessTracker
{
    private readonly double _heartbeatTimeoutSeconds;
    private readonly double _pidCheckIntervalSeconds;
    private readonly Func<int, bool> _isProcessAlive;

    private bool _hasObservedActive;
    private ulong _lastHeartbeatTick;
    private ulong _lastHeartbeatUs;
    private ulong _lastPresentFrame;
    private ulong _lastVsyncFrame;
    private ulong _lastCheckedPid;
    private double _lastAliveTimeSeconds;
    private double _lastPidCheckTimeSeconds;
    private bool _lastPidAlive = true;

    public bool IsOnline { get; private set; }

    public DriverLivenessTracker(
        double heartbeatTimeoutSeconds = 0.20,
        Func<int, bool>? isProcessAlive = null,
        double pidCheckIntervalSeconds = 0.05)
    {
        _heartbeatTimeoutSeconds = Math.Clamp(heartbeatTimeoutSeconds, 0.05, 5.0);
        _pidCheckIntervalSeconds = Math.Clamp(pidCheckIntervalSeconds, 0.01, 1.0);
        _isProcessAlive = isProcessAlive ?? DefaultIsProcessAlive;
    }

    public MonocleTelemetrySnapshot Evaluate(in MonocleTelemetrySnapshot raw, double nowSeconds)
    {
        if (!raw.IsDriverActive)
        {
            ResetOffline();
            return SanitizeOffline(in raw);
        }

        bool progressed = !_hasObservedActive ||
            raw.DriverHeartbeatTick != _lastHeartbeatTick ||
            raw.DriverHeartbeatUs != _lastHeartbeatUs ||
            raw.PresentFrameCount != _lastPresentFrame ||
            raw.VsyncFrameCount != _lastVsyncFrame;

        if (progressed)
        {
            _hasObservedActive = true;
            _lastHeartbeatTick = raw.DriverHeartbeatTick;
            _lastHeartbeatUs = raw.DriverHeartbeatUs;
            _lastPresentFrame = raw.PresentFrameCount;
            _lastVsyncFrame = raw.VsyncFrameCount;
            _lastAliveTimeSeconds = nowSeconds;
        }

        if (raw.DriverPid != 0 && raw.DriverPid <= int.MaxValue)
        {
            bool shouldCheckPid = raw.DriverPid != _lastCheckedPid ||
                !progressed ||
                (nowSeconds - _lastPidCheckTimeSeconds) >= _pidCheckIntervalSeconds;
            if (shouldCheckPid)
            {
                _lastCheckedPid = raw.DriverPid;
                _lastPidCheckTimeSeconds = nowSeconds;
                _lastPidAlive = _isProcessAlive((int)raw.DriverPid);
            }

            if (!_lastPidAlive)
            {
                ResetOffline();
                return SanitizeOffline(in raw);
            }
        }

        if ((nowSeconds - _lastAliveTimeSeconds) > _heartbeatTimeoutSeconds)
        {
            ResetOffline();
            return SanitizeOffline(in raw);
        }

        IsOnline = true;
        return raw;
    }

    public void Reset() => ResetOffline();

    private void ResetOffline()
    {
        IsOnline = false;
        _hasObservedActive = false;
        _lastCheckedPid = 0;
        _lastPidAlive = true;
    }

    private static MonocleTelemetrySnapshot SanitizeOffline(in MonocleTelemetrySnapshot raw) =>
        raw with
        {
            DriverFlags = 0,
            SharedTextureHandle = 0,
        };

    private static bool DefaultIsProcessAlive(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using Process p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (Win32Exception)
        {
            // Process exists but access is restricted.
            return true;
        }
    }
}
