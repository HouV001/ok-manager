using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ScriptManager.Win32;

/// <param name="Name">Without <c>.exe</c>.</param>
/// <param name="StartedAt">Null when Windows does not tell, as for some protected games.</param>
public sealed record GameProcess(string Name, int Id, int SessionId, DateTimeOffset? StartedAt);

/// <summary>Finds games while they run, and ends them.</summary>
public static class GameProcesses
{
    private const uint CloseMessage = 0x0010;
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(250);

    /// <summary>The Windows session of this app: the main desktop. A child session has another one.</summary>
    public static int MainSession { get; } = ReadMainSession();

    private static int ReadMainSession()
    {
        using var self = Process.GetCurrentProcess();
        return self.SessionId;
    }

    /// <summary>Every running process called like one of <paramref name="names"/> (without <c>.exe</c>).</summary>
    public static IReadOnlyList<GameProcess> Find(IReadOnlyCollection<string> names)
    {
        var wanted = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var found = new List<GameProcess>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (wanted.Contains(process.ProcessName))
                        found.Add(new GameProcess(process.ProcessName, process.Id, process.SessionId, StartOf(process)));
                }
                catch (InvalidOperationException) { } // Ended in between.
            }
        }
        return found;
    }

    private static DateTimeOffset? StartOf(Process process)
    {
        try { return process.StartTime; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Ends the game for certain: asks its windows to close, and ends its processes when that did not do it in time. Games
    /// like to answer a request with a question nobody is there to answer. Returns true once nothing of it runs any more.
    /// </summary>
    /// <param name="inSession">Which Windows sessions to look in. Windows of another session cannot be asked.</param>
    public static async Task<bool> CloseAsync(IReadOnlyCollection<string> names, Func<int, bool> inSession,
        TimeSpan? patience = null, TimeSpan? limit = null, CancellationToken cancellationToken = default)
    {
        var forceAfter = patience ?? TimeSpan.FromSeconds(5);
        var giveUpAfter = forceAfter + (limit ?? TimeSpan.FromSeconds(15));
        var clock = Stopwatch.StartNew();
        var asked = false;
        var quiet = 0;
        while (true)
        {
            var running = Find(names).Where(p => inSession(p.SessionId)).ToList();
            if (running.Count == 0)
            {
                // Some games start themselves again while they close, so look twice before believing it.
                if (!asked || ++quiet >= 4) return true;
            }
            else
            {
                quiet = 0;
                if (!asked)
                {
                    asked = true;
                    if (!AskToClose(running.Select(p => p.Id).ToHashSet())) forceAfter = TimeSpan.Zero;
                }
                if (clock.Elapsed >= forceAfter)
                {
                    foreach (var game in running) End(game);
                }
                if (clock.Elapsed >= giveUpAfter) return false;
            }
            await Task.Delay(LookEvery, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool AskToClose(HashSet<int> processes)
    {
        var any = false;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (processes.Contains((int)owner) && IsWindowVisible(window)) any |= PostMessage(window, CloseMessage, 0, 0);
            return true;
        }, 0);
        return any;
    }

    private static void End(GameProcess game)
    {
        try
        {
            using var process = Process.GetProcessById(game.Id);
            // The number may belong to another program by now.
            if (process.ProcessName.Equals(game.Name, StringComparison.OrdinalIgnoreCase)) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or AggregateException or NotSupportedException)
        {
            // Gone already, or not allowed. The caller looks again either way.
        }
    }

    private delegate bool EnumWindowsProc(nint window, nint state);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint state);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
}
