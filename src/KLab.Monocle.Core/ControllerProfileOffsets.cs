using System.Numerics;

namespace KLab.Monocle.Core;

/// <summary>
/// Controller profile tip and grip offset calibration with exact forward/inverse rigid-body transforms
/// and anatomical shoulder-elbow-wrist forearm estimation.
/// </summary>
public sealed class ControllerProfileOffset
{
    public string ProfileName { get; }
    public Pose LeftTipLocalPose { get; }
    public Pose RightTipLocalPose { get; }
    public Pose LeftOpenXrAimLocalPose { get; }
    public Pose RightOpenXrAimLocalPose { get; }
    public Pose LeftHandGripLocalPose { get; }
    public Pose RightHandGripLocalPose { get; }
    public Pose LeftOpenXrGripLocalPose { get; }
    public Pose RightOpenXrGripLocalPose { get; }

    public ControllerProfileOffset(
        string profileName,
        Pose leftTipLocalPose,
        Pose rightTipLocalPose,
        Pose? leftHandGripLocalPose = null,
        Pose? rightHandGripLocalPose = null,
        Pose? leftOpenXrGripLocalPose = null,
        Pose? rightOpenXrGripLocalPose = null,
        Pose? leftOpenXrAimLocalPose = null,
        Pose? rightOpenXrAimLocalPose = null)
    {
        ProfileName = profileName;
        LeftTipLocalPose = leftTipLocalPose with { Rotation = Quaternion.Normalize(leftTipLocalPose.Rotation) };
        RightTipLocalPose = rightTipLocalPose with { Rotation = Quaternion.Normalize(rightTipLocalPose.Rotation) };
        Pose la = leftOpenXrAimLocalPose ?? leftTipLocalPose;
        Pose ra = rightOpenXrAimLocalPose ?? rightTipLocalPose;
        LeftOpenXrAimLocalPose = la with { Rotation = Quaternion.Normalize(la.Rotation) };
        RightOpenXrAimLocalPose = ra with { Rotation = Quaternion.Normalize(ra.Rotation) };
        Pose lh = leftHandGripLocalPose ?? Pose.Identity;
        Pose rh = rightHandGripLocalPose ?? Pose.Identity;
        Pose lo = leftOpenXrGripLocalPose ?? Pose.Identity;
        Pose ro = rightOpenXrGripLocalPose ?? Pose.Identity;
        LeftHandGripLocalPose = lh with { Rotation = Quaternion.Normalize(lh.Rotation) };
        RightHandGripLocalPose = rh with { Rotation = Quaternion.Normalize(rh.Rotation) };
        LeftOpenXrGripLocalPose = lo with { Rotation = Quaternion.Normalize(lo.Rotation) };
        RightOpenXrGripLocalPose = ro with { Rotation = Quaternion.Normalize(ro.Rotation) };
    }

    public Pose GetTipLocalPose(HandSide hand) =>
        hand == HandSide.Left ? LeftTipLocalPose : RightTipLocalPose;

    public Pose GetOpenXrAimLocalPose(HandSide hand) =>
        hand == HandSide.Left ? LeftOpenXrAimLocalPose : RightOpenXrAimLocalPose;

    public Pose GetHandGripLocalPose(HandSide hand) =>
        hand == HandSide.Left ? LeftHandGripLocalPose : RightHandGripLocalPose;

    public Pose GetOpenXrGripLocalPose(HandSide hand) =>
        hand == HandSide.Left ? LeftOpenXrGripLocalPose : RightOpenXrGripLocalPose;

    /// <summary>
    /// Forward transform: computes the world-space /pose/tip pose from the controller root world pose.
    /// </summary>
    public Pose GetTipWorldPose(Pose rootWorldPose, HandSide hand) =>
        ComposeWorldPose(rootWorldPose, GetTipLocalPose(hand));

    /// <summary>
    /// Forward transform: computes the world-space /pose/openxr_aim pose from the controller root world pose.
    /// </summary>
    public Pose GetOpenXrAimWorldPose(Pose rootWorldPose, HandSide hand) =>
        ComposeWorldPose(rootWorldPose, GetOpenXrAimLocalPose(hand));

    /// <summary>
    /// Forward transform: computes the world-space /pose/handgrip pose from the controller root world pose.
    /// </summary>
    public Pose GetHandGripWorldPose(Pose rootWorldPose, HandSide hand) =>
        ComposeWorldPose(rootWorldPose, GetHandGripLocalPose(hand));

    /// <summary>
    /// Forward transform: computes the world-space /pose/openxr_grip pose from the controller root world pose.
    /// </summary>
    public Pose GetOpenXrGripWorldPose(Pose rootWorldPose, HandSide hand) =>
        ComposeWorldPose(rootWorldPose, GetOpenXrGripLocalPose(hand));

    /// <summary>
    /// Inverse transform (T_tip_local^-1): solves the exact controller root world pose whose
    /// forward transform yields <paramref name="desiredTipWorldPose"/>.
    /// </summary>
    public Pose SolveRootPoseFromTipPose(Pose desiredTipWorldPose, HandSide hand) =>
        SolveRootPoseFromComponentPose(desiredTipWorldPose, GetTipLocalPose(hand));

