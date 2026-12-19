using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Audio;
using ReOsuStoryboardPlayer.Avalonia.Services.Dialog;
using ReOsuStoryboardPlayer.Avalonia.Services.Navigation;
using ReOsuStoryboardPlayer.Avalonia.Services.Render;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Avalonia.Services.Window;
using ReOsuStoryboardPlayer.Avalonia.Utils.MethodExtensions;
using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace ReOsuStoryboardPlayer.Avalonia.ViewModels.Pages.Play;

public partial class PlayPageViewModel : PageViewModelBase
{
    private readonly IAudioManager audioManager;
    private readonly IDialogManager dialogManager;
    private readonly ILogger<PlayPageViewModel> logger;
    private readonly IStoryboardLoadDialog storyboardLoadDialog;
    private readonly IWindowManager windowManager;
    private readonly IPageNavigationManager navigation;
    private readonly IRenderManager renderManager;
    private readonly string homeWindowTitle;

    [ObservableProperty]
    private IAudioPlayer audioPlayer;

    [ObservableProperty]
    private bool isControlPanelVisible = true;

    [ObservableProperty]
    private StoryboardInstance storyboardInstance;

    [ObservableProperty]
    private StoryboardPlayerSetting storyboardPlayerSetting;

    [ObservableProperty]
    private float storyboardPlayTime;

    public float PlaybackVolume
    {
        get => StoryboardPlayerSetting is { Muted: false } settings ? settings.Volume : 0;
        set
        {
            if (StoryboardPlayerSetting == null || value == PlaybackVolume)
                return;
            StoryboardPlayerSetting.Volume = value;
            StoryboardPlayerSetting.Muted = false;
            ApplyVolume();
        }
    }

    private void ApplyVolume()
    {
        if (AudioPlayer != null && StoryboardPlayerSetting != null)
            AudioPlayer.Volume = PlaybackVolume;
        OnPropertyChanged(nameof(PlaybackVolume));
    }

    partial void OnStoryboardPlayerSettingChanged(StoryboardPlayerSetting value) => ApplyVolume();

    public PlayPageViewModel(
        IDialogManager dialogManager,
        IStoryboardLoadDialog storyboardLoadDialog,
        ILogger<PlayPageViewModel> logger,
        IWindowManager windowManager,
        IAudioManager audioManager,
        IPageNavigationManager navigation,
        IRenderManager renderManager)
    {
        this.dialogManager = dialogManager;
        this.storyboardLoadDialog = storyboardLoadDialog;
        this.logger = logger;
        this.windowManager = windowManager;
        this.audioManager = audioManager;
        this.navigation = navigation;
        this.renderManager = renderManager;
        homeWindowTitle = windowManager?.MainWindowTitle;
    }

    internal event Action PlaybackChanged;

    public override string Title => "主页";

    [ObservableProperty]
    public partial TimeSpan CurrentAudioTime { get; private set; }

    // Both the clock and the progress bar use the same sample of the audio clock.
    internal void RefreshPlaybackTime() => CurrentAudioTime = AudioPlayer?.CurrentTime ?? TimeSpan.Zero;

    partial void OnStoryboardInstanceChanged(StoryboardInstance value)
    {
        UpdateTitle();
    }

    partial void OnAudioPlayerChanged(IAudioPlayer oldValue, IAudioPlayer newValue)
    {
        if (oldValue != null)
            oldValue.PropertyChanged -= OnAudioPlayerPropertyChanged;
        if (newValue != null)
            newValue.PropertyChanged += OnAudioPlayerPropertyChanged;
        ApplyVolume();
        PlaybackChanged?.Invoke();
    }

