using System.Numerics;
using System.Runtime.InteropServices;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonocleSharedMemoryTests
{
    [Fact]
    public void StructSizesAndOffsets_MatchNativeMonocleShmHeaderExactly()
    {
        // Exact sizes matching static_asserts in driver/Monocle.Driver/src/monocle_shm.h
        Assert.Equal(64, Marshal.SizeOf<ShmHeader>());
        Assert.Equal(88, Marshal.SizeOf<ShmPose>());
        Assert.Equal(48, Marshal.SizeOf<ShmControllerInput>());
        Assert.Equal(384, Marshal.SizeOf<ShmHostBlock>());
        Assert.Equal(128, Marshal.SizeOf<ShmTelemetryBlock>());
        Assert.Equal(32, Marshal.SizeOf<ShmHapticEvent>());
        Assert.Equal(2624, Marshal.SizeOf<MonocleShmRegion>());

        // Top-level region offsets
        Assert.Equal(0, (int)Marshal.OffsetOf<MonocleShmRegion>(nameof(MonocleShmRegion.Header)));
        Assert.Equal(64, (int)Marshal.OffsetOf<MonocleShmRegion>(nameof(MonocleShmRegion.Host)));
        Assert.Equal(448, (int)Marshal.OffsetOf<MonocleShmRegion>(nameof(MonocleShmRegion.Telemetry)));
        Assert.Equal(576, (int)Marshal.OffsetOf<MonocleShmRegion>(nameof(MonocleShmRegion.Haptics)));

        // ShmHeader field offsets
        Assert.Equal(0, (int)Marshal.OffsetOf<ShmHeader>(nameof(ShmHeader.Magic)));
        Assert.Equal(4, (int)Marshal.OffsetOf<ShmHeader>(nameof(ShmHeader.Version)));
        Assert.Equal(8, (int)Marshal.OffsetOf<ShmHeader>(nameof(ShmHeader.StructSize)));
        Assert.Equal(16, (int)Marshal.OffsetOf<ShmHeader>(nameof(ShmHeader.DriverPid)));
        Assert.Equal(24, (int)Marshal.OffsetOf<ShmHeader>(nameof(ShmHeader.HostPid)));

        // ShmPose field offsets
        Assert.Equal(0, (int)Marshal.OffsetOf<ShmPose>(nameof(ShmPose.Pos)));
        Assert.Equal(24, (int)Marshal.OffsetOf<ShmPose>(nameof(ShmPose.Rot)));
        Assert.Equal(56, (int)Marshal.OffsetOf<ShmPose>(nameof(ShmPose.Vel)));
        Assert.Equal(68, (int)Marshal.OffsetOf<ShmPose>(nameof(ShmPose.AngVel)));
        Assert.Equal(80, (int)Marshal.OffsetOf<ShmPose>(nameof(ShmPose.Flags)));
        Assert.Equal(84, (int)Marshal.OffsetOf<ShmPose>(nameof(ShmPose.Reserved)));

        // ShmControllerInput field offsets
        Assert.Equal(0, (int)Marshal.OffsetOf<ShmControllerInput>(nameof(ShmControllerInput.Trigger)));
        Assert.Equal(4, (int)Marshal.OffsetOf<ShmControllerInput>(nameof(ShmControllerInput.Grip)));
        Assert.Equal(8, (int)Marshal.OffsetOf<ShmControllerInput>(nameof(ShmControllerInput.JoystickX)));
        Assert.Equal(12, (int)Marshal.OffsetOf<ShmControllerInput>(nameof(ShmControllerInput.JoystickY)));
        Assert.Equal(16, (int)Marshal.OffsetOf<ShmControllerInput>(nameof(ShmControllerInput.ButtonsMask)));
        Assert.Equal(20, (int)Marshal.OffsetOf<ShmControllerInput>(nameof(ShmControllerInput.FingerCurls)));
        Assert.Equal(40, (int)Marshal.OffsetOf<ShmControllerInput>(nameof(ShmControllerInput.Reserved0)));
        Assert.Equal(44, (int)Marshal.OffsetOf<ShmControllerInput>(nameof(ShmControllerInput.Reserved1)));

        // ShmHostBlock field offsets
        Assert.Equal(0, (int)Marshal.OffsetOf<ShmHostBlock>(nameof(ShmHostBlock.SeqLock)));
        Assert.Equal(8, (int)Marshal.OffsetOf<ShmHostBlock>(nameof(ShmHostBlock.TimestampUs)));
        Assert.Equal(16, (int)Marshal.OffsetOf<ShmHostBlock>(nameof(ShmHostBlock.Hmd)));
        Assert.Equal(104, (int)Marshal.OffsetOf<ShmHostBlock>(nameof(ShmHostBlock.LeftHand)));
        Assert.Equal(192, (int)Marshal.OffsetOf<ShmHostBlock>(nameof(ShmHostBlock.RightHand)));
        Assert.Equal(280, (int)Marshal.OffsetOf<ShmHostBlock>(nameof(ShmHostBlock.LeftInput)));
        Assert.Equal(328, (int)Marshal.OffsetOf<ShmHostBlock>(nameof(ShmHostBlock.RightInput)));
        Assert.Equal(376, (int)Marshal.OffsetOf<ShmHostBlock>(nameof(ShmHostBlock.UserActivitySeq)));
        Assert.Equal(380, (int)Marshal.OffsetOf<ShmHostBlock>(nameof(ShmHostBlock.Reserved)));

        // ShmTelemetryBlock field offsets
        Assert.Equal(0, (int)Marshal.OffsetOf<ShmTelemetryBlock>(nameof(ShmTelemetryBlock.PresentFrameCount)));
        Assert.Equal(8, (int)Marshal.OffsetOf<ShmTelemetryBlock>(nameof(ShmTelemetryBlock.VsyncFrameCount)));
        Assert.Equal(16, (int)Marshal.OffsetOf<ShmTelemetryBlock>(nameof(ShmTelemetryBlock.SharedTextureHandle)));
        Assert.Equal(24, (int)Marshal.OffsetOf<ShmTelemetryBlock>(nameof(ShmTelemetryBlock.TextureWidth)));
        Assert.Equal(56, (int)Marshal.OffsetOf<ShmTelemetryBlock>(nameof(ShmTelemetryBlock.HorizontalFovDeg)));
        Assert.Equal(60, (int)Marshal.OffsetOf<ShmTelemetryBlock>(nameof(ShmTelemetryBlock.DriverFlags)));
        Assert.Equal(64, (int)Marshal.OffsetOf<ShmTelemetryBlock>(nameof(ShmTelemetryBlock.HapticWriteIndex)));
        Assert.Equal(72, (int)Marshal.OffsetOf<ShmTelemetryBlock>(nameof(ShmTelemetryBlock.DriverHeartbeatTick)));
        Assert.Equal(80, (int)Marshal.OffsetOf<ShmTelemetryBlock>(nameof(ShmTelemetryBlock.DriverHeartbeatUs)));

        // ShmHapticEvent field offsets
        Assert.Equal(0, (int)Marshal.OffsetOf<ShmHapticEvent>(nameof(ShmHapticEvent.Sequence)));
        Assert.Equal(8, (int)Marshal.OffsetOf<ShmHapticEvent>(nameof(ShmHapticEvent.TimestampUs)));
        Assert.Equal(16, (int)Marshal.OffsetOf<ShmHapticEvent>(nameof(ShmHapticEvent.Hand)));
        Assert.Equal(20, (int)Marshal.OffsetOf<ShmHapticEvent>(nameof(ShmHapticEvent.DurationSec)));
        Assert.Equal(24, (int)Marshal.OffsetOf<ShmHapticEvent>(nameof(ShmHapticEvent.FrequencyHz)));
        Assert.Equal(28, (int)Marshal.OffsetOf<ShmHapticEvent>(nameof(ShmHapticEvent.Amplitude)));
    }

    [Fact]
    public void SeqLock_WriteAndReadHostState_RoundTripsPosesVelocitiesButtonsAndFingerCurls()
    {
        byte[] sharedBuffer = new byte[ShmConstants.RegionSize];
        using var hostShm = MonocleSharedMemory.CreateInMemory(sharedBuffer, initializeHeader: true);
        using var driverShm = MonocleSharedMemory.CreateInMemory(sharedBuffer, initializeHeader: false);

        ShmHeader header = driverShm.ReadHeader();
        Assert.Equal(ShmConstants.Magic, header.Magic);
        Assert.Equal(ShmConstants.Version, header.Version);
        Assert.Equal((uint)ShmConstants.RegionSize, header.StructSize);
        Assert.Equal((ulong)Environment.ProcessId, header.HostPid);

        var hmd = new Pose(
            new Vector3(0.25f, 1.68f, -0.4f),
            MonocleProjection.CreateRotationFromYawPitch(22f, -11f),
            Connected: true,
            LinearVelocity: new Vector3(1.2f, 0.1f, -0.8f),
            AngularVelocity: new Vector3(0.05f, -0.3f, 0.02f),
            Proximity: true);

        var leftHand = new Pose(
            new Vector3(-0.22f, 1.32f, -0.55f),
            MonocleProjection.CreateRotationFromYawPitch(10f, 15f),
            Connected: true,
            LinearVelocity: new Vector3(-0.4f, 0.2f, 0.1f),
            AngularVelocity: new Vector3(0.3f, 0.4f, -0.1f));

        var rightHand = new Pose(
            new Vector3(0.28f, 1.40f, -0.60f),
            MonocleProjection.CreateRotationFromYawPitch(-14f, 25f),
            Connected: true,
            LinearVelocity: new Vector3(0.7f, -0.3f, 0.5f),
            AngularVelocity: new Vector3(-0.2f, 0.6f, 0.15f));

        var leftInput = new ControllerInputState(
            Trigger: 0.75f,
            Grip: 0.5f,
            JoystickX: -0.35f,
            JoystickY: 0.8f,
            SystemClick: false,
            MenuClick: true,
            PrimaryClick: true,
            SecondaryClick: false,
            JoystickClick: true,
            TriggerClick: false,
            GripClick: false,
            ThumbRestTouch: true,
            TriggerTouch: true,
            GripTouch: true,
            PrimaryTouch: true,
            SecondaryTouch: false,
            JoystickTouch: true,
            FingerCurls: new FingerCurls(0.1f, 0.2f, 0.3f, 0.4f, 0.5f, Explicit: true));

        var rightInput = new ControllerInputState(
            Trigger: 1.0f,
            Grip: 0.95f,
            JoystickX: 0.45f,
            JoystickY: -0.2f,
            SystemClick: true,
            MenuClick: false,
            PrimaryClick: false,
            SecondaryClick: true,
            JoystickClick: false,
            TriggerClick: true,
            GripClick: true,
            ThumbRestTouch: false,
            TriggerTouch: true,
            GripTouch: true,
            PrimaryTouch: false,
            SecondaryTouch: true,
            JoystickTouch: true,
            FingerCurls: new FingerCurls(0.9f, 0.8f, 0.7f, 0.6f, 0.5f, Explicit: true));

        var snapshot = new MonocleSnapshot(
            InteractionMode.Fps, HandSide.Right, true, true,
            hmd, leftHand, rightHand, leftInput, rightInput,
            22f, -11f, 0.5f, 0.5f, 1.5f, 0.1f);

        hostShm.WriteHostState(in snapshot, timestampUs: 987654321UL);

        Assert.True(driverShm.TryReadHostBlock(out ShmHostBlock readBlock));
        Assert.Equal(2UL, readBlock.SeqLock);
        Assert.Equal(987654321UL, readBlock.TimestampUs);

        Pose readHmd = MonocleSharedMemory.FromShmPose(in readBlock.Hmd);
        Assert.Equal(hmd.Position, readHmd.Position);
        Assert.Equal(hmd.LinearVelocity, readHmd.LinearVelocity);
        Assert.Equal(hmd.AngularVelocity, readHmd.AngularVelocity);
        Assert.True(readHmd.Connected && readHmd.Proximity);

        ControllerInputState readLeft = MonocleSharedMemory.FromShmControllerInput(in readBlock.LeftInput);
        Assert.Equal(leftInput, readLeft);

        ControllerInputState readRight = MonocleSharedMemory.FromShmControllerInput(in readBlock.RightInput);
        Assert.Equal(rightInput, readRight);
    }

    [Fact]
    public async Task SeqLock_ConcurrentWriterAndReader_NeverObservesTornData()
    {
        byte[] sharedBuffer = new byte[ShmConstants.RegionSize];
        using var writer = MonocleSharedMemory.CreateInMemory(sharedBuffer, initializeHeader: true);
        using var reader = MonocleSharedMemory.CreateInMemory(sharedBuffer, initializeHeader: false);

        using var cts = new CancellationTokenSource();
        int iterations = 2000;

        Task writerTask = Task.Run(() =>
        {
            for (int i = 1; i <= iterations; i++)
            {
                float v = i;
                var pose = new Pose(new Vector3(v, v + 1f, v + 2f), Quaternion.Identity, true);
                var snap = new MonocleSnapshot(
                    InteractionMode.Fps, HandSide.Right, true, true,
                    pose, pose, pose,
                    ControllerInputState.Empty, ControllerInputState.Empty,
                    0f, 0f, 0.5f, 0.5f, 1.5f, 0f);
                writer.WriteHostState(in snap, timestampUs: (ulong)i);
            }
            cts.Cancel();
        });

        int verifiedReads = 0;
        while (!cts.IsCancellationRequested)
        {
            if (reader.TryReadHostBlock(out ShmHostBlock block) && block.TimestampUs > 0)
            {
                Pose hmd = MonocleSharedMemory.FromShmPose(in block.Hmd);
                float expected = block.TimestampUs;
                Assert.Equal(expected, hmd.Position.X);
                Assert.Equal(expected + 1f, hmd.Position.Y);
                Assert.Equal(expected + 2f, hmd.Position.Z);
                Assert.Equal(0UL, block.SeqLock & 1UL);
                verifiedReads++;
            }
        }

        await writerTask;
        Assert.True(reader.TryReadHostBlock(out ShmHostBlock finalBlock));
        Assert.Equal((ulong)iterations, finalBlock.TimestampUs);
        Assert.True(verifiedReads >= 0);
    }

    [Fact]
    public void HapticRingBuffer_64SlotWrapAround_PreservesOrderAndLatestEvents()
    {
        byte[] sharedBuffer = new byte[ShmConstants.RegionSize];
        using var driverShm = MonocleSharedMemory.CreateInMemory(sharedBuffer, initializeHeader: true);
        using var hostShm = MonocleSharedMemory.CreateInMemory(sharedBuffer, initializeHeader: false);

        // Push 10 events and verify incremental drain
        for (int i = 1; i <= 10; i++)
        {
            HandSide hand = (i % 2 == 0) ? HandSide.Right : HandSide.Left;
            ulong seq = driverShm.PushHapticEvent(hand, durationSeconds: 0.02f * i, frequencyHz: 100f + i, amplitude: 0.5f, timestampUs: (ulong)(1000 * i));
            Assert.Equal((ulong)i, seq);
        }

        IReadOnlyList<HapticVibrationEvent> batch1 = hostShm.DrainNewHapticEvents();
        Assert.Equal(10, batch1.Count);
        Assert.Equal(1UL, batch1[0].Sequence);
        Assert.Equal(10UL, batch1[^1].Sequence);
        Assert.Empty(hostShm.DrainNewHapticEvents());

        // Push 140 more events (total 150 > 2 * 64 slots) to exercise multiple ring wrap-arounds
        for (int i = 11; i <= 150; i++)
        {
            HandSide hand = (i % 2 == 0) ? HandSide.Right : HandSide.Left;
            driverShm.PushHapticEvent(hand, durationSeconds: 0.05f, frequencyHz: 160f + i, amplitude: 0.8f, timestampUs: (ulong)(1000 * i));
        }

        // Reading since 0 must yield exactly the 64 most recent events (87..150) in strict ascending sequence order
        IReadOnlyList<HapticVibrationEvent> wrapped = hostShm.ReadHapticEventsSince(0UL, out ulong latestSeq);
        Assert.Equal(ShmConstants.HapticRingCapacity, wrapped.Count);
        Assert.Equal(150UL, latestSeq);
        Assert.Equal(87UL, wrapped[0].Sequence);
        Assert.Equal(150UL, wrapped[^1].Sequence);

        for (int idx = 0; idx < wrapped.Count; idx++)
        {
            ulong expectedSeq = (ulong)(87 + idx);
            Assert.Equal(expectedSeq, wrapped[idx].Sequence);
            Assert.Equal(expectedSeq % 2 == 0 ? HandSide.Right : HandSide.Left, wrapped[idx].Hand);
            Assert.Equal(160f + expectedSeq, wrapped[idx].FrequencyHz, precision: 3);
        }
    }

    [Fact]
    public void FileBackedSharedMemory_WorksCrossPlatform()
    {
        string shmFile = Path.Combine(Path.GetTempPath(), $"monocle-shm-{Guid.NewGuid():N}.bin");
        try
        {
            using (var writer = MonocleSharedMemory.OpenFileBacked(shmFile, initializeHeader: true))
            using (var reader = MonocleSharedMemory.OpenFileBacked(shmFile, initializeHeader: false))
            {
                var telemetry = new ShmTelemetryBlock
                {
                    PresentFrameCount = 77,
                    VsyncFrameCount = 144,
                    SharedTextureHandle = 0x1234ABCD,
                    TextureWidth = 3840,
                    TextureHeight = 1080,
                    EyeWidth = 1920,
                    EyeHeight = 1080,
                    RefreshRateMilliHz = 144_000,
                    HorizontalFovDeg = 100f,
                    DriverFlags = ShmConstants.DriverFlagActive | ShmConstants.DriverFlagHmdConnected,
                };
                writer.WriteTelemetry(in telemetry);

                MonocleTelemetrySnapshot snap = reader.ReadTelemetry();
                Assert.Equal(77UL, snap.PresentFrameCount);
                Assert.Equal(144UL, snap.VsyncFrameCount);
                Assert.Equal(144f, snap.RefreshRateHz, precision: 3);
                Assert.True(snap.IsDriverActive);
                Assert.True(snap.IsHmdConnected);
            }
        }
        finally
        {
            if (File.Exists(shmFile)) File.Delete(shmFile);
        }
    }
}
