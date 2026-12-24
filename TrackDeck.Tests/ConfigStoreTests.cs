using TrackDeck.Core;
using Xunit;

namespace TrackDeck.Tests;

public sealed class ConfigStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"TrackDeckTests_{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void LoadMissingConfig_CreatesDefaultFile()
    {
        string path = Path.Combine(_tempDir, "config.json");
        var (cfg, warning) = ConfigStore.Load(path);

        Assert.Null(warning);
        Assert.True(File.Exists(path));
        Assert.Equal(TrackDeckConfig.CurrentVersion, cfg.Version);
        Assert.Equal(7, cfg.Zones.Count);
        Assert.Empty(cfg.Shapes);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsRectArrayAndActions()
    {
        string path = Path.Combine(_tempDir, "config.json");
        var original = TrackDeckConfig.CreateDefault();
        original.Activation.EdgesAlwaysOn = true;
        original.Activation.IdleTimeoutSec = 25;
        original.Overlay.ShowOnFourFingerTap = false;
        original.Overlay.LiquidGlassUi = true;
        ConfigStore.SaveAtomic(path, original);

        string raw = File.ReadAllText(path);
        Assert.Contains("[", raw);
        Assert.Contains("0.88", raw);

        var (loaded, warning) = ConfigStore.Load(path);
        Assert.Null(warning);
        Assert.True(loaded.Activation.EdgesAlwaysOn);
        Assert.Equal(25, loaded.Activation.IdleTimeoutSec);
        Assert.False(loaded.Overlay.ShowOnFourFingerTap);
        Assert.True(loaded.Overlay.LiquidGlassUi);
        Assert.Equal(original.Zones.Count, loaded.Zones.Count);
        Assert.Equal(0.88, loaded.Zones[1].Rect.X, precision: 4);
        Assert.Equal(0.12, loaded.Zones[1].Rect.Width, precision: 4);
    }

    [Fact]
    public void CorruptConfig_RestoresDefaultsAndKeepsBackup()
    {
        string path = Path.Combine(_tempDir, "config.json");
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(path, "{ broken json !!!");

        var (cfg, warning) = ConfigStore.Load(path);
        Assert.NotNull(warning);
        Assert.Equal(7, cfg.Zones.Count);
        Assert.Empty(cfg.Shapes);

        var backups = Directory.GetFiles(_tempDir, "config.json.corrupt-*.bak");
        Assert.Single(backups);
        Assert.Equal("{ broken json !!!", File.ReadAllText(backups[0]));
    }
}
