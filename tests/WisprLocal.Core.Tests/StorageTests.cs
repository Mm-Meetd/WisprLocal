using WisprLocal.Core.Storage;
using WisprLocal.Shared.Models;

namespace WisprLocal.Core.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly string _tempDir;

    public StorageTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"WisprLocalTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task HistoryStore_AddSearchAndDelete_Works()
    {
        var dbPath = Path.Combine(_tempDir, "history.db");
        var store = new HistoryStore(dbPath);
        await store.InitializeAsync();

        var first = await store.AddAsync("um hello world", "Hello world", "notepad", 1200);
        await store.AddAsync("uh testing search", "Testing search", "code", 950);

        var all = await store.GetRecentAsync();
        Assert.Equal(2, all.Count);
        Assert.Equal("Testing search", all[0].CleanedText);

        var filtered = await store.GetRecentAsync("Hello");
        Assert.Single(filtered);
        Assert.Equal(first.Id, filtered[0].Id);

        await store.DeleteAsync(first.Id);
        var remaining = await store.GetRecentAsync();
        Assert.Single(remaining);
        Assert.Equal("Testing search", remaining[0].CleanedText);
    }

    [Fact]
    public void SettingsStore_SaveAndLoad_RoundTrips()
    {
        var settingsPath = Path.Combine(_tempDir, "settings.json");
        var store = new SettingsStore(settingsPath);

        var expected = new AppSettings
        {
            Hotkey = "Right Alt",
            ModelFileName = "ggml-small.en-q5_1.bin",
            AutoPaste = false,
            RestoreClipboard = false,
            EnableLanSync = true,
            LanSyncPort = 9000
        };

        store.Save(expected);
        var loaded = store.Load();

        Assert.Equal(expected.Hotkey, loaded.Hotkey);
        Assert.Equal(expected.ModelFileName, loaded.ModelFileName);
        Assert.Equal(expected.AutoPaste, loaded.AutoPaste);
        Assert.Equal(expected.RestoreClipboard, loaded.RestoreClipboard);
        Assert.Equal(expected.EnableLanSync, loaded.EnableLanSync);
        Assert.Equal(expected.LanSyncPort, loaded.LanSyncPort);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { /* best-effort */ }
        }
    }
}
