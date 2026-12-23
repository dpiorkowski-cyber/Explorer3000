using System.Diagnostics;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Pasek i menu pytają dysk tak, żeby zawieszony udział sieciowy nie zatrzymał okna.</summary>
public sealed class DiskProbeTests
{
    static DiskProbe<bool> Probe() => new(unknown: true, stuck: false)
    {
        Grace = TimeSpan.FromMilliseconds(200),
        Timeout = TimeSpan.FromMilliseconds(600),
        Refresh = TimeSpan.FromMilliseconds(100),
    };

    static bool Until(Func<bool> done)
    {
        var sw = Stopwatch.StartNew();
        while (!done())
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(10)) return false;
            Thread.Sleep(10);
        }
        return true;
    }

    [Fact]
    public void A_hung_folder_does_not_block_the_caller_and_turns_unavailable_then_recovers()
    {
        var probe = Probe();
        using var release = new ManualResetEventSlim();
        int reads = 0, changes = 0;
        bool Read()
        {
            Interlocked.Increment(ref reads);
            release.Wait(TimeSpan.FromSeconds(30));
            return true;
        }
        probe.Changed += () => Interlocked.Increment(ref changes);

        var sw = Stopwatch.StartNew();
        Assert.True(probe.Get("a", Read)); // jeszcze nic nie wiadomo: wiersz wygląda normalnie
        Assert.InRange(sw.ElapsedMilliseconds, 0, 5000);

        Assert.True(Until(() => changes == 1));
        Assert.False(probe.Get("a", Read)); // po limicie czasu: niedostępny
        Thread.Sleep(300);
        Assert.False(probe.Get("a", Read));
        Assert.Equal(1, reads); // zawieszony odczyt nie dostaje drugiego wątku

        release.Set();
        Assert.True(Until(() => changes == 2));
        Assert.True(probe.Get("a", Read));
    }

    [Fact]
    public void A_fast_answer_is_returned_at_once_without_a_change_event()
    {
        var probe = Probe();
        int changes = 0;
        probe.Changed += () => Interlocked.Increment(ref changes);
        Assert.False(probe.Get("brak", () => false));
        Assert.True(probe.Known("brak"));
        Thread.Sleep(50);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void A_later_change_on_disk_is_reported()
    {
        var probe = Probe();
        bool there = true;
        int changes = 0;
        probe.Changed += () => Interlocked.Increment(ref changes);
        Assert.True(probe.Get("a", () => Volatile.Read(ref there)));
        Volatile.Write(ref there, false);
        Thread.Sleep(200);
        probe.Get("a", () => Volatile.Read(ref there)); // odświeża w tle
        Assert.True(Until(() => changes == 1));
        Assert.False(probe.Get("a", () => Volatile.Read(ref there)));
    }

    [Fact]
    public void Many_paths_on_one_hung_share_cost_one_pause()
    {
        var probe = new DiskProbe<bool>(unknown: true, stuck: false) { Grace = TimeSpan.FromSeconds(1), Timeout = TimeSpan.FromSeconds(20) };
        using var release = new ManualResetEventSlim();
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 20; i++)
            probe.Get("p" + i, () => { release.Wait(TimeSpan.FromSeconds(30)); return true; });
        Assert.InRange(sw.Elapsed.TotalSeconds, 0, 8); // bez tego 20 s
        release.Set();
    }

    [Fact]
    public void A_hung_read_in_the_background_is_given_up_and_not_started_twice()
    {
        var reader = new HungRead<int> { Limit = TimeSpan.FromMilliseconds(200) };
        using var release = new ManualResetEventSlim();
        int reads = 0;
        int Read()
        {
            int n = Interlocked.Increment(ref reads);
            release.Wait(TimeSpan.FromSeconds(30));
            return n;
        }

        Assert.False(reader.TryRead("udział", Read, out _));
        Assert.False(reader.TryRead("udział", Read, out _));
        Assert.Equal(1, Volatile.Read(ref reads));
        Assert.True(reader.TryRead("lokalny", () => 7, out var local)); // inne odczyty idą normalnie
        Assert.Equal(7, local);

        release.Set();
        Assert.True(Until(() => reader.TryRead("udział", Read, out _)));
        Assert.True(reader.TryRead("udział", Read, out var next)); // po udanym odczycie następny jest świeży
        Assert.True(next > 1);
    }

    [Fact]
    public void A_failed_read_is_retried_the_next_time()
    {
        var reader = new HungRead<int>();
        Assert.False(reader.TryRead("x", () => throw new IOException("brak"), out _));
        Assert.True(reader.TryRead("x", () => 1, out var value));
        Assert.Equal(1, value);
    }
}
