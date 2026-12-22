using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuickWheel.Core;

public sealed record ConfigLoadResult(AppConfig Config, bool CreatedDefault, bool WasSanitized, string? Warning);

public static class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static ConfigLoadResult Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                var fresh = AppConfig.CreateDefault();
                Save(path, fresh);
                return new ConfigLoadResult(fresh, true, false, null);
            }

            var json = File.ReadAllText(path);
            var raw = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? AppConfig.CreateDefault();
            var clean = raw.Sanitize();
            var startupModeWasMissing = string.IsNullOrWhiteSpace(raw.StartupMode);
            var changed = raw.Hotkey != clean.Hotkey ||
                          raw.HoldThresholdMs != clean.HoldThresholdMs ||
                          raw.DeadZoneDip != clean.DeadZoneDip ||
                          raw.WheelRadiusDip != clean.WheelRadiusDip ||
                          raw.SchemaVersion > clean.SchemaVersion ||
                          raw.SchemaVersion < 1 ||
                          !string.Equals(raw.WheelMode ?? string.Empty, clean.WheelMode, StringComparison.Ordinal) ||
                          (!startupModeWasMissing &&
                           (!string.Equals(raw.StartupMode, clean.StartupMode, StringComparison.Ordinal) ||
                            raw.AutoStart != clean.AutoStart)) ||
                          !WheelShortcuts.ListsEqual(raw.ShortcutWheelItems, clean.ShortcutWheelItems);
            return new ConfigLoadResult(clean, false, changed,
                changed ? "配置文件中有超出范围或不受支持的值，已自动回退到安全范围。" : null);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new ConfigLoadResult(AppConfig.CreateDefault(), false, false,
                $"读取配置失败，本次使用默认设置：{ex.Message}");
        }
    }

    public static void Save(string path, AppConfig config)
    {
        var errors = config.Validate();
        if (errors.Count > 0)
            throw new ArgumentException(string.Join(" ", errors), nameof(config));

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(config, JsonOptions);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch
            {
                // A leftover temp file is harmless; the original config remains intact.
            }
        }
    }
}
