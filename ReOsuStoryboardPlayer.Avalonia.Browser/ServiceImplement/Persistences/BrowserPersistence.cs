using System;
using System.Threading.Tasks;
using Injectio.Attributes;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Persistences;
using ReOsuStoryboardPlayer.Avalonia.Services.Plaform;

namespace ReOsuStoryboardPlayer.Avalonia.Browser.ServiceImplement.Persistences;

[RegisterSingleton<IPersistence>]
public sealed class BrowserPersistence(IPlatform platform) : IPersistence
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
        // Deserialization can change the global Core setting even if a later field fails.
        if (!platform.SupportMultiThread)
            Setting.UpdateThreadCount = 1;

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
