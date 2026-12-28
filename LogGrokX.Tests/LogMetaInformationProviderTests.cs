#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using LogGrokX.Data;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class LogMetaInformationProviderTests
{
    [TestMethod]
    public void FormatIsDetectedInShortFile()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path, new[] { "OTHERxxxx", "MATCHxxxx", "MATCHxxxx" });
            var formats = new[]
            {
                new LogFormat { Regex = "^OTHER" },
                new LogFormat { Regex = "^MATCH" }
            };

            var meta = LogMetaInformationProvider.GetLogMetaInformation(path, formats);

            Assert.AreEqual("^MATCH", meta.LineRegex);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    [DataRow(4, new[] { "^[A-Z]+", "^INFO" }, "^[A-Z]+", DisplayName = "The best ratio wins")]
    [DataRow(4, new[] { "^INFO", "^[A-Z]+" }, "^[A-Z]+", DisplayName = "The order does not matter for different ratios")]
    [DataRow(4, new[] { "^INFO a", "^INFO" }, "^INFO a", DisplayName = "The first of equal formats wins")]
    [DataRow(4, new[] { "^INFO", "^(a+)+$" }, "^INFO", DisplayName = "A timed out format loses")]
    [DataRow(1, new[] { "^INFO" }, "^(?'Text'.*)", DisplayName = "Rare matches are accidental")]
    public void BestOfCompetingFormatsIsDetected(int infoLines, string[] formats, string expected)
    {
        var path = TestEnvironment.NewPath("competing.log");
        File.WriteAllLines(path, Enumerable.Range(0, 20).Select(i =>
            i < infoLines ? "INFO a" : i < 10 && infoLines > 1 ? "WARN b" : new string('a', 40) + "!"));

        var meta = LogMetaInformationProvider.GetLogMetaInformation(path, formats.Select(regex => new LogFormat { Regex = regex }));

        Assert.AreEqual(expected, meta.LineRegex);
    }

    [TestMethod]
    public void FormatIsDetectedOutsideTheFirstMegabyteWithUtf16AndXor()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path,
                Enumerable.Repeat("OTHERxxxx", 100_000)
                    .Concat(Enumerable.Repeat("MATCHxxxx", 800_000)), Encoding.Unicode);
            var bytes = File.ReadAllBytes(path);
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] ^= 0xef;
            File.WriteAllBytes(path, bytes);
            var formats = new[]
            {
                new LogFormat { Regex = "^OTHER", XorMask = 0xef },
                new LogFormat { Regex = "^MATCH", XorMask = 0xef }
            };

            var meta = LogMetaInformationProvider.GetLogMetaInformation(path, formats);

            Assert.AreEqual("^MATCH", meta.LineRegex);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    [DataRow(1, "utf-8")]
    [DataRow(2, "unicode")]
    [DataRow(4, "utf-32")]
    public void ProbeOffsetsAreBoundedWhenOnlyTwoPositionsExist(int extraBytes, string encodingName)
    {
        var path = Path.GetTempFileName();
        try
        {
            var encoding = Encoding.GetEncoding(encodingName);
            var preamble = encoding.Preamble.ToArray();
            var content = new byte[1024 * 1024 + extraBytes];
            preamble.CopyTo(content, 0);
            for (var i = preamble.Length; i < content.Length; i++)
                content[i] = (byte)'x';
            File.WriteAllBytes(path, content);
            System.Collections.Generic.IReadOnlyList<long>? offsets = null;
            var worker = new Thread(() =>
            {
                offsets = (System.Collections.Generic.IReadOnlyList<long>)typeof(LogMetaInformationProvider)
                    .GetMethod("GetProbeOffsets", BindingFlags.Static | BindingFlags.NonPublic)!
                    .Invoke(null, new object[] { new LogFile(path, 0) })!;
            })
            { IsBackground = true };
            worker.Start();

            Assert.IsTrue(worker.Join(2000), "Offset calculation did not finish.");
            Assert.IsNotNull(offsets);
            Assert.AreEqual(2, offsets.Count);
            Assert.AreEqual(extraBytes, offsets[^1]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void FormatIsDetectedOutsideTheFirstMegabyte()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path,
                Enumerable.Repeat("OTHERxxxx", 100_000)
                    .Concat(Enumerable.Repeat("MATCHxxxx", 800_000)));
            var formats = new[]
            {
                new LogFormat { Regex = "^OTHER" },
                new LogFormat { Regex = "^MATCH" }
            };

            var meta = LogMetaInformationProvider.GetLogMetaInformation(path, formats);

            Assert.AreEqual("^MATCH", meta.LineRegex);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
