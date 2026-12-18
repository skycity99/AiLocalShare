using System.Text.Json;
using System.Text.Json.Serialization;
using AiLocalShare.Core.Models;

namespace AiLocalShare.Core.Storage;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _lock = new();

    public string DataDirectory { get; }
    public string SettingsFilePath { get; }
    public bool IsCustomDirectory { get; }

    public SettingsService(string? customDataDirectory = null)
    {
        IsCustomDirectory = !string.IsNullOrWhiteSpace(customDataDirectory);
        if (!string.IsNullOrWhiteSpace(customDataDirectory))
        {
            DataDirectory = customDataDirectory;
        }
        else
        {
            var portableFlag = Path.Combine(AppContext.BaseDirectory, "portable.flag");
            DataDirectory = File.Exists(portableFlag)
                ? Path.Combine(AppContext.BaseDirectory, "data")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AiLocalShare");
        }

        Directory.CreateDirectory(DataDirectory);
        SettingsFilePath = Path.Combine(DataDirectory, "settings.json");
    }

    public AppSettings Load()
    {
        lock (_lock)
        {
            if (!File.Exists(SettingsFilePath))
            {
                var defaults = new AppSettings();
                Directory.CreateDirectory(defaults.DefaultSaveDirectory);
                SaveInternal(defaults);
                return defaults;
            }

            try
            {
                var json = File.ReadAllText(SettingsFilePath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
                if (string.IsNullOrWhiteSpace(settings.DeviceId))
                    settings.DeviceId = Guid.NewGuid().ToString("N");
                if (string.IsNullOrWhiteSpace(settings.DisplayName))
                    settings.DisplayName = Environment.MachineName;
                if (string.IsNullOrWhiteSpace(settings.DefaultSaveDirectory))
                    settings.DefaultSaveDirectory = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        "Downloads",
                        "AiLocalShare");
                Directory.CreateDirectory(settings.DefaultSaveDirectory);
                return settings;
            }
            catch
            {
                var fallback = new AppSettings();
                Directory.CreateDirectory(fallback.DefaultSaveDirectory);
                return fallback;
            }
        }
    }

    public void Save(AppSettings settings)
    {
        lock (_lock)
        {
            SaveInternal(settings);
        }
    }

    private void SaveInternal(AppSettings settings)
    {
        Directory.CreateDirectory(DataDirectory);
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        var tempPath = SettingsFilePath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, SettingsFilePath, overwrite: true);
    }
}
