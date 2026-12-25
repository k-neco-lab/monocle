using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace KLab.Monocle.Testing;

public enum AbMetricDirection
{
    LowerIsBetter = 0,
    HigherIsBetter = 1,
    Neutral = 2,
}

public sealed record AbBenchTarget(
    string Label,
    string WorkingDirectory,
    string? GitRef = null);

public sealed record AbBenchOptions(
    int Rounds = 3,
    bool InterleaveRounds = true,
    IReadOnlyList<string>? ProtectedPaths = null)
{
    public void Validate()
    {
        if (Rounds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Rounds), Rounds, "Rounds must be positive.");
        }
    }
}

public sealed record AbMetricComparison(
    string MetricName,
    double BaseMedian,
    double CandidateMedian,
    double Delta,
    double DeltaPercent,
    IReadOnlyList<double> BaseRounds,
    IReadOnlyList<double> CandidateRounds,
    AbMetricDirection Direction,
    bool? Improved);

public sealed record WindowsInteractiveIdleState(
    bool HasActiveInteractiveSession,
    int? MinObservedIdleSeconds,
    bool SafeForInteractiveTest,
    string RawSummary);

public sealed record AbBenchComparisonReport(
    string BaseLabel,
    string CandidateLabel,
    int Rounds,
    bool Interleaved,
    DateTimeOffset CompletedAtUtc,
    IReadOnlyList<AbMetricComparison> Metrics)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public string ToMarkdownTable()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"| Metric | {BaseLabel} (Median) | {CandidateLabel} (Median) | Delta | Delta % |");
        sb.AppendLine("| :--- | ---: | ---: | ---: | ---: |");
        foreach (AbMetricComparison m in Metrics)
        {
            string pct = double.IsFinite(m.DeltaPercent)
                ? string.Create(CultureInfo.InvariantCulture, $"{m.DeltaPercent:+0.0;-0.0;0.0}%")
                : "n/a";
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| {m.MetricName} | {m.BaseMedian:F4} | {m.CandidateMedian:F4} | {m.Delta:+0.0000;-0.0000;0.0000} | {pct} |"));
        }
        return sb.ToString();
    }
}

/// <summary>
/// Same-machine isolated Red/Green A/B benchmark runner supporting dual build directories or
/// temporary <c>git worktree</c> provisioning with guaranteed cleanup, protected-path guardrails,
/// Windows interactive idle parsing (<c>quser</c>), interleaved rounds, and median delta reports.
/// </summary>
public static class IsolatedAbBenchRunner
{
    public static async Task<AbBenchComparisonReport> RunAsync(
        AbBenchTarget baseTarget,
        AbBenchTarget candidateTarget,
        Func<AbBenchTarget, int, CancellationToken, Task<IReadOnlyDictionary<string, double>>> runRoundAsync,
        AbBenchOptions? options = null,
        IReadOnlyDictionary<string, AbMetricDirection>? metricDirections = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseTarget);
        ArgumentNullException.ThrowIfNull(candidateTarget);
        ArgumentNullException.ThrowIfNull(runRoundAsync);

        AbBenchOptions opts = options ?? new AbBenchOptions();
        opts.Validate();

        if (opts.ProtectedPaths is { Count: > 0 })
        {
            ValidateWorkingPathNotProtected(baseTarget.WorkingDirectory, opts.ProtectedPaths);
            ValidateWorkingPathNotProtected(candidateTarget.WorkingDirectory, opts.ProtectedPaths);
        }

        var baseRounds = new List<IReadOnlyDictionary<string, double>>(opts.Rounds);
        var candidateRounds = new List<IReadOnlyDictionary<string, double>>(opts.Rounds);

        if (opts.InterleaveRounds)
        {
            for (int r = 0; r < opts.Rounds; r++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                baseRounds.Add(await runRoundAsync(baseTarget, r, cancellationToken).ConfigureAwait(false));
                cancellationToken.ThrowIfCancellationRequested();
                candidateRounds.Add(await runRoundAsync(candidateTarget, r, cancellationToken).ConfigureAwait(false));
            }
        }
        else
        {
            for (int r = 0; r < opts.Rounds; r++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                baseRounds.Add(await runRoundAsync(baseTarget, r, cancellationToken).ConfigureAwait(false));
            }
            for (int r = 0; r < opts.Rounds; r++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                candidateRounds.Add(await runRoundAsync(candidateTarget, r, cancellationToken).ConfigureAwait(false));
            }
        }

