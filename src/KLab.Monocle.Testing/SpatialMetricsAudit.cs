using System.Numerics;
using KLab.Monocle.Core;

namespace KLab.Monocle.Testing;

/// <summary>
/// 3D spatial geometry and texture metadata for a VR overlay or world-anchored surface.
/// </summary>
public readonly record struct SpatialSurfaceInfo(
    string Key,
    bool Found,
    bool Visible,
    Vector3 Center,
    Vector3 Right,
    Vector3 Up,
    Vector3 Forward,
    float WidthMeters,
    float HeightMeters,
    uint TextureWidthPx,
    uint TextureHeightPx,
    float Alpha,
    uint SortOrder = 0)
{
    public Matrix4x4 PoseMatrix => new(
        Right.X, Right.Y, Right.Z, 0f,
        Up.X, Up.Y, Up.Z, 0f,
        Forward.X, Forward.Y, Forward.Z, 0f,
        Center.X, Center.Y, Center.Z, 1f);
}

/// <summary>
/// Summary statistics of a captured frame's luminance and contrast.
/// </summary>
public readonly record struct SpatialFrameImageStats(
    int Width,
    int Height,
    double MeanLuma,
    double NonBlackRatio,
    double ColorSpread);

/// <summary>
/// Ergonomic and placement thresholds for auditing a 3D VR surface relative to the HMD.
/// </summary>
public sealed record SpatialAuditThresholds(
    float MinDistanceM,
    float MaxDistanceM,
    float MinPpd,
    float MinFacingDot,
    float MinUpY,
    float MinFloorY,
    uint? RequiredSortOrder = null)
{
    public static SpatialAuditThresholds StandardWorld { get; } = new(
        MinDistanceM: 0.65f,
        MaxDistanceM: 2.40f,
        MinPpd: 14.0f,
        MinFacingDot: 0.85f,
        MinUpY: 0.94f,
        MinFloorY: 0.25f);

    public static SpatialAuditThresholds DialogCard { get; } = new(
        MinDistanceM: 0.65f,
        MaxDistanceM: 2.40f,
        MinPpd: 16.0f,
        MinFacingDot: 0.85f,
        MinUpY: 0.94f,
        MinFloorY: 0.25f);

    public static SpatialAuditThresholds TiltedPanel { get; } = new(
        MinDistanceM: 0.65f,
        MaxDistanceM: 2.40f,
        MinPpd: 16.0f,
        MinFacingDot: 0.85f,
        MinUpY: 0.78f,
        MinFloorY: 0.25f);

    public static SpatialAuditThresholds WristSurface { get; } = new(
        MinDistanceM: 0.22f,
        MaxDistanceM: 0.95f,
        MinPpd: 10.0f,
        MinFacingDot: 0.45f,
        MinUpY: 0.50f,
        MinFloorY: 0.25f);

    public static SpatialAuditThresholds BackgroundPushedBack { get; } = new(
        MinDistanceM: 2.80f,
        MaxDistanceM: 12.0f,
        MinPpd: 8.0f,
        MinFacingDot: 0.70f,
        MinUpY: 0.90f,
        MinFloorY: 0.0f,
        RequiredSortOrder: 0u);
}

public sealed record SpatialFrameMetrics(
    string FrameName,
    string SurfaceKey,
    float DistanceM,
    float Ppd,
    float FacingDot,
    float UpY,
    float FloorY,
    float? RayErrorMm,
    double? HapticLatencyMs,
    double? WorkingSetMb,
    double LumaMean,
    double NonBlackRatio,
    double ColorSpread,
    string Status,
    IReadOnlyList<string> Warnings);

public sealed record SpatialAuditResult(
    bool HardPassed,
    IReadOnlyList<string> HardFailures,
    IReadOnlyList<string> UxWarnings,
    SpatialFrameMetrics Metrics);

/// <summary>
/// Thresholds for 3D pose stability and drift auditing across a sequence of <see cref="Pose"/> samples.
/// </summary>
public sealed record SpatialDriftThresholds(
    float MaxPositionDriftMeters = 0.01f,
    float MaxAngularDriftDegrees = 1.0f);

