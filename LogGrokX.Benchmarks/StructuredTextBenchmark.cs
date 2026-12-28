using System;
using System.Linq;
using System.Text;
using BenchmarkDotNet.Attributes;
using LogGrokX.Data;

namespace LogGrokX.Benchmarks;

[MemoryDiagnoser]
public class StructuredTextBenchmark
{
    private string _source = string.Empty;

    [Params(100, 5_000)]
    public int ItemCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var items = Enumerable.Range(0, ItemCount).Select(i =>
            $$$"""{"id":{{{i}}},"name":"order {{{i}}}","tags":["new","paid"],"customer":{"id":{{{i % 100}}},"city":"Berlin"}}""");
        _source = $$"""Response received: {"status":"ok","items":[{{string.Join(',', items)}}]} in 42 ms""";
        if (TextOperations.GetStructuredRanges(_source).Count != 1)
            throw new InvalidOperationException("The sample must contain one JSON fragment.");
    }

    [Benchmark]
    public int GetStructuredRanges() => TextOperations.GetStructuredRanges(_source).Count;

    [Benchmark]
    public int FormatInlineStructured() => TextOperations.FormatInlineStructured(_source, TextOperations.GetStructuredRanges(_source)).text.Length;

    [Benchmark]
    public int CreateTextModel() => new TextModel(1, _source).Count;
}

[MemoryDiagnoser]
public class ValueDecodingBenchmark
{
    private const string PlainText = "Request 17 completed in 42 ms for /api/orders/17 with the status code 5 on node-12";

    private static readonly FieldValueMapper Mapper = new ValueMapper(
    [
        new ValueMappingList
        {
            Name = "Status",
            Enabled = true,
            Items = Enumerable.Range(0, 50).Select(i => new ValueMappingItem { Value = $"{i}", Mapping = $"STATUS_{i}" }).ToArray()
        }
    ]).ForField("Message");

    private readonly string _base64Text =
        "payload " + Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Decoded message text. ", 50))));
    private readonly string _hexText =
        "payload " + Convert.ToHexString(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Decoded message text. ", 50))));
    private readonly string _json =
        $"[{string.Join(',', Enumerable.Range(0, 200).Select(i => $$"""{"code":{{i % 60}},"text":"status 5"}"""))}]";

    [GlobalSetup]
    public void Check()
    {
        if (!Base64Detector.TryDecode(_base64Text, out _) || !HexText.TryDecode(_hexText, out _) ||
            ValueMappingText.Apply(_json, Mapper) == _json)
            throw new InvalidOperationException("The samples are not decoded.");
    }

    // Most cells contain neither Base64 nor HEX, so the negative check matters most while scrolling.
    [Benchmark]
    public Base64Content DetectBase64InPlainText() => Base64Detector.Detect(PlainText);

    [Benchmark]
    public bool DecodeBase64() => Base64Detector.TryDecode(_base64Text, out _);

    [Benchmark]
    public bool DetectHexInPlainText() => HexText.TryDecode(PlainText, out _);

    [Benchmark]
    public bool DecodeHex() => HexText.TryDecode(_hexText, out _);

    [Benchmark]
    public string MapValuesInPlainText() => ValueMappingText.Apply(PlainText, Mapper);

    [Benchmark]
    public string MapValuesInJson() => ValueMappingText.Apply(_json, Mapper);
}
