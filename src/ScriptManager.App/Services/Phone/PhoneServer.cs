using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services.Phone;

namespace ScriptManager.App.Services.Phone;

/// <summary>What the server needs from the app.</summary>
public interface IPhoneBackend
{
    /// <summary>The current state, at once when it differs from <paramref name="after"/>; null when nothing changed in time.</summary>
    Task<PhoneState?> WaitForStateAsync(string? after, TimeSpan patience, CancellationToken cancellationToken);

    Task<PhoneReply> ExecuteAsync(PhoneCommand command, CancellationToken cancellationToken);

    void PhonePaired(PairedPhone phone);

    /// <summary>The user has removed this PC on the phone.</summary>
    void PhoneLeft(PairedPhone phone);
}

/// <summary>
/// Serves paired phones on one address: the PC's address in the user's Tailscale network, which also encrypts the traffic.
/// OK-Manager runs as administrator, so everything is refused unless it comes from an allowed address with the key of a
/// paired phone. A browser can be paired like a phone, but only the page from this very address may use it: no other web page
/// reaches this through the user's browser. That page and the one that offers the phone app tell nothing about the PC, and are
/// open to every device in that network.
/// </summary>
public sealed class PhoneServer : IAsyncDisposable
{
    private const int MaxRequestBytes = 64 * 1024; // A plan with many times and projects.

    private readonly WebApplication _app;
    private readonly IPhoneBackend _backend;
    private readonly PhonePairing _pairing;
    private readonly Func<IPAddress?, bool> _isAllowedPeer;
    private readonly TimeSpan _patience;
    private readonly string _files;
    private readonly PhoneWeb _web;

