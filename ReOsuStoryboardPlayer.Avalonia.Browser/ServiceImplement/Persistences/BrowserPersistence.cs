using System;
using System.Threading.Tasks;
using Injectio.Attributes;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Persistences;

namespace ReOsuStoryboardPlayer.Avalonia.Browser.ServiceImplement.Persistences;

[RegisterSingleton<IPersistence>]
public sealed class BrowserPersistence : IPersistence
{
    private const string Key = "__browserPersistence";
    private Task<StoryboardPlayerSetting> settings;
    private string unreadableJson;

    public string LoadError { get; private set; }

    public Task<StoryboardPlayerSetting> Load() => settings ??= Read();

    private async Task<StoryboardPlayerSetting> Read()
    {
        StoryboardPlayerSetting result = null;
        string json = null;
        try
        {
            json = await LocalStorageInterop.Load(Key);
            if (!string.IsNullOrWhiteSpace(json))
                result = PlayerSettingsJson.Deserialize(json);
        }
        catch (Exception e)
        {
            unreadableJson = json;
            LoadError = $"Could not read browser settings. Using defaults. {e.Message}";
        }
#if !WASM_ENABLE_THREADS
        // Deserialization can change the global Core setting even if a later field fails.
        // A single-threaded runtime cannot schedule Core's parallel update loop.
        Setting.UpdateThreadCount = 1;
#endif
        return result ?? new();
    }

    public async Task Save()
    {
        var json = PlayerSettingsJson.Serialize(await Load());
        if (unreadableJson != null)
        {
            // Keep one recovery copy. If storage is full, leave the original untouched.
            await LocalStorageInterop.Save(Key + ".bak", unreadableJson);
            unreadableJson = null;
        }
        await LocalStorageInterop.Save(Key, json);
        LoadError = null;
    }
}
