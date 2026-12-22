using System;
using System.IO;

namespace QuickWheel.Services;

internal static class AppPaths
{
    public static string DataDirectory { get; } = ResolveDataDirectory();
    public static string ConfigPath => Path.Combine(DataDirectory, "config.json");
    public static string LogDirectory => Path.Combine(DataDirectory, "logs");
    public static string LogPath => Path.Combine(LogDirectory, "quickwheel.log");

    private static string ResolveDataDirectory()
    {
        var overrideDir = Environment.GetEnvironmentVariable("QUICKWHEEL_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(overrideDir))
            return Path.GetFullPath(overrideDir);

        var primary = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "QuickWheel");
        if (CanUseDirectory(primary))
            return primary;

        var secondary = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "QuickWheel");
        if (CanUseDirectory(secondary))
            return secondary;

        // Last resort for locked-down profiles or test sandboxes: keep data beside the app.
        var fallback = Path.Combine(AppContext.BaseDirectory, "data");
        CanUseDirectory(fallback);
        return fallback;
    }

    private static bool CanUseDirectory(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, ".write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
