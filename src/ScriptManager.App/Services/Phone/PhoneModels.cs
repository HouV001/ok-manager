using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScriptManager.Core.Models;

namespace ScriptManager.App.Services.Phone;

// The phone's side of this contract, with the meaning of every field, is web/src/pc/protocol.js in OK-Mobile. A field that
// is missing there means that this PC cannot do it, and the page leaves it out.

public sealed record PhoneSnapshot(string Today, PhonePc Pc, PhoneQueue Queue, IReadOnlyList<PhoneProject> Projects, int RunsRev);

/// <param name="Version">Of OK-Manager.</param>
/// <param name="Speaks">The language of all texts.</param>
public sealed record PhonePc(string Name, string Version, string Speaks);

/// <param name="Label">The plans being run; null for the manual queue.</param>
/// <param name="Batch">Ids of the projects in this run.</param>
public sealed record PhoneQueue(string State, bool CanStart, bool CanStop, string Text, string? Label, IReadOnlyList<string> Batch);

/// <param name="Blocked">Why it cannot run until something is set up on this PC.</param>
public sealed record PhoneProject(
    string Id, string Title, string? Subtitle, bool InQueue, ScriptRunState RunState, QueueItemStatus? QueueStatus, string? Message,
    string Target, string Task, bool CanRun, bool CanStop, string? Blocked, DateTimeOffset? StartedAt, bool HasScreen, DateTimeOffset? ScreenAt);

public sealed record PhoneRun(
    string Id, string Day, bool Queue, DateTimeOffset StartedAt, DateTimeOffset EndedAt, RunHistoryOutcome Outcome, IReadOnlyList<PhoneRunItem> Items)
{
    /// <summary>Empty: the history does not tell a plan from the queue.</summary>
    public IReadOnlyList<string> Plans => [];
}

public sealed record PhoneRunItem(
    string Id, string Title, string? Task, RunHistoryItemStatus Status, DateTimeOffset StartedAt, DateTimeOffset EndedAt, string? Error, bool HasPicture);

/// <param name="N">Rises from line to line, and never starts again.</param>
public sealed record PhoneLogLine(long N, DateTimeOffset At, string? Tone, string Text);

/// <summary>Everything a phone may ask for: a known word with ids this PC has sent. Never a path, a program or an argument.</summary>
public sealed record PhoneCommand(string? Cmd, string? Id = null, string? Run = null, int? Item = null, long? After = null);

public sealed record PhoneReply(bool Ok, string? Error = null)
{
    public static readonly PhoneReply Done = new(true);
    public static PhoneReply Refuse(string why) => new(false, why);

    /// <summary>From this state on the phone sees what the command has changed.</summary>
    public string? Rev { get; init; }

    /// <summary>The PC no longer knows this phone: it has to pair again.</summary>
    public bool? Forgotten { get; init; }
    public DateTimeOffset? At { get; init; }
    public string? Image { get; init; }
    public IReadOnlyList<PhoneRun>? Runs { get; init; }
    public IReadOnlyList<PhoneLogLine>? Lines { get; init; }
}

/// <summary>One published state of the PC, already written as JSON.</summary>
public sealed record PhoneState(string Rev, string Json);

public static class PhoneJson
{
    /// <summary>What does not apply is left out.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(), new WholeSeconds() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Replies leave out what does not apply to them.</summary>
    public static readonly JsonSerializerOptions Reply = new(Options) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>The PC's wall clock with its offset, to the second: the phone reads the clock off the text.</summary>
    private sealed class WholeSeconds : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetDateTimeOffset();

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToLocalTime().ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture));
    }
}