/// <summary>
/// Result of auditing 3D spatial pose stability and drift across a sequence of poses.
/// </summary>
public sealed record SpatialDriftAuditResult(
    bool Passed,
    int SampleCount,
    float MaxPositionDriftMeters,
    float MeanPositionDriftMeters,
    float MaxAngularDriftDegrees,
    float MeanAngularDriftDegrees,
    IReadOnlyList<string> Violations);

/// <summary>
/// Cross-platform 3D spatial ergonomics, overlap, image-luminance, and 6DoF pose-drift auditor
/// for VR overlays and spatial applications.
/// </summary>
public static class SpatialMetricsAudit
{
    public static float ComputeHorizontalAngularWidthDegrees(float widthMeters, float distanceMeters)
    {
        if (widthMeters <= 0f || distanceMeters <= 0.001f)
        {
            return 0f;
        }
        float radians = 2f * MathF.Atan(widthMeters / (2f * distanceMeters));
        return radians * (180f / MathF.PI);
    }

    public static float ComputePpd(uint textureWidthPx, float widthMeters, float distanceMeters)
    {
        if (textureWidthPx == 0 || widthMeters < 0.05f || distanceMeters <= 0.05f)
        {
            return 0f;
        }
        float deg = ComputeHorizontalAngularWidthDegrees(widthMeters, distanceMeters);
        if (deg <= 0.0001f)
        {
            return 0f;
        }
        return textureWidthPx / deg;
    }

    public static float ComputeFacingDot(SpatialSurfaceInfo surface, Vector3 hmdPos)
    {
        Vector3 toHmd = hmdPos - surface.Center;
        float len = toHmd.Length();
        if (len <= 0.0001f)
        {
            return 0f;
        }
        Vector3 fwd = surface.Forward.LengthSquared() > 1e-6f
            ? Vector3.Normalize(surface.Forward)
            : Vector3.UnitZ;
        return Vector3.Dot(fwd, toHmd / len);
    }

    public static float ComputeFloorY(SpatialSurfaceInfo surface) =>
        surface.Center.Y - surface.HeightMeters * 0.5f;

    public static float ComputeDepthSeparationMeters(SpatialSurfaceInfo a, SpatialSurfaceInfo b, Vector3 hmdPos)
    {
        float da = Vector3.Distance(hmdPos, a.Center);
        float db = Vector3.Distance(hmdPos, b.Center);
        return MathF.Abs(da - db);
    }

    /// <summary>
    /// Computes the 2D overlap ratio (intersection area / smaller surface area) after projecting
    /// surface <paramref name="b"/> onto surface <paramref name="a"/>'s plane.
    /// </summary>
    public static float ComputeCoplanarOverlapRatio(SpatialSurfaceInfo a, SpatialSurfaceInfo b)
    {
        if (a.WidthMeters <= 0f || a.HeightMeters <= 0f || b.WidthMeters <= 0f || b.HeightMeters <= 0f)
        {
            return 0f;
        }

        Vector3 right = a.Right.LengthSquared() > 1e-6f ? Vector3.Normalize(a.Right) : Vector3.UnitX;
        Vector3 up = a.Up.LengthSquared() > 1e-6f ? Vector3.Normalize(a.Up) : Vector3.UnitY;

        Vector3 rel = b.Center - a.Center;
        float bx = Vector3.Dot(rel, right);
        float by = Vector3.Dot(rel, up);

        float bHalfW = (MathF.Abs(Vector3.Dot(b.Right, right)) * b.WidthMeters + MathF.Abs(Vector3.Dot(b.Up, right)) * b.HeightMeters) * 0.5f;
        float bHalfH = (MathF.Abs(Vector3.Dot(b.Right, up)) * b.WidthMeters + MathF.Abs(Vector3.Dot(b.Up, up)) * b.HeightMeters) * 0.5f;

        float aMinX = -a.WidthMeters * 0.5f;
        float aMaxX = a.WidthMeters * 0.5f;
        float aMinY = -a.HeightMeters * 0.5f;
        float aMaxY = a.HeightMeters * 0.5f;

        float bMinX = bx - bHalfW;
        float bMaxX = bx + bHalfW;
        float bMinY = by - bHalfH;
        float bMaxY = by + bHalfH;

        float overlapX = MathF.Max(0f, MathF.Min(aMaxX, bMaxX) - MathF.Max(aMinX, bMinX));
        float overlapY = MathF.Max(0f, MathF.Min(aMaxY, bMaxY) - MathF.Max(aMinY, bMinY));
        float interArea = overlapX * overlapY;
        float minArea = MathF.Min(a.WidthMeters * a.HeightMeters, b.WidthMeters * b.HeightMeters);
        return minArea > 1e-6f ? interArea / minArea : 0f;
    }

