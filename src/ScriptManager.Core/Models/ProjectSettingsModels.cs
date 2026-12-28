using System.Text.Json;

namespace ScriptManager.Core.Models;

/// <summary>What can be set for one task of a project, or for all of them, as the project's own window shows it.</summary>
public sealed record SettingsPage
{
    /// <summary>The project's name for the task; the values are kept under it.</summary>
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? About { get; init; }
    public string? Group { get; init; }

    /// <summary>Applies to every task of the project.</summary>
    public bool General { get; init; }

    /// <summary>A helper that works along with other tasks; it is on or off instead of being run.</summary>
    public bool Trigger { get; init; }
    public bool? On { get; init; }

    /// <summary>The project has this task, but nothing more could be learned about it.</summary>
    public bool Failed { get; init; }
    public IReadOnlyList<ProjectSetting> Settings { get; init; } = [];
}

public static class SettingKinds
{
    public const string Switch = "switch", Whole = "whole", Number = "number", Text = "text", Lines = "lines";

    /// <summary>One of the options, several of them, or a list that may hold anything when there are no options.</summary>
    public const string Choice = "choice", Choices = "choices", List = "list";
}

public sealed record ProjectSetting
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    public string? About { get; init; }

    /// <summary>One of <see cref="SettingKinds"/>.</summary>
    public required string Kind { get; init; }
    public JsonElement Value { get; init; }
    public JsonElement Default { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public IReadOnlyList<SettingOption>? Options { get; init; }

    /// <summary>Only matters while all of these other settings have one of the given values.</summary>
    public IReadOnlyList<SettingCondition>? When { get; init; }
}

public sealed record SettingOption(JsonElement Key, string Label);

public sealed record SettingCondition(string Key, IReadOnlyList<JsonElement> Any);
