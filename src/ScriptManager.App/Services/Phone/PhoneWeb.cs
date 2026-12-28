using System.Collections.Frozen;

namespace ScriptManager.App.Services.Phone;

/// <summary>
/// The page for browsers. It comes from OK-Mobile, a project of its own that also has an Android app with the same page, and is
/// put beside the program when it is built. Only the files that are there at the start are served, each under its own name,
/// so no request can lead anywhere else.
/// </summary>
internal sealed class PhoneWeb
{
    /// <summary>Where the app can be downloaded, and how both are used.</summary>
    public const string Site = "https://github.com/HouV001/ok-mobile";

    public static string Folder { get; } = Path.Combine(AppContext.BaseDirectory, "phone");

    private static readonly FrozenDictionary<string, string> Types = new Dictionary<string, string>
    {
        [".html"] = "text/html; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".webmanifest"] = "application/manifest+json",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".webp"] = "image/webp"
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <param name="Tag">Changes with the file, so that a browser only loads again what is new.</param>
    public sealed record Page(string Path, string Type, string Tag);

    private readonly FrozenDictionary<string, Page> _pages;

    public PhoneWeb(string folder)
    {
        var pages = new Dictionary<string, Page>(StringComparer.Ordinal);
        if (Directory.Exists(folder))
        {
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                if (Types.TryGetValue(file.Extension, out var type))
                    pages["/" + Path.GetRelativePath(folder, file.FullName).Replace('\\', '/')] =
                        new Page(file.FullName, type, $"\"{file.Length:x}-{file.LastWriteTimeUtc.Ticks:x}\"");
            }
        }
        if (pages.TryGetValue("/index.html", out var first)) pages["/"] = first;
        _pages = pages.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>False in a copy that was built without the page.</summary>
    public bool IsThere => _pages.ContainsKey("/");

    /// <summary>The same for the files that came with this copy.</summary>
    public static bool Came { get; } = File.Exists(Path.Combine(Folder, "index.html"));

    public Page? Find(string? path) => path is null ? null : _pages.GetValueOrDefault(path);
}
