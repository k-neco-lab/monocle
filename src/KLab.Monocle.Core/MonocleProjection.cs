using System.Numerics;

namespace KLab.Monocle.Core;

/// <summary>
/// Pure 3D spatial projection and eye/hand-aim geometry aligned with OpenVR right-handed coordinates
/// (+X right, +Y up, -Z forward) and widescreen symmetric HMD frustums.
/// </summary>
public static class MonocleProjection
{
    public static FrustumBounds ComputeFrustum(DisplayConfig config)
    {
        if (config.RenderWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(config), "RenderWidth must be positive.");
        if (config.RenderHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(config), "RenderHeight must be positive.");
        if (config.HorizontalFovDegrees <= 1f || config.HorizontalFovDegrees >= 179f)
            throw new ArgumentOutOfRangeException(nameof(config), "HorizontalFovDegrees must be in (1, 179).");

        float aspect = (float)config.RenderWidth / config.RenderHeight;
        float halfHorizontalRad = DegreesToRadians(config.HorizontalFovDegrees * 0.5f);
        float tanHalfH = MathF.Tan(halfHorizontalRad);
        float tanHalfV = tanHalfH / aspect;
        float verticalFovDeg = RadiansToDegrees(2f * MathF.Atan(tanHalfV));

        // OpenVR IVRDisplayComponent::GetProjectionRaw convention:
        // left < right, top < bottom (D3D top-down UV ordering).
        return new FrustumBounds(
            Left: -tanHalfH,
            Right: tanHalfH,
            Top: -tanHalfV,
            Bottom: tanHalfV,
            AspectRatio: aspect,
            HorizontalFovDegrees: config.HorizontalFovDegrees,
            VerticalFovDegrees: verticalFovDeg);
    }

    /// <summary>
    /// Computes the world pose of the specified eye by shifting along the HMD right axis by ±0.5 * IPD.
    /// </summary>
    public static Pose GetEyePose(Pose hmdPose, EyeSide eye, float ipdMeters)
    {
        float shift = eye switch
        {
            EyeSide.Left => -0.5f * ipdMeters,
            EyeSide.Right => +0.5f * ipdMeters,
            _ => 0f,
        };

        return shift == 0f
            ? hmdPose
            : hmdPose with { Position = hmdPose.Position + hmdPose.Right * shift };
    }

    /// <summary>
    /// Unprojects normalized viewport coordinates (u, v) in [0, 1]^2 (top-left origin)
    /// into a unit-length ray direction in eye local space (+X right, +Y up, -Z forward).
    /// </summary>
    public static Vector3 UnprojectNormalizedToLocalDirection(float u, float v, DisplayConfig config)
    {
        FrustumBounds frustum = ComputeFrustum(config);
        float cu = Math.Clamp(u, 0f, 1f);
        float cv = Math.Clamp(v, 0f, 1f);

        float x = frustum.Left + (frustum.Right - frustum.Left) * cu;
        // v = 0 is top (+tanHalfV in +Y-up HMD space), v = 1 is bottom (-tanHalfV).
        float y = -frustum.Top - (frustum.Bottom - frustum.Top) * cv;
        return Vector3.Normalize(new Vector3(x, y, -1f));
    }

    /// <summary>
    /// Unprojects normalized viewport coordinates (u, v) in [0, 1]^2 through the specified eye pose
    /// (defaulting to Left eye to match the desktop mirror viewport with zero IPD offset error).
    /// </summary>
    public static Ray3D UnprojectNormalizedToWorldRay(
        float u,
        float v,
        Pose hmdPose,
        DisplayConfig config,
        EyeSide eye = EyeSide.Left)
    {
        Pose eyePose = GetEyePose(hmdPose, eye, config.IpdMeters);
        Vector3 localDir = UnprojectNormalizedToLocalDirection(u, v, config);
        Vector3 worldDir = Vector3.Normalize(Vector3.Transform(localDir, eyePose.Rotation));
        return new Ray3D(eyePose.Position, worldDir);
    }

    /// <summary>
    /// Projects a world-space point into normalized viewport coordinates (u, v) in [0, 1]^2
    /// for the specified eye (defaulting to Left eye).
    /// </summary>
    public static ProjectedPoint ProjectWorldToNormalized(
        Vector3 worldPoint,
        Pose hmdPose,
        DisplayConfig config,
        EyeSide eye = EyeSide.Left)
    {
        FrustumBounds frustum = ComputeFrustum(config);
        Pose eyePose = GetEyePose(hmdPose, eye, config.IpdMeters);
        Quaternion invRot = Quaternion.Conjugate(Quaternion.Normalize(eyePose.Rotation));
        Vector3 local = Vector3.Transform(worldPoint - eyePose.Position, invRot);
        float depth = -local.Z;
        if (depth <= 1e-5f)
        {
            return new ProjectedPoint(0.5f, 0.5f, depth, false);
        }

        float nx = local.X / depth;
        float ny = local.Y / depth;
        float u = (nx - frustum.Left) / (frustum.Right - frustum.Left);
        float v = (-frustum.Top - ny) / (frustum.Bottom - frustum.Top);
        return new ProjectedPoint(u, v, depth, true);
    }