    public static float ComputeAngularDistanceDegrees(Quaternion a, Quaternion b)
    {
        Quaternion na = a.LengthSquared() > 1e-8f ? Quaternion.Normalize(a) : Quaternion.Identity;
        Quaternion nb = b.LengthSquared() > 1e-8f ? Quaternion.Normalize(b) : Quaternion.Identity;
        float dot = Math.Clamp(MathF.Abs(Quaternion.Dot(na, nb)), 0f, 1f);
        float radians = 2f * MathF.Acos(dot);
        return radians * (180f / MathF.PI);
    }

    /// <summary>
    /// Audits 3D spatial pose stability and drift across a sequence of <see cref="Pose"/> samples
    /// relative to <paramref name="referencePose"/> (or <c>poses[0]</c> when omitted).
    /// </summary>
    public static SpatialDriftAuditResult AuditPoseDrift(
        IReadOnlyList<Pose> poses,
        Pose? referencePose = null,
        SpatialDriftThresholds? thresholds = null)
    {
        ArgumentNullException.ThrowIfNull(poses);
        SpatialDriftThresholds t = thresholds ?? new SpatialDriftThresholds();

        if (poses.Count == 0)
        {
            return new SpatialDriftAuditResult(
                Passed: false,
                SampleCount: 0,
                MaxPositionDriftMeters: 0f,
                MeanPositionDriftMeters: 0f,
                MaxAngularDriftDegrees: 0f,
                MeanAngularDriftDegrees: 0f,
                Violations: ["No pose samples provided."]);
        }

        Pose anchor = referencePose ?? poses[0];
        float maxPos = 0f;
        double sumPos = 0.0;
        float maxAng = 0f;
        double sumAng = 0.0;

        for (int i = 0; i < poses.Count; i++)
        {
            Pose p = poses[i];
            float posDrift = Vector3.Distance(anchor.Position, p.Position);
            float angDrift = ComputeAngularDistanceDegrees(anchor.Rotation, p.Rotation);
            if (posDrift > maxPos) maxPos = posDrift;
            if (angDrift > maxAng) maxAng = angDrift;
            sumPos += posDrift;
            sumAng += angDrift;
        }

        var violations = new List<string>();
        if (maxPos > t.MaxPositionDriftMeters)
        {
            violations.Add($"Max position drift {maxPos:F4}m > threshold {t.MaxPositionDriftMeters:F4}m.");
        }
        if (maxAng > t.MaxAngularDriftDegrees)
        {
            violations.Add($"Max angular drift {maxAng:F3}deg > threshold {t.MaxAngularDriftDegrees:F3}deg.");
        }

        return new SpatialDriftAuditResult(
            Passed: violations.Count == 0,
            SampleCount: poses.Count,
            MaxPositionDriftMeters: maxPos,
            MeanPositionDriftMeters: (float)(sumPos / poses.Count),
            MaxAngularDriftDegrees: maxAng,
            MeanAngularDriftDegrees: (float)(sumAng / poses.Count),
            Violations: violations);
    }

