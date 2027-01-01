using System;
using System.Diagnostics;
using System.Threading.Tasks;
using LogGrokX.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class PerfProbeTests
{
    [TestMethod]
    public void SnapshotCountsOnlyAllocationsOnTheOwningDispatcher() => WpfTest.RunAsync(async () =>
    {
        var counters = new PerfProbe.Counters();
        await Task.Run(() =>
        {
            GC.KeepAlive(new byte[8 * 1024 * 1024]);
            Assert.Throws<InvalidOperationException>(() => counters.TakeSnapshot());
        });

        const int size = 256 * 1024;
        GC.KeepAlive(new byte[size]);
        var snapshot = counters.TakeSnapshot();
        Assert.IsGreaterThanOrEqualTo((long)size, snapshot.Memory.UiBytes);
        Assert.IsLessThan(8L * 1024 * 1024, snapshot.Memory.UiBytes);
        Assert.IsLessThan((long)size, counters.TakeSnapshot().Memory.UiBytes);
    });

    [TestMethod]
    public void SnapshotOwnsTheCompletedIntervalWhileTheNextOneIsRecorded() => WpfTest.RunAsync(async () =>
    {
        var counters = new PerfProbe.Counters();
        counters.Ping.Add(Stopwatch.Frequency);
        counters.Ping.Add(Stopwatch.Frequency * 2);
        counters.Scroll.Add(Stopwatch.Frequency);
        counters.Measure.Add(1);
        counters.ElementAllocBytes = 512;
        counters.RecordAlloc("text", 20);
        counters.RecordAlloc("text", 30);
        var first = counters.TakeSnapshot();

        counters.RecordAlloc("text", 7);
        var next = counters.TakeSnapshot();
        Assert.AreEqual(0, next.Ping.Count);
        Assert.AreEqual(0.0, next.Ping.MaxMs);
        Assert.AreEqual(0, next.Scroll.Count);
        Assert.AreEqual(0, next.Measure.Count);
        Assert.AreEqual(0L, next.ElementAllocBytes);
        Assert.AreEqual(7L, next.AllocSites["text"]);

        await Task.Run(() =>
        {
            Assert.AreEqual(2, first.Ping.Count);
            Assert.AreEqual(1500.0, first.Ping.AverageMs);
            Assert.AreEqual(2000.0, first.Ping.MaxMs);
            Assert.AreEqual(1, first.Scroll.Count);
            Assert.AreEqual(1, first.Measure.Count);
            Assert.AreEqual(512L, first.ElementAllocBytes);
            Assert.AreEqual(50L, first.AllocSites["text"]);
        });
    });
}
