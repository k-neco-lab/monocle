namespace KLab.Monocle.Core;

public readonly record struct SceneHandInputSample(
    float TriggerPull = 0f,
    bool TriggerClick = false,
    bool TriggerTouch = false,
    float GripPull = 0f,
    bool GripClick = false,
    bool GripTouch = false,
    float JoystickX = 0f,
    float JoystickY = 0f,
    bool JoystickClick = false,
    bool JoystickTouch = false,
    bool PrimaryClick = false,
    bool PrimaryTouch = false,
    bool SecondaryClick = false,
    bool SecondaryTouch = false,
    bool MenuClick = false,
    bool SystemClick = false,
    bool ThumbRestTouch = false,
    float ThumbCurl = 0f,
    float IndexCurl = 0f,
    float MiddleCurl = 0f,
    float RingCurl = 0f,
    float PinkyCurl = 0f)
{
    public static SceneHandInputSample Empty => default;

    public bool HasAnyActiveDigital =>
        TriggerClick || TriggerTouch ||
        GripClick || GripTouch ||
        JoystickClick || JoystickTouch ||
        PrimaryClick || PrimaryTouch ||
        SecondaryClick || SecondaryTouch ||
        MenuClick || SystemClick ||
        ThumbRestTouch;
}

public readonly record struct SceneHandDeltaSummary(
    float MaxTriggerPullDelta = 0f,
    float MaxGripPullDelta = 0f,
    float MaxJoystickDelta = 0f,
    float MaxFingerCurlDelta = 0f,
    float MaxDelta = 0f,
    int BooleanTransitions = 0,
    bool AnyActivity = false)
{
    public static SceneHandDeltaSummary Zero => default;
}

public readonly record struct SceneInputProbeSnapshot(
    bool IsActive,
    ulong SampleCount,
    ulong LastUpdateTimestampUs,
    SceneHandInputSample LeftCurrent,
    SceneHandInputSample RightCurrent,
    SceneHandDeltaSummary LeftDelta,
    SceneHandDeltaSummary RightDelta)
{
    public static SceneInputProbeSnapshot Inactive => new(
        IsActive: false,
        SampleCount: 0,
        LastUpdateTimestampUs: 0,
        LeftCurrent: SceneHandInputSample.Empty,
        RightCurrent: SceneHandInputSample.Empty,
        LeftDelta: SceneHandDeltaSummary.Zero,
        RightDelta: SceneHandDeltaSummary.Zero);
}

/// <summary>
/// Thread-safe peak-hold input and skeletal curl delta tracker for the downstream VRApplication_Scene probe
/// (`monocle.getSceneInputState`). Tracks live per-hand action/skeleton values and peak changes since last reset.
/// </summary>
public sealed class SceneInputProbeTracker
{
    public const float ActivityEpsilon = 1e-4f;

    private readonly object _lock = new();
    private bool _isActive;
    private bool _hasBaseline;
    private ulong _sampleCount;
    private ulong _lastTimestampUs;

    private SceneHandInputSample _leftBaseline;
    private SceneHandInputSample _rightBaseline;
    private SceneHandInputSample _leftCurrent;
    private SceneHandInputSample _rightCurrent;
    private SceneHandInputSample _leftPrev;
    private SceneHandInputSample _rightPrev;

    private SceneHandDeltaSummary _leftDelta;
    private SceneHandDeltaSummary _rightDelta;

    public void SetActive(bool active)
    {
        lock (_lock)
        {
            _isActive = active;
        }
    }

    public void RecordSample(in SceneHandInputSample left, in SceneHandInputSample right, ulong timestampUs)
    {
        lock (_lock)
        {
            _isActive = true;
            _sampleCount++;
            _lastTimestampUs = timestampUs;

            if (!_hasBaseline)
            {
                _hasBaseline = true;
                _leftBaseline = left;
                _rightBaseline = right;
                _leftPrev = left;
                _rightPrev = right;
                _leftCurrent = left;
                _rightCurrent = right;
                _leftDelta = SceneHandDeltaSummary.Zero;
                _rightDelta = SceneHandDeltaSummary.Zero;
                return;
            }

            _leftDelta = AccumulateDelta(_leftDelta, _leftBaseline, _leftPrev, left);
            _rightDelta = AccumulateDelta(_rightDelta, _rightBaseline, _rightPrev, right);
            _leftPrev = left;
            _rightPrev = right;
            _leftCurrent = left;
            _rightCurrent = right;
        }
    }

