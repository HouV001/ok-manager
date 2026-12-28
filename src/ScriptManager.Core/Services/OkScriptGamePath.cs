using System.Text.Json.Nodes;

namespace ScriptManager.Core.Services;

/// <summary>
/// An ok-script project starts its game from where it last saw it (<c>pc_full_path</c> in <c>configs/devices.json</c>). One that
/// has never been connected to the game may not find it, and gives up at once. Windows usually remembers the place.
/// </summary>
public static class OkScriptGamePath
{
    /// <summary>Tells the project in <paramref name="installDirectory"/> where its game is, when it does not know.</summary>
    /// <param name="find">Looks up a game by its process name; only tests have another way to do that.</param>
    /// <returns>What the project was told; null when there was nothing to tell.</returns>
    public static string? Provide(string installDirectory, string? gameProcess, Func<string, string?>? find = null)
    {
        if (string.IsNullOrWhiteSpace(gameProcess) || OkScriptTaskService.FindProjectRoot(installDirectory) is not { } root) return null;
        var file = Path.Combine(root, "configs", "devices.json");
        var devices = ProjectSettingsFile.Read(file);
        if (devices is null && File.Exists(file)) return null; // Not to be read right now, so not to be replaced either.
        if (devices?["pc_full_path"] is JsonValue known && known.TryGetValue(out string? path) && File.Exists(path)) return null;
        if ((find ?? GameDiscoveryService.FindGamePath)(gameProcess) is not { } found) return null;

        devices ??= [];
        devices["pc_full_path"] = found;
        ProjectSettingsFile.Write(file, devices);
        return found;
    }
}
