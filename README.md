<div align="center">
  <img src="assets/icon.png" alt="Monocle" width="76" />
  <h1>Monocle</h1>
  <p><strong>Virtual SteamVR 2.x HMD &amp; Dual Oculus Touch Driver, Desktop Simulator, and Headless JSON-RPC 2.0 Test Harness</strong></p>
  <p>
    <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPL--3.0-blue.svg" alt="License: GPL-3.0" /></a>
    <img src="https://img.shields.io/badge/platform-Windows%20x64-0078D6.svg" alt="Platform: Windows x64" />
    <img src="https://img.shields.io/badge/runtime-.NET%2010%20%2B%20C%2B%2B17-512BD4.svg" alt="Runtime: .NET 10 + C++17" />
    <img src="https://img.shields.io/badge/SteamVR-2.x-1B2838.svg" alt="SteamVR 2.x" />
  </p>
</div>

**Monocle** is a **GPL-3.0**-licensed, zero-application-coupling virtual HMD and dual Oculus Touch skeletal controller suite for **SteamVR 2.x**, built by **K-Lab**.

Run and operate the native SteamVR Dashboard, OpenVR spatial overlays, or full SteamVR 3D applications on Windows without a physical headset—either interactively from a low-latency `16:9` desktop viewport (`SDL3` + `Direct3D 11`) or programmatically in CI via the headless **JSON-RPC 2.0** server and `KLab.Monocle.Testing` SDK.

---

## Highlights (v14)

- **Dual-State View & Aim Interaction**:
  - **View Mode (default)**: 1:1 linear HMD mouse-look in a clean, reticle-free `16:9` viewport with symmetric in-frustum dual-hand anchors `(±0.18, -0.22, -0.38)` and zero-jump `Tab` primary-hand switching (`< 1e-5 m` / `< 1e-4 deg`).
  - **Aim Mode (`LeftAlt` hold / `G` toggle)**: Never locks HMD look or twists the wrist—mouse continues 1:1 HMD Yaw/Pitch, enables the center micro-crosshair, smoothly tucks the active hand below the chin strictly outside the `16:9` `100°` HFOV left-eye frustum (`(-IPD/2, -0.14, -0.12)`), fades wrist attitude to neutral, and aligns `-37.4°` `/pose/tip` coaxially along center gaze (`< 1e-5 m` ray error).
- **Generic OpenVR Modifiers**:
  - **`R` 360° Mouse Thumbstick**: Hold `R` to pause HMD look and map 2D physical mouse motion directly onto the active hand's `[-1, 1]` unit-disk thumbstick (`LMB`/`RMB` stay independent; zeroes immediately on release).
  - **`LeftCtrl` 3-Axis Wrist Rotation**: Hold `LeftCtrl` to route mouse X/Y to active-hand `Yaw`/`Pitch` and mouse wheel to `Roll`. Angles persist when `Ctrl` is released, reset immediately on `Ctrl + Middle Mouse` (without triggering Stick Click), smoothly auto-return on `Grip` release, and clear on Aim Mode entry or `End` reset.
- **34 Conflict-Free Bindings, Live Mini Controller Overlay & Minimalist HUD**:
  - Standardized `ConfigVersion 14` keymap with automatic conflict-swapping rebinding (`%APPDATA%\Monocle\bindings.json`).
  - Press `F5` to toggle the bottom-right real-time dual Oculus Touch mini controller overlay (360° thumbstick vectors, `R` mouse-stick glow ring, live face/menu buttons, analog `Trigger`/`Grip` bars, `F` trigger-touch rim, primary-hand glow, and wrist-rotation badge), paired with a jitter-free single-line top-left HUD bar.
- **New-Eye-Frame-Driven Low-Latency Presentation (`ViewportFramePacer`)**:
  - Defaults to `Vsync=false` (`Present(0, AllowTearing)`, up to `360 Hz` hard cap) driven by newly arrived SteamVR compositor eye frames—skipping redundant GPU presents when idle (with `60 Hz` interactive UI refresh, `0.25 s` keepalive, Standby `<= 120 Hz`, and occluded/minimized render skipping while preserving `60–144 Hz` VR input/SHM pumping).
- **`WH_MOUSE_LL` Physical Mouse Isolation**:
  - `Win32PhysicalMouseHook` (`WH_MOUSE_LL`) + `Win32RawInputBridge` (`RIDEV_INPUTSINK`) swallow physical hardware mouse events during VR capture while passing through software-injected mouse events (`LLMHF_INJECTED` / `LLMHF_LOWER_IL_INJECTED`) unclipped—eliminating `ClipCursor` conflicts with VR desktop overlays and enforcing a `500 ms` fail-open watchdog.
