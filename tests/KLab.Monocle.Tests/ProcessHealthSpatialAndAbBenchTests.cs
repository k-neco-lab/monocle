using System.Diagnostics;
using System.Numerics;
using KLab.Monocle.Core;
using KLab.Monocle.Testing;
using Xunit;

namespace KLab.Monocle.Tests;

public sealed class ProcessHealthSpatialAndAbBenchTests
{
    [Fact]
    public void ProcessHealthMonitor_AuditsLogsAndDetectsMemoryHandleAndTrendLeaks()
    {
        string log = """
            [INFO] Startup complete
            [WARN] DXGI DeviceReset recovered
            [ERROR] UnhandledException in worker
            """;

        LogAuditResult audit = ProcessHealthMonitor.AuditLogText(log);
        Assert.False(audit.Clean);
        Assert.Equal(2, audit.TotalHits);
        Assert.Equal(1, audit.RuleHitCounts["DeviceReset"]);
        Assert.Equal(1, audit.RuleHitCounts["UnhandledException"]);
        Assert.Equal(2, audit.MatchingLines.Count);

        var t0 = DateTimeOffset.UtcNow;
        var s0 = new ProcessHealthSnapshot("t0", t0, 100, 90, 500, 10, 12, 1, 0, 0, 2, 128, true);
        var s1 = new ProcessHealthSnapshot("t1", t0.AddSeconds(10), 125, 110, 520, 12, 12, 2, 0, 0, 2, 256, true);
        var s2 = new ProcessHealthSnapshot("t2", t0.AddSeconds(20), 155, 130, 540, 15, 12, 3, 0, 0, 2, 384, true);
        var s3 = new ProcessHealthSnapshot("t3", t0.AddSeconds(30), 185, 150, 560, 18, 12, 4, 0, 0, 2, 512, true);

        // Endpoint delta = +85MB (under 120MB threshold), but strictly monotonic across 4 samples > 50% budget -> flagged!
        ProcessLeakAuditResult trend = ProcessHealthMonitor.EvaluateTrend([s0, s1, s2, s3], new ProcessHealthThresholds(MaxWorkingSetGrowthMb: 120.0));
        Assert.False(trend.Passed);
        Assert.Contains(trend.Violations, v => v.Contains("Monotonic working-set leak trend", StringComparison.Ordinal));

        // Clean stable delta passes.
        ProcessLeakAuditResult stable = ProcessHealthMonitor.EvaluateDelta(s0, s1, new ProcessHealthThresholds());
        Assert.True(stable.Passed);
        Assert.Empty(stable.Violations);

        // Live self-process sample succeeds cleanly cross-platform.
        using Process self = Process.GetCurrentProcess();
        ProcessHealthSnapshot live = ProcessHealthMonitor.SampleProcess("self", self, activeResourceCount: 1);
        Assert.Equal("self", live.Label);
        Assert.True(live.LogClean);
    }