    public SceneInputProbeSnapshot GetSnapshot(bool reset = false)
    {
        lock (_lock)
        {
            var snap = new SceneInputProbeSnapshot(
                IsActive: _isActive,
                SampleCount: _sampleCount,
                LastUpdateTimestampUs: _lastTimestampUs,
                LeftCurrent: _leftCurrent,
                RightCurrent: _rightCurrent,
                LeftDelta: _leftDelta,
                RightDelta: _rightDelta);

            if (reset)
            {
                _leftBaseline = _leftCurrent;
                _rightBaseline = _rightCurrent;
                _leftPrev = _leftCurrent;
                _rightPrev = _rightCurrent;
                _leftDelta = SceneHandDeltaSummary.Zero;
                _rightDelta = SceneHandDeltaSummary.Zero;
            }

            return snap;
        }
    }

    public void Reset()
    {
        _ = GetSnapshot(reset: true);
    }

    private static SceneHandDeltaSummary AccumulateDelta(
        in SceneHandDeltaSummary prevSummary,
        in SceneHandInputSample baseline,
        in SceneHandInputSample prev,
        in SceneHandInputSample cur)
    {
        float trigDelta = MathF.Max(prevSummary.MaxTriggerPullDelta, MathF.Abs(cur.TriggerPull - baseline.TriggerPull));
        float gripDelta = MathF.Max(prevSummary.MaxGripPullDelta, MathF.Abs(cur.GripPull - baseline.GripPull));
        float joyDelta = MathF.Max(
            prevSummary.MaxJoystickDelta,
            MathF.Max(MathF.Abs(cur.JoystickX - baseline.JoystickX), MathF.Abs(cur.JoystickY - baseline.JoystickY)));

        float curlDelta = MathF.Max(
            prevSummary.MaxFingerCurlDelta,
            MathF.Max(
                MathF.Abs(cur.ThumbCurl - baseline.ThumbCurl),
                MathF.Max(
                    MathF.Abs(cur.IndexCurl - baseline.IndexCurl),
                    MathF.Max(
                        MathF.Abs(cur.MiddleCurl - baseline.MiddleCurl),
                        MathF.Max(
                            MathF.Abs(cur.RingCurl - baseline.RingCurl),
                            MathF.Abs(cur.PinkyCurl - baseline.PinkyCurl))))));

        float maxDelta = MathF.Max(MathF.Max(trigDelta, gripDelta), MathF.Max(joyDelta, curlDelta));

        int transitions = prevSummary.BooleanTransitions + CountBooleanTransitions(in prev, in cur);
        bool boolDiffFromBaseline = HasBooleanDiff(in baseline, in cur);
        bool anyActivity = prevSummary.AnyActivity || transitions > 0 || boolDiffFromBaseline || maxDelta > ActivityEpsilon;

        return new SceneHandDeltaSummary(
            MaxTriggerPullDelta: trigDelta,
            MaxGripPullDelta: gripDelta,
            MaxJoystickDelta: joyDelta,
            MaxFingerCurlDelta: curlDelta,
            MaxDelta: maxDelta,
            BooleanTransitions: transitions,
            AnyActivity: anyActivity);
    }

    private static int CountBooleanTransitions(in SceneHandInputSample a, in SceneHandInputSample b)
    {
        int c = 0;
        if (a.TriggerClick != b.TriggerClick) c++;
        if (a.TriggerTouch != b.TriggerTouch) c++;
        if (a.GripClick != b.GripClick) c++;
        if (a.GripTouch != b.GripTouch) c++;
        if (a.JoystickClick != b.JoystickClick) c++;
        if (a.JoystickTouch != b.JoystickTouch) c++;
        if (a.PrimaryClick != b.PrimaryClick) c++;
        if (a.PrimaryTouch != b.PrimaryTouch) c++;
        if (a.SecondaryClick != b.SecondaryClick) c++;
        if (a.SecondaryTouch != b.SecondaryTouch) c++;
        if (a.MenuClick != b.MenuClick) c++;
        if (a.SystemClick != b.SystemClick) c++;
        if (a.ThumbRestTouch != b.ThumbRestTouch) c++;
        return c;
    }

    private static bool HasBooleanDiff(in SceneHandInputSample a, in SceneHandInputSample b) =>
        CountBooleanTransitions(in a, in b) > 0;
}
