using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ScriptManager.App.Services.Phone;
using ScriptManager.App.ViewModels;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Core.Services.Phone;

namespace ScriptManager.Tests;

public sealed class PhonePairingTests
{
    private sealed class Clock : TimeProvider
    {
        public long Ticks { get; set; }
        public override long GetTimestamp() => Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private readonly PhoneAccessSettings _settings = new();
    private readonly Clock _clock = new();
    private readonly PhonePairing _pairing;

    public PhonePairingTests() => _pairing = new PhonePairing(_settings, _clock);

    private static string Other(string code) => ((int.Parse(code) + 1) % 1_000_000).ToString("D6");

    [Fact]
    public void ACodeWorksOnceAndOnlyAHashOfTheKeyIsKept()
    {
        Assert.Equal(PairingFailure.NoCode, _pairing.Pair("000000", "phone").Failure);
        var code = _pairing.NewCode();
        Assert.Matches("^[0-9]{6}$", code);
        var (phone, key, _, _) = _pairing.Pair(code, " Pixel 9 Pro\n");

        Assert.Equal("Pixel 9 Pro", phone!.Name);
        Assert.Equal(phone.Id, _pairing.Find(key)!.Id);
        Assert.DoesNotContain(key!, JsonSerializer.Serialize(_settings));
        Assert.Equal(PairingFailure.NoCode, _pairing.Pair(code, "again").Failure);
        Assert.Null(_pairing.CurrentCode);
    }

    [Fact]
    public void FiveWrongTriesOrFiveMinutesEndACode()
    {
        var code = _pairing.NewCode();
        for (var left = PhonePairing.MaxAttempts - 1; left > 0; left--)
        {
            var result = _pairing.Pair(Other(code), "x");
            Assert.Equal((PairingFailure.WrongCode, left), (result.Failure, result.AttemptsLeft));
        }
        Assert.Equal(PairingFailure.TooManyTries, _pairing.Pair(Other(code), "x").Failure);
        Assert.Equal(PairingFailure.NoCode, _pairing.Pair(code, "x").Failure);

        code = _pairing.NewCode();
        _clock.Ticks += PhonePairing.CodeLifetime.Ticks - 1;
        Assert.Equal(code, _pairing.CurrentCode!.Value.Code);
        _clock.Ticks += 1;
        Assert.Null(_pairing.CurrentCode);
        Assert.Equal(PairingFailure.NoCode, _pairing.Pair(code, "x").Failure);
    }

    [Fact]
    public void ARemovedPhoneIsNoLongerKnown()
    {
        var (phone, key, _, _) = _pairing.Pair(_pairing.NewCode(), "x");
        Assert.True(_pairing.Remove(phone!.Id));
        Assert.False(_pairing.Remove(phone.Id));
        Assert.Null(_pairing.Find(key));
        foreach (var bad in new[] { null, "", new string('x', 5000) }) Assert.Null(_pairing.Find(bad));
    }

    [Fact]
    public void AKnownPhoneThatPairsAgainKeepsItsPlaceAndGetsANewKey()
    {
        var older = _pairing.Pair(_pairing.NewCode(), "phone").Key;
        var first = _pairing.Pair(_pairing.NewCode(), "phone", "device-1").Key;
        var other = _pairing.Pair(_pairing.NewCode(), "phone", "device-2").Key;
        var again = _pairing.Pair(_pairing.NewCode(), "phone", "device-1").Key;

        Assert.Equal(["", "device-2", "device-1"], _settings.Phones.Select(p => p.Device));
        Assert.Null(_pairing.Find(first));
        foreach (var key in new[] { older, other, again }) Assert.NotNull(_pairing.Find(key));
        // Without an id of its own a phone can only be added.
        _pairing.Pair(_pairing.NewCode(), "phone", new string('x', 100));
        Assert.Equal(4, _settings.Phones.Count);
    }

