using System;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests
{
    [TestClass]
    public class TextOperationsTests
    {
        [TestMethod]
        public void FormatInlineJsonAlignsJson()
        {
            var result = TextOperations.FormatInlineJson("prefix {\"a\":1,\"b\":[1,2]} suffix");

            StringAssert.Contains(result, "\"a\": 1");
            StringAssert.Contains(result, "\"b\": [");
        }

        [TestMethod]
        public void FormatInlineJsonLeavesNonJsonUntouched()
        {
            const string source = "no json here";

            Assert.AreEqual(source, TextOperations.FormatInlineJson(source));
        }
        [TestMethod]
        public void GetXmlRangesFindsInlineXml()
        {
            const string xml = "<root><item id=\"1\">a</item><item id=\"2\"/></root>";
            const string source = "prefix " + xml + " suffix";

            var ranges = TextOperations.GetXmlRanges(source).ToList();

            Assert.AreEqual(1, ranges.Count);
            Assert.AreEqual(xml, source.Substring(ranges[0].start, ranges[0].length));
        }

        [TestMethod]
        public void GetXmlRangesIncludesDeclaration()
        {
            const string xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?><a><b>1</b></a>";

            var ranges = TextOperations.GetXmlRanges("request: " + xml).ToList();

            Assert.AreEqual(1, ranges.Count);
            Assert.AreEqual(9, ranges[0].start);
            Assert.AreEqual(xml.Length, ranges[0].length);
        }

        [TestMethod]
        [DataRow("List<int> values")]
        [DataRow("a < b and c > d")]
        [DataRow("<br/>")]
        [DataRow("<a>text</a>")]
        [DataRow("<a><b>unclosed</a>")]
        [DataRow("<a><b>1</b>")]
        public void GetXmlRangesIgnoresNonXml(string source)
        {
            Assert.IsFalse(TextOperations.GetXmlRanges(source).Any());
        }

        [TestMethod]
        public void FormatInlineXmlIndentsXml()
        {
            var result = TextOperations.FormatInlineXml("prefix <a><b x=\"1\">text</b><c/></a> suffix");

            StringAssert.StartsWith(result, "prefix <a>");
            StringAssert.Contains(result, Environment.NewLine + "  <b x=\"1\">text</b>");
            StringAssert.Contains(result, Environment.NewLine + "  <c />");
            StringAssert.EndsWith(result, "</a> suffix");
        }

        [TestMethod]
        public void FormatInlineXmlKeepsDeclarationAndCdata()
        {
            var result = TextOperations.FormatInlineXml(
                "<?xml version=\"1.0\"?><a><!-- note --><b><![CDATA[<raw>]]></b><c>1</c></a>");

            StringAssert.StartsWith(result, "<?xml version=\"1.0\"?>");
            StringAssert.Contains(result, "<![CDATA[<raw>]]>");
            StringAssert.Contains(result, "<!-- note -->");
            StringAssert.Contains(result, "  <c>1</c>");
        }

        [TestMethod]
        public void FormatInlineXmlLeavesNonXmlUntouched()
        {
            const string source = "no <xml> here";

            Assert.AreEqual(source, TextOperations.FormatInlineXml(source));
        }

        [TestMethod]
        public void RejectsBracketedLogTagsWithoutJsonExceptions()
        {
            const string markers = "[Thread-12] [INFO] [error] [12:30:45] [1..3] [true-ish] {CorrelationId}";
            string[] json = ["[-12.5e+3,0]", "[1/* note */,2,]", "[true,1]", "[false,2]", "[null,3]",
                "[/* note */1,2,]", "{\"event\":1}"];
            CollectionAssert.AreEqual(json, GetFoldableJsonWithoutExceptions(markers + " " + string.Join(" ", json)));
        }

        [TestMethod]
        [DataRow("{\"number\":1..3}")]
        [DataRow("{\"nested\":{\"number\":-12...}}")]
        [DataRow("[\"value\", /* comment */ 3..5]")]
        [DataRow("[2, // note\r\n -4..6]")]
        [DataRow("{\"number\":123.}")]
        [DataRow("[\"C:\\Program Files\"]")]
        public void RejectsMalformedDecimalsAndEscapesWithoutJsonExceptions(string malformed)
        {
            string[] json = ["{\"message\":\"1..3\",\"path\":\"C:\\\\Program Files\",\"number\":-1.25e+2}", "[1.5 /* comment */,2e-6]",
                "{\"number\":/* 5..7 */ 12.5}", "[0, // 5..7\r\n -2.25]"];

            CollectionAssert.AreEqual(Array.Empty<string>(), GetFoldableJsonWithoutExceptions(malformed));
            var source = malformed + " text " + string.Join(" text ", json);
            CollectionAssert.AreEqual(json, GetFoldableJsonWithoutExceptions(source));
        }

        private static string[] GetFoldableJsonWithoutExceptions(string source)
        {
            var threadId = Environment.CurrentManagedThreadId;
            var exceptions = 0;
            string[] detected;

            AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
            try
            {
                detected = TextOperations.GetStructuredRanges(source)
                    .Select(range => source.Substring(range.start, range.length)).ToArray();
            }
            finally
            {
                AppDomain.CurrentDomain.FirstChanceException -= OnFirstChance;
            }

            Assert.AreEqual(0, exceptions);
            return detected;

            void OnFirstChance(object? sender, FirstChanceExceptionEventArgs args)
            {
                if (Environment.CurrentManagedThreadId == threadId && args.Exception is JsonException)
                    exceptions++;
            }
        }

        [TestMethod]
        public void GetStructuredRangesRecognizesJsonArray()
        {
            const string json = "[1,2,3]";
            const string source = "prefix " + json + " suffix";

            var ranges = TextOperations.GetStructuredRanges(source);

            Assert.AreEqual(1, ranges.Count);
            Assert.AreEqual(StructuredTextKind.Json, ranges[0].kind);
            Assert.AreEqual(json, source.Substring(ranges[0].start, ranges[0].length));
        }

        [TestMethod]
        [DataRow("{\"s\":\"{\"}")]
        [DataRow("{\"s\":\"}\"}")]
        [DataRow("[\"[\",\"other\"]")]
        [DataRow("[\"]\",\"other\"]")]
        [DataRow("{\"s\":\"escaped quote \\\" then }\"}")]
        [DataRow("{\"a\":1, /* } ] { [ */ \"b\":2}")]
        [DataRow("{\"a\":1, // } ] { [\n\"b\":2}")]
        public void GetStructuredRangesIgnoresDelimitersInJsonStringsAndComments(string json)
        {
            const string prefix = "⚠️ prefix ";
            var source = prefix + json + " suffix";

            CollectionAssert.AreEqual(new[] { (prefix.Length, json.Length, StructuredTextKind.Json) },
                TextOperations.GetStructuredRanges(source));
        }

        [TestMethod]
        [DataRow("{\"lost\":\"unfinished")]
        [DataRow("{\"unfinished property")]
        [DataRow("{\"lost\":[1}")]
        [DataRow("{\"lost\":/* unfinished")]
        [DataRow("{\"children\":[{\"nested\":1}],\"bad\":}")]
        [DataRow("[INFO]")]
        public void GetStructuredRangesContinuesAfterMalformedFragment(string malformed)
        {
            const string first = "{\"message\":\"😃 {\"}";
            const string second = "[\"]\",\"ok\"]";
            var source = $"{malformed} перед {first} между {second} после";

            CollectionAssert.AreEqual(new[]
            {
                (source.IndexOf(first, StringComparison.Ordinal), first.Length, StructuredTextKind.Json),
                (source.IndexOf(second, StringComparison.Ordinal), second.Length, StructuredTextKind.Json),
            }, TextOperations.GetStructuredRanges(source));
        }

        [TestMethod]
        [DataRow("retry [3] of [5]")]
        [DataRow("value [-1.5e3] end")]
        [DataRow("value [ 42 ] end")]
        [DataRow("value [7,] end")]
        [DataRow("value [\"abc\"] end")]
        [DataRow("value [true] [null] end")]
        [DataRow("value [[3]] end")]
        [DataRow("value [[[\"a\"]]] end")]
        [DataRow("value [\"{\\\"a\\\":1}\"] end")]
        public void GetStructuredRangesSkipsSingleElementArray(string source)
        {
            Assert.AreEqual(0, TextOperations.GetStructuredRanges(source).Count);
            Assert.AreEqual(source, TextOperations.FormatInlineJson(source));
        }

        [TestMethod]
        [DataRow("[{\"id\":1,\"name\":\"a\"}]", "{\"id\":1,\"name\":\"a\"}")]
        [DataRow("[[1,2]]", "[1,2]")]
        [DataRow("[[[1,2]]]", "[1,2]")]
        [DataRow("[ {\"a\":1} ]", "{\"a\":1}")]
        [DataRow("[[1,2],]", "[1,2]")]
        [DataRow("[ /* } */ [1,2], /* ] */ ]", "[1,2]")]
        public void GetStructuredRangesUnwrapsSingleElementArray(string json, string expected)
        {
            var source = "prefix " + json + " suffix";

            var ranges = TextOperations.GetStructuredRanges(source);

            Assert.AreEqual(1, ranges.Count);
            Assert.AreEqual(expected, source.Substring(ranges[0].start, ranges[0].length));
        }

        [TestMethod]
        [DataRow("[3,5]")]
        [DataRow("[1,2,]")]
        [DataRow("[[1,2],[3]]")]
        [DataRow("[{\"id\":3},{\"id\":4}]")]
        [DataRow("{\"tags\":[\"a\"],\"id\":[3]}")]
        [DataRow("[]")]
        public void GetStructuredRangesKeepsOtherArrays(string json)
        {
            var source = "prefix " + json + " suffix";

            var ranges = TextOperations.GetStructuredRanges(source);

            Assert.AreEqual(1, ranges.Count);
            Assert.AreEqual(json, source.Substring(ranges[0].start, ranges[0].length));
        }

        [TestMethod]
        public void SingleElementArrayInsideObjectKeepsFolding()
        {
            const string source = "data {\"id\":1,\"tags\":[\"a\"]}";

            var formatted = TextOperations.FormatInlineJson(source);

            StringAssert.Contains(formatted, "\"tags\": [");
            StringAssert.Contains(formatted, "    \"a\"");
        }

        [TestMethod]
        public void GetStructuredRangesPrefersOuterRange()
        {
            const string source = "<a><b>{\"x\":1}</b></a> {\"y\":\"<c><d/></c>\"}";

            var ranges = TextOperations.GetStructuredRanges(source);

            Assert.AreEqual(2, ranges.Count);
            Assert.AreEqual(StructuredTextKind.Xml, ranges[0].kind);
            Assert.AreEqual(0, ranges[0].start);
            Assert.AreEqual(StructuredTextKind.Json, ranges[1].kind);
        }

        [TestMethod]
        public void GetXmlElementRangesReturnsNestedElements()
        {
            const string xml = "<a>\n  <b>\n    <c />\n  </b>\n</a>";

            var elements = TextOperations.GetXmlElementRanges(xml.AsSpan());

            Assert.AreEqual(2, elements.Count);
            CollectionAssert.Contains(elements, (0, xml.LastIndexOf("</a>", StringComparison.Ordinal)));
            CollectionAssert.Contains(elements, (xml.IndexOf("<b>", StringComparison.Ordinal),
                xml.IndexOf("</b>", StringComparison.Ordinal)));
        }
        [TestMethod]
        public void GetXmlRangesFindsXmlInsideUnclosedTags()
        {
            const string xml = "<x a=\"1>2\"><y>1</y></x>";
            const string source = "<html><body><p>text<br>" + xml;

            var ranges = TextOperations.GetXmlRanges(source).ToList();

            Assert.AreEqual(1, ranges.Count);
            Assert.AreEqual(xml, source.Substring(ranges[0].start, ranges[0].length));
        }

        [TestMethod]
        public void GetXmlRangesIgnoresManyUnclosedTags()
        {
            var source = string.Concat(Enumerable.Repeat("<a>", 5000)) + "</b>";

            Assert.IsFalse(TextOperations.GetXmlRanges(source).Any());
        }
    }
}
