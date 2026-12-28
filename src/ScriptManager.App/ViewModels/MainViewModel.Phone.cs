using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Avalonia.Threading;
using ScriptManager.App.Services.Phone;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Core.Services.Phone;
using ScriptManager.Win32;

namespace ScriptManager.App.ViewModels;

/// <summary>
/// What paired phones see of this app and may do in it: watch, start and stop. Everything goes through the entry points
/// that the buttons use, and under the same conditions.
/// </summary>
public partial class MainViewModel
{
    private const int MaxPhoneRuns = 60, MaxPhoneLogLines = 400;

    private sealed class PhoneLog
    {
        public Queue<PhoneLogLine> Lines { get; } = new();
        public int Count;
    }

    private readonly ConcurrentDictionary<string, (DateTimeOffset At, string Path)> _screens = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, PhoneLog> _phoneLogs = new(StringComparer.OrdinalIgnoreCase);
    private int _historyRev;
    private (long At, bool Saved) _childSignIn;

    /// <summary>The current run was started from a phone, so there may be nobody at the PC to answer a question.</summary>
    private bool _startedFromPhone;

    private PhoneAccessViewModel CreatePhoneAccess()
    {
        _coordinator.FrameSaved += (id, at, path) => _screens[id] = (at, path);
        _logHub.EntryLogged += KeepForPhones;
        var pairing = new PhonePairing(AppState.PhoneAccess);
        PhoneAccessViewModel? card = null;
        var bridge = new PhoneBridge(
            token => Dispatcher.UIThread.InvokeAsync(() => JsonSerializer.Serialize(BuildPhoneSnapshot(), PhoneJson.Options)).GetTask().WaitAsync(token),
            (command, token) => Dispatcher.UIThread.InvokeAsync(() => ExecutePhoneCommandAsync(command)).WaitAsync(token),
            phone => card!.PhonePaired(phone), phone => card!.PhoneLeft(phone));
        return card = new PhoneAccessViewModel(StateStore, AppState, pairing, new PhoneAccessService(AppState.PhoneAccess, bridge, pairing))
        {
            ConfirmHandler = (title, message, text) => ShowConfirmHandler?.Invoke(title, message, text) ?? Task.FromResult(false)
        };
    }

    // ---- What a phone sees ----

    private PhoneSnapshot BuildPhoneSnapshot() => new(
        FormatDay(DateTimeOffset.Now),
        new PhonePc(Environment.MachineName, AppUpdateService.CurrentVersion, Loc.CurrentLanguage.ToCode()),
        new PhoneQueue(
            QueueVm.IsStopping ? "stopping" : QueueVm.IsQueueRunning ? "running" : "idle",
            QueueVm.CanStartQueue, QueueVm.CanStopQueue, QueueVm.QueueStatusText, QueueVm.ScheduledRunLabel,
            QueueVm.IsQueueRunning ? ScriptsVm.Scripts.Where(s => _activeScheduledIds?.Contains(s.Id) ?? s.IsInQueue).Select(s => s.Id).ToList() : []),
        ScriptsVm.Scripts.Select(ToPhone).ToList(),
        _historyRev);

    private string FormatDay(DateTimeOffset time) =>
        DailyResetSchedule.GetLogicalDate(time, AppState.DailyResetHour).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private PhoneProject ToPhone(ScriptItemViewModel s)
    {
        var hasScreen = _screens.TryGetValue(s.Id, out var screen);
        var blocked = WhyBlocked(s);
        return new PhoneProject(
            s.Id, s.CardTitle, s.GameName, s.IsInQueue, s.RunState, s.QueueStatus,
            s.StatusMessage == Loc.Get("Common_Ready") ? null : s.StatusMessage, s.TargetSummaryText, s.SelectedQueueTaskOption!.Label,
            CanRunFromPhone(s) && blocked is null, s.CanStop, blocked, s.RunningSince,
            AppState.RunReportEnabled && s.Manifest.GameWindow is { IsEmpty: false }, hasScreen ? screen.At : null);
    }

    // As on the project's own Run button.
    private bool CanRunFromPhone(ScriptItemViewModel s) =>
        s.CanStart && s.HasValidTask && s.HasRunTarget && !QueueVm.IsQueueRunning && !QueueVm.IsSingleRunActive;

    private string? WhyBlocked(ScriptItemViewModel s) =>
        !s.IsInstalled ? Loc.Get("Phone_NotInstalled")
        : !s.HasValidTask || !s.HasRunTarget ? s.RunTasksTooltip
        : NeedsChildSignIn(s) ? Loc.Get("Phone_ChildSignIn")
        : null;

    /// <summary>Without a saved password, Windows would ask for it on the PC and the run would wait there for good.</summary>
    private bool NeedsChildSignIn(ScriptItemViewModel s)
    {
        if (!s.IsChildSessionSelected || _childController.IsAgentConnected || _childController.ConnectionState == ChildSessionConnectionState.Connected)
            return false;
        // Asked for every project, several times a second.
        var now = Environment.TickCount64;
        if (_childSignIn.At == 0 || now - _childSignIn.At > 5000) _childSignIn = (now, RdpChildSessionHost.HasSavedLoopbackCredential());
        return !_childSignIn.Saved;
    }

    private void KeepForPhones(LogEntry entry)
    {
        var log = _phoneLogs.GetOrAdd(entry.ScriptId, _ => new PhoneLog());
        lock (log)
        {
            log.Lines.Enqueue(new PhoneLogLine(++log.Count, entry.Timestamp,
                entry.Level switch { LogLevelKind.Error => "bad", LogLevelKind.Warning => "warn", _ => null }, entry.Message));
            if (log.Lines.Count > MaxPhoneLogLines) log.Lines.Dequeue();
        }
    }

