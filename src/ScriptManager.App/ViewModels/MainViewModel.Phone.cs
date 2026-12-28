using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using ScriptManager.App.Services.Phone;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Core.Services.Phone;
using ScriptManager.Win32;

namespace ScriptManager.App.ViewModels;

/// <summary>
/// What paired phones see of this app and may do in it. Everything goes through the entry points the buttons use, and
/// under the same conditions. A phone names projects, games, plans and settings by the ids sent to it, and chooses from
/// what this PC offers; it cannot name a program, a path or an argument.
/// </summary>
public partial class MainViewModel
{
    private const int MaxPhoneRuns = 60;

    private readonly ConcurrentDictionary<string, (DateTimeOffset At, string Path)> _screens = new(StringComparer.OrdinalIgnoreCase);

    // Plans and their times have no id of their own. These live as long as the objects they name.
    private readonly ConditionalWeakTable<object, string> _phoneIds = new();
    private int _historyRev;
    private List<PlanFlow>? _activeFlows; // What the plans being run consist of.
    private ((int, int, DateOnly) Of, Dictionary<(string ScriptId, string? TaskName), RunHistoryItem> Newest) _today;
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

    private PhoneSnapshot BuildPhoneSnapshot()
    {
        var now = DateTime.Now;
        var games = Games();
        RefreshGames(games);
        var plans = SchedulingVm.Groups.SelectMany(g => g.IsTimeline ? g.Times.Select(t => t.Tasks) : g.Steps.Select(s => s.Tasks))
            .SelectMany(tasks => tasks.Projects).Where(p => p.Value is not null).ToLookup(p => p.Key, p => p.Value!, StringComparer.OrdinalIgnoreCase);
        return new PhoneSnapshot(
            FormatDay(DateTimeOffset.Now),
            new PhonePc(Environment.MachineName, DesktopAccess.Check() switch
            {
                DesktopAccessState.Disconnected => Loc.Get("Phone_DesktopDisconnected"),
                DesktopAccessState.Locked => Loc.Get("Phone_DesktopLocked"),
                _ => null
            }, AppUpdateService.CurrentVersion, PhoneApp.Version, Loc.CurrentPreference, Loc.CurrentLanguage.ToCode()),
            new PhoneQueue(
                QueueVm.IsStopping ? "stopping" : QueueVm.IsQueueRunning ? "running" : "idle",
                QueueVm.CanStartQueue, QueueVm.CanStopQueue, QueueVm.QueueStatusText, QueueVm.ScheduledRunLabel,
                QueueVm.IsQueueRunning ? ScriptsVm.Scripts.Where(IsInCurrentRun).Select(s => s.Id).ToList() : [],
                _activeFlows is null ? [] : SchedulingVm.Groups.Where(g => _activeFlows.Any(f => f.Name == g.DisplayName)).Select(g => PhoneId(g.Model)).ToList(),
                BuildPhoneRun()),
            ScriptsVm.Scripts.Select(s => ToPhone(s, games.FirstOrDefault(g => g.ProjectIds.Contains(s.Id))?.Id, plans[s.Id])).ToList(),
            BuildPhoneGames(games), BuildPhoneInstalls(),
            BuildPhoneSchedule(now), BuildPhonePower(now), BuildPhoneOptions(), _historyRev);
    }

    // As for a plan started on the PC.
    private bool IsIdle => !HasRunningTasks && !QueueVm.IsSingleRunActive && !ScriptsVm.Scripts.Any(s => s.IsBusy);

    private bool IsInCurrentRun(ScriptItemViewModel s) =>
        _activeScheduledIds?.Contains(s.Id) ?? (s.IsInQueue || _activeQueueVisitedIds?.Contains(s.Id) == true);

