using System.Collections.Concurrent;
using ScriptManager.Core.Models;

namespace ScriptManager.App.Services.Phone;

/// <summary>
/// What the projects write and show, for the phones. Kept only while phone access is on: nothing from before is told once it
/// is switched on, and everything is let go when it is switched off.
/// </summary>
public sealed class PhoneFeed
{
    private const int MaxLines = 400; // Of each project.

    private sealed class Log
    {
        public Queue<PhoneLogLine> Lines { get; } = new();
        public long Last;
    }

    private sealed class Kept
    {
        public ConcurrentDictionary<string, (DateTimeOffset At, string Path)> Screens { get; } = new(StringComparer.OrdinalIgnoreCase);
        public ConcurrentDictionary<string, Log> Logs { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private volatile Kept? _kept;

    /// <summary>In line with the switch, see <see cref="PhoneAccessService.ApplyAsync"/>.</summary>
    public bool IsOn
    {
        get => _kept is not null;
        // What another thread is adding at this very moment ends up in what is thrown away.
        set { if (value != IsOn) _kept = value ? new Kept() : null; }
    }

    public void KeepScreen(string projectId, DateTimeOffset at, string path)
    {
        if (_kept is { } kept) kept.Screens[projectId] = (at, path);
    }

    public void KeepLine(LogEntry entry)
    {
        if (_kept is not { } kept) return;
        var log = kept.Logs.GetOrAdd(entry.ScriptId, _ => new Log());
        lock (log)
        {
            // A phone asks for what follows the last line it has. Counted by the clock, that also holds after a restart.
            log.Last = Math.Max(log.Last + 1, entry.Timestamp.ToUnixTimeMilliseconds());
            log.Lines.Enqueue(new PhoneLogLine(log.Last, entry.Timestamp,
                entry.Level switch { LogLevelKind.Error => "bad", LogLevelKind.Warning => "warn", _ => null }, entry.Message));
            if (log.Lines.Count > MaxLines) log.Lines.Dequeue();
        }
    }

    /// <summary>The newest screenshot of a project.</summary>
    public (DateTimeOffset At, string Path)? ScreenOf(string projectId) =>
        _kept is { } kept && kept.Screens.TryGetValue(projectId, out var screen) ? screen : null;

    public IReadOnlyList<PhoneLogLine> LinesOf(string projectId, long after)
    {
        if (_kept is not { } kept || !kept.Logs.TryGetValue(projectId, out var log)) return [];
        lock (log) return log.Lines.Where(l => l.N > after).ToList();
    }
}
