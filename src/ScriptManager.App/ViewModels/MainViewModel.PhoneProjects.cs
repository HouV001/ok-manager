using System.Collections.Concurrent;
using System.Text.Json;
using ScriptManager.App.Services.Phone;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

/// <summary>Games and projects for the phone: what is open, what can be added, the settings of tasks, and the log.</summary>
public partial class MainViewModel
{
    private const int LogLinesKept = 400;

    private sealed class PhoneInstallJob(string title)
    {
        public string Title { get; } = title;
        public CancellationTokenSource Stop { get; } = new();

        /// <summary>The project once its download has begun; until it is installed it is not in the list.</summary>
        public ScriptItemViewModel? Item { get; set; }
        public string? Error { get; set; }
    }

    private sealed class LogTail
    {
        public readonly Queue<PhoneLogLine> Lines = new();
        public int Count;
    }

    private readonly Dictionary<string, PhoneInstallJob> _phoneInstalls = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, LogTail> _logTails = new(StringComparer.OrdinalIgnoreCase);
    private readonly OkScriptSettingsService _okScriptSettings = new();

    // ---- Games ----

    private List<PhoneGame> BuildPhoneGames(IReadOnlyList<GameInfo> games)
    {
        var added = ScriptsVm.Scripts.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<PhoneGame>();
        foreach (var game in games)
        {
            var featured = GameCatalog.Featured.Contains(game.Id);
            var projects = game.ProjectIds.Where(added.Contains).ToList();
            var open = ProcessesOf(game).ToList();
            var closing = _closingGames.ContainsKey(game.Id);
            if (!featured && projects.Count == 0 && open.Count == 0 && !closing) continue;
            result.Add(new PhoneGame(
                game.Id, game.Name, featured, open.Count > 0 || game.Processes.Any(ScriptsVm.IsGameInstalled),
                closing && open.Count > 0 ? "closing" : open.Count > 0 ? "open" : "closed", open.Min(p => p.StartedAt),
                !closing && _stubbornGames.Contains(game.Id) ? Loc.Get("Phone_GameStubborn") : null, projects,
                featured ? ScriptsVm.AvailableProjects.Where(p => game.ProjectIds.Contains(p.Manifest.Id)).Select(p => OfferOf(p.Manifest)).ToList() : []));
        }
        return result;
    }

    private static PhoneOffer OfferOf(ScriptManifest manifest) => new(manifest.Id, manifest.GetLocalizedName(), manifest.GetLocalizedDescription());

    // ---- Installing ----

    private List<PhoneInstall> BuildPhoneInstalls() => _phoneInstalls.Select(j => new PhoneInstall(
        j.Key, j.Value.Title, j.Value.Error is null ? j.Value.Item?.StatusMessage : null, Math.Round(j.Value.Item?.ProgressPercent ?? 0), j.Value.Error)).ToList();

    private PhoneReply Install(string id, string title, Func<Task<string?>> install)
    {
        if (_phoneInstalls.TryGetValue(id, out var running) && running.Error is null) return PhoneReply.Refuse(Loc.Get("Phone_Installing"));
        var job = _phoneInstalls[id] = new PhoneInstallJob(title);
        Forget(InstallAsync());
        return PhoneReply.Done;

        async Task InstallAsync()
        {
            string? error;
            try { error = await install(); }
            catch (Exception ex) { error = ex.Message; }
            // What went wrong stays to be seen; what was called off does not.
            if (error is null || job.Stop.IsCancellationRequested) _phoneInstalls.Remove(id);
            else job.Error = error;
            job.Stop.Dispose();
        }
    }

    private async Task<string?> AddForPhoneAsync(ScriptManifest manifest)
    {
        var error = await ScriptsVm.AddFromCatalogAsync(manifest);
        // Most projects want a child session. Where none is set up, that would leave this one unable to run.
        if (error is null && ScriptsVm.Scripts.FirstOrDefault(s => s.Id == manifest.Id) is { } added && NeedsChildSignIn(added) &&
            added.AvailableSessionModes.FirstOrDefault(o => o.Mode == ExecutionSessionMode.MainDesktop) is { } main)
            added.SelectedSessionModeOption = main;
        return error;
    }

    private PhoneReply CancelInstall(string id)
    {
        if (!_phoneInstalls.TryGetValue(id, out var job)) return PhoneReply.Done;
        if (job.Error is not null) _phoneInstalls.Remove(id);
        else job.Stop.Cancel();
        return PhoneReply.Done;
    }

    // ---- Settings of tasks ----

    private async Task<PhoneReply> ListSettingsAsync(ScriptItemViewModel project)
    {
        await project.RefreshMarch7thTasksAsync();
        var folder = project.InstallDirectory;
        var locale = OkScriptTaskNames.LocalesFor(Loc.CurrentLanguage)[0];
        IReadOnlyList<SettingsPage> pages = [];
        string? note = null;
        try
        {
            pages = !project.IsInstalled ? []
                : BetterGiOneDragonService.SupportsProfiles(project.Manifest)
                    ? await Task.Run(() => BetterGiSettings.Read(folder).Select(p => p with { Id = QueueTaskOption.InstanceStatePrefix + p.Id }).ToList())
                    : await Task.Run(() => _okScriptSettings.ReadAsync(folder, locale));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // Its tasks can be run all the same.
            _logHub.LogWarning(project.Id, $"读取任务设置失败：{ex.Message}", "手机");
            note = Loc.Format("Phone_SettingsFailed", ex.Message);
        }
        // What the project itself does not have right now cannot be run either.
        var known = pages.Select(p => p.Id).ToHashSet();
        var tasks = TasksOf(project).Where(t => known.Count == 0 || !project.HasOneTimeTasks || known.Contains(t.Key)).ToList();
        return PhoneReply.Done with { Tasks = tasks, Pages = pages.Where(p => !p.Failed).Select(p => p with { Name = Plain(p.Name) }).ToList(), Note = note };
    }

    private async Task<PhoneReply> ChangeSettingAsync(ScriptItemViewModel project, string page, string key, JsonElement value)
    {
        // A running project has read its settings already, and may write them back when it ends.
        if (!project.CanEditRunSettings) return PhoneReply.Refuse(Loc.Get("Phone_ProjectRunning"));
        var folder = project.InstallDirectory;
        var saved = await Task.Run(() => BetterGiOneDragonService.SupportsProfiles(project.Manifest)
            ? page.StartsWith(QueueTaskOption.InstanceStatePrefix, StringComparison.Ordinal) &&
              BetterGiSettings.Write(folder, page[QueueTaskOption.InstanceStatePrefix.Length..], key, value)
            : _okScriptSettings.Write(folder, page, key, value));
        return saved ? PhoneReply.Done : PhoneReply.Refuse(Loc.Get("Phone_BadSetting"));
    }

    // ---- Log ----

    private void KeepForPhones(LogEntry entry)
    {
        var tail = _logTails.GetOrAdd(entry.ScriptId, _ => new LogTail());
        lock (tail)
        {
            tail.Lines.Enqueue(new PhoneLogLine(++tail.Count, entry.Timestamp,
                entry.Level switch { LogLevelKind.Error => "bad", LogLevelKind.Warning => "warn", _ => null }, entry.Message));
            if (tail.Lines.Count > LogLinesKept) tail.Lines.Dequeue();
        }
    }

    private List<PhoneLogLine> LogOf(string projectId, int after)
    {
        if (!_logTails.TryGetValue(projectId, out var tail)) return [];
        lock (tail) return tail.Lines.Where(l => l.N > after).ToList();
    }
}
