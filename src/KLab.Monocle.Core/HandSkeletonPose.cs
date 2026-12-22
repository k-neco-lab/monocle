using System.Numerics;

namespace KLab.Monocle.Core;

public readonly record struct BoneTransform(Vector4 Position, Quaternion Orientation);

/// <summary>
/// Standard OpenVR 31-bone skeletal hand pose generator mirroring the native C++ driver
/// using Valve's official vr_glove_left/right_model.glb rest poses and local +Z phalanx flexion.
/// Index layout: 0=Root, 1=Wrist, 2..5=Thumb, 6..10=Index, 11..15=Middle, 16..20=Ring, 21..25=Pinky, 26..30=Aux.
/// </summary>
public static class HandSkeletonGenerator
{
    public const int BoneCount = 31;

    public static BoneTransform[] BuildPose(HandSide hand, float triggerCurl, float gripCurl, float thumbCurl = 0f) =>
        BuildPose(hand, new FingerCurls(
            Thumb: thumbCurl,
            Index: triggerCurl,
            Middle: gripCurl,
            Ring: gripCurl,
            Pinky: gripCurl,
            Explicit: true));

    public static BoneTransform[] BuildPose(HandSide hand, FingerCurls curls)
    {
        bool isLeft = hand == HandSide.Left;
        float boneSign = isLeft ? 1f : -1f;
        float thCurl = Math.Clamp(curls.Thumb, 0f, 1f);
        float iCurl = Math.Clamp(curls.Index, 0f, 1f);
        float mCurl = Math.Clamp(curls.Middle, 0f, 1f);
        float rCurl = Math.Clamp(curls.Ring, 0f, 1f);
        float pCurl = Math.Clamp(curls.Pinky, 0f, 1f);

        var bones = new BoneTransform[BoneCount];

        // 0: Root at /pose/raw
        bones[0] = MakeBoneQuat(0f, 0f, 0f, Quaternion.Identity);

        // 1: Wrist aligns vr_glove (+Z fingers, -X left palm / +X right palm, +Y thumb)
        // onto Oculus Touch /pose/handgrip (-Z forward, +X left palm / -X right palm, +Y thumb, +5.037 deg pitch)
        const float halfWristPitch = 0.5f * ControllerProfileOffsets.OculusTouchHandGripPitchDegrees * (MathF.PI / 180f);
        Quaternion qWrist = Quaternion.Normalize(new Quaternion(0f, MathF.Cos(halfWristPitch), MathF.Sin(halfWristPitch), 0f));
        bones[1] = MakeBoneQuat(0f, 0.003f, 0.097f, qWrist);

        // 2..5: Thumb (exact vr_glove rest poses + local +Z flexion)
        Quaternion qThumb0Rest = isLeft
            ? new Quaternion(0.541194f, 0.182029f, 0.773036f, 0.276387f)
            : new Quaternion(-0.276387f, 0.773036f, -0.182029f, 0.541194f);
        Quaternion qThumb1Rest = new(0.000061f, -0.001372f, 0.246377f, 0.969173f);
        Quaternion qThumb2Rest = new(0.000098f, 0.001403f, 0.153335f, 0.988173f);

        bones[2] = MakeBoneQuat(
            isLeft ? -0.017914f : 0.017914f, 0.029178f, 0.025298f,
            MulNorm(qThumb0Rest, QuatFromAxisZ(-0.18f + 0.55f * thCurl)));
        bones[3] = MakeBoneQuat(
            boneSign * 0.040406f, 0f, 0f,
            MulNorm(qThumb1Rest, QuatFromAxisZ(-0.25f + 0.85f * thCurl)));
        bones[4] = MakeBoneQuat(
            boneSign * 0.032517f, 0f, 0f,
            MulNorm(qThumb2Rest, QuatFromAxisZ(-0.18f + 0.80f * thCurl)));
        bones[5] = MakeBoneQuat(boneSign * 0.030464f, 0f, 0f, Quaternion.Identity);

        ReadOnlySpan<GloveFingerSpec> fingers =
        [
            new(6, -0.001557f, 0.021073f, 0.014787f,
                new Quaternion(0.531056f, -0.351434f, 0.539578f, 0.550753f),
                new Quaternion(-0.550753f, 0.539578f, 0.351434f, 0.531056f),
                0.073798f, 0.043287f, 0.028275f, 0.022822f,
                new Quaternion(0.001623f, -0.052887f, 0.241404f, 0.968981f),
                new Quaternion(-0.000086f, 0.005041f, 0.184762f, 0.982770f),
                new Quaternion(0.000031f, -0.001166f, 0.076458f, 0.997072f),
                iCurl),
            new(11, 0.002177f, 0.007120f, 0.016319f,
                new Quaternion(0.561750f, -0.419737f, 0.472988f, 0.533423f),
                new Quaternion(-0.533423f, 0.472988f, 0.419737f, 0.561750f),
                0.070886f, 0.043109f, 0.033266f, 0.025892f,
                new Quaternion(0.0f, -0.000185f, 0.229163f, 0.973388f),
                new Quaternion(0.000093f, -0.003688f, 0.157396f, 0.987529f),
                new Quaternion(-0.000107f, 0.004125f, 0.141277f, 0.989962f),
                mCurl),
            new(16, 0.000513f, -0.006545f, 0.016348f,
                new Quaternion(0.550143f, -0.495548f, 0.429888f, 0.516692f),
                new Quaternion(-0.516692f, 0.429888f, 0.495548f, 0.550143f),
                0.065975f, 0.040331f, 0.028489f, 0.022430f,
                new Quaternion(-0.000901f, -0.040957f, 0.220369f, 0.974556f),
                new Quaternion(-0.000073f, 0.002531f, 0.133830f, 0.991001f),
                new Quaternion(0.000199f, -0.004263f, 0.135355f, 0.990788f),
                rCurl),
            new(21, -0.002478f, -0.018981f, 0.015214f,
                new Quaternion(-0.515327f, 0.615016f, -0.346746f, -0.485758f),
                new Quaternion(-0.485758f, 0.346746f, 0.615016f, 0.515327f),
                0.062856f, 0.029874f, 0.017979f, 0.018018f,
                new Quaternion(0.003942f, 0.028164f, 0.110308f, 0.993491f),
                new Quaternion(0.000383f, -0.011456f, 0.132523f, 0.991114f),
                new Quaternion(-0.000538f, 0.012702f, 0.108581f, 0.994006f),
                pCurl),
        ];

        foreach (GloveFingerSpec f in fingers)
        {
            float proxDelta = -0.35f + 1.45f * f.Curl;
            float interDelta = -0.25f + 1.50f * f.Curl;
            float distDelta = -0.22f + 1.20f * f.Curl;

            bones[f.BaseIdx + 0] = MakeBoneQuat(
                isLeft ? f.MetaX : -f.MetaX, f.MetaY, f.MetaZ,
                isLeft ? f.MetaQL : f.MetaQR);
            bones[f.BaseIdx + 1] = MakeBoneQuat(
                boneSign * f.LenMeta, 0f, 0f,
                MulNorm(f.ProxQ, QuatFromAxisZ(proxDelta)));
            bones[f.BaseIdx + 2] = MakeBoneQuat(
                boneSign * f.LenProx, 0f, 0f,
                MulNorm(f.InterQ, QuatFromAxisZ(interDelta)));
            bones[f.BaseIdx + 3] = MakeBoneQuat(
                boneSign * f.LenInter, 0f, 0f,
                MulNorm(f.DistQ, QuatFromAxisZ(distDelta)));
            bones[f.BaseIdx + 4] = MakeBoneQuat(
                boneSign * f.LenDist, 0f, 0f,
                Quaternion.Identity);
        }

        // 26..30: Aux bones in Root space via exact forward kinematics to each finger's distal joint
        BoneTransform wristRoot = bones[1];
        bones[26] = ComposeBone(ComposeBone(ComposeBone(wristRoot, bones[2]), bones[3]), bones[4]);
        for (int fi = 0; fi < 4; fi++)
        {
            int b = 6 + fi * 5;
            BoneTransform cur = ComposeBone(wristRoot, bones[b + 0]);
            cur = ComposeBone(cur, bones[b + 1]);
            cur = ComposeBone(cur, bones[b + 2]);
            cur = ComposeBone(cur, bones[b + 3]);
            bones[27 + fi] = cur;
        }

        return bones;
    }

