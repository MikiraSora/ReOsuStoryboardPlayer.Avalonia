using System.Diagnostics;
using System.Runtime.ExceptionServices;
using ReOsuStoryboardPlayer.Core.Kernel;

namespace ReOsuStoryboardPlayer.Avalonia.Benchmarks;

// Only the benchmark knows future timestamps. One worker owns Core and the render
// thread owns Skia. A slot cannot be reused until the consumer requests its next frame.
internal sealed class FrameProducer : IDisposable
{
    private const int Capacity = 4;
    private readonly SemaphoreSlim free = new(Capacity);
    private readonly SemaphoreSlim ready = new(0);
    private readonly Sample[] slots = new Sample[Capacity];
    private readonly Thread worker;
    private ExceptionDispatchInfo failure;
    private volatile bool stopping;
    private int next;

    internal sealed class Sample(int capacity)
    {
        public readonly StoryboardFrame Frame = new(capacity);
        public double UpdateMs;
        public long Bytes;
    }

    public FrameProducer(StoryboardUpdater updater, int samples, int rate)
    {
        for (var i = 0; i < slots.Length; i++)
            slots[i] = new Sample(updater.UpdatingStoryboardObjects.Capacity);
        worker = new Thread(() => Produce(updater, samples, rate))
        {
            IsBackground = true, Name = "Storyboard sampling"
        };
    }

    public void Start() => worker.Start();

    private void Produce(StoryboardUpdater updater, int samples, int rate)
    {
        try
        {
            for (var i = 0; i < samples; i++)
            {
                free.Wait();
                if (stopping)
                    return;

                var sample = slots[i % Capacity];
                var bytes = GC.GetAllocatedBytesForCurrentThread();
                var begin = Stopwatch.GetTimestamp();
                updater.Update((float)(i * 1000.0 / rate), sample.Frame);
                sample.UpdateMs = (Stopwatch.GetTimestamp() - begin) * 1000.0 / Stopwatch.Frequency;
                sample.Bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                ready.Release();
            }
        }
        catch (Exception e)
        {
            failure = ExceptionDispatchInfo.Capture(e);
            ready.Release();
        }
    }

    public Sample Read()
    {
        if (next != 0)
            free.Release();
        ready.Wait();
        failure?.Throw();
        return slots[next++ % Capacity];
    }

    public void Dispose()
    {
        stopping = true;
        free.Release();
        if ((worker.ThreadState & System.Threading.ThreadState.Unstarted) == 0)
            worker.Join();
        ready.Dispose();
        free.Dispose();
    }
}