    [Theory]
    [InlineData("100.64.0.0", true)]
    [InlineData("100.127.255.255", true)]
    [InlineData("::ffff:100.100.1.2", true)]
    [InlineData("100.63.255.255", false)]
    [InlineData("100.128.0.0", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("192.168.1.2", false)]
    [InlineData("::1", false)]
    public void OnlyTailscaleAddressesCount(string address, bool expected) =>
        Assert.Equal(expected, TailscaleNetwork.Contains(IPAddress.Parse(address)));

    [Fact]
    public async Task PairedPhonesSurviveARestartAndOlderStateFilesStillLoad()
    {
        var folder = Directory.CreateTempSubdirectory("ok-manager-phone-");
        try
        {
            var store = new StateStoreService(new AppPaths(folder.FullName));
            var state = new AppState();
            state.PhoneAccess.Enabled = true;
            var pairing = new PhonePairing(state.PhoneAccess);
            var key = pairing.Pair(pairing.NewCode(), "x").Key;
            await store.SaveAsync(state);
            var copy = new AppState();
            copy.CopyFrom(store.Load());
            Assert.True(copy.PhoneAccess.Enabled);
            Assert.NotNull(new PhonePairing(copy.PhoneAccess).Find(key));

            foreach (var old in new[] { "{}", """{"PhoneAccess":null}""", """{"PhoneAccess":{"Phones":null}}""" })
            {
                File.WriteAllText(new AppPaths(folder.FullName).StateFilePath, old);
                Assert.Empty(store.Load().PhoneAccess.Phones);
                Assert.False(store.Load().PhoneAccess.Enabled);
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}

public sealed class PhoneBridgeTests
{
    private string _json = "a";

    private PhoneBridge Bridge() => new(_ => Task.FromResult(_json), (_, _) => Task.FromResult(PhoneReply.Done), _ => { }, _ => { }, TimeSpan.FromMilliseconds(10));

    [Fact]
    public async Task AnswersAtOnceWithSomethingNewAndOtherwiseWaits()
    {
        var bridge = Bridge();
        var first = await bridge.WaitForStateAsync("", TimeSpan.FromSeconds(5), default);
        Assert.Equal("a", first!.Json);
        Assert.Null(await bridge.WaitForStateAsync(first.Rev, TimeSpan.FromMilliseconds(60), default));

        var waiting = bridge.WaitForStateAsync(first.Rev, TimeSpan.FromSeconds(20), default);
        _json = "b";
        var second = await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("b", second!.Json);
        Assert.NotEqual(first.Rev, second.Rev);
        // A phone that missed the change gets it from the state it knows, whichever that is.
        Assert.Equal(second, await bridge.WaitForStateAsync(first.Rev, TimeSpan.FromSeconds(5), default));
    }

    [Fact]
    public async Task AnotherStartOfTheAppDoesNotContinueTheNumbers()
    {
        var before = await Bridge().WaitForStateAsync("", TimeSpan.Zero, default);
        Assert.NotNull(await Bridge().WaitForStateAsync(before!.Rev, TimeSpan.Zero, default));
    }

    [Fact]
    public async Task WaitingEndsWithTheConnection()
    {
        var bridge = Bridge();
        var rev = (await bridge.WaitForStateAsync("", TimeSpan.Zero, default))!.Rev;
        using var gone = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bridge.WaitForStateAsync(rev, TimeSpan.FromSeconds(20), gone.Token));
    }

    [Fact]
    public void StatesAreWrittenTheWayThePhoneReadsThem()
    {
        var at = new DateTimeOffset(2026, 12, 27, 4, 5, 6, 789, TimeSpan.Zero);
        var project = new PhoneProject("okww", "OK-WW", null, true, ScriptRunState.Running, QueueItemStatus.Pending, null, null, "t", "task", "", false,
            true, false, true, null, at, true, null, "wuthering-waves", "刷声骸", "main", "v4", null,
            new Dictionary<string, PhoneTask> { [""] = new("默认流程"), ["TacetTask"] = new("无音区", RunHistoryItemStatus.Failed, at, "为什么") }, true);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(project, PhoneJson.Options));
        Assert.Equal("Running", json.RootElement.GetProperty("runState").GetString());
        Assert.Equal("Pending", json.RootElement.GetProperty("queueStatus").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("screenAt").ValueKind);
        // The keys of tasks are names of their own and stay as they are.
        Assert.Equal("Failed", json.RootElement.GetProperty("tasks").GetProperty("TacetTask").GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("tasks").GetProperty("").GetProperty("state").ValueKind);
        var written = json.RootElement.GetProperty("startedAt").GetString()!;
        Assert.Matches(@"^2026-12-2\dT\d\d:\d\d:06[+-]\d\d:\d\d$", written);
        Assert.Equal(at.ToUnixTimeSeconds(), DateTimeOffset.Parse(written).ToUnixTimeSeconds());
        Assert.Equal("""{"ok":true}""", JsonSerializer.Serialize(PhoneReply.Done, PhoneJson.Reply));
    }

    [Fact]
    public void PlansAndSettingsArriveTheWayThePhoneSendsThem()
    {
        var command = JsonSerializer.Deserialize<PhoneCommand>("""
            {"cmd":"savePlan","plan":null,"value":{"name":"晚上","on":true,"ownProjects":false,"skipDone":true,
             "times":[{"at":"23:10","on":true,"days":[0,6],"projects":null},{"at":"08:00","on":false,"days":null,"projects":null}],"steps":[{"okww":"TacetTask","maa":null}]}}
            """, PhoneJson.Options)!;
        Assert.Null(command.Plan);
        var plan = command.Value!.Value.Deserialize<PhonePlanEdit>(PhoneJson.Options)!;
        Assert.Equal(("晚上", true, false, true), (plan.Name, plan.On, plan.OwnProjects, plan.SkipDone));
        Assert.Equal([0, 6], plan.Times![0].Days!);
        Assert.Null(plan.Times[1].Days);
        Assert.Equal(("TacetTask", null), (plan.Steps![0]["okww"], plan.Steps[0]["maa"]));
        var setting = JsonSerializer.Deserialize<PhoneCommand>("""{"cmd":"setSetting","id":"okww","page":"DailyTask","key":"Farm","value":["a",1]}""", PhoneJson.Options)!;
        Assert.Equal(("DailyTask", "Farm", JsonValueKind.Array), (setting.Page, setting.Key, setting.Value!.Value.ValueKind));
    }

    [Fact]
    public void AProjectKnowsSinceWhenItRuns()
    {
        var item = new ScriptItemViewModel(new ScriptManifest { Id = "a", Name = "OK-WW（鸣潮自动化）" }, null, new AppPaths(Path.GetTempPath()));
        Assert.Equal("鸣潮自动化", item.GameName);
        Assert.Null(item.RunningSince);
        item.RunState = ScriptRunState.Running;
        item.RunningTask = "日常";
        var since = item.RunningSince;
        Assert.NotNull(since);
        item.RunState = ScriptRunState.Stopping;
        Assert.Equal(since, item.RunningSince);
        item.RunState = ScriptRunState.Idle;
        Assert.Null(item.RunningSince);
        Assert.Null(item.RunningTask);
    }
}

public sealed class PhoneServerTests : IAsyncLifetime
{
    private sealed class Backend : IPhoneBackend
    {
        public List<PhoneCommand> Commands { get; } = [];
        public TaskCompletionSource<PhoneState?> Next { get; set; } = new();

        public async Task<PhoneState?> WaitForStateAsync(string? after, TimeSpan patience, CancellationToken cancellationToken) =>
            after == "" ? new PhoneState("x.1", """{"today":"2026-12-27"}""") : await Next.Task.WaitAsync(cancellationToken);

        public Task<PhoneReply> ExecuteAsync(PhoneCommand command, CancellationToken cancellationToken)
        {
            Commands.Add(command);
            return Task.FromResult(command.Cmd == "startQueue" ? PhoneReply.Refuse("busy") : PhoneReply.Done);
        }

        public PairedPhone? Paired { get; private set; }
        public void PhonePaired(PairedPhone phone) => Paired = phone;

        public PairedPhone? Left { get; private set; }
        public void PhoneLeft(PairedPhone phone) => Left = phone;
    }

    private readonly Backend _backend = new();
    private readonly PhonePairing _pairing = new(new PhoneAccessSettings());
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(10) };
    private readonly string _files = Path.Combine(Path.GetTempPath(), $"okm-phone-{Guid.NewGuid():N}");
    private PhoneServer _server = null!;

    /// <summary>What comes with OK-Manager for phones, in small: the page, the app, and something that must stay here.</summary>
    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(_files, "web", "src"));
        await File.WriteAllTextAsync(Path.Combine(_files, "web", "index.html"), "<title>the page</title>");
        await File.WriteAllTextAsync(Path.Combine(_files, "web", "src", "app.js"), "the script");
        await File.WriteAllTextAsync(Path.Combine(_files, "web", "notes.txt"), "secret");
        await File.WriteAllTextAsync(Path.Combine(_files, "secret.js"), "secret");
        await using (var app = await ZipFile.OpenAsync(Path.Combine(_files, "ok-mobile.apk"), ZipArchiveMode.Create))
        await using (var version = new StreamWriter(await app.CreateEntry("assets/web/version.txt").OpenAsync()))
            await version.WriteAsync("1.2.3");
        _server = await StartAsync(_ => true);
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _server.DisposeAsync();
        Directory.Delete(_files, recursive: true);
    }

