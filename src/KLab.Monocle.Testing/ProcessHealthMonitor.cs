using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace KLab.Monocle.Testing;

/// <summary>
/// Configurable substring rule used by <see cref="ProcessHealthMonitor.AuditLogText"/>.
/// </summary>
public readonly record struct LogAuditRule(string Name, string Pattern, bool IgnoreCase = true);

/// <summary>
/// Structured result of scanning a process log against a set of <see cref="LogAuditRule"/>s.
/// </summary>
public sealed record LogAuditResult(
    bool Clean,
    IReadOnlyDictionary<string, int> RuleHitCounts,
    int TotalHits,
    IReadOnlyList<string> MatchingLines);

/// <summary>
/// Point-in-time health snapshot of a target process (working set, private memory, OS/GDI/USER handles,
/// optional managed GC counts, active resource count, and log cleanliness).
/// </summary>
public sealed record ProcessHealthSnapshot(
    string Label,
    DateTimeOffset Timestamp,
    double WorkingSetMb,
    double PrivateMemoryMb,
    int HandleCount,
    int GdiHandleCount,
    int UserHandleCount,
    int Gen0Collections,
    int Gen1Collections,
    int Gen2Collections,
    int ActiveResourceCount,
    long LogBytes,
    bool LogClean);

/// <summary>
/// Growth thresholds for leak and soak-stability evaluation.
/// </summary>
public sealed record ProcessHealthThresholds(
    double MaxWorkingSetGrowthMb = 120.0,
    double MaxPrivateMemoryGrowthMb = 120.0,
    int MaxHandleGrowth = 200,
    int MaxGdiHandleGrowth = 50,
    int MaxUserHandleGrowth = 50,
    int MaxActiveResourceGrowth = 6,
    bool RequireCleanLog = true);

/// <summary>
/// Outcome of comparing two or more <see cref="ProcessHealthSnapshot"/>s against <see cref="ProcessHealthThresholds"/>.
/// </summary>
public sealed record ProcessLeakAuditResult(
    bool Passed,
    double WorkingSetDeltaMb,
    double PrivateMemoryDeltaMb,
    int HandleDelta,
    int GdiHandleDelta,
    int UserHandleDelta,
    int ActiveResourceDelta,
    IReadOnlyList<string> Violations,
    string Summary);

/// <summary>
/// Cross-process memory, handle (OS/GDI/USER), GC, active-resource, and log health monitor
/// for soak tests and automated E2E leak gates.
/// </summary>
public static class ProcessHealthMonitor
{
    private const uint GrGdiObjects = 0;
    private const uint GrUserObjects = 1;
    private const double BytesPerMiB = 1024.0 * 1024.0;

    public static IReadOnlyList<LogAuditRule> DefaultLogRules { get; } =
    [
        new("UnhandledException", "UnhandledException"),
        new("KeyInUse", "KeyInUse"),
        new("DeviceRemoved", "DeviceRemoved"),
        new("DeviceReset", "DeviceReset"),
    ];

    public static LogAuditResult AuditLogText(
        string? logContent,
        IReadOnlyList<LogAuditRule>? rules = null,
        int maxMatchingLines = 20)
    {
        IReadOnlyList<LogAuditRule> activeRules = rules is { Count: > 0 } ? rules : DefaultLogRules;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (LogAuditRule r in activeRules)
        {
            counts.TryAdd(r.Name, 0);
        }

        if (string.IsNullOrEmpty(logContent))
        {
            return new LogAuditResult(true, counts, 0, Array.Empty<string>());
        }

        int totalHits = 0;
        var matches = new List<string>();
        int limit = Math.Max(0, maxMatchingLines);

        foreach (string rawLine in logContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            bool lineHit = false;
            foreach (LogAuditRule rule in activeRules)
            {
                if (string.IsNullOrEmpty(rule.Pattern)) continue;
                StringComparison cmp = rule.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (rawLine.Contains(rule.Pattern, cmp))
                {
                    counts[rule.Name] = counts.GetValueOrDefault(rule.Name) + 1;
                    totalHits++;
                    lineHit = true;
                }
            }

            if (lineHit && matches.Count < limit)
            {
                matches.Add(rawLine.Trim());
            }
        }

        return new LogAuditResult(totalHits == 0, counts, totalHits, matches);
    }

