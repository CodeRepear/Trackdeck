using System.Text.Json;

namespace TrackDeck.Core;

public static class ConfigStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string DefaultConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "TrackDeck",
        "config.json");

    /// <summary>
    /// Loads config from disk. Restores defaults (and keeps a timestamped backup) if corrupt or missing.
    /// </summary>
    public static (TrackDeckConfig Config, string? Warning) Load(string path)
    {
        if (!File.Exists(path))
        {
            var defaults = TrackDeckConfig.CreateDefault();
            SaveAtomic(path, defaults);
            return (defaults, null);
        }

        try
        {
            string json = File.ReadAllText(path);
            var cfg = JsonSerializer.Deserialize<TrackDeckConfig>(json, JsonOptions);
            if (cfg is null || cfg.Version <= 0 || cfg.Zones is null)
                throw new InvalidDataException("Invalid TrackDeck config schema.");

            cfg.Activation ??= new ActivationConfig();
            cfg.Shapes ??= [];
            cfg.ShapeRecognition ??= new ShapeRecognitionConfig();
            cfg.Overlay ??= new OverlayConfig();
            return (cfg, null);
        }
        catch (Exception ex)
        {
            string? backupPath = TryBackupCorruptFile(path);
            var defaults = TrackDeckConfig.CreateDefault();
            SaveAtomic(path, defaults);
            string warning = backupPath is not null
                ? $"Config was corrupt ({ex.Message}). Restored defaults and saved backup to {backupPath}."
                : $"Config was corrupt ({ex.Message}). Restored defaults.";
            return (defaults, warning);
        }
    }

    /// <summary>
    /// Writes config atomically via temp file + File.Replace/Move.
    /// </summary>
    public static void SaveAtomic(string path, TrackDeckConfig config)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tempPath = path + ".tmp";
        string json = JsonSerializer.Serialize(config, JsonOptions);

        using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(fs))
        {
            writer.Write(json);
            writer.Flush();
            fs.Flush(flushToDisk: true);
        }

        if (File.Exists(path))
            File.Replace(tempPath, path, destinationBackupFileName: path + ".bak");
        else
            File.Move(tempPath, path);
    }

    private static string? TryBackupCorruptFile(string path)
    {
        try
        {
            string backupPath = $"{path}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}.bak";
            File.Copy(path, backupPath, overwrite: true);
            return backupPath;
        }
        catch
        {
            return null;
        }
    }
}