    private List<PhoneLogLine> LogOf(string projectId, int after)
    {
        if (!_phoneLogs.TryGetValue(projectId, out var log)) return [];
        lock (log) return log.Lines.Where(l => l.N > after).ToList();
    }

    // ---- What a phone may ask for ----

    private async Task<PhoneReply> ExecutePhoneCommandAsync(PhoneCommand c)
    {
        try
        {
            return await CarryOutAsync(c);
        }
        catch (Exception ex)
        {
            _logHub.LogError("system", $"手机的操作「{c.Cmd}」失败: {ex.Message}", "手机");
            return PhoneReply.Refuse(ex.Message);
        }
    }

    private async Task<PhoneReply> CarryOutAsync(PhoneCommand c)
    {
        static PhoneReply Refuse(string key) => PhoneReply.Refuse(Loc.Get(key));

        var project = c.Id is null ? null : ScriptsVm.Scripts.FirstOrDefault(s => s.Id.Equals(c.Id, StringComparison.OrdinalIgnoreCase));
        if (c.Id is not null && project is null) return Refuse("Phone_NoProject");

        switch (c.Cmd)
        {
            case "startQueue":
                if (!QueueVm.CanStartQueue) return Refuse(QueueVm.QueuedCount == 0 ? "Phone_QueueEmpty" : "Phone_Busy");
                return StartFromPhone(ScriptsVm.QueuedScripts, () => RunQueueAsync(isAutomatic: false));

            case "stopQueue":
                if (!QueueVm.CanStopQueue) return Refuse("Phone_QueueNotRunning");
                Forget(QueueVm.StopQueueCommand.ExecuteAsync(null));
                return PhoneReply.Done;

            case "runProject" when project is not null:
                if (WhyBlocked(project) is { } why) return PhoneReply.Refuse(why);
                if (!CanRunFromPhone(project)) return Refuse("Phone_Busy");
                return StartFromPhone([project], () => RunQueueAsync(isAutomatic: false, only: project));

            case "stopProject" when project is not null:
                if (!project.CanStop) return Refuse("Phone_NotRunning");
                Forget(StopScriptAsync(project));
                return PhoneReply.Done;

            case "getScreen" when project is not null:
                return _screens.TryGetValue(project.Id, out var screen) ? await PictureAsync(screen.Path, screen.At) : Refuse("Phone_NoPicture");

            case "getLog" when project is not null:
                return PhoneReply.Done with { Lines = LogOf(project.Id, c.After ?? 0) };

            case "getRuns":
                return PhoneReply.Done with { Runs = await ListRunsAsync() };

            case "getRunPicture" when c.Item is { } index:
                var item = _history.FirstOrDefault(e => e.Id == c.Run)?.Items.ElementAtOrDefault(index);
                return item is not null && await Task.Run(() => LastPicture(item.ReportPath)) is { } path
                    ? await PictureAsync(path, item.EndedAt) : Refuse("Phone_NoPicture");

            default:
                return Refuse("Phone_UnknownCommand");
        }
    }

    /// <summary>Starts a run without waiting for its end, unless it would stop at a sign-in on the PC.</summary>
    private PhoneReply StartFromPhone(IEnumerable<ScriptItemViewModel> projects, Func<Task> run)
    {
        if (projects.Any(s => s.CanStart && NeedsChildSignIn(s))) return PhoneReply.Refuse(Loc.Get("Phone_ChildSignIn"));

        async Task RunAsync()
        {
            _startedFromPhone = true;
            try { await run(); }
            finally { _startedFromPhone = false; }
        }

        Forget(RunAsync());
        return PhoneReply.Done;
    }

    private async void Forget(Task running)
    {
        try { await running; }
        catch (Exception ex) { _logHub.LogError("system", ex.Message, "手机"); }
    }

    private async Task<IReadOnlyList<PhoneRun>> ListRunsAsync()
    {
        var titles = ScriptsVm.Scripts.ToDictionary(s => s.Id, s => s.CardTitle, StringComparer.OrdinalIgnoreCase);
        // Copied here because the list changes on this thread; the pictures are looked for on another one.
        var entries = _history.Where(e => e.Items.Count > 0).Take(MaxPhoneRuns).ToList();
        return await Task.Run(() => entries.Select(e => new PhoneRun(
            e.Id, FormatDay(e.StartedAt), e.IsQueueRun, e.StartedAt, e.EndedAt, e.Outcome,
            e.Items.Select(i => new PhoneRunItem(
                i.ScriptId, titles.GetValueOrDefault(i.ScriptId) ?? i.ScriptName, i.TaskName, i.Status, i.StartedAt, i.EndedAt, i.ErrorMessage,
                LastPicture(i.ReportPath) is not null)).ToList())).ToList());
    }

    /// <summary>The newest screenshot kept with a run report.</summary>
    private static string? LastPicture(string? reportPath)
    {
        if (string.IsNullOrWhiteSpace(reportPath)) return null;
        var frames = new DirectoryInfo(Path.Combine(Path.GetDirectoryName(reportPath)!, "frames"));
        return frames.Exists
            ? frames.EnumerateFiles($"*-{RunFrameKinds.Game}.jpg").MaxBy(f => f.Name, StringComparer.Ordinal)?.FullName
            : null;
    }

    private static async Task<PhoneReply> PictureAsync(string path, DateTimeOffset at)
    {
        try
        {
            var jpeg = await File.ReadAllBytesAsync(path);
            return PhoneReply.Done with { At = at, Image = "data:image/jpeg;base64," + Convert.ToBase64String(jpeg) };
        }
        catch (IOException)
        {
            return PhoneReply.Refuse(Loc.Get("Phone_NoPicture")); // Tidied up after the run ended.
        }
    }
}
