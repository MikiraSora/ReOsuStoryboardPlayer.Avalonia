using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.OpenGL.Egl;
using Avalonia.Rendering.Composition;
using Avalonia.Skia;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Audio;
using ReOsuStoryboardPlayer.Avalonia.Services.Render;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Core.Kernel;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.UI.Controls;

public partial class StoryboardPlayer : UserControl
{
    public static readonly DirectProperty<StoryboardPlayer, StoryboardInstance> StoryboardInstanceProperty =
        AvaloniaProperty.RegisterDirect<StoryboardPlayer, StoryboardInstance>(nameof(StoryboardInstance),
            o => o.storyboardInstance,
            (o, v) =>
            {
                o.storyboardInstance = v;
                o.RefreshFrame();
            });

    public static readonly DirectProperty<StoryboardPlayer, IAudioPlayer> AudioPlayerProperty =
        AvaloniaProperty.RegisterDirect<StoryboardPlayer, IAudioPlayer>(nameof(AudioPlayer), o => o.audioPlayer,
            (o, v) =>
            {
                o.audioPlayer = v;
                o.RefreshFrame();
            });

    public static readonly DirectProperty<StoryboardPlayer, StoryboardPlayerSetting> PlayerSettingProperty =
        AvaloniaProperty.RegisterDirect<StoryboardPlayer, StoryboardPlayerSetting>(nameof(PlayerSetting),
            o => o.storyboardPlayerSetting,
            (o, v) =>
            {
                if (o.storyboardPlayerSetting is not null)
                    o.storyboardPlayerSetting.PropertyChanged -= o.StoryboardPlayerSettingOnPropertyChanged;
                o.storyboardPlayerSetting = v;
                if (o.storyboardPlayerSetting is not null && o.IsAttachedToVisualTree())
                    o.storyboardPlayerSetting.PropertyChanged += o.StoryboardPlayerSettingOnPropertyChanged;
                o.RefreshFrame();
            });

    private CompositionCustomVisual visual;
    private PlaybackStatistics statistics;
    private Window window;
    private IAudioPlayer audioPlayer;
    private StoryboardInstance storyboardInstance;
    private StoryboardPlayerSetting storyboardPlayerSetting = new();

    public StoryboardPlayer()
    {
        InitializeComponent();
        PropertyChanged += OnVisibilityChanged;
    }

    public StoryboardInstance StoryboardInstance
    {
        get => GetValue(StoryboardInstanceProperty);
        set => SetValue(StoryboardInstanceProperty, value);
    }

    public StoryboardPlayerSetting PlayerSetting
    {
        get => GetValue(PlayerSettingProperty);
        set => SetValue(PlayerSettingProperty, value);
    }