    private string FormatDay(DateTimeOffset time) =>
        DailyResetSchedule.GetLogicalDate(time, AppState.DailyResetHour).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The run that is going on, one line for each task.</summary>
    private List<PhoneRunStep> BuildPhoneRun()
    {
        if (!QueueVm.IsQueueRunning) return [];
        if (_activeFlows is null)
            return ScriptsVm.Scripts.Where(IsInCurrentRun).Select(s => new PhoneRunStep(s.Id, s.SelectedQueueTaskOption!.StateValue, s.QueueStatus ?? QueueItemStatus.Pending)).ToList();

        // A plan can run one project several times with different tasks, so its one status is not enough.
        var results = QueueAttempt.ResultsByTask(_pendingQueueHistory.LastOrDefault()?.Items ?? []).ToList();
        var steps = new List<PhoneRunStep>();
        var before = new Dictionary<(string, string), int>(); // Even the same task can stand there twice.
        foreach (var planned in _activeFlows.SelectMany(flow => flow.Projects))
        {
            if (ScriptsVm.Scripts.FirstOrDefault(s => s.Id.Equals(planned.Id, StringComparison.OrdinalIgnoreCase)) is not { } s) continue;
            var key = planned.Option ?? s.SelectedQueueTaskOption!.StateValue;
            var nth = before.GetValueOrDefault((s.Id, key));
            before[(s.Id, key)] = nth + 1;
            var done = results.Where(r => r.ScriptId == s.Id && KeyOf(s, r.TaskName) == key).ToList();
            steps.Add(new PhoneRunStep(s.Id, key,
                nth == done.Count && s.RunningTask is { } running && running == s.QueueTaskOptions.FirstOrDefault(o => o.StateValue == key)?.Label ? QueueItemStatus.Running
                : done.ElementAtOrDefault(nth)?.Status switch
                {
                    RunHistoryItemStatus.Succeeded => QueueItemStatus.Succeeded,
                    RunHistoryItemStatus.Failed => QueueItemStatus.Failed,
                    RunHistoryItemStatus.Cancelled => QueueItemStatus.Cancelled,
                    _ => QueueItemStatus.Pending
                }));
        }
        return steps;
    }

    /// <summary>The key of a task as the picker has it; the history writes some of them in another way.</summary>
    private static string KeyOf(ScriptItemViewModel s, string? recorded) =>
        s.QueueTaskOptions.FirstOrDefault(o => (o.MissingValue ?? o.Task?.ClassName ?? o.Instance ?? o.March7thTaskId) == recorded)?.StateValue ?? recorded ?? string.Empty;

    private static string LabelOf(ScriptItemViewModel s, string key) =>
        Plain(s.QueueTaskOptions.FirstOrDefault(o => o.StateValue == key)?.Label ?? key);

    /// <summary>The tasks of a project that are chosen somewhere or were run today, with what became of them.</summary>
    private Dictionary<string, PhoneTask> TasksOfToday(ScriptItemViewModel s, IEnumerable<string> planned)
    {
        var day = DailyResetSchedule.GetLogicalDate(DateTimeOffset.Now, AppState.DailyResetHour);
        var of = (_historyRev, _pendingQueueHistory.Sum(e => e.Items.Count), day);
        if (_today.Newest is null || _today.Of != of) // Asked for every project, several times a second.
            _today = (of, DailyResetSchedule.GetLatestItemPerTaskForDay(_history.Concat(_pendingQueueHistory), day, AppState.DailyResetHour));
        var id = s.Id.ToLowerInvariant();
        var run = _today.Newest.Where(r => r.Key.ScriptId == id).GroupBy(r => KeyOf(s, r.Key.TaskName)).ToDictionary(r => r.Key, r => r.MaxBy(x => x.Value.EndedAt).Value);
        return planned.Append(s.SelectedQueueTaskOption!.StateValue).Concat(run.Keys).Distinct().ToDictionary(key => key, key =>
            run.TryGetValue(key, out var result) ? new PhoneTask(LabelOf(s, key), result.Status, result.EndedAt, result.ErrorMessage) : new PhoneTask(LabelOf(s, key)));
    }

    private PhoneProject ToPhone(ScriptItemViewModel s, string? game, IEnumerable<string> planned)
    {
        var hasScreen = _screens.TryGetValue(s.Id, out var screen);
        var blocked = WhyBlocked(s);
        return new PhoneProject(
            s.Id, s.CardTitle, s.GameName, s.IsInQueue, s.RunState, s.QueueStatus,
            s.StatusMessage == Loc.Get("Common_Ready") ? null : s.StatusMessage, StepOf(s),
            s.TargetSummaryText, Plain(s.SelectedQueueTaskOption!.Label), s.RunTaskStateValue, s.IsInstalled && s.ShowTaskPicker,
            s.CanEditRunSettings, CanRun(s) && blocked is null, s.CanStop, blocked, s.RunningSince,
            AppState.RunReportEnabled && s.Manifest.GameWindow is { IsEmpty: false }, hasScreen ? screen.At : null,
            game, s.RunningTask is { } running ? Plain(running) : null,
            s.SupportsDesktop && s.SupportsChildSession && !s.SupportsEmulator ? s.IsChildSessionSelected ? "child" : "main" : null,
            s.IsInstalled ? s.InstalledVersion : null, s.CanDownload && s.HasUpdate ? s.LatestRelease?.TagName : null, TasksOfToday(s, planned),
            GameHandover.CanKeepGame(s.Manifest, s.SelectedQueueTaskOption!.Task, headless: !s.IsChildSessionSelected));
    }

