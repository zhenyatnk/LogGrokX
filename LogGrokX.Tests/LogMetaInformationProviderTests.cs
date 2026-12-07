using System;
using System.IO;
using System.Linq;
using System.Text;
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
