using System.Diagnostics;
using ScriptManager.App.ViewModels;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class GameTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ok-manager-games-");

    public void Dispose()
    {
        // Windows may hold on to a program's file for a moment after the program has ended.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                _folder.Delete(recursive: true);
                return;
            }
            catch (UnauthorizedAccessException) when (attempt < 20)
            {
                Thread.Sleep(100);
            }
        }
    }

    [Fact]
    public void ProjectsAreGroupedByTheirGame()
    {
        var games = GameCatalog.Build([
            ("m7a", "三月七小助手", "StarRail.exe"), ("okww", "OK-WW", "Client-Win64-Shipping.exe"), ("ok-sp", "A", "SilverPalaceClient-Win64-Shipping.exe"),
            ("ok-spa", "B", "silverpalaceclient-win64-shipping"), ("maa", "MAA", null), ("mine", "我的脚本", @"D:\\Games\\Some Game.exe")]);

        // The games with a page of their own come first, also the one nobody plays yet.
        Assert.Equal(["genshin", "wuthering-waves", "silver-palace", "star-rail", "some game"], games.Select(g => g.Id));
        Assert.Equal(["原神", "鸣潮", "白银之城", "崩坏：星穹铁道", "我的脚本"], games.Select(g => g.Name));
        Assert.Empty(games[0].ProjectIds);
        Assert.Contains("GenshinImpact", games[0].Processes);
        Assert.Equal(["ok-sp", "ok-spa"], games[2].ProjectIds);
        Assert.Equal(["Some Game"], games[4].Processes);
    }

    [Fact]
    public void EveryGameOfTheCatalogHasItsOwnName()
    {
        var scripts = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "scripts"));
        var manifests = Directory.GetFiles(scripts, "*.json").Select(f => System.Text.Json.JsonSerializer.Deserialize<ScriptManifest>(File.ReadAllText(f), ManifestService.JsonOptions)!).ToList();
        var games = GameCatalog.Build(manifests.Select(m => (m.Id, "?", m.GameWindow?.Process)));
        Assert.DoesNotContain(games, g => g.Name == "?");
        Assert.Equal(["ok-sp", "ok-sp-xicheng-z", "ok-spa"], games.Single(g => g.Id == "silver-palace").ProjectIds.Order(StringComparer.Ordinal));
        Assert.Equal(["okww"], games.Single(g => g.Id == "wuthering-waves").ProjectIds);
        Assert.Equal(["bettergi"], games.Single(g => g.Id == "genshin").ProjectIds);
    }

    /// <summary>A program with a name of its own that runs for a minute and has no window to ask.</summary>
    private Process StartGame(string name)
    {
        var path = Path.Combine(_folder.FullName, name + ".exe");
        if (!File.Exists(path)) File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), path);
        return Process.Start(new ProcessStartInfo(path, "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
    }

    [Fact]
    public async Task ClosingEndsEveryProcessOfTheGameAndNothingElse()
    {
        using var one = StartGame("okm-game-a");
        using var two = StartGame("okm-game-a");
        using var other = StartGame("okm-game-b");
        try
        {
            var found = GameProcesses.Find(["OKM-Game-A"]);
            Assert.Equal(new[] { one.Id, two.Id }.Order(), found.Select(p => p.Id).Order());
            Assert.All(found, p => Assert.Equal(GameProcesses.MainSession, p.SessionId));
            Assert.All(found, p => Assert.InRange((DateTimeOffset.Now - p.StartedAt!.Value).TotalSeconds, -1, 30));

            // A game in another session is none of its business.
            Assert.True(await GameProcesses.CloseAsync(["okm-game-a"], id => id != GameProcesses.MainSession));
            Assert.False(one.HasExited);

            Assert.True(await GameProcesses.CloseAsync(["okm-game-a"], _ => true));
            Assert.True(one.HasExited && two.HasExited);
            Assert.False(other.HasExited);
            Assert.True(await GameProcesses.CloseAsync(["okm-game-a"], _ => true)); // Closed already.
        }
        finally
        {
            foreach (var process in new[] { one, two, other }) if (!process.HasExited) process.Kill();
            await Task.WhenAll(one.WaitForExitAsync(), two.WaitForExitAsync(), other.WaitForExitAsync());
        }
    }

    [Fact]
    public async Task AGameThatComesBackIsClosedAgain()
    {
        using var first = StartGame("okm-game-c");
        Process? again = null;
        try
        {
            var closing = GameProcesses.CloseAsync(["okm-game-c"], _ => true);
            await first.WaitForExitAsync();
            again = StartGame("okm-game-c");
            Assert.True(await closing);
            Assert.True(again.HasExited);
        }
        finally
        {
            if (again is { HasExited: false }) again.Kill();
            again?.Dispose();
        }
    }

    [Fact]
    public async Task ALauncherWhoseGameNeverStartedDoesNotKeepTheRunGoing()
    {
        var game = Path.Combine(_folder.FullName, "Launcher Global", "Game", "Binaries", "Win64", "Palace.exe");
        var script = Path.Combine(_folder.FullName, "script");
        Directory.CreateDirectory(Path.Combine(script, "configs"));
        void Remember(string path) => File.WriteAllText(Path.Combine(script, "configs", "devices.json"),
            System.Text.Json.JsonSerializer.Serialize(new { pc_full_path = path, capture = "windows" }));
        var launcher = new JobProcessInfo(20, 5, Path.Combine(_folder.FullName, "Launcher Global", "1.2.8", "Launcher.exe"));
        GameProcessTracker Tracker() => new("Palace.exe", script, _ => []);

        Remember("none");
        Assert.Empty(Tracker().Observe([launcher]));
        Remember(Path.ChangeExtension(game, ".old")); // Some other program.
        Assert.Empty(Tracker().Observe([launcher]));

        Remember(game);
        var left = await new OneJob([launcher]).WaitForScriptProcessesExitAsync(Tracker(), null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal([20], left.Select(p => p.Id));
        // The script itself is still waited for.
        Assert.DoesNotContain(30, Tracker().Observe([launcher, new JobProcessInfo(30, 5, Path.Combine(script, "python", "python.exe"))]));
    }

    private sealed class OneJob(IReadOnlyList<JobProcessInfo> processes) : IProcessJob
    {
        public IReadOnlyList<JobProcessInfo> GetProcesses() => processes;
        public int ActiveProcessCount => processes.Count;
        public IReadOnlyList<int> GetProcessIds() => processes.Select(p => p.Id).ToList();
        public void AssignProcess(Process process) { }
        public void AssignProcessHandle(IntPtr processHandle) { }
        public void Terminate(uint exitCode = 1) { }
        public void KeepProcessesOnClose() { }
        public void Dispose() { }
    }

    // ---- Plans saved as a whole ----

    private SchedulingViewModel Plans(AppState state)
    {
        var paths = new AppPaths(_folder.FullName);
        var items = new[] { "A", "B" }.Select(id => new ScriptItemViewModel(new ScriptManifest { Id = id, Name = id, Executable = "a.exe" }, null, paths)).ToList();
        return new SchedulingViewModel(new StateStoreService(paths), state, new PowerCountdownViewModel()) { Projects = () => items };
    }

    private static ScheduleGroup Sequence(string name, params string[] projects) => new()
    {
        Name = name, Mode = PlanMode.Sequence, Times = [new ScheduledRunTime { Time = "06:00", Days = [DayOfWeek.Monday] }],
        Steps = projects.Select(p => new PlanTasks { Projects = { [p] = null } }).ToList()
    };

    [Fact]
    public async Task ASavedPlanReplacesTheOldOneInPlaceAndWaitsForItsNextTime()
    {
        var state = new AppState();
        var plans = Plans(state);
        var plan = plans.SavePlan(null, Sequence("one", "A", "B"));
        plans.SavePlan(null, Sequence("two", "B"));
        plans.SelectedPlan = plan;
        Assert.Equal(["one", "two"], state.Scheduling.Groups.Select(g => g.Name));
        Assert.Equal(ScheduledRunPlanner.FormatSlot(DateTime.Now)[..13], state.Scheduling.Groups[0].Times[0].LastFiredSlot![..13]);
        Assert.NotNull(plan.Times[0].DaysLabel);

        var model = state.Scheduling.Groups[0];
        var saved = plans.SavePlan(plan, Sequence("first", "B"));
        Assert.Same(model, state.Scheduling.Groups[0]); // The phone goes on calling it by the same id.
        Assert.Same(saved, plans.SelectedPlan);
        Assert.Equal(["first", "two"], plans.Groups.Select(g => g.Name));
        Assert.Equal(["B"], saved.Steps.SelectMany(s => s.Chosen).Select(m => m.Project.Id));

        // Each time with its own projects: the steps are kept for changing back, as on this page.
        var own = plans.SavePlan(saved, new ScheduleGroup { Name = "own", Mode = PlanMode.Timeline, Times = [new ScheduledRunTime { Time = "07:00", Tasks = new PlanTasks { Projects = { ["A"] = null } } }] });
        Assert.True(own.IsTimeline);
        Assert.Null(own.Times[0].DaysLabel);
        own.ModeIndex = 1;
        Assert.Equal(["B"], own.Steps.SelectMany(s => s.Chosen).Select(m => m.Project.Id));
        Assert.Equal("06:00", model.Times.Single().Time);

        plans.RemovePlan(own);
        Assert.Equal(["two"], state.Scheduling.Groups.Select(g => g.Name));
        await plans.SaveNowAsync();
        Assert.Equal(["two"], new StateStoreService(new AppPaths(_folder.FullName)).Load().Scheduling.Groups.Select(g => g.Name));
    }

    [Fact]
    public async Task GamesAreClosedAfterEachProjectUnlessSwitchedOff()
    {
        Assert.True(new SchedulingSettings().CloseGameAfterRun);
        Assert.False(new SchedulingSettings { CloseGameAfterRun = false }.Clone().CloseGameAfterRun);
        var state = new AppState();
        var plans = Plans(state);
        Assert.True(plans.CloseGameAfterRun);
        plans.CloseGameAfterRun = false;
        Assert.False(state.Scheduling.CloseGameAfterRun);
        // The switch saves by itself, on another thread.
        var store = new StateStoreService(new AppPaths(_folder.FullName));
        for (var i = 0; i < 100 && (!File.Exists(Path.Combine(_folder.FullName, "state.json")) || store.Load().Scheduling.CloseGameAfterRun); i++) await Task.Delay(50);
        Assert.False(store.Load().Scheduling.CloseGameAfterRun);
    }
}