    /// <summary>What a running project is waiting for. Most of the time its card only says where it runs, which is no news.</summary>
    private string? StepOf(ScriptItemViewModel s)
    {
        if (s.RunState != ScriptRunState.Running) return null;
        if (s.IsChildSessionSelected && ChildSessionVm.ConnectionState == ChildSessionConnectionState.Connecting) return ChildSessionVm.StatusMessage;
        static bool Says(string message, string key) => message.StartsWith(Loc.Get(key).Split('{')[0], StringComparison.Ordinal);
        return Says(s.StatusMessage, "Main_QueueExecutingItem") || Says(s.StatusMessage, "Main_RunningInMode") ? null : s.StatusMessage;
    }

    // As on the project's own Run button.
    private bool CanRun(ScriptItemViewModel s) =>
        s.CanStart && s.HasValidTask && s.HasRunTarget && !QueueVm.IsQueueRunning && !QueueVm.IsSingleRunActive;

    /// <summary>What has to be done on the PC before the project can run at all.</summary>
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

    private string PhoneId(object named) => _phoneIds.GetValue(named, _ => Guid.NewGuid().ToString("N")[..12]);

    private PhoneSchedule BuildPhoneSchedule(DateTime now)
    {
        var next = SchedulingVm.DailyRunEnabled ? ScheduledRunPlanner.NextRun(AppState.ActiveSchedule(), now) : null;
        return new PhoneSchedule(
            SchedulingVm.DailyRunEnabled, SchedulingVm.SelectedAutoRunOption.Label, next is { } at ? new DateTimeOffset(at) : null,
            next is null ? [] : SchedulingVm.Groups.Where(g => ScheduledRunPlanner.NextRun(g.Model.ActiveTimes(), now) == next).Select(g => g.DisplayName).ToList(),
            SchedulingVm.Groups.Select(g => new PhonePlan(
                PhoneId(g.Model), g.DisplayName, g.Enabled, IsIdle && g.Rows.Any(row => !row.Empty),
                g.Times.Select(t => new PhoneTime(PhoneId(t.Clock!), t.Clock!.Time, t.Clock.Enabled, g.IsTimeline ? [.. t.Tasks.Projects.Keys] : [],
                    t.Clock.Days.Distinct().Count() == 7 ? null : t.Clock.Days.Select(d => (int)d).Distinct().ToList(),
                    g.IsTimeline ? t.Tasks.Projects : null)).ToList(),
                g.IsTimeline ? null : g.Steps.Select(step => (IReadOnlyList<string>)[.. step.Tasks.Projects.Keys]).ToList(),
                g.Model.SkipCompleted,
                g.IsTimeline ? null : g.Steps.Select(step => (IReadOnlyDictionary<string, string?>)step.Tasks.Projects).ToList(),
                next is not null && ScheduledRunPlanner.NextRun(g.Model.ActiveTimes(), now) is { } own ? new DateTimeOffset(own) : null)).ToList());
    }

    private PhonePower BuildPhonePower(DateTime now) => new(
        SchedulingVm.SelectedPowerAction.Action.ToString(),
        SchedulingVm.PowerActions.Select(o => new PhoneChoice(o.Action.ToString(), o.Label, SchedulingVm.HintFor(o.Action))).ToList(),
        !GroupSchedulePlanner.AllowPower(AppState, null, now) ? Loc.Get("Phone_PowerAfterPlans")
            : AppState.Scheduling.PowerActionOnlyAfterAutoRun ? Loc.Get("Phone_PowerAfterAuto") : null,
        PowerCountdownVm.IsActive ? new PhoneCountdown(PowerCountdownViewModel.ActionName(PowerCountdownVm.Action), PowerCountdownVm.EndsAt) : null);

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

