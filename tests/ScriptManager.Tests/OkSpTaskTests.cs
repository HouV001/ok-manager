using System.Text.RegularExpressions;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

/// <summary>Xicheng-Z/ok-sp keeps its tasks in src/task_registry.py and always exits with code 0.</summary>
public sealed class OkSpTaskTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ok-manager-oksp-");

    public void Dispose() => _folder.Delete(recursive: true);

    private void Write(string path, string text)
    {
        var full = Path.Combine(_folder.FullName, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private const string Registry = """
        TASKS = index((
            Task('DailyUnifiedTask', MANUAL, DAILY, 'check', f'勾上的按顺序做完 · {STOP_TIP}'),
            Task('CombatTask', MANUAL, icon='bolt', mode='combat', number=6, old_name='自动战斗（单场测试）', advanced_for='CombatAssist'),
            Task('TrainingTask', MANUAL, GROW, 'sword', f'按目标刷材料 · {STOP_TIP}', number=7, old_name='自动历练（最高已解锁）'),
            Task('CoffeeTask', MANUAL, COINS, 'cup', f'自动制作咖啡 · {STOP_TIP}', 'ActivityTask', 'activities', number=3),
            Task('GachaTask', PAGE),
            Task('LauncherTask', LAUNCH),
        ))
        """;

    [Fact]
    public void TasksComeFromTheRegistryWhenTheConfigHasNoList()
    {
        Write("src/config.py", "config = {\n    'onetime_tasks': [list(item) for item in MANUAL_TASKS + PAGE_TASKS],\n}");
        Write("src/task_registry.py", Registry);
        Write("src/tasks/DailyUnifiedTask.py", "class DailyUnifiedTask(Base):\n    def __init__(self):\n        self.name = '一键日常'\n");
        Write("src/tasks/TrainingTask.py", "class TrainingTask(CombatTask):\n    def __init__(self):\n        self.name = '自动历练'\n");
        Write("src/tasks/ActivityTask.py", "class _ActivityTask(Base):\n    def __init__(self):\n        self.name = self.title\n\nclass CoffeeTask(_ActivityTask):\n    title, mode, player = '咖啡工坊', 'coffee', coffee.Player\n");

        var tasks = OkScriptTaskService.LoadTasks(_folder.FullName);

        Assert.Equal(["DailyUnifiedTask", "TrainingTask", "CoffeeTask"], tasks.Select(t => t.ClassName));
        Assert.Equal(["一键日常", "自动历练", "咖啡工坊"], tasks.Select(t => t.Name));
        Assert.Equal("src.tasks.ActivityTask", tasks[2].Module);
        Assert.Equal("DailyUnifiedTask", OkScriptTaskService.SelectDefaultTask(tasks)!.ClassName);
        // It refuses -e, and its own numbers mean other tasks.
        Assert.Equal("-t DailyUnifiedTask --headless", OkScriptTaskService.AppendTaskArguments("", tasks[0], headless: false));
        Assert.Equal("-t CoffeeTask --headless -r 1920x1080", OkScriptTaskService.AppendTaskArguments(null, tasks[2], new GameResolution(1920, 1080)));
    }

    [Fact]
    public void AListInTheConfigStillWins()
    {
        Write("src/config.py", "config = {'onetime_tasks': [['src.tasks.DailyTask', 'DailyTask']]}");
        Write("src/task_registry.py", Registry);
        var task = Assert.Single(OkScriptTaskService.LoadTasks(_folder.FullName));
        Assert.Equal("-t 1 -e --headless", OkScriptTaskService.BuildTaskArguments(task));
    }

    private sealed class Script(LogHubService logs, params (LogLevelKind Stream, string Text)[] lines) : IScriptSessionRunner
    {
        public ExecutionSessionMode SessionMode => ExecutionSessionMode.MainDesktop;
        public bool IsRunning(string scriptId) => false;
        public Task StopAsync(string scriptId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<ScriptRunResult> RunAsync(ScriptManifest manifest, string? argumentsOverride = null, CancellationToken cancellationToken = default, RunCapture? capture = null)
        {
            foreach (var (stream, text) in lines) logs.Log(manifest.Id, stream, "x", text);
            return Task.FromResult(new ScriptRunResult(manifest.Id, 0, false));
        }
    }

    // As OK-WW and ok-sp wrote it: the reason is at the end of the traceback, after the exception that led to it.
    [Theory]
    [InlineData("📅 Daily Task", "Daily Task：Windows 未允许切到前台。请从助手窗口手动启动任务。")]
    [InlineData("启动白银之城", "启动白银之城：Windows 未允许切到前台。请从助手窗口手动启动任务。")]
    public async Task ATaskThatBreaksOffTellsWhy(string task, string expected)
    {
        using var logs = new LogHubService(new AppPaths(_folder.FullName));
        var manifest = new ScriptManifest
        {
            Id = "ok-x", Name = "x", Executable = "x.exe", IsOkScript = true, IsQueueRun = true, QueueWaitForExitOnFailure = true,
            FailureLogPattern = @"\bTaskExecutor:.*exception stopped\b"
        };
        const LogLevelKind Out = LogLevelKind.StdOut, Err = LogLevelKind.StdErr;
        var script = new Script(logs,
            (Out, "2026-12-27 15:08:53,380 INFO TaskExecutor LauncherTask:等待"),
            (Err, $"2026-12-27 15:08:53,387 ERROR TaskExecutor TaskExecutor:{task} exception stopped Traceback (most recent call last):"),
            (Err, "  File \"x.py\", line 1, in run"),
            (Err, "pywintypes.error: (0, 'SetForegroundWindow', 'No error message is available')"),
            (Err, ""),
            (Out, "2026-12-27 15:08:53,390 INFO MainThread ok:something else"),
            (Err, "The above exception was the direct cause of the following exception:"),
            (Err, "    raise RuntimeError('Windows 未允许切到前台。请从助手窗口手动启动任务。') from exc"),
            (Err, "RuntimeError: Windows 未允许切到前台。请从助手窗口手动启动任务。"),
            (Err, "2026-12-27 15:08:54,000 ERROR MainThread x: later"),
            (Err, "    other()"),
            (Err, "ValueError: 与它无关"));
        var result = await new ScriptExecutionCoordinator([script], logs).RunAsync(manifest, ExecutionSessionMode.MainDesktop);
        Assert.Equal(RunHistoryItemStatus.Failed, result.GetHistoryStatus());
        Assert.EndsWith(expected, result.ErrorMessage);
    }

    // OK-WW mostly raises a plain Exception, and some projects have names of their own for what can go wrong.
    [Theory]
    [InlineData("Exception: Can't find the boss: try again", "Tacet：Can't find the boss: try again")]
    [InlineData("src.daily_flow.window_retry.WindowTemporarilyBlocked: 所选窗口不在前台，已停止输入。", "Tacet：所选窗口不在前台，已停止输入。")]
    [InlineData("src.task.UnreadableRewardDetail", "Tacet：src.task.UnreadableRewardDetail")]
    [InlineData("ok.task.exceptions.WaitFailedException", "Main_OkNotSeen")]
    public async Task AnyExceptionIsRead(string line, string expected)
    {
        if (expected.StartsWith("Main_", StringComparison.Ordinal)) expected = "Tacet：" + ScriptManager.Core.Localization.Loc.Get(expected);
        using var logs = new LogHubService(new AppPaths(_folder.FullName));
        var project = new ScriptManifest { Id = "ok-x", Name = "x", Executable = "x.exe", IsOkScript = true };
        const LogLevelKind Err = LogLevelKind.StdErr;
        var result = await new ScriptExecutionCoordinator([new Script(logs,
            (Err, "2026-12-27 15:08:53,387 ERROR TaskExecutor TaskExecutor:🌊 Tacet exception stopped Traceback (most recent call last):"),
            (Err, "  File \"x.py\", line 1, in run"),
            (Err, "           ^^^^^^"),
            (Err, line),
            (Err, "note: the second line of a message"),
            (Err, "During handling of the above exception, another exception occurred:"))], logs)
            .RunAsync(ManifestService.CreateQueueRunManifest(project, selectedOkScriptTask: true, okScriptTask: new OkScriptTask(1, "a", "b") { Name = "🌊 Tacet" }), ExecutionSessionMode.MainDesktop);
        Assert.EndsWith(expected, result.ErrorMessage);
    }

    private const string At = "2026-12-27 17:35:15,857 INFO MainThread start_controller:";
    private const string Unknown = At + "start_device: {'nick': 'x.exe', 'connected': False, 'full_path': '', 'real_hwnd': 0}";
    private const string Known = At + "start_device: {'nick': 'x.exe', 'connected': False, 'full_path': 'C:\\\\x.exe', 'real_hwnd': 0}";
    private const string Started = At + "starting game C:\\x.exe", Look = At + "test check_device_error msg: x.exe is not connected, please select the game window.";
    private const string Small = At + "check_device_error: resolution_error: 1024x768, 16:9 only", Black = At + "check_device_error: try_capture_a_frame returned None";
    private const string Hidden = At + "waiting for game to start: Window is minimized or out of screen", TimeUp = At + "waiting for game to start timed out: whatever";

    // OK-WW ends with exit code 0 when it cannot even begin; that used to count as done.
    [Theory]
    [InlineData("Main_OkNoGame", null, Unknown)]
    [InlineData("Main_OkNotStarted", null, Known)]
    [InlineData("Main_OkStartTimeout", null, Unknown, Started)] // It found the game by itself.
    [InlineData("Main_OkStartTimeout", null, Known, Started, Look, Black, Look, TimeUp)]
    [InlineData("Main_OkNoPicture", null, Known, Started, Look, Look, Black, TimeUp)]
    [InlineData("Main_OkNoPicture", null, Look, Hidden, TimeUp)]
    [InlineData("Main_OkWindowSize", "1024x768, 16:9 only", Look, Black, Look, Small, TimeUp)]
    public async Task ATaskThatCannotStartTellsWhy(string text, string? detail, params string[] before)
    {
        using var logs = new LogHubService(new AppPaths(_folder.FullName));
        var project = new ScriptManifest { Id = "ok-x", Name = "x", Executable = "x.exe", IsOkScript = true };
        var run = ManifestService.CreateQueueRunManifest(project, selectedOkScriptTask: true, okScriptTask: new OkScriptTask(1, "a", "DailyTask") { Name = "📅 Daily Task" });
        Assert.True(run.QueueWaitForExitOnFailure);
        var game = before.Select(line => (LogLevelKind.StdOut, line)).ToArray();
        (LogLevelKind, string)[] end =
        [
            (LogLevelKind.StdErr, "2026-12-27 17:35:15,857 ERROR MainThread ok:start error Traceback (most recent call last):"),
            (LogLevelKind.StdErr, "    raise RuntimeError(f'Start task failed: {task.name}')"),
            (LogLevelKind.StdErr, "RuntimeError: Start task failed: 📅 Daily Task")
        ];
        await Tells([.. game, .. end]);
        await Tells([.. end, .. game]); // Two streams, so either may be behind.

        async Task Tells((LogLevelKind, string)[] lines)
        {
            var result = await new ScriptExecutionCoordinator([new Script(logs, lines)], logs).RunAsync(run, ExecutionSessionMode.MainDesktop);
            Assert.EndsWith(detail is null ? ScriptManager.Core.Localization.Loc.Get(text) : ScriptManager.Core.Localization.Loc.Format(text, detail), result.ErrorMessage);
        }
    }

    [Fact]
    public async Task OnlyTheTaskItselfCanFailTheRun()
    {
        using var logs = new LogHubService(new AppPaths(_folder.FullName));
        var project = new ScriptManifest { Id = "ok-x", Name = "x", Executable = "x.exe", IsOkScript = true, QueueFailurePattern = "own pattern" };
        async Task<string?> Run(string line, string? name = "🌀 Farm 4C Echo (x*)") => (await new ScriptExecutionCoordinator([new Script(logs, (LogLevelKind.StdErr, line))], logs)
            .RunAsync(ManifestService.CreateQueueRunManifest(project, selectedOkScriptTask: true, okScriptTask: new OkScriptTask(3, "a", "FarmEchoTask") { Name = name }), ExecutionSessionMode.MainDesktop)).ErrorMessage;
        const string Stopped = "2026-12-27 17:35:15,857 ERROR TaskExecutor TaskExecutor:";
        Assert.NotNull(await Run(Stopped + "🌀 Farm 4C Echo (x*) exception stopped Traceback (most recent call last):"));
        Assert.Null(await Run(Stopped + "🌸 Auto Pick exception stopped Traceback (most recent call last):")); // A helper.
        Assert.NotNull(await Run(Stopped + "anything exception stopped", name: null));
        Assert.NotNull(await Run("own pattern"));
        // In a child session the project keeps its window open, so it has to be ended.
        project.QueueFailurePattern = null;
        Assert.False(ManifestService.CreateQueueRunManifest(project, selectedOkScriptTask: true, okScriptTask: new OkScriptTask(3, "a", "b"), headless: false).QueueWaitForExitOnFailure);
    }

    [Fact]
    public void AProjectIsToldWhereItsGameIsOnlyWhenItDoesNotKnow()
    {
        Write("src/config.py", "config = {'onetime_tasks': [['src.tasks.DailyTask', 'DailyTask']]}");
        Write("game/Game.exe", "");
        var game = Path.Combine(_folder.FullName, "game", "Game.exe");
        string? Known() => System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(_folder.FullName, "configs", "devices.json")))!["pc_full_path"]!.GetValue<string>();
        string? Provide(string? process = "Game.exe") => OkScriptGamePath.Provide(_folder.FullName, process, _ => game);

        Assert.Null(Provide(process: null));
        Assert.Equal(game, Provide()); // Before its first run there is no file yet.
        Assert.Equal(game, Known());
        Assert.Null(Provide());
        Write("configs/devices.json", """{"preferred": "pc", "pc_full_path": "", "capture": "windows"}""");
        Assert.Equal(game, Provide());
        Assert.Contains("\"preferred\": \"pc\"", File.ReadAllText(Path.Combine(_folder.FullName, "configs", "devices.json")));
        Write("configs/devices.json", """{"pc_full_path": "D:\\Gone\\Game.exe"}"""); // It was moved.
        Assert.Equal(game, Provide());
        Write("configs/devices.json", "{ half");
        Assert.Null(Provide());
        Assert.Null(OkScriptGamePath.Provide(_folder.FullName, "Game.exe", _ => null));
    }

    [Theory]
    [InlineData("2026-12-27 13:26:25,1 INFO TaskExecutor DailyUnifiedTask:info_set 结论 一键日常 · 开始前｜未执行：没有启用任何项目｜建议：在高级设置开启需要的项目",
        "一键日常 · 开始前｜未执行：没有启用任何项目｜建议：在高级设置开启需要的项目")]
    [InlineData("2026-12-27 13:26:25,1 INFO TaskExecutor HotelTask:info_set 结果 希尔伯特旅馆 · 战斗｜等待超时：没有进入战斗｜建议：重试", "希尔伯特旅馆 · 战斗｜等待超时：没有进入战斗｜建议：重试")]
    [InlineData("2026-12-27 13:25:59,0 ERROR TaskExecutor TaskExecutor:启动白银之城 exception stopped Traceback (most recent call last):", "启动白银之城 exception stopped")]
    [InlineData("2026-12-27 13:25:59,0 INFO TaskExecutor TaskExecutor:TaskDisabledException, continue 启动白银之城", "")]
    [InlineData("2026-12-27 10:43:50,5 INFO TaskExecutor DailyUnifiedTask:info_set 结论 一键日常 · 城中漫游/足迹｜部分完成：还差 80 足迹｜建议：手动完成", null)]
    [InlineData("2026-12-27 10:43:50,5 INFO TaskExecutor GachaTask:info_set 结果 导入抽卡记录 · 本轮结束｜已结束：新增 43 条｜建议：无需操作", null)]
    [InlineData("2026-12-27 10:43:50,5 INFO TaskExecutor DailyUnifiedTask:info_set 结果 · 邮件 已跳过（无可领）：领取全部未亮，已回到主菜单，继续下一项", null)]
    [InlineData("2026-12-27 10:43:50,5 INFO TaskExecutor DailyUnifiedTask:info_set 结果统计 已完成 0 · 已跳过 1 · 未开始 0", null)]
    public void FailuresAreReadFromWhatItSays(string line, string? reason)
    {
        var scripts = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "scripts"));
        var manifest = System.Text.Json.JsonSerializer.Deserialize<ScriptManifest>(File.ReadAllText(Path.Combine(scripts, "ok-sp-xicheng-z.json")), ManifestService.JsonOptions)!;
        Assert.True(manifest.QueueWaitForExitOnFailure);
        var match = Regex.Match(line, manifest.QueueFailurePattern!, RegexOptions.CultureInvariant);
        Assert.Equal(reason is not null, match.Success);
        if (reason is not null) Assert.Equal(reason, match.Groups["reason"].Value.Trim());
    }
}
