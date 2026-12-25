# Changelog

All notable changes to **Monocle** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

---

## [0.13.0] - 2026-12-25

### Added
- **7 Generic Performance & Visual Diagnostic Primitives (`MNC-01` .. `MNC-07`)** across `KLab.Monocle.Core` and `KLab.Monocle.Testing` (100% application-agnostic, zero external dependencies, cross-platform testable with safe Windows-only D3D11/Win32 guards; see [docs/PERF_AND_DIAGNOSTIC_PRIMITIVES.md](docs/PERF_AND_DIAGNOSTIC_PRIMITIVES.md)):
  - **MNC-01 `FrameBudgetProfiler`** (`KLab.Monocle.Core`): VR refresh-rate-budget-aware frame-time distribution (`P50`/`P95`/`P99`/`P99.9`/`Max`, slowest 1% & 0.1% means), budget-capped Mean / 1% Low / 0.1% Low FPS, and 1×/2× over-budget violation counters.
  - **MNC-02 `GcFrameCorrelator`** (`KLab.Monocle.Testing`): Per-frame `GC.CollectionCount(0/1/2)` and `GC.GetTotalAllocatedBytes(precise: true)` correlation splitting frames into GC-hit vs. clean populations with `B/frame`, `MB/s`, and GC pause amplification.
  - **MNC-03 `SummonSpikeProbe` & `TransitionWindowProbe`** (`KLab.Monocle.Testing`): Scenario-driven sync/async window probes separating cold/warm state-transition first-frame spikes from N-frame settling windows and measuring animation-window frame latency, GC allocations, and per-frame texture resubmits.
  - **MNC-04 `DynamicCalibrationPattern` + `FullFrameAuditor`** (`KLab.Monocle.Testing`): High-refresh deterministic calibration canvas (4 corner markers, 4 borders, Screen ID anti-cross-bleed band, triple-synchronized 12-bit sequence barcodes, moving sweep slots, incremental dirty-rect updates) and stateful pixel-level auditor catching tearing, ghosting, cross-bleed, flicker-back, black flicker, flips, crops, and resize corruption across BGRA8/RGBA8 buffers or mapped GPU pointers.
  - **MNC-05 `D3D11GpuTimestampProfiler`** (`KLab.Monocle.Testing`): Generic D3D11 GPU Timestamp Query (`Timestamp` + `TimestampDisjoint`) profiler with ring-buffered asynchronous query slots, automatic disjoint clock detection/retry, per-pass percentile aggregation, zero-dependency Windows COM vtable backend (`CreateForNativeD3D11`), and cross-platform `IGpuTimestampBackend`.
  - **MNC-06 `ProcessHealthMonitor` + `SpatialMetricsAudit`** (`KLab.Monocle.Testing`): Cross-process working-set, private-memory, OS/GDI/USER handle (`GetGuiResources` on Windows), GC, active-resource, and configurable log-rule leak/monotonic soak-trend monitor paired with a 3D VR surface ergonomics, coplanar overlap, BGRA8 luminance/contrast, and 6DoF pose-drift auditor.
  - **MNC-07 `IsolatedAbBenchRunner`** (`KLab.Monocle.Testing`): Same-machine Red/Green A/B isolated benchmark runner supporting dual build directories or temporary `git worktree` provisioning with guaranteed `try/finally` teardown, protected-path guardrails, Windows `quser` interactive-idle parsing, interleaved rounds, median delta computation, and JSON/Markdown report generation.
- **Cross-Platform & Windows Verification Baseline**: Added dedicated xUnit suites (`FrameBudgetProfilerTests`, `GcFrameCorrelatorAndProbesTests`, `DynamicCalibrationAndGpuTimestampTests`, `ProcessHealthSpatialAndAbBenchTests`) verified cleanly across macOS and Windows x64.

---

## [0.12.0] - 2026-12-24

### Added
- **First-Class Graphical VR Test Bench (`--mode test`)**:
  - Compact `960x540` non-focus-grabbing windowed Test Bench (`Monocle [Test Bench]`) with zero `WH_MOUSE_LL` or Raw Input mouse capture, docked right-hand panel with **Controls** (6DoF hand X/Y/Z, 3-axis wrist Yaw/Pitch/Roll, wrist-watch / reset presets, analog Trigger/Grip, and all 6 capacitive touch switches including `ThumbRest`) and **Stress** (real-time GPU/VRAM/CPU/frame-drop/delay controls and live FPS / P95 / drop-ratio / GPU-time readouts) tabs, plus runtime switching to Experience Mode.
- **Configurable Virtual HMD Display Modes**:
  - Override default `1920x1080 @ 144 Hz` via `--display-width <640..7680>`, `--display-height <480..4320>`, and `--hz <45..240>`, propagated consistently through `ShmHeader`, `steamvr.vrsettings`, environment variables, and `driver_monocle.dll` (`GetRecommendedRenderTargetSize`, `GetWindowBounds`, `Prop_DisplayFrequency_Float`).
