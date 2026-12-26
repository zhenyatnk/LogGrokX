using System;
using System.IO;
using LogGrokX.Data;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests;

[TestClass]
public class LineProviderRangeTests
{
    private sealed class HugeRangeLineIndex : ILineIndex
    {
        public int Count => 2;
        public (long offset, int length) GetLine(int index) =>
            index == 0 ? (0, 0) : (3_000_000_000L, 10);
        public void Fetch(int start, Span<(long offset, int length)> values)
        {
            for (var i = 0; i < values.Length; i++)
                values[i] = GetLine(start + i);
        }
    }

    [TestMethod]
    public void FetchSplitsRangeLargerThanInt32()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "sample");
            using var provider = new LineProvider(new HugeRangeLineIndex(), new LogFile(path, 0));
            var lines = new (int, string)[2];

            Assert.ThrowsExactly<EndOfStreamException>(() => provider.Fetch(0, lines));
            Assert.AreEqual((0, string.Empty), lines[0]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DisposedProviderCannotOpenAStream(bool alreadyFetched)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "sample");
            var model = TestHelpers.LoadFile(path, LogMetaInformation.CreateTextFileMetaInformation());
            using var provider = (LineProvider)model.LineProvider;
            var rows = new (int, string)[1];
            if (alreadyFetched)
            {
                provider.Fetch(0, rows);
                Assert.AreEqual((0, "sample"), rows[0]);
            }

            provider.Dispose();
            Assert.ThrowsExactly<ObjectDisposedException>(() => provider.Fetch(0, rows));
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.IsTrue(stream.CanRead);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void CachedProviderReadsCurrentBytesOnRepeatedFetch()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "first");
            var model = TestHelpers.LoadFile(path, LogMetaInformation.CreateTextFileMetaInformation());
            using var provider = (LineProvider)model.LineProvider;
            var rows = new (int, string)[1];
            provider.Fetch(0, rows);
            Assert.AreEqual((0, "first"), rows[0]);

            File.WriteAllText(path, "other");
            provider.Fetch(0, rows);
            Assert.AreEqual((0, "other"), rows[0]);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