    public IAudioPlayer AudioPlayer
    {
        get => GetValue(AudioPlayerProperty);
        set => SetValue(AudioPlayerProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (ElementComposition.GetElementVisual(this)?.Compositor is { } compositor)
        {
            var pacing = (Application.Current as App)?.RootServiceProvider?.GetService<IPlaybackFramePacing>();
            visual = compositor.CreateCustomVisual(new StoryboardVisual(compositor, pacing, ReportPerformance));
            visual.Size = new Vector(Bounds.Width, Bounds.Height);
            ElementComposition.SetElementChildVisual(FrameHost, visual);
            window = TopLevel.GetTopLevel(this) as Window;
            if (window != null)
            {
                window.PropertyChanged += OnVisibilityChanged;
                window.Screens.Changed += OnSurfaceChanged;
                window.ScalingChanged += OnSurfaceChanged;
            }
            RefreshFrame();
        }
        if (storyboardPlayerSetting is not null)
            storyboardPlayerSetting.PropertyChanged += StoryboardPlayerSettingOnPropertyChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (window != null)
        {
            window.PropertyChanged -= OnVisibilityChanged;
            window.Screens.Changed -= OnSurfaceChanged;
            window.ScalingChanged -= OnSurfaceChanged;
        }
        window = null;
        if (storyboardPlayerSetting is not null)
            storyboardPlayerSetting.PropertyChanged -= StoryboardPlayerSettingOnPropertyChanged;
        visual?.SendHandlerMessage(StoryboardVisual.Detach);
        ElementComposition.SetElementChildVisual(FrameHost, null);
        visual = null;
        statistics = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnVisibilityChanged(object sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == IsVisibleProperty)
            RefreshFrame();
    }

    private void OnSurfaceChanged(object sender, EventArgs e)
    {
        // Win32 can reset the render timer or replace the EGL surface on a DPI change.
        visual?.SendHandlerMessage(StoryboardVisual.SurfaceChanged);
    }

    private void StoryboardPlayerSettingOnPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerSetting.AntiAliasing):
            case nameof(PlayerSetting.FilterQuality):
            case nameof(PlayerSetting.SyncToDisplay):
            case nameof(PlayerSetting.PlaybackFrameRateLimit):
            case nameof(PlayerSetting.ShowPerformanceOverlay):
            case nameof(PlayerSetting.WideScreenOption):
                RefreshFrame();
                break;
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (visual != null)
        {
            visual.Size = new Vector(e.NewSize.Width, e.NewSize.Height);
            // A resize can replace the window's EGL surface and reset its swap interval.
            visual.SendHandlerMessage(StoryboardVisual.SurfaceChanged);
        }
    }

    internal void Suspend() => visual?.SendHandlerMessage(StoryboardVisual.Suspend);

    internal void RefreshFrame()
    {
        if (visual == null)
            return;

        if (!IsVisible || window is { IsVisible: false } or { WindowState: WindowState.Minimized })
        {
            Suspend();
            return;
        }

        var wide = (storyboardPlayerSetting?.WideScreenOption ?? WideScreenOption.Auto) switch
        {
            WideScreenOption.Auto => storyboardInstance?.Info.IsWidescreenStoryboard ?? false,
            WideScreenOption.ForceWideScreen => true,
            _ => false
        };
        var showPerformance = storyboardPlayerSetting?.ShowPerformanceOverlay == true && storyboardInstance != null;
        PerformanceOverlay.IsVisible = showPerformance;
        statistics = showPerformance && audioPlayer?.IsPlaying == true
            ? new PlaybackStatistics((Application.Current as App)?.RootServiceProvider?.GetService<IGraphicsService>()?.GetStatus())
            : null;
        if (showPerformance)
            PerformanceText.Text = statistics == null ? "FPS  ·  Paused" : "FPS  --    Avg frame  -- ms";

        visual.SendHandlerMessage(new Playback(storyboardInstance?.Updater, storyboardInstance?.Resource, audioPlayer, wide,
            storyboardPlayerSetting?.FilterQuality ?? StoryboardFilterQuality.Low,
            storyboardPlayerSetting?.AntiAliasing ?? false,
            storyboardPlayerSetting?.EffectivePlaybackFrameRateLimit, statistics));
    }

    private void ReportPerformance(PlaybackStatistics source, string text)
    {
        Dispatcher.Post(() =>
        {
            if (statistics == source)
                PerformanceText.Text = text;
        });
    }

    private sealed record Playback(StoryboardUpdater Updater, StoryboardResource Resource, IAudioPlayer Audio,
        bool Wide, StoryboardFilterQuality Quality, bool Antialias, int? FrameRateLimit, PlaybackStatistics Statistics);

    private sealed class StoryboardVisual(Compositor compositor, IPlaybackFramePacing pacing,
        Action<PlaybackStatistics, string> reportPerformance) : CompositionCustomVisualHandler
    {
        public static readonly object Detach = new();
        public static readonly object Suspend = new();
        public static readonly object SurfaceChanged = new();
        private StoryboardSpriteRenderer renderer;
        private StoryboardFrame frame = new();
        private StoryboardUpdateWorker worker;
        private TimeSpan lastFrame;
        private Playback state;
        private PlaybackFrameLimiter frameLimiter;
        private bool pacingActive;
        private bool pacingDirty;

        public override void OnMessage(object message)
        {
            if (message == SurfaceChanged)
            {
                pacingDirty = true;
                return;
            }
            worker?.Dispose();
            worker = null;
            lastFrame = default;
            if (message == Detach || message == Suspend)
            {
                state = null;
                RestorePacing();
                if (message == Suspend)
                    return;
                renderer?.Dispose();
                return;
            }
            state = (Playback)message;
            if (state.Updater == null)
                RestorePacing();
            pacingDirty = true;
            frameLimiter = state.FrameRateLimit is > 0 ? new PlaybackFrameLimiter(state.FrameRateLimit.Value) : null;
            Invalidate();
        }

        public override void OnAnimationFrameUpdate()
        {
            if (state?.Updater == null)
                return;

            if (frameLimiter == null || frameLimiter.IsDue(CompositionNow) || state.Audio?.IsPlaying != true)
                Invalidate();
            else
                RegisterForNextAnimationFrameUpdate();
        }

        public override void OnRender(ImmediateDrawingContext drawingContext)
        {
            if (state?.Updater == null ||
                drawingContext.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature leaseFeature)
                return;

            using var lease = leaseFeature.Lease();
            // The actual Skia backend may differ from the first choice on startup.
            if (renderer == null)
            {
                var backend = lease.SkSurface?.Context?.Backend;
                using var platform = OperatingSystem.IsWindows() && backend == GRBackend.OpenGL
                    ? lease.TryLeasePlatformGraphicsApi() : null;
                renderer = new StoryboardSpriteRenderer(backend: backend, isAngle: platform?.Context is EglContext);
            }
            var playing = state.Audio?.IsPlaying == true;
            if (pacingDirty || (pacingActive && !playing))
            {
                pacingDirty = false;
                if (playing && pacing != null)
                {
                    pacing.Apply(compositor, lease, state.FrameRateLimit);
                    pacingActive = true;
                }
                else
                    RestorePacing();
            }
            var canvas = lease.SkCanvas;
            canvas.Clear(SKColors.Black);
            DrawStoryboards(canvas, playing);
            if (playing)
                RegisterForNextAnimationFrameUpdate();
        }

        private void RestorePacing()
        {
            if (pacingActive)
                pacing.Restore();
            pacingActive = false;
        }

        private long UpdateStoryboard(bool measure, bool playing)
        {
            var position = (float)(state.Audio?.CurrentTime.TotalMilliseconds ?? 0);
            var pending = worker?.Pending == true;
            var ticks = pending ? worker.Finish(ref frame) : 0;
            if (!pending || !worker.CanDisplay(position, playing))
            {
                var start = measure ? Stopwatch.GetTimestamp() : 0;
                state.Updater.Update(position, frame);
                ticks = measure ? Stopwatch.GetTimestamp() - start : 0;
            }
#if DEBUG
            // The diagnostic overlay reads mutable Core command lists after drawing.
            if (measure)
                return ticks;
#endif
            if (OperatingSystem.IsWindows() && state.FrameRateLimit == 0 && playing &&
                StoryboardUpdateWorker.ShouldStart(frame.Count, CompositionNow - lastFrame) &&
                Environment.ProcessorCount >= 4)
            {
                worker ??= new StoryboardUpdateWorker(state.Updater);
                worker.Start(position, measure);
            }
            lastFrame = CompositionNow;
            return ticks;
        }

        private void DrawStoryboards(SKCanvas canvas, bool playing)
        {
            // A repaint of the controls may redraw the previous frame between storyboard updates.
            var advance = frameLimiter == null || frameLimiter.TryBeginFrame(CompositionNow);
            var stats = advance ? state.Statistics : null;
            var updateTicks = advance ? UpdateStoryboard(stats != null, playing) : 0;
            var updated = stats != null ? Stopwatch.GetTimestamp() : 0;

            renderer.DrawFrame(canvas, frame.Sprites, state.Resource,
                state.Quality, state.Antialias, state.Wide, (float)EffectiveSize.X, (float)EffectiveSize.Y);

            if (stats == null)
                return;

            var drawn = Stopwatch.GetTimestamp();
            if (stats.RecordFrame(CompositionNow, updateTicks, drawn - updated) is not { } sample)
                return;

            var text = $"FPS  {sample.Fps:F1}    Avg frame  {sample.FrameMs:F2} ms\n" +
                       $"Update  {sample.UpdateMs:F2} ms    Draw  {sample.DrawMs:F2} ms\n" +
                       $"Sprites  {renderer.SpritesDrawn}    Size  {EffectiveSize.X:F0} × {EffectiveSize.Y:F0}    {stats.BackendName(renderer.Backend)}";
#if DEBUG
            var objects = state.Updater.UpdatingStoryboardObjects;
            text += $"\nObjects  {objects.Count}    Commands  {objects.Sum(x => x.ExecutedCommands.Count)}";
#endif
            reportPerformance(stats, text);
        }
    }
}