    private Task<PhoneReply> CarryOutAsync(PhoneCommand c)
    {
        static Task<PhoneReply> Now(PhoneReply reply) => Task.FromResult(reply);
        static Task<PhoneReply> Refuse(string key) => Now(PhoneReply.Refuse(Loc.Get(key)));

        var project = c.Id is null ? null : ScriptsVm.Scripts.FirstOrDefault(s => s.Id.Equals(c.Id, StringComparison.OrdinalIgnoreCase));
        if (c.Id is not null && project is null) return Refuse("Phone_NoProject");
        var plan = c.Plan is null ? null : SchedulingVm.Groups.FirstOrDefault(g => PhoneId(g.Model) == c.Plan);
        if (c.Plan is not null && plan is null) return Refuse("Phone_NoPlan");

        switch (c.Cmd)
        {
            case "startQueue":
                if (!QueueVm.CanStartQueue) return Refuse(QueueVm.QueuedCount == 0 ? "Phone_QueueEmpty" : "Phone_Busy");
                return Now(Start(ScriptsVm.QueuedScripts, () => RunQueueAsync(isAutomatic: false, fromPhone: true)));

            case "stopQueue":
                if (!QueueVm.CanStopQueue) return Refuse("Phone_QueueNotRunning");
                // On the phone a task and its game are stopped apart.
                foreach (var playing in ScriptsVm.Scripts.Where(s => s.IsRunning)) _coordinator.KeepGame(playing.Id);
                Forget(QueueVm.StopQueueCommand.ExecuteAsync(null));
                return Now(PhoneReply.Done);

            case "runProject" when project is not null:
                if (WhyBlocked(project) is { } why) return Now(PhoneReply.Refuse(why));
                if (!CanRun(project)) return Refuse("Phone_Busy");
                if (c.Key is not null && !Offers(project, c.Key)) return Refuse("Phone_NoTask");
                return Now(Start([project], () => RunQueueAsync(isAutomatic: false, only: project, fromPhone: true, task: c.Key, closeOthers: c.CloseOthers == true, closeGame: c.CloseGame)));

            case "stopProject" when project is not null:
                if (!project.CanStop) return Refuse("Phone_NotRunning");
                Forget(StopScriptAsync(project, keepGame: true));
                return Now(PhoneReply.Done);

            case "getScreen" when project is not null:
                return _screens.TryGetValue(project.Id, out var screen) ? SendPictureAsync(screen.Path, screen.At) : Refuse("Phone_NoPicture");

            case "setInQueue" when project is not null && c.On is { } queued:
                if (!project.CanEditRunSettings) return Refuse("Phone_ProjectRunning");
                project.IsQueueEnabled = queued;
                return Now(PhoneReply.Done);

            case "moveProject" when project is not null:
                return MoveProjectAsync(project, c.Before);

            case "getTasks" when project is not null:
                return ListTasksAsync(project);

            case "setTask" when project is not null:
                if (!project.CanEditRunSettings) return Refuse("Phone_ProjectRunning");
                if (project.QueueTaskOptions.FirstOrDefault(o => o.MissingValue is null && o.StateValue == c.Key) is not { } task) return Refuse("Phone_NoTask");
                project.SelectedQueueTaskOption = task;
                return Now(PhoneReply.Done);

            case "setPlace" when project is not null:
                if (!project.CanEditRunSettings) return Refuse("Phone_ProjectRunning");
                var place = c.Key == "child" ? ExecutionSessionMode.ChildSession : ExecutionSessionMode.MainDesktop;
                if (project.AvailableSessionModes.FirstOrDefault(o => o.Mode == place) is not { } mode) return Refuse("Phone_UnknownCommand");
                project.SelectedSessionModeOption = mode;
                return Now(PhoneReply.Done);

            case "getSettings" when project is not null:
                return ListSettingsAsync(project);

            case "setSetting" when project is not null && c is { Page: { } page, Key: { } key, Value: { } value }:
                return ChangeSettingAsync(project, page, key, value);

            case "getLog" when project is not null:
                return Now(PhoneReply.Done with { Lines = LogOf(project.Id, c.After ?? 0) });

            case "checkUpdate" when project is not null:
                if (!project.CanDownload || project.IsBusy || project.IsRunning) return Refuse("Phone_ProjectRunning");
                Forget(CheckUpdateAsync(project));
                return Now(PhoneReply.Done);

            case "updateProject" when project is not null:
                if (!project.CanDownload || project.IsBusy || project.IsRunning) return Refuse("Phone_ProjectRunning");
                return Now(Install(project.Id, project.CardTitle, async () =>
                    await InstallOrUpdateAsync(project) is { Succeeded: false } failed ? failed.Error ?? Loc.Get("Main_InstallCancelled") : null));

            case "getCatalog":
                return Now(PhoneReply.Done with { Catalog = ScriptsVm.AvailableProjects.Select(p => OfferOf(p.Manifest)).ToList() });

            case "addProject" when c.Key is not null:
                if (ScriptsVm.AvailableProjects.FirstOrDefault(p => p.Manifest.Id.Equals(c.Key, StringComparison.OrdinalIgnoreCase)) is not { } offer) return Refuse("Phone_NoProject");
                return Now(Install(offer.Manifest.Id, offer.Name, () => AddForPhoneAsync(offer.Manifest)));

            case "cancelInstall" when c.Key is not null:
                return Now(CancelInstall(c.Key));

            case "closeGame":
                if (Games().FirstOrDefault(g => g.Id == c.Game) is not { } game) return Refuse("Phone_NoGame");
                Forget(CloseGamesAsync([game], stopQueue: false));
                return Now(PhoneReply.Done);

            case "setLanguage":
                if (SettingsVm.Languages.FirstOrDefault(l => l.Key == c.Key) is not { } language) return Refuse("Phone_UnknownCommand");
                SettingsVm.SelectedLanguage = language;
                return Now(PhoneReply.Done);

            case "closeGames":
                Forget(CloseGamesAsync(Games().Where(g => ProcessesOf(g).Any()).ToList(), stopQueue: true));
                return Now(PhoneReply.Done);

            case "setOption" when c is { Key: { } option, Value: { } chosen }:
                return SetOption(option, chosen) ? Now(PhoneReply.Done) : Refuse("Phone_BadSetting");

            case "savePlan" when c.Value is { } edited:
                return SavePlanAsync(plan, edited);

            case "removePlan" when plan is not null:
                SchedulingVm.RemovePlan(plan);
                return Now(PhoneReply.Done);

            case "setSchedule" when c.On is { } timed:
                SchedulingVm.SelectedAutoRunOption = SchedulingVm.AutoRunOptions.First(o => o.Mode == (timed ? QueueAutoRunMode.Scheduled : QueueAutoRunMode.Never));
                return Now(PhoneReply.Done);

            case "setPlan" when plan is not null && c.On is { } enabled:
                plan.Enabled = enabled;
                return Now(PhoneReply.Done);

            case "setTime" when plan is not null && c.On is { } on:
                if (plan.Times.FirstOrDefault(t => PhoneId(t.Clock!) == c.Time) is not { } time) return Refuse("Phone_NoPlan");
                if (!TimeSpan.TryParseExact(c.At, @"hh\:mm", CultureInfo.InvariantCulture, out var at) || at >= TimeSpan.FromDays(1)) return Refuse("Phone_BadTime");
                time.Time = at;
                time.Enabled = on;
                return Now(PhoneReply.Done);

            case "runPlan" when plan is not null:
                if (!IsIdle) return Refuse("Phone_Busy");
                return StartPlanAsync(plan);

            case "setPower":
                if (SchedulingVm.PowerActions.FirstOrDefault(o => o.Action.ToString() == c.Action) is not { } power) return Refuse("Phone_UnknownCommand");
                SchedulingVm.SelectedPowerAction = power;
                return Now(PhoneReply.Done);

            case "cancelPower":
                return PowerCountdownVm.CancelIfActive() ? Now(PhoneReply.Done) : Refuse("Phone_CountdownOver");

            case "getRuns":
                return ListRunsAsync();

            case "getRunPicture" when c.Item is { } index:
                var item = _history.FirstOrDefault(e => e.Id == c.Run)?.Items.ElementAtOrDefault(index);
                return item is null ? Refuse("Phone_NoPicture") : SendPictureAsync(null, item.EndedAt, item.ReportPath);

            default:
                return Refuse("Phone_UnknownCommand");
        }
    }

