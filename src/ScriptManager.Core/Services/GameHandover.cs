using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>
/// Decides whether a game stays open between two tasks of a queue or a plan. Closing it only to start it again for the next
/// task costs minutes.
/// </summary>
public static class GameHandover
{
    /// <summary>What is still to come in a plan once one of its tasks has begun: the rest of its own step, then each later step.</summary>
    /// <param name="begun">Tasks that were started before, as the very objects of the plan: the same task can stand in it twice.</param>
    public static IEnumerable<IReadOnlyList<PlannedProject>> After(PlanFlow flow, PlannedProject task, IReadOnlySet<PlannedProject> begun) =>
        flow.Steps.SkipWhile(step => !step.Any(p => ReferenceEquals(p, task)))
            .Select(step => (IReadOnlyList<PlannedProject>)step.Where(p => !ReferenceEquals(p, task) && !begun.Contains(p)).ToList());

    /// <summary>Whether the next task on the same desktop plays <paramref name="game"/>, too.</summary>
    /// <param name="later">The tasks to come, step by step: which game each of them plays, and whether it needs the same desktop.</param>
    public static bool Continues(string game, IEnumerable<IEnumerable<(string? Game, bool SameDesktop)>> later)
    {
        foreach (var step in later)
        {
            var here = step.Where(task => task.SameDesktop).ToList();
            if (here.Count > 0) return here.Any(task => task.Game == game);
        }
        return false;
    }

    /// <summary>
    /// Whether the game of a run stays open when OK-Manager asks for that (<see cref="ScriptManifest.KeepGame"/>). Only said of
    /// projects whose own switches are known to do it. The others end as they are set up themselves, BetterGI for one.
    /// </summary>
    public static bool CanKeepGame(ScriptManifest manifest, OkScriptTask? task, bool headless) =>
        task is null
            ? manifest.QueueArgumentsKeepingGame is not null
            : !OkScriptTaskService.AppendTaskArguments(manifest.Arguments, task, headless: headless, keepGame: true)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(argument => argument is "-e" or "--exit");
}