- **Non-Destructive Host Protection & Isolated Sandbox (`VR_PATHREG_OVERRIDE`)**:
  - Native driver activation is gated on the `Local\MonocleHostRunning` kernel event (`VRInitError_Init_HmdNotFound` when Monocle is not running, leaving physical-headset SteamVR sessions unaffected).
  - Non-destructive `steamvr.vrsettings` tutorial suppression (`haveStartedTutorialForNativeChaperoneDriver` / `requestedDashboardTutorialForHands`) and fully isolated `--sandbox` mode (`VR_PATHREG_OVERRIDE` with temporary `openvrpaths.vrpath`, `steamvr.vrsettings`, and `chaperone_info.vrchap`).
- **Headless JSON-RPC 2.0 Automation & `.mtrace.jsonl` Replay**:
  - Drive 6DoF poses, coaxial world/UV aiming, controller inputs, haptics, WIC PNG offscreen frame capture, and deterministic trace recording/replay over a local Windows named pipe (`\\.\pipe\monocle-rpc`).
- **Built-in GitHub Releases Auto-Updater**:
  - Checks `https://api.github.com/repos/k-neco-lab/monocle/releases/latest` in the background (non-blocking, toggleable via Settings → Updates, overridable via `MONOCLE_UPDATE_MANIFEST_URL`), enforces strict SemVer 2.0 comparison, mandatory `SHA256SUMS.txt` verification, zip-slip protection, `driver_monocle.dll` lock detection (prompting to close SteamVR instead of half-writing), and preserves `%APPDATA%\Monocle\bindings.json` across upgrades.

---

## Architecture

```text
+-----------------------------------------------------------------------------+
|  KLab.Monocle.App (Windows x64, SDL3 + D3D11 DXGI AllowTearing + Direct2D)  |
|  - 16:9 full-bleed viewport (new-eye-frame-driven pacer) or --headless host |
|  - v14 View/Aim dual-state, R mouse-stick, LeftCtrl wrist rotate, F5 overlay|
|  - WH_MOUSE_LL physical mouse isolation + RIDEV_INPUTSINK Raw Input filter  |
|  - Built-in JSON-RPC 2.0 server (\\.\pipe\monocle-rpc) & CLI client (`rpc`) |
+------------------------------+---------------------------+------------------+
                               |                           |
   Local\MonocleDriverState    | (64-byte seqlock SHM:     | Shared D3D11
   Local\MonocleHostRunning    |  poses, inputs, haptics,  | Backbuffer
   (kernel activation gate)    |  skeletons, heartbeats)   | (DXGI KeyedMutex)
                               v                           ^
+-----------------------------------------------------------------------------+
|  driver_monocle.dll (Native SteamVR 2.x C++17 Driver, MSVC x64 ABI)         |
|  - monocle_hmd: 1920x1080 16:9 frustum, 100 deg HFOV, 144 Hz, proximity wake|
|  - monocle_controller_left / right: Oculus Touch profile + 31-bone skeletons|
|  - Coaxial -37.4 deg /pose/tip & -39.4 deg /pose/openxr_aim calibration     |
+-----------------------------------------------------------------------------+
                               |
                               v
                    SteamVR 2.x (vrserver / vrcompositor)
```

---

## Default Controls (v14 — 34 Actions)

All 34 actions are conflict-free by default and can be rebound in-app via the Settings panel (`Esc`) with automatic conflict swapping. Configuration is saved to `%APPDATA%\Monocle\bindings.json` (or kept strictly in memory under `--sandbox`).

### Locomotion & Dual Thumbsticks

| Default Key | Action ID | Function |
| --- | --- | --- |
| `W` / `S` / `A` / `D` | `MoveForward` / `MoveBack` / `MoveLeft` / `MoveRight` | Left thumbstick / horizontal locomotion |
| `LeftShift` | `LeftStickClick` | Left thumbstick click (sprint, etc.) |
| `Up` / `Down` / `Left` / `Right` | `TurnUp` / `TurnDown` / `TurnLeft` / `TurnRight` | Right thumbstick 4-way input |
| `R` (Hold) | `MouseStick` | Pause HMD look and drive active hand's 360° thumbstick with mouse |

### View & Aim

