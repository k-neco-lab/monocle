using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using KLab.Monocle.Core;

namespace KLab.Monocle.Testing;

/// <summary>
/// Manages an isolated SteamVR sandbox and headless Monocle host lifecycle (either in-process
/// or external executable), guaranteeing clean teardown of sandbox-spawned SteamVR process trees on disposal.
/// </summary>
public sealed class MonocleSandboxFixture : IAsyncDisposable, IDisposable
{
    private static readonly string[] SteamVrProcessNames =
    [
        "vrserver",
        "vrcompositor",
        "vrmonitor",
        "vrdashboard",
        "vrwebhelper",
    ];

    private readonly HashSet<int> _preExistingSteamVrPids;
    private readonly CancellationTokenSource _serverCts = new();
    private readonly Process? _hostProcess;
    private readonly MonocleAutomationServer? _inProcessServer;
    private readonly Task? _inProcessServeTask;
    private readonly Stream? _serverReadStream;
    private readonly Stream? _serverWriteStream;
    private bool _disposed;

    public SteamVrSandbox Sandbox { get; }
    public MonocleTestClient Client { get; }
    public MonocleSharedMemory? SharedMemory { get; }
    public HeadlessMonocleAutomationHost? InProcessHost { get; }
    public string RpcPipeName { get; }

    private MonocleSandboxFixture(
        SteamVrSandbox sandbox,
        MonocleTestClient client,
        string rpcPipeName,
        HashSet<int> preExistingSteamVrPids,
        Process? hostProcess = null,
        MonocleSharedMemory? sharedMemory = null,
        HeadlessMonocleAutomationHost? inProcessHost = null,
        MonocleAutomationServer? inProcessServer = null,
        Task? inProcessServeTask = null,
        Stream? serverReadStream = null,
        Stream? serverWriteStream = null)
    {
        Sandbox = sandbox;
        Client = client;
        RpcPipeName = rpcPipeName;
        _preExistingSteamVrPids = preExistingSteamVrPids;
        _hostProcess = hostProcess;
        SharedMemory = sharedMemory;
        InProcessHost = inProcessHost;
        _inProcessServer = inProcessServer;
        _inProcessServeTask = inProcessServeTask;
        _serverReadStream = serverReadStream;
        _serverWriteStream = serverWriteStream;
    }

    /// <summary>
    /// Creates an isolated sandbox with an in-process MonocleAutomationServer connected to MonocleTestClient
    /// over bidirectional anonymous pipes and an in-memory 2624-byte shared-memory region (fully cross-platform).
    /// </summary>
    public static MonocleSandboxFixture CreateInProcess(
        string driverDirectory,
        DisplayConfig? displayConfig = null,
        IMonocleFrameCapture? frameCapture = null,
        string? baseTempDirectory = null)
    {
        SteamVrSandbox sandbox = SteamVrSandbox.Create(
            driverDirectory: driverDirectory,
            displayConfig: displayConfig,
            baseTempDirectory: baseTempDirectory);

        MonocleSharedMemory? shm = null;
        MonocleAutomationServer? server = null;
        AnonymousPipeServerStream? c2sWrite = null;
        AnonymousPipeClientStream? c2sRead = null;
        AnonymousPipeServerStream? s2cWrite = null;
        AnonymousPipeClientStream? s2cRead = null;

        try
        {
            shm = MonocleSharedMemory.CreateInMemory();
            var controller = new MonocleInputController(displayConfig);
            var host = new HeadlessMonocleAutomationHost(controller, shm, frameCapture, sandbox.OpenVrPathsFile);
            string rpcPipeName = $"monocle-rpc-{Guid.NewGuid():N}";
            server = new MonocleAutomationServer(host, rpcPipeName);

            c2sWrite = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.None);
            c2sRead = new AnonymousPipeClientStream(PipeDirection.In, c2sWrite.GetClientHandleAsString());
            s2cWrite = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.None);
            s2cRead = new AnonymousPipeClientStream(PipeDirection.In, s2cWrite.GetClientHandleAsString());

            var serverCts = new CancellationTokenSource();
            var client = MonocleTestClient.FromStreams(s2cRead, c2sWrite, leaveOpen: false);
            Task serveTask = Task.Run(() => server.ServeStreamAsync(c2sRead, s2cWrite, serverCts.Token));

