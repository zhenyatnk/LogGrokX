using System;
using System.Linq;
using LogGrokX.Data.Index;
using LogGrokX.Data.IndexTree;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests;

[TestClass]
public class PackedIndexEncodingTests
{
    [TestMethod]
    [DataRow(0u, typeof(byte[]))]
    [DataRow(255u, typeof(byte[]))]
    [DataRow(256u, typeof(ushort[]))]
    [DataRow(65_535u, typeof(ushort[]))]
    [DataRow(65_536u, typeof(uint[]))]
    [DataRow(0x8000_0000u, typeof(uint[]))]
    [DataRow(uint.MaxValue, typeof(uint[]))]
    public void PackedStorageUsesTheNarrowestTypeAndKeepsEarlierValues(uint value, Type expectedStorage)
    {
        Array storage = Array.Empty<byte>();
        PackedUInt32.Set(ref storage, 0, 7);
        PackedUInt32.Set(ref storage, 1, 255);

        PackedUInt32.Set(ref storage, 2, value);

        Assert.AreEqual(expectedStorage, storage.GetType());
        CollectionAssert.AreEqual(new[] { 7u, 255u, value },
            Enumerable.Range(0, 3).Select(i => PackedUInt32.Get(storage, i)).ToArray());
    }

    [TestMethod]
    public void PackedStorageNeverNarrowsAndGrowsForDistantIndex()
    {
        Array storage = Array.Empty<byte>();
        PackedUInt32.Set(ref storage, 0, 300);
        PackedUInt32.Set(ref storage, 100, 1);
        Assert.IsInstanceOfType<ushort[]>(storage);

        PackedUInt32.Set(ref storage, 1000, uint.MaxValue);
        PackedUInt32.Set(ref storage, 1001, 2);

        Assert.IsInstanceOfType<uint[]>(storage);
        Assert.AreEqual(300u, PackedUInt32.Get(storage, 0));
        Assert.AreEqual(0u, PackedUInt32.Get(storage, 50));
        Assert.AreEqual(1u, PackedUInt32.Get(storage, 100));
        Assert.AreEqual(uint.MaxValue, PackedUInt32.Get(storage, 1000));
        Assert.AreEqual(2u, PackedUInt32.Get(storage, 1001));
    }

    [TestMethod]
    public void CapturedStorageIsNotChangedByWidening()
    {
        Array storage = Array.Empty<byte>();
        PackedUInt32.Set(ref storage, 0, 11);
        var captured = storage;

        PackedUInt32.Set(ref storage, 1, 70_000);

        Assert.AreNotSame(captured, storage);
        Assert.AreEqual(11u, PackedUInt32.Get(captured, 0));
        Assert.AreEqual(0u, PackedUInt32.Get(captured, 1));
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(255)]
    [DataRow(256)]
    [DataRow(65_536)]
    [DataRow(2_000_000)]
    public void DeltasRestoreEveryValueAndPosition(int step)
    {
        const int count = 1024;
        var values = Enumerable.Range(0, count).Select(i => 5 + i * step).ToArray();
        var deltas = Create(values);
        var captured = deltas.CaptureDeltas();

        var previous = values[0];
        for (var i = 0; i < count; i++)
        {
            Assert.AreEqual(values[i], deltas.Read(i, captured));
            Assert.AreEqual(i, deltas.Find(values[i], count));
            Assert.AreEqual(step == 1 ? Math.Max(0, i - 1) : i, deltas.Find(values[i] - 1, count));
            if (i > 0)
                previous = deltas.ReadNext(i, previous, captured);
            Assert.AreEqual(values[i], previous);
        }

        Assert.AreEqual(0, deltas.Find(int.MinValue, count));
        Assert.AreEqual(count, deltas.Find(int.MaxValue, count));
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(31)]
    [DataRow(32)]
    [DataRow(33)]
    public void DeltasLargerThanInt32DoNotOverflow(int wideIndex)
    {
        const int count = 64;
        var values = Enumerable.Range(0, count)
            .Select(i => i < wideIndex ? int.MinValue + i : int.MaxValue - count + i)
            .ToArray();
        var deltas = Create(values);
        var captured = deltas.CaptureDeltas();

        CollectionAssert.AreEqual(values, Enumerable.Range(0, count).Select(i => deltas.Read(i, captured)).ToArray());
        CollectionAssert.AreEqual(Enumerable.Range(0, count).ToArray(),
            values.Select(value => deltas.Find(value, count)).ToArray());
        Assert.AreEqual(wideIndex, deltas.Find(0, count));
    }

    [TestMethod]
    public void FindIgnoresValuesOutsideOfTheRequestedCount()
    {
        var deltas = Create(Enumerable.Range(0, 100).Select(i => i * 10).ToArray());

        foreach (var count in new[] { 1, 31, 32, 33, 64, 65 })
        {
            Assert.AreEqual(count, deltas.Find(990, count));
            Assert.AreEqual(count - 1, deltas.Find((count - 1) * 10, count));
        }
    }

    [TestMethod]
    public void DeltasCapturedBeforeWideningStayReadable()
    {
        var deltas = new LineNumberDeltas(0, 1024);
        for (var i = 1; i < 20; i++)
            deltas.Add(i, i);
        var captured = deltas.CaptureDeltas();

        deltas.Add(20, 1_000_000);

        Assert.AreEqual(19, deltas.Read(19, captured));
        Assert.AreEqual(1_000_000, deltas.Read(20, deltas.CaptureDeltas()));
    }

    private static LineNumberDeltas Create(int[] values)
    {
        var deltas = new LineNumberDeltas(values[0], 1024);
        for (var i = 1; i < values.Length; i++)
            deltas.Add(i, values[i]);
        return deltas;
    }
}
