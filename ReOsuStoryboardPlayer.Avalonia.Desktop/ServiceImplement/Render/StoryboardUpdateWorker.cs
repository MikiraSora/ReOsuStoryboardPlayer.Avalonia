using System;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading;
using ReOsuStoryboardPlayer.Core.Kernel;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Render;

// The worker is the sole updater while a job is pending. The compositor
// renders an independent snapshot and exchanges buffers after completion.
internal sealed class StoryboardUpdateWorker : IDisposable
{
    private const int MinimumObjects = 4096;
    private const int MaxAgeMs = 2;
    private readonly StoryboardUpdater updater;
    private StoryboardFrame frame = new();
    private readonly Thread thread;
    private readonly AutoResetEvent request = new(false);
    private readonly AutoResetEvent completed = new(false);
    private volatile bool stopping;
    private bool measure;
    private float position;
    private long elapsed;
    private ExceptionDispatchInfo failure;

    public bool Pending { get; private set; }

    // A slower or lightly loaded scene gains little from a thread handoff.
    public static bool ShouldStart(int objects, TimeSpan interval) =>
        objects >= MinimumObjects && interval > TimeSpan.Zero && interval <= TimeSpan.FromMilliseconds(MaxAgeMs);

    // Never present a queued snapshot across a rewind, pause or long stall.
    public bool CanDisplay(float now, bool playing) => playing && now - position is >= 0 and <= MaxAgeMs;

    public StoryboardUpdateWorker(StoryboardUpdater updater)
    {
        this.updater = updater;
        thread = new Thread(Run) { IsBackground = true, Name = "Storyboard update" };
        thread.Start();
    }

    public void Start(float position, bool measureTime)
    {
        ObjectDisposedException.ThrowIf(stopping, this);
        failure?.Throw();
        if (Pending)
            throw new InvalidOperationException("A storyboard update is pending.");
        this.position = position;
        measure = measureTime;
        Pending = true;
        request.Set();
    }

    public long Finish(ref StoryboardFrame displayed)
    {
        ObjectDisposedException.ThrowIf(stopping, this);
        if (!Pending)
            throw new InvalidOperationException("No storyboard update is pending.");
        completed.WaitOne();
        Pending = false;
        failure?.Throw();
        (frame, displayed) = (displayed, frame);
        return elapsed;
    }

    private void Run()
    {
        while (true)
        {
            request.WaitOne();
            if (stopping)
                return;
            try
            {
                var start = measure ? Stopwatch.GetTimestamp() : 0;
                updater.Update(position, frame);
                elapsed = measure ? Stopwatch.GetTimestamp() - start : 0;
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
                completed.Set();
                return;
            }
            completed.Set();
        }
    }

    public void Dispose()
    {
        if (stopping)
            return;
        stopping = true;
        request.Set();
        thread.Join();
        request.Dispose();
        completed.Dispose();
    }
}
