using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public sealed class LatestProgressTests
{
    /// <summary>Kolejka okna: zadania czekają, aż ktoś je wykona.</summary>
    sealed class Window : SynchronizationContext
    {
        public readonly Queue<(SendOrPostCallback Do, object? State)> Waiting = new();
        public override void Post(SendOrPostCallback d, object? state) => Waiting.Enqueue((d, state));
        public void Run()
        {
            while (Waiting.TryDequeue(out var next)) next.Do(next.State);
        }
    }

    [Fact]
    public void Busy_window_gets_only_the_latest_state()
    {
        var window = new Window();
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(window);
        LatestProgress<int> progress;
        var seen = new List<int>();
        try { progress = new LatestProgress<int>(seen.Add); }
        finally { SynchronizationContext.SetSynchronizationContext(before); }

        for (int i = 1; i <= 5000; i++) progress.Report(i);
        Assert.Single(window.Waiting);
        window.Run();
        progress.Report(5001);
        window.Run();

        Assert.Equal([5000, 5001], seen);
    }
}
