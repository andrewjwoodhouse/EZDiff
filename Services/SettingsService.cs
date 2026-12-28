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

    private readonly object _syncLock = new();
    private readonly string _settingsFilePath;
    private AppSettings _current = new();
    private long _version;

    public static SettingsService Instance { get; } = new();

    public event EventHandler<AppSettings>? SettingsChanged;

    private SettingsService()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string appFolder = Path.Combine(localAppData, "EZDiff");
        _settingsFilePath = Path.Combine(appFolder, "settings.json");
        Load();
    }

    public AppSettings Current
    {
        get
        {
            lock (_syncLock)
            {
                return _current.Clone();
            }
        }
    }

    public long Version
    {
        get
        {
            lock (_syncLock)
            {
                return _version;
            }
        }
    }

    public void Load()
    {
        lock (_syncLock)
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
    }

    public void Update(Action<AppSettings> mutate)
    {
        AppSettings snapshot;
        lock (_syncLock)
        {
            mutate(_current);
            _current.ContextLines = Math.Clamp(_current.ContextLines, 0, 20);
            _current.EditorFontSize = Math.Clamp(_current.EditorFontSize, 10.0, 22.0);
            _current.BinaryBytesPerRow = _current.BinaryBytesPerRow == 8 ? 8 : 16;
            _version++;
            SaveUnsafe();
            snapshot = _current.Clone();
        }

        SettingsChanged?.Invoke(this, snapshot);
    }

    public void Save()
    {
        lock (_syncLock)
        {
            SaveUnsafe();
        }
    }

    private void SaveUnsafe()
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
