using System.Text.RegularExpressions;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>
/// Reads from the output of an ok-script project why its task did not start or broke off. Such a project ends with exit
/// code 0 either way. The line that reports the failure only names the task
/// (<c>TaskExecutor:Daily Task exception stopped Traceback ...</c>, <c>ok:start error Traceback ...</c>); what happened is in
/// the last line of the Python traceback behind it, or, for a game that could not be reached, in the lines before it.
/// </summary>
internal sealed partial class OkScriptFailure
{
    private const string Stopped = " exception stopped", NotStarted = "ok:start error";

    private readonly Lock _gate = new();
    private LogLevelKind? _stream;
    private string? _task;
    private string? _words;
    private string? _game;
    private bool _open;
    private bool _inCalls;

    /// <summary>
    /// The lines with which a run of <paramref name="taskName"/> fails. Helpers that work along with it may break off
    /// without harm; when its name is not known, they cannot be told apart.
    /// </summary>
    public static string PatternFor(string? taskName) =>
        $@"\b{NotStarted}\b|\bTaskExecutor:\s*{(string.IsNullOrWhiteSpace(taskName) ? ".+?" : Regex.Escape(taskName.Trim()))}{Stopped}\b";

    public static bool IsReportedBy(string line) =>
        line.Contains(Stopped, StringComparison.Ordinal) || line.Contains(NotStarted, StringComparison.Ordinal);

    /// <summary>Why the task did not start or ended; null until that has been read.</summary>
    public string? Reason
    {
        get
        {
            lock (_gate)
            {
                return _words is null ? null
                    : _task is not null ? $"{_task}：{_words}"
                    : _words.StartsWith("Start task failed", StringComparison.Ordinal) ? _game ?? Loc.Get("Main_OkNotStarted") : _words;
            }
        }
    }

    /// <summary>Has to see every line of the output, in order.</summary>
    public void Observe(LogEntry entry)
    {
        lock (_gate)
        {
            if (_stream is null && Start().Match(entry.Message) is { Success: true } start)
                (_task, _stream, _open) = (start.Groups["task"].Success ? start.Groups["task"].Value.Trim() : null, entry.Level, true);
            // The other stream goes on writing in between, and may be a little behind.
            else if (!_open || entry.Level != _stream) ReadGame(entry.Message);
            else if (NextEntry().IsMatch(entry.Message)) _open = false;
            // Python indents the calls that led there. The line after them is the exception, whatever it is called.
            else if (entry.Message.StartsWith(' ')) _inCalls = true;
            else
            {
                // One exception may have led to another. The last one is what ended the task.
                if (_inCalls && Raised().Match(entry.Message) is { Success: true } raised)
                    _words = raised.Groups["message"].Success ? raised.Groups["message"].Value.Trim() : InWords(raised.Groups["type"].Value);
                _inCalls = false;
            }
        }
    }

    /// <summary>The usual end of a task is that something did not show up on the screen, and ok-script says no more than that.</summary>
    private static string InWords(string type) =>
        type.Split('.')[^1] is "WaitFailedException" or "CannotFindException" ? Loc.Get("Main_OkNotSeen") : type;

    /// <summary>
    /// What stands in the way of reaching the game. The project looks again every few seconds until its time is up, so only
    /// the last look counts.
    /// </summary>
    private void ReadGame(string line)
    {
        bool Says(string text) => line.Contains(text, StringComparison.Ordinal);
        if (Says("start_controller:start_device: "))
            _game = Says("'connected': False") && (Says("'full_path': ''") || Says("'full_path': None")) ? Loc.Get("Main_OkNoGame") : null;
        else if (Says("start_controller:starting game ") || Says("check_device_error msg: ")) _game = Loc.Get("Main_OkStartTimeout");
        else if (Says("try_capture_a_frame returned None") || (Says("waiting for game to start: ") && (Says("minimized") || Says("最小化"))))
            _game = Loc.Get("Main_OkNoPicture");
        else if (WindowSize().Match(line) is { Success: true } size) _game = Loc.Format("Main_OkWindowSize", size.Groups["detail"].Value.Trim());
    }

    [GeneratedRegex(@"\b(?:ok:start error|TaskExecutor:[\p{So}\p{Cs}\uFE0F\u200D\s]*(?<task>.+?) exception stopped) Traceback \(most recent call last\):")]
    private static partial Regex Start();

    [GeneratedRegex(@"\bcheck_device_error: resolution_error: (?<detail>.+)$")]
    private static partial Regex WindowSize();

    [GeneratedRegex(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d")]
    private static partial Regex NextEntry();

    [GeneratedRegex(@"^(?<type>[A-Za-z_][\w.]*)(?::\s*(?<message>\S.*))?\s*$")]
    private static partial Regex Raised();
}