| Default Key | Action ID | Function |
| --- | --- | --- |
| `LeftAlt` (Hold) | `AimHold` | Hold Aim Mode (center reticle, chin-tucked coaxial `/pose/tip`, free HMD look) |
| `G` | `AimToggle` | Toggle persistent Aim Mode |
| `LeftCtrl` (Hold) | `WristRotate` | 3-axis active-hand wrist rotation (mouse X/Y = Yaw/Pitch, wheel = Roll; `Ctrl + MMB` resets) |
| `Tab` | `ToggleActiveHand` | Switch primary hand (zero-jump pose continuity) |
| `End` | `ResetPose` | Reset HMD height, wrist attitude, and controller poses |

### Dual Controller Interaction & Symmetric Face Buttons

| Default Key | Action ID | Function |
| --- | --- | --- |
| `MouseLeft` | `Trigger` | Active hand Trigger (analog + click) |
| `MouseRight` | `GripActive` | Active hand Grip (analog + click; releasing smoothly auto-returns wrist attitude) |
| `MouseMiddle` | `StickClick` | Active hand Thumbstick Click (or wrist reset when held with `LeftCtrl`) |
| `F` | `TriggerTouch` | Active hand Trigger Touch |
| `Space` | `RightPrimaryA` | Right primary button (`A`) / stand up from crouch or prone |
| `E` | `RightSecondaryB` | Right secondary button (`B`) |
| `V` | `LeftPrimaryX` | Left primary button (`X`) |
| `Q` | `LeftSecondaryY` | Left secondary button (`Y`) |
| `F1` | `LeftMenu` | Left System / Menu button |
| `F2` | `RightMenu` | Right Application Menu button |

### Physical HMD Height

| Default Key | Action ID | Function |
| --- | --- | --- |
| `C` | `ToggleCrouch` | Crouch height (short-tap toggle, long-hold rebound) |
| `Z` | `ToggleProne` | Prone height (short-tap toggle, long-hold rebound) |
| `PageUp` / `PageDown` | `MoveUp` / `MoveDown` | Continuous physical HMD height raise / lower |

### System & Overlays

| Default Key | Action ID | Function |
| --- | --- | --- |
| `Escape` | `TogglePauseMenu` | Open / close Monocle Settings & Keybindings panel |
| `F9` | `ReleaseMouseCapture` | Release / re-capture mouse cursor |
| `F5` | `ToggleControllerOverlay` | Toggle bottom-right live mini dual-controller overlay |
| `F3` | `CycleGamepadStickMode` | Cycle physical gamepad left-stick mode (locomotion vs. direct thumbstick) |
| `F4` | `ToggleHandSway` | Toggle natural idle hand-drop & breathing sway |

**SDL3 Gamepad**: Hot-pluggable standard gamepad support with configurable deadzone (`F3` switches left-stick mapping between HMD locomotion and direct controller thumbstick; right stick turns HMD; `RT`/`LT` map to right/left Trigger; `RB`/`LB` map to right/left Grip; face buttons map to `A`/`B`/`X`/`Y`).

---

## Headless E2E Automation (`KLab.Monocle.Testing`)

Reference `KLab.Monocle.Testing` in xUnit, NUnit, or MSTest suites to launch an isolated `--sandbox --headless` SteamVR session and control VR applications over JSON-RPC 2.0:

```csharp
using System.Numerics;
using KLab.Monocle.Core;
using KLab.Monocle.Testing;

await using var fixture = await MonocleSandboxFixture.LaunchExternalHostAsync(
    hostExecutablePath: "Monocle.exe",
    driverDirectory: Path.Combine("driver", "monocle"));

await fixture.Client.PingAsync();
await fixture.Client.AimWorldAsync(new Vector3(-0.35f, 1.48f, -2.65f), HandSide.Right);
await fixture.Client.ClickAsync("trigger", HandSide.Right);
await fixture.Client.StepAsync(frames: 30);
await fixture.Client.CapturePngAsync(outputPath: "verify.png", includeBase64: false);
```

- `MonocleSandboxFixture.LaunchExternalHostAsync(...)` automatically provisions an isolated `VR_PATHREG_OVERRIDE` sandbox (`gpuSpeedRenderTargetScale = 1.0`, native `1920x1080`, pre-seeded room-scale chaperone) and tears down all sandbox-spawned SteamVR processes on disposal without touching host SteamVR settings.
- For fast, cross-platform unit/protocol tests without launching Windows processes, use `MonocleSandboxFixture.CreateInProcess(driverDirectory)` backed by in-memory shared memory and anonymous pipes.

---

## CLI Reference