    public static SpatialAuditResult AuditPanel(
        string frameName,
        SpatialSurfaceInfo surface,
        Vector3 hmdPos,
        SpatialAuditThresholds thresholds,
        SpatialFrameImageStats? imageStats = null,
        float? rayErrorMm = null,
        double? hapticLatencyMs = null,
        double? workingSetMb = null)
    {
        ArgumentNullException.ThrowIfNull(thresholds);

        var hardFailures = new List<string>();
        var uxWarnings = new List<string>();

        float dist = surface.Found ? Vector3.Distance(hmdPos, surface.Center) : 0f;
        bool ppdEligible = surface.Found && surface.Visible &&
            surface.WidthMeters >= 0.05f && surface.HeightMeters >= 0.02f &&
            surface.TextureWidthPx > 0 && surface.TextureHeightPx > 0 &&
            thresholds.RequiredSortOrder != 0u;
        float ppd = ppdEligible ? ComputePpd(surface.TextureWidthPx, surface.WidthMeters, dist) : 0f;
        float facing = surface.Found ? ComputeFacingDot(surface, hmdPos) : 0f;
        float upY = surface.Found ? surface.Up.Y : 0f;
        float floorY = surface.Found ? ComputeFloorY(surface) : 0f;

        if (!surface.Found || !surface.Visible)
        {
            hardFailures.Add($"Surface '{surface.Key}' not visible (found={surface.Found}, visible={surface.Visible}).");
        }
        else
        {
            if (dist < thresholds.MinDistanceM - 0.02f)
            {
                hardFailures.Add($"Distance {dist:F3}m < min {thresholds.MinDistanceM:F2}m for '{surface.Key}'.");
            }
            else if (dist > thresholds.MaxDistanceM)
            {
                uxWarnings.Add($"Distance {dist:F3}m > comfortable max {thresholds.MaxDistanceM:F2}m for '{surface.Key}'.");
            }

            if (ppd > 0f && ppd < thresholds.MinPpd)
            {
                uxWarnings.Add($"Effective PPD {ppd:F1} < baseline {thresholds.MinPpd:F1} for '{surface.Key}'.");
            }

            if (facing < thresholds.MinFacingDot)
            {
                uxWarnings.Add($"Facing dot {facing:F2} < {thresholds.MinFacingDot:F2} for '{surface.Key}'.");
            }

            if (upY < thresholds.MinUpY)
            {
                hardFailures.Add($"Surface roll/tilt detected: Up.Y={upY:F3} < {thresholds.MinUpY:F2} for '{surface.Key}'.");
            }

            if (floorY < thresholds.MinFloorY)
            {
                hardFailures.Add($"Surface clipped near floor: bottom Y={floorY:F3}m < {thresholds.MinFloorY:F2}m for '{surface.Key}'.");
            }

            if (thresholds.RequiredSortOrder.HasValue && surface.SortOrder != thresholds.RequiredSortOrder.Value)
            {
                hardFailures.Add($"SortOrder {surface.SortOrder} != required {thresholds.RequiredSortOrder.Value} for '{surface.Key}'.");
            }
        }

        if (rayErrorMm.HasValue && rayErrorMm.Value > 5.0f)
        {
            uxWarnings.Add($"Laser hit error {rayErrorMm.Value:F1}mm > 5.0mm target.");
        }

        if (hapticLatencyMs.HasValue && hapticLatencyMs.Value > 120.0)
        {
            uxWarnings.Add($"Haptic/UI response latency {hapticLatencyMs.Value:F0}ms > 120ms target.");
        }

        double luma = 0;
        double nonBlack = 0;
        double spread = 0;
        if (imageStats.HasValue)
        {
            luma = imageStats.Value.MeanLuma;
            nonBlack = imageStats.Value.NonBlackRatio;
            spread = imageStats.Value.ColorSpread;
            (IReadOnlyList<string> imgHard, IReadOnlyList<string> imgWarn) = AuditImageStats(imageStats.Value);
            hardFailures.AddRange(imgHard);
            uxWarnings.AddRange(imgWarn);
        }

        string status = hardFailures.Count > 0 ? "FAIL" : (uxWarnings.Count > 0 ? "WARN" : "PASS");
        var metrics = new SpatialFrameMetrics(
            FrameName: frameName,
            SurfaceKey: surface.Key,
            DistanceM: MathF.Round(dist, 3),
            Ppd: MathF.Round(ppd, 1),
            FacingDot: MathF.Round(facing, 3),
            UpY: MathF.Round(upY, 3),
            FloorY: MathF.Round(floorY, 3),
            RayErrorMm: rayErrorMm.HasValue ? MathF.Round(rayErrorMm.Value, 2) : null,
            HapticLatencyMs: hapticLatencyMs.HasValue ? Math.Round(hapticLatencyMs.Value, 1) : null,
            WorkingSetMb: workingSetMb.HasValue ? Math.Round(workingSetMb.Value, 1) : null,
            LumaMean: Math.Round(luma, 1),
            NonBlackRatio: Math.Round(nonBlack, 4),
            ColorSpread: Math.Round(spread, 1),
            Status: status,
            Warnings: uxWarnings);

        return new SpatialAuditResult(hardFailures.Count == 0, hardFailures, uxWarnings, metrics);
    }

