namespace ScriptManager.Core.Models;

/// <summary>Phones that may see and control this PC. Kept in the local, git-ignored state.json.</summary>
public sealed class PhoneAccessSettings
{
    public const int DefaultPort = 5181;

    public bool Enabled { get; set; }
    public int Port { get; set; } = DefaultPort;

    /// <summary>Replaced as a whole on every change, so saving never reads it half-changed.</summary>
    public List<PairedPhone> Phones { get; set; } = [];
}

public sealed class PairedPhone
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;

    /// <summary>The phone's own id, by which it is recognised when it pairs again. Empty for one paired by an older version.</summary>
    public string Device { get; set; } = string.Empty;

    /// <summary>SHA-256 of the phone's key. The key itself is only on the phone.</summary>
    public string KeyHash { get; set; } = string.Empty;
    public DateTimeOffset AddedAt { get; set; }
}
