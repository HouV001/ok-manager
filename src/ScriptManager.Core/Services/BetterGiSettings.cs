using System.Text.Json;
using System.Text.Json.Nodes;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>
/// The 一条龙 profiles of BetterGI (<c>User/OneDragon/*.json</c>): which steps run, and the settings those steps need. The
/// rest of BetterGI's settings stays in its own window.
/// </summary>
public static class BetterGiSettings
{
    private const string StepPrefix = "step:";

    private sealed record Profile(string Name, string Path, JsonObject Values);

    private static ProjectSetting Text(string key, string label, string? about = null) =>
        new() { Key = key, Label = label, About = about, Kind = SettingKinds.Text, Default = JsonSerializer.SerializeToElement("") };

    private static ProjectSetting Choice(string key, string label, string preset, params string[] options) => new()
    {
        Key = key, Label = label, Kind = SettingKinds.Choice, Default = JsonSerializer.SerializeToElement(preset),
        Options = options.Select(o => new SettingOption(JsonSerializer.SerializeToElement(o), o)).ToList()
    };

    // Names and choices as in BetterGI's OneDragonFlowConfig and the page that edits it.
    private static readonly ProjectSetting[] Fields =
    [
        Choice("CompletionAction", "跑完以后", "无", "无", "关闭游戏", "关闭软件", "关闭游戏和软件", "关机"),
        Text("PartyName", "刷秘境的队伍"),
        Text("DomainName", "刷哪个秘境", "写 BetterGI 里显示的名称。"),
        Text("DailyRewardPartyName", "领每日奖励的队伍", "用来增加好感，可以不填。"),
        Choice("AdventurersGuildCountry", "去哪里的冒险家协会", "枫丹", "挪德卡莱", "枫丹", "稻妻", "璃月", "蒙德"),
        Choice("CraftingBenchCountry", "去哪里的合成台", "枫丹", "枫丹", "稻妻", "璃月", "蒙德"),
        new() { Key = "MinResinToKeep", Label = "合成后留下多少原粹树脂", Kind = SettingKinds.Whole, Min = 0, Max = 200, Default = JsonSerializer.SerializeToElement(0) },
        Choice("SereniteaPotTpType", "怎么进尘歌壶", "地图传送", "地图传送", "尘歌壶道具")
    ];

    /// <summary>One page for each profile, called like the choice that runs it.</summary>
    public static IReadOnlyList<SettingsPage> Read(string installDirectory) => Files(installDirectory).Select(file =>
    {
        var profile = file.Values;
        return new SettingsPage
        {
            Id = file.Name, Name = file.Name,
            Settings = Steps(profile).Select(step => new ProjectSetting
            {
                Key = StepPrefix + step.Id, Label = step.Name, Kind = SettingKinds.Switch,
                Value = JsonSerializer.SerializeToElement(step.On), Default = JsonSerializer.SerializeToElement(true)
            }).Concat(Fields.Select(f => f with { Value = ProjectSettingsFile.Current(profile, f.Key, f.Default) })).ToList()
        };
    }).ToList();

    /// <returns>False when there is no such setting, or it cannot have this value.</returns>
    public static bool Write(string installDirectory, string profileName, string key, JsonElement value)
    {
        if (Files(installDirectory).FirstOrDefault(f => f.Name == profileName) is not { } file) return false;
        if (key.StartsWith(StepPrefix, StringComparison.Ordinal))
        {
            if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                file.Values["TaskEnabledList"] is not JsonObject steps || !steps.ContainsKey(key[StepPrefix.Length..])) return false;
            steps[key[StepPrefix.Length..]] = value.GetBoolean();
        }
        else
        {
            if (Fields.FirstOrDefault(f => f.Key == key) is not { } field || ProjectSettingsFile.Accept(field, value) is not { } accepted) return false;
            file.Values[key] = accepted;
        }
        ProjectSettingsFile.Write(file.Path, file.Values);
        return true;
    }

    private static IEnumerable<Profile> Files(string installDirectory)
    {
        var folder = Path.Combine(installDirectory, "User", "OneDragon");
        if (!Directory.Exists(folder)) yield break;
        foreach (var path in Directory.GetFiles(folder, "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            if (ProjectSettingsFile.Read(path) is not { } values) continue;
            var name = values["Name"] is JsonValue named && named.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : Path.GetFileNameWithoutExtension(path);
            yield return new Profile(name, path, values);
        }
    }

    /// <summary>The steps in the order they run. Older profiles name them directly, newer ones give each an id.</summary>
    private static IEnumerable<(string Id, string Name, bool On)> Steps(JsonObject profile)
    {
        if (profile["TaskEnabledList"] is not JsonObject enabled) yield break;
        var names = profile["TaskDefinitions"] as JsonObject;
        var order = profile["TaskOrder"] is JsonArray { Count: > 0 } ids
            ? ids.OfType<JsonValue>().Select(v => v.TryGetValue(out string? id) ? id : null).OfType<string>() : enabled.Select(e => e.Key);
        foreach (var id in order.ToList())
        {
            if (enabled[id] is not JsonValue state || !state.TryGetValue(out bool on)) continue;
            yield return (id, names?[id] is JsonValue called && called.TryGetValue(out string? name) ? name! : id, on);
        }
    }
}
