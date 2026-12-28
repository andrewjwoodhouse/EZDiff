// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

using System.Text.Json;
using EZDiff.Models;

namespace EZDiff.Services;

public sealed class SettingsService
{
    private const long MaxSettingsFileBytes = 64 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _settingsFilePath;
    private AppSettings _current = new();

    public static SettingsService Instance { get; } = new();

    public event EventHandler<AppSettings>? SettingsChanged;

    private SettingsService()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string appFolder = Path.Combine(localAppData, "EZDiff");
        _settingsFilePath = Path.Combine(appFolder, "settings.json");
        Load();
    }

    public AppSettings Current => _current;

    public void Load()
    {
        try
        {
            FileInfo info = new(_settingsFilePath);
            if (info.Exists && info.Length <= MaxSettingsFileBytes)
            {
                string json = File.ReadAllText(_settingsFilePath);
                AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.ContextLines = Math.Clamp(loaded.ContextLines, 0, 20);
                    loaded.EditorFontSize = Math.Clamp(loaded.EditorFontSize, 10.0, 22.0);
                    loaded.BinaryBytesPerRow = loaded.BinaryBytesPerRow == 8 ? 8 : 16;
                    _current = loaded;
                }
            }
        }
        catch
        {
            _current = new AppSettings();
        }
    }

    public void Update(Action<AppSettings> mutate)
    {
        mutate(_current);
        Save();
        SettingsChanged?.Invoke(this, _current);
    }

    public void Save()
    {
        try
        {
            string? directory = Path.GetDirectoryName(_settingsFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string json = JsonSerializer.Serialize(_current, JsonOptions);
            string tempPath = _settingsFilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _settingsFilePath, overwrite: true);
        }
        catch
        {
            // Keep in-memory settings active even if disk write is unavailable.
        }
    }
}
