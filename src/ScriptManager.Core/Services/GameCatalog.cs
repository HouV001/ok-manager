using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>A PC game that projects play, and how to recognise it while it runs.</summary>
/// <param name="Id">Names the game in this app and towards the phone.</param>
/// <param name="Processes">Its processes, without <c>.exe</c>.</param>
/// <param name="ProjectIds">The projects that play it.</param>
public sealed record GameInfo(string Id, string Name, IReadOnlyList<string> Processes, IReadOnlyList<string> ProjectIds);

/// <summary>
/// Puts the projects together by the game they play. Projects only know the process of their game; its name comes from here,
/// or for a game this list does not know, from the project.
/// </summary>
public static class GameCatalog
{
    /// <summary>The games the phone always shows, in this order and before all others.</summary>
    public static readonly IReadOnlyList<string> Featured = ["genshin", "wuthering-waves", "silver-palace"];

    private static readonly (string Id, string Name, string[] Processes)[] Known =
    [
        ("genshin", "原神", ["YuanShen", "GenshinImpact"]),
        ("wuthering-waves", "鸣潮", ["Client-Win64-Shipping"]),
        ("silver-palace", "白银之城", ["SilverPalaceClient-Win64-Shipping"]),
        ("star-rail", "崩坏：星穹铁道", ["StarRail"]),
        ("zenless", "绝区零", ["ZenlessZoneZero"]),
        ("honkai-3", "崩坏3", ["BH3"]),
        ("endfield", "明日方舟：终末地", ["Endfield"]),
        ("neverness", "异环", ["HTGame"]),
        ("exilium", "少女前线2：追放", ["GF2_Exilium"]),
        ("azur-promilia", "蓝色星原：旅谣", ["AzurPromilia"]),
        ("star-resonance", "星痕共鸣", ["Star"]),
        ("infinity-nikki", "无限暖暖", ["X6Game-Win64-Shipping"]),
        ("punishing", "战双帕弥什", ["PGR"]),
        ("brown-dust-2", "棕色尘埃2", ["BrownDust II"]),
        ("limbus", "边狱公司", ["LimbusCompany"]),
        ("nikke", "胜利女神：NIKKE", ["nikke"]),
        ("onmyoji", "阴阳师", ["onmyoji"]),
        ("chaos-zero", "卡厄思梦境", ["ssr-xcent"]),
        ("petit-planet", "星布谷地", ["PetitPlanet"])
    ];

    /// <param name="projects">Id, name and process of every project; several may play one game.</param>
    public static IReadOnlyList<GameInfo> Build(IEnumerable<(string Id, string Name, string? Process)> projects)
    {
        var games = new Dictionary<string, (string Name, string[] Processes, List<string> Projects)>(StringComparer.OrdinalIgnoreCase);
        // These are there even when no project of theirs is.
        foreach (var (id, name, processes) in Known.Where(k => Featured.Contains(k.Id))) games[id] = (name, processes, []);

        foreach (var project in projects)
        {
            if (GameWindowSpec.NormalizeProcessOrNull(project.Process) is not { } process) continue;
            var known = Known.FirstOrDefault(k => k.Processes.Contains(process, StringComparer.OrdinalIgnoreCase));
            var id = known.Id ?? process.ToLowerInvariant();
            if (!games.TryGetValue(id, out var game))
                games[id] = game = (known.Name ?? project.Name, known.Processes ?? [process], []);
            game.Projects.Add(project.Id);
        }

        return games.OrderBy(g => Featured.Contains(g.Key) ? 0 : 1)
            .Select(g => new GameInfo(g.Key, g.Value.Name, g.Value.Processes, g.Value.Projects)).ToList();
    }
}