    /// <summary>
    /// Alias of <see cref="ProjectWorldToNormalized"/> preserved for source compatibility.
    /// </summary>
    public static ProjectedPoint ProjectWorldPointToNormalized(
        Vector3 worldPoint,
        Pose hmdPose,
        DisplayConfig config,
        EyeSide eye = EyeSide.Left) =>
        ProjectWorldToNormalized(worldPoint, hmdPose, config, eye);

    /// <summary>
    /// Builds an HMD or controller orientation quaternion from yaw (around +Y), pitch (around +X), and roll (around +Z).
    /// Positive yaw turns left (right-hand rule around +Y); positive pitch looks up.
    /// </summary>
    public static Quaternion CreateRotationFromYawPitch(float yawDegrees, float pitchDegrees, float rollDegrees = 0f)
    {
        float yaw = DegreesToRadians(yawDegrees);
        float pitch = DegreesToRadians(pitchDegrees);
        float roll = DegreesToRadians(rollDegrees);

        Quaternion qYaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
        Quaternion qPitch = Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitch);
        Quaternion qRoll = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, roll);
        return Quaternion.Normalize(qYaw * qPitch * qRoll);
    }

    /// <summary>
    /// Computes an exact unit quaternion orienting a forward axis (-Z) from
    /// <paramref name="handOrigin"/> directly through <paramref name="targetPoint"/>.
    /// </summary>
    public static Quaternion ComputeHandAimRotation(Vector3 handOrigin, Vector3 targetPoint, Vector3 referenceUp)
    {
        Vector3 toTarget = targetPoint - handOrigin;
        if (toTarget.LengthSquared() < 1e-10f)
        {
            return Quaternion.Identity;
        }

        Vector3 forward = Vector3.Normalize(toTarget);
        Vector3 upRef = referenceUp.LengthSquared() > 1e-8f ? Vector3.Normalize(referenceUp) : Vector3.UnitY;

        // Right-handed basis where -Z is forward, +X is right, +Y is up.
        Vector3 zAxis = -forward;
        Vector3 xAxis = Vector3.Cross(upRef, zAxis);
        if (xAxis.LengthSquared() < 1e-8f)
        {
            Vector3 fallbackUp = MathF.Abs(Vector3.Dot(zAxis, Vector3.UnitZ)) < 0.9f ? Vector3.UnitZ : Vector3.UnitX;
            xAxis = Vector3.Cross(fallbackUp, zAxis);
        }
        xAxis = Vector3.Normalize(xAxis);
        Vector3 yAxis = Vector3.Normalize(Vector3.Cross(zAxis, xAxis));

        // System.Numerics row-vector convention: Transform(v, M) = v * M,
        // so rows 1, 2, 3 are the rotated +X, +Y, +Z basis axes.
        Matrix4x4 basis = new(
            xAxis.X, xAxis.Y, xAxis.Z, 0f,
            yAxis.X, yAxis.Y, yAxis.Z, 0f,
            zAxis.X, zAxis.Y, zAxis.Z, 0f,
            0f,      0f,      0f,      1f);

        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(basis));
    }

    /// <summary>
    /// Computes the maximal centered aspect-preserving viewport rectangle inside a window client area.
    /// </summary>
    public static ViewportRect ComputeLetterboxViewport(float clientWidth, float clientHeight, float targetAspect)
    {
        if (clientWidth <= 0f || clientHeight <= 0f || targetAspect <= 0f)
        {
            return new ViewportRect(0f, 0f, Math.Max(0f, clientWidth), Math.Max(0f, clientHeight));
        }

        float clientAspect = clientWidth / clientHeight;
        if (clientAspect > targetAspect)
        {
            float width = clientHeight * targetAspect;
            float x = (clientWidth - width) * 0.5f;
            return new ViewportRect(x, 0f, width, clientHeight);
        }
        else
        {
            float height = clientWidth / targetAspect;
            float y = (clientHeight - height) * 0.5f;
            return new ViewportRect(0f, y, clientWidth, height);
        }
    }

    /// <summary>
    /// Converts window client pixel coordinates into normalized [0, 1]^2 viewport UV inside a letterbox rect.
    /// </summary>
    public static (float U, float V) ClientPointToNormalizedUv(float clientX, float clientY, ViewportRect viewport)
    {
        if (viewport.Width <= 1e-4f || viewport.Height <= 1e-4f)
        {
            return (0.5f, 0.5f);
        }

        float u = Math.Clamp((clientX - viewport.X) / viewport.Width, 0f, 1f);
        float v = Math.Clamp((clientY - viewport.Y) / viewport.Height, 0f, 1f);
        return (u, v);
    }

    public static float DegreesToRadians(float degrees) => degrees * (MathF.PI / 180f);
    public static float RadiansToDegrees(float radians) => radians * (180f / MathF.PI);
}
