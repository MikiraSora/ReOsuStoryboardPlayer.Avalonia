using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using ReOsuStoryboardPlayer.Avalonia.Services.Audio;
using ReOsuStoryboardPlayer.Avalonia.Utils.MethodExtensions;

namespace ReOsuStoryboardPlayer.Avalonia.Browser.ServiceImplement.Audio;

public partial class BrowserAudioPlayer : ObservableObject, IAudioPlayer
{
    private readonly string id;
    private readonly ILogger<BrowserAudioPlayer> logger;
    private readonly DispatcherTimer clockTimer;
    private double sampledTime;

    [ObservableProperty]
    private TimeSpan duration;

    [ObservableProperty]
    private bool isAvaliable;

    [ObservableProperty]
    private bool isPlaying;

    [ObservableProperty]
    private TimeSpan leadIn;

    public BrowserAudioPlayer(ILogger<BrowserAudioPlayer> logger)
    {
        this.logger = logger;
        id = Guid.NewGuid().ToString("N");
        logger.LogInformationEx($"BrowserAudioPlayer() id:{id}");
        WebAudioInterop.CreatePlayer(id);
        if (RuntimeFeature.IsMultithreadingSupported)
        {
            // The compositor runs in a worker without the page's WebAudioInterop.
            // Keep sampling on the UI dispatcher even when the transport is hidden.
            clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1d / 60) };
            clockTimer.Tick += (_, _) => SampleClock();
        }
        WeakReferenceMessenger.Default.Register<WebAudioInterop.BrowserAudioPlayerPlaybackEndEvent>(this,
            OnBrowserAudioPlayerPlaybackEnd);
    }

    public float Volume
    {
        get => WebAudioInterop.GetVolume(id);
        set
        {
            WebAudioInterop.SetVolume(id, value);
            OnPropertyChanged();
        }
    }

    public TimeSpan CurrentTime => TimeSpan.FromSeconds(clockTimer == null
        ? WebAudioInterop.GetCurrentTime(id)
        : Volatile.Read(ref sampledTime)) - LeadIn;

    private void SampleClock() => Volatile.Write(ref sampledTime, WebAudioInterop.GetCurrentTime(id));

    private void SetPlaybackState(bool playing)
    {
        if (clockTimer != null)
        {
            clockTimer.IsEnabled = playing;
            SampleClock();
        }
        IsPlaying = playing;
    }

    public void Play()
    {
        if (!IsAvaliable)
            return;
        if (IsPlaying)
            return;
        WebAudioInterop.Play(id);
        SetPlaybackState(true);
        logger.LogInformationEx($"called by id:{id}");
    }

    public void Pause()
    {
        if (!IsAvaliable)
            return;
        if (!IsPlaying)
            return;
        WebAudioInterop.Pause(id);
        SetPlaybackState(false);
        logger.LogInformationEx($"called by id:{id}");
    }

    public void Stop()
    {
        if (!IsAvaliable)
            return;
        WebAudioInterop.Stop(id);
        SetPlaybackState(false);
        logger.LogInformationEx($"called by id:{id}");
    }

    public void Seek(TimeSpan timeSpan, bool pause)
    {
        if (!IsAvaliable)
            return;
        var actualSeekTime = timeSpan;
        logger.LogInformationEx($"called by id:{id}, actualSeekTime:{actualSeekTime}, pause:{pause}");
        WebAudioInterop.JumpToTime(id, actualSeekTime.TotalSeconds, pause);
        SetPlaybackState(!pause);
    }

    public void Dispose()
    {
        clockTimer?.Stop();
        WebAudioInterop.Dispose(id);
        logger.LogInformationEx($"called by id:{id}");
    }

    private void OnBrowserAudioPlayerPlaybackEnd(object recipient,
        WebAudioInterop.BrowserAudioPlayerPlaybackEndEvent message)
    {
        if (message.BrowserAudioPlayerId != id)
            return;

        Stop();
        logger.LogInformationEx($"called by id:{id}");
    }

    public async Task LoadFromAudioFileBytes(byte[] audioData, double prependLeadInSeconds = 0)
    {
        var base64 = Convert.ToBase64String(audioData);
        logger.LogDebugEx($"audioData size: {audioData.Length}");
        await WebAudioInterop.LoadFromBase64(id, base64, prependLeadInSeconds);
        logger.LogInformationEx("LoadFromBase64() done");
        LeadIn = TimeSpan.FromSeconds(prependLeadInSeconds);
        Duration = TimeSpan.FromSeconds(GetDuration()) - LeadIn;
        logger.LogInformationEx($"Duration: {Duration}");
        logger.LogInformationEx($"called by id:{id}");

        IsAvaliable = true;
    }

    private double GetDuration()
    {
        return WebAudioInterop.GetDuration(id);
    }
}
