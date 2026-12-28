using System.Diagnostics;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class ExecutionAndPipeTests : IDisposable
{
    private readonly string _tempRoot;

    public ExecutionAndPipeTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerExecTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Theory]
    [InlineData("ScriptManager.App.exe", "ScriptManager.Agent.exe")]
    [InlineData("ScriptManager.App.Compat.exe", "ScriptManager.Agent.Compat.exe")]
    [InlineData("dotnet.exe", "ScriptManager.Agent.exe")]
    public void PublishedAgentMatchesTheRunningHost(string app, string expected)
    {
        var exe = Path.Combine(_tempRoot, app);
        foreach (var name in new[] { "ScriptManager.Agent.exe", "ScriptManager.Agent.Compat.exe" })
            File.WriteAllText(Path.Combine(_tempRoot, name), "");
        Assert.Equal(Path.Combine(_tempRoot, "agent", "ScriptManager.Agent.exe"),
            new AppPaths(_tempRoot, exe).AgentExecutablePath);
        File.WriteAllText(Path.Combine(_tempRoot, "ScriptManager.Agent.dll"), "");
        Assert.Equal(Path.Combine(_tempRoot, expected), new AppPaths(_tempRoot, exe).AgentExecutablePath);
    }

    [Fact]
    public async Task JobObject_TerminatesEntireProcessTreeOnDispose()
    {
        using var job = new JobObject();
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c ping -n 30 127.0.0.1 >nul",
            UseShellExecute = false,
            CreateNoWindow = true
        })!;

        job.AssignProcess(proc);
        Assert.False(proc.HasExited);

        job.Dispose();

        await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(proc.HasExited);
    }

    [Fact]
    public async Task MainDesktopRunner_StreamsLogsAndPersistsToFile()
    {
        var paths = new AppPaths(_tempRoot);
        using var logs = new LogHubService(paths);
        using var runner = new MainDesktopScriptRunner(paths, logs, new Win32ProcessJobFactory());

        // stdout and stderr handlers can publish concurrently.
        var captured = new System.Collections.Concurrent.ConcurrentQueue<LogEntry>();
        logs.EntryLogged += captured.Enqueue;

        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var manifest = new ScriptManifest
        {
            Id = "echo-test",
            Name = "Echo Test",
            Executable = cmdPath,
            Arguments = "/c echo hello-stdout && echo hello-stderr 1>&2",
            InstallDirectory = _tempRoot
        };

        var result = await runner.RunAsync(manifest);

        Assert.Equal(0, result.ExitCode);
        Assert.False(result.WasCancelled);
        Assert.Contains(captured, e => e.ScriptId == "echo-test" && e.Level == LogLevelKind.StdOut && e.Message.Contains("hello-stdout"));
        Assert.Contains(captured, e => e.ScriptId == "echo-test" && e.Level == LogLevelKind.StdErr && e.Message.Contains("hello-stderr"));

        var logFile = logs.GetLogFilePath("echo-test");
        Assert.True(File.Exists(logFile));
        var content = await File.ReadAllTextAsync(logFile);
        Assert.Contains("hello-stdout", content);
    }

    [Fact]
    public async Task ARunThatLeavesItsGameOpenDoesSoEvenWhenItIsEndedFromOutside()
    {
        using var logs = new LogHubService(new AppPaths(_tempRoot));
        using var runner = new MainDesktopScriptRunner(new AppPaths(_tempRoot), logs, new Win32ProcessJobFactory());
        await using var play = new PretendGame(_tempRoot);
        play.Manifest.KeepGame = true;

        using var completed = new CancellationTokenSource(); // As when the log says that the work is done.
        var run = runner.RunAsync(play.Manifest, cancellationToken: completed.Token);
        await play.IsRunningAsync();
        await completed.CancelAsync();

        Assert.True((await run.WaitAsync(TimeSpan.FromSeconds(10))).WasCancelled);
        await play.HasStoppedAsync(keptGame: true);
    }

    private static string FindAgent()
    {
        // Locate built ScriptManager.Agent.exe
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        // The agent targets a Windows 10 SDK framework (for Windows.Graphics.Capture); prefer the configuration
        // these tests were built in, so a stale build of the other one is not picked up.
        const string agentFramework = "net10.0-windows10.0.19041.0";
        var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
            ? "Release"
            : "Debug";
        var otherConfiguration = configuration == "Release" ? "Debug" : "Release";
        var agentExe = Path.Combine(repoRoot, "src", "ScriptManager.Agent", "bin", configuration, agentFramework, "ScriptManager.Agent.exe");
        if (!File.Exists(agentExe))
        {
            agentExe = Path.Combine(repoRoot, "src", "ScriptManager.Agent", "bin", otherConfiguration, agentFramework, "ScriptManager.Agent.exe");
        }
        Assert.True(File.Exists(agentExe), $"Expected built agent at {agentExe}");
        return agentExe;
    }

    [Fact]
    public async Task ChildSessionPipeHost_CommunicatesWithRealAgentProcess()
    {
        var paths = new AppPaths(_tempRoot);
        using var logs = new LogHubService(paths);
        using var pipeHost = new ChildSessionPipeHost(logs);

        var pipeName = "OKManager.TestPipe." + Guid.NewGuid().ToString("N");
        pipeHost.StartListening(pipeName);

        var agentExe = FindAgent();

        // stdout and stderr handlers can publish concurrently.
        var captured = new System.Collections.Concurrent.ConcurrentQueue<LogEntry>();
        logs.EntryLogged += captured.Enqueue;

        using var agentProc = Process.Start(new ProcessStartInfo
        {
            FileName = agentExe,
            Arguments = $"--pipe \"{pipeName}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        })!;

        try
        {
            var connected = await pipeHost.WaitForAgentAsync(TimeSpan.FromSeconds(10));
            Assert.True(connected, "Agent failed to connect to Named Pipe.");

            var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            var manifest = new ScriptManifest
            {
                Id = "pipe-script",
                Name = "Pipe Script",
                Executable = cmdPath,
                SupportsChildSession = true
            };

            var runResult = await pipeHost.RunScriptAsync(
                manifest,
                cmdPath,
                "/c echo hello-over-named-pipe",
                _tempRoot);

            Assert.Equal(0, runResult.ExitCode);
            Assert.False(runResult.WasCancelled);
            Assert.Contains(captured, e => e.ScriptId == "pipe-script" && e.Message.Contains("hello-over-named-pipe"));

            await pipeHost.ShutdownAgentAsync();
            await agentProc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(agentProc.HasExited);
        }
        finally
        {
            if (!agentProc.HasExited)
            {
                agentProc.Kill(entireProcessTree: true);
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MainDesktopRunner_StopsTheTaskWithOrWithoutItsGame(bool keepGame)
    {
        var paths = new AppPaths(_tempRoot);
        using var logs = new LogHubService(paths);
        using var runner = new MainDesktopScriptRunner(paths, logs, new Win32ProcessJobFactory());
        await using var play = new PretendGame(_tempRoot);

        var run = runner.RunAsync(play.Manifest);
        await play.IsRunningAsync();
        if (keepGame) runner.KeepGame(play.Manifest.Id);
        await runner.StopAsync(play.Manifest.Id);

        var result = await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(result.WasCancelled);
        await play.HasStoppedAsync(keepGame);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Agent_StopsTheTaskWithOrWithoutItsGame(bool keepGame, bool all)
    {
        using var logs = new LogHubService(new AppPaths(_tempRoot));
        using var pipeHost = new ChildSessionPipeHost(logs);
        var pipeName = "OKManager.TestPipe." + Guid.NewGuid().ToString("N");
        pipeHost.StartListening(pipeName);
        using var agent = Process.Start(new ProcessStartInfo(FindAgent(), $"--pipe \"{pipeName}\"") { UseShellExecute = false, CreateNoWindow = true })!;
        await using var play = new PretendGame(_tempRoot);
        try
        {
            Assert.True(await pipeHost.WaitForAgentAsync(TimeSpan.FromSeconds(10)));
            var run = pipeHost.RunScriptAsync(play.Manifest, play.Manifest.Executable, play.Manifest.Arguments, _tempRoot);
            await play.IsRunningAsync();
            if (keepGame) pipeHost.KeepGame(play.Manifest.Id);
            await (all ? pipeHost.StopAllScriptsAsync() : pipeHost.StopScriptAsync(play.Manifest.Id));

            Assert.True((await run.WaitAsync(TimeSpan.FromSeconds(10))).WasCancelled);
            await play.HasStoppedAsync(keepGame);
            await pipeHost.ShutdownAgentAsync();
            await agent.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            if (!agent.HasExited) agent.Kill(entireProcessTree: true);
        }
    }

    /// <summary>A script that starts a game and a helper of its own, all without a window. Both are copies of cmd.exe under names nobody else has.</summary>
    private sealed class PretendGame : IAsyncDisposable
    {
        private readonly string _game = "Game" + Guid.NewGuid().ToString("N"), _helper = "Helper" + Guid.NewGuid().ToString("N");
        public ScriptManifest Manifest { get; }

        public PretendGame(string root)
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "game", "client")).FullName;
            root = Directory.CreateDirectory(Path.Combine(root, "script", "bin")).FullName;
            var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            File.Copy(cmd, Path.Combine(folder, _game + ".exe"));
            File.Copy(cmd, Path.Combine(root, _helper + ".exe"));
            string Start(string exe) => $"Start-Process '{exe}' -ArgumentList '/c ping -n 60 127.0.0.1' -WindowStyle Hidden";
            Manifest = new ScriptManifest
            {
                Id = "plays", Name = "Plays", InstallDirectory = root,
                Executable = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                Arguments = $"-NoProfile -Command \"{Start(Path.Combine(folder, _game + ".exe"))}; {Start(Path.Combine(root, _helper + ".exe"))}; Start-Sleep 60\"",
                GameWindow = new GameWindowSpec { Process = _game + ".exe" }
            };
        }

        private static bool Runs(string name) => Process.GetProcessesByName(name).Length > 0;

        private static async Task Until(Func<bool> happened)
        {
            for (var clock = Stopwatch.StartNew(); !happened(); await Task.Delay(50)) Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
        }

        public Task IsRunningAsync() => Until(() => Runs(_game) && Runs(_helper));

        public async Task HasStoppedAsync(bool keptGame)
        {
            await Until(() => !Runs(_helper));
            if (!keptGame) await Until(() => !Runs(_game));
            await Task.Delay(300);
            Assert.Equal(keptGame, Runs(_game));
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var process in Process.GetProcessesByName(_game).Concat(Process.GetProcessesByName(_helper))) process.Kill(entireProcessTree: true);
            await Until(() => !Runs(_game) && !Runs(_helper));
        }
    }

    [Fact]
    public async Task ChildSessionRunner_ReturnsCancelled_WhenLoginPromptIsCancelled()
    {
        var paths = new AppPaths(_tempRoot);
        using var logs = new LogHubService(paths);
        using var pipeHost = new ChildSessionPipeHost(logs);
        var runner = new ChildSessionScriptRunner(paths, logs, pipeHost, new CancelledLoginController());

        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var manifest = new ScriptManifest
        {
            Id = "cancelled-login-test",
            Name = "Cancelled Login Test",
            Executable = cmdPath,
            SupportsChildSession = true
        };

        var result = await runner.RunAsync(manifest);

        Assert.True(result.WasCancelled);
        Assert.Equal(-1, result.ExitCode);
        Assert.Equal("已取消 Windows 子会话登录。", result.ErrorMessage);
    }

    private sealed class CancelledLoginController : IChildSessionController
    {
        public ChildSessionConnectionState ConnectionState => ChildSessionConnectionState.Disconnected;
        public bool IsAgentConnected => false;
        public Task EnsureConnectedWithAgentAsync(CancellationToken cancellationToken = default)
            => Task.FromException(new OperationCanceledException("已取消 Windows 子会话登录。"));
        public Task DisconnectAsync() => Task.CompletedTask;
    }

    [Fact]
    public void ChildSessionEnvironmentService_ReportsStatusWithoutThrowing()
    {
        var env = new ChildSessionEnvironmentService().CheckEnvironment();
        Assert.True(env.IsWindows64Bit);
        Assert.False(string.IsNullOrWhiteSpace(env.TermServiceStatus));
        Assert.False(string.IsNullOrWhiteSpace(env.ScheduleServiceStatus));
    }

    [Fact]
    public void ShortcutMessage_SurvivesThePipe()
    {
        var line = new AgentMessage { Type = AgentMessageType.SendShortcut, Shortcut = ChildSessionShortcuts.WindowSwitcher }.SerializeLine();
        var back = AgentMessage.DeserializeLine(line);

        Assert.NotNull(back);
        Assert.Equal(AgentMessageType.SendShortcut, back!.Type);
        Assert.Equal(ChildSessionShortcuts.WindowSwitcher, back.Shortcut);
        Assert.DoesNotContain('\n', line);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