    public static ProcessHealthSnapshot SampleProcess(
        string label,
        Process process,
        int activeResourceCount = 0,
        string? logPath = null,
        IReadOnlyList<LogAuditRule>? logRules = null,
        bool includeCurrentProcessGcCounters = false)
    {
        ArgumentNullException.ThrowIfNull(process);

        double workingSetMb = 0.0;
        double privateMb = 0.0;
        int handleCount = 0;
        int gdiHandles = 0;
        int userHandles = 0;

        try
        {
            process.Refresh();
            if (!process.HasExited)
            {
                workingSetMb = Math.Round(process.WorkingSet64 / BytesPerMiB, 2);
                privateMb = Math.Round(process.PrivateMemorySize64 / BytesPerMiB, 2);
                handleCount = process.HandleCount;

                if (OperatingSystem.IsWindows())
                {
                    nint handle = process.Handle;
                    gdiHandles = (int)GetGuiResources(handle, GrGdiObjects);
                    userHandles = (int)GetGuiResources(handle, GrUserObjects);
                }
            }
        }
        catch (InvalidOperationException)
        {
            // Process exited between Refresh() and property read.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Process handle restricted on this host.
        }

        string logText = !string.IsNullOrEmpty(logPath) ? ReadAllTextShared(logPath) : string.Empty;
        LogAuditResult audit = AuditLogText(logText, logRules);

        bool captureGc = includeCurrentProcessGcCounters || process.Id == Environment.ProcessId;
        int gen0 = captureGc ? GC.CollectionCount(0) : 0;
        int gen1 = captureGc ? GC.CollectionCount(1) : 0;
        int gen2 = captureGc ? GC.CollectionCount(2) : 0;

        return new ProcessHealthSnapshot(
            Label: label,
            Timestamp: DateTimeOffset.UtcNow,
            WorkingSetMb: workingSetMb,
            PrivateMemoryMb: privateMb,
            HandleCount: handleCount,
            GdiHandleCount: gdiHandles,
            UserHandleCount: userHandles,
            Gen0Collections: gen0,
            Gen1Collections: gen1,
            Gen2Collections: gen2,
            ActiveResourceCount: activeResourceCount,
            LogBytes: logText.Length,
            LogClean: audit.Clean);
    }

    public static ProcessLeakAuditResult EvaluateDelta(
        ProcessHealthSnapshot before,
        ProcessHealthSnapshot after,
        ProcessHealthThresholds? thresholds = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        ProcessHealthThresholds t = thresholds ?? new ProcessHealthThresholds();
        double wsDelta = Math.Round(after.WorkingSetMb - before.WorkingSetMb, 2);
        double privDelta = Math.Round(after.PrivateMemoryMb - before.PrivateMemoryMb, 2);
        int handleDelta = after.HandleCount - before.HandleCount;
        int gdiDelta = after.GdiHandleCount - before.GdiHandleCount;
        int userDelta = after.UserHandleCount - before.UserHandleCount;
        int resourceDelta = after.ActiveResourceCount - before.ActiveResourceCount;

        var violations = new List<string>();
        if (wsDelta > t.MaxWorkingSetGrowthMb)
        {
            violations.Add($"WorkingSet grew by {wsDelta:+0.00;-0.00}MB > {t.MaxWorkingSetGrowthMb:F1}MB.");
        }
        if (privDelta > t.MaxPrivateMemoryGrowthMb)
        {
            violations.Add($"PrivateMemory grew by {privDelta:+0.00;-0.00}MB > {t.MaxPrivateMemoryGrowthMb:F1}MB.");
        }
        if (handleDelta > t.MaxHandleGrowth)
        {
            violations.Add($"HandleCount grew by {handleDelta:+0;-0} > {t.MaxHandleGrowth}.");
        }
        if (gdiDelta > t.MaxGdiHandleGrowth)
        {
            violations.Add($"GDI handles grew by {gdiDelta:+0;-0} > {t.MaxGdiHandleGrowth}.");
        }
        if (userDelta > t.MaxUserHandleGrowth)
        {
            violations.Add($"USER handles grew by {userDelta:+0;-0} > {t.MaxUserHandleGrowth}.");
        }
        if (resourceDelta > t.MaxActiveResourceGrowth)
        {
            violations.Add($"ActiveResourceCount grew by {resourceDelta:+0;-0} > {t.MaxActiveResourceGrowth}.");
        }
        if (t.RequireCleanLog && !after.LogClean)
        {
            violations.Add($"Process log is not clean at snapshot '{after.Label}'.");
        }

        string summary =
            $"ws={before.WorkingSetMb:F1}->{after.WorkingSetMb:F1}MB ({wsDelta:+0.0;-0.0}MB), " +
            $"priv={before.PrivateMemoryMb:F1}->{after.PrivateMemoryMb:F1}MB ({privDelta:+0.0;-0.0}MB), " +
            $"handles={before.HandleCount}->{after.HandleCount} ({handleDelta:+0;-0}), " +
            $"gdi={before.GdiHandleCount}->{after.GdiHandleCount} ({gdiDelta:+0;-0}), " +
            $"user={before.UserHandleCount}->{after.UserHandleCount} ({userDelta:+0;-0}), " +
            $"resources={before.ActiveResourceCount}->{after.ActiveResourceCount} ({resourceDelta:+0;-0}), " +
            $"logClean={after.LogClean}";

        return new ProcessLeakAuditResult(
            Passed: violations.Count == 0,
            WorkingSetDeltaMb: wsDelta,
            PrivateMemoryDeltaMb: privDelta,
            HandleDelta: handleDelta,
            GdiHandleDelta: gdiDelta,
            UserHandleDelta: userDelta,
            ActiveResourceDelta: resourceDelta,
            Violations: violations,
            Summary: summary);
    }

