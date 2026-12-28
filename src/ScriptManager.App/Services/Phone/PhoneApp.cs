using System.IO.Compression;

namespace ScriptManager.App.Services.Phone;

/// <summary>The phone app this PC offers for download.</summary>
public static class PhoneApp
{
    private const string VersionEntry = "assets/web/version.txt"; // Written by android/app/build.gradle.kts of ok-mobile.

    private static readonly Lock Gate = new();
    private static (DateTime WrittenAt, string? Version) _known;

    /// <summary>Where anybody can download it and read how to use it.</summary>
    public const string Site = "https://github.com/HouV001/ok-mobile";

    public static string FilePath { get; } = Path.Combine(AppContext.BaseDirectory, "phone", "ok-mobile.apk");

    /// <summary>Its version, such as 0.5.0; null when there is no app here, or one that does not say.</summary>
    public static string? Version => VersionOf(FilePath);

    public static string? VersionOf(string path)
    {
        var writtenAt = File.GetLastWriteTimeUtc(path); // Long ago for a file that is not there.
        lock (Gate)
        {
            // Asked several times a second.
            if (_known.WrittenAt != writtenAt) _known = (writtenAt, Read(path));
            return _known.Version;
        }
    }

    private static string? Read(string path)
    {
        try
        {
            using var app = ZipFile.OpenRead(path);
            if (app.GetEntry(VersionEntry) is not { } entry) return null;
            using var reader = new StreamReader(entry.Open());
            return reader.ReadToEnd().Trim() is { Length: > 0 and <= 20 } version ? version : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
