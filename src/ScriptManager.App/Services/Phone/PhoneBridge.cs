using ScriptManager.Core.Models;

namespace ScriptManager.App.Services.Phone;

/// <summary>
/// Stands between the phones' requests, which come on any thread, and the app, which lives on the UI thread. While a
/// phone waits for news, the whole state is read again and again and published when it differs, so no part of the app has
/// to remember to tell the phones about a change.
/// </summary>
/// <param name="readState">Reads the current state on the UI thread and returns it as JSON, without a clock in it.</param>
/// <param name="execute">Carries a command out on the UI thread.</param>
/// <param name="paired">Told about a new phone.</param>
/// <param name="left">Told about a phone that is gone.</param>
public sealed class PhoneBridge(
    Func<CancellationToken, Task<string>> readState,
    Func<PhoneCommand, CancellationToken, Task<PhoneReply>> execute,
    Action<PairedPhone> paired,
    Action<PairedPhone> left,
    TimeSpan? lookEvery = null) : IPhoneBackend
{
    private readonly TimeSpan _lookEvery = lookEvery ?? TimeSpan.FromMilliseconds(300);
    private readonly Lock _gate = new();

    // Another start of the app must not continue the numbers a phone has seen from this one.
    private readonly string _epoch = Guid.NewGuid().ToString("N")[..8];
    private PhoneState _last = new(string.Empty, string.Empty);
    private int _count;

    public async Task<PhoneState?> WaitForStateAsync(string? after, TimeSpan patience, CancellationToken cancellationToken)
    {
        var waiting = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var state = Publish(await readState(cancellationToken).ConfigureAwait(false));
            if (state.Rev != after) return state;

            var left = patience - waiting.Elapsed;
            if (left <= TimeSpan.Zero) return null;
            await Task.Delay(left < _lookEvery ? left : _lookEvery, cancellationToken).ConfigureAwait(false);
        }
    }

    private PhoneState Publish(string json)
    {
        lock (_gate) return json == _last.Json ? _last : _last = new($"{_epoch}.{++_count}", json);
    }

    public async Task<PhoneReply> ExecuteAsync(PhoneCommand command, CancellationToken cancellationToken)
    {
        var reply = await execute(command, cancellationToken).ConfigureAwait(false);
        if (!reply.Ok || command.Cmd!.StartsWith("get", StringComparison.Ordinal)) return reply;
        return reply with { Rev = Publish(await readState(cancellationToken).ConfigureAwait(false)).Rev };
    }

    public void PhonePaired(PairedPhone phone) => paired(phone);

    public void PhoneLeft(PairedPhone phone) => left(phone);
}
