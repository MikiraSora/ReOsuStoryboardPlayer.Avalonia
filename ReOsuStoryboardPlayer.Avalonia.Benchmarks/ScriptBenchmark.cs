using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ReOsuStoryboardPlayer.Core.Base;
using ReOsuStoryboardPlayer.Core.Commands.Group.Trigger;
using ReOsuStoryboardPlayer.Core.Kernel;
using ReOsuStoryboardPlayer.Core.Parser;
using ReOsuStoryboardPlayer.Core.Parser.Stream;

namespace ReOsuStoryboardPlayer.Avalonia.Benchmarks;

// Each script is independent. A directory may contain multiple .osb files,
// and test fixtures often have neither an audio track nor any sprite images.
internal static class ScriptBenchmark
{
    internal static int Run(string csv, string[] inputs, int rate)
    {
        var scripts = inputs.SelectMany(path => Directory.Exists(path)
                ? Directory.EnumerateFiles(path).Where(IsScript).Order(StringComparer.OrdinalIgnoreCase)
                : Enumerable.Repeat(path, 1))
            .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (scripts.Count == 0 || scripts.Any(path => !IsScript(path) || !File.Exists(path)))
        {
            Console.Error.WriteLine("Expected .osb or .osu files, or a directory containing scripts.");
            return 2;
        }

        using var writer = new StreamWriter(csv);
        writer.WriteLine("script,objects,end_ms,frames,visits,median_ms,median_bytes,sha256_with_seeks");
        foreach (var path in scripts)
        {
            using var reader = new OsuFileReader(File.OpenRead(path));
            var script = StoryboardParser.Read(reader);
            var objects = Path.GetExtension(path).Equals(".osb", StringComparison.OrdinalIgnoreCase)
                ? StoryboardParser.CombineLayers([], script)
                : StoryboardParser.CombineLayers(script, []);
            try
            {
                Measure(writer, path, objects, rate);
            }
            finally
            {
                foreach (var obj in objects)
                    if (obj.ContainTrigger)
                        TriggerListener.DefaultListener.Remove(obj);
            }
        }
        return 0;

        static bool IsScript(string path) => Path.GetExtension(path).ToLowerInvariant() is ".osb" or ".osu";
    }

    private static void Measure(StreamWriter writer, string path, List<StoryboardObject> objects, int rate)
    {
        var end = objects.Where(o => o is not StoryboardBackgroundObject && o.FrameEndTime < int.MaxValue)
            .Select(o => o.FrameEndTime).DefaultIfEmpty().Max();
        var samples = checked((int)(Math.Max(0, end) * (long)rate / 1000) + 1);
        var updater = StoryboardUpdater.CreateForPlayback(objects);
        var frame = new StoryboardFrame(updater.UpdatingStoryboardObjects.Capacity);
        const int runs = 5;
        var times = new double[runs];
        var bytes = new long[runs];
        long visits = 0;
        for (var run = -1; run < runs; run++)
        {
            visits = 0;
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < samples; i++)
            {
                updater.Update((float)(i * 1000.0 / rate), frame);
                visits += frame.Count;
            }
            if (run < 0)
                continue;
            times[run] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            bytes[run] = GC.GetAllocatedBytesForCurrentThread() - allocated;
        }

        Array.Sort(times);
        Array.Sort(bytes);
        var hash = Fingerprint(updater, frame, samples, end, rate);
        var file = path.Replace("\"", "\"\"");
        writer.WriteLine($"\"{file}\",{objects.Count},{end},{samples},{visits},{times[runs / 2]:F3},{bytes[runs / 2]},{hash}");
        writer.Flush();
        Console.WriteLine($"{Path.GetFileName(path)}  {samples} frames  {times[runs / 2]:F3} ms  {hash}");
    }

    // Hash the complete, ordered public state in a separate pass. Include
    // invisible sprites, image names and deterministic forward/backward seeks.
    private static string Fingerprint(StoryboardUpdater updater, StoryboardFrame frame, int samples, int end, int rate)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var images = new Dictionary<string, int>(StringComparer.Ordinal);
        var data = new int[1 + 11 * updater.StoryboardObjectList.Count];
        var random = new Random(12345);
        for (var i = 0; i < samples + 400; i++)
        {
            var time = i < samples ? (float)(i * 1000.0 / rate) : random.NextSingle() * end;
            updater.Update(time, frame);
            var n = 0;
            data[n++] = frame.Count;
            for (var j = 0; j < frame.Count; j++)
            {
                ref readonly var s = ref frame.Sprites[j];
                var obj = updater.UpdatingStoryboardObjects[j];
                var path = s.ImageFilePath;
                data[n++] = obj.Z;
                if (path != null && !images.ContainsKey(path))
                    images.Add(path, images.Count);
                data[n++] = path == null ? -1 : images[path];
                data[n++] = BitConverter.SingleToInt32Bits(s.Position.X);
                data[n++] = BitConverter.SingleToInt32Bits(s.Position.Y);
                data[n++] = BitConverter.SingleToInt32Bits(s.Scale.X);
                data[n++] = BitConverter.SingleToInt32Bits(s.Scale.Y);
                data[n++] = BitConverter.SingleToInt32Bits(s.Rotate);
                data[n++] = s.Color.X | s.Color.Y << 8 | s.Color.Z << 16 | s.Color.W << 24;
                data[n++] = (s.IsAdditive ? 1 : 0) | (s.IsHorizonFlip ? 2 : 0) |
                            (s.IsVerticalFlip ? 4 : 0) | (obj.IsVisible ? 8 : 0);
                data[n++] = BitConverter.SingleToInt32Bits(s.OriginOffset.X);
                data[n++] = BitConverter.SingleToInt32Bits(s.OriginOffset.Y);
            }
            hash.AppendData(MemoryMarshal.AsBytes(data.AsSpan(0, n)));
        }
        foreach (var image in images.OrderBy(pair => pair.Value))
            hash.AppendData(Encoding.UTF8.GetBytes(image.Key + '\0'));
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
