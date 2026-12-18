using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Render;

namespace ReOsuStoryboardPlayer.Avalonia.ViewModels.Pages.Home;

public sealed record ApiChoice(GraphicsApi Api, string Name)
{
    public override string ToString() => Name;
}

public sealed partial class GraphicsSettingsViewModel : ObservableObject
{
    private static readonly GraphicsAdapter Automatic = new("", "Automatic");
    private readonly StoryboardPlayerSetting settings;
    private readonly IGraphicsService graphics;
    private readonly GraphicsApi initialApi;
    private readonly string initialGpuId;
    private int request;

    public ApiChoice[] Apis { get; } =
    [
        new(GraphicsApi.Auto, "Automatic"),
        new(GraphicsApi.Vulkan, "Vulkan"),
        new(GraphicsApi.OpenGL, "OpenGL (WGL)"),
        new(GraphicsApi.Angle, "ANGLE (Direct3D 11)"),
        new(GraphicsApi.Software, "Software (CPU)")
    ];

    public GraphicsSettingsViewModel(StoryboardPlayerSetting settings, IGraphicsService graphics)
    {
        this.settings = settings;
        this.graphics = graphics;
        initialApi = settings.GraphicsApi;
        initialGpuId = Preferred?.Id;
        _ = ReadStatus();
        _ = RefreshDevices();
    }

    public ApiChoice Api
    {
        get => Apis.FirstOrDefault(a => a.Api == settings.GraphicsApi) ?? Apis[0];
        set
        {
            if (value == null || settings.GraphicsApi == value.Api)
                return;
            settings.GraphicsApi = value.Api;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RestartPending));
            _ = RefreshDevices();
        }
    }

    public bool RestartPending => initialApi != settings.GraphicsApi || initialGpuId != Preferred?.Id;

    private GraphicsAdapter Preferred => Api.Api switch
    {
        GraphicsApi.Vulkan => settings.VulkanGpu,
        GraphicsApi.Angle => settings.AngleGpu,
        _ => null
    };

    public int GpuIndex
    {
        get => Math.Max(0, Array.FindIndex(Gpus, item => item.Id == Preferred?.Id));
        set
        {
            if (!CanSelectGpu || value < 0 || value >= Gpus.Length || value == GpuIndex)
                return;
            var selected = value == 0 ? null : Gpus[value];
            if (Api.Api == GraphicsApi.Vulkan)
                settings.VulkanGpu = selected;
            else if (Api.Api == GraphicsApi.Angle)
                settings.AngleGpu = selected;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RestartPending));
        }
    }

    [ObservableProperty] public partial GraphicsAdapter[] Gpus { get; private set; } = [Automatic];
    [ObservableProperty] public partial bool CanSelectGpu { get; private set; }
    [ObservableProperty] public partial string GpuHint { get; private set; }
    [ObservableProperty] public partial string ApiError { get; private set; }
    [ObservableProperty] public partial string GpuError { get; private set; }
    [ObservableProperty] public partial string ActiveApi { get; private set; }
    [ObservableProperty] public partial string ActiveGpu { get; private set; }
    private string lastGpuError;
    private string deviceError;

    private async Task ReadStatus()
    {
        try
        {
            var status = await graphics.GetStatus();
            ActiveApi = status.Api;
            ActiveGpu = status.Gpu;
            ApiError = status.ApiError;
            lastGpuError = status.GpuError;
            UpdateGpuError();
        }
        catch (Exception e)
        {
            ApiError = e.Message;
        }
    }

    private void UpdateGpuError() =>
        GpuError = Api.Api == initialApi && lastGpuError != null ? lastGpuError :
            deviceError != ApiError ? deviceError : null;

    private async Task RefreshDevices()
    {
        var id = ++request;
        var api = Api.Api;
        CanSelectGpu = false;
        Gpus = [Automatic];
        OnPropertyChanged(nameof(GpuIndex));
        deviceError = null;
        UpdateGpuError();
        GpuHint = api switch
        {
            GraphicsApi.Auto => "Select Vulkan or ANGLE to choose a GPU.",
            GraphicsApi.OpenGL => "Windows and the OpenGL driver choose the GPU.",
            GraphicsApi.Software => "Software rendering uses the CPU.",
            _ => "Detecting GPUs…"
        };
        if (api is not (GraphicsApi.Vulkan or GraphicsApi.Angle))
            return;

        GraphicsDevices result;
        try
        {
            result = await graphics.GetDevices(api);
        }
        catch (Exception e)
        {
            result = new([], e.Message);
        }
        if (id != request)
            return;
        var items = new List<GraphicsAdapter> { Automatic };
        items.AddRange(result.Adapters);
        var missing = Preferred is { } saved && items.All(a => a.Id != saved.Id);
        if (missing)
            items.Add(Preferred with { Name = Preferred.Name + " (unavailable)" });
        Gpus = items.ToArray();
        OnPropertyChanged(nameof(GpuIndex));
        CanSelectGpu = items.Count > 1;
        GpuHint = null;
        deviceError = result.Error ?? (missing ? "The saved GPU is unavailable." : null);
        UpdateGpuError();
    }
}