    [Fact]
    public void SpatialMetricsAudit_EvaluatesSurfaceErgonomicsOverlapBgraStatsAndPoseDrift()
    {
        Vector3 hmd = new(0f, 1.65f, 0f);
        var panelA = new SpatialSurfaceInfo(
            Key: "panel.main",
            Found: true,
            Visible: true,
            Center: new Vector3(0f, 1.55f, -1.5f),
            Right: Vector3.UnitX,
            Up: Vector3.UnitY,
            Forward: Vector3.UnitZ,
            WidthMeters: 1.2f,
            HeightMeters: 0.68f,
            TextureWidthPx: 1920,
            TextureHeightPx: 1080,
            Alpha: 1f);

        // Create a non-black BGRA8 frame with contrast
        byte[] bgra = new byte[64 * 64 * 4];
        for (int i = 0; i < 64 * 64; i++)
        {
            byte v = (byte)((i % 2 == 0) ? 40 : 180);
            bgra[i * 4] = v;
            bgra[i * 4 + 1] = v;
            bgra[i * 4 + 2] = v;
            bgra[i * 4 + 3] = 255;
        }

        SpatialFrameImageStats imgStats = SpatialMetricsAudit.InspectBgraFrame(bgra, 64, 64);
        SpatialAuditResult result = SpatialMetricsAudit.AuditPanel("frame-1", panelA, hmd, SpatialAuditThresholds.StandardWorld, imgStats, rayErrorMm: 1.2f);
        Assert.True(result.HardPassed);
        Assert.Equal("PASS", result.Metrics.Status);
        Assert.True(result.Metrics.Ppd > 20f);
        Assert.True(result.Metrics.FacingDot > 0.99f);

        // Overlapping panel check
        var panelB = panelA with { Key = "panel.overlap", Center = new Vector3(0.3f, 1.55f, -1.5f) };
        float overlap = SpatialMetricsAudit.ComputeCoplanarOverlapRatio(panelA, panelB);
        Assert.InRange(overlap, 0.74f, 0.76f);

        // 3D pose drift audit: stable vs drifting
        var stablePoses = new[]
        {
            new Pose(new Vector3(0f, 1.5f, -1.0f), Quaternion.Identity),
            new Pose(new Vector3(0.002f, 1.5f, -1.0f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.2f * MathF.PI / 180f)),
        };
        SpatialDriftAuditResult stableDrift = SpatialMetricsAudit.AuditPoseDrift(stablePoses);
        Assert.True(stableDrift.Passed);
        Assert.InRange(stableDrift.MaxPositionDriftMeters, 0.0019f, 0.0021f);
        Assert.InRange(stableDrift.MaxAngularDriftDegrees, 0.19f, 0.21f);

        var driftingPoses = new[]
        {
            new Pose(new Vector3(0f, 1.5f, -1.0f), Quaternion.Identity),
            new Pose(new Vector3(0.05f, 1.5f, -1.0f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 5.0f * MathF.PI / 180f)),
        };
        SpatialDriftAuditResult badDrift = SpatialMetricsAudit.AuditPoseDrift(driftingPoses);
        Assert.False(badDrift.Passed);
        Assert.Equal(2, badDrift.Violations.Count);
    }

    [Fact]
    public async Task IsolatedAbBenchRunner_InterleavesRoundsComputesMedianAndEnforcesGuardrails()
    {
        var executionOrder = new List<string>();
        var baseTarget = new AbBenchTarget("base", "/tmp/monocle-ab-base");
        var candTarget = new AbBenchTarget("head", "/tmp/monocle-ab-head");

        var baseLatency = new[] { 4.2, 4.0, 4.5 }; // median = 4.2
        var candLatency = new[] { 3.1, 3.0, 3.4 }; // median = 3.1 (-26.2%)
        var baseFps = new[] { 88.0, 90.0, 89.0 };  // median = 89.0
        var candFps = new[] { 90.0, 90.0, 90.0 };  // median = 90.0 (+1.1%)

        AbBenchComparisonReport report = await IsolatedAbBenchRunner.RunAsync(
            baseTarget,
            candTarget,
            (target, round, _) =>
            {
                executionOrder.Add($"{target.Label}:{round}");
                IReadOnlyDictionary<string, double> metrics = target.Label == "base"
                    ? new Dictionary<string, double> { ["p99_ms"] = baseLatency[round], ["low_fps"] = baseFps[round] }
                    : new Dictionary<string, double> { ["p99_ms"] = candLatency[round], ["low_fps"] = candFps[round] };
                return Task.FromResult(metrics);
            },
            new AbBenchOptions(Rounds: 3, InterleaveRounds: true, ProtectedPaths: ["D:\\programs\\*"]),
            new Dictionary<string, AbMetricDirection>
            {
                ["p99_ms"] = AbMetricDirection.LowerIsBetter,
                ["low_fps"] = AbMetricDirection.HigherIsBetter,
            });

        Assert.Equal(["base:0", "head:0", "base:1", "head:1", "base:2", "head:2"], executionOrder);
        Assert.Equal(3, report.Rounds);
        Assert.True(report.Interleaved);

        AbMetricComparison p99 = Assert.Single(report.Metrics, m => m.MetricName == "p99_ms");
        Assert.Equal(4.2, p99.BaseMedian, 6);
        Assert.Equal(3.1, p99.CandidateMedian, 6);
        Assert.True(p99.Improved);

        AbMetricComparison fps = Assert.Single(report.Metrics, m => m.MetricName == "low_fps");
        Assert.Equal(89.0, fps.BaseMedian, 6);
        Assert.Equal(90.0, fps.CandidateMedian, 6);
        Assert.True(fps.Improved);

        Assert.Contains("p99_ms", report.ToMarkdownTable());
        Assert.Contains("\"baseMedian\"", report.ToJson());

        // Protected path guardrail blocks production paths
        Assert.Throws<InvalidOperationException>(() =>
            IsolatedAbBenchRunner.ValidateWorkingPathNotProtected(@"D:\programs\MyApp\bench", [@"D:\programs\*"]));

        // Windows quser idle parser
        string activeConsole = """
             USERNAME              SESSIONNAME        ID  STATE   IDLE TIME  LOGON TIME
            >the_c                 console             1  Active      none   12/25/2026 08:00
            """;
        WindowsInteractiveIdleState activeState = IsolatedAbBenchRunner.ParseQuserOutput(activeConsole, minIdleSeconds: 60);
        Assert.True(activeState.HasActiveInteractiveSession);
        Assert.Equal(0, activeState.MinObservedIdleSeconds);
        Assert.False(activeState.SafeForInteractiveTest);

        string idleConsole = """
             USERNAME              SESSIONNAME        ID  STATE   IDLE TIME  LOGON TIME
            >the_c                 console             1  Active         5   12/25/2026 08:00
            """;
        WindowsInteractiveIdleState idleState = IsolatedAbBenchRunner.ParseQuserOutput(idleConsole, minIdleSeconds: 60);
        Assert.True(idleState.HasActiveInteractiveSession);
        Assert.Equal(300, idleState.MinObservedIdleSeconds);
        Assert.True(idleState.SafeForInteractiveTest);
    }