    private PhoneServer(IPAddress address, int port, IPhoneBackend backend, PhonePairing pairing,
        Func<IPAddress?, bool> isAllowedPeer, TimeSpan patience, string files)
    {
        _backend = backend;
        _pairing = pairing;
        _isAllowedPeer = isAllowedPeer;
        _patience = patience;
        _files = files;
        _web = new PhoneWeb(Path.Combine(files, "web"));

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = MaxRequestBytes;
            options.Limits.MaxConcurrentConnections = 128; // A browser takes six.
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            options.Listen(address, port);
        });
        _app = builder.Build();
        _app.Run(HandleAsync);
    }

    /// <param name="isAllowedPeer">Which addresses may connect; Tailscale's unless a test says otherwise.</param>
    /// <param name="patience">How long a request for the next state waits before it answers "nothing new".</param>
    /// <param name="files">Where the phone app and the page are; those that came with this copy unless a test says otherwise.</param>
    /// <exception cref="IOException">The address or port cannot be used.</exception>
    public static async Task<PhoneServer> StartAsync(IPAddress address, int port, IPhoneBackend backend, PhonePairing pairing,
        Func<IPAddress?, bool>? isAllowedPeer = null, TimeSpan? patience = null, string? files = null)
    {
        var server = new PhoneServer(address, port, backend, pairing, isAllowedPeer ?? TailscaleNetwork.Contains,
            patience ?? TimeSpan.FromSeconds(25), files ?? Path.Combine(AppContext.BaseDirectory, "phone"));
        try
        {
            await server._app.StartAsync().ConfigureAwait(false);
            server.Host = new Uri(server._app.Urls.First()).Authority;
            return server;
        }
        catch
        {
            await server.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Address and port as a phone writes them, with the real port when 0 was asked for.</summary>
    public string Host { get; private set; } = string.Empty;

    /// <summary>Where a browser has its key. Browsers do not keep the cookies of two ports apart, so the port is in its name.</summary>
    private string KeyCookie => $"ok-mobile-{new Uri($"http://{Host}").Port}";

    private async Task HandleAsync(HttpContext http)
    {
        var request = http.Request;
        // A page from elsewhere gives itself away by its Origin, or by reaching this address under a borrowed name.
        if (!_isAllowedPeer(http.Connection.RemoteIpAddress) || request.Host.Value != Host ||
            request.Headers.ContainsKey("Origin") && !IsOwnPage(request))
        {
            http.Abort();
            return;
        }

        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.XFrameOptions = "DENY"; // No other page may lay itself over this one.
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        try
        {
            switch (request.Method, request.Path.Value)
            {
                case ("GET", "/app"):
                case ("GET", "/") when !_web.IsThere:
                    http.Response.ContentType = "text/html; charset=utf-8";
                    await http.Response.WriteAsync(DownloadPage.For(request.Host.Host, LanguageOf(request), _web.IsThere), http.RequestAborted);
                    return;
                case ("GET", var path) when _web.Find(path) is { } page:
                    await SendPageAsync(http, page);
                    return;
                case ("GET", "/pc/who"):
                    await WhoAsync(http);
                    return;
                case ("GET", "/icon.png"):
                    await SendFileAsync(http, "icon.png", "image/png");
                    return;
                case ("GET", "/ok-mobile.apk"):
                    if (PhoneApp.VersionOf(Path.Combine(_files, "ok-mobile.apk")) is { } version)
                        http.Response.Headers.ContentDisposition = $"attachment; filename=\"OK-Mobile-v{Uri.EscapeDataString(version)}.apk\"";
                    await SendFileAsync(http, "ok-mobile.apk", "application/vnd.android.package-archive");
                    return;
                case ("POST", "/v1/pair"):
                    await PairAsync(http);
                    return;
                case (_, var path) when path?.StartsWith("/v1/", StringComparison.Ordinal) != true:
                    http.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
            }

            if (await FindPhoneAsync(http) is not { } phone) return;
            switch (request.Method, request.Path.Value)
            {
                case ("GET", "/v1/state"):
                    await StateAsync(http);
                    return;
                case ("POST", "/v1/leave"):
                    if (_pairing.Remove(phone.Id)) _backend.PhoneLeft(phone);
                    if (IsOwnPage(request)) http.Response.Cookies.Delete(KeyCookie, CookieFor(TimeSpan.Zero));
                    await WriteAsync(http, PhoneReply.Done);
                    return;
                case ("POST", "/v1/command"):
                    var command = await ReadAsync<PhoneCommand>(http);
                    await WriteAsync(http, command?.Cmd is null
                        ? PhoneReply.Refuse(Loc.Get("Phone_UnknownCommand"))
                        : await _backend.ExecuteAsync(command, http.RequestAborted));
                    return;
                default:
                    http.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
            }
        }
        catch (OperationCanceledException)
        {
            // The phone went away, or the server is stopping.
            if (!http.Response.HasStarted) http.Abort();
        }
        catch (BadHttpRequestException ex)
        {
            if (!http.Response.HasStarted) http.Response.StatusCode = ex.StatusCode;
        }
    }

    /// <summary>
    /// What the phone, or its browser, asks to be spoken to in. A phone that is not paired yet cannot have chosen the
    /// language of this PC.
    /// </summary>
    private static AppLanguage LanguageOf(HttpRequest request)
    {
        // The page knows better than the browser, which may be set to something else.
        if (AppLanguageHelper.TryParseLanguageCode(request.Query["language"].ToString(), out var chosen)) return chosen;
        foreach (var tag in request.Headers.AcceptLanguage.ToString().Split(',', 10))
        {
            if (AppLanguageHelper.TryParseLanguageCode(tag.Split(';')[0], out var language)) return language;
        }
        return Loc.CurrentLanguage;
    }

    /// <summary>Browsers name the page behind every request that could change something.</summary>
    private bool IsOwnPage(HttpRequest request) => request.Headers.Origin.ToString() == $"http://{Host}";

    /// <summary>The app sends its key along. A browser has it in a cookie, and brings that whatever page is behind the request.</summary>
    private string? KeyOf(HttpRequest request)
    {
        const string scheme = "Bearer ";
        var header = request.Headers.Authorization.ToString();
        if (header.StartsWith(scheme, StringComparison.Ordinal)) return header[scheme.Length..];
        return HttpMethods.IsGet(request.Method) || IsOwnPage(request) ? request.Cookies[KeyCookie] : null;
    }

    /// <summary>For the PC's own address only, and out of reach of every page, this one included.</summary>
    private static CookieOptions CookieFor(TimeSpan time) =>
        new() { HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = time };

    private void KeepKey(HttpContext http, string key) => http.Response.Cookies.Append(KeyCookie, key, CookieFor(TimeSpan.FromDays(365)));

    /// <summary>The first question of the page: whether this PC knows its browser. Until then it only learns which language to speak.</summary>
    private async Task WhoAsync(HttpContext http)
    {
        var known = http.Request.Cookies[KeyCookie] is { } key && _pairing.Find(key) is not null ? key : null;
        if (known is not null) KeepKey(http, known); // Used again, it lasts another year.
        await WriteAsync(http, new
        {
            ok = true, here = true, paired = known is not null, language = Loc.CurrentLanguage.ToCode(),
            name = known is null ? null : Environment.MachineName
        });
    }

    /// <summary>The phone that asks. Null, and answered already, when the key is missing or no longer known.</summary>
    private async Task<PairedPhone?> FindPhoneAsync(HttpContext http)
    {
        if (_pairing.Find(KeyOf(http.Request)) is { } phone) return phone;
        http.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await WriteAsync(http, PhoneReply.Refuse(Loc.Get("Phone_Forgotten", LanguageOf(http.Request))) with { Forgotten = true });
        return null;
    }

    private sealed record PairRequest(string? Code, string? Name, string? Phone);

    private async Task PairAsync(HttpContext http)
    {
        var request = await ReadAsync<PairRequest>(http);
        var result = _pairing.Pair(request?.Code ?? string.Empty, request?.Name ?? string.Empty, request?.Phone);
        if (result is not { Phone: { } phone, Key: { } key })
        {
            var language = LanguageOf(http.Request);
            await WriteAsync(http, PhoneReply.Refuse(result.Failure switch
            {
                PairingFailure.WrongCode => Loc.Format(language, "Phone_PairWrong", result.AttemptsLeft),
                PairingFailure.TooManyTries => Loc.Get("Phone_PairTooMany", language),
                _ => Loc.Get("Phone_PairNoCode", language)
            }));
            return;
        }

        _backend.PhonePaired(phone);
        if (IsOwnPage(http.Request))
        {
            KeepKey(http, key);
            await WriteAsync(http, new { ok = true, name = Environment.MachineName });
        }
        else await WriteAsync(http, new { ok = true, key, name = Environment.MachineName });
    }

    private async Task StateAsync(HttpContext http)
    {
        var after = http.Request.Query["after"].ToString();
        // Stopping the server must not wait for phones that are waiting for news.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, _app.Lifetime.ApplicationStopping);
        var state = await _backend.WaitForStateAsync(after, _patience, stop.Token);
        if (await FindPhoneAsync(http) is null) return; // Removed while it waited.
        var time = JsonSerializer.Serialize(DateTimeOffset.Now, PhoneJson.Options);
        http.Response.ContentType = "application/json; charset=utf-8";
        // The clock is added here: a state must not count as new just because time went by.
        await http.Response.WriteAsync(state is null
            ? $$"""{"ok":true,"time":{{time}},"rev":{{JsonSerializer.Serialize(after)}}}"""
            : $$"""{"ok":true,"time":{{time}},"rev":{{JsonSerializer.Serialize(state.Rev)}},"snapshot":{"time":{{time}},{{state.Json[1..]}}}""", stop.Token);
    }

    private static async Task SendPageAsync(HttpContext http, PhoneWeb.Page page)
    {
        http.Response.Headers.CacheControl = "no-cache"; // The browser may keep it, and asks each time whether it is still right.
        http.Response.Headers.ETag = page.Tag;
        if (http.Request.Headers.IfNoneMatch.ToString() == page.Tag) http.Response.StatusCode = StatusCodes.Status304NotModified;
        else await SendAsync(http, page.Path, page.Type);
    }

    private Task SendFileAsync(HttpContext http, string name, string type) => SendAsync(http, Path.Combine(_files, name), type);

    private static async Task SendAsync(HttpContext http, string path, string type)
    {
        if (!File.Exists(path))
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        http.Response.ContentType = type;
        await http.Response.SendFileAsync(path, http.RequestAborted);
    }

    private static async Task<T?> ReadAsync<T>(HttpContext http) where T : class
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(http.Request.Body, PhoneJson.Options, http.RequestAborted);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task WriteAsync(HttpContext http, object value)
    {
        http.Response.ContentType = "application/json; charset=utf-8";
        await JsonSerializer.SerializeAsync(http.Response.Body, value, value.GetType(), PhoneJson.Reply, http.RequestAborted);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await _app.StopAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        await _app.DisposeAsync().ConfigureAwait(false);
    }
}
