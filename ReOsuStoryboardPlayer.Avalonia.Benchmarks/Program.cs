using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Platform.Storage;
using Avalonia.Skia;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Audio;
using ReOsuStoryboardPlayer.Avalonia.Services.Render;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Avalonia.UI.Controls;
using ReOsuStoryboardPlayer.Avalonia.Utils.SimpleFileSystem.Impl.AvaloniaStorageProvider;
using ReOsuStoryboardPlayer.Core.Base;
using ReOsuStoryboardPlayer.Core.Kernel;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.Benchmarks;

internal static class Program
{
    private const int Rate = 60;
    private const int Width = 1920, Height = 1009;
    private readonly record struct Frame(double Time, int Active, int Drawn, int Atlas, int Mesh, int Images,
        double Update, double Draw, double Submit, long Bytes, double Wait, double Total);

    [STAThread]
    public static int Main(string[] args)
    {
        if (Desktop.DesktopGraphics.TryRunProbe(args, out var exitCode))
            return exitCode;

        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args is ["--window" or "--window-live", ..])
            return WindowBenchmark.Run(args[1..], args[0] == "--window-live");
        if (args is ["--core", var csv, _, ..] && Path.GetExtension(csv).Equals(".csv", StringComparison.OrdinalIgnoreCase))
            return ScriptBenchmark.Run(csv, args[2..], Rate);

        if (args.Length < 2 || !Directory.Exists(args[0]) ||
            args.Skip(2).Any(arg => arg is not ("--serial" or "--sync-seconds")))
        {
            Console.Error.WriteLine("Usage: Benchmarks <beatmap directory> <output.csv> [--serial] [--sync-seconds]");
            Console.Error.WriteLine("       Benchmarks --core <output.csv> <script or directory> [...]");
            return 2;
        }

