using System;
using System.Text.Json;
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

    public string LoadError { get; private set; }

    public Task<StoryboardPlayerSetting> Load() => settings ??= Read();

    private async Task<StoryboardPlayerSetting> Read()
    {
        StoryboardPlayerSetting result = null;
        try
        {
            var json = await LocalStorageInterop.Load(Key);
            if (!string.IsNullOrWhiteSpace(json))
                result = JsonSerializer.Deserialize(json, StoryboardPlayerSetting.JsonTypeInfo);
        }
        catch (Exception e)
        {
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
        var json = JsonSerializer.Serialize(await Load(), StoryboardPlayerSetting.JsonTypeInfo);
        await LocalStorageInterop.Save(Key, json);
        LoadError = null;
    }
}
