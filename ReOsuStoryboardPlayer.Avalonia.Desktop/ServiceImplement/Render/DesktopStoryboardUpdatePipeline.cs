using System;
using System.Diagnostics;
using Injectio.Attributes;
using ReOsuStoryboardPlayer.Avalonia.Services.Render;
using ReOsuStoryboardPlayer.Core.Kernel;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Render;

[RegisterTransient<IStoryboardUpdatePipeline>]
internal sealed partial class DesktopStoryboardUpdatePipeline : IStoryboardUpdatePipeline
{
    private StoryboardUpdateWorker worker;
    private TimeSpan lastFrame;

    public long Update(StoryboardUpdater updater, ref StoryboardFrame frame, float position, TimeSpan now,
        bool playing, bool measure)
    {
        var pending = worker?.Pending == true;
        var ticks = pending ? worker.Finish(ref frame) : 0;
        if (!pending || !worker.CanDisplay(position, playing))
        {
            var start = measure ? Stopwatch.GetTimestamp() : 0;
            updater.Update(position, frame);
            ticks = measure ? Stopwatch.GetTimestamp() - start : 0;
        }
#if DEBUG
        // The diagnostic overlay reads mutable Core command lists after drawing.
        if (measure)
            return ticks;
#endif
        if (playing && StoryboardUpdateWorker.ShouldStart(frame.Count, now - lastFrame) &&
            Environment.ProcessorCount >= 4)
        {
            worker ??= new StoryboardUpdateWorker(updater);
            worker.Start(position, measure);
        }
        lastFrame = now;
        return ticks;
    }

    public void Reset()
    {
        worker?.Dispose();
        worker = null;
        lastFrame = default;
    }
}
