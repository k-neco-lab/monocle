using System.Numerics;

namespace KLab.Monocle.Core;

/// <summary>
/// HMD pose keyframe specification supporting either explicit Euler angles or a quaternion.
/// </summary>
public readonly record struct TrajectoryHmdKeyframe(
    Vector3 Position,
    float YawDegrees = 0f,
    float PitchDegrees = 0f,
    float RollDegrees = 0f,
    Quaternion? Rotation = null)
{
    public Quaternion EffectiveRotation =>
        Rotation.HasValue
            ? Quaternion.Normalize(Rotation.Value)
            : MonocleProjection.CreateRotationFromYawPitch(YawDegrees, PitchDegrees, RollDegrees);
}

public readonly record struct TrajectoryKeyframe(
    double TimeSeconds,
    TrajectoryHmdKeyframe? HmdPose = null,
    Pose? LeftHandPose = null,
    Pose? RightHandPose = null,
    Vector3? AimWorld = null,
    HandSide? AimHand = null,
    ControllerInputState? LeftInput = null,
    ControllerInputState? RightInput = null);

public readonly record struct TrajectorySample(
    double TimeSeconds,
    TrajectoryHmdKeyframe? HmdPose,
    Pose? LeftHandPose,
    Pose? RightHandPose,
    Vector3? AimWorld,
    HandSide? AimHand,
    ControllerInputState? LeftInput,
    ControllerInputState? RightInput);

/// <summary>
/// Deterministic keyframe trajectory interpolator (linear position/analog/fingerCurls + shortest-arc Slerp rotation).
/// </summary>
public static class TrajectoryPlayer
{
    public static IReadOnlyList<double> BuildSampleTimes(IReadOnlyList<TrajectoryKeyframe> keyframes, float fps)
    {
        ArgumentNullException.ThrowIfNull(keyframes);
        if (keyframes.Count == 0)
        {
            throw new ArgumentException("Trajectory must contain at least one keyframe.", nameof(keyframes));
        }

        ValidateMonotonic(keyframes);
        float clampedFps = Math.Clamp(fps, 1f, 360f);
        double t0 = keyframes[0].TimeSeconds;
        double tEnd = keyframes[^1].TimeSeconds;
        double duration = tEnd - t0;
        if (duration <= 1e-6)
        {
            return [t0];
        }

        int steps = Math.Max(1, (int)Math.Ceiling(duration * clampedFps));
        double[] times = new double[steps + 1];
        for (int i = 0; i <= steps; i++)
        {
            double t = t0 + duration * ((double)i / steps);
            times[i] = i == steps ? tEnd : t;
        }
        return times;
    }

    public static TrajectorySample EvaluateAt(IReadOnlyList<TrajectoryKeyframe> keyframes, double timeSeconds)
    {
        ArgumentNullException.ThrowIfNull(keyframes);
        if (keyframes.Count == 0)
        {
            throw new ArgumentException("Trajectory must contain at least one keyframe.", nameof(keyframes));
        }

        ValidateMonotonic(keyframes);

        if (keyframes.Count == 1 || timeSeconds <= keyframes[0].TimeSeconds)
        {
            return ToSample(keyframes[0], keyframes[0].TimeSeconds);
        }

        if (timeSeconds >= keyframes[^1].TimeSeconds)
        {
            return ToSample(keyframes[^1], keyframes[^1].TimeSeconds);
        }

        int idx = 0;
        for (int i = 0; i < keyframes.Count - 1; i++)
        {
            if (timeSeconds >= keyframes[i].TimeSeconds && timeSeconds <= keyframes[i + 1].TimeSeconds)
            {
                idx = i;
                break;
            }
        }

        TrajectoryKeyframe k0 = keyframes[idx];
        TrajectoryKeyframe k1 = keyframes[idx + 1];
        double span = k1.TimeSeconds - k0.TimeSeconds;
        float t = span > 1e-9 ? (float)Math.Clamp((timeSeconds - k0.TimeSeconds) / span, 0.0, 1.0) : 1f;

        return new TrajectorySample(
            TimeSeconds: timeSeconds,
            HmdPose: LerpHmd(k0.HmdPose, k1.HmdPose, t),
            LeftHandPose: LerpPose(k0.LeftHandPose, k1.LeftHandPose, t),
            RightHandPose: LerpPose(k0.RightHandPose, k1.RightHandPose, t),
            AimWorld: LerpVector3(k0.AimWorld, k1.AimWorld, t),
            AimHand: t >= 1f ? (k1.AimHand ?? k0.AimHand) : (k0.AimHand ?? k1.AimHand),
            LeftInput: LerpInput(k0.LeftInput, k1.LeftInput, t),
            RightInput: LerpInput(k0.RightInput, k1.RightInput, t));
    }

    public static void ValidateMonotonic(IReadOnlyList<TrajectoryKeyframe> keyframes)
    {
        for (int i = 0; i < keyframes.Count; i++)
        {
            if (!double.IsFinite(keyframes[i].TimeSeconds) || keyframes[i].TimeSeconds < 0.0)
            {
                throw new ArgumentOutOfRangeException(nameof(keyframes), $"Keyframe {i} has invalid timeSeconds.");
            }
            if (i > 0 && keyframes[i].TimeSeconds < keyframes[i - 1].TimeSeconds)
            {
                throw new ArgumentException($"Trajectory keyframe times must be non-decreasing (index {i}).", nameof(keyframes));
            }
        }
    }