    /// <summary>Starts a run without waiting for its end, unless it would stop at a sign-in on the PC.</summary>
    private PhoneReply Start(IEnumerable<ScriptItemViewModel> projects, Func<Task> run)
    {
        if (projects.Any(s => s.CanStart && NeedsChildSignIn(s))) return PhoneReply.Refuse(Loc.Get("Phone_ChildSignIn"));
        Forget(run());
        return PhoneReply.Done;
    }

    private async void Forget(Task running)
    {
        try { await running; }
        catch (Exception ex) { _logHub.LogError("system", ex.Message, "手机"); }
    }

    private async Task<PhoneReply> StartPlanAsync(ScheduleGroupViewModel plan)
    {
        var run = plan.ManualRun();
        var ids = run.Steps.SelectMany(step => step.Projects.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var projects = ScriptsVm.Scripts.Where(s => ids.Contains(s.Id)).ToList();
        if (projects.Count == 0) return PhoneReply.Refuse(Loc.Get("Sched_EmptyGroup"));
        await SchedulingVm.SaveNowAsync();
        return Start(projects, () => RunPlanAsync(run, fromPhone: true));
    }

    private async Task<PhoneReply> MoveProjectAsync(ScriptItemViewModel project, string? before)
    {
        var (first, last) = ScriptsVm.GetDragRange(project);
        var from = ScriptsVm.Scripts.IndexOf(project);
        var to = last;
        if (before is not null)
        {
            var mark = ScriptsVm.Scripts.FirstOrDefault(s => s.Id.Equals(before, StringComparison.OrdinalIgnoreCase));
            to = mark is null ? -1 : ScriptsVm.Scripts.IndexOf(mark);
            if (to < first || to > last) return PhoneReply.Refuse(Loc.Get("Phone_OtherGroup"));
            if (to > from) to--; // Taking the project out moves the mark up by one.
        }
        if (to == from) return PhoneReply.Done;
        ScriptsVm.MoveProject(from, to);
        await ScriptsVm.SaveProjectOrderAsync();
        return PhoneReply.Done;
    }

    private static async Task<PhoneReply> ListTasksAsync(ScriptItemViewModel project)
    {
        // Some projects list their tasks only when asked, as when the picker opens on the PC.
        await project.RefreshMarch7thTasksAsync();
        return PhoneReply.Done with { Tasks = TasksOf(project) };
    }

    private static List<PhoneChoice> TasksOf(ScriptItemViewModel project) =>
        project.QueueTaskOptions.Where(o => o.MissingValue is null).Select(o => new PhoneChoice(o.StateValue, Plain(o.Label))).ToList();

    /// <summary>A name without the little picture that some projects put in front of it.</summary>
    private static string Plain(string name) => LeadingPicture().Replace(name, string.Empty) is { Length: > 0 } plain ? plain : name;

    [GeneratedRegex(@"^[\p{So}\p{Cs}\uFE0F\u200D\s]+")]
    private static partial Regex LeadingPicture();

    private static bool Offers(ScriptItemViewModel project, string taskKey) =>
        project.QueueTaskOptions.Any(o => o.MissingValue is null && o.StateValue == taskKey);

    private async Task<PhoneReply> ListRunsAsync()
    {
        var titles = ScriptsVm.Scripts.ToDictionary(s => s.Id, s => s.CardTitle, StringComparer.OrdinalIgnoreCase);
        var tasks = new Dictionary<(string, string?), string?>();
        // Copied here because the list changes on this thread; the pictures are looked for on another one.
        var entries = _history.Where(e => e.Items.Count > 0).Take(MaxPhoneRuns).ToList();
        foreach (var item in entries.SelectMany(e => e.Items))
        {
            var of = ScriptsVm.Scripts.FirstOrDefault(s => s.Id.Equals(item.ScriptId, StringComparison.OrdinalIgnoreCase));
            tasks[(item.ScriptId, item.TaskName)] = of is { QueueTaskOptions.Count: > 1 } ? LabelOf(of, KeyOf(of, item.TaskName)) : item.TaskName;
        }
        var runs = await Task.Run(() => entries.Select(e => new PhoneRun(
            e.Id, FormatDay(e.StartedAt), e.IsQueueRun, e.Plans, e.StartedAt, e.EndedAt, e.Outcome,
            e.Items.Select(i => new PhoneRunItem(
                i.ScriptId, titles.GetValueOrDefault(i.ScriptId) ?? i.ScriptName, tasks[(i.ScriptId, i.TaskName)], i.Status, i.StartedAt, i.EndedAt, i.ErrorMessage,
                LastPicture(i.ReportPath) is not null)).ToList())).ToList());
        return PhoneReply.Done with { Runs = runs };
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

    private static Task<PhoneReply> SendPictureAsync(string? path, DateTimeOffset at, string? reportPath = null) => Task.Run(async () =>
    {
        path ??= LastPicture(reportPath);
        try
        {
            if (path is not null)
            {
                var jpeg = await File.ReadAllBytesAsync(path);
                return PhoneReply.Done with { At = at, Image = "data:image/jpeg;base64," + Convert.ToBase64String(jpeg) };
            }
        }
        catch (IOException) { } // Tidied up after the run ended.
        return PhoneReply.Refuse(Loc.Get("Phone_NoPicture"));
    });
}
