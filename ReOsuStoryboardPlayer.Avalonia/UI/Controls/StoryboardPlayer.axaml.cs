using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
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
            visual = compositor.CreateCustomVisual(new StoryboardVisual(compositor, pacing));
            visual.Size = new Vector(Bounds.Width, Bounds.Height);
            ElementComposition.SetElementChildVisual(this, visual);
            window = TopLevel.GetTopLevel(this) as Window;
            if (window != null)
            {
                window.PropertyChanged += OnVisibilityChanged;
                window.Screens.Changed += OnScreensChanged;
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
            window.Screens.Changed -= OnScreensChanged;
        }
        window = null;
        if (storyboardPlayerSetting is not null)
            storyboardPlayerSetting.PropertyChanged -= StoryboardPlayerSettingOnPropertyChanged;
        visual?.SendHandlerMessage(StoryboardVisual.Detach);
        ElementComposition.SetElementChildVisual(this, null);
        visual = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnVisibilityChanged(object sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == IsVisibleProperty)
            RefreshFrame();
    }

    private void OnScreensChanged(object sender, EventArgs e)
    {
        // Win32 resets its render timer when the display configuration changes.
        if (storyboardPlayerSetting?.EffectivePlaybackFrameRateLimit != null)
            RefreshFrame();
    }

    private void StoryboardPlayerSettingOnPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerSetting.AntiAliasing):
            case nameof(PlayerSetting.FilterQuality):
            case nameof(PlayerSetting.SyncToDisplay):
            case nameof(PlayerSetting.PlaybackFrameRateLimit):
            case nameof(PlayerSetting.WideScreenOption):
                RefreshFrame();
                break;
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (visual != null)
            visual.Size = new Vector(e.NewSize.Width, e.NewSize.Height);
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
        visual.SendHandlerMessage(new Playback(storyboardInstance?.Updater, storyboardInstance?.Resource, audioPlayer, wide,
            storyboardPlayerSetting?.FilterQuality ?? StoryboardFilterQuality.Low,
            storyboardPlayerSetting?.AntiAliasing ?? false,
            storyboardPlayerSetting?.EffectivePlaybackFrameRateLimit));
    }

    private sealed record Playback(StoryboardUpdater Updater, StoryboardResource Resource, IAudioPlayer Audio,
        bool Wide, StoryboardFilterQuality Quality, bool Antialias, int? FrameRateLimit);

    private sealed class StoryboardVisual(Compositor compositor, IPlaybackFramePacing pacing) : CompositionCustomVisualHandler
    {
        public static readonly object Detach = new();
        public static readonly object Suspend = new();
        private readonly StoryboardSpriteRenderer renderer = new();
        private readonly StoryboardFrame frame = new();
        private Playback state;
        private PlaybackFrameLimiter frameLimiter;
        private bool pacingActive;
        private bool pacingDirty;
#if DEBUG
        private readonly Stopwatch stopwatch = new();
        private TimeSpan? fpsStart;
        private int framesSinceStart;
        private string fps = "--";
#endif

        public override void OnMessage(object message)
        {
            if (message == Detach || message == Suspend)
            {
                state = null;
                RestorePacing();
                if (message == Suspend)
                    return;
                renderer.Dispose();
#if DEBUG
                textFont.Dispose();
                textPaint.Dispose();
                bgPaint.Dispose();
#endif
                return;
            }
            state = (Playback)message;
            if (state.Updater == null)
                RestorePacing();
            pacingDirty = true;
            frameLimiter = state.FrameRateLimit is > 0 ? new PlaybackFrameLimiter(state.FrameRateLimit.Value) : null;
#if DEBUG
            fpsStart = null;
            fps = "--";
#endif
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
            var playing = state.Audio?.IsPlaying == true;
            if (pacingDirty || (pacingActive && !playing))
            {
                pacingDirty = false;
                if (playing && pacing != null && state.FrameRateLimit is int limit)
                {
                    pacing.Apply(compositor, limit);
                    pacingActive = true;
                }
                else
                    RestorePacing();
            }
            var canvas = lease.SkCanvas;
            canvas.Clear(SKColors.Black);
            DrawStoryboards(canvas);
            if (playing)
                RegisterForNextAnimationFrameUpdate();
        }

        private void RestorePacing()
        {
            if (pacingActive)
                pacing.Restore();
            pacingActive = false;
        }

        private void UpdateStoryboard()
        {
            var curTime = (float) (state.Audio?.CurrentTime.TotalMilliseconds ?? 0);
            state.Updater.Update(curTime, frame);
        }

        private void DrawStoryboards(SKCanvas canvas)
        {
            var storyboardUpdater = state.Updater;

#if DEBUG
            stopwatch.Restart();
#endif
            // A repaint of the transport controls can also redraw this visual between frames.
            if (frameLimiter == null || frameLimiter.TryBeginFrame(CompositionNow))
            {
                UpdateStoryboard();
#if DEBUG
                RecordFrame(CompositionNow);
#endif
            }

#if DEBUG
            var storyboardUpdateCostTime = stopwatch.Elapsed.TotalMilliseconds;
            stopwatch.Restart();
#endif

            renderer.DrawFrame(canvas, frame.Sprites, state.Resource,
                state.Quality, state.Antialias, state.Wide, (float)EffectiveSize.X, (float)EffectiveSize.Y);

#if DEBUG
            var storyboardRenderCostTime = stopwatch.Elapsed.TotalMilliseconds;

            string[] lines =
            [
                $"Bounds: {EffectiveSize}",
                $"FPS/Update/Render: {fps}/{storyboardUpdateCostTime:F2}ms/{storyboardRenderCostTime:F2}ms",
                $"Rendering Objs: {storyboardUpdater.UpdatingStoryboardObjects.Count}",
                $"Executing Cmds: {storyboardUpdater.UpdatingStoryboardObjects.Sum(x => x.ExecutedCommands.Count)}"
            ];
            DrawTextOverlay(canvas, lines);
#endif
        }

#if DEBUG
        private void RecordFrame(TimeSpan now)
        {
            if (fpsStart is { } start)
            {
                framesSinceStart++;
                var elapsed = (now - start).TotalSeconds;
                if (elapsed < 0.5)
                    return;
                fps = (framesSinceStart / elapsed).ToString("F2");
            }
            framesSinceStart = 0;
            fpsStart = now;
        }

        private readonly SKFont textFont = new(
            SKTypeface.FromFamilyName("Consolas", SKFontStyleWeight.Normal, SKFontStyleWidth.Normal,
                SKFontStyleSlant.Upright)
            ?? SKTypeface.FromFamilyName("Courier New")
            ?? SKTypeface.Default,
            14);

        private readonly SKPaint textPaint = new()
        {
            IsAntialias = true,
            Color = SKColors.White,
            IsStroke = false
        };

        private readonly SKPaint bgPaint = new() {IsAntialias = true, Color = new SKColor(0, 0, 0, 160), IsStroke = false};

        public void DrawTextOverlay(
            SKCanvas canvas,
            params string[] lines)
        {
            if (canvas == null) throw new ArgumentNullException(nameof(canvas));

            // Font metrics 用来计算行高
            var fm = textFont.Metrics; // ascent is negative
            // 行高：ascent(-) + descent(+) + leading
            var lineHeight = MathF.Ceiling(MathF.Abs(fm.Ascent) + MathF.Abs(fm.Descent) + MathF.Abs(fm.Leading));

            // 计算最大宽度
            var maxWidth = 0f;
            foreach (var line in lines)
            {
                if (string.IsNullOrEmpty(line)) continue;
                var w = textFont.MeasureText(line, textPaint);
                if (w > maxWidth) maxWidth = w;
            }

            // 如果所有行都空（例如只是换行），用量度空格以确保最小可见宽度
            if (maxWidth == 0f)
                maxWidth = textFont.MeasureText(" ", textPaint);

            // 背景矩形（左上角）
            var x = 0f;
            var y = 0f;
            var padding = 6f;
            var cornerRadius = 6f;
            var bgLeft = x;
            var bgTop = y;
            var bgWidth = maxWidth + padding * 2f;
            var bgHeight = lineHeight * lines.Length + padding * 2f;

            // 绘制背景圆角矩形
            var rect = new SKRect(bgLeft, bgTop, bgLeft + bgWidth, bgTop + bgHeight);
            canvas.DrawRoundRect(rect, cornerRadius, cornerRadius, bgPaint);

            // 绘制每一行文字（基线计算）
            // 首行基线位置： padding + (|ascent|)  (因为 ascent 是负数，baseline 从 top + padding + |ascent|)
            var baselineStart = bgTop + padding + MathF.Abs(fm.Ascent);
            var curBaseline = baselineStart;

            foreach (var line in lines)
            {
                // 注意：MeasureText 对于空字符串返回 0，我们仍然需要绘制空白占位（可忽略）
                if (!string.IsNullOrEmpty(line))
                    canvas.DrawText(line, bgLeft + padding, curBaseline, SKTextAlign.Left, textFont, textPaint);
                curBaseline += lineHeight;
            }
        }
#endif
    }
}