    private readonly record struct GloveFingerSpec(
        int BaseIdx,
        float MetaX,
        float MetaY,
        float MetaZ,
        Quaternion MetaQL,
        Quaternion MetaQR,
        float LenMeta,
        float LenProx,
        float LenInter,
        float LenDist,
        Quaternion ProxQ,
        Quaternion InterQ,
        Quaternion DistQ,
        float Curl);

    private static Quaternion QuatFromAxisZ(float rad) =>
        new(0f, 0f, MathF.Sin(rad * 0.5f), MathF.Cos(rad * 0.5f));

    private static Quaternion MulNorm(Quaternion a, Quaternion b) =>
        Quaternion.Normalize(Quaternion.Multiply(a, b));

    private static BoneTransform MakeBoneQuat(float x, float y, float z, Quaternion q) =>
        new(new Vector4(x, y, z, 1f), Quaternion.Normalize(q));

    private static BoneTransform ComposeBone(BoneTransform parent, BoneTransform child)
    {
        Vector3 rotated = Vector3.Transform(new Vector3(child.Position.X, child.Position.Y, child.Position.Z), parent.Orientation);
        return MakeBoneQuat(
            parent.Position.X + rotated.X,
            parent.Position.Y + rotated.Y,
            parent.Position.Z + rotated.Z,
            MulNorm(parent.Orientation, child.Orientation));
    }
}