- **Generic VR Performance Simulation & Frame Timing Telemetry**:
  - Application-agnostic `D3D11SyntheticGpuLoad` (closed-loop `ID3D11Query` timestamp calibration), 64 MiB chunk `D3D11VramReserver` with safe `E_OUTOFMEMORY` clamping, core-safe `CpuContentionWorker` (reserving >= 1 logical core), deterministic `FrameDropScheduler`, and 600-frame ring-buffer `PerfTelemetryAccumulator` (P50/P95/P99/Max frame intervals, over-budget/over-2x-budget counts, GPU timing, drop/reprojection ratio, and host process memory/handles). Zero overhead when inactive and fully released on `monocle.reset` or exit.
  - New JSON-RPC 2.0 methods `monocle.setPerfProfile` and `monocle.getPerfTelemetry`, CLI subcommands `rpc set-perf` and `rpc perf-telemetry`, and strongly-typed `KLab.Monocle.Testing` client helpers.
- **Automated Verification Primitives**:
  - Multi-frame `monocle.captureBurst` (luma/black-frame detection, inter-frame MAD spike analysis, and ROI perimeter alpha metrics), deterministic `monocle.playTrajectory` (6DoF Slerp, analog/5-finger curls, and synchronized burst capture), and downstream `monocle.getSceneInputState` (`VRApplication_Scene` action and 5-finger skeletal curl isolation probe).

### Changed
- **Dual-Mode Architecture**: Promoted Test Mode (`--mode test` / `--headless`) to a first-class graphical and automated VR test bench while preserving the complete v14 Experience Mode (`--mode experience`) unchanged.

---

## [0.10.0] - 2026-12-22

### Added
- **GitHub Releases Auto-Updater (`MonocleUpdaterCore` & `MonocleUpdateClient`)**:
  - Background non-blocking update check against `https://api.github.com/repos/k-neco-lab/monocle/releases/latest` (with `User-Agent: KLab-Monocle/<ver>` and `MONOCLE_UPDATE_MANIFEST_URL` override for local/CI testing).
  - Strict SemVer 2.0 comparison, mandatory `SHA256SUMS.txt` verification, zip-slip path traversal protection, `driver_monocle.dll` lock detection before apply (prompting to close SteamVR instead of partial overwrites), rollback-safe replacement preserving `%APPDATA%\Monocle\bindings.json`, and dedicated **Updates** tab in the Settings panel.
- **Release Packaging Script**: Added `scripts/package-release.sh` producing `monocle-win-x64.zip`, `KLab.Monocle.Testing.0.10.0.nupkg`, and `SHA256SUMS.txt`.
- **v14 Dual-State View & Aim Interaction**:
  - Default **View Mode** with 1:1 linear HMD mouse-look, reticle-free viewport, symmetric in-frustum hand anchors, and zero-jump `Tab` primary-hand switching (`< 1e-5 m` / `< 1e-4 deg`).
  - **Aim Mode** (`LeftAlt` hold / `G` toggle) that keeps HMD look unlocked, displays a center micro-crosshair, smoothly tucks the active hand outside the `16:9` `100°` HFOV left-eye frustum, and aligns `-37.4°` `/pose/tip` coaxially along center gaze.
- **Generic OpenVR Modifiers**:
  - Hold `R` for 360° mouse-driven active-hand unit-disk thumbstick input (`LeftStickOutput` / `RightStickOutput` / `ActiveStickOutput`), keeping `LMB`/`RMB` independent.
  - Hold `LeftCtrl` for 3-axis active-hand wrist rotation (mouse X/Y = Yaw/Pitch, wheel = Roll), retaining angles on `Ctrl` release, resetting on `Ctrl + MMB`, and auto-returning on `Grip` release.
- **Live Mini Controller Overlay & Minimalist Top HUD**:
  - Bottom-right real-time dual Oculus Touch mini controller overlay (`F5` toggle) displaying 360° stick vectors, `R` mouse-stick glow, face/menu button states, analog `Trigger`/`Grip` bars, `F` trigger-touch rim, primary-hand glow, and wrist-rotation indicator.
  - Minimalist single-line DirectWrite-measured top-left HUD bar with zero-jitter active-mode highlights.
  - Pixel-verified dual Oculus Touch keybinding diagram with symmetric 6/4/6 category cards in the Settings panel (`Esc`).
