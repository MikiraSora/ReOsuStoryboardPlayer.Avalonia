using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Audio;
using ReOsuStoryboardPlayer.Avalonia.Services.Render;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Avalonia.UI.Controls;
using ReOsuStoryboardPlayer.Avalonia.Utils.SimpleFileSystem.Impl.AvaloniaStorageProvider;

namespace ReOsuStoryboardPlayer.Avalonia.Benchmarks;

// Exercise the same window, render timer and presentation path as playback. A
// fixed audio position gives both backends exactly the same sprites every frame.
internal static class WindowBenchmark
{
    public static int Run(string[] args, bool live)
    {
        if (args.Length == 0 || args.Length % 2 != 0 || args.Chunk(2).Any(pair =>
                !Directory.Exists(pair[0]) || !int.TryParse(pair[1], out var ms) || ms < 0))
        {
            Console.Error.WriteLine("Usage: Benchmarks (--window | --window-live) <beatmap directory> <position-ms> [...]");
            return 2;
        }

        return Desktop.Program.BuildAvaloniaApp().StartWithClassicDesktopLifetime([], lifetime =>
        {
            lifetime.Startup += (_, _) =>
            {
                var window = lifetime.MainWindow;
                window.ShowActivated = window.ShowInTaskbar = false;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Position = new PixelPoint(-16000, -16000);
                window.Width = 1904;
                window.Height = 984;
                Dispatcher.UIThread.Post(async () =>
                {
                    try
                    {
                        var app = (App)Application.Current;
                        var services = app.RootServiceProvider;
                        var status = await services.GetRequiredService<IGraphicsService>().GetStatus()
                            .WaitAsync(TimeSpan.FromSeconds(8));
                        var presentation = services.GetRequiredService<Desktop.VulkanPresentation>();
                        Console.WriteLine($"Backend={status.Api} GPU={status.Gpu} Direct={presentation.Direct} " +
                                          $"{status.ApiError} {status.GpuError}");
                        foreach (var pair in args.Chunk(2))
                            await Measure(app, window, pair[0], int.Parse(pair[1]), live);
                        lifetime.Shutdown(0);
                    }
                    catch (Exception e)
                    {
                        Console.Error.WriteLine(e);
                        lifetime.Shutdown(1);
                    }
                });
            };
        });
    }

    private static async Task Measure(App app, Window window, string path, int position, bool live)
    {
        var folder = await app.TopLevel.StorageProvider.TryGetFolderFromPathAsync(Path.GetFullPath(path));
        var dir = await AvaloniaStorageProviderFileSystemBuilder.LoadFromAvaloniaStorageFolder(folder);
        var renderManager = app.RootServiceProvider.GetRequiredService<IRenderManager>();
        var loadStart = Stopwatch.GetTimestamp();
        using var sb = await app.RootServiceProvider.GetRequiredService<StoryboardLoader>().LoadStoryboard(dir)
            ?? throw new InvalidOperationException("No storyboard loaded.");
        // MainView processes the queued texture uploads. Wait for it before replacing
        // the view so the entire warmup and measurement use the loaded textures.
        await renderManager.InvokeInRenderAsync(_ => { }).WaitAsync(TimeSpan.FromSeconds(30));
        var loadMs = Stopwatch.GetElapsedTime(loadStart).TotalMilliseconds;
        using var clock = new PlaybackClock(position);
        var player = new StoryboardPlayer
        {
            StoryboardInstance = sb, AudioPlayer = clock,
            PlayerSetting = new StoryboardPlayerSetting { SyncToDisplay = false, ShowPerformanceOverlay = true }
        };
        var home = window.Content;
        window.Content = player;
        try
        {
            await Task.Delay(1200);
            using var process = Process.GetCurrentProcess();
            var cpu = process.TotalProcessorTime;
            var initial = clock.Samples;
            var start = Stopwatch.GetTimestamp();
            if (live)
                clock.AdvanceFrom(start);
            await Task.Delay(2400);
            var elapsed = Stopwatch.GetElapsedTime(start);
            var samples = clock.Samples - initial;
            cpu = process.TotalProcessorTime - cpu;
            if (samples == 0)
                throw new InvalidOperationException("No playback samples.");
            var overlay = player.FindControl<TextBlock>("PerformanceText")?.Text?.Replace('\n', ' ');
            Console.WriteLine($"Window={Path.GetFileName(path)} Position={position} Samples={samples} " +
                              $"Fps={samples / elapsed.TotalSeconds:F1} FrameUs={elapsed.TotalMicroseconds / samples:F1} " +
                              $"CpuUs={cpu.TotalMicroseconds / samples:F1} LoadMs={loadMs:F1} {overlay}");
        }
        finally
        {
            window.Content = home;
            // Let the compositor process the detach before releasing textures.
            await renderManager.InvokeInRenderAsync(_ => { }).WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private sealed class PlaybackClock(int ms) : IAudioPlayer
    {
        private int samples;
        private long origin;
        private readonly TimeSpan position = TimeSpan.FromMilliseconds(ms);
        public void AdvanceFrom(long timestamp) => Volatile.Write(ref origin, timestamp);
        public int Samples => Volatile.Read(ref samples);
        public TimeSpan CurrentTime
        {
            get
            {
                // The render thread samples the playback clock once per new frame.
                Volatile.Write(ref samples, samples + 1);
                var start = Volatile.Read(ref origin);
                return start == 0 ? position : position + Stopwatch.GetElapsedTime(start);
            }
        }
        public TimeSpan Duration => position + TimeSpan.FromSeconds(3);
        public TimeSpan LeadIn => default;
        public bool IsPlaying => true;
        public bool IsAvaliable => true;
        public float Volume { get; set; }
        public event PropertyChangedEventHandler PropertyChanged { add { } remove { } }
        public void Dispose() { }
        public void Play() { }
        public void Pause() { }
        public void Stop() { }
        public void Seek(TimeSpan pos, bool pause) { }
    }
}
