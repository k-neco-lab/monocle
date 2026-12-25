# Performance & Visual Diagnostic Primitives (`MNC-01` .. `MNC-07`)

Monocle ships seven application-agnostic performance profiling, visual calibration, process health, spatial audit, and isolated A/B benchmarking primitives across `KLab.Monocle.Core` and `KLab.Monocle.Testing`. All primitives are 100% parameterized, zero-dependency, and cross-platform testable (with safe Windows-only D3D11/Win32 guards where hardware APIs are invoked).

## Inventory

| ID | Primitive | Assembly | Purpose |
| :--- | :--- | :--- | :--- |
| **MNC-01** | `FrameBudgetProfiler` | `KLab.Monocle.Core` | VR refresh-rate-budget-aware frame-time distribution (P50 / P95 / P99 / P99.9 / Max, slowest 1% & 0.1% means), budget-capped Mean / 1% Low / 0.1% Low FPS, and 1×/2× over-budget violation counts. |
| **MNC-02** | `GcFrameCorrelator` | `KLab.Monocle.Testing` | Per-frame `GC.CollectionCount(0/1/2)` and `GC.GetTotalAllocatedBytes(precise: true)` correlation splitting frames into GC-hit vs. clean populations with `B/frame`, `MB/s`, and GC pause amplification. |
| **MNC-03** | `SummonSpikeProbe` & `TransitionWindowProbe` | `KLab.Monocle.Testing` | Scenario-driven window probes separating cold/warm state-transition first-frame spikes from N-frame settling windows and measuring animation-window frame latency, GC allocations, and per-frame texture resubmits. |
| **MNC-04** | `DynamicCalibrationPattern` + `FullFrameAuditor` | `KLab.Monocle.Testing` | High-refresh deterministic calibration canvas (4 corner markers, 4 borders, Screen ID anti-cross-bleed band, triple-synchronized 12-bit sequence barcodes, moving sweep slots) and pixel-level auditor catching tearing, ghosting, cross-bleed, flicker-back, flips, crops, and resize corruption across BGRA8/RGBA8 buffers or mapped GPU pointers. |
| **MNC-05** | `D3D11GpuTimestampProfiler` | `KLab.Monocle.Testing` | Generic D3D11 GPU Timestamp Query (`Timestamp` + `TimestampDisjoint`) profiler with ring-buffered asynchronous query slots, automatic disjoint clock detection/retry, and per-pass percentile aggregation. Exposes `CreateForNativeD3D11(devicePtr, contextPtr)` on Windows and `IGpuTimestampBackend` for deterministic cross-platform testing. |
| **MNC-06** | `ProcessHealthMonitor` + `SpatialMetricsAudit` | `KLab.Monocle.Testing` | Cross-process working-set, private-memory, OS/GDI/USER handle, GC, active-resource, and log-rule leak/trend monitor paired with a cross-platform 3D spatial ergonomics, coplanar overlap, BGRA8 luminance, and 6DoF pose-drift auditor. |
| **MNC-07** | `IsolatedAbBenchRunner` | `KLab.Monocle.Testing` | Same-machine Red/Green A/B isolated benchmark runner supporting dual build directories or temporary `git worktree` provisioning with guaranteed `try/finally` teardown, protected-path guardrails, Windows `quser` interactive-idle parsing, interleaved rounds, median delta computation, and JSON/Markdown reporting. |

## Quick Usage Examples

### VR Frame Budget & GC Correlation (`MNC-01`, `MNC-02`)

```csharp
using KLab.Monocle.Core;
using KLab.Monocle.Testing;

var correlator = new GcFrameCorrelator(targetHz: 90.0);
for (int i = 0; i < 900; i++)
{
    correlator.MeasureFrame(() => StepRenderLoop());
}

GcFrameCorrelationSummary report = correlator.ComputeSummary();
// report.AllFrames.OnePercentLowFps, report.AllFrames.P999Ms, report.GcHitFrameCount, report.AllocationRateMbPerSec
```

### Summon Spike & Transition Window Probes (`MNC-03`)

```csharp
var summonResult = SummonSpikeProbe.Run(
    new SummonSpikeProbeOptions(Rounds: 20, IdleWarmupFrames: 15, WindowFramesPerRound: 45, TargetHz: 90.0),
    prepareIdle: _ => HideWorkspace(),
    triggerSummon: _ => ShowWorkspace(),
    stepFrame: (_, _) => StepFrame(),
    readTextureSubmits: () => surfaceSubmitCounter);
```

### Pixel-Level Dynamic Calibration Audit (`MNC-04`)

```csharp
var auditor = new FullFrameAuditor(expectedScreenId: 0);
byte[] frame = new byte[1920 * 1080 * 4];
DynamicCalibrationPattern.RenderFullFrame(frame, 1920, 1080, screenId: 0, CalibrationSceneMode.FullScreenSweep, frameSeq: 0);
auditor.AuditBgra(frame, 1920, 1080);
// auditor.Stats.TotalDefects == 0
```

### D3D11 GPU Timestamp Profiling (`MNC-05`)

```csharp
// Windows: pass raw COM ID3D11Device* and ID3D11DeviceContext* pointers (e.g. Vortice NativePointer)
using var gpuProfiler = D3D11GpuTimestampProfiler.CreateForNativeD3D11(device.NativePointer, context.NativePointer);
double? passMs = gpuProfiler.MeasurePass("ColorConvert", () => DispatchComputeShader(), waitForResult: true);
GpuPassSummary summary = gpuProfiler.GetPassSummary("ColorConvert");
```

### Process Health, Spatial Audit & Isolated A/B Runner (`MNC-06`, `MNC-07`)

```csharp
ProcessLeakAuditResult leakAudit = ProcessHealthMonitor.EvaluateTrend(soakSnapshots);
SpatialDriftAuditResult driftAudit = SpatialMetricsAudit.AuditPoseDrift(sampledPoses);

AbBenchComparisonReport abReport = await IsolatedAbBenchRunner.RunWorktreeComparisonAsync(
    repositoryRoot: repoPath,
    baseGitRef: "HEAD~1",
    candidateGitRef: "HEAD",
    runRoundAsync: (target, round, ct) => RunBenchmarkAsync(target.WorkingDirectory, round, ct),
    options: new AbBenchOptions(Rounds: 3, InterleaveRounds: true, ProtectedPaths: [@"D:\programs\*"]));
```
