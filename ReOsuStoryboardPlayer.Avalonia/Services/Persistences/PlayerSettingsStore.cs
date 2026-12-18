using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Injectio.Attributes;
using ReOsuStoryboardPlayer.Avalonia.Models;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Persistences;

// Keep tracking settings when navigation replaces the home page with the player.
[RegisterSingleton]
public partial class PlayerSettingsStore(IPersistence persistence) : ObservableObject
{
    private readonly SemaphoreSlim writes = new(1);
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private StoryboardPlayerSetting current;
    private bool dirty;

    [ObservableProperty]
    public partial string Error { get; private set; }

    public async Task<StoryboardPlayerSetting> Load()
    {
        if (current != null)
            return current;
        current = await persistence.Load();
        Error = persistence.LoadError;
        current.PropertyChanged += (_, _) =>
        {
            dirty = true;
            timer.Stop();
            timer.Start();
        };
        timer.Tick += async (_, _) => await Flush();
        return current;
    }

    public async Task<bool> Flush(bool force = false)
    {
        timer.Stop();
        if (current == null || (!dirty && !force))
            return false;
        dirty = false;
        await writes.WaitAsync();
        try
        {
            await persistence.Save();
            Error = null;
            return true;
        }
        catch (Exception e)
        {
            dirty = true;
            Error = $"Could not save settings. {e.Message}";
            return false;
        }
        finally
        {
            writes.Release();
        }
    }
}