    private static TrajectorySample ToSample(in TrajectoryKeyframe k, double time) =>
        new(time, k.HmdPose, k.LeftHandPose, k.RightHandPose, k.AimWorld, k.AimHand, k.LeftInput, k.RightInput);

    private static TrajectoryHmdKeyframe? LerpHmd(TrajectoryHmdKeyframe? a, TrajectoryHmdKeyframe? b, float t)
    {
        if (!a.HasValue && !b.HasValue) return null;
        if (!a.HasValue) return b;
        if (!b.HasValue) return a;

        TrajectoryHmdKeyframe k0 = a.Value;
        TrajectoryHmdKeyframe k1 = b.Value;
        Vector3 pos = Vector3.Lerp(k0.Position, k1.Position, t);

        if (k0.Rotation.HasValue || k1.Rotation.HasValue)
        {
            Quaternion q = SlerpShortestArc(k0.EffectiveRotation, k1.EffectiveRotation, t);
            return new TrajectoryHmdKeyframe(pos, Rotation: q);
        }

        float yaw = LerpAngleDegrees(k0.YawDegrees, k1.YawDegrees, t);
        float pitch = float.Lerp(k0.PitchDegrees, k1.PitchDegrees, t);
        float roll = LerpAngleDegrees(k0.RollDegrees, k1.RollDegrees, t);
        return new TrajectoryHmdKeyframe(pos, yaw, pitch, roll);
    }

    private static Pose? LerpPose(Pose? a, Pose? b, float t)
    {
        if (!a.HasValue && !b.HasValue) return null;
        if (!a.HasValue) return b;
        if (!b.HasValue) return a;

        Pose p0 = a.Value;
        Pose p1 = b.Value;
        return new Pose(
            Position: Vector3.Lerp(p0.Position, p1.Position, t),
            Rotation: SlerpShortestArc(p0.Rotation, p1.Rotation, t),
            Connected: t >= 1f ? p1.Connected : p0.Connected);
    }

    private static Vector3? LerpVector3(Vector3? a, Vector3? b, float t)
    {
        if (!a.HasValue && !b.HasValue) return null;
        if (!a.HasValue) return b;
        if (!b.HasValue) return a;
        return Vector3.Lerp(a.Value, b.Value, t);
    }

    private static ControllerInputState? LerpInput(ControllerInputState? a, ControllerInputState? b, float t)
    {
        if (!a.HasValue && !b.HasValue) return null;
        if (!a.HasValue) return b;
        if (!b.HasValue) return a;

        ControllerInputState s0 = a.Value;
        ControllerInputState s1 = b.Value;
        ControllerInputState boolSrc = t >= 1f ? s1 : s0;

        FingerCurls curls = (s0.FingerCurls.Explicit || s1.FingerCurls.Explicit)
            ? new FingerCurls(
                Thumb: float.Lerp(s0.FingerCurls.Thumb, s1.FingerCurls.Thumb, t),
                Index: float.Lerp(s0.FingerCurls.Index, s1.FingerCurls.Index, t),
                Middle: float.Lerp(s0.FingerCurls.Middle, s1.FingerCurls.Middle, t),
                Ring: float.Lerp(s0.FingerCurls.Ring, s1.FingerCurls.Ring, t),
                Pinky: float.Lerp(s0.FingerCurls.Pinky, s1.FingerCurls.Pinky, t),
                Explicit: true)
            : FingerCurls.Automatic;

        return new ControllerInputState(
            Trigger: Math.Clamp(float.Lerp(s0.Trigger, s1.Trigger, t), 0f, 1f),
            Grip: Math.Clamp(float.Lerp(s0.Grip, s1.Grip, t), 0f, 1f),
            JoystickX: Math.Clamp(float.Lerp(s0.JoystickX, s1.JoystickX, t), -1f, 1f),
            JoystickY: Math.Clamp(float.Lerp(s0.JoystickY, s1.JoystickY, t), -1f, 1f),
            SystemClick: boolSrc.SystemClick,
            MenuClick: boolSrc.MenuClick,
            PrimaryClick: boolSrc.PrimaryClick,
            SecondaryClick: boolSrc.SecondaryClick,
            JoystickClick: boolSrc.JoystickClick,
            TriggerClick: boolSrc.TriggerClick,
            GripClick: boolSrc.GripClick,
            ThumbRestTouch: boolSrc.ThumbRestTouch,
            TriggerTouch: boolSrc.TriggerTouch,
            GripTouch: boolSrc.GripTouch,
            PrimaryTouch: boolSrc.PrimaryTouch,
            SecondaryTouch: boolSrc.SecondaryTouch,
            JoystickTouch: boolSrc.JoystickTouch,
            FingerCurls: curls);
    }

    private static Quaternion SlerpShortestArc(Quaternion q0, Quaternion q1, float t)
    {
        Quaternion a = Quaternion.Normalize(q0);
        Quaternion b = Quaternion.Normalize(q1);
        if (Quaternion.Dot(a, b) < 0f)
        {
            b = new Quaternion(-b.X, -b.Y, -b.Z, -b.W);
        }
        return Quaternion.Normalize(Quaternion.Slerp(a, b, t));
    }

    private static float LerpAngleDegrees(float a, float b, float t)
    {
        float delta = ((b - a + 180f) % 360f + 360f) % 360f - 180f;
        return a + delta * t;
    }
}