        return Desktop.Program.BuildAvaloniaApp().StartWithClassicDesktopLifetime([], lifetime =>
        {
            lifetime.Startup += (_, _) =>
            {
                lifetime.MainWindow.ShowActivated = false;
                Dispatcher.UIThread.Post(async () =>
                {
                    try
                    {
                        await Run((App)Application.Current, args[0], args[1],
                            args.Contains("--serial"), args.Contains("--sync-seconds"));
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

    private static async Task Run(App app, string input, string output, bool serial, bool syncSeconds)
    {
        var start = Stopwatch.GetTimestamp();
        var services = app.RootServiceProvider;
        var folder = await app.TopLevel.StorageProvider.TryGetFolderFromPathAsync(Path.GetFullPath(input));
        var dir = await AvaloniaStorageProviderFileSystemBuilder.LoadFromAvaloniaStorageFolder(folder);
        using var sb = await services.GetRequiredService<StoryboardLoader>().LoadStoryboard(dir)
            ?? throw new InvalidDataException("Cannot load storyboard.");
        using var audio = await services.GetRequiredService<IAudioManager>().LoadAudio(sb);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!audio.IsAvaliable)
            await Task.Delay(10, timeout.Token);

        // A generated background can extend almost to int.MaxValue. Only real events
        // should extend the run past the end of the audio. Their end time is inclusive.
        var lastEvent = sb.ObjectList.Where(o => o is not StoryboardBackgroundObject && o.FrameEndTime < int.MaxValue)
            .Select(o => o.FrameEndTime).DefaultIfEmpty().Max();
        var audioMs = audio.Duration.TotalMilliseconds;
        var samples = checked((int)Math.Max(Math.Ceiling(audioMs * Rate / 1000),
            Math.Floor(lastEvent * (double)Rate / 1000) + 1));
        Console.WriteLine($"Map={sb.Info.osu_file_path} Objects={sb.ObjectList.Count} Wide={sb.Info.IsWidescreenStoryboard} AudioMs={audioMs:F3} LastEventMs={lastEvent}");
        var result = new TaskCompletionSource<Frame[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        services.GetRequiredService<IRenderManager>().InvokeInRender(ctx =>
        {
            try
            {
                if (ctx.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature feature)
                    throw new InvalidOperationException("Skia is unavailable.");
                Frame[] measured;
                using (var lease = feature.Lease())
                {
                    if (lease.SkSurface?.Context is not GRContext gpu)
                        throw new InvalidOperationException("GPU rendering is required.");
                    measured = Render(sb, gpu, samples, serial, syncSeconds, start);
                }
                result.SetResult(measured);
            }
            catch (Exception e)
            {
                result.SetException(e);
            }
        });
        var frames = await result.Task;
        WriteResults(frames, output);
    }

    private static void WriteResults(Frame[] frames, string output)
    {
        var samples = frames.Length;
        var sorted = frames.Select(f => f.Total).Order().ToArray();
        Console.WriteLine($"P95Ms={sorted[(int)Math.Ceiling(0.95 * samples) - 1]:F3} P99Ms={sorted[(int)Math.Ceiling(0.99 * samples) - 1]:F3}");
        foreach (var s in frames.Chunk(Rate).OrderByDescending(chunk => chunk.Sum(f => f.Total)).Take(10))
            Console.WriteLine($"AtSec={s[0].Time / 1000:F0} TotalMs={s.Sum(f => f.Total):F2} WaitMs={s.Sum(f => f.Wait):F2} UpdateMs={s.Sum(f => f.Update):F2} DrawMs={s.Sum(f => f.Draw):F2} SubmitMs={s.Sum(f => f.Submit):F2}");

        using var writer = File.CreateText(output);
        writer.WriteLine("frame,time_ms,active,drawn,atlas_calls,image_calls,update_ms,draw_ms,submit_ms,total_ms,thread_bytes,mesh_calls,wait_ms");
        for (var i = 0; i < frames.Length; i++)
        {
            var f = frames[i];
            writer.WriteLine($"{i},{f.Time:F6},{f.Active},{f.Drawn},{f.Atlas},{f.Images},{f.Update:F6},{f.Draw:F6},{f.Submit:F6},{f.Total:F6},{f.Bytes},{f.Mesh},{f.Wait:F6}");
        }
    }

    private static Frame[] Render(StoryboardInstance sb, GRContext gpu, int samples, bool serial, bool syncSeconds, long start)
    {
        using var surface = SKSurface.Create(gpu, false, new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Premul))
            ?? throw new InvalidOperationException("Cannot create offscreen surface.");
        using var renderer = new StoryboardSpriteRenderer(backend: gpu.Backend);
        var canvas = surface.Canvas;
        var updater = sb.Updater;
        using var producer = serial ? null : new FrameProducer(updater, samples, Rate);
        var frame = serial ? new StoryboardFrame(updater.UpdatingStoryboardObjects.Capacity) : null;
        var frames = new Frame[samples];
        using var process = Process.GetCurrentProcess();
        // The offscreen surface has no swapchain to bound outstanding submissions.
        // A whole map queued at once can crash an integrated GPU driver on the final flush.
        var drainInterval = syncSeconds ? Rate : gpu.Backend == GRBackend.Vulkan ? 4 * Rate : 0;
        gpu.Flush(true, true);
        Console.WriteLine($"GPU={gpu.Backend} Size={Width}x{Height} Samples={samples} Rate={Rate} Serial={serial} SyncSeconds={syncSeconds} LoadMs={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} DrainInterval={drainInterval}");
        var cpu = process.TotalProcessorTime;
        var g0 = GC.CollectionCount(0);
        var g1 = GC.CollectionCount(1);
        var g2 = GC.CollectionCount(2);
        var allocated = GC.GetTotalAllocatedBytes(true);
        var begin = Stopwatch.GetTimestamp();
        producer?.Start();
        for (var i = 0; i < frames.Length; i++)
        {
            var time = i * 1000.0 / Rate;
            var bytes = GC.GetAllocatedBytesForCurrentThread();
            var t0 = Stopwatch.GetTimestamp();
            var sample = producer?.Read();
            if (sample == null)
                updater.Update((float)time, frame);
            else
                frame = sample.Frame;
            var t1 = Stopwatch.GetTimestamp();
            canvas.Clear(SKColors.Black);
            renderer.DrawFrame(canvas, frame.Sprites, sb.Resource, StoryboardFilterQuality.Low,
                false, sb.Info.IsWidescreenStoryboard, Width, Height);
            var t2 = Stopwatch.GetTimestamp();
            // Submit before the next clear.
            surface.Flush(true, false);
            if (drainInterval != 0 && (i + 1) % drainInterval == 0)
                gpu.Flush(true, true);
            var t3 = Stopwatch.GetTimestamp();
            frames[i] = new Frame(time, frame.Count, renderer.SpritesDrawn,
                renderer.AtlasCalls, renderer.MeshCalls, renderer.ImageCalls, sample?.UpdateMs ?? Milliseconds(t0, t1),
                Milliseconds(t1, t2), Milliseconds(t2, t3),
                GC.GetAllocatedBytesForCurrentThread() - bytes + (sample?.Bytes ?? 0),
                serial ? 0 : Milliseconds(t0, t1), Milliseconds(t0, t3));
        }
        var submitted = Stopwatch.GetTimestamp();
        gpu.Flush(true, true);
        var end = Stopwatch.GetTimestamp();
        var elapsed = Milliseconds(begin, end);
        var bytesTotal = GC.GetTotalAllocatedBytes(true) - allocated;
        var cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
        Console.WriteLine($"WallMs={elapsed:F3} DrainMs={Milliseconds(submitted, end):F3} Fps={frames.Length * 1000 / elapsed:F2} Speed={samples * 1000.0 / Rate / elapsed:F2}x CpuMs={cpuMs:F1} Allocated={bytesTotal} GC={GC.CollectionCount(0) - g0}/{GC.CollectionCount(1) - g1}/{GC.CollectionCount(2) - g2}");
        return frames;
    }

    private static double Milliseconds(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;
}
