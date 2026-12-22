using System.Numerics;
using System.Text.Json;
using KLab.Monocle.Core;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class MonocleV84RealDeviceFixesTests
{
    private const float IpdMeters = 0.064f;

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "Monocle.sln")))
            {
                return dir;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new DirectoryNotFoundException("Could not locate Monocle.sln root directory.");
    }

    private static float PointToRayDistance(Vector3 point, Vector3 rayOrigin, Vector3 rayDir)
    {
        Vector3 dir = Vector3.Normalize(rayDir);
        Vector3 offset = point - rayOrigin;
        float proj = Vector3.Dot(offset, dir);
        Vector3 closest = rayOrigin + dir * proj;
        return Vector3.Distance(point, closest);
    }

    [Theory]
    [InlineData(HandSide.Right, 0.50f, 0.50f, 0f, 0f)]
    [InlineData(HandSide.Right, 0.28f, 0.36f, 32f, -12f)]
    [InlineData(HandSide.Left, 0.72f, 0.64f, -48f, 15f)]
    [InlineData(HandSide.Left, 0.22f, 0.75f, 110f, -8f)]
    public void QuickMenu_HandAnchorStaysAtLeast22CmFromBothEyes_AndPointerRayHitsFocusWithin1Mm(
        HandSide activeHand,
        float targetU,
        float targetV,
        float yawDeg,
        float pitchDeg)
    {
        DisplayConfig cfg = DisplayConfig.DefaultWidescreen with { IpdMeters = IpdMeters };
        var ctrl = new MonocleInputController(cfg);
        ctrl.SetDriverConnected(true);
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        ctrl.SetDashboardOrHomeActive(false);
        ctrl.SetActiveHand(activeHand);
        ctrl.SetHmdPose(new Vector3(0.25f, 1.64f, -0.40f), yawDeg, pitchDeg);

        // RPC Pointer mode
        ctrl.SetMode(InteractionMode.Pointer);
        ctrl.SetPointerNormalized(targetU, targetV);
        MonocleSnapshot snap = ctrl.Step(1f / 60f, KeyMoveState.Empty);

        Assert.Equal(InteractionMode.Pointer, ctrl.Mode);

        Pose activeRoot = activeHand == HandSide.Left ? snap.LeftHandPose : snap.RightHandPose;
        Pose pointer = ControllerProfileOffsets.OculusTouch.GetTipWorldPose(activeRoot, activeHand);

        Vector3 leftEye = snap.HmdPose.Position - snap.HmdPose.Right * (IpdMeters * 0.5f);
        Vector3 rightEye = snap.HmdPose.Position + snap.HmdPose.Right * (IpdMeters * 0.5f);

        float rootDistLeft = Vector3.Distance(activeRoot.Position, leftEye);
        float rootDistRight = Vector3.Distance(activeRoot.Position, rightEye);
        float pointerDistLeft = Vector3.Distance(pointer.Position, leftEye);
        float pointerDistRight = Vector3.Distance(pointer.Position, rightEye);

        Assert.True(rootDistLeft >= 0.22f, $"Hand root too close to left eye: {rootDistLeft:F3}m < 0.22m");
        Assert.True(rootDistRight >= 0.22f, $"Hand root too close to right eye: {rootDistRight:F3}m < 0.22m");
        Assert.True(pointerDistLeft >= 0.22f, $"Pointer origin too close to left eye: {pointerDistLeft:F3}m < 0.22m");
        Assert.True(pointerDistRight >= 0.22f, $"Pointer origin too close to right eye: {pointerDistRight:F3}m < 0.22m");

        // Pointer ray must pass through the aimRay focus target with < 1mm error
        Ray3D aimRay = MonocleProjection.UnprojectNormalizedToWorldRay(targetU, targetV, snap.HmdPose, cfg, EyeSide.Left);
        float aimDistance = MonocleInputController.DefaultRpcPointerAimDistanceMeters;
        Vector3 targetPoint = aimRay.PointAt(aimDistance);

        float rayErrorMeters = PointToRayDistance(targetPoint, pointer.Position, pointer.Forward);
        Assert.True(
            rayErrorMeters < 0.001f,
            $"Pointer ray missed aimRay target at {aimDistance:F2}m by {rayErrorMeters * 1000f:F3}mm (>= 1mm)");
    }

    [Fact]
    public void BindingsV10ToV14Migration_MigratesCleanlyToStandardizedV14_AndSeparatesMouseStickFromLeftX()
    {
        const string v10Json = """
            {
              "configVersion": 10,
              "keyBindings": {
                "MoveForward": "I",
                "LeftMenu": "F5",
                "OffHandConfirm": "R"
              }
            }
            """;

        string tempPath = Path.Combine(Path.GetTempPath(), $"monocle-v14-mig-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempPath, v10Json);
            MonocleBindingsConfig migrated = MonocleBindingsConfig.LoadOrCreateDefault(tempPath, isSandbox: false, out _);

            Assert.Equal(MonocleBindingsConfig.CurrentConfigVersion, migrated.ConfigVersion);
            Assert.True(migrated.WasMigratedOnLoad);
            Assert.Equal("R", migrated.GetBinding(MonocleBindingsConfig.ActionMouseStick));
            Assert.Equal("V", migrated.GetBinding(MonocleBindingsConfig.ActionLeftPrimaryX));
            Assert.Equal("W", migrated.GetBinding(MonocleBindingsConfig.ActionMoveForward));
            Assert.Equal("F1", migrated.GetBinding(MonocleBindingsConfig.ActionLeftMenu));

            // Persisted file writes back configVersion 14
            using JsonDocument persisted = JsonDocument.Parse(File.ReadAllText(tempPath));
            Assert.Equal(MonocleBindingsConfig.CurrentConfigVersion, persisted.RootElement.GetProperty("configVersion").GetInt32());
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }

        // Runtime verification: R (MouseStick) never triggers Left X, while V (LeftPrimaryX) precisely triggers Left X
        var ctrl = new MonocleInputController();
        ctrl.SetDriverConnected(true);
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        ctrl.SetActiveHand(HandSide.Right);

        ctrl.SetMouseStickHeld(true);
        MonocleSnapshot stickDown = ctrl.Step(1f / 60f, KeyMoveState.Empty);
        Assert.True(ctrl.IsMouseStickHeld);
        Assert.False(stickDown.LeftInput.PrimaryClick, "R MouseStick must never trigger Left X");

        ctrl.SetMouseStickHeld(false);
        MonocleSnapshot stickUp = ctrl.Step(1f / 60f, KeyMoveState.Empty);
        Assert.False(ctrl.IsMouseStickHeld);
        Assert.False(stickUp.LeftInput.PrimaryClick);

        ctrl.SetHandButton(HandSide.Left, ControllerButton.Primary, true);
        MonocleSnapshot leftXDown = ctrl.Step(1f / 60f, KeyMoveState.Empty);
        Assert.True(leftXDown.LeftInput.PrimaryClick);
        Assert.False(leftXDown.RightInput.PrimaryClick);

        ctrl.SetHandButton(HandSide.Left, ControllerButton.Primary, false);
        MonocleSnapshot leftXUp = ctrl.Step(1f / 60f, KeyMoveState.Empty);
        Assert.False(leftXUp.LeftInput.PrimaryClick);
    }

    [Fact]
    public void SceneCompanionFocused_KeepsCaptureActiveOnFocusTheft_AndRespectsUserF9Release()
    {
        var ctrl = new MonocleInputController();
        ctrl.SetDriverConnected(true);
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        Assert.True(ctrl.IsInputCaptureActive);
        Assert.True(ctrl.IsCursorCaptured);
        Assert.True(ctrl.ShouldHideSystemCursor);

        // SteamVR Scene App (e.g., hlvr.exe) takes Windows foreground focus -> VR capture stays active
        ctrl.SetSceneCompanionFocused(true);
        ctrl.SetWindowFocused(false);

        Assert.False(ctrl.IsWindowFocused);
        Assert.True(ctrl.IsSceneCompanionCaptured);
        Assert.True(ctrl.IsInputCaptureActive);
        Assert.True(ctrl.IsCursorCaptured);
        Assert.True(ctrl.ShouldHideSystemCursor);

        // Mouse look and WASD locomotion remain live while Scene App has focus
        float yawBefore = ctrl.YawDegrees;
        ctrl.ApplyMouseDelta(deltaX: 60f, deltaY: 0f, altHeld: false);
        MonocleSnapshot liveSnap = ctrl.Step(1f / 60f, KeyMoveState.Empty with { Forward = true });
        Assert.NotEqual(yawBefore, ctrl.YawDegrees);
        Assert.True(liveSnap.LeftInput.JoystickY > 0.9f);

        // User explicitly presses F9 (ReleaseCapture) -> releases capture and stops input even while Scene App is foreground
        ctrl.ReleaseCapture();
        Assert.False(ctrl.IsSceneCompanionCaptured);
        Assert.False(ctrl.IsInputCaptureActive);
        Assert.False(ctrl.IsCursorCaptured);
        Assert.False(ctrl.ShouldHideSystemCursor);

        float yawWhileReleased = ctrl.YawDegrees;
        ctrl.ApplyMouseDelta(deltaX: 80f, deltaY: 0f, altHeld: false);
        MonocleSnapshot releasedSnap = ctrl.Step(1f / 60f, KeyMoveState.Empty with { Forward = true });
        Assert.Equal(yawWhileReleased, ctrl.YawDegrees, precision: 4);
        Assert.Equal(0f, releasedSnap.LeftInput.JoystickY, precision: 4);

        // Re-notifying Scene App focus while user-released must NOT steal mouse back
        ctrl.SetSceneCompanionFocused(false);
        ctrl.SetSceneCompanionFocused(true);
        Assert.False(ctrl.IsCursorCaptured);
        Assert.False(ctrl.IsSceneCompanionCaptured);

        // User explicitly recaptures (returns to Monocle / clicks viewport) -> resumes cleanly
        ctrl.SetWindowFocused(true);
        ctrl.CaptureCursor();
        Assert.True(ctrl.IsInputCaptureActive);
        Assert.True(ctrl.IsCursorCaptured);

        // Switching to a regular desktop app (non-Scene PID) politely releases capture
        ctrl.SetSceneCompanionFocused(false);
        ctrl.SetWindowFocused(false);
        Assert.False(ctrl.IsInputCaptureActive);
        Assert.False(ctrl.IsCursorCaptured);
        Assert.False(ctrl.ShouldHideSystemCursor);
    }

    [Theory]
    [InlineData("package")]
    [InlineData("dist/monocle")]
    public void DriverInputProfiles_AlignWithRiftAndOculusTouch_AndEliminateRedundantComponents(string relativeRoot)
    {
        string inputDir = Path.Combine(
            FindRepoRoot(),
            "driver",
            "Monocle.Driver",
            relativeRoot.Replace('/', Path.DirectorySeparatorChar),
            "resources",
            "input");

        string hmdProfilePath = Path.Combine(inputDir, "monocle_hmd_profile.json");
        string hmdLegacyPath = Path.Combine(inputDir, "legacy_bindings_monocle_hmd.json");
        string touchProfilePath = Path.Combine(inputDir, "monocle_touch_profile.json");

        Assert.True(File.Exists(hmdProfilePath));
        Assert.True(File.Exists(hmdLegacyPath));
        Assert.True(File.Exists(touchProfilePath));

        using JsonDocument hmdProfile = JsonDocument.Parse(File.ReadAllText(hmdProfilePath));
        Assert.Equal("rift", hmdProfile.RootElement.GetProperty("controller_type").GetString());
        Assert.Equal("TrackedDeviceClass_HMD", hmdProfile.RootElement.GetProperty("device_class").GetString());
        Assert.False(hmdProfile.RootElement.GetProperty("should_show_binding_errors").GetBoolean());
        JsonElement hmdSources = hmdProfile.RootElement.GetProperty("input_source");
        Assert.True(hmdSources.TryGetProperty("/proximity", out _));
        Assert.True(hmdSources.TryGetProperty("/pose/raw", out _));

        using JsonDocument hmdLegacy = JsonDocument.Parse(File.ReadAllText(hmdLegacyPath));
        Assert.Equal("rift", hmdLegacy.RootElement.GetProperty("controller_type").GetString());

        using JsonDocument touchProfile = JsonDocument.Parse(File.ReadAllText(touchProfilePath));
        Assert.Equal("oculus_touch", touchProfile.RootElement.GetProperty("controller_type").GetString());
        Assert.Equal("TrackedDeviceClass_Controller", touchProfile.RootElement.GetProperty("device_class").GetString());

        JsonElement touchSources = touchProfile.RootElement.GetProperty("input_source");
        // Required standard Oculus Touch components
        Assert.True(touchSources.TryGetProperty("/input/trigger", out JsonElement trigger));
        Assert.True(trigger.GetProperty("click").GetBoolean());
        Assert.True(trigger.GetProperty("value").GetBoolean());
        Assert.True(trigger.GetProperty("touch").GetBoolean());

        Assert.True(touchSources.TryGetProperty("/input/grip", out JsonElement grip));
        Assert.True(grip.GetProperty("click").GetBoolean());
        Assert.True(grip.GetProperty("value").GetBoolean());
        Assert.True(grip.GetProperty("touch").GetBoolean());

        Assert.True(touchSources.TryGetProperty("/input/system", out JsonElement system));
        Assert.Equal("left", system.GetProperty("side").GetString());
        Assert.True(touchSources.TryGetProperty("/input/application_menu", out JsonElement appMenu));
        Assert.Equal("right", appMenu.GetProperty("side").GetString());

        // Redundant non-Oculus-Touch components that caused hlvr 7-action per-device vector overflow must be absent
        Assert.False(touchSources.TryGetProperty("/input/menu", out _), "Redundant /input/menu must not exist in monocle_touch_profile.json");
        Assert.False(touchSources.TryGetProperty("/input/squeeze", out _), "Redundant /input/squeeze must not exist in monocle_touch_profile.json");
    }
}