    public static (IReadOnlyList<string> HardFailures, IReadOnlyList<string> UxWarnings) AuditImageStats(SpatialFrameImageStats stats)
    {
        var hard = new List<string>();
        var warn = new List<string>();

        if (stats.Width <= 0 || stats.Height <= 0)
        {
            hard.Add($"Invalid captured frame dimensions {stats.Width}x{stats.Height}.");
        }
        else
        {
            if (stats.NonBlackRatio < 0.005)
            {
                hard.Add($"Black screen detected: nonBlackRatio={stats.NonBlackRatio:P2}, meanLuma={stats.MeanLuma:F1}.");
            }
            if (stats.ColorSpread < 1.5 && stats.MeanLuma < 5.0)
            {
                hard.Add($"Flat dark frame detected: colorSpread={stats.ColorSpread:F1}, meanLuma={stats.MeanLuma:F1}.");
            }
            if (stats.MeanLuma > 235.0)
            {
                warn.Add($"Overly bright / washed-out frame: meanLuma={stats.MeanLuma:F1}.");
            }
        }

        return (hard, warn);
    }

    /// <summary>
    /// Cross-platform luminance and contrast inspector for raw BGRA8 frame buffers.
    /// </summary>
    public static SpatialFrameImageStats InspectBgraFrame(
        ReadOnlySpan<byte> bgraPixels,
        int width,
        int height,
        int stride = 0,
        int sampleStep = 2)
    {
        if (width <= 0 || height <= 0)
        {
            return new SpatialFrameImageStats(width, height, 0.0, 0.0, 0.0);
        }

        int rowStride = stride > 0 ? stride : width * 4;
        if (rowStride < width * 4 || bgraPixels.Length < (long)rowStride * height)
        {
            throw new ArgumentException("BGRA pixel buffer is smaller than the specified dimensions and stride.", nameof(bgraPixels));
        }

        int step = Math.Max(1, sampleStep);
        double sumLuma = 0.0;
        double sumSqLuma = 0.0;
        long nonBlack = 0;
        long count = 0;

        for (int y = 0; y < height; y += step)
        {
            int row = y * rowStride;
            for (int x = 0; x < width; x += step)
            {
                int idx = row + x * 4;
                byte b = bgraPixels[idx];
                byte g = bgraPixels[idx + 1];
                byte r = bgraPixels[idx + 2];
                double luma = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                sumLuma += luma;
                sumSqLuma += luma * luma;
                if (r > 8 || g > 8 || b > 8) nonBlack++;
                count++;
            }
        }

        double mean = count > 0 ? sumLuma / count : 0.0;
        double variance = count > 0 ? Math.Max(0.0, sumSqLuma / count - mean * mean) : 0.0;
        return new SpatialFrameImageStats(width, height, mean, count > 0 ? (double)nonBlack / count : 0.0, Math.Sqrt(variance));
    }
}
