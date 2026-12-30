using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests
{
    [TestClass]
    public class TextModelTests
    {
        private const string Json = "{\"a\":1,\"b\":[1,2]}";

        [TestMethod]
        [DataRow("", "")]
        [DataRow("message \t\r\n", "message")]
        public void ShortSingleLineRetainsItsTrimmedDisplay(string source, string expected)
        {
            var model = new TextModel(1, source);

            Assert.AreEqual(1, model.Count);
            Assert.AreEqual(expected, model[0].ToString());
            Assert.IsNull(model.CollapsibleRanges);
        }

        [TestMethod]
        public void ShortPlainTextKeepsAWhitespaceOnlySecondVisualLine()
        {
            var model = new TextModel(1, "message\n  ");

            Assert.AreEqual(2, model.Count);
            Assert.AreEqual("  ", model[1].ToString());
        }

        [TestMethod]
        public void CollapsedTailOfManyLinesIsCopiedFully()
        {
            var lines = Enumerable.Range(0, 50).Select(i => $"line {i}").ToArray();
            var model = new TextModel(1, string.Join("\n", lines));
            Assert.IsNotNull(model.CollapsibleRanges);

            var collapsed = model.CollapsibleRanges!.Select(r => r.start).ToHashSet();
            var displayed = model.GetDisplayedText(collapsed);

            Assert.IsFalse(displayed.Contains(">>>"), displayed);
            StringAssert.Contains(displayed, "line 49");
            StringAssert.Contains(displayed, "line 25");
        }

        [TestMethod]
        public void PlainTextWithManyLinesKeepsItsLastLine()
        {
            const int lineCount = 50_000;
            var source = string.Concat(Enumerable.Repeat("line\n", lineCount - 1)) + "last";
            var model = new TextModel(1, source);

            Assert.AreEqual(lineCount, model.Count);
            var range = model.CollapsibleRanges!.Single();
            Assert.AreEqual(lineCount - range.start, range.length);
            Assert.AreEqual("last", model[lineCount - 1].ToString());
        }

        [TestMethod]
        public void DisplayedTextOfLongSingleLineIsNotTruncated()
        {
            var source = new string('x', 200_000);
            var model = new TextModel(1, source);

            Assert.AreEqual(source, model.GetDisplayedText(null));
        }

        [TestMethod]
        [DataRow(4096, 1)]
        [DataRow(4097, 2)]
        [DataRow(10000, 3)]
        [DataRow(100000, 25)]
        public void LongSingleLineIsWrappedIntoVisualLines(int length, int expectedVisualLines)
        {
            var options = new TextOptions(ViewSettings.ViewBigLine.Break, 4096);
            var source = new string('a', length);
            var model = new TextModel(1, source, false, options);

            Assert.AreEqual(expectedVisualLines, model.Count);

            for (var i = 0; i < model.Count; i++)
                Assert.IsTrue(model[i].Length <= 4096, $"Visual line {i} is too long.");

            Assert.AreEqual(source, model.GetDisplayedText(null));
        }

        [TestMethod]
        public void LongLineInsideMultiLineMessageIsWrapped()
        {
            var options = new TextOptions(ViewSettings.ViewBigLine.Break, 4096);
            var source = "first\n" + new string('b', 5000) + "\nlast";
            var model = new TextModel(1, source, false, options);

            Assert.AreEqual(4, model.Count);
            Assert.AreEqual("first", model[0].ToString());
            Assert.AreEqual(new string('b', 4096), model[1].ToString());
            Assert.AreEqual(new string('b', 904), model[2].ToString());
            Assert.AreEqual("last", model[3].ToString());
            StringAssert.Contains(model.GetDisplayedText(null), new string('b', 5000));
        }

        [TestMethod]
        public void WrappedSingleLineDoesNotCollapseItsVisualLines()
        {
            var options = new TextOptions(ViewSettings.ViewBigLine.Break, 4096);
            var model = new TextModel(1, new string('a', 100000), false, options);

            Assert.AreEqual(25, model.Count);
            Assert.IsNull(model.CollapsibleRanges);
        }

        [TestMethod]
        public void BigLineSizeChangeReWrapsSingleLine()
        {
            var options = new TextOptions(ViewSettings.ViewBigLine.Break, 5000);
            Assert.AreEqual(2, new TextModel(1, new string('a', 10000), false, options).Count);
            Assert.AreEqual(1, new TextModel(2, new string('a', 4097), false, options).Count);
        }

        [TestMethod]
        public void DisplayedTextOfLongMultiLineIsNotTruncated()
        {
            var longLine = new string('y', 200_000);
            var source = "first\n" + longLine + "\nlast";
            var model = new TextModel(1, source);

            var displayed = model.GetDisplayedText(null);

            StringAssert.Contains(displayed, longLine);
            Assert.IsFalse(displayed.Contains("..."));
            StringAssert.StartsWith(displayed, "first");
            StringAssert.EndsWith(displayed, "last");
        }

        [TestMethod]
        public void ExpandedJsonIsIndented()
        {
            var model = new TextModel(1, Json);

            var displayed = model.GetDisplayedText(new HashSet<int>());

            StringAssert.Contains(displayed, "\"a\": 1");
            StringAssert.Contains(displayed, "\"b\": [");
        }

        [TestMethod]
        public void XmlInsideJsonStringIsIndented()
        {
            const string source = "{\"payload\":\"<root><item id=\\\"1\\\"><name>a</name></item></root>\"}";

            var displayed = new TextModel(1, source).GetDisplayedText(null);

            StringAssert.Contains(displayed, "\"payload\": \"<root>");
            StringAssert.Contains(displayed, "    <item id=\\\"1\\\">");
            StringAssert.Contains(displayed, "      <name>a</name>");
        }

        [TestMethod]
        public void XmlInsideJsonStringHasCollapsibleElements()
        {
            const string source = "{\"payload\":\"<root><item id=\\\"1\\\"><name>a</name></item></root>\"}";
            var model = new TextModel(1, source);

            var xmlRootLine = Enumerable.Range(0, model.Count).Single(i => model[i].ToString().Contains("<root>"));
            var xmlItemLine = Enumerable.Range(0, model.Count).Single(i => model[i].ToString().Contains("<item"));

            Assert.AreEqual(3, model.CollapsibleRanges!.Count);
            var xmlRoot = model.CollapsibleRanges.Single(r => r.start == xmlRootLine && r.length > 1);
            var xmlItem = model.CollapsibleRanges.Single(r => r.start == xmlItemLine && r.length > 1);

            var collapsedRoot = model.GetDisplayedText(new HashSet<int> { xmlRoot.start });
            StringAssert.Contains(collapsedRoot,
                "\"payload\": \"<root><item id=\\\"1\\\"><name>a</name></item></root>\"");

            var collapsedItem = model.GetDisplayedText(new HashSet<int> { xmlItem.start });
            StringAssert.Contains(collapsedItem, "<item id=\\\"1\\\"><name>a</name></item>");
            StringAssert.Contains(collapsedItem, Environment.NewLine + "  </root>");
        }

        [TestMethod]
        public void XmlLikeTextInsideJsonCommentDoesNotGetFolding()
        {
            const string source = "{\"a\":1, /* <root>\n<item>value</item>\n</root> */ \"b\":2}";

            var model = new TextModel(1, source);

            Assert.AreEqual(1, model.CollapsibleRanges!.Count);
        }

        [TestMethod]
        [DataRow("{\"payload\":\"<ok><item>1</item></ok>\\n<root>\\n<item>value\\n</root>\"}")]
        [DataRow("{\"payload\":\"<ok><item>1</item></ok>\\n<a>\\ntext\\n</a>\"}")]
        public void OnlyValidatedXmlInsideJsonStringGetsFolding(string source)
        {
            var model = new TextModel(1, source);

            Assert.AreEqual(2, model.CollapsibleRanges!.Count);
        }

        [TestMethod]
        public void XmlInsideJsonStringPreservesLiteralBackslashN()
        {
            const string source = "{\"payload\":\"literal \\\\n before <root><item>value</item></root> literal \\\\n after\"}";

            var displayed = new TextModel(1, source).GetDisplayedText(null);

            StringAssert.Contains(displayed, "literal \\\\n before <root>");
            StringAssert.Contains(displayed, "</root> literal \\\\n after");
        }

        [TestMethod]
        public void XmlInsideJsonStringSupportsUnicodeAndMultipleValues()
        {
            const string source = "{\"first\":\"<root><item>Алиса 😀</item></root>\",\"second\":\"<root><item>東京</item></root>\"}";

            var displayed = new TextModel(1, source).GetDisplayedText(null);

            StringAssert.Contains(displayed, "<item>Алиса \\uD83D\\uDE00</item>");
            StringAssert.Contains(displayed, "<item>東京</item>");
            Assert.IsTrue(displayed.IndexOf("<item>Алиса \\uD83D\\uDE00</item>", StringComparison.Ordinal) <
                          displayed.IndexOf("<item>東京</item>", StringComparison.Ordinal));
        }

        [TestMethod]
        public void XmlInsideJsonStringSupportsCommentsAndTrailingCommas()
        {
            const string source = "{\"payload\":\"<root><item>1</item></root>\", /* note */ \"enabled\":true,}";

            var displayed = new TextModel(1, source).GetDisplayedText(null);

            StringAssert.Contains(displayed, Environment.NewLine + "      <item>1</item>");
            StringAssert.Contains(displayed, "/* note */");
        }

        [TestMethod]
        [DataRow("{\"<root><item>1</item></root>\":\"value\"}")]
        [DataRow("{\"payload\":\"<root><item>unfinished</root>\"}")]
        [DataRow("{\"payload\":\"<a>text</a>\"}")]
        public void XmlInsideJsonStringRejectsPropertyNamesMalformedAndChildlessXml(string source)
        {
            var model = new TextModel(1, source);

            Assert.AreEqual(1, model.CollapsibleRanges!.Count);
        }

        [TestMethod]
        public void XmlInsideJsonStringKeepsDeclarationAndCdata()
        {
            const string source = "{\"payload\":\"<?xml version=\\\"1.0\\\"?><root><item><![CDATA[<raw>]]></item></root>\"}";

            var displayed = new TextModel(1, source).GetDisplayedText(null);

            StringAssert.Contains(displayed, "<?xml version=\\\"1.0\\\"?>");
            StringAssert.Contains(displayed, "<![CDATA[<raw>]]>");
        }

        [TestMethod]
        public void OriginalTextAndHighlightPreserveJsonWithEmbeddedXml()
        {
            const string source = "{\"payload\":\"<root><item id = '1'><name>a</name></item></root>\",\"alpha\" : 1}";
            var model = new TextModel(1, source, true, TextOptions.Default);

            AssertOriginalText(source, "id=\\\"1\\\"", "id = '1'");
            AssertOriginalText(source, "\"alpha\": 1", "\"alpha\" : 1");

            var regex = new Regex("id = '1'|\"alpha\" : 1");
            var matches = Enumerable.Range(0, model.Count)
                .SelectMany(i => model.GetOriginalHighlightRanges(i, false, regex)
                    .Select(r => model[i].ToString().Substring(r.start, r.length)))
                .ToList();
            CollectionAssert.AreEquivalent(new[] { "id=\\\"1\\\"", "\"alpha\": 1" }, matches);
        }

        [TestMethod]
        public void CollapsedOuterJsonIsInlined()
        {
            var model = new TextModel(1, Json);
            Assert.IsNotNull(model.CollapsibleRanges);

            var root = model.CollapsibleRanges!.OrderByDescending(r => r.length).First();

            var displayed = model.GetDisplayedText(new HashSet<int> { root.start });

            StringAssert.Contains(displayed, "\"a\": 1");
            StringAssert.Contains(displayed, "\"b\": [1,2]");
            Assert.IsFalse(displayed.Contains('\n'), $"Expected inline json but got: {displayed}");
        }

        [TestMethod]
        public void CollapsedOuterJsonArrayIsInlined()
        {
            const string source = "[{\"k\":1},{\"k\":2},{\"k\":3}]";
            var model = new TextModel(1, source);
            Assert.IsNotNull(model.CollapsibleRanges);

            var root = model.CollapsibleRanges!.OrderByDescending(r => r.length).First();
            var displayed = model.GetDisplayedText(new HashSet<int> { root.start });

            Assert.IsFalse(displayed.Contains('\n'), $"Expected inline json array but got: {displayed}");
            StringAssert.Contains(displayed, "\"k\": 1");
            StringAssert.Contains(displayed, "\"k\": 2");
            StringAssert.Contains(displayed, "\"k\": 3");
        }

        [TestMethod]
        public void CollapsedInnerJsonIsInlined()
        {
            var model = new TextModel(1, Json);
            Assert.IsNotNull(model.CollapsibleRanges);

            var inner = model.CollapsibleRanges!.OrderBy(r => r.length).First();

            var displayed = model.GetDisplayedText(new HashSet<int> { inner.start });

            StringAssert.Contains(displayed, "\"b\": [1,2]");
            StringAssert.Contains(displayed, "\"a\": 1");
        }

        [TestMethod]
        [DataRow("{\"error\":\"division by ] zero\"}")]
        [DataRow("{\"arr\":\"a [ b\"}")]
        [DataRow("{\"message\":\"{\"}")]
        [DataRow("{\"message\":\"}\"}")]
        [DataRow("[\"]\",\"other\"]")]
        [DataRow("[\"[\",\"other\"]")]
        public void JsonWithBracketsInsideStringValuesDoesNotThrow(string source)
        {
            var model = new TextModel(1, source);

            Assert.IsNotNull(model.CollapsibleRanges);
            Assert.AreEqual(1, model.CollapsibleRanges.Count);
        }

        [TestMethod]
        [DataRow("{\"error\":\"quote \\\" then ] bracket\"}")]
        [DataRow("{\"a\":1, // comment with ] bracket\n\"b\":2}")]
        [DataRow("{\"a\":1, /* [ in block comment */ \"b\":2}")]
        [DataRow("{\"url\":\"http://x/*y*/\",\"a\":1}")]
        [DataRow("{\"a\":1, /* comment */ \"b\":2}")]
        [DataRow("{\"a\":1, // comment\n\"b\":2}")]
        [DataRow("{\"a\":1, /* } [ */ \"b\":2}")]
        [DataRow("{\"a\":1, // } [\n\"b\":2}")]
        [DataRow("{\"a\":\"he said \\\"hi\\\"\",\"b\":1}")]
        public void JsonBracketsInsideEscapedStringsAndCommentsAreIgnored(string source)
        {
            var model = new TextModel(1, source);

            Assert.IsNotNull(model.CollapsibleRanges);
            Assert.AreEqual(1, model.CollapsibleRanges.Count);
        }

        [TestMethod]
        [DataRow("\n")]
        [DataRow("\r\n")]
        [DataRow("\r")]
        public void JsonLineCommentKeepsTheFollowingArrayFoldable(string newline)
        {
            var source = "{\"a\":1, // ignore } ]" + newline + "\"b\":[1,2]}";
            var model = new TextModel(1, source);

            Assert.IsNotNull(model.CollapsibleRanges);
            Assert.AreEqual(2, model.CollapsibleRanges.Count);
            StringAssert.Contains(model.GetDisplayedText(null), "// ignore } ]" + Environment.NewLine + "    \"b\": [");
        }

        [TestMethod]
        public void WholeLineAndMessageComponentHaveSameCollapsibleStarts()
        {
            const string prefix = "2024-01-01 10:00:00 INF app ";
            const string json = "{\"a\":{\"b\":1,\"c\":2}}";
            var whole = new TextModel(1, prefix + json);
            var component = new TextModel(2, json);

            CollectionAssert.AreEqual(
                whole.CollapsibleRanges!.Select(r => r.start).ToList(),
                component.CollapsibleRanges!.Select(r => r.start).ToList());
        }

        [TestMethod]
        public void NullFoldingStateKeepsExpandedJson()
        {
            var model = new TextModel(1, Json);

            var displayed = model.GetDisplayedText(null);

            StringAssert.Contains(displayed, "\"a\": 1");
        }
        [TestMethod]
        [DataRow("{\"key\":\"value\"}", "\"key\": \"value\"", "\"key\":\"value\"")]
        [DataRow("{\"key\" : \"a  b\"}", "\"key\": \"a  b\"", "\"key\" : \"a  b\"")]
        [DataRow("{\"a\":1, /* keep  spaces */ \"b\":2}", "\"b\": 2", "\"b\":2")]
        public void OriginalJsonTextPreservesSourceWhitespace(string source, string displayedTerm, string expected)
        {
            AssertOriginalText(source, displayedTerm, expected);
        }

        [TestMethod]
        public void OriginalJsonTextUsesOccurrencePositionForDuplicateKeys()
        {
            AssertOriginalText("{\"a\":1,\"a\":2}", "\"a\": 1", "\"a\":1");
            AssertOriginalText("{\"a\":1,\"a\":2}", "\"a\": 2", "\"a\":2");
        }

        [TestMethod]
        public void OriginalJsonTextUsesCorrectInlineFragment()
        {
            AssertOriginalText("before {\"a\":1} middle {\"b\":2} after", "\"b\": 2", "\"b\":2");
        }

        [TestMethod]
        public void OriginalJsonTextSupportsCollapsedSubstitution()
        {
            var model = new TextModel(1, Json, true, TextOptions.Default);
            var root = model.CollapsibleRanges!.OrderByDescending(r => r.length).First();
            var collapsed = model.GetCollapsedTextSubstitution(root.start).ToString();
            const string displayedTerm = "\"a\": 1";
            var start = collapsed.IndexOf(displayedTerm, StringComparison.Ordinal);

            Assert.IsTrue(model.TryGetOriginalText(root.start, start, displayedTerm.Length, true, out var original));
            Assert.AreEqual("\"a\":1", original);
        }

        [TestMethod]
        [DataRow("{\"a\":1,}")]
        [DataRow("{\"a\":\"\\u0061\"}")]
        public void OriginalJsonTextRejectsNonWhitespaceChanges(string source)
        {
            var model = new TextModel(1, source, true, TextOptions.Default);
            const string displayedTerm = "\"a\": ";
            var line = model[1].ToString();
            var start = line.IndexOf(displayedTerm, StringComparison.Ordinal);
            Assert.IsTrue(start >= 0);

            Assert.IsFalse(model.TryGetOriginalText(1, start, line.TrimEnd().Length - start, false, out _));
        }

        [TestMethod]
        public void OriginalXmlTextAndHighlightPreserveSourceWhitespace()
        {
            const string source = "<root><item id = '1'><name>a</name></item></root>";
            var model = new TextModel(1, source, true, TextOptions.Default);
            var line = model[1].ToString();
            var start = line.IndexOf("id=\"1\"", StringComparison.Ordinal);

            Assert.IsTrue(model.TryGetOriginalText(1, start, "id=\"1\"".Length, false, out var original));
            Assert.AreEqual("id = '1'", original);

            var range = model.GetOriginalHighlightRanges(1, false, new Regex("id = '1'")).Single();
            Assert.AreEqual(start, range.start);
            Assert.AreEqual("id=\"1\"".Length, range.length);
        }

        [TestMethod]
        public void OriginalXmlHighlightProjectsCollapsedWildcards()
        {
            const string source = "<root><item id = '1'><name>a</name></item></root>";
            var model = new TextModel(1, source, true, TextOptions.Default);
            var root = model.CollapsibleRanges!.OrderByDescending(r => r.length).First();

            var ranges = model.GetOriginalHighlightRanges(root.start, true,
                new Regex("<item.*<name>a</name>"));

            Assert.IsTrue(ranges.Any(r => r.isWildcard));
            Assert.IsTrue(ranges.Any(r => !r.isWildcard));
        }

        [TestMethod]
        public void OriginalHighlightCrossesJsonPlainTextAndXml()
        {
            const string source = "prefix {\"alpha\":1} middle <root><item id = '1'/></root> suffix";
            var model = new TextModel(1, source, true, TextOptions.Default);
            var regex = new Regex("\"alpha\":1.*id = '1'");

            var ranges = Enumerable.Range(0, model.Count)
                .SelectMany(i => model.GetOriginalHighlightRanges(i, false, regex)).ToList();

            Assert.IsTrue(ranges.Any(r => r.isWildcard));
            Assert.IsTrue(ranges.Any(r => !r.isWildcard));
        }

        [TestMethod]
        public void OriginalTextMappingRequiresStructuredSourceAndOptIn()
        {
            var disabled = new TextModel(1, Json);
            Assert.IsFalse(disabled.TryGetOriginalText(1, 2, 5, false, out _));

            var plain = new TextModel(1, "plain text", true, TextOptions.Default);
            Assert.IsFalse(plain.TryGetOriginalText(0, 0, 5, false, out _));
        }

        [TestMethod]
        public void OriginalJsonHighlightProjectsRawWhitespace()
        {
            const string source = "{\"alpha\" : \"two  words\"}";
            var model = new TextModel(1, source, true, TextOptions.Default);
            var regex = new Regex(Regex.Escape("\"alpha\" : \"two  words\""));
            var line = model[1].ToString();
            const string displayed = "\"alpha\": \"two  words\"";

            var range = model.GetOriginalHighlightRanges(1, false, regex).Single();

            Assert.AreEqual(line.IndexOf(displayed, StringComparison.Ordinal), range.start);
            Assert.AreEqual(displayed.Length, range.length);
        }

        [TestMethod]
        public void OriginalJsonHighlightProjectsMultilineAndCollapsedMatches()
        {
            const string source = "{\"alpha\":1,\"beta\":[2,3]}";
            var model = new TextModel(1, source, true, TextOptions.Default);
            var regex = new Regex("\"alpha\":1.*\"beta\":\\[2,3\\]");

            var expandedCount = Enumerable.Range(0, model.Count)
                .Sum(i => model.GetOriginalHighlightRanges(i, false, regex).Count);
            Assert.IsTrue(expandedCount >= 3, $"Expanded ranges: {expandedCount}");

            var root = model.CollapsibleRanges!.OrderByDescending(r => r.length).First();
            var collapsedRanges = model.GetOriginalHighlightRanges(root.start, true, regex);
            Assert.IsTrue(collapsedRanges.Count >= 3, $"Collapsed ranges: {collapsedRanges.Count}");
            Assert.IsTrue(collapsedRanges.All(r => r.length > 0));
            Assert.IsTrue(collapsedRanges.Any(r => r.isWildcard));
        }

        [TestMethod]
        public void OriginalJsonHighlightUsesCorrectInlineFragment()
        {
            var model = new TextModel(1, "before {\"alpha\":1} middle {\"beta\":2} after", true, TextOptions.Default);
            var regex = new Regex(Regex.Escape("\"beta\":2"));

            var matches = Enumerable.Range(0, model.Count)
                .SelectMany(i => model.GetOriginalHighlightRanges(i, false, regex)
                    .Select(r => model[i].ToString().Substring(r.start, r.length)))
                .ToList();

            CollectionAssert.AreEqual(new[] { "\"beta\": 2" }, matches);
        }

        [TestMethod]
        public void OriginalJsonHighlightRejectsInvalidOrEmptyMappings()
        {
            foreach (var source in new[] { "{\"a\":1,}", "{\"a\":\"\\u0061\"}" })
            {
                var model = new TextModel(1, source, true, TextOptions.Default);
                var regex = new Regex("1|a");
                Assert.IsTrue(Enumerable.Range(0, model.Count)
                    .All(i => model.GetOriginalHighlightRanges(i, false, regex).Count == 0));
            }

            var disabled = new TextModel(1, Json);
            Assert.AreEqual(0, disabled.GetOriginalHighlightRanges(1, false, new Regex("a")).Count);

            var whitespace = new TextModel(1, "{\"a\" : 1}", true, TextOptions.Default);
            Assert.IsTrue(Enumerable.Range(0, whitespace.Count)
                .All(i => whitespace.GetOriginalHighlightRanges(i, false, new Regex(" +")).Count == 0));
            Assert.IsTrue(Enumerable.Range(0, whitespace.Count)
                .All(i => whitespace.GetOriginalHighlightRanges(i, false, new Regex("(?=1)")).Count == 0));
        }

        private static void AssertOriginalText(string source, string displayedTerm, string expected)
        {
            var model = new TextModel(1, source, true, TextOptions.Default);
            for (var i = 0; i < model.Count; i++)
            {
                var line = model[i].ToString();
                var start = line.IndexOf(displayedTerm, StringComparison.Ordinal);
                if (start < 0) continue;

                Assert.IsTrue(model.TryGetOriginalText(i, start, displayedTerm.Length, false, out var original));
                Assert.AreEqual(expected, original);
                return;
            }

            Assert.Fail($"Displayed term not found: {displayedTerm}");
        }

        private const string Xml = "<root><item id=\"1\"><name>a</name></item><item id=\"2\" /></root>";

        [TestMethod]
        public void ExpandedXmlIsIndented()
        {
            var model = new TextModel(1, "request " + Xml);

            var displayed = model.GetDisplayedText(new HashSet<int>());

            StringAssert.StartsWith(displayed, "request <root>");
            StringAssert.Contains(displayed, "  <item id=\"1\">");
            StringAssert.Contains(displayed, "    <name>a</name>");
            StringAssert.Contains(displayed, "  <item id=\"2\" />");
        }

        [TestMethod]
        public void XmlHasCollapsibleRangesForElementsWithChildren()
        {
            var model = new TextModel(1, Xml);
            Assert.IsNotNull(model.CollapsibleRanges);

            CollectionAssert.AreEquivalent(
                new List<(int start, int length)> { (0, 6), (1, 3) },
                model.CollapsibleRanges);
        }

        [TestMethod]
        public void CollapsedOuterXmlIsInlined()
        {
            var model = new TextModel(1, Xml);
            Assert.IsNotNull(model.CollapsibleRanges);

            var root = model.CollapsibleRanges!.OrderByDescending(r => r.length).First();

            var displayed = model.GetDisplayedText(new HashSet<int> { root.start });

            Assert.AreEqual(Xml, displayed);
        }

        [TestMethod]
        public void JsonAndXmlInOneLineAreBothFormatted()
        {
            var model = new TextModel(1, "{\"a\":{\"b\":1}} " + Xml);
            Assert.IsNotNull(model.CollapsibleRanges);

            var displayed = model.GetDisplayedText(new HashSet<int>());

            StringAssert.Contains(displayed, "\"b\": 1");
            StringAssert.Contains(displayed, "    <name>a</name>");
        }

        [TestMethod]
        public void TextWithoutXmlStaysPlain()
        {
            var model = new TextModel(1, "List<int> a < b");

            Assert.IsNull(model.CollapsibleRanges);
            Assert.AreEqual("List<int> a < b", model.GetDisplayedText(null));
        }

        [TestMethod]
        public void PlainTailUsesConfiguredLimit()
        {
            var source = string.Join("\n", Enumerable.Range(0, 30).Select(i => $"line {i}"));
            var model = new TextModel(1, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 5));

            CollectionAssert.AreEqual(new List<(int start, int length)> { (5, 25) }, model.CollapsibleRanges);
            Assert.AreEqual(LogGrokX.Localization.Strings.Format("MoreLines", 25),
                model.GetCollapsedTextPreview(5, 100).ToString());
        }

        [TestMethod]
        public void PlainRecordWithLimitPlusOneSourceLinesDoesNotCollapse()
        {
            var source = string.Join("\n", Enumerable.Range(0, 6).Select(i => $"line {i}"));
            var model = new TextModel(1, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 5));

            Assert.IsNull(model.CollapsibleRanges);
        }

        [TestMethod]
        [DataRow(int.MaxValue)]
        [DataRow(50)]
        public void PlainTailNeverCollapsesAtOrAboveRecordLength(int limit)
        {
            var source = string.Join("\n", Enumerable.Range(0, 50).Select(i => $"line {i}"));
            var model = new TextModel(1, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, limit));

            Assert.IsNull(model.CollapsibleRanges);
        }

        [TestMethod]
        public void DefaultTextOptionsCollapsesPlainTextAtTwenty()
        {
            var source = string.Join("\n", Enumerable.Range(0, 30).Select(i => $"line {i}"));
            var model = new TextModel(1, source, false, default(TextOptions));

            CollectionAssert.AreEqual(new List<(int start, int length)> { (20, 10) }, model.CollapsibleRanges);
            Assert.AreEqual(LogGrokX.Localization.Strings.Format("MoreLines", 10),
                model.GetCollapsedTextPreview(20, 100).ToString());
        }

        [TestMethod]
        public void WrappedPlainTailCountsSourceLinesForThresholdAndVisualLinesForDisplay()
        {
            var options = new TextOptions(ViewSettings.ViewBigLine.Break, 10, 5);
            var sixSourceLines = new string('x', 25) + "\n" + string.Join("\n", Enumerable.Range(0, 5).Select(i => $"line {i}"));
            var noCollapse = new TextModel(1, sixSourceLines, false, options);
            Assert.IsNull(noCollapse.CollapsibleRanges);
            Assert.IsTrue(noCollapse.Count > 6);

            var sevenSourceLines = sixSourceLines + "\nline 5";
            var model = new TextModel(1, sevenSourceLines, false, options);
            Assert.IsTrue(model.Count > 7);
            var range = model.CollapsibleRanges!.Single();
            Assert.AreEqual(5, range.start);
            Assert.AreEqual(model.Count - 5, range.length);
            Assert.AreEqual(LogGrokX.Localization.Strings.Format("MoreLines", model.Count - 5),
                model.GetCollapsedTextPreview(range.start, 100).ToString());
        }

        [TestMethod]
        public void JsonlTailStartsAtValueBoundaryAndShowsLimitVisibleLines()
        {
            var source = Jsonl(50);
            var options = new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 20);
            var structural = new TextModel(1, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, int.MaxValue));
            var model = new TextModel(2, source, false, options);
            var expected = ExpectedTail(structural, 20);

            Assert.AreEqual(20, expected.VisiblePosition);
            var tail = model.CollapsibleRanges!.Where(range => range.start == expected.Start).ToList();
            Assert.AreEqual(1, tail.Count);
            Assert.AreEqual(model.Count - expected.Start, tail[0].length);
            Assert.AreEqual(LogGrokX.Localization.Strings.Format("MoreLines", model.Count - expected.Start),
                model.GetCollapsedTextPreview(expected.Start, 100).ToString());
            Assert.AreEqual(21, CountVisibleDefaultCollapsed(model));
        }

        [TestMethod]
        public void JsonlTailSkipsToNextValueWhenLimitFallsOnPlainLine()
        {
            var source = string.Join("\n", Enumerable.Range(0, 10).Select(i =>
                i == 0 ? "{\"v0\":0}" : $"plain {i - 1}\n{{\"v{i}\":{i}}}"));
            var structural = new TextModel(1, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, int.MaxValue));
            var model = new TextModel(2, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 1));
            var expected = ExpectedTail(structural, 1);

            Assert.IsTrue(expected.VisiblePosition > 1, $"{expected.VisiblePosition}");
            Assert.AreEqual(FragmentStartLines(structural)[1], expected.Start);
            var tail = model.CollapsibleRanges!.Where(range => range.start == expected.Start).ToList();
            Assert.AreEqual(1, tail.Count);
            Assert.AreEqual(model.Count - expected.Start, tail[0].length);
            Assert.AreEqual(LogGrokX.Localization.Strings.Format("MoreLines", model.Count - expected.Start),
                model.GetCollapsedTextPreview(expected.Start, 100).ToString());
            Assert.AreEqual(expected.VisiblePosition + 1, CountVisibleDefaultCollapsed(model));
        }

        [TestMethod]
        public void JsonlRecordWithLimitPlusOneVisibleLinesHasNoTail()
        {
            var source = Jsonl(3);
            var structural = new TextModel(1, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, int.MaxValue));
            var model = new TextModel(2, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 2));

            Assert.AreEqual(3, CountVisibleDefaultCollapsed(structural));
            CollectionAssert.AreEquivalent(structural.CollapsibleRanges, model.CollapsibleRanges);
        }

        [TestMethod]
        public void SingleLargeJsonDoesNotGetTailAndExpandsFully()
        {
            var source = "{" + string.Join(",", Enumerable.Range(0, 100).Select(i => $"\"k{i}\":{i}")) + "}";
            var options = new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 1);
            var structural = new TextModel(1, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, int.MaxValue));
            var model = new TextModel(2, source, false, options);

            Assert.IsTrue(model.Count > 100);
            CollectionAssert.AreEquivalent(structural.CollapsibleRanges, model.CollapsibleRanges);
            StringAssert.Contains(model.GetDisplayedText(null), "\"k99\": 99");
            Assert.IsFalse(model.CollapsibleRanges!.Any(range =>
                model.GetCollapsedTextPreview(range.start, 100).ToString().Contains(">>>")));
        }

        [TestMethod]
        public void SingleMinifiedJsonDoesNotGetTailAndExpandsFully()
        {
            var source = "{\"a\":{\"b\":{\"c\":{\"d\":{\"e\":1}}}},\"arr\":[1,2,3,4]}";
            var structural = new TextModel(1, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, int.MaxValue));
            var model = new TextModel(2, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 1));

            CollectionAssert.AreEquivalent(structural.CollapsibleRanges, model.CollapsibleRanges);
            var displayed = model.GetDisplayedText(null);
            StringAssert.Contains(displayed, "\"e\": 1");
            StringAssert.Contains(displayed, "4");
            Assert.IsFalse(model.CollapsibleRanges!.Any(range =>
                model.GetCollapsedTextPreview(range.start, 100).ToString().Contains(">>>")));
        }

        [TestMethod]
        public void SingleXmlFragmentDoesNotGetTail()
        {
            var source = "<root>" + string.Concat(Enumerable.Range(0, 40).Select(i => $"<item>{i}</item>")) + "</root>";
            var structural = new TextModel(1, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, int.MaxValue));
            var model = new TextModel(2, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 1));

            Assert.IsTrue(model.Count > 40);
            CollectionAssert.AreEquivalent(structural.CollapsibleRanges, model.CollapsibleRanges);
        }

        [TestMethod]
        public void JsonlCollapsedTailAndExpandedHiddenLinesDontMapMarkerToHiddenText()
        {
            var source = Jsonl(30);
            var model = new TextModel(1, source, true, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 5));
            var tailStart = model.CollapsibleRanges!.Single(range =>
                range.start + range.length == model.Count &&
                model.GetCollapsedTextPreview(range.start, 100).ToString().Contains(">>>")).start;
            var preview = model.GetCollapsedTextPreview(tailStart, 100).ToString();
            Assert.IsFalse(model.TryGetOriginalText(tailStart, 0, preview.Length, true, out _));
            Assert.IsEmpty(model.GetOriginalHighlightRanges(tailStart, true, new Regex(Regex.Escape("\"v29\":29"))));

            var expandedLine = Enumerable.Range(0, model.Count).Single(i =>
                model[i].ToString().Contains("\"v29\": 29", StringComparison.Ordinal));
            var expandedText = model[expandedLine].ToString();
            const string displayedTerm = "\"v29\": 29";
            var start = expandedText.IndexOf(displayedTerm, StringComparison.Ordinal);
            Assert.IsTrue(model.TryGetOriginalText(expandedLine, start, displayedTerm.Length, false, out var original));
            Assert.AreEqual("\"v29\":29", original);
            var highlights = model.GetOriginalHighlightRanges(expandedLine, false, new Regex(Regex.Escape("\"v29\":29")));
            Assert.IsTrue(highlights.Any(range => range.start == start && range.length == displayedTerm.Length));
        }

        [TestMethod]
        public void JsonlTailMarkerIsSetWhenBoundaryFragmentRangeMatchesTailLength()
        {
            var source = string.Join("\n",
                "{\"a\":1}", "plain 1", "plain 2", "{\"b\":{\"c\":[1,2]}}");
            var structural = new TextModel(1, source, false,
                new TextOptions(ViewSettings.ViewBigLine.Break, 9728, int.MaxValue));
            var model = new TextModel(2, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 1));
            var tail = model.CollapsibleRanges!.Single(range =>
                model.GetCollapsedTextPreview(range.start, 100).ToString().Contains(">>>"));
            var structuralRange = structural.CollapsibleRanges!.Single(range => range.start == tail.start);
            Assert.AreEqual(structural.Count - tail.start, structuralRange.length);
            Assert.AreEqual(tail.length, structuralRange.length);
            Assert.AreEqual(LogGrokX.Localization.Strings.Format("MoreLines", tail.length),
                model.GetCollapsedTextPreview(tail.start, 100).ToString());
            StringAssert.Contains(model.GetCollapsedTextSubstitution(tail.start).ToString(), "\"b\": {");
        }

        [TestMethod]
        public void JsonlTailReplacesBoundaryValueOuterRangeAndKeepsInnerRanges()
        {
            var source = string.Join("\n", Enumerable.Range(0, 10).Select(i => $"{{\"items\":[{i}, {i + 1}]}}"));
            var options = new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 2);
            var structural = new TextModel(1, source, false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, int.MaxValue));
            var model = new TextModel(2, source, false, options);
            var expected = ExpectedTail(structural, 2);
            var boundaryStart = expected.Start;
            var outer = structural.CollapsibleRanges!.Where(range => range.start == boundaryStart).ToList();
            Assert.AreEqual(1, outer.Count);
            Assert.IsTrue(outer[0].length < model.Count - boundaryStart);

            var atStart = model.CollapsibleRanges!.Where(range => range.start == boundaryStart).ToList();
            Assert.AreEqual(1, atStart.Count);
            Assert.AreEqual(model.Count - boundaryStart, atStart[0].length);
            var inner = model.CollapsibleRanges!
                .Where(range => range.start > boundaryStart && range.start + range.length <= model.Count)
                .OrderBy(range => range.start)
                .ToList();
            Assert.IsTrue(inner.Count > 0);
            var innerRange = inner[0];
            Assert.IsTrue(model.GetCollapsedTextPreview(innerRange.start, 100).Length > 0);
            var expandedTail = model.GetDisplayedText(new HashSet<int> { innerRange.start });
            StringAssert.Contains(expandedTail, "\"items\"");
        }

        [TestMethod]
        public void CollapsedTailCopyContainsHiddenValuesWithoutMarkerForPlainAndJsonl()
        {
            var jsonlModel = new TextModel(1, Jsonl(20), false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 3));
            var jsonlCollapsed = jsonlModel.CollapsibleRanges!.Select(range => range.start).ToHashSet();
            var jsonlDisplayed = jsonlModel.GetDisplayedText(jsonlCollapsed);
            StringAssert.Contains(jsonlDisplayed, "\"v19\": 19");
            StringAssert.Contains(jsonlDisplayed, "}" + Environment.NewLine + "{");
            Assert.IsFalse(jsonlDisplayed.Contains(">>>"), jsonlDisplayed);
            Assert.IsFalse(jsonlDisplayed.Contains(LogGrokX.Localization.Strings.Get("MoreLines").Split('{')[0].Trim()),
                jsonlDisplayed);

            var plainModel = new TextModel(2, string.Join("\n", Enumerable.Range(0, 30).Select(i => $"line {i}")),
                false, new TextOptions(ViewSettings.ViewBigLine.Break, 9728, 5));
            var plainCollapsed = plainModel.CollapsibleRanges!.Select(range => range.start).ToHashSet();
            var plainDisplayed = plainModel.GetDisplayedText(plainCollapsed);
            StringAssert.Contains(plainDisplayed, "line 29");
            Assert.IsFalse(plainDisplayed.Contains(">>>"), plainDisplayed);
        }

        private static string Jsonl(int count) =>
            string.Join("\n", Enumerable.Range(0, count).Select(i => $"{{\"v{i}\":{i}}}"));

        private static int[] FragmentStartLines(TextModel model) =>
            Enumerable.Range(0, model.Count)
                .Where(i => model[i].ToString().TrimStart().StartsWith('{'))
                .ToArray();

        private static (int Start, int VisiblePosition) ExpectedTail(TextModel structural, int limit)
        {
            var hidden = new bool[structural.Count];
            foreach (var (start, length) in structural.CollapsibleRanges ?? new List<(int start, int length)>())
                for (var i = start + 1; i < Math.Min(start + length, structural.Count); i++)
                    hidden[i] = true;
            var visiblePositions = new Dictionary<int, int>();
            var position = 0;
            for (var line = 0; line < structural.Count; line++)
                if (!hidden[line])
                    visiblePositions[line] = position++;
            foreach (var start in FragmentStartLines(structural))
                if (visiblePositions[start] >= limit)
                    return (start, visiblePositions[start]);
            return (-1, -1);
        }

        private static int CountVisibleDefaultCollapsed(TextModel model)
        {
            var hidden = new bool[model.Count];
            foreach (var (start, length) in model.CollapsibleRanges ?? new List<(int start, int length)>())
                for (var i = start + 1; i < Math.Min(start + length, model.Count); i++)
                    hidden[i] = true;
            return hidden.Count(isHidden => !isHidden);
        }
    }
}
