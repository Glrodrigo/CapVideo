using System.Text.Json;

namespace CapVideo.Services;

/// <summary>
/// Guarda a pasta de destino escolhida em %LOCALAPPDATA%\CapVideo\settings.json,
/// para que a escolha sobreviva entre execuções.
/// </summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _settingsFile;
    private readonly Lock _lock = new();
    private UserSettings _settings;

    public SettingsService(IConfiguration config, ILogger<SettingsService> logger)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CapVideo");
        _settingsFile = Path.Combine(dir, "settings.json");

        var defaultFolder = config["CapVideo:DefaultOutputFolder"] is { Length: > 0 } configured
            ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "cap_files");

        _settings = new UserSettings { OutputFolder = defaultFolder };
        try
        {
            if (File.Exists(_settingsFile)
                && JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(_settingsFile)) is { OutputFolder.Length: > 0 } saved)
            {
                _settings = saved;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Não foi possível ler {File}; usando a pasta padrão.", _settingsFile);
        }
    }

    public string OutputFolder
    {
        get { lock (_lock) return _settings.OutputFolder; }
    }

    /// <summary>Retorna a pasta de destino, criando-a se ainda não existir.</summary>
    public string EnsureOutputFolder()
    {
        var folder = OutputFolder;
        Directory.CreateDirectory(folder);
        return folder;
    }

    public void SetOutputFolder(string path)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(full);
        lock (_lock)
        {
            _settings = _settings with { OutputFolder = full };
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsFile)!);
            File.WriteAllText(_settingsFile, JsonSerializer.Serialize(_settings, JsonOptions));
        }
    }

    private sealed record UserSettings
    {
        public required string OutputFolder { get; init; }
    }
}