    /// <summary>
    /// Evaluates a time-series of soak snapshots: verifies endpoint delta against <paramref name="thresholds"/>
    /// and flags strictly monotonic unbounded growth across >= 4 consecutive samples when memory or handles
    /// exceed half the threshold budget.
    /// </summary>
    public static ProcessLeakAuditResult EvaluateTrend(
        IReadOnlyList<ProcessHealthSnapshot> snapshots,
        ProcessHealthThresholds? thresholds = null)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        if (snapshots.Count < 2)
        {
            throw new ArgumentException("At least two snapshots are required to evaluate a soak trend.", nameof(snapshots));
        }

        ProcessHealthThresholds t = thresholds ?? new ProcessHealthThresholds();
        ProcessLeakAuditResult deltaResult = EvaluateDelta(snapshots[0], snapshots[^1], t);
        var violations = new List<string>(deltaResult.Violations);

        if (t.RequireCleanLog)
        {
            for (int i = 0; i < snapshots.Count - 1; i++)
            {
                if (!snapshots[i].LogClean)
                {
                    violations.Add($"Process log was not clean at intermediate snapshot '{snapshots[i].Label}'.");
                }
            }
        }

        if (snapshots.Count >= 4)
        {
            bool strictlyGrowingWs = true;
            bool strictlyGrowingHandles = true;
            for (int i = 1; i < snapshots.Count; i++)
            {
                if (snapshots[i].WorkingSetMb <= snapshots[i - 1].WorkingSetMb) strictlyGrowingWs = false;
                if (snapshots[i].HandleCount <= snapshots[i - 1].HandleCount) strictlyGrowingHandles = false;
            }

            if (strictlyGrowingWs && deltaResult.WorkingSetDeltaMb > t.MaxWorkingSetGrowthMb * 0.5)
            {
                violations.Add($"Monotonic working-set leak trend across {snapshots.Count} samples ({deltaResult.WorkingSetDeltaMb:+0.00;-0.00}MB).");
            }
            if (strictlyGrowingHandles && deltaResult.HandleDelta > t.MaxHandleGrowth * 0.5)
            {
                violations.Add($"Monotonic handle leak trend across {snapshots.Count} samples ({deltaResult.HandleDelta:+0;-0} handles).");
            }
        }

        return deltaResult with
        {
            Passed = violations.Count == 0,
            Violations = violations,
        };
    }

    public static string ReadAllTextShared(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return string.Empty;
        }
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs, Encoding.UTF8);
        return sr.ReadToEnd();
    }

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(nint hProcess, uint uiFlags);
}
