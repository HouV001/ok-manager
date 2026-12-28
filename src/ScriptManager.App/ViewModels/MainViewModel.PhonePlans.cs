using System.Globalization;
using System.Text.Json;
using ScriptManager.App.Services.Phone;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;

namespace ScriptManager.App.ViewModels;

/// <summary>Plans put together on a phone, and how queues and plans start and end.</summary>
public partial class MainViewModel
{
    private const int LongestPlanName = 40, MostPlanRows = 40;

    private async Task<PhoneReply> SavePlanAsync(ScheduleGroupViewModel? plan, JsonElement value)
    {
        PhonePlanEdit? edit;
        try { edit = value.Deserialize<PhonePlanEdit>(PhoneJson.Options); }
        catch (JsonException) { edit = null; }
        if (edit is null || ReadPlan(edit, plan?.Model) is not { } read) return PhoneReply.Refuse(Loc.Get("Phone_BadPlan"));
        var saved = SchedulingVm.SavePlan(plan, read);
        await SchedulingVm.SaveNowAsync();
        return PhoneReply.Done with { Plan = PhoneId(saved.Model) };
    }

    /// <summary>The plan a phone describes; null when something in it does not exist or makes no sense.</summary>
    private ScheduleGroup? ReadPlan(PhonePlanEdit edit, ScheduleGroup? before)
    {
        if (edit.Name?.Trim() is not { Length: > 0 and <= LongestPlanName } name || edit.Times is not { Count: <= MostPlanRows } times ||
            edit.Steps is { Count: > MostPlanRows }) return null;

        // A task chosen before stays, even when the project does not list it right now.
        var chosenBefore = before is null ? [] : before.Steps.Concat(before.Times.Select(t => t.Tasks)).SelectMany(t => t.Projects)
            .Select(p => (Id: p.Key.ToLowerInvariant(), Task: p.Value)).ToHashSet();
        PlanTasks? Read(Dictionary<string, string?>? projects)
        {
            var tasks = new PlanTasks();
            foreach (var (id, task) in projects ?? [])
            {
                if (ScriptsVm.Scripts.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is not { } project ||
                    task is not null && !Offers(project, task) && !chosenBefore.Contains((project.Id.ToLowerInvariant(), task))) return null;
                tasks.Projects[project.Id] = task;
            }
            return tasks;
        }

        var plan = new ScheduleGroup
        {
            Name = name, Enabled = edit.On, SkipCompleted = edit.SkipDone, Mode = edit.OwnProjects ? PlanMode.Timeline : PlanMode.Sequence
        };
        foreach (var time in times)
        {
            if (!TimeSpan.TryParseExact(time.At, @"hh\:mm", CultureInfo.InvariantCulture, out var at) || at >= TimeSpan.FromDays(1) ||
                time.Days is { } days && (days.Count == 0 || days.Any(d => d is < 0 or > 6)) ||
                Read(edit.OwnProjects ? time.Projects : null) is not { } tasks) return null;
            plan.Times.Add(new ScheduledRunTime
            {
                Time = ScheduledRunTime.FormatTime(at), Enabled = time.On, Tasks = tasks,
                Days = time.Days?.Distinct().Select(d => (DayOfWeek)d).ToList() ?? ScheduledRunTime.AllDays()
            });
        }
        foreach (var step in edit.OwnProjects ? [] : edit.Steps ?? [])
        {
            if (Read(step) is not { } tasks) return null;
            if (tasks.Projects.Count > 0) plan.Steps.Add(tasks);
        }
        return plan;
    }

    private PhoneOptions BuildPhoneOptions()
    {
        static List<PhoneChoice> Numbers(IEnumerable<NumberChoice> choices) =>
            choices.Select(o => new PhoneChoice(o.Value.ToString(CultureInfo.InvariantCulture), o.Label)).ToList();
        var s = SchedulingVm;
        return new PhoneOptions(
            s.CloseGameAfterRun, s.AutoRunMode.ToString(), s.AutoRunOptions.Select(o => new PhoneChoice(o.Mode.ToString(), o.Label)).ToList(),
            s.WakeToRun, s.SelectedWakeLead.Value.ToString(CultureInfo.InvariantCulture), Numbers(s.WakeLeadOptions),
            s.KeepAwakeWhileRunning, s.PowerActionOnlyAfterAutoRun,
            s.SelectedCountdown.Value.ToString(CultureInfo.InvariantCulture), Numbers(s.CountdownOptions), s.RemoveSuccessfulQueueEntries);
    }

    private bool SetOption(string key, JsonElement value)
    {
        var s = SchedulingVm;
        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            var on = value.GetBoolean();
            switch (key)
            {
                case "closeGames": s.CloseGameAfterRun = on; return true;
                case "wake": s.WakeToRun = on; return true;
                case "keepAwake": s.KeepAwakeWhileRunning = on; return true;
                case "onlyAfterAuto": s.PowerActionOnlyAfterAutoRun = on; return true;
                case "removeDone": s.RemoveSuccessfulQueueEntries = on; return true;
                default: return false;
            }
        }

        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        NumberChoice? Number(IEnumerable<NumberChoice> choices) => choices.FirstOrDefault(o => o.Value.ToString(CultureInfo.InvariantCulture) == text);
        switch (key)
        {
            case "startRule" when s.AutoRunOptions.FirstOrDefault(o => o.Mode.ToString() == text) is { } rule: s.SelectedAutoRunOption = rule; return true;
            case "wakeLead" when Number(s.WakeLeadOptions) is { } lead: s.SelectedWakeLead = lead; return true;
            case "countdown" when Number(s.CountdownOptions) is { } seconds: s.SelectedCountdown = seconds; return true;
            default: return false;
        }
    }
}