    /// <summary>
    /// Inverse transform (T_openxr_aim_local^-1): solves the exact controller root world pose whose
    /// /pose/openxr_aim world pose matches <paramref name="desiredAimWorldPose"/>.
    /// </summary>
    public Pose SolveRootPoseFromOpenXrAimPose(Pose desiredAimWorldPose, HandSide hand) =>
        SolveRootPoseFromComponentPose(desiredAimWorldPose, GetOpenXrAimLocalPose(hand));

    /// <summary>
    /// Inverse transform (T_handgrip_local^-1): solves the controller root world pose whose
    /// /pose/handgrip world pose matches <paramref name="desiredHandGripWorldPose"/>.
    /// </summary>
    public Pose SolveRootPoseFromHandGripPose(Pose desiredHandGripWorldPose, HandSide hand) =>
        SolveRootPoseFromComponentPose(desiredHandGripWorldPose, GetHandGripLocalPose(hand));

    /// <summary>
    /// Inverse transform (T_openxr_grip_local^-1): solves the controller root world pose whose
    /// /pose/openxr_grip world pose matches <paramref name="desiredOpenXrGripWorldPose"/>.
    /// </summary>
    public Pose SolveRootPoseFromOpenXrGripPose(Pose desiredOpenXrGripWorldPose, HandSide hand) =>
        SolveRootPoseFromComponentPose(desiredOpenXrGripWorldPose, GetOpenXrGripLocalPose(hand));

    /// <summary>
    /// Inverse ray solver: solves the controller root world pose whose world /pose/tip ray
    /// matches <paramref name="desiredTipRay"/> (origin and unit forward direction) to machine precision.
    /// </summary>
    public Pose SolveRootPoseFromTipRay(Ray3D desiredTipRay, Vector3 upHint, HandSide hand)
    {
        Vector3 dir = desiredTipRay.Direction.LengthSquared() > 1e-10f
            ? Vector3.Normalize(desiredTipRay.Direction)
            : -Vector3.UnitZ;

        Quaternion desiredTipRot = MonocleProjection.ComputeHandAimRotation(
            desiredTipRay.Origin,
            desiredTipRay.Origin + dir,
            upHint);

        return SolveRootPoseFromTipPose(new Pose(desiredTipRay.Origin, desiredTipRot, true), hand);
    }

    private static Pose ComposeWorldPose(Pose rootWorldPose, Pose localPose)
    {
        Quaternion rootRot = Quaternion.Normalize(rootWorldPose.Rotation);
        Vector3 worldPos = rootWorldPose.Position + Vector3.Transform(localPose.Position, rootRot);
        Quaternion worldRot = Quaternion.Normalize(rootRot * localPose.Rotation);
        return new Pose(
            Position: worldPos,
            Rotation: worldRot,
            Connected: rootWorldPose.Connected,
            LinearVelocity: rootWorldPose.LinearVelocity,
            AngularVelocity: rootWorldPose.AngularVelocity,
            Proximity: rootWorldPose.Proximity);
    }

    private static Pose SolveRootPoseFromComponentPose(Pose desiredComponentWorldPose, Pose componentLocalPose)
    {
        Quaternion desiredRot = Quaternion.Normalize(desiredComponentWorldPose.Rotation);
        Quaternion invLocalRot = Quaternion.Conjugate(componentLocalPose.Rotation);
        Quaternion rootRot = Quaternion.Normalize(desiredRot * invLocalRot);
        Vector3 rootPos = desiredComponentWorldPose.Position - Vector3.Transform(componentLocalPose.Position, rootRot);
        return new Pose(
            Position: rootPos,
            Rotation: rootRot,
            Connected: desiredComponentWorldPose.Connected,
            LinearVelocity: desiredComponentWorldPose.LinearVelocity,
            AngularVelocity: desiredComponentWorldPose.AngularVelocity,
            Proximity: desiredComponentWorldPose.Proximity);
    }
}

public static class ControllerProfileOffsets
{
    public const float OculusTouchTipPitchDegrees = -37.4f;
    public const float OculusTouchOpenXrAimPitchDegrees = -39.4f;
    public const float OculusTouchOpenXrGripPitchDegrees = +20.6f;
    public const float OculusTouchHandGripPitchDegrees = +5.037f;

    public const float UpperArmLengthMeters = 0.28f;
    public const float ForearmLengthMeters = 0.26f;

