using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class HandSkeletonPoseTests
{
    [Theory]
    [InlineData(HandSide.Left, 0f, 0f, 0f)]
    [InlineData(HandSide.Right, 0f, 0f, 0f)]
    [InlineData(HandSide.Left, 1f, 0.5f, 0.6f)]
    [InlineData(HandSide.Right, 0.75f, 1f, 0.8f)]
    public void BuildPose_Produces31ValidNormalizedBones(HandSide hand, float trigger, float grip, float thumb)
    {
        BoneTransform[] bones = HandSkeletonGenerator.BuildPose(hand, trigger, grip, thumb);

        Assert.Equal(HandSkeletonGenerator.BoneCount, bones.Length);
        Assert.Equal(31, bones.Length);

        for (int i = 0; i < bones.Length; i++)
        {
            BoneTransform b = bones[i];
            Assert.True(float.IsFinite(b.Position.X) && float.IsFinite(b.Position.Y) && float.IsFinite(b.Position.Z));
            Assert.Equal(1f, b.Position.W, precision: 5);
            Assert.Equal(1f, b.Orientation.Length(), precision: 4);
        }
    }

    [Fact]
    public void BuildPose_MirrorsLeftAndRightHandsAcrossXAxis()
    {
        BoneTransform[] left = HandSkeletonGenerator.BuildPose(HandSide.Left, 0.4f, 0.6f, 0.3f);
        BoneTransform[] right = HandSkeletonGenerator.BuildPose(HandSide.Right, 0.4f, 0.6f, 0.3f);

        // Index metacarpal (bone 6) and thumb base (bone 2) must be mirrored along X.
        Assert.Equal(-left[2].Position.X, right[2].Position.X, precision: 5);
        Assert.Equal(-left[6].Position.X, right[6].Position.X, precision: 5);
        Assert.Equal(-left[21].Position.X, right[21].Position.X, precision: 5);
    }

    [Fact]
    public void BuildPose_IndexAndGripCurlMonotonicallyWithAnalogValues()
    {
        BoneTransform[] open = HandSkeletonGenerator.BuildPose(HandSide.Right, 0f, 0f, 0f);
        BoneTransform[] half = HandSkeletonGenerator.BuildPose(HandSide.Right, 0.5f, 0.5f, 0.5f);
        BoneTransform[] closed = HandSkeletonGenerator.BuildPose(HandSide.Right, 1f, 1f, 1f);

        // Aux index (27) and aux middle (28) curl inward (less negative Z) as trigger/grip increase.
        Assert.True(open[27].Position.Z < half[27].Position.Z && half[27].Position.Z < closed[27].Position.Z);
        Assert.True(open[28].Position.Z < half[28].Position.Z && half[28].Position.Z < closed[28].Position.Z);
    }
}
