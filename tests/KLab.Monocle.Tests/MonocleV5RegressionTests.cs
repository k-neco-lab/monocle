using System.Numerics;
using System.Text.Json;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonocleV5RegressionTests
{
    [Fact]
    public void EnsureHostChaperoneUniverse_MergesUniverse2WithoutDisturbingExistingUniverse1()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"monocle-chaperone-v5-{Guid.NewGuid():N}");
        string configDir = Path.Combine(tempRoot, "config");
        Directory.CreateDirectory(configDir);
        string pathsFile = Path.Combine(tempRoot, "openvrpaths.vrpath");
        string chaperoneFile = Path.Combine(configDir, "chaperone_info.vrchap");

        try
        {
            string pathsJson = JsonSerializer.Serialize(new
            {
                config = new[] { configDir },
                external_drivers = Array.Empty<string>(),
                version = 1,
            });
            File.WriteAllText(pathsFile, pathsJson);

            const string existingChaperone = """
                {
                  "jsonid": "chaperone_info",
                  "universes": [
                    {
                      "collision_bounds": [],
                      "play_area": [ 3.0, 2.5 ],
                      "standing": {
                        "translation": [ 0.1, 0.2, 0.3 ],
                        "yaw": 0.5
                      },
                      "time": "2026-01-01 00:00:00",
                      "universeID": "1"
                    }
                  ],
                  "version": 5
                }
                """;
            File.WriteAllText(chaperoneFile, existingChaperone);

            bool merged = DriverInstaller.EnsureHostChaperoneUniverse(pathsFile, universeId: "2");
            Assert.True(merged);

            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(chaperoneFile));
            JsonElement universes = doc.RootElement.GetProperty("universes");
            Assert.Equal(2, universes.GetArrayLength());

            bool hasU1 = false;
            bool hasU2 = false;
            foreach (JsonElement u in universes.EnumerateArray())
            {
                string? id = u.GetProperty("universeID").GetString();
                if (id == "1")
                {
                    hasU1 = true;
                    JsonElement playArea = u.GetProperty("play_area");
                    Assert.Equal(3.0, playArea[0].GetDouble(), precision: 4);
                    Assert.Equal(2.5, playArea[1].GetDouble(), precision: 4);
                    Assert.Equal(0.5, u.GetProperty("standing").GetProperty("yaw").GetDouble(), precision: 4);
                }
                else if (id == "2")
                {
                    hasU2 = true;
                    JsonElement playArea = u.GetProperty("play_area");
                    Assert.True(playArea[0].GetDouble() >= 2.0);
                    Assert.True(playArea[1].GetDouble() >= 2.0);
                }
            }

            Assert.True(hasU1, "Existing universeID=1 must be preserved intact.");
            Assert.True(hasU2, "Missing universeID=2 must be added.");

            // Idempotent: calling again succeeds without duplicating universeID=2
            Assert.True(DriverInstaller.EnsureHostChaperoneUniverse(pathsFile, universeId: "2"));
            using JsonDocument docAfter = JsonDocument.Parse(File.ReadAllText(chaperoneFile));
            Assert.Equal(2, docAfter.RootElement.GetProperty("universes").GetArrayLength());
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void BindingsV4ToV5Migration_RemapsF2ToTabAndDropsLegacyToggleFreePointer()
    {
        const string v4Json = """
            {
              "configVersion": 4,
              "keyBindings": {
                "ToggleFreePointer": "Tab",
                "ToggleActiveHand": "F2",
                "MoveForward": "W"
              }
            }
            """;

        MonocleBindingsConfig migrated = MonocleBindingsConfig.FromJson(v4Json);
        Assert.Equal(MonocleBindingsConfig.CurrentConfigVersion, migrated.ConfigVersion);
        Assert.True(migrated.WasMigratedOnLoad);
        Assert.Equal("Tab", migrated.GetBinding(MonocleBindingsConfig.ActionToggleActiveHand));
        Assert.False(migrated.KeyBindings.ContainsKey("ToggleFreePointer"));
        Assert.Equal(34, MonocleBindingsConfig.ActionCatalog.Count);
    }

    [Fact]
    public void TriggerSystemMenuPulse_PulsesLeftHandSystemClickOnly()
    {
        var ctrl = new MonocleInputController();
        MonocleSnapshot before = ctrl.GetSnapshot();
        Assert.False(before.LeftInput.SystemClick);
        Assert.False(before.RightInput.SystemClick);

        ctrl.TriggerSystemMenuPulse(0.15f);
        MonocleSnapshot active = ctrl.GetSnapshot();
        Assert.True(active.LeftInput.SystemClick);
        Assert.False(active.RightInput.SystemClick);

        MonocleSnapshot released = ctrl.Step(0.20f, KeyMoveState.Empty);
        Assert.False(released.LeftInput.SystemClick);
        Assert.False(released.RightInput.SystemClick);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CoaxialZeroParallaxRay_MatchesProjectionAcrossAllTargetDepths(bool dashboardOrHome)
    {
        DisplayConfig cfg = DisplayConfig.DefaultWidescreen;
        var ctrl = new MonocleInputController(cfg);
        ctrl.SetDriverConnected(true);
        ctrl.CaptureCursor();
        ctrl.SetHmdPose(new Vector3(0.25f, 1.65f, -0.5f), yawDegrees: 37f, pitchDegrees: -14f);
        ctrl.SetDashboardOrHomeActive(dashboardOrHome);
        ctrl.SetMode(InteractionMode.Pointer);

        float[] depths = [0.6f, 1.2f, 2.5f, 10.0f];
        (float U, float V)[] samples = [(0.50f, 0.50f), (0.15f, 0.20f), (0.85f, 0.80f)];

        foreach (HandSide hand in new[] { HandSide.Right, HandSide.Left })
        {
            ctrl.SetActiveHand(hand);
            Vector3 localAnchor = hand == HandSide.Left
                ? MonocleInputController.RpcLeftHandPointerOffset
                : MonocleInputController.RpcRightHandPointerOffset;
            foreach (float depth in depths)
            {
                ctrl.SetFocusDistance(depth);
                foreach ((float u, float v) in samples)
                {
                    ctrl.SetPointerNormalized(u, v);
                    MonocleSnapshot snap = ctrl.GetSnapshot();
                    Pose root = hand == HandSide.Left ? snap.LeftHandPose : snap.RightHandPose;
                    Pose laserPose = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(root, hand);

                    Ray3D eyeRay = MonocleProjection.UnprojectNormalizedToWorldRay(u, v, snap.HmdPose, cfg, EyeSide.Left);
                    Vector3 expectedOrigin = snap.HmdPose.Position + Vector3.Transform(localAnchor, snap.HmdPose.Rotation);
                    Assert.True(Vector3.Distance(laserPose.Position, expectedOrigin) < 1e-4f);
                    Assert.True(Vector3.Distance(laserPose.Position, eyeRay.Origin) >= 0.22f);

                    Vector3 targetPoint = eyeRay.PointAt(depth);
                    float dist = Vector3.Distance(laserPose.Position, targetPoint);
                    Vector3 hit = laserPose.Position + laserPose.Forward * dist;
                    ProjectedPoint proj = MonocleProjection.ProjectWorldToNormalized(hit, snap.HmdPose, cfg, EyeSide.Left);
                    Assert.True(proj.IsInFront);
                    Assert.True(MathF.Abs(proj.U - u) < 1e-4f, $"U parallax error at depth={depth}m");
                    Assert.True(MathF.Abs(proj.V - v) < 1e-4f, $"V parallax error at depth={depth}m");
                }
            }
        }
    }

    [Fact]
    public void VrGlove31BoneSkeleton_AndEscRBackspaceStateMachineWorkCorrectly()
    {
        // 1. Verify vr_glove 31-bone neutral wrist rotation, ±X phalanx extension, and +Z flexion
        foreach (HandSide hand in new[] { HandSide.Left, HandSide.Right })
        {
            float expectedSign = hand == HandSide.Left ? 1f : -1f;
            BoneTransform[] relaxed = HandSkeletonGenerator.BuildPose(hand, triggerCurl: 0f, gripCurl: 0f, thumbCurl: 0f);
            BoneTransform[] curled = HandSkeletonGenerator.BuildPose(hand, triggerCurl: 1f, gripCurl: 1f, thumbCurl: 1f);

            Assert.Equal(31, relaxed.Length);
            Assert.Equal(31, curled.Length);

            // Wrist (index 1) maps +Z (vr_glove fingers) onto Oculus Touch handgrip forward (-Z with +5.037 deg pitch)
            Vector3 wristFwd = Vector3.Transform(Vector3.UnitZ, relaxed[1].Orientation);
            Assert.True(wristFwd.Z < -0.99f, $"Wrist forward should point along -Z, got {wristFwd}");

            // Finger phalanges extend along +X (Left) or -X (Right) with zero Y/Z local offset
            int[] phalanxIndices = [3, 4, 5, 7, 8, 9, 10, 12, 13, 14, 15, 17, 18, 19, 20, 22, 23, 24, 25];
            foreach (int idx in phalanxIndices)
            {
                Assert.True(relaxed[idx].Position.X * expectedSign > 0.01f, $"Bone {idx} should extend along {(expectedSign > 0 ? "+X" : "-X")}");
                Assert.Equal(0f, relaxed[idx].Position.Y, precision: 5);
                Assert.Equal(0f, relaxed[idx].Position.Z, precision: 5);
            }

            // Curling index proximal (bone 7) rotates around local +Z relative to relaxed rest pose
            Quaternion relRot = Quaternion.Normalize(Quaternion.Inverse(relaxed[7].Orientation) * curled[7].Orientation);
            float angle = 2f * MathF.Acos(Math.Clamp(MathF.Abs(relRot.W), 0f, 1f));
            Assert.True(angle > 1.0f, $"Expected strong index curl angle, got {angle:F3} rad");
            float sinHalf = MathF.Sqrt(MathF.Max(1e-8f, 1f - relRot.W * relRot.W));
            Vector3 axis = new Vector3(relRot.X, relRot.Y, relRot.Z) / sinHalf;
            if (relRot.W < 0f) axis = -axis;
            Assert.True(MathF.Abs(axis.Z) > 0.99f, $"Expected local +Z flexion axis, got {axis}");
        }

        // 2. Verify generic R-hold 360° mouse stick & independent LMB trigger
        var ctrl = new MonocleInputController();
        ctrl.SetDriverConnected(true);
        ctrl.CaptureCursor();

        ctrl.SetMouseStickHeld(true);
        Assert.True(ctrl.IsMouseStickHeld);
        ctrl.ApplyMouseDelta(deltaX: 80f, deltaY: -60f, altHeld: false);
        ctrl.SetLeftMouseButton(true);
        MonocleSnapshot stickSnap = ctrl.Step(0.05f, KeyMoveState.Empty);
        Assert.True(stickSnap.RightInput.JoystickX > 0.2f);
        Assert.True(stickSnap.RightInput.JoystickY > 0.2f);
        Assert.Equal(1.0f, stickSnap.RightInput.Trigger, precision: 3);

        ctrl.SetLeftMouseButton(false);
        ctrl.SetMouseStickHeld(false);
        MonocleSnapshot releasedSnap = ctrl.Step(0.05f, KeyMoveState.Empty);
        Assert.False(ctrl.IsMouseStickHeld);
        Assert.Equal(0f, releasedSnap.RightInput.JoystickX, precision: 4);
        Assert.Equal(0f, releasedSnap.RightInput.JoystickY, precision: 4);
    }
}
