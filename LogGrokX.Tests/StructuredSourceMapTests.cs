using System;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public class StructuredSourceMapTests
{
    [TestMethod]
    [DataRow(StructuredTextKind.Json, "[ 1 ]", "[1]", 2, 1)]
    [DataRow(StructuredTextKind.Xml, "<r><a n = '1'/></r>", "<r>\n  <a n=\"1\" />\n</r>", 11, 12)]
    public void FactoryMapsBothKinds(StructuredTextKind kind, string source, string formatted,
        int sourceIndex, int formattedIndex)
    {
        Assert.IsTrue(StructuredSourceMap.TryCreate(kind, source, formatted, out var map));
        Assert.IsNotNull(map);
        Assert.IsTrue(map.TryGetFormattedRange(sourceIndex, 1, out var start, out var length));
        Assert.AreEqual((formattedIndex, 1), (start, length));
        Assert.IsTrue(map.TryGetSubstring(start, length, out var original));
        Assert.AreEqual("1", original);
    }

    [TestMethod]
    [DataRow(-1, 1)]
    [DataRow(0, 0)]
    [DataRow(0, -1)]
    [DataRow(2, 2)]
    [DataRow(int.MaxValue, 1)]
    public void InvalidRangesFailInBothDirections(int start, int length)
    {
        Assert.IsTrue(JsonSourceMap.TryCreate("[1]", "[1]", out var map));
        Assert.IsNotNull(map);
        Assert.IsFalse(map.TryGetSubstring(start, length, out var text));
        Assert.IsNull(text);
        Assert.IsFalse(map.TryGetFormattedRange(start, length, out var formattedStart, out var formattedLength));
        Assert.AreEqual((0, 0), (formattedStart, formattedLength));
    }

    [TestMethod]
    public void RemovedWhitespaceHasNoRangeAndInsertedWhitespaceMapsToOriginalGap()
    {
        Assert.IsTrue(JsonSourceMap.TryCreate("  [  1,2 ]  ", "\n[\n  1,\n  2\n]\n", out var map));
        Assert.IsNotNull(map);
        Assert.IsFalse(map.TryGetFormattedRange(0, 1, out _, out _));
        Assert.IsFalse(map.TryGetFormattedRange(3, 2, out _, out _));
        Assert.IsFalse(map.TryGetFormattedRange(10, 2, out _, out _));
        Assert.IsTrue(map.TryGetFormattedRange(5, 2, out var start, out var length));
        Assert.AreEqual((5, 2), (start, length));
        Assert.IsTrue(map.TryGetSubstring(0, 1, out var leading));
        Assert.AreEqual("  ", leading);
        Assert.IsTrue(map.TryGetSubstring(2, 2, out var gap));
        Assert.AreEqual("  ", gap);
        Assert.IsTrue(map.TryGetSubstring(7, 3, out var inserted));
        Assert.AreEqual(string.Empty, inserted);
        Assert.IsTrue(map.TryGetSubstring(13, 1, out var trailing));
        Assert.AreEqual("  ", trailing);
    }

    [TestMethod]
    public void HighlightProjectsBothTextJsonBoundariesAndTheFollowingXml()
    {
        const string source = """prefix {"code":"ok"} bridge <r><a id='7'/></r> suffix""";
        var model = new TextModel(0, source, enableOriginalTextSearch: true, TextOptions.Default);
        var regex = new Regex(Regex.Escape("""fix {"code":"ok"} bridge <r><a id='7'"""));

        var highlighted = Enumerable.Range(0, model.Count).SelectMany(line =>
            model.GetOriginalHighlightRanges(line, false, regex).Select(range =>
                model[line].Span.Slice(range.start, range.length).Trim().ToString())).ToArray();

        CollectionAssert.AreEqual(new[] { "fix {", "\"code\": \"ok\"", "} bridge", "<r>", "<a id=\"7\"" },
            highlighted, string.Join(" | ", highlighted));
    }
}
