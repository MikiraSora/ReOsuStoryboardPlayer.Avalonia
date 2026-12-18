using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using ReOsuStoryboardPlayer.Avalonia.ViewModels.Pages.Play;

namespace ReOsuStoryboardPlayer.Avalonia.Views.Pages.Play;

public partial class PlayPageView : PageViewBase
{
    // Keep control updates independent of the compositor, including uncapped playback.
    private readonly DispatcherTimer transportTimer = new() { Interval = TimeSpan.FromSeconds(1d / 30) };
    private PlayPageViewModel activePlayer;

    public PlayPageView()
    {
        InitializeComponent();
        transportTimer.Tick += (_, _) => activePlayer?.RefreshPlaybackTime();
        ControlPanel.PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty)
                UpdateTransport();
        };
        Loaded += (_, _) => UpdateFrameSource();
        Unloaded += (_, _) => UpdateFrameSource();
        PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty)
                UpdateFrameSource();
        };
        DataContextChanged += (_, _) => UpdateFrameSource();
    }

    private void OnTimelinePressed(object sender, PointerPressedEventArgs e)
    {
        if (sender is not Border { Bounds.Width: > 0 } timeline || activePlayer == null)
            return;

        activePlayer.SeekToProgress(e.GetPosition(timeline).X / timeline.Bounds.Width);
        e.Handled = true;
    }

    private void UpdateFrameSource()
    {
        var model = IsLoaded && IsVisible ? DataContext as PlayPageViewModel : null;
        if (activePlayer == model)
            return;

        if (activePlayer != null)
            activePlayer.PlaybackChanged -= OnPlaybackChanged;

        activePlayer = model;
        transportTimer.Stop();
        if (model == null)
        {
            Player.Suspend();
            return;
        }

        model.PlaybackChanged += OnPlaybackChanged;
        RefreshFrame();
    }

    private void OnPlaybackChanged()
    {
        if (Dispatcher.CheckAccess())
            RefreshFrame();
        else
            Dispatcher.Post(RefreshFrame);
    }

    private void RefreshFrame()
    {
        if (activePlayer == null)
            return;

        Player.RefreshFrame();
        UpdateTransport();
    }

    private void UpdateTransport()
    {
        var visible = activePlayer != null && ControlPanel.IsVisible;
        transportTimer.IsEnabled = visible && activePlayer.AudioPlayer?.IsPlaying == true;
        if (visible)
            activePlayer.RefreshPlaybackTime();
    }
}
