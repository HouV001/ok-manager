using System.Security.Cryptography;
using System.Text;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services.Phone;

public enum PairingFailure
{
    None,

    /// <summary>No code is waiting: none was made, or it was used or has expired.</summary>
    NoCode,
    WrongCode,

    /// <summary>The last try was wrong, too; the code no longer works.</summary>
    TooManyTries
}

/// <param name="Key">For the phone to keep. It is not stored here and cannot be asked for again.</param>
public sealed record PairingResult(PairedPhone? Phone, string? Key, PairingFailure Failure = PairingFailure.None, int AttemptsLeft = 0);

/// <summary>
/// Hands out one-time pairing codes and checks the keys phones get for them. A code is shown on the PC, works once,
/// for a few minutes and a few attempts; the key it buys is long and random, so it cannot be guessed.
/// </summary>
public sealed class PhonePairing(PhoneAccessSettings settings, TimeProvider? clock = null)
{
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);
    public const int MaxAttempts = 5;
    private const int MaxNameLength = 40, MaxDeviceLength = 64;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private string? _code;
    private long _madeAt;
    private int _attemptsLeft;

    /// <summary>Replaces any earlier code.</summary>
    public string NewCode()
    {
        lock (_gate)
        {
            _code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6");
            _madeAt = _clock.GetTimestamp();
            _attemptsLeft = MaxAttempts;
            return _code;
        }
    }

    public void ForgetCode()
    {
        lock (_gate) _code = null;
    }

    /// <summary>The code to show and how long it still works; null when there is none.</summary>
    public (string Code, TimeSpan Left)? CurrentCode
    {
        get
        {
            lock (_gate) return _code is not null && Left() is var left && left > TimeSpan.Zero ? (_code, left) : null;
        }
    }

    // Counted by the monotonic clock: setting the PC's clock back must not revive a code.
    private TimeSpan Left() => CodeLifetime - _clock.GetElapsedTime(_madeAt);

    /// <param name="device">The phone's own id, if it has one: pairing again replaces its earlier entry and key.</param>
    public PairingResult Pair(string code, string name, string? device = null)
    {
        lock (_gate)
        {
            if (_code is null || Left() <= TimeSpan.Zero) return new(null, null, PairingFailure.NoCode);
            if (!SameText(code, _code))
            {
                if (--_attemptsLeft > 0) return new(null, null, PairingFailure.WrongCode, _attemptsLeft);
                _code = null;
                return new(null, null, PairingFailure.TooManyTries);
            }

            _code = null;
            var key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            var clean = new string(name.Where(c => !char.IsControl(c)).Take(MaxNameLength).ToArray()).Trim();
            var own = device is { Length: > 0 and <= MaxDeviceLength } ? device : string.Empty;
            var phone = new PairedPhone { Name = clean, Device = own, KeyHash = Hash(key), AddedAt = _clock.GetLocalNow() };
            settings.Phones = [.. settings.Phones.Where(p => own.Length == 0 || p.Device != own), phone];
            return new(phone, key);
        }
    }

    public PairedPhone? Find(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 128) return null;
        var hash = Hash(key);
        lock (_gate) return settings.Phones.FirstOrDefault(p => SameText(p.KeyHash, hash));
    }

    public bool Remove(string id)
    {
        lock (_gate)
        {
            var left = settings.Phones.Where(p => p.Id != id).ToList();
            if (left.Count == settings.Phones.Count) return false;
            settings.Phones = left;
            return true;
        }
    }

    private static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static bool SameText(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