```bash
# Windowed desktop simulator (default: VSync OFF, new-eye-frame-driven low latency)
Monocle.exe [--sandbox] [--sandbox-dir <path>] [--vsync on|off] [--no-vsync] \
            [--max-fps <0..2000>] [--hz <30..360>] \
            [--width <px>] [--height <px>] [--render-width <px>] [--render-height <px>] \
            [--hfov <60..130>] [--bindings <path>] [--rpc-pipe <name>] [--shm <name>] \
            [--driver-dir <path>] [--steamvr-path <path>]

# Headless automation / CI host (no SDL3 window)
Monocle.exe --headless --sandbox [--sandbox-dir <path>] [--rpc-pipe <name>] [--hz 144]

# Offscreen UI verification export (windowless Direct2D PNG suite)
Monocle.exe --verify-ui <output-dir>

# SteamVR driver registration management (outputs structured JSON)
Monocle.exe driver status [--driver-dir <path>] [--steamvr-path <path>]
Monocle.exe driver install [--driver-dir <path>] [--steamvr-path <path>]
Monocle.exe driver uninstall [--driver-dir <path>] [--steamvr-path <path>]

# JSON-RPC 2.0 CLI client (outputs pretty-printed JSON)
Monocle.exe rpc ping [--rpc-pipe <name>] [--timeout-ms <ms>]
Monocle.exe rpc state
Monocle.exe rpc wait-frames --count 30 --timeout-ms 5000
Monocle.exe rpc step --frames 30 --dt 0.011111
Monocle.exe rpc set-mode --mode fps --hand right
Monocle.exe rpc set-hmd --x 0 --y 1.65 --z 0 --yaw 0 --pitch 0 --roll 0
Monocle.exe rpc set-hand --hand right --x 0.18 --y 1.43 --z -0.38
Monocle.exe rpc aim-uv --u 0.5 --v 0.5 --focus 2.0 --hand right
Monocle.exe rpc aim-world --x -0.35 --y 1.48 --z -2.65 --hand right
Monocle.exe rpc set-input --hand right --trigger 1.0 --grip 0.0 --joy-y 0.5
Monocle.exe rpc click --button trigger --hand right
Monocle.exe rpc drag --from-u 0.4 --from-v 0.5 --to-u 0.6 --to-v 0.5 --steps 10
Monocle.exe rpc scroll --notches 2 --hand right
Monocle.exe rpc haptics --after 0
Monocle.exe rpc wait-haptic --after 0 --min-amplitude 0.1 --timeout-ms 3000
Monocle.exe rpc capture --out C:/temp/frame.png
Monocle.exe rpc record-start --path C:/temp/session.mtrace.jsonl
Monocle.exe rpc record-stop
Monocle.exe rpc replay --path C:/temp/session.mtrace.jsonl
Monocle.exe rpc reset
Monocle.exe rpc shutdown
```

---

## JSON-RPC 2.0 Protocol

Monocle exposes a newline-delimited **JSON-RPC 2.0** server (`monocle-rpc/0.1`) over a local Windows named pipe (`\\.\pipe\monocle-rpc` by default, configurable via `--rpc-pipe` or `MONOCLE_RPC_PIPE`):

| Method | Purpose |
| --- | --- |
| `monocle.ping` | Health check, protocol version (`monocle-rpc/0.1`), and monotonic timestamp |
| `monocle.getState` | Full snapshot: mode, active hand, HMD/hand/tip 6DoF poses, Aim/Stick/Wrist flags, frame index, telemetry, and `vrPathregOverride` |
| `monocle.step` | Advance simulation deterministically by `frames` × `dt` with optional keyboard/gamepad inputs |
| `monocle.waitFrames` | Block until `count` compositor frames have been presented (or `timeoutMs` expires) |
| `monocle.setMode` | Set interaction mode (`fps` / `pointer`) and optional `activeHand` |
| `monocle.setHmdPose` | Set HMD position `[x, y, z]` and Euler angles (`yawDegrees`, `pitchDegrees`, `rollDegrees`) |
| `monocle.setHandPose` | Set explicit hand pose override (`position`, `rotation`, `connected`) or `clear: true` |
| `monocle.aimUv` | Aim active hand ray through normalized viewport `(u, v)` at optional `focusDistanceMeters` |
| `monocle.aimWorld` | Aim active hand ray at 3D world point `[x, y, z]` with `-37.4°` tip-pose compensation (`< 1e-5 m` error) |
| `monocle.setInput` | Set analog (`trigger`, `grip`, `joystickX/Y`), button/touch flags, and optional 5-finger `fingerCurls` |
| `monocle.click` | Press, release, or pulse `trigger`, `grip`, `a`, `b`, `x`, `y`, `system`, `menu`, or `thumbstick` |
| `monocle.drag` | Interpolated UV drag gesture with button hold across `steps` |
| `monocle.scroll` | Inject thumbstick scroll notches or `ctrlHeld` focus-distance delta |
| `monocle.getHaptics` / `monocle.waitHaptic` | Poll or await haptic vibration pulses emitted by VR applications |
| `monocle.capturePng` | Capture the composited `16:9` D3D11 frame to a PNG file via WIC and/or base64 payload |
| `monocle.recordStart` / `monocle.recordStop` | Record deterministic RPC actions to a `.mtrace.jsonl` trace file |
| `monocle.replay` | Deterministically replay a `.mtrace.jsonl` trace from file or inline JSONL |
| `monocle.reset` / `monocle.shutdown` | Reset simulation state to standing defaults or gracefully shut down the host |