    private Task<PhoneServer> StartAsync(Func<IPAddress?, bool>? allowed) =>
        PhoneServer.StartAsync(IPAddress.Loopback, 0, _backend, _pairing, allowed, files: _files);

    private string OwnOrigin => $"http://{_server.Host}";

    /// <summary>Pairs the way a browser does it, and answers with the cookie that it then has.</summary>
    private async Task<(string Cookie, string Set, JsonElement Body)> PairBrowserAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{OwnOrigin}/v1/pair") { Content = JsonContent.Create(new { code = _pairing.NewCode(), name = "browser" }) };
        request.Headers.Add("Origin", OwnOrigin);
        using var response = await _http.SendAsync(request);
        var set = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        return (set[..set.IndexOf(';')], set, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement);
    }

    private static Action<HttpRequestMessage> From(string? origin, string? cookie) => request =>
    {
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (cookie is not null) request.Headers.Add("Cookie", $"other=1; {cookie}");
    };

    private async Task<(int Status, JsonElement Body)> AskAsync(HttpMethod method, string path, object? body = null, string? key = null,
        Action<HttpRequestMessage>? change = null, PhoneServer? server = null)
    {
        using var request = new HttpRequestMessage(method, $"http://{(server ?? _server).Host}{path}");
        if (body is not null) request.Content = body is string text ? new StringContent(text, Encoding.UTF8, "application/json") : JsonContent.Create(body);
        if (key is not null) request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {key}");
        change?.Invoke(request);
        using var response = await _http.SendAsync(request);
        var json = await response.Content.ReadAsStringAsync();
        return ((int)response.StatusCode, json.StartsWith('{') ? JsonDocument.Parse(json).RootElement : default);
    }

    private async Task<string> PairAsync() =>
        (await AskAsync(HttpMethod.Post, "/v1/pair", new { code = _pairing.NewCode(), name = "phone" })).Body.GetProperty("key").GetString()!;

    [Fact]
    public async Task APairedPhoneSeesTheStateAndSendsCommands()
    {
        var key = await PairAsync();
        Assert.Equal("phone", _backend.Paired!.Name);

        var state = await AskAsync(HttpMethod.Get, "/v1/state?after=", key: key);
        Assert.Equal("x.1", state.Body.GetProperty("rev").GetString());
        Assert.Equal("2026-12-27", state.Body.GetProperty("snapshot").GetProperty("today").GetString());
        Assert.Equal(state.Body.GetProperty("time").GetString(), state.Body.GetProperty("snapshot").GetProperty("time").GetString());

        Assert.True((await AskAsync(HttpMethod.Post, "/v1/command", new { cmd = "setTask", id = "okww", key = "DailyTask" }, key)).Body.GetProperty("ok").GetBoolean());
        Assert.Equal(new PhoneCommand("setTask", Id: "okww", Key: "DailyTask"), Assert.Single(_backend.Commands));
        Assert.Equal("busy", (await AskAsync(HttpMethod.Post, "/v1/command", new { cmd = "startQueue" }, key)).Body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task WithoutAKnownKeyNothingIsTold()
    {
        foreach (var key in new[] { null, "", "wrong", new string('x', 3000) })
        {
            var state = await AskAsync(HttpMethod.Get, "/v1/state?after=", key: key);
            Assert.Equal(401, state.Status);
            Assert.True(state.Body.GetProperty("forgotten").GetBoolean());
            Assert.Equal(401, (await AskAsync(HttpMethod.Post, "/v1/command", new { cmd = "startQueue" }, key)).Status);
        }
        Assert.Empty(_backend.Commands);
    }

    [Fact]
    public async Task APhoneThatLeavesIsNoLongerKnown()
    {
        var key = await PairAsync();
        Assert.Equal(401, (await AskAsync(HttpMethod.Post, "/v1/leave", new { })).Status);
        Assert.True((await AskAsync(HttpMethod.Post, "/v1/leave", new { }, key)).Body.GetProperty("ok").GetBoolean());
        Assert.Equal(_backend.Paired!.Id, _backend.Left!.Id);
        Assert.Equal(401, (await AskAsync(HttpMethod.Get, "/v1/state?after=", key: key)).Status);
    }

    [Theory]
    [InlineData("en", "The code no longer works")]
    [InlineData("zh-Hant", "配對碼")]
    [InlineData("zh-Hans", "配对码")]
    [InlineData("ja,zh-TW;q=0.9,en;q=0.5", "配對碼")]
    public async Task APhoneIsToldInItsOwnLanguageWhyItCannotPair(string languages, string expected)
    {
        var reply = await AskAsync(HttpMethod.Post, "/v1/pair", new { code = "000000", name = "x" }, change: r => r.Headers.TryAddWithoutValidation("Accept-Language", languages));
        Assert.Contains(expected, reply.Body.GetProperty("error").GetString());
        var page = await PageAsync(languages);
        Assert.Contains($"lang=\"{(languages.Length > 8 ? "zh-Hant" : languages)}\"", page);
        Assert.Contains("href=\"https://github.com/HouV001/ok-manager\"", page); // Whoever uses it over a network may see its source.
        // A PC without the app sends the phone to where it comes from.
        Assert.Contains($"href=\"{(File.Exists(PhoneApp.FilePath) ? "/ok-mobile.apk" : "https://github.com/HouV001/ok-mobile")}\"", page);
        Assert.Contains("href=\"/\"", page); // And to the page that needs no app.
        // What the page there speaks counts more than what the browser is set to.
        Assert.Contains("lang=\"zh-Hant\"", await PageAsync(languages, "/app?language=zh-Hant"));
    }

    [Fact]
    public async Task ThePhoneSavesTheAppUnderItsVersion()
    {
        using var response = await _http.GetAsync($"http://{_server.Host}/ok-mobile.apk", HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("OK-Mobile-v1.2.3.apk", response.Content.Headers.ContentDisposition?.FileName);
    }

    [Fact]
    public async Task ABrowserIsPairedWithoutEverShowingItsKey()
    {
        var before = await AskAsync(HttpMethod.Get, "/pc/who");
        Assert.True(before.Body.GetProperty("here").GetBoolean());
        Assert.False(before.Body.GetProperty("paired").GetBoolean());
        Assert.Equal(Loc.CurrentLanguage.ToCode(), before.Body.GetProperty("language").GetString());
        Assert.False(before.Body.TryGetProperty("name", out _)); // Nothing else is told about the PC yet.

        var (cookie, set, body) = await PairBrowserAsync();
        Assert.False(body.TryGetProperty("key", out _));
        foreach (var part in new[] { "httponly", "samesite=strict", "path=/", "max-age=" }) Assert.Contains(part, set, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("browser", _pairing.Find(cookie.Split('=')[1])!.Name);
        Assert.StartsWith($"ok-mobile-{_server.Host.Split(':')[1]}=", cookie); // Another program on this PC may do the same on its port.

        var who = await AskAsync(HttpMethod.Get, "/pc/who", change: From(null, cookie));
        Assert.True(who.Body.GetProperty("paired").GetBoolean());
        Assert.Equal(Environment.MachineName, who.Body.GetProperty("name").GetString());
        Assert.Equal("x.1", (await AskAsync(HttpMethod.Get, "/v1/state?after=", change: From(null, cookie))).Body.GetProperty("rev").GetString());
        Assert.True((await AskAsync(HttpMethod.Post, "/v1/command", new { cmd = "stopQueue" }, change: From(OwnOrigin, cookie))).Body.GetProperty("ok").GetBoolean());
        Assert.Equal("stopQueue", Assert.Single(_backend.Commands).Cmd);

        Assert.True((await AskAsync(HttpMethod.Post, "/v1/leave", new { }, change: From(OwnOrigin, cookie))).Body.GetProperty("ok").GetBoolean());
        Assert.Equal("browser", _backend.Left!.Name);
        Assert.True((await AskAsync(HttpMethod.Get, "/v1/state?after=", change: From(null, cookie))).Body.GetProperty("forgotten").GetBoolean());
        Assert.False((await AskAsync(HttpMethod.Get, "/pc/who", change: From(null, cookie))).Body.GetProperty("paired").GetBoolean());
    }

    [Fact]
    public async Task ABrowsersKeyIsOnlyTakenFromThePageOfThisPc()
    {
        var (cookie, _, _) = await PairBrowserAsync();
        // Another site, another program on this very PC, a file, and names that only look alike.
        foreach (var origin in new[] { "https://example.com", "http://127.0.0.1", "http://127.0.0.1:1", "null", $"https://{_server.Host}", $"{OwnOrigin}.example.com" })
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => AskAsync(HttpMethod.Post, "/v1/command", new { cmd = "stopQueue" }, change: From(origin, cookie)));
            await Assert.ThrowsAsync<HttpRequestException>(() => AskAsync(HttpMethod.Post, "/v1/pair", new { code = _pairing.NewCode(), name = "x" }, change: From(origin, null)));
        }
        Assert.Equal(401, (await AskAsync(HttpMethod.Post, "/v1/command", new { cmd = "stopQueue" }, change: From(null, cookie))).Status);
        Assert.Empty(_backend.Commands);
    }

    [Fact]
    public async Task OnlyTheFilesOfThePageAreServed()
    {
        using var first = await _http.GetAsync($"{OwnOrigin}/");
        Assert.Equal("<title>the page</title>", await first.Content.ReadAsStringAsync());
        Assert.Equal("DENY", Assert.Single(first.Headers.GetValues("X-Frame-Options")));
        using var again = new HttpRequestMessage(HttpMethod.Get, $"{OwnOrigin}/");
        again.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var unchanged = await _http.SendAsync(again);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        using var script = await _http.GetAsync($"{OwnOrigin}/src/app.js");
        Assert.Equal("text/javascript", script.Content.Headers.ContentType!.MediaType);

        // Written out by hand: HttpClient would tidy these up.
        foreach (var path in new[] { "/notes.txt", "/secret.js", "/../secret.js", "/src/../../secret.js", "/%2e%2e/secret.js", "/..%2fsecret.js", "/..\\secret.js", "/src", "/src/", "/web/index.html", "/favicon.ico", "//secret.js" })
        {
            using var line = new TcpClient();
            await line.ConnectAsync(IPAddress.Loopback, int.Parse(_server.Host.Split(':')[1]));
            var stream = line.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: {_server.Host}\r\nConnection: close\r\n\r\n"));
            var answer = await new StreamReader(stream).ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.StartsWith("HTTP/1.1 4", answer);
            Assert.DoesNotContain("secret", answer);
        }
    }

    [Fact]
    public async Task WithoutThePageThereIsStillTheApp()
    {
        var empty = Directory.CreateDirectory(Path.Combine(_files, "empty")).FullName;
        await using var server = await PhoneServer.StartAsync(IPAddress.Loopback, 0, _backend, _pairing, _ => true, files: empty);
        var page = await _http.GetStringAsync($"http://{server.Host}/");
        Assert.Contains("OK-Mobile", page);
        Assert.DoesNotContain("href=\"/\"", page);
    }

    private async Task<string> PageAsync(string languages, string path = "/app")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://{_server.Host}{path}");
        request.Headers.TryAddWithoutValidation("Accept-Language", languages);
        using var response = await _http.SendAsync(request);
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public void TheVersionOfThePhoneAppIsReadFromTheAppItself()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ok-mobile-{Guid.NewGuid():N}.apk");
        Assert.Null(PhoneApp.VersionOf(path));
        try
        {
            using (var app = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
            using (var text = new StreamWriter(app.CreateEntry("assets/web/version.txt").Open())) text.Write("0.5.0\n");
            Assert.Equal("0.5.0", PhoneApp.VersionOf(path));
            File.WriteAllText(path, "not an app");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            Assert.Null(PhoneApp.VersionOf(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task APhoneRemovedWhileItWaitsIsTold()
    {
        var key = await PairAsync();
        var waiting = AskAsync(HttpMethod.Get, "/v1/state?after=x.1", key: key);
        await Task.Delay(100);
        _pairing.Remove(_backend.Paired!.Id);
        _backend.Next.SetResult(new PhoneState("x.2", "{}"));
        Assert.Equal(401, (await waiting).Status);
    }

    [Fact]
    public async Task WebPagesAndOtherNetworksGetNoAnswer()
    {
        var key = await PairAsync();
        await Assert.ThrowsAsync<HttpRequestException>(() => AskAsync(HttpMethod.Get, "/v1/state", key: key, change: r => r.Headers.Add("Origin", "https://example.com")));
        await Assert.ThrowsAsync<HttpRequestException>(() => AskAsync(HttpMethod.Get, "/v1/state", key: key, change: r => r.Headers.Host = "example.com"));
        // By default only Tailscale's addresses are answered, and this test comes from 127.0.0.1.
        await using var strict = await StartAsync(null);
        await Assert.ThrowsAsync<HttpRequestException>(() => AskAsync(HttpMethod.Get, "/", server: strict));
    }

    [Fact]
    public async Task StrangeRequestsAreRefused()
    {
        var key = await PairAsync();
        Assert.Equal(404, (await AskAsync(HttpMethod.Get, "/v1/other", key: key)).Status);
        Assert.Equal(404, (await AskAsync(HttpMethod.Get, "/v1/command", key: key)).Status);
        Assert.Equal(413, (await AskAsync(HttpMethod.Post, "/v1/command", new { cmd = new string('x', 70_000) }, key)).Status);
        foreach (var bad in new[] { "", "nonsense", "[]", "{}", """{"cmd":5}""", """{"cmd":"runProject","on":"yes"}""" })
            Assert.False((await AskAsync(HttpMethod.Post, "/v1/command", bad, key)).Body.GetProperty("ok").GetBoolean());
        Assert.False((await AskAsync(HttpMethod.Post, "/v1/pair", "[]")).Body.GetProperty("ok").GetBoolean());
        Assert.Empty(_backend.Commands);
    }

    [Fact]
    public async Task ATakenPortIsToldApart()
    {
        var port = int.Parse(_server.Host.Split(':')[1]);
        var taken = await Assert.ThrowsAsync<IOException>(() => PhoneServer.StartAsync(IPAddress.Loopback, port, _backend, _pairing));
        Assert.IsType<Microsoft.AspNetCore.Connections.AddressInUseException>(taken.InnerException);
    }

    [Fact]
    public async Task AWaitingPhoneDoesNotHoldUpTheEnd()
    {
        var key = await PairAsync();
        var waiting = AskAsync(HttpMethod.Get, "/v1/state?after=x.1", key: key);
        await Task.Delay(100);
        await _server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4));
        await Assert.ThrowsAnyAsync<Exception>(() => waiting);
    }
}
