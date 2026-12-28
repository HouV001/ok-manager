using System.Diagnostics;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.App.ViewModels;

/// <summary>The games themselves: which are open on this PC, and closing them. Everything here runs on the UI thread.</summary>
public partial class MainViewModel
{
    private const int LookAtGamesEveryMs = 2000;

    private readonly Dictionary<string, Task<bool>> _closingGames = [];
    private readonly HashSet<string> _stubbornGames = [];
    private readonly HashSet<string> _gamesToClose = []; // The user says so, while a queue plays them.
    private IReadOnlyList<GameProcess> _openGames = [];
    private long _gamesSeenAt = -LookAtGamesEveryMs;
    private bool _lookingAtGames;

    /// <summary>The games of all projects, added or not. The names of processes come from here alone, never from a phone.</summary>
    private IReadOnlyList<GameInfo> Games() => GameCatalog.Build(
        ScriptsVm.Scripts.Select(s => (s.Id, s.GameName ?? s.Name, s.Manifest.GameWindow?.Process))
            .Concat(ScriptsVm.AvailableProjects.Select(p => (p.Manifest.Id, p.Name, p.Manifest.GameWindow?.Process))));

    private GameInfo? GameOf(ScriptItemViewModel script) => Games().FirstOrDefault(g => g.ProjectIds.Contains(script.Id));

    /// <summary>Looks at the running processes again, on another thread, unless that was done a moment ago.</summary>
    private async void RefreshGames(IReadOnlyList<GameInfo> games)
    {
        if (_lookingAtGames || Environment.TickCount64 - _gamesSeenAt < LookAtGamesEveryMs) return;
        _lookingAtGames = true;
        try
        {
            var names = games.SelectMany(g => g.Processes).ToList();
            _openGames = await Task.Run(() => GameProcesses.Find(names));
            _stubbornGames.RemoveWhere(id => games.FirstOrDefault(g => g.Id == id) is not { } game || !ProcessesOf(game).Any());
        }
        catch (Exception ex)
        {
            _logHub.LogWarning("system", ex.Message, "游戏");
        }
        finally
        {
            _gamesSeenAt = Environment.TickCount64;
            _lookingAtGames = false;
        }
    }

    private IEnumerable<GameProcess> ProcessesOf(GameInfo game) =>
        _openGames.Where(p => game.Processes.Contains(p.Name, StringComparer.OrdinalIgnoreCase));

    /// <summary>Closes a game for certain. Asking again while it is closing joins the same attempt.</summary>
    private Task<bool> CloseGameAsync(GameInfo game, Func<int, bool> inSession)
    {
        if (_closingGames.TryGetValue(game.Id, out var closing)) return closing;
        return _closingGames[game.Id] = CloseAsync();

        async Task<bool> CloseAsync()
        {
            await Task.Yield(); // So the attempt is listed before it can end.
            var closed = false;
            try
            {
                _stubbornGames.Remove(game.Id);
                var clock = Stopwatch.StartNew();
                var wasOpen = false;
                closed = await Task.Run(async () =>
                {
                    wasOpen = GameProcesses.Find(game.Processes).Any(p => inSession(p.SessionId));
                    return !wasOpen || await GameProcesses.CloseAsync(game.Processes, inSession);
                });
                if (!closed) _logHub.LogWarning("system", $"没能关闭游戏「{game.Name}」，它的进程还在运行。", "游戏");
                else if (wasOpen) _logHub.LogInfo("system", $"已关闭游戏「{game.Name}」，用时 {clock.Elapsed.TotalSeconds:0} 秒。", "游戏");
            }
            catch (Exception ex)
            {
                _logHub.LogError("system", $"关闭游戏「{game.Name}」时出错：{ex.Message}", "游戏");
            }
            finally
            {
                _closingGames.Remove(game.Id);
                if (!closed) _stubbornGames.Add(game.Id);
                else _openGames = _openGames.Except(ProcessesOf(game)).ToList(); // Not open again until the next look.
                _gamesSeenAt = -LookAtGamesEveryMs;
            }
            return closed;
        }
    }

    /// <summary>
    /// Closes the game a project of the queue has just played, so the next one does not start beside it. Emulators are not
    /// games in this sense; the queue looks after them by itself.
    /// </summary>
    /// <returns>The name of the game when it is still open.</returns>
    private async Task<string?> CloseGameAfterRunAsync(ScriptItemViewModel script, IReadOnlyList<ExecutionTarget> targets)
    {
        if (SessionsOf(targets) is not { } inSession || GameOf(script) is not { } game) return null;
        script.StatusMessage = Loc.Format("Main_ClosingGame", game.Name);
        return await CloseGameAsync(game, inSession) ? null : game.Name;
    }

