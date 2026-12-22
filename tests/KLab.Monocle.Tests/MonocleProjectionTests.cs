using System.Numerics;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonocleProjectionTests
{
    [Fact]
    public void ComputeFrustum_Default16By9_HasExactSymmetricWidescreenAspect()
    {
        DisplayConfig cfg = DisplayConfig.DefaultWidescreen;
        FrustumBounds frustum = MonocleProjection.ComputeFrustum(cfg);

        float expectedTanH = MathF.Tan(50f * MathF.PI / 180f);
        float expectedAspect = 1920f / 1080f;
        float expectedTanV = expectedTanH / expectedAspect;

        Assert.Equal(expectedAspect, frustum.AspectRatio, precision: 5);
        Assert.Equal(-expectedTanH, frustum.Left, precision: 5);
        Assert.Equal(expectedTanH, frustum.Right, precision: 5);
        Assert.Equal(-expectedTanV, frustum.Top, precision: 5);
        Assert.Equal(expectedTanV, frustum.Bottom, precision: 5);
        Assert.Equal(144f, cfg.RefreshRateHz, precision: 3);
        Assert.True(frustum.HorizontalFovDegrees > frustum.VerticalFovDegrees);
    }

    [Fact]
    public void GetEyePose_ShiftsLeftAndRightEyesByHalfIpdAlongHmdRightAxis()
    {
        Pose hmd = new(
            new Vector3(1f, 1.6f, -2f),
            MonocleProjection.CreateRotationFromYawPitch(90f, 0f),
            true);

        Pose left = MonocleProjection.GetEyePose(hmd, EyeSide.Left, 0.064f);
        Pose right = MonocleProjection.GetEyePose(hmd, EyeSide.Right, 0.064f);
        Pose center = MonocleProjection.GetEyePose(hmd, EyeSide.Center, 0.064f);

        Assert.Equal(hmd.Position, center.Position);
        Assert.InRange(Vector3.Distance(left.Position, hmd.Position - hmd.Right * 0.032f), 0f, 1e-6f);
        Assert.InRange(Vector3.Distance(right.Position, hmd.Position + hmd.Right * 0.032f), 0f, 1e-6f);
        Assert.Equal(0.064f, Vector3.Distance(left.Position, right.Position), precision: 5);
    }

    [Theory]
    [InlineData(0.5f, 0.5f, EyeSide.Left)]
    [InlineData(0.0f, 0.0f, EyeSide.Left)]
    [InlineData(1.0f, 0.0f, EyeSide.Left)]
    [InlineData(0.0f, 1.0f, EyeSide.Right)]
    [InlineData(1.0f, 1.0f, EyeSide.Center)]
    [InlineData(0.25f, 0.72f, EyeSide.Left)]
    [InlineData(0.83f, 0.19f, EyeSide.Right)]
    public void UnprojectAndProject_RoundTripsAcrossFull16By9Viewport(float u, float v, EyeSide eye)
    {
        DisplayConfig cfg = DisplayConfig.DefaultWidescreen;
        Pose hmd = new(
            new Vector3(0.4f, 1.65f, -0.3f),
            MonocleProjection.CreateRotationFromYawPitch(32f, -14f),
            true);

        Ray3D worldRay = MonocleProjection.UnprojectNormalizedToWorldRay(u, v, hmd, cfg, eye);
        Assert.Equal(1f, worldRay.Direction.Length(), precision: 5);

        Vector3 pointOnRay = worldRay.PointAt(2.25f);
        ProjectedPoint projected = MonocleProjection.ProjectWorldToNormalized(pointOnRay, hmd, cfg, eye);

        Assert.True(projected.IsInFront);
        Assert.InRange(MathF.Abs(projected.U - u), 0f, 1e-5f);
        Assert.InRange(MathF.Abs(projected.V - v), 0f, 1e-5f);
    }

    [Theory]
    [InlineData(HandSide.Left)]
    [InlineData(HandSide.Right)]
    public void OculusTouchTipInverseSolver_RoundTripsTipOriginAndDirectionWithin1e5(HandSide hand)
    {
        var desiredOrigin = new Vector3(0.35f, 1.52f, -0.45f);
        Vector3 desiredDir = Vector3.Normalize(new Vector3(-0.42f, 0.18f, -0.89f));
        var desiredRay = new Ray3D(desiredOrigin, desiredDir);

        Pose solvedRoot = ControllerProfileOffsets.OculusTouch.SolveRootPoseFromTipRay(desiredRay, Vector3.UnitY, hand);
        Pose forwardTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(solvedRoot, hand);

        float originError = Vector3.Distance(forwardTip.Position, desiredOrigin);
        float dirError = Vector3.Distance(forwardTip.Forward, desiredDir);

        Assert.True(originError < 1e-5f, $"Tip origin error {originError} exceeded 1e-5.");
        Assert.True(dirError < 1e-5f, $"Tip direction error {dirError} exceeded 1e-5.");
    }

    [Theory]
    [InlineData(0f, 0f, HandSide.Right)]
    [InlineData(35f, -18f, HandSide.Right)]
    [InlineData(-75f, 22f, HandSide.Left)]
    [InlineData(145f, -5f, HandSide.Right)]
    public void PointerMode_LeftEyeUnprojectAndOculusTipInverse_AchievesZeroParallaxAcrossAllDepths(
        float yawDeg,
        float pitchDeg,
        HandSide activeHand)
    {
        DisplayConfig cfg = DisplayConfig.DefaultWidescreen;
        var controller = new MonocleInputController(cfg);
        controller.SetHmdPose(new Vector3(0.5f, 1.55f, -0.8f), yawDeg, pitchDeg);
        controller.SetMode(InteractionMode.Pointer);
        controller.SetActiveHand(activeHand);

        float[] focusDepthsMeters = [0.6f, 1.2f, 2.5f, 5.5f];
        float[] coords = [0.05f, 0.25f, 0.5f, 0.75f, 0.95f];

        foreach (float depth in focusDepthsMeters)
        {
            controller.SetFocusDistance(depth);
            foreach (float u in coords)
            {
                foreach (float v in coords)
                {
                    controller.SetPointerNormalized(u, v);
                    MonocleSnapshot snap = controller.GetSnapshot();

                    Pose rootPose = activeHand == HandSide.Left ? snap.LeftHandPose : snap.RightHandPose;
                    Pose aimPose = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(rootPose, activeHand);

                    // Ergonomic side-front hand anchor: laser starts at natural side-front hand pose (>= 0.22m from eye)
                    // and converges strictly onto the unprojected eye cursor target point at the active focus depth.
                    Ray3D eyeRay = MonocleProjection.UnprojectNormalizedToWorldRay(u, v, snap.HmdPose, cfg, EyeSide.Left);
                    Vector3 localAnchor = activeHand == HandSide.Left
                        ? MonocleInputController.RpcLeftHandPointerOffset
                        : MonocleInputController.RpcRightHandPointerOffset;
                    Vector3 expectedOrigin = snap.HmdPose.Position + Vector3.Transform(localAnchor, snap.HmdPose.Rotation);
                    Assert.True(
                        Vector3.Distance(aimPose.Position, expectedOrigin) < 1e-4f,
                        $"Ergonomic aim origin drift {Vector3.Distance(aimPose.Position, expectedOrigin)} >= 1e-4m");
                    Assert.True(
                        Vector3.Distance(aimPose.Position, eyeRay.Origin) >= 0.22f,
                        $"Hand origin too close to eye: {Vector3.Distance(aimPose.Position, eyeRay.Origin):F3}m");

                    Vector3 targetPoint = eyeRay.PointAt(depth);
                    float distToTarget = Vector3.Distance(aimPose.Position, targetPoint);
                    Vector3 pointOnAimRay = aimPose.Position + aimPose.Forward * distToTarget;

                    float targetWorldErr = Vector3.Distance(pointOnAimRay, targetPoint);
                    Assert.True(targetWorldErr < 1e-4f, $"Target world error {targetWorldErr} >= 1e-4m at UV=({u},{v}) depth={depth}m");

                    ProjectedPoint projected = MonocleProjection.ProjectWorldToNormalized(pointOnAimRay, snap.HmdPose, cfg, EyeSide.Left);
                    Assert.True(projected.IsInFront);
                    float errU = MathF.Abs(projected.U - u);
                    float errV = MathF.Abs(projected.V - v);
                    Assert.True(errU < 1e-5f, $"Parallax U error {errU} >= 1e-5 at UV=({u},{v}) depth={depth}m");
                    Assert.True(errV < 1e-5f, $"Parallax V error {errV} >= 1e-5 at UV=({u},{v}) depth={depth}m");
                }
            }
        }
    }

    [Fact]
    public void ComputeLetterboxViewport_Preserves16By9InUltraWideAndTallWindows()
    {
        float aspect = 16f / 9f;

        ViewportRect wide = MonocleProjection.ComputeLetterboxViewport(2560f, 1080f, aspect);
        Assert.Equal(1920f, wide.Width, precision: 3);
        Assert.Equal(1080f, wide.Height, precision: 3);
        Assert.Equal(320f, wide.X, precision: 3);
        Assert.Equal(0f, wide.Y, precision: 3);

        ViewportRect tall = MonocleProjection.ComputeLetterboxViewport(1280f, 1024f, aspect);
        Assert.Equal(1280f, tall.Width, precision: 3);
        Assert.Equal(720f, tall.Height, precision: 3);
        Assert.Equal(0f, tall.X, precision: 3);
        Assert.Equal(152f, tall.Y, precision: 3);
    }
}