    private void OnAudioPlayerPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(IAudioPlayer.IsPlaying):
                UpdateTitle();
                PlaybackChanged?.Invoke();
                break;
        }
    }

    private void UpdateTitle()
    {
        windowManager.MainWindowTitle =
            $"{(AudioPlayer?.IsPlaying ?? false ? "Playing" : "Paused")} {StoryboardInstance?.StoryboardInfo.BeatmapSetId} {StoryboardInstance?.StoryboardInfo.Artist} - {StoryboardInstance?.StoryboardInfo.Title} [{StoryboardInstance?.StoryboardInfo.DifficultyName}]";
    }

    [RelayCommand(AllowConcurrentExecutions = false)]
    private async Task LoadStoryboardInstance(CancellationToken token = default)
    {
        try
        {
            var instance = await storyboardLoadDialog.OpenLoaderDialog();
            if (instance is null || token.IsCancellationRequested)
                return;

            logger.LogInformationEx($"user loaded storyboard instance: {instance}");
            Stop();

            var oldAudioPlayer = AudioPlayer;
            AudioPlayer = await audioManager.LoadAudio(instance);
            logger.LogInformationEx("Begin dispose old audio player.");
            oldAudioPlayer?.Dispose();

            var oldInstance = StoryboardInstance;
            StoryboardInstance = instance;
            logger.LogInformationEx("Begin dispose old storyboard instance.");
            oldInstance.Dispose();

            StoryboardPlayTime = -(float) AudioPlayer.LeadIn.TotalMilliseconds;
        }
        catch (Exception e)
        {
            var msg = e.Message;
            logger.LogErrorEx(e, $"open storyboard dialog exception: {e.Message}");
            await dialogManager.ShowMessageDialog(msg, DialogMessageType.Error);
        }
    }

    [RelayCommand]
    private void Play() => AudioPlayer.Play();

    [RelayCommand]
    private void Pause() => AudioPlayer.Pause();

    [RelayCommand]
    private void Stop() => AudioPlayer?.Stop();

    [RelayCommand]
    private async Task ReturnHome()
    {
        using var audio = AudioPlayer;
        using var storyboard = StoryboardInstance;
        Stop();
        AudioPlayer = null;
        StoryboardInstance = null;
        if (windowManager.IsFullScreen)
            CancelFullScreen();
        windowManager.MainWindowTitle = homeWindowTitle;
        await navigation.TryPopPage();

        // Let the compositor finish any frame still reading the audio clock or textures.
        await renderManager.InvokeInRenderAsync(_ => { });
    }

    [RelayCommand]
    private void CancelFullScreen()
    {
        windowManager.IsFullScreen = false;
    }

    [RelayCommand]
    private void ShowOrNotFullScreen()
    {
        windowManager.IsFullScreen = !windowManager.IsFullScreen;
    }

    [RelayCommand]
    private void ShowOrHideControlPanel(PointerEventArgs e)
    {
        IsControlPanelVisible = !IsControlPanelVisible;
        e.Handled = true;
    }

    [RelayCommand]
    private void PlayOrPause()
    {
        if (AudioPlayer is null)
            return;
        if (!AudioPlayer.IsAvaliable)
            return;

        if (AudioPlayer.IsPlaying)
            Pause();
        else
            Play();
    }

    [RelayCommand]
    private void VolumeMuteOrNot()
    {
        if (AudioPlayer is null)
            return;
        if (!AudioPlayer.IsAvaliable)
            return;

        if (StoryboardPlayerSetting == null)
            return;
        var wasAudible = PlaybackVolume > 0;
        if (StoryboardPlayerSetting.Volume == 0)
            StoryboardPlayerSetting.Volume = 1;
        StoryboardPlayerSetting.Muted = wasAudible;
        ApplyVolume();
    }

    [RelayCommand]
    private void JumpToTime(string millisecondsStr)
    {
        if (!int.TryParse(millisecondsStr, out var time))
            return;
        AudioPlayer?.Seek(TimeSpan.FromMilliseconds(time), true);
        PlaybackChanged?.Invoke();
    }

    internal void SeekToProgress(double fraction)
    {
        if (AudioPlayer is not { IsAvaliable: true } audio)
            return;

        var time = (audio.Duration + audio.LeadIn) * Math.Clamp(fraction, 0, 1) - audio.LeadIn;
        audio.Seek(time, true);
        PlaybackChanged?.Invoke();
    }
}
