using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScriptManager.Core.Models;

namespace ScriptManager.App.Services.Phone;

// The phone's side of this contract, with the meaning of every field, is web/src/pc/protocol.js in ok-mobile (docs/phone.md).

public sealed record PhoneSnapshot(
    string Today, PhonePc Pc, PhoneQueue Queue, IReadOnlyList<PhoneProject> Projects, IReadOnlyList<PhoneGame> Games,
    IReadOnlyList<PhoneInstall> Installs, PhoneSchedule Schedule, PhonePower Power, PhoneOptions Options, int RunsRev);

/// <param name="Version">Of OK-Manager.</param>
/// <param name="App">The version of the phone app this PC offers.</param>
/// <param name="Language">What is chosen on this PC, <c>System</c> or a language.</param>
/// <param name="Speaks">The language that comes down to, and all texts are in.</param>
public sealed record PhonePc(string Name, string? Note, string Version, string? App, string Language, string Speaks);

/// <param name="Plans">Ids of the plans being run; empty for the manual queue.</param>
/// <param name="Items">What this run consists of, in its order.</param>
public sealed record PhoneQueue(
    string State, bool CanStart, bool CanStop, string Text, string? Label, IReadOnlyList<string> Batch,
    IReadOnlyList<string> Plans, IReadOnlyList<PhoneRunStep> Items);

/// <param name="Key">Of the project's task.</param>
public sealed record PhoneRunStep(string Id, string Key, QueueItemStatus State);

public sealed record PhoneProject(
    string Id, string Title, string? Subtitle, bool InQueue, ScriptRunState RunState, QueueItemStatus? QueueStatus,
    string? Message, string? Step, string Target, string Task, string TaskKey, bool CanPickTask, bool CanEdit, bool CanRun, bool CanStop,
    string? Blocked, DateTimeOffset? StartedAt, bool HasScreen, DateTimeOffset? ScreenAt,
    string? Game, string? RunningTask, string? Place, string? Version, string? Update, IReadOnlyDictionary<string, PhoneTask> Tasks,
    bool KeepsGame);

/// <summary>One task of a project, for those that are chosen somewhere or were run today.</summary>
/// <param name="State">What became of it today, however it was started; null when it has not been run.</param>
public sealed record PhoneTask(string Label, RunHistoryItemStatus? State = null, DateTimeOffset? At = null, string? Error = null);

/// <param name="Featured">Has a page of its own even when no project of it was added.</param>
/// <param name="Installed">Whether the game itself was found on this PC.</param>
/// <param name="State"><c>closed</c>, <c>open</c> or <c>closing</c>.</param>
/// <param name="Offers">Projects for it that can still be added.</param>
public sealed record PhoneGame(
    string Id, string Name, bool Featured, bool Installed, string State, DateTimeOffset? Since, string? Problem,
    IReadOnlyList<string> Projects, IReadOnlyList<PhoneOffer> Offers);

public sealed record PhoneOffer(string Id, string Title, string? About);

/// <summary>A project being installed or updated because a phone asked for it.</summary>
public sealed record PhoneInstall(string Id, string Title, string? Text, double Percent, string? Error);

/// <summary>How queues and plans start and end.</summary>
public sealed record PhoneOptions(
    bool CloseGames, string StartRule, IReadOnlyList<PhoneChoice> StartRules, bool Wake, string WakeLead, IReadOnlyList<PhoneChoice> WakeLeads,
    bool KeepAwake, bool OnlyAfterAuto, string Countdown, IReadOnlyList<PhoneChoice> Countdowns, bool RemoveDone);

public sealed record PhoneSchedule(
    bool On, string Mode, DateTimeOffset? NextAt, IReadOnlyList<string> NextPlans, IReadOnlyList<PhonePlan> Plans);

/// <param name="Steps">Null when each time has its own projects.</param>
/// <param name="StepTasks">As <paramref name="Steps"/>, with the key of each project's task; null follows the project.</param>
public sealed record PhonePlan(
    string Id, string Name, bool On, bool CanRun, IReadOnlyList<PhoneTime> Times, IReadOnlyList<IReadOnlyList<string>>? Steps,
    bool SkipDone, IReadOnlyList<IReadOnlyDictionary<string, string?>>? StepTasks, DateTimeOffset? NextAt);

/// <param name="Days">0 is Sunday; null is every day.</param>
public sealed record PhoneTime(
    string Id, string At, bool On, IReadOnlyList<string> Projects, IReadOnlyList<int>? Days, IReadOnlyDictionary<string, string?>? Tasks);

/// <summary>A plan as a phone has put it together, saved as a whole.</summary>
/// <param name="OwnProjects">Each time has its own projects; otherwise every time runs the same steps.</param>
public sealed record PhonePlanEdit(
    string? Name, bool On, bool OwnProjects, bool SkipDone, IReadOnlyList<PhoneTimeEdit>? Times, IReadOnlyList<Dictionary<string, string?>>? Steps);

public sealed record PhoneTimeEdit(string? At, bool On, IReadOnlyList<int>? Days, Dictionary<string, string?>? Projects);

public sealed record PhonePower(string Action, IReadOnlyList<PhoneChoice> Options, string? Note, PhoneCountdown? Countdown);

public sealed record PhoneCountdown(string Label, DateTimeOffset EndsAt);

public sealed record PhoneChoice(string Key, string Label, string? Hint = null);

public sealed record PhoneRun(
    string Id, string Day, bool Queue, IReadOnlyList<string>? Plans, DateTimeOffset StartedAt, DateTimeOffset EndedAt, RunHistoryOutcome Outcome,
    IReadOnlyList<PhoneRunItem> Items);

public sealed record PhoneRunItem(
    string Id, string Title, string? Task, RunHistoryItemStatus Status, DateTimeOffset StartedAt, DateTimeOffset EndedAt, string? Error, bool HasPicture);

public sealed record PhoneLogLine(int N, DateTimeOffset At, string? Tone, string Text);

/// <summary>
/// Everything a phone may ask for: a known word with ids and choices this PC offered, and the values of settings. Never a
/// path, a program or an argument.
/// </summary>
public sealed record PhoneCommand(
    string? Cmd, string? Id = null, bool? On = null, string? Before = null, string? Key = null, string? Plan = null,
    string? Time = null, string? At = null, string? Action = null, string? Run = null, int? Item = null,
    string? Game = null, string? Page = null, JsonElement? Value = null, int? After = null, bool? CloseOthers = null, bool? CloseGame = null);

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
    public IReadOnlyList<PhoneChoice>? Tasks { get; init; }
    public IReadOnlyList<PhoneRun>? Runs { get; init; }
    public IReadOnlyList<SettingsPage>? Pages { get; init; }
    public IReadOnlyList<PhoneOffer>? Catalog { get; init; }
    public IReadOnlyList<PhoneLogLine>? Lines { get; init; }
    public string? Plan { get; init; }

    /// <summary>Something to know although the answer is there.</summary>
    public string? Note { get; init; }
}

/// <summary>One published state of the PC, already written as JSON.</summary>
public sealed record PhoneState(string Rev, string Json);

public static class PhoneJson
{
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
