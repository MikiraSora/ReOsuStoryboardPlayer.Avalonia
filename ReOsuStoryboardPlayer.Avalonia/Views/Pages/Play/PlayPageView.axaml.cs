using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using ReOsuStoryboardPlayer.Avalonia.ViewModels.Pages.Play;

namespace ReOsuStoryboardPlayer.Avalonia.Views.Pages.Play;

public partial class PlayPageView : PageViewBase
{
    private PlayPageViewModel activePlayer;
    private Action<TimeSpan> nextFrame;
    private bool framePending;
    private bool playing;

    public PlayPageView()
    {
        InitializeComponent();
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
            activePlayer.PropertyChanged -= OnPlaybackChanged;

        activePlayer = model;
        playing = false;
        framePending = false;
        nextFrame = null;
        if (model == null)
            return;

        // A queued frame may outlive the page or its previous Android activity.
        Action<TimeSpan> tick = null;
        tick = _ =>
        {
            if (nextFrame != tick)
                return;

            framePending = false;
            model.RefreshPlaybackTime();
        };
        nextFrame = tick;
        model.PropertyChanged += OnPlaybackChanged;
        model.RefreshPlaybackTime();
    }

    private void OnPlaybackChanged(object sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is not (nameof(PlayPageViewModel.CurrentAudioTime) or nameof(PlayPageViewModel.IsControlPanelVisible)))
            return;

        if (Dispatcher.CheckAccess())
            RefreshFrame();
        else
            Dispatcher.Post(RefreshFrame);
    }

    private void RefreshFrame()
    {
        if (activePlayer == null)
            return;

        // The compositor drives playback. The UI only needs ticks for visible transport controls.
        var isPlaying = activePlayer.AudioPlayer?.IsPlaying == true;
        if (!playing || !isPlaying)
            Player.RefreshFrame();
        playing = isPlaying;
        if (!framePending && playing && activePlayer.IsControlPanelVisible && TopLevel.GetTopLevel(this) is { } root)
        {
            framePending = true;
            root.RequestAnimationFrame(nextFrame);
        }
    }
}
