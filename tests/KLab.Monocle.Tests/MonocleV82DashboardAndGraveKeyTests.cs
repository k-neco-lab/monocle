using System.Numerics;
using System.Text.Json;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonocleV82DashboardAndGraveKeyTests
{
    private const float IpdMeters = 0.064f;

    [Theory]
    [InlineData(false, false, HandSide.Right)]
    [InlineData(false, true, HandSide.Right)]
    [InlineData(true, true, HandSide.Right)]
    [InlineData(true, false, HandSide.Right)]
    [InlineData(false, false, HandSide.Left)]
    [InlineData(true, true, HandSide.Left)]
    [InlineData(true, false, HandSide.Left)]
    public void PointerPoseSolver_UsesUnifiedTip374AcrossAllScenesAndDashboardStates(
        bool isVrChatSceneActive,
        bool isDashboardVisible,
        HandSide activeHand)
    {
        DisplayConfig cfg = DisplayConfig.DefaultWidescreen with { IpdMeters = IpdMeters };
        var ctrl = new MonocleInputController(cfg);
        ctrl.SetDriverConnected(true);
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        ctrl.SetActiveHand(activeHand);
        ctrl.SetHmdPose(new Vector3(0.15f, 1.65f, -0.30f), yawDegrees: 18f, pitchDegrees: -7f);
        ctrl.SetFocusDistance(float.PositiveInfinity);

        _ = isVrChatSceneActive;
        ctrl.SetDashboardOrHomeActive(isDashboardVisible);

        // 1. View Mode always aligns unified -37.4 deg /pose/tip
        MonocleSnapshot lookSnap = ctrl.Step(1f / 90f, KeyMoveState.Empty);
        Pose lookRoot = activeHand == HandSide.Left ? lookSnap.LeftHandPose : lookSnap.RightHandPose;
        Pose lookTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(lookRoot, activeHand);
        float lookTipDot = Vector3.Dot(Vector3.Normalize(lookTip.Forward), Vector3.Normalize(lookSnap.HmdPose.Forward));
        Assert.True(lookTipDot > 0.99999f, $"Expected unified /pose/tip -37.4 deg aligned in View Mode, got dot={lookTipDot:F6}");

        // 2. RPC Pointer Mode also aligns unified -37.4 deg /pose/tip
        ctrl.SetMode(InteractionMode.Pointer);
        ctrl.SetPointerNormalized(0.65f, 0.35f);
        MonocleSnapshot ptrSnap = ctrl.Step(1f / 90f, KeyMoveState.Empty);
        Pose ptrRoot = activeHand == HandSide.Left ? ptrSnap.LeftHandPose : ptrSnap.RightHandPose;
        Pose ptrTip = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(ptrRoot, activeHand);
        Ray3D eyeRay = MonocleProjection.UnprojectNormalizedToWorldRay(ptrSnap.CursorU, ptrSnap.CursorV, ptrSnap.HmdPose, cfg, EyeSide.Left);
        Vector3 localAnchor = activeHand == HandSide.Left
            ? MonocleInputController.RpcLeftHandPointerOffset
            : MonocleInputController.RpcRightHandPointerOffset;
        Vector3 expectedHandOrigin = ptrSnap.HmdPose.Position + Vector3.Transform(localAnchor, ptrSnap.HmdPose.Rotation);
        Vector3 expectedTarget = eyeRay.PointAt(MonocleInputController.DefaultRpcPointerAimDistanceMeters);
        Vector3 expectedAimDir = Vector3.Normalize(expectedTarget - expectedHandOrigin);

        float ptrTipDot = Vector3.Dot(Vector3.Normalize(ptrTip.Forward), expectedAimDir);
        Assert.True(ptrTipDot > 0.99999f, $"Expected unified converged /pose/tip -37.4 deg in Pointer Mode, got dot={ptrTipDot:F6}");
    }

    [Fact]
    public void BindingsV8ToV12Migration_ResetsLegacyBindingsToV12DefaultsAndPreservesCustomV12Bindings()
    {
        const string v8DefaultF10Json = """
            {
              "configVersion": 8,
              "mouseSensitivityDegreesPerPixel": 0.21,
              "keyBindings": {
                "TogglePauseMenu": "F10",
                "MoveForward": "I",
                "ToggleHud": "F2"
              }
            }
            """;

        string tempPath = Path.Combine(Path.GetTempPath(), $"monocle-v12-mig-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempPath, v8DefaultF10Json);
            MonocleBindingsConfig migrated = MonocleBindingsConfig.LoadOrCreateDefault(tempPath, isSandbox: false, out _);

            Assert.Equal(MonocleBindingsConfig.CurrentConfigVersion, migrated.ConfigVersion);
            Assert.True(migrated.WasMigratedOnLoad);
            Assert.Equal("Escape", migrated.GetBinding(MonocleBindingsConfig.ActionTogglePauseMenu));
            Assert.Equal("Esc", MonocleBindingsConfig.FormatTokenDisplayLabel(migrated.GetBinding(MonocleBindingsConfig.ActionTogglePauseMenu)));
            Assert.Equal("W", migrated.GetBinding(MonocleBindingsConfig.ActionMoveForward));
            Assert.Equal("F1", migrated.GetBinding(MonocleBindingsConfig.ActionLeftMenu));
            Assert.Equal("F2", migrated.GetBinding(MonocleBindingsConfig.ActionRightMenu));
            Assert.Equal(0.21f, migrated.MouseSensitivityDegreesPerPixel, 4);

            string savedJson = File.ReadAllText(tempPath);
            Assert.Contains($"\"configVersion\": {MonocleBindingsConfig.CurrentConfigVersion}", savedJson);
            Assert.Contains("\"TogglePauseMenu\": \"Escape\"", savedJson);
            Assert.Contains("\"MoveForward\": \"W\"", savedJson);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }

        // Legacy v12 config migrates to v14 defaults and drops retired ToggleHandMode
        const string v12LegacyJson = """
            {
              "configVersion": 12,
              "keyBindings": {
                "TogglePauseMenu": "F12",
                "ToggleHandSway": "Grave",
                "ToggleHandMode": "LeftShift"
              }
            }
            """;
        MonocleBindingsConfig migratedV12 = MonocleBindingsConfig.FromJson(v12LegacyJson);
        Assert.Equal(MonocleBindingsConfig.CurrentConfigVersion, migratedV12.ConfigVersion);
        Assert.True(migratedV12.WasMigratedOnLoad);
        Assert.False(migratedV12.KeyBindings.ContainsKey("ToggleHandMode"));
        Assert.Equal("Escape", migratedV12.GetBinding(MonocleBindingsConfig.ActionTogglePauseMenu));

        // Custom v14 bindings round-trip without re-triggering migration
        migratedV12.SetKeyBinding(MonocleBindingsConfig.ActionTogglePauseMenu, "F12");
        migratedV12.SetKeyBinding(MonocleBindingsConfig.ActionToggleHandSway, "Grave");
        MonocleBindingsConfig v14RoundTrip = MonocleBindingsConfig.FromJson(migratedV12.ToJson());
        Assert.False(v14RoundTrip.WasMigratedOnLoad);
        Assert.Equal("F12", v14RoundTrip.GetBinding(MonocleBindingsConfig.ActionTogglePauseMenu));
        Assert.Equal("Grave", v14RoundTrip.GetBinding(MonocleBindingsConfig.ActionToggleHandSway));

        // Grave normalization aliases
        Assert.Equal("Grave", MonocleBindingsConfig.NormalizeBindingToken("`"));
        Assert.Equal("Grave", MonocleBindingsConfig.NormalizeBindingToken("tilde"));
        Assert.Equal("Grave", MonocleBindingsConfig.NormalizeBindingToken("VK_OEM_3"));
    }

    [Fact]
    public void SteamVrTutorialSettings_LosslesslyPatchesMissingOrFalseKeysAndSkipsWhenAlreadySet()
    {
        const string existingJson = """
            {
              "steamvr": {
                "activateMultipleDrivers": true,
                "haveStartedTutorialForNativeChaperoneDriver": false
              },
              "userinterface": {
                "StatusAlwaysOnTop": false
              }
            }
            """;

        string tempDir = Path.Combine(Path.GetTempPath(), $"monocle-vrsettings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string settingsPath = Path.Combine(tempDir, "steamvr.vrsettings");

        try
        {
            File.WriteAllText(settingsPath, existingJson);

            bool updated = SteamVrTutorialSettings.EnsureSuppressedOnDisk(settingsPath);
            Assert.True(updated);

            using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(settingsPath)))
            {
                JsonElement root = doc.RootElement;
                Assert.True(root.GetProperty("steamvr").GetProperty("activateMultipleDrivers").GetBoolean());
                Assert.True(root.GetProperty("steamvr").GetProperty("haveStartedTutorialForNativeChaperoneDriver").GetBoolean());
                Assert.True(root.GetProperty("driver_vrlink").GetProperty("requestedDashboardTutorialForHands").GetBoolean());
                Assert.False(root.GetProperty("userinterface").GetProperty("StatusAlwaysOnTop").GetBoolean());
            }

            // Second pass is a no-op when both keys are already true
            bool updatedAgain = SteamVrTutorialSettings.EnsureSuppressedOnDisk(settingsPath);
            Assert.False(updatedAgain);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
