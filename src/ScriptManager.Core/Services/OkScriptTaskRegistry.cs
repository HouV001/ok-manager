using System.Text.RegularExpressions;

namespace ScriptManager.Core.Services;

/// <summary>
/// One-time tasks of projects whose <c>config.py</c> builds <c>onetime_tasks</c> from a <c>task_registry.py</c> next to
/// it (Xicheng-Z/ok-sp), one <c>Task('DailyUnifiedTask', MANUAL, ...)</c> per line. Such a project gives its tasks numbers
/// of its own and refuses to close the game when one ends, so they are started by name and without <c>-e</c>: with
/// <c>--headless</c> the program ends together with the task.
/// </summary>
public static partial class OkScriptTaskRegistry
{
    public static IReadOnlyList<OkScriptTask> Load(string configPath)
    {
        var path = Path.Combine(Path.GetDirectoryName(configPath)!, "task_registry.py");
        return File.Exists(path) ? Parse(File.ReadAllText(path)) : [];
    }

    public static IReadOnlyList<OkScriptTask> Parse(string text)
    {
        var tasks = new List<OkScriptTask>();
        foreach (Match entry in ManualTask().Matches(text))
        {
            var name = entry.Groups["cls"].Value;
            var arguments = StringArgument().Matches(entry.Groups["rest"].Value);
            string? Named(string key) => arguments.FirstOrDefault(a => a.Groups["key"].Value == key)?.Groups["text"].Value;

            // Offered in the settings of another task, not in the project's own list.
            if (!string.IsNullOrEmpty(Named("advanced_for"))) continue;

            // By position: icon, summary, then the module when it is not called like the class.
            var module = Named("module") ?? arguments.Where(a => !a.Groups["key"].Success).ElementAtOrDefault(2)?.Groups["text"].Value;
            tasks.Add(new OkScriptTask(tasks.Count + 1, $"src.tasks.{(string.IsNullOrEmpty(module) ? name : module)}", name)
            {
                Arguments = $"-t {name} --headless"
            });
        }
        return tasks;
    }

    [GeneratedRegex(@"^\s*Task\(\s*['""](?<cls>\w+)['""]\s*,\s*MANUAL\b(?<rest>.*)\)\s*,?\s*$", RegexOptions.Multiline)]
    private static partial Regex ManualTask();

    [GeneratedRegex(@"(?:(?<key>\w+)\s*=\s*)?f?(?<q>['""])(?<text>(?:\\.|(?!\k<q>).)*)\k<q>")]
    private static partial Regex StringArgument();
}