        return CompareRounds(
            baseTarget.Label,
            candidateTarget.Label,
            baseRounds,
            candidateRounds,
            opts.InterleaveRounds,
            metricDirections);
    }

    /// <summary>
    /// Provisions two isolated temporary <c>git worktree</c> checkouts for <paramref name="baseGitRef"/>
    /// and <paramref name="candidateGitRef"/>, executes <paramref name="runRoundAsync"/> across N rounds,
    /// and unconditionally removes both worktrees and temporary directories in <c>finally</c>.
    /// </summary>
    public static async Task<AbBenchComparisonReport> RunWorktreeComparisonAsync(
        string repositoryRoot,
        string baseGitRef,
        string candidateGitRef,
        Func<AbBenchTarget, int, CancellationToken, Task<IReadOnlyDictionary<string, double>>> runRoundAsync,
        AbBenchOptions? options = null,
        IReadOnlyDictionary<string, AbMetricDirection>? metricDirections = null,
        string? tempRootDirectory = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(repositoryRoot) || !Directory.Exists(repositoryRoot))
        {
            throw new DirectoryNotFoundException($"Repository root not found: '{repositoryRoot}'.");
        }
        if (string.IsNullOrWhiteSpace(baseGitRef))
        {
            throw new ArgumentException("Base git ref cannot be empty.", nameof(baseGitRef));
        }
        if (string.IsNullOrWhiteSpace(candidateGitRef))
        {
            throw new ArgumentException("Candidate git ref cannot be empty.", nameof(candidateGitRef));
        }

        string sessionRoot = Path.Combine(
            string.IsNullOrWhiteSpace(tempRootDirectory) ? Path.GetTempPath() : tempRootDirectory,
            $"monocle-ab-{Guid.NewGuid():N}");
        string baseDir = Path.Combine(sessionRoot, "base");
        string candidateDir = Path.Combine(sessionRoot, "candidate");

        AbBenchOptions opts = options ?? new AbBenchOptions();
        if (opts.ProtectedPaths is { Count: > 0 })
        {
            ValidateWorkingPathNotProtected(sessionRoot, opts.ProtectedPaths);
        }

        Directory.CreateDirectory(sessionRoot);
        bool baseCreated = false;
        bool candidateCreated = false;

        try
        {
            await RunGitAsync(repositoryRoot, $"worktree add --detach \"{baseDir}\" \"{baseGitRef}\"", cancellationToken).ConfigureAwait(false);
            baseCreated = true;

            await RunGitAsync(repositoryRoot, $"worktree add --detach \"{candidateDir}\" \"{candidateGitRef}\"", cancellationToken).ConfigureAwait(false);
            candidateCreated = true;

            var baseTarget = new AbBenchTarget(baseGitRef, baseDir, baseGitRef);
            var candidateTarget = new AbBenchTarget(candidateGitRef, candidateDir, candidateGitRef);
            return await RunAsync(baseTarget, candidateTarget, runRoundAsync, opts, metricDirections, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (candidateCreated)
            {
                await TryRunGitAsync(repositoryRoot, $"worktree remove --force \"{candidateDir}\"").ConfigureAwait(false);
            }
            if (baseCreated)
            {
                await TryRunGitAsync(repositoryRoot, $"worktree remove --force \"{baseDir}\"").ConfigureAwait(false);
            }
            try
            {
                if (Directory.Exists(sessionRoot))
                {
                    Directory.Delete(sessionRoot, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup of temp directory.
            }
        }
    }

    public static AbBenchComparisonReport CompareRounds(
        string baseLabel,
        string candidateLabel,
        IReadOnlyList<IReadOnlyDictionary<string, double>> baseRounds,
        IReadOnlyList<IReadOnlyDictionary<string, double>> candidateRounds,
        bool interleaved = true,
        IReadOnlyDictionary<string, AbMetricDirection>? metricDirections = null)
    {
        ArgumentNullException.ThrowIfNull(baseRounds);
        ArgumentNullException.ThrowIfNull(candidateRounds);
        if (baseRounds.Count == 0 || candidateRounds.Count == 0)
        {
            throw new ArgumentException("Both base and candidate must contain at least one round.");
        }

        var metricNames = new SortedSet<string>(StringComparer.Ordinal);
        foreach (IReadOnlyDictionary<string, double> r in baseRounds)
        {
            foreach (string key in r.Keys) metricNames.Add(key);
        }
        foreach (IReadOnlyDictionary<string, double> r in candidateRounds)
        {
            foreach (string key in r.Keys) metricNames.Add(key);
        }

        var comparisons = new List<AbMetricComparison>(metricNames.Count);
        foreach (string metric in metricNames)
        {
            double[] baseVals = ExtractMetric(baseRounds, metric);
            double[] candVals = ExtractMetric(candidateRounds, metric);
            if (baseVals.Length == 0 || candVals.Length == 0)
            {
                continue;
            }

            double baseMed = ComputeMedian(baseVals);
            double candMed = ComputeMedian(candVals);
            double delta = candMed - baseMed;
            double deltaPct = Math.Abs(baseMed) > 1e-12 ? (delta / Math.Abs(baseMed)) * 100.0 : (Math.Abs(delta) < 1e-12 ? 0.0 : double.NaN);

            AbMetricDirection direction = metricDirections is not null && metricDirections.TryGetValue(metric, out AbMetricDirection dir)
                ? dir
                : AbMetricDirection.LowerIsBetter;

            bool? improved = direction switch
            {
                AbMetricDirection.LowerIsBetter => Math.Abs(delta) < 1e-12 ? null : delta < 0.0,
                AbMetricDirection.HigherIsBetter => Math.Abs(delta) < 1e-12 ? null : delta > 0.0,
                _ => null,
            };

            comparisons.Add(new AbMetricComparison(
                MetricName: metric,
                BaseMedian: baseMed,
                CandidateMedian: candMed,
                Delta: delta,
                DeltaPercent: deltaPct,
                BaseRounds: baseVals,
                CandidateRounds: candVals,
                Direction: direction,
                Improved: improved));
        }

        return new AbBenchComparisonReport(
            BaseLabel: baseLabel,
            CandidateLabel: candidateLabel,
            Rounds: Math.Min(baseRounds.Count, candidateRounds.Count),
            Interleaved: interleaved,
            CompletedAtUtc: DateTimeOffset.UtcNow,
            Metrics: comparisons);
    }

    public static double ComputeMedian(ReadOnlySpan<double> values)
    {
        if (values.IsEmpty)
        {
            throw new ArgumentException("Cannot compute median of an empty sequence.", nameof(values));
        }

        double[] sorted = values.ToArray();
        for (int i = 0; i < sorted.Length; i++)
        {
            if (!double.IsFinite(sorted[i]))
            {
                throw new ArgumentOutOfRangeException(nameof(values), sorted[i], $"Metric value at index {i} must be finite.");
            }
        }

        Array.Sort(sorted);
        int mid = sorted.Length / 2;
        return (sorted.Length & 1) == 1
            ? sorted[mid]
            : 0.5 * (sorted[mid - 1] + sorted[mid]);
    }

    /// <summary>
    /// Guardrail preventing benchmark harnesses from creating or mutating files inside protected production paths.
    /// </summary>
    public static void ValidateWorkingPathNotProtected(string candidatePath, IReadOnlyList<string> protectedPaths)
    {
        ArgumentNullException.ThrowIfNull(protectedPaths);
        if (string.IsNullOrWhiteSpace(candidatePath))
        {
            throw new ArgumentException("Working path cannot be empty.", nameof(candidatePath));
        }

        string normalizedCandidate = NormalizePathForComparison(candidatePath);
        foreach (string rawProtected in protectedPaths)
        {
            if (string.IsNullOrWhiteSpace(rawProtected)) continue;
            string normalizedProtected = NormalizePathForComparison(rawProtected);
            if (string.Equals(normalizedCandidate, normalizedProtected, StringComparison.OrdinalIgnoreCase) ||
                normalizedCandidate.StartsWith(normalizedProtected + "/", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Working directory '{candidatePath}' intersects protected path '{rawProtected}'.");
            }
        }
    }

    /// <summary>
    /// Parses Windows <c>quser</c> output to determine whether an interactive console user is active
    /// and whether observed idle time meets <paramref name="minIdleSeconds"/>.
    /// </summary>
    public static WindowsInteractiveIdleState ParseQuserOutput(string? quserOutput, int minIdleSeconds = 60)
    {
        if (string.IsNullOrWhiteSpace(quserOutput))
        {
            return new WindowsInteractiveIdleState(false, null, true, "No active interactive sessions.");
        }

        bool activeFound = false;
        int? minIdle = null;
        var activeLines = new List<string>();

        foreach (string rawLine in quserOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.StartsWith("USERNAME", StringComparison.OrdinalIgnoreCase)) continue;

            string[] tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 5) continue;

            int stateIdx = -1;
            for (int i = 1; i < tokens.Length; i++)
            {
                if (tokens[i].Equals("Active", StringComparison.OrdinalIgnoreCase))
                {
                    stateIdx = i;
                    break;
                }
            }

            if (stateIdx < 0 || stateIdx + 1 >= tokens.Length) continue;

            activeFound = true;
            activeLines.Add(line);
            string idleToken = tokens[stateIdx + 1];
            int idleSeconds = ParseQuserIdleTokenSeconds(idleToken);
            if (!minIdle.HasValue || idleSeconds < minIdle.Value)
            {
                minIdle = idleSeconds;
            }
        }

        bool safe = !activeFound || (minIdle.HasValue && minIdle.Value >= minIdleSeconds);
        string summary = activeFound
            ? $"Active sessions={activeLines.Count}, minIdleSeconds={minIdle ?? 0}, threshold={minIdleSeconds}s"
            : "No active interactive sessions.";
        return new WindowsInteractiveIdleState(activeFound, minIdle, safe, summary);
    }

    private static int ParseQuserIdleTokenSeconds(string token)
    {
        if (string.IsNullOrWhiteSpace(token) ||
            token.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            token == ".")
        {
            return 0;
        }

        int days = 0;
        string rest = token;
        int plusIdx = rest.IndexOf('+');
        if (plusIdx >= 0)
        {
            if (int.TryParse(rest[..plusIdx], NumberStyles.Integer, CultureInfo.InvariantCulture, out int d))
            {
                days = Math.Max(0, d);
            }
            rest = rest[(plusIdx + 1)..];
        }

        int colonIdx = rest.IndexOf(':');
        if (colonIdx >= 0)
        {
            int hours = int.TryParse(rest[..colonIdx], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h) ? Math.Max(0, h) : 0;
            int mins = int.TryParse(rest[(colonIdx + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int m) ? Math.Max(0, m) : 0;
            return days * 86400 + hours * 3600 + mins * 60;
        }

        if (int.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minutesOnly))
        {
            return days * 86400 + Math.Max(0, minutesOnly) * 60;
        }

        return 0;
    }

    private static double[] ExtractMetric(IReadOnlyList<IReadOnlyDictionary<string, double>> rounds, string metric)
    {
        var list = new List<double>(rounds.Count);
        foreach (IReadOnlyDictionary<string, double> r in rounds)
        {
            if (r.TryGetValue(metric, out double v))
            {
                list.Add(v);
            }
        }
        return list.ToArray();
    }

    private static string NormalizePathForComparison(string path)
    {
        string normalized = path.Replace('\\', '/').TrimEnd('/');
        if (normalized.EndsWith("/*", StringComparison.Ordinal))
        {
            normalized = normalized[..^2];
        }
        return normalized;
    }

    private static async Task RunGitAsync(string workingDirectory, string arguments, CancellationToken ct)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "git",
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };

        proc.Start();
        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        string stderr = await stderrTask.ConfigureAwait(false);
        _ = await stdoutTask.ConfigureAwait(false);

        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {arguments} failed with exit code {proc.ExitCode}: {stderr.Trim()}");
        }
    }

    private static async Task TryRunGitAsync(string workingDirectory, string arguments)
    {
        try
        {
            await RunGitAsync(workingDirectory, arguments, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort cleanup in finally block.
        }
    }
}
