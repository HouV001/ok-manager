using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>Checks new values of settings and puts them into a project's JSON files, leaving everything else in them alone.</summary>
internal static class ProjectSettingsFile
{
    private const int LongestText = 4000, LongestList = 200;

    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true, IndentSize = 4, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static JsonObject? Read(string path)
    {
        try
        {
            return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static void Write(string path, JsonObject values)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // The project may read the file at any moment, so it must never find half of it.
        var temporary = path + ".new";
        File.WriteAllText(temporary, values.ToJsonString(Format));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>The value as it is stored; null when the setting cannot have it.</summary>
    public static JsonNode? Accept(ProjectSetting setting, JsonElement value)
    {
        bool Offered(JsonElement one) => setting.Options!.Any(o => JsonElement.DeepEquals(o.Key, one));
        bool InRange(double number) => double.IsFinite(number) && !(number < setting.Min) && !(number > setting.Max);

        switch (setting.Kind)
        {
            case SettingKinds.Switch when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                return JsonValue.Create(value.GetBoolean());
            case SettingKinds.Whole when value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var whole) && InRange(whole):
                return JsonValue.Create(whole);
            case SettingKinds.Number when value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && InRange(number):
                // Python tells 7 from 7.0, and ok-script drops a value of the wrong type.
                var text = number.ToString("R", CultureInfo.InvariantCulture);
                return JsonNode.Parse(text.AsSpan().IndexOfAny(".E") < 0 ? text + ".0" : text);
            case SettingKinds.Text when value.ValueKind == JsonValueKind.String && value.GetString() is { Length: <= LongestText } line && !line.Contains('\n'):
                return JsonValue.Create(line);
            case SettingKinds.Lines when value.ValueKind == JsonValueKind.String && value.GetString() is { Length: <= LongestText } lines:
                return JsonValue.Create(lines);
            case SettingKinds.Choice when setting.Options is not null && Offered(value):
                return JsonNode.Parse(value.GetRawText());
            case SettingKinds.Choices when setting.Options is not null && value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(Offered):
            case SettingKinds.List when value.ValueKind == JsonValueKind.Array && value.GetArrayLength() <= LongestList && value.EnumerateArray().All(one =>
                setting.Options is not null ? Offered(one) : one.ValueKind == JsonValueKind.String && one.GetString()!.Length <= LongestText):
                return JsonNode.Parse(value.GetRawText());
            default:
                return null;
        }
    }

    /// <summary>What the file says, or the default when it says nothing or something of another type.</summary>
    public static JsonElement Current(JsonObject? values, string key, JsonElement fallback)
    {
        if (values is null || !values.TryGetPropertyValue(key, out var node) || node is null) return fallback;
        var element = JsonSerializer.SerializeToElement(node);
        bool IsSwitch(JsonElement e) => e.ValueKind is JsonValueKind.True or JsonValueKind.False;
        return element.ValueKind == fallback.ValueKind || IsSwitch(element) && IsSwitch(fallback) ? element : fallback;
    }
}
