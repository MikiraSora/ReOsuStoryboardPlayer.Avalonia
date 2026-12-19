using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ReOsuStoryboardPlayer.Avalonia.Services.Persistences;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Audio;
using ReOsuStoryboardPlayer.Avalonia.Services.Render;
using ReOsuStoryboardPlayer.Avalonia.ViewModels.Pages.Home;
using ReOsuStoryboardPlayer.Avalonia.ViewModels.Pages.Play;
using Xunit;

namespace ReOsuStoryboardPlayer.Avalonia.Tests;

public sealed class PlayerSettingsTests
{
    [Fact]
    public async Task SettingsUseOneJsonObjectAndSurviveRestart()
    {
        using var directory = new TempDirectory();
        var file = Path.Combine(directory.Path, "setting.json");
        File.WriteAllText(file, """{"AntiAliasing":true}""");
        var storage = new FilePersistence(file);
        var settings = await storage.Load();
        Assert.Same(storage.Settings, settings);
        Assert.True(settings.AntiAliasing);
        Assert.Equal(GraphicsApi.Auto, settings.GraphicsApi);
        Assert.Equal(1f, settings.Volume);
        settings.Volume = .35f;
        settings.Muted = true;
        settings.GraphicsApi = GraphicsApi.Vulkan;
        settings.VulkanGpu = new("uuid", "Card 1");
        settings.AngleGpu = new("id", "Card 2");
        settings.SyncToDisplay = false;
        settings.PlaybackFrameRateLimit = 177;
        settings.ShowPerformanceOverlay = true;
        await storage.Save();

        using var json = JsonDocument.Parse(File.ReadAllText(file));
        Assert.Equal("Vulkan", json.RootElement.GetProperty("GraphicsApi").GetString());
        Assert.Equal(.35f, json.RootElement.GetProperty("Volume").GetSingle());
        Assert.Equal("uuid", json.RootElement.GetProperty("VulkanGpu").GetProperty("Id").GetString());
        var restored = new FilePersistence(file).Settings;
        Assert.Equal(JsonSerializer.Serialize(settings, StoryboardPlayerSetting.JsonTypeInfo),
            JsonSerializer.Serialize(restored, StoryboardPlayerSetting.JsonTypeInfo));
    }

    [Fact]
    public async Task LegacySettingsAreUnwrappedAndSavedAsOneObjectOnTheNextWrite()
    {
        using var directory = new TempDirectory();
        var file = Path.Combine(directory.Path, "setting.json");
        const string legacy = """
            {
              "Other.Settings": "{}",
              "ReOsuStoryboardPlayer.Avalonia.Models.StoryboardPlayerSetting": "{\"AntiAliasing\":true,\"AudioSampleRate\":44100,\"FilterQuality\":3,\"WideScreenOption\":2}"
            }
            """;
        File.WriteAllText(file, legacy);

        var storage = new FilePersistence(file);
        var settings = await storage.Load();
        Assert.Null(storage.LoadError);
        Assert.True(settings.AntiAliasing);
        Assert.Equal(44100, settings.AudioSampleRate);
        Assert.Equal(StoryboardFilterQuality.High, settings.FilterQuality);
        Assert.Equal(WideScreenOption.ForceWideScreen, settings.WideScreenOption);
        Assert.Equal(1f, settings.Volume);
        Assert.Equal(legacy, File.ReadAllText(file));

        settings.Volume = .4f;
        await storage.Save();
        using var json = JsonDocument.Parse(File.ReadAllText(file));
        Assert.Equal("High", json.RootElement.GetProperty("FilterQuality").GetString());
        Assert.False(json.RootElement.TryGetProperty(typeof(StoryboardPlayerSetting).FullName, out _));
        var restored = new FilePersistence(file).Settings;
        Assert.Equal(44100, restored.AudioSampleRate);
        Assert.Equal(.4f, restored.Volume);
        Assert.Empty(Directory.GetFiles(directory.Path, "*.bak"));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("""{"ReOsuStoryboardPlayer.Avalonia.Models.StoryboardPlayerSetting":"invalid"}""")]
    [InlineData("""{"ReOsuStoryboardPlayer.Avalonia.Models.StoryboardPlayerSetting":"\uD800"}""")]
    [InlineData("""{"ReOsuStoryboardPlayer.Avalonia.Models.StoryboardPlayerSetting":"null"}""")]
    [InlineData("""{"ReOsuStoryboardPlayer.Avalonia.Models.StoryboardPlayerSetting":null}""")]
    [InlineData("""{"ReOsuStoryboardPlayer.Avalonia.Models.StoryboardPlayerSetting":{}}""")]
    public async Task BrokenJsonUsesDefaultsAndKeepsTheOriginalWhenSaving(string original)
    {
        using var directory = new TempDirectory();
        var file = Path.Combine(directory.Path, "setting.json");
        File.WriteAllText(file, original);
        var storage = new FilePersistence(file);
        Assert.NotNull(storage.LoadError);
        Assert.Equal(GraphicsApi.Auto, storage.Settings.GraphicsApi);
        Assert.Equal(original, File.ReadAllText(file));
        await storage.Save();
        Assert.Equal(original, File.ReadAllText(Assert.Single(Directory.GetFiles(directory.Path, "*.bak"))));
        Assert.Null(new FilePersistence(file).LoadError);
    }

