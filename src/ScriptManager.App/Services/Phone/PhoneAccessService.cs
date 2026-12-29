using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services.Phone;

namespace ScriptManager.App.Services.Phone;

public enum PhoneAccessStatus
{
    Off,

    /// <summary>Switched on, but Tailscale is not installed, not signed in or not connected.</summary>
    NoTailscale,
    Listening,

    /// <summary>Another program uses the port. Tried again until it is free.</summary>
    PortInUse,
    Failed
}

/// <summary>
/// Keeps the server running while phone access is on, on the PC's current Tailscale address: that comes and goes with
/// Tailscale and changes when the user signs in to another account.
/// </summary>
/// <param name="feed">Collects only while phone access is on.</param>
/// <param name="findAddress">Where to listen; this PC's Tailscale address unless a test says otherwise.</param>
public sealed class PhoneAccessService(PhoneAccessSettings settings, IPhoneBackend backend, PhonePairing pairing, PhoneFeed feed,
    Func<IPAddress?>? findAddress = null) : IAsyncDisposable
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private PhoneServer? _server;
    private bool _started;
    private bool _retrying;

    public PhoneAccessStatus Status { get; private set; }

    /// <summary>The address phones connect to, while listening.</summary>
    public IPAddress? Address { get; private set; }

    /// <summary>Why it <see cref="PhoneAccessStatus.Failed"/>.</summary>
    public string? Error { get; private set; }

    /// <summary>Raised on any thread after <see cref="Status"/> or <see cref="Address"/> changed.</summary>
    public event Action? Changed;

    public Task StartAsync()
    {
        _started = true;
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        return ApplyAsync();
    }

    // Several events arrive while a connection is being set up; asking again shortly after catches the last one.
    private async void OnNetworkChanged(object? sender, EventArgs e)
    {
        await ApplyAsync().ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        await ApplyAsync().ConfigureAwait(false);
    }

    /// <summary>Brings the server and what is collected for it in line with the switch and the current address.</summary>
    public async Task ApplyAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var on = _started && settings.Enabled;
            feed.IsOn = on;
            var wanted = on ? (findAddress ?? TailscaleNetwork.FindLocalAddress)() : null;
            if (_server is not null && Equals(wanted, Address)) return;

            await CloseAsync().ConfigureAwait(false);
            (Status, Error) = (on ? PhoneAccessStatus.NoTailscale : PhoneAccessStatus.Off, null);
            if (wanted is not null) await OpenAsync(wanted).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
        Changed?.Invoke();
    }

    private async Task OpenAsync(IPAddress address)
    {
        try
        {
            _server = await PhoneServer.StartAsync(address, settings.Port, backend, pairing).ConfigureAwait(false);
            (Address, Status) = (address, PhoneAccessStatus.Listening);
        }
        catch (IOException ex) when (ex.InnerException is AddressInUseException)
        {
            Status = PhoneAccessStatus.PortInUse;
            RetryLater();
        }
        catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException)
        {
            (Status, Error) = (PhoneAccessStatus.Failed, ex.Message);
        }
    }

    private async void RetryLater()
    {
        if (_retrying) return;
        _retrying = true;
        await Task.Delay(RetryAfter).ConfigureAwait(false);
        _retrying = false;
        await ApplyAsync().ConfigureAwait(false);
    }

    private async Task CloseAsync()
    {
        Address = null;
        if (_server is null) return;
        await _server.DisposeAsync().ConfigureAwait(false);
        _server = null;
    }

    public async ValueTask DisposeAsync()
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        _started = false;
        await ApplyAsync().ConfigureAwait(false);
    }
}
