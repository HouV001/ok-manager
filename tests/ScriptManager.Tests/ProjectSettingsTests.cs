using System.Text.Json;
using ScriptManager.App.ViewModels;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

/// <summary>Settings of projects, read and changed for the phone.</summary>
public sealed class ProjectSettingsTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ok-manager-settings-");

    public void Dispose() => _folder.Delete(recursive: true);

    private string Write(string path, string text)
    {
        var full = Path.Combine(_folder.FullName, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    private static JsonElement Value(object value) => JsonSerializer.SerializeToElement(value);

    private const string Answer = """
        a line some library prints
        {"folder": "configs", "pages": [
        """ + """
        {"id": "DailyTask", "trigger": false, "name": "每日任务", "about": "领奖励", "group": "日常", "on": null, "settings": [
        """ + """
        {"key": "Farm", "label": "刷什么", "about": null, "kind": "choice", "value": "A", "default": "A", "min": null, "max": null, "options": [{"key": "A", "label": "甲"}, {"key": "B", "label": "乙"}], "when": null},
        """ + """
        {"key": "Total>=", "label": "总计", "about": null, "kind": "number", "value": 13.8, "default": 13.8, "min": null, "max": null, "options": null, "when": null},
        """ + """
        {"key": "Count", "label": "几次", "about": null, "kind": "whole", "value": 1, "default": 1, "min": 1, "max": 9, "options": null, "when": [{"key": "Farm", "any": ["B"]}]},
        """ + """
        {"key": "Pick", "label": "拾取", "about": null, "kind": "list", "value": ["吸收"], "default": ["吸收"], "min": null, "max": null, "options": null, "when": null}]},
        """ + """
        {"id": "AutoPickTask", "trigger": true, "name": "自动拾取", "about": null, "group": null, "on": true, "settings": []}]}
        """;

    private (OkScriptSettingsService Service, List<string> Asked) Project()
    {
        Write("data/apps/ok-x/app.json", "{}");
        Write("data/apps/ok-x/python/python.exe", "");
        Write("data/apps/ok-x/working/config.py", "config = {'onetime_tasks': [['src.DailyTask', 'DailyTask']]}");
        var asked = new List<string>();
        return (new OkScriptSettingsService((arguments, root, _) =>
        {
            asked.Add(string.Join(' ', arguments.TakeLast(2)));
            Assert.EndsWith("working", root);
            return Task.FromResult(new ProcessResult(0, Answer.ReplaceLineEndings("\n").Replace("[\n{", "[{").Replace(",\n{", ",{"), ""));
        }), asked);
    }

    [Fact]
    public async Task ValuesComeFromTheProjectsFilesAndTheRestFromItsCode()
    {
        var (service, asked) = Project();
        var file = Path.Combine(_folder.FullName, "data", "apps", "ok-x", "working", "configs", "DailyTask.json");
        var pages = await service.ReadAsync(_folder.FullName, "zh_CN");
        Assert.Equal(["DailyTask", "AutoPickTask"], pages.Select(p => p.Id));
        Assert.Equal("刷什么", pages[0].Settings[0].Label);
        Assert.Equal("Farm", pages[0].Settings[2].When!.Single().Key);

        // Changed in the project's own window meanwhile. A value of the wrong type is one it would drop.
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, """{"Farm": "B", "Count": "x", "Other": [1, 2], "Total>=": 7.0}""");
        pages = await service.ReadAsync(_folder.FullName, "zh_CN");
        Assert.Equal(["B", "7.0", "1"], new[] { 0, 1, 2 }.Select(i => pages[0].Settings[i].Value.ToString()));
        Assert.Equal(["config zh_CN"], asked); // The code is asked only once.
    }

    [Fact]
    public async Task OnlyValuesTheProjectOffersAreWritten()
    {
        var (service, _) = Project();
        await service.ReadAsync(_folder.FullName, "zh_CN");
        var file = Path.Combine(_folder.FullName, "data", "apps", "ok-x", "working", "configs", "DailyTask.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, """{"Farm": "A", "_hidden": "留着", "Total>=": 13.8}""");

        bool Set(string page, string key, object value) => service.Write(_folder.FullName, page, key, Value(value));
        Assert.True(Set("DailyTask", "Farm", "B"));
        Assert.True(Set("DailyTask", "Total>=", 7)); // Python has to read a float again.
        Assert.True(Set("DailyTask", "Pick", new[] { "吸收", "Absorb" }));
        Assert.True(Set("AutoPickTask", "_enabled", false));
        foreach (var (page, key, value) in new (string, string, object)[]
        {
            ("DailyTask", "Farm", "C"), ("DailyTask", "Farm", 1), ("DailyTask", "Count", 10), ("DailyTask", "Count", 1.5), ("DailyTask", "Count", "2"),
            ("DailyTask", "_hidden", "x"), ("DailyTask", "_enabled", true), ("DailyTask", "Pick", new[] { 1 }), ("../evil", "Farm", "B"), ("DailyTask", "New", true)
        }) Assert.False(Set(page, key, value));

        var text = File.ReadAllText(file);
        Assert.Contains("\"Total>=\": 7.0", text);
        Assert.Contains("留着", text);
        using var saved = JsonDocument.Parse(text);
        Assert.Equal("B", saved.RootElement.GetProperty("Farm").GetString());
        var pages = await service.ReadAsync(_folder.FullName, "zh_CN");
        Assert.Equal(2, pages[0].Settings[3].Value.GetArrayLength());
        Assert.False(pages[1].On);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.new"));
    }

    [Fact]
    public async Task AProjectThatDoesNotAnswerIsReportedAndOthersHaveNoSettings()
    {
        Project();
        var broken = new OkScriptSettingsService((_, _, _) => Task.FromResult(new ProcessResult(1, "", "Traceback\nImportError: No module named 'ok'")));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => broken.ReadAsync(_folder.FullName, "zh_CN"));
        Assert.Contains("No module named", error.Message);
        Assert.Empty(await broken.ReadAsync(Path.Combine(_folder.FullName, "nowhere"), "zh_CN"));
        Assert.False(broken.Write(_folder.FullName, "DailyTask", "Farm", Value("B")));
    }

    [Fact]
    public void StepsAndSettingsOfABetterGiProfileCanBeChanged()
    {
        var file = Write("User/OneDragon/a.json", """
            {"Name": "日常", "TaskEnabledList": {"id-2": false, "id-1": true}, "TaskOrder": ["id-1", "id-2"], "TaskDefinitions": {"id-1": "领取邮件", "id-2": "自动秘境"},
             "PartyName": "主队", "CompletionAction": "关闭游戏和软件", "MinResinToKeep": 40, "Unknown": {"x": 1}}
            """);
        Write("User/OneDragon/b.json", """{"Name": "旧的", "TaskEnabledList": {"合成树脂": true}}""");

        var pages = BetterGiSettings.Read(_folder.FullName);
        Assert.Equal(["日常", "旧的"], pages.Select(p => p.Id));
        Assert.Equal(["领取邮件", "自动秘境", "跑完以后"], pages[0].Settings.Take(3).Select(s => s.Label));
        Assert.Equal([true, false], pages[0].Settings.Take(2).Select(s => s.Value.GetBoolean()));
        Assert.Equal("无", pages[1].Settings[1].Value.GetString());

        bool Set(string key, object value) => BetterGiSettings.Write(_folder.FullName, "日常", key, Value(value));
        Assert.True(Set("step:id-2", true) && Set("CompletionAction", "关闭游戏") && Set("MinResinToKeep", 0) && Set("PartyName", "副队"));
        Assert.False(Set("step:id-3", true) || Set("CompletionAction", "格式化") || Set("MinResinToKeep", 500) || Set("Unknown", "x") || Set("step:id-1", "x"));
        Assert.False(BetterGiSettings.Write(_folder.FullName, "没有", "PartyName", Value("x")));

        using var saved = JsonDocument.Parse(File.ReadAllText(file));
        Assert.True(saved.RootElement.GetProperty("TaskEnabledList").GetProperty("id-2").GetBoolean());
        Assert.Equal(1, saved.RootElement.GetProperty("Unknown").GetProperty("x").GetInt32());
        Assert.Equal("副队", saved.RootElement.GetProperty("PartyName").GetString());
    }

    [Fact]
    public void AScriptGroupOfBetterGiRunsInPlaceOfAProfile()
    {
        Write("User/ScriptGroup/x.json", """{"name": "ignored", "Name": "狗粮 路线"}""");
        var group = Assert.Single(BetterGiOneDragonService.LoadGroups(_folder.FullName));
        Assert.Equal("--startGroups \"狗粮 路线\"", BetterGiOneDragonService.AppendProfileArgument("startOneDragon", group));
        Assert.Equal("startOneDragon \"日常\"", BetterGiOneDragonService.AppendProfileArgument("startOneDragon", "日常"));
        Assert.Contains("狗粮 路线", QueueTaskOption.CreateInstance(group).Label);
        Assert.DoesNotContain("--", QueueTaskOption.CreateInstance(group).Label);

        var run = new ScriptManifest { Id = "bettergi", CompletionLogPattern = "一条龙和配置组任务结束" };
        using var logs = new LogHubService(new AppPaths(_folder.FullName));
        BetterGiOneDragonService.PrepareQueueExit(run, _folder.FullName, group, logs);
        Assert.Matches(run.CompletionLogPattern!, "[10:00:00.000 INF] 配置组 狗粮 路线 执行结束");
        Assert.DoesNotMatch(run.CompletionLogPattern!, "[10:00:00.000 INF] 配置组 狗粮 路线 加载完成，共3个脚本，开始执行");
    }
}
