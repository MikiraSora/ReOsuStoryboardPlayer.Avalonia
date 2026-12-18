using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using ReOsuStoryboardPlayer.Avalonia.Models;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Persistences;

// The desktop host reads this before Avalonia selects the backend. Playback and
// the settings page continue using that same instance.
public class FilePersistence : IPersistence
{
    private readonly string path;

    public StoryboardPlayerSetting Settings { get; }
    public string LoadError { get; private set; }

    public FilePersistence(string path)
    {
        this.path = path;
        try
        {
            if (File.Exists(path))
                Settings = JsonSerializer.Deserialize(File.ReadAllText(path), StoryboardPlayerSetting.JsonTypeInfo);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            LoadError = $"Could not read {Path.GetFileName(path)}. Using defaults. {e.Message}";
        }
        Settings ??= new();
    }

    public Task<StoryboardPlayerSetting> Load() => Task.FromResult(Settings);

    public Task Save()
    {
        var json = JsonSerializer.Serialize(Settings, StoryboardPlayerSetting.JsonTypeInfo);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, json);
            if (LoadError != null && File.Exists(path))
                File.Copy(path, path + "." + Guid.NewGuid().ToString("N") + ".bak");
            File.Move(temp, path, overwrite: true);
            LoadError = null;
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
        return Task.CompletedTask;
    }
}
