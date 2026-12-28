using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public class GameHandoverTests
{
    private static readonly PlannedProject Garden = new("okww", "GardenTask"), Daily = new("okww", "DailyTask"),
        Zzz = new("zzz-od", null), Maa = new("maa", null);

    private static readonly IReadOnlySet<PlannedProject> Nothing = new HashSet<PlannedProject>(ReferenceEqualityComparer.Instance);

    // okww and ok-ww-2 play the same game; MAA has an emulator of its own.
    private static (string?, bool) Look(PlannedProject p) => p.Id switch
    {
        "okww" or "ok-ww-2" => ("wuthering-waves", true), "zzz-od" => ("zenless", true), "maa" => (null, false), _ => (null, true)
    };

    private static bool Continues(PlanFlow flow, PlannedProject task, IReadOnlySet<PlannedProject>? begun = null) =>
        GameHandover.Continues("wuthering-waves", GameHandover.After(flow, task, begun ?? Nothing).Select(step => step.Select(Look)));

    private static PlanFlow Flow(params PlannedProject[][] steps) => new("每日", steps);

    [Fact]
    public void AGameStaysOpenForTheNextTaskThatPlaysItAndClosesAfterTheLast()
    {
        var flow = Flow([Garden], [Daily], [Zzz]);
        Assert.True(Continues(flow, Garden));
        Assert.False(Continues(flow, Daily));
        Assert.False(Continues(flow, Zzz));
        Assert.True(Continues(Flow([Garden], [new PlannedProject("ok-ww-2", null)]), Garden));
    }

    [Fact]
    public void AnotherGameInBetweenNeedsTheDesktopForItself()
    {
        Assert.False(Continues(Flow([Garden], [Zzz], [Daily]), Garden));
        Assert.True(Continues(Flow([Garden], [Maa], [Daily]), Garden)); // An emulator does not.
        Assert.True(Continues(Flow([Garden, Maa], [Daily]), Garden));
    }

    [Fact]
    public void TheSameTaskTwiceIsToldApartByItsPlace()
    {
        PlannedProject first = new("okww", "DailyTask"), second = new("okww", "DailyTask");
        var flow = Flow([first], [second]);
        Assert.True(Continues(flow, first));
        Assert.False(Continues(flow, second));
        // Both of one step wait for each other. Whichever comes second is the last one.
        var together = Flow([first, second]);
        Assert.True(Continues(together, second));
        Assert.False(Continues(together, first, new HashSet<PlannedProject>(ReferenceEqualityComparer.Instance) { second }));
    }

    [Theory]
    [InlineData(null, true, true)]                    // OK-WW on the main desktop: without -e its game stays.
    [InlineData(null, false, false)]                  // In a child session it needs a window, and with that -e.
    [InlineData("-t Daily --headless", false, true)]  // Arguments of its own, as ok-sp has them.
    [InlineData("-t Daily -e", true, false)]
    [InlineData("-t Daily --exit", true, false)]
    public void OnlyWhatIsKnownToLeaveItsGameOpenIsSaidToDoSo(string? own, bool headless, bool expected) =>
        Assert.Equal(expected, GameHandover.CanKeepGame(new ScriptManifest { Id = "okww", Arguments = "-X utf8" }, new OkScriptTask(3, "DailyTask", "DailyTask") { Arguments = own }, headless));

    [Fact]
    public void WithoutAChosenTaskTheProjectsOwnSwitchDecides()
    {
        // BetterGI and the usual run of OK-NTE end as they are set up themselves, so nothing is promised for them.
        var keeps = Directory.GetFiles(Scripts, "*.json").Select(Read)
            .Where(manifest => GameHandover.CanKeepGame(manifest, null, headless: true)).Select(manifest => manifest.Id).Order();
        Assert.Equal(["aalc", "m7a", "zzz-od"], keeps);
    }

    private static string Scripts
    {
        get
        {
            var folder = AppContext.BaseDirectory;
            while (!Directory.Exists(Path.Combine(folder, "scripts"))) folder = Path.GetDirectoryName(folder)!;
            return Path.Combine(folder, "scripts");
        }
    }

    private static ScriptManifest Read(string file) =>
        System.Text.Json.JsonSerializer.Deserialize<ScriptManifest>(File.ReadAllText(file), ManifestService.JsonOptions)!;

    [Theory]
    [InlineData(true, false, "-t 3 -e --headless")]  // As OK-Manager has always done it: the project ends its game, too.
    [InlineData(true, true, "-t 3 --headless")]      // Without a window the program ends with its task all the same.
    [InlineData(false, false, "-t 3 -e")]
    [InlineData(false, true, "-t 3 -e")]             // With a window it would stay open and hold up everything after it.
    public void OkScriptIsToldToEndWithOrWithoutItsGame(bool headless, bool keepGame, string expected)
    {
        var task = new OkScriptTask(3, "src.task.GardenTask", "GardenTask");
        Assert.Equal(expected, OkScriptTaskService.BuildTaskArguments(task, headless: headless, keepGame: keepGame));
        Assert.Equal($"--x {expected} -r 1600x900", OkScriptTaskService.AppendTaskArguments("--x", task, new GameResolution(1600, 900), headless, keepGame));
        // A project that never closes its game has arguments of its own.
        Assert.Equal("-t Own --headless", OkScriptTaskService.BuildTaskArguments(task with { Arguments = "-t Own --headless" }, headless: headless, keepGame: keepGame));
    }

    [Theory]
    [InlineData("zzz-od", "--onedragon --close-game", "--onedragon")]
    [InlineData("m7a", "main --non-interactive --after-finish Exit", "main --non-interactive --after-finish None")]
    [InlineData("aalc", "start --exit 6", "start --exit 5")]
    [InlineData("bettergi", "startOneDragon", "startOneDragon")] // Its own settings say what happens at the end.
    public void ProjectsWithSuchASwitchAreToldToLeaveTheirGameOpen(string id, string closing, string keeping)
    {
        var manifest = Read(Path.Combine(Scripts, id + ".json"));

        var usual = ManifestService.CreateQueueRunManifest(manifest);
        Assert.Equal((closing, false), (usual.Arguments, usual.KeepGame));
        var kept = ManifestService.CreateQueueRunManifest(manifest, keepGame: true);
        Assert.Equal((keeping, true), (kept.Arguments, kept.KeepGame));
        Assert.True(ManifestService.Clone(kept).KeepGame);
        if (id == "m7a") Assert.Equal("daily --non-interactive --after-finish None", ManifestService.CreateQueueRunManifest(manifest, "daily", keepGame: true).Arguments);
    }

    [Fact]
    public void AScriptWithoutQueueArgumentsStillKnowsThatItsGameStays()
    {
        var manifest = new ScriptManifest { Id = "own", Arguments = "a" };
        Assert.Same(manifest, ManifestService.CreateQueueRunManifest(manifest));
        var kept = ManifestService.CreateQueueRunManifest(manifest, keepGame: true);
        Assert.Equal(("a", true), (kept.Arguments, kept.KeepGame));
        Assert.False(manifest.KeepGame);
    }
}