    /// <summary>
    /// Official Oculus Quest 2 / Touch component_local transforms matching SteamVR and driver_monocle.
    /// </summary>
    public static ControllerProfileOffset OculusTouch { get; } = new(
        profileName: "oculus_quest2_controller",
        leftTipLocalPose: new Pose(
            Position: new Vector3(+0.016694f, -0.02522f, +0.024687f),
            Rotation: Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, OculusTouchTipPitchDegrees * MathF.PI / 180f)),
            Connected: true),
        rightTipLocalPose: new Pose(
            Position: new Vector3(-0.016694f, -0.02522f, +0.024687f),
            Rotation: Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, OculusTouchTipPitchDegrees * MathF.PI / 180f)),
            Connected: true),
        leftHandGripLocalPose: new Pose(
            Position: new Vector3(0.0f, +0.003f, +0.097f),
            Rotation: Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, OculusTouchHandGripPitchDegrees * MathF.PI / 180f)),
            Connected: true),
        rightHandGripLocalPose: new Pose(
            Position: new Vector3(0.0f, +0.003f, +0.097f),
            Rotation: Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, OculusTouchHandGripPitchDegrees * MathF.PI / 180f)),
            Connected: true),
        leftOpenXrGripLocalPose: new Pose(
            Position: new Vector3(+0.007f, -0.00182941f, +0.1019482f),
            Rotation: Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, OculusTouchOpenXrGripPitchDegrees * MathF.PI / 180f)),
            Connected: true),
        rightOpenXrGripLocalPose: new Pose(
            Position: new Vector3(-0.007f, -0.00182941f, +0.1019482f),
            Rotation: Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, OculusTouchOpenXrGripPitchDegrees * MathF.PI / 180f)),
            Connected: true),
        leftOpenXrAimLocalPose: new Pose(
            Position: new Vector3(+0.007f, -0.03894766f, +0.00949694f),
            Rotation: Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, OculusTouchOpenXrAimPitchDegrees * MathF.PI / 180f)),
            Connected: true),
        rightOpenXrAimLocalPose: new Pose(
            Position: new Vector3(-0.007f, -0.03894766f, +0.00949694f),
            Rotation: Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, OculusTouchOpenXrAimPitchDegrees * MathF.PI / 180f)),
            Connected: true));

    /// <summary>
    /// Computes the anatomical virtual shoulder position in world space from an HMD horizontal yaw frame.
    /// </summary>
    public static Vector3 GetVirtualShoulderWorldPosition(Vector3 hmdPosition, Quaternion hmdYawRotation, HandSide hand)
    {
        float sideSign = hand == HandSide.Left ? -1f : 1f;
        return hmdPosition + Vector3.Transform(new Vector3(sideSign * 0.18f, -0.18f, -0.02f), hmdYawRotation);
    }

    /// <summary>
    /// Estimates the anatomical forearm unit vector (elbow -> wrist) via 2-bone arm IK from the virtual shoulder.
    /// </summary>
    public static Vector3 EstimateForearmDirection(
        Vector3 hmdPosition,
        Quaternion hmdYawRotation,
        Vector3 wristWorldPos,
        HandSide hand)
    {
        Vector3 shoulder = GetVirtualShoulderWorldPosition(hmdPosition, hmdYawRotation, hand);
        Vector3 sw = wristWorldPos - shoulder;
        float dist = sw.Length();
        if (dist < 1e-4f)
        {
            return Vector3.Transform(-Vector3.UnitY, hmdYawRotation);
        }

        Vector3 swDir = sw / dist;
        float l1 = UpperArmLengthMeters;
        float l2 = ForearmLengthMeters;
        float clampedDist = Math.Clamp(dist, MathF.Abs(l1 - l2) + 0.02f, l1 + l2 - 0.01f);

        float a = (l1 * l1 - l2 * l2 + clampedDist * clampedDist) / (2f * clampedDist);
        float hSq = MathF.Max(0f, l1 * l1 - a * a);
        float h = MathF.Sqrt(hSq);

        float sideSign = hand == HandSide.Left ? -1f : 1f;
        Vector3 poleHint = Vector3.Normalize(Vector3.Transform(new Vector3(sideSign * 0.35f, -0.85f, +0.35f), hmdYawRotation));
        Vector3 perp = poleHint - swDir * Vector3.Dot(poleHint, swDir);
        if (perp.LengthSquared() < 1e-6f)
        {
            perp = Vector3.Transform(new Vector3(sideSign, 0f, 0f), hmdYawRotation);
        }
        perp = Vector3.Normalize(perp);

        Vector3 elbow = shoulder + swDir * a + perp * h;
        Vector3 forearm = wristWorldPos - elbow;
        return forearm.LengthSquared() > 1e-8f ? Vector3.Normalize(forearm) : swDir;
    }

    /// <summary>
    /// Returns the world-space palm normal of an Oculus Touch grip/root pose:
    /// Left hand palm faces +X in local space, Right hand palm faces -X in local space.
    /// </summary>
    public static Vector3 GetPalmNormalWorld(Pose gripOrRootPose, HandSide hand)
    {
        Vector3 localPalm = hand == HandSide.Left ? Vector3.UnitX : -Vector3.UnitX;
        return Vector3.Normalize(Vector3.Transform(localPalm, gripOrRootPose.Rotation));
    }

    /// <summary>
    /// Returns the world-space thumb/radial axis (+Y local) of an Oculus Touch grip/root pose.
    /// </summary>
    public static Vector3 GetThumbAxisWorld(Pose gripOrRootPose) =>
        Vector3.Normalize(Vector3.Transform(Vector3.UnitY, gripOrRootPose.Rotation));
}