- **34-Action `ConfigVersion 14` Bindings**: Standardized conflict-free default bindings (`W/A/S/D`, `LeftShift`, Arrow keys, `R`, `LeftAlt`, `G`, `LeftCtrl`, `Tab`, `End`, `LMB`/`RMB`/`MMB`/`F`, `Space`/`E`/`V`/`Q`, `F1`/`F2`, `C`/`Z`/`PageUp`/`PageDown`, `Esc`/`F9`/`F5`/`F3`/`F4`) with lossless migration from v1–v13 configs.
- **Generic `WH_MOUSE_LL` Physical Mouse Isolation**: Hardware-only Raw Input (`RIDEV_INPUTSINK`) paired with `Win32PhysicalMouseHook` (`WH_MOUSE_LL`) that swallows physical mouse messages during VR capture while passing through software-injected VR desktop overlay mouse events (`LLMHF_INJECTED` / `LLMHF_LOWER_IL_INJECTED`) unclipped, backed by a `500 ms` fail-open watchdog.
- **Open-Source Documentation Suite**: Rewritten v14 `README.md`, `THIRD_PARTY_NOTICES.md`, `CHANGELOG.md`, `CONTRIBUTING.md`, `SECURITY.md`, and GitHub Issue templates.

### Changed
- **License**: Switched project license to **GNU General Public License v3.0 (GPL-3.0)** (`GPL-3.0-only`) under **K-Lab**.
- **New-Eye-Frame-Driven `ViewportFramePacer`**: Switched default desktop presentation to `Vsync=false` (`Present(0, AllowTearing)`, `360 Hz` hard cap), presenting only when a new SteamVR eye frame arrives or HUD state changes (`60 Hz` UI refresh, `0.25 s` keepalive, Standby `<= 120 Hz`, occluded/minimized render skipping while preserving `60–144 Hz` VR input/SHM cadence).

### Removed
- Removed built-in feedback upload client (`MonocleFeedbackClient`), Settings feedback tab, and private feedback endpoint so the open-source distribution contains zero telemetry or proprietary upload URLs.

---

## [0.9.0] - 2026-12-14

### Added
- Unified `-37.4°` `/pose/tip` and `-39.4°` `/pose/openxr_aim` coaxial laser alignment across all SteamVR scenes and Dashboard states.
- Dedicated `monocle_hmd_profile.json` (`rift` alignment) and `monocle_touch_profile.json` driver input profiles with zero missing-binding warnings.
- Non-destructive `SteamVrTutorialSettings` on-disk patching and `SteamVrCalloutDismisser` WebSocket fallback to suppress SteamVR's persistent left-hand tutorial callout.
- Instant launch cursor capture, `F1`/`F2` left/right menu bindings, and ergonomic Quick Menu hand aiming.
- Official K-Lab Monocle Bauhaus optical icon (`assets/icon.png`, `assets/icon.svg`, `assets/app.ico`).
- Vergence 1-Euro anti-jitter filter for focus distance smoothing.

### Fixed
- Eliminated SteamVR standby black screen via unconditional `Provider_ShouldBlockStandbyMode() = true` and `/proximity` wake sensor re-push on standby entry.
- Cleaned up stale driver paths automatically during `DriverInstaller.EnsureDriverRegistered` without mutating host global `steamvr.vrsettings`.

---

## [0.8.0] - 2026-12-03

### Added
- Dual-wield FPS controls, 31-bone OpenVR hand skeletons with local bone-axis calibration and natural idle hand sway (`F4`).
- Built-in SteamVR Chaperone preset (`chaperone_info.vrchap`, 2m × 2m room-scale play area) and SHM `DashboardActive` synchronization.
- K-Lab flat rectangular optical-glow UI (`SteamVrTheme`), interactive dual Oculus Touch binding diagram, Standby dock with one-click SteamVR launch, and offscreen `--verify-ui` PNG verification suite.
- Single-file Windows x64 publish configuration (`Monocle.exe`, `SDL3.dll`, `openvr_api.dll`, `driver/monocle/`).

---

## [0.1.0] - 2026-11-29

### Added
- Initial **Monocle** foundation:
  - Native SteamVR 2.x C++17 driver (`driver_monocle.dll`) cross-compiled via `zig c++ -target x86_64-windows-gnu` with explicit MSVC x64 vtable structs and `sret` verification.
  - Lock-free 64-byte seqlock shared-memory transport (`Local\MonocleDriverState`) and kernel-event activation gate (`Local\MonocleHostRunning`).
  - `SDL3` + `Direct3D 11` DXGI `AllowTearing` desktop simulator and `--headless` CI host with WIC PNG frame capture.
  - Isolated `VR_PATHREG_OVERRIDE` SteamVR sandbox (`SteamVrSandbox`) and `vrpathreg` driver installer (`Monocle.exe driver status|install|uninstall`).
  - `monocle-rpc/0.1` newline-delimited JSON-RPC 2.0 server, CLI client (`Monocle.exe rpc ...`), `.mtrace.jsonl` deterministic record/replay, and `KLab.Monocle.Testing` SDK.
