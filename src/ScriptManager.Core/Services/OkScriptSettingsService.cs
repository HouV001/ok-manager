using System.Text.Json;
using System.Text.Json.Nodes;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>
/// Reads and changes the settings of ok-script projects. Their names, explanations and choices are in the projects' Python
/// code, so a small script (Resources/okscript_settings.py) asks that code, with the project's own Python. The values are in
/// JSON files, which are read again each time: the project's window can change them, too.
/// </summary>
/// <param name="ask">Runs the script and returns what it prints; only tests have another way to do that.</param>
public sealed class OkScriptSettingsService(Func<IReadOnlyList<string>, string, CancellationToken, Task<ProcessResult>>? ask = null)
{
    private const string EnabledKey = "_enabled";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Lazy<string> Script = new(() =>
    {
        using var reader = new StreamReader(typeof(OkScriptSettingsService).Assembly.GetManifestResourceStream("okscript_settings.py")!);
        return reader.ReadToEnd();
    });

    private sealed record Project(string Root, string ConfigModule, string ConfigFile, string Python);
    private sealed record Answer(string Folder, IReadOnlyList<SettingsPage> Pages);

    private readonly SemaphoreSlim _asking = new(1, 1);
    private readonly Dictionary<string, (string Stamp, Answer Answer)> _known = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="locale">As ok-script names it, e.g. <c>zh_CN</c>.</param>
    /// <returns>Empty when this is no ok-script project, or its Python is not there.</returns>
    /// <exception cref="InvalidOperationException">The project's code did not answer.</exception>
    public async Task<IReadOnlyList<SettingsPage>> ReadAsync(string installDirectory, string locale, CancellationToken cancellationToken = default)
    {
        if (Find(installDirectory) is not { } project) return [];
        await _asking.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var stamp = $"{locale}|{File.GetLastWriteTimeUtc(project.ConfigFile).Ticks}|{File.GetLastWriteTimeUtc(Path.Combine(project.Root, "..", "app.json")).Ticks}";
            if (!_known.TryGetValue(installDirectory, out var known) || known.Stamp != stamp)
                _known[installDirectory] = known = (stamp, await AskAsync(project, locale, cancellationToken).ConfigureAwait(false));
            return known.Answer.Pages.Select(page => WithValues(page, FileOf(project, known.Answer, page))).ToList();
        }
        finally
        {
            _asking.Release();
        }
    }

    /// <summary>Changes one setting on a page that <see cref="ReadAsync"/> has returned; <c>_enabled</c> turns a helper on or off.</summary>
    /// <returns>False when there is no such setting, or it cannot have this value.</returns>
    public bool Write(string installDirectory, string pageId, string key, JsonElement value)
    {
        if (Find(installDirectory) is not { } project || !_known.TryGetValue(installDirectory, out var known) ||
            known.Answer.Pages.FirstOrDefault(p => p.Id == pageId) is not { } page) return false;

        var setting = key == EnabledKey && page.Trigger
            ? new ProjectSetting { Key = EnabledKey, Label = string.Empty, Kind = SettingKinds.Switch }
            : page.Settings.FirstOrDefault(s => s.Key == key);
        if (setting is null || ProjectSettingsFile.Accept(setting, value) is not { } accepted) return false;

        var file = FileOf(project, known.Answer, page);
        var values = ProjectSettingsFile.Read(file) ?? [];
        values[key] = accepted;
        ProjectSettingsFile.Write(file, values);
        return true;
    }

    private static string FileOf(Project project, Answer answer, SettingsPage page) => Path.Combine(project.Root, answer.Folder, page.Id + ".json");

    private static SettingsPage WithValues(SettingsPage page, string file)
    {
        var values = ProjectSettingsFile.Read(file);
        if (values is null) return page;
        return page with
        {
            On = page.Trigger ? values[EnabledKey] is JsonValue on && on.TryGetValue(out bool enabled) ? enabled : page.On : null,
            Settings = page.Settings.Select(s => s with { Value = ProjectSettingsFile.Current(values, s.Key, s.Default) }).ToList()
        };
    }

    private static Project? Find(string installDirectory)
    {
        if (OkScriptTaskService.FindConfigFile(installDirectory) is not { } config ||
            OkScriptTaskService.FindProjectRoot(installDirectory) is not { } root) return null;
        var module = Path.GetDirectoryName(config) == root ? "config" : "src.config";
        var python = PyAppifyUpdateService.FindApp(installDirectory)?.PythonExe ?? GitCheckoutService.FindVenvPython(root);
        return python is not null && File.Exists(python) ? new Project(root, module, config, python) : null;
    }

    private async Task<Answer> AskAsync(Project project, string locale, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            string[] arguments = ["-X", "utf8", "-B", "-c", Script.Value, project.ConfigModule, locale];
            var result = await (ask?.Invoke(arguments, project.Root, limit.Token) ??
                ProcessRunner.RunAsync(project.Python, arguments, project.Root, cancellationToken: limit.Token)).ConfigureAwait(false);
            var line = result.StdOut.Split('\n').LastOrDefault(l => l.StartsWith('{'));
            if (line is not null && JsonSerializer.Deserialize<Answer>(line, Json) is { } answer) return answer;
            throw new InvalidOperationException(result.StdErr.Split('\n').LastOrDefault(l => l.Length > 0)?.Trim() ?? $"{result.ExitCode}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("60 s");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }
    }
}