---

## Requirements & Building from Source

### Prerequisites

- **Runtime (Windows)**: Windows 10 (19041+) / Windows 11 x64, Direct3D 11 GPU, SteamVR 2.x, and [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (unless publishing `--self-contained true`).
- **Managed Build & Tests (Windows / macOS / Linux)**: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
- **Native Driver Cross-Compilation (macOS / Linux)**: [Zig](https://ziglang.org/) (`zig c++`) and optional `llvm-objdump` for PE export and MSVC x64 `sret` ABI verification.

### 1. Build Native OpenVR Driver (`driver_monocle.dll`)

```bash
./driver/Monocle.Driver/build.sh
```

Cross-compiles `driver_monocle.dll` with `zig c++ -target x86_64-windows-gnu`, stages `driver/Monocle.Driver/dist/monocle/` (manifest, input profiles, default settings, chaperone preset), and verifies the `HmdDriverFactory` PE export plus MSVC x64 `sret` disassembly.

### 2. Build & Run Unit Tests

```bash
dotnet build Monocle.sln -c Release
dotnet test Monocle.sln -c Release
```

### 3. Package Windows x64 Release Bundle

```bash
./scripts/package-release.sh
```

Runs `dotnet test`, publishes a single-file Windows x64 bundle, packages `monocle-win-x64.zip` (`Monocle.exe`, `SDL3.dll`, `openvr_api.dll`, `driver/monocle/`, `LICENSE`, `THIRD_PARTY_NOTICES.md`) alongside `KLab.Monocle.Testing.<version>.nupkg`, and generates `SHA256SUMS.txt`.

---

## Repository Structure

```text
monocle/
├── assets/                          # Official K-Lab Monocle icon assets (PNG, SVG, ICO)
├── driver/Monocle.Driver/           # Native SteamVR 2.x C++17 driver, OpenVR headers, input profiles, build.sh
├── scripts/                         # Release packaging script (package-release.sh)
├── src/
│   ├── KLab.Monocle.Core/           # Cross-platform projection, v14 input state machine, SHM, pacer, updater, sandbox, RPC server
│   ├── KLab.Monocle.Testing/        # Strongly-typed MonocleTestClient & MonocleSandboxFixture SDK
│   └── KLab.Monocle.App/            # Windows x64 SDL3 + D3D11/Direct2D desktop host, hooks, UI & RPC CLI
├── tests/KLab.Monocle.Tests/        # Comprehensive xUnit test suite
├── vendor/openvr/                   # Valve OpenVR SDK C# bindings, openvr_api.dll & BSD-3-Clause license
├── Directory.Build.props            # Shared version, GPL-3.0 metadata & NuGet packaging properties
├── FEATURE_MAP.md                   # Detailed architecture & component index
└── Monocle.sln
```

---

## Documentation & Governance

- [Feature Map](FEATURE_MAP.md) — Detailed module-by-module architecture index
- [Changelog](CHANGELOG.md) — Release history and milestones
- [Contributing](CONTRIBUTING.md) — Development workflow, build checks, and pull request guidelines
- [Security Policy](SECURITY.md) — Vulnerability disclosure and privacy boundaries
- [Third-Party Notices](THIRD_PARTY_NOTICES.md) — Licenses and attributions for bundled & referenced libraries

## License

GNU General Public License v3.0 (GPL-3.0) — Copyright (c) 2026 K-Lab. See [LICENSE](LICENSE).

Third-party libraries and redistributables (including Valve OpenVR SDK, SDL3 / SDL3-CS, Vortice.Windows, and SharpGen.Runtime) are governed by their respective licenses; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
