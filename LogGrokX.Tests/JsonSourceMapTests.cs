using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public class JsonSourceMapTests
{
    [TestMethod]
    public void EscapesAndUnicodeKeepTheirOriginalSpelling()
    {
        const string source = """{"path" : "C:\\tmp\u0041\uD83D\uDE00\"quoted\"\/\t"}""";
        const string formatted = """{ "path": "C:\\tmp\u0041\uD83D\uDE00\"quoted\"\/\t" }""";

        Assert.IsTrue(JsonSourceMap.TryCreate(source, formatted, out var map));
        Assert.IsNotNull(map);
        AssertRoundTrip(map, source, formatted, "\"path\" :", "\"path\":");
        AssertRoundTrip(map, source, formatted, @"\u0041\uD83D\uDE00", @"\u0041\uD83D\uDE00");
        AssertRoundTrip(map, source, formatted, """\\tmp\u0041\uD83D\uDE00\"quoted\"\/\t""",
            """\\tmp\u0041\uD83D\uDE00\"quoted\"\/\t""");
    }

    [TestMethod]
    [DataRow(@"\n", "\n")]
    [DataRow(@"\r\n", "\r\n")]
    [DataRow(@"\r", "\r")]
    public void EmbeddedXmlMapsNormalizedQuotesAndNewlines(string escapedNewline, string newline)
    {
        var source = """{"xml":"<r><a id = 'x'/>""" + escapedNewline + """</r>"}""";
        var formatted = """{"xml":"<r><a id=\"x\" />""" + newline + "  " + """</r>"}""";

        Assert.IsTrue(JsonSourceMap.TryCreate(source, formatted, out var map));
        Assert.IsNotNull(map);
        AssertRoundTrip(map, source, formatted, "id = 'x'", "id=\\\"x\\\"");
        AssertRoundTrip(map, source, formatted, "<a id = 'x'/>" + escapedNewline + "</r>",
            """<a id=\"x\" />""" + newline + "  </r>");

        var apostrophe = source.IndexOf('\'');
        Assert.IsTrue(map.TryGetFormattedRange(apostrophe, 1, out var start, out var length));
        Assert.AreEqual("\\\"", formatted.Substring(start, length));
        Assert.IsTrue(map.TryGetSubstring(start + 1, 1, out var original));
        Assert.AreEqual("'", original);
    }

    [TestMethod]
    [DataRow("", " ")]
    [DataRow("[1]", "[2]")]
    [DataRow("[]", "[] true")]
    [DataRow("[] true", "[]")]
    [DataRow("\"\\u0041\"", "\"A\"")]
    public void RejectsEmptyOrChangedTokens(string source, string formatted)
    {
        Assert.IsFalse(JsonSourceMap.TryCreate(source, formatted, out var map));
        Assert.IsNull(map);
        Assert.IsFalse(JsonSourceMap.TryGetSubstring(source, formatted, 0, 1, out var text));
        Assert.IsNull(text);
    }

    [TestMethod]
    public void StaticSubstringHelperReturnsTheOriginalJson()
    {
        Assert.IsTrue(JsonSourceMap.TryGetSubstring("[ 42 ]", "[42]", 0, 4, out var text));
        Assert.AreEqual("[ 42 ]", text);
    }

    private static void AssertRoundTrip(StructuredSourceMap map, string source, string formatted,
        string original, string displayed)
    {
        var sourceStart = source.IndexOf(original, StringComparison.Ordinal);
        var expectedStart = formatted.IndexOf(displayed, StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, sourceStart);
        Assert.IsGreaterThanOrEqualTo(0, expectedStart);
        Assert.IsTrue(map.TryGetFormattedRange(sourceStart, original.Length, out var start, out var length));
        Assert.AreEqual((expectedStart, displayed.Length), (start, length));
        Assert.IsTrue(map.TryGetSubstring(start, length, out var text));
        Assert.AreEqual(original, text);
    }
}