    [Fact]
    public void VolumeFollowsThePlayerAcrossMapsAndUnmuteRestoresThePreviousLevel()
    {
        var settings = new StoryboardPlayerSetting { Volume = .4f };
        var player = new PlayPageViewModel(null, null, null, null, null, null, null)
            { StoryboardPlayerSetting = settings, AudioPlayer = new Audio() };
        Assert.Equal(.4f, player.AudioPlayer.Volume);
        player.PlaybackVolume = .32f;
        player.VolumeMuteOrNotCommand.Execute(null);
        Assert.True(settings.Muted);
        Assert.Equal(.32f, settings.Volume);
        Assert.Equal(0, player.AudioPlayer.Volume);
        player.AudioPlayer = new Audio();
        Assert.Equal(0, player.AudioPlayer.Volume);
        player.VolumeMuteOrNotCommand.Execute(null);
        Assert.Equal(.32f, player.AudioPlayer.Volume);
        Assert.False(settings.Muted);
    }

    [Fact]
    public void GraphicsMenuListsAutomaticThenTheWindowsFallbackOrder()
    {
        var vm = new GraphicsSettingsViewModel(new StoryboardPlayerSetting(), new Graphics());
        var order = Desktop.WindowsGraphicsPolicy.Select(GraphicsApi.Auto, false, _ => true);

        Assert.Equal(order.Prepend(GraphicsApi.Auto), vm.Apis.Select(choice => choice.Api));
    }

    [Fact]
    public void RestartIsOnlyPendingForEffectiveGraphicsChanges()
    {
        var settings = new StoryboardPlayerSetting { GraphicsApi = GraphicsApi.Vulkan };
        var vm = new GraphicsSettingsViewModel(settings, new Graphics());
        var original = vm.Api;
        Assert.False(vm.RestartPending);
        vm.GpuIndex = 1;
        Assert.True(vm.RestartPending);
        vm.GpuIndex = 0;
        Assert.False(vm.RestartPending);
        vm.Api = vm.Apis.Single(x => x.Api == GraphicsApi.Angle);
        vm.GpuIndex = 1;
        Assert.True(vm.RestartPending);
        vm.Api = original;
        Assert.False(vm.RestartPending);
        Assert.Equal("gpu", settings.AngleGpu.Id);
    }

    [Fact]
    public void MissingGpuAndApiFallbackDoNotReplaceSavedPreferences()
    {
        var settings = new StoryboardPlayerSetting { GraphicsApi = GraphicsApi.Vulkan, VulkanGpu = new("gone", "Old GPU") };
        var vm = new GraphicsSettingsViewModel(settings, new Graphics());
        Assert.Equal("OpenGL", vm.ActiveApi);
        Assert.Equal("Vulkan failed", vm.ApiError);
        Assert.Equal("GPU missing", vm.GpuError);
        Assert.Equal("gone", vm.Gpus[vm.GpuIndex].Id);
        Assert.False(vm.RestartPending);
        vm.Api = vm.Apis.Single(x => x.Api == GraphicsApi.Angle);
        vm.GpuIndex = 1;
        Assert.Equal("gpu", settings.AngleGpu.Id);
        Assert.Equal("gone", settings.VulkanGpu.Id);
        Assert.True(vm.RestartPending);
        Assert.Equal("OpenGL", vm.ActiveApi);
        vm.Api = vm.Apis.Single(x => x.Api == GraphicsApi.Software);
        Assert.False(vm.CanSelectGpu);
        vm.Api = vm.Apis.Single(x => x.Api == GraphicsApi.Angle);
        Assert.Equal("gpu", vm.Gpus[vm.GpuIndex].Id);
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory().FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }

    private sealed class Graphics : IGraphicsService
    {
        public Task<GraphicsStatus> GetStatus() => Task.FromResult(new GraphicsStatus("OpenGL", "Current", "Vulkan failed", "GPU missing"));
        public Task<GraphicsDevices> GetDevices(GraphicsApi api) => Task.FromResult(new GraphicsDevices([new("gpu", "Current")]));
    }

    private sealed class Audio : IAudioPlayer
    {
        public TimeSpan CurrentTime => default;
        public float Volume { get; set; } = 1;
        public TimeSpan Duration => default;
        public TimeSpan LeadIn => default;
        public bool IsPlaying => false;
        public bool IsAvaliable => true;
        public void Play() { }
        public void Stop() { }
        public void Pause() { }
        public void Seek(TimeSpan time, bool pause) { }
        public void Dispose() { }
        public event PropertyChangedEventHandler PropertyChanged { add { } remove { } }
    }
}