    [Fact]
    public async Task IsolatedAbBenchRunner_WorktreeComparison_ProvisionsAndCleansUpTempWorktrees()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"monocle-ab-test-{Guid.NewGuid():N}");
        string repoDir = Path.Combine(tempRoot, "repo");
        string worktreeTemp = Path.Combine(tempRoot, "wt");
        Directory.CreateDirectory(repoDir);
        Directory.CreateDirectory(worktreeTemp);

        try
        {
            static void Git(string wd, string args)
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = "git",
                    Arguments = args,
                    WorkingDirectory = wd,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                })!;
                p.WaitForExit();
                Assert.Equal(0, p.ExitCode);
            }

            Git(repoDir, "init");
            File.WriteAllText(Path.Combine(repoDir, "value.txt"), "10.0");
            Git(repoDir, "add value.txt");
            Git(repoDir, "-c user.name=test -c user.email=test@example.com commit -m \"base\"");

            File.WriteAllText(Path.Combine(repoDir, "value.txt"), "6.0");
            Git(repoDir, "add value.txt");
            Git(repoDir, "-c user.name=test -c user.email=test@example.com commit -m \"head\"");

            AbBenchComparisonReport report = await IsolatedAbBenchRunner.RunWorktreeComparisonAsync(
                repositoryRoot: repoDir,
                baseGitRef: "HEAD~1",
                candidateGitRef: "HEAD",
                runRoundAsync: (target, _, _) =>
                {
                    double v = double.Parse(File.ReadAllText(Path.Combine(target.WorkingDirectory, "value.txt")), System.Globalization.CultureInfo.InvariantCulture);
                    IReadOnlyDictionary<string, double> d = new Dictionary<string, double> { ["cost_ms"] = v };
                    return Task.FromResult(d);
                },
                options: new AbBenchOptions(Rounds: 2, InterleaveRounds: true),
                tempRootDirectory: worktreeTemp);

            AbMetricComparison metric = Assert.Single(report.Metrics);
            Assert.Equal(10.0, metric.BaseMedian, 6);
            Assert.Equal(6.0, metric.CandidateMedian, 6);
            Assert.True(metric.Improved);

            // Both temporary worktree directories must be cleaned up automatically.
            Assert.Empty(Directory.GetDirectories(worktreeTemp));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