    /// <summary>
    /// Closes the games of other projects that are open where this one is about to play: left there by a single run, or
    /// opened by hand. Two games on one desktop get in each other's way.
    /// </summary>
    private async Task CloseOtherGamesAsync(ScriptItemViewModel script, IReadOnlyList<ExecutionTarget> targets)
    {
        if (SessionsOf(targets) is not { } inSession) return;
        var added = ScriptsVm.Scripts.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        // Not the game of this project, which it may well want to go on with, nor one that is being played for the queue.
        var others = Games().Where(g => !g.ProjectIds.Contains(script.Id) && g.ProjectIds.Any(added.ContainsKey) &&
            !g.ProjectIds.Any(id => added.TryGetValue(id, out var s) && s.IsRunning)).ToList();
        var open = await Task.Run(() => GameProcesses.Find(others.SelectMany(g => g.Processes).ToList()).Where(p => inSession(p.SessionId)).ToList());
        var games = others.Where(g => open.Any(p => g.Processes.Contains(p.Name, StringComparer.OrdinalIgnoreCase))).ToList();
        if (games.Count == 0) return;
        script.StatusMessage = Loc.Format("Main_ClosingGame", string.Join("、", games.Select(g => g.Name)));
        await Task.WhenAll(games.Select(g => CloseGameAsync(g, inSession)));
    }

    /// <summary>Which Windows sessions a project plays in; null when it only uses emulators.</summary>
    private static Func<int, bool>? SessionsOf(IReadOnlyList<ExecutionTarget> targets)
    {
        var desktops = targets.Where(t => t.Kind == ExecutionTargetKind.Desktop).Select(t => t.SessionMode).ToHashSet();
        return desktops.Count == 0 ? null
            : id => desktops.Contains(id == GameProcesses.MainSession ? ExecutionSessionMode.MainDesktop : ExecutionSessionMode.ChildSession);
    }

    /// <summary>
    /// Projects of the OK series start their game themselves, but only from a place they know. Right after installing one
    /// they often do not, and nobody may be at the PC to open the game by hand.
    /// </summary>
    private async Task TellWhereTheGameIsAsync(ScriptItemViewModel script)
    {
        if (!script.Manifest.IsOkScript || !script.IsInstalled) return;
        try
        {
            if (await Task.Run(() => OkScriptGamePath.Provide(script.InstallDirectory, script.Manifest.GameWindow?.Process)) is { } path)
                _logHub.LogInfo(script.Id, $"项目还不知道游戏在哪，已经告诉它：{path}", "游戏");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logHub.LogWarning(script.Id, $"没能告诉项目游戏在哪：{ex.Message}", "游戏");
        }
    }

    /// <summary>Closes games because the user says so. What still plays them is stopped first: it might open them again.</summary>
    private async Task CloseGamesAsync(IReadOnlyList<GameInfo> games, bool stopQueue)
    {
        var playing = ScriptsVm.Scripts.Where(s => s.IsRunning && games.Any(g => g.ProjectIds.Contains(s.Id))).Select(s => (Script: s, s.RunningSince)).ToList();
        // A queue that goes on closes the game itself before its next task, which may be the one to open it again.
        var byQueue = !stopQueue && QueueVm.IsQueueRunning ? games.Where(g => playing.Any(p => g.ProjectIds.Contains(p.Script.Id))).ToList() : [];
        foreach (var game in byQueue) _gamesToClose.Add(game.Id);
        try
        {
            // The game is asked to close by itself then, rather than torn down together with the script.
            foreach (var (script, _) in playing) _coordinator.KeepGame(script.Id);
            if (stopQueue && QueueVm.CanStopQueue) await QueueVm.StopQueueCommand.ExecuteAsync(null);
            else foreach (var (script, _) in playing.Where(p => p.Script.CanStop)) await StopScriptAsync(script);

            // Until these very runs are over; a project can already be running its next task by then.
            for (var clock = Stopwatch.StartNew(); playing.Any(p => p.Script.RunningSince is { } since && since == p.RunningSince) && clock.Elapsed < TimeSpan.FromSeconds(30);)
                await Task.Delay(100);
        }
        finally
        {
            foreach (var game in byQueue) _gamesToClose.Remove(game.Id);
        }
        await Task.WhenAll(games.Except(byQueue).Select(game => CloseGameAsync(game, _ => true)));
    }
}