            return new MonocleSandboxFixture(
                sandbox: sandbox,
                client: client,
                rpcPipeName: rpcPipeName,
                preExistingSteamVrPids: [],
                sharedMemory: shm,
                inProcessHost: host,
                inProcessServer: server,
                inProcessServeTask: serveTask,
                serverReadStream: c2sRead,
                serverWriteStream: s2cWrite,
                ctsOverride: serverCts);
        }
        catch
        {
            c2sWrite?.Dispose();
            c2sRead?.Dispose();
            s2cWrite?.Dispose();
            s2cRead?.Dispose();
            server?.Dispose();
            shm?.Dispose();
            sandbox.Dispose();
            throw;
        }
    }

    private MonocleSandboxFixture(
        SteamVrSandbox sandbox,
        MonocleTestClient client,
        string rpcPipeName,
        HashSet<int> preExistingSteamVrPids,
        MonocleSharedMemory? sharedMemory,
        HeadlessMonocleAutomationHost? inProcessHost,
        MonocleAutomationServer? inProcessServer,
        Task? inProcessServeTask,
        Stream? serverReadStream,
        Stream? serverWriteStream,
        CancellationTokenSource ctsOverride)
    {
        Sandbox = sandbox;
        Client = client;
        RpcPipeName = rpcPipeName;
        _preExistingSteamVrPids = preExistingSteamVrPids;
        SharedMemory = sharedMemory;
        InProcessHost = inProcessHost;
        _inProcessServer = inProcessServer;
        _inProcessServeTask = inProcessServeTask;
        _serverReadStream = serverReadStream;
        _serverWriteStream = serverWriteStream;
        _serverCts = ctsOverride;
    }

    /// <summary>
    /// Launches an external headless Monocle host process inside an isolated SteamVrSandbox and connects
    /// a strongly-typed MonocleTestClient over its dedicated JSON-RPC named pipe.
    /// </summary>
    public static async Task<MonocleSandboxFixture> LaunchExternalHostAsync(
        string hostExecutablePath,
        string driverDirectory,
        IEnumerable<string>? extraArguments = null,
        string? steamVrRuntimePath = null,
        DisplayConfig? displayConfig = null,
        int connectTimeoutMs = 15_000,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(hostExecutablePath) || !File.Exists(hostExecutablePath))
        {
            throw new FileNotFoundException("Monocle host executable not found.", hostExecutablePath);
        }

        HashSet<int> preExistingPids = SnapshotSteamVrPids();
        SteamVrSandbox sandbox = SteamVrSandbox.Create(
            driverDirectory: driverDirectory,
            steamVrRuntimePath: steamVrRuntimePath,
            displayConfig: displayConfig);

        string rpcPipeName = $"monocle-rpc-{Guid.NewGuid():N}";
        Process? process = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Path.GetFullPath(hostExecutablePath),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            psi.ArgumentList.Add("--headless");
            psi.ArgumentList.Add("--rpc-pipe");
            psi.ArgumentList.Add(rpcPipeName);
            if (displayConfig.HasValue)
            {
                DisplayConfig dc = displayConfig.Value;
                psi.ArgumentList.Add("--display-width");
                psi.ArgumentList.Add(dc.RenderWidth.ToString(CultureInfo.InvariantCulture));
                psi.ArgumentList.Add("--display-height");
                psi.ArgumentList.Add(dc.RenderHeight.ToString(CultureInfo.InvariantCulture));
                psi.ArgumentList.Add("--hz");
                psi.ArgumentList.Add(dc.RefreshRateHz.ToString(CultureInfo.InvariantCulture));
                psi.ArgumentList.Add("--hfov");
                psi.ArgumentList.Add(dc.HorizontalFovDegrees.ToString(CultureInfo.InvariantCulture));
            }
            if (extraArguments is not null)
            {
                foreach (string arg in extraArguments)
                {
                    psi.ArgumentList.Add(arg);
                }
            }

            foreach (KeyValuePair<string, string> env in sandbox.BuildEnvironmentVariables())
            {
                psi.Environment[env.Key] = env.Value;
            }
            psi.Environment[MonocleAutomationServer.PipeEnvVar] = DriverPipeProtocol.ToFullWindowsPipePath(rpcPipeName);

            process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to launch Monocle host '{hostExecutablePath}'.");

            var sw = Stopwatch.StartNew();
            MonocleTestClient? client = null;
            while (client is null)
            {
                if (process.HasExited)
                {
                    string stderr = await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                    throw new InvalidOperationException($"Monocle host exited early with code {process.ExitCode}: {stderr}");
                }

                int remaining = Math.Max(100, connectTimeoutMs - (int)sw.ElapsedMilliseconds);
                try
                {
                    client = await MonocleTestClient.ConnectPipeAsync(rpcPipeName, Math.Min(remaining, 500), cancellationToken).ConfigureAwait(false);
                }
                catch (TimeoutException) when (sw.ElapsedMilliseconds < connectTimeoutMs)
                {
                    await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                }
                catch (IOException) when (sw.ElapsedMilliseconds < connectTimeoutMs)
                {
                    await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                }
            }

            return new MonocleSandboxFixture(
                sandbox: sandbox,
                client: client,
                rpcPipeName: rpcPipeName,
                preExistingSteamVrPids: preExistingPids,
                hostProcess: process);
        }
        catch
        {
            TerminateHostProcess(process);
            ReapSandboxSteamVrProcesses(preExistingPids);
            sandbox.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (_hostProcess is not null && !_hostProcess.HasExited)
            {
                Client.ShutdownAsync().GetAwaiter().GetResult();
                _hostProcess.WaitForExit(2000);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or MonocleRpcException or InvalidOperationException)
        {
            Trace.TraceInformation($"Graceful RPC shutdown skipped during fixture teardown: {ex.Message}");
        }

        _serverCts.Cancel();
        Client.Dispose();
        _serverReadStream?.Dispose();
        _serverWriteStream?.Dispose();
        WaitInProcessServer();
        _inProcessServer?.Dispose();
        InProcessHost?.Dispose();
        SharedMemory?.Dispose();

        if (_hostProcess is not null)
        {
            TerminateHostProcess(_hostProcess);
            ReapSandboxSteamVrProcesses(_preExistingSteamVrPids);
        }

        Sandbox.Dispose();
        _serverCts.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (_hostProcess is not null && !_hostProcess.HasExited)
            {
                using var shutdownCts = new CancellationTokenSource(2000);
                await Client.ShutdownAsync(shutdownCts.Token).ConfigureAwait(false);
                _hostProcess.WaitForExit(2000);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or MonocleRpcException or OperationCanceledException or InvalidOperationException)
        {
            Trace.TraceInformation($"Graceful RPC shutdown skipped during async fixture teardown: {ex.Message}");
        }

        _serverCts.Cancel();
        await Client.DisposeAsync().ConfigureAwait(false);
        if (_serverReadStream is not null) await _serverReadStream.DisposeAsync().ConfigureAwait(false);
        if (_serverWriteStream is not null) await _serverWriteStream.DisposeAsync().ConfigureAwait(false);
        WaitInProcessServer();
        _inProcessServer?.Dispose();
        InProcessHost?.Dispose();
        SharedMemory?.Dispose();

        if (_hostProcess is not null)
        {
            TerminateHostProcess(_hostProcess);
            ReapSandboxSteamVrProcesses(_preExistingSteamVrPids);
        }

        Sandbox.Dispose();
        _serverCts.Dispose();
    }

    private void WaitInProcessServer()
    {
        if (_inProcessServeTask is null) return;
        try
        {
            _inProcessServeTask.Wait(500);
        }
        catch (AggregateException ex) when (ex.InnerExceptions.All(static e => e is OperationCanceledException or IOException or ObjectDisposedException))
        {
            // Expected teardown completion.
        }
    }

    private static void TerminateHostProcess(Process? process)
    {
        if (process is null) return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            Trace.TraceWarning($"Could not terminate host process tree: {ex.Message}");
        }
        finally
        {
            process.Dispose();
        }
    }

    private static HashSet<int> SnapshotSteamVrPids()
    {
        var pids = new HashSet<int>();
        foreach (string name in SteamVrProcessNames)
        {
            foreach (Process p in Process.GetProcessesByName(name))
            {
                try
                {
                    pids.Add(p.Id);
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        return pids;
    }

    private static void ReapSandboxSteamVrProcesses(HashSet<int> preExistingPids)
    {
        foreach (string name in SteamVrProcessNames)
        {
            foreach (Process p in Process.GetProcessesByName(name))
            {
                try
                {
                    if (preExistingPids.Contains(p.Id))
                    {
                        continue;
                    }

                    if (!p.HasExited)
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(2000);
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    Trace.TraceWarning($"Failed to reap sandbox SteamVR process '{name}' ({p.Id}): {ex.Message}");
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
    }
}
