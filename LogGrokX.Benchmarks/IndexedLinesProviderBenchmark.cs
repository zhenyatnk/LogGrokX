using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;
using LogGrokX.Data;
using LogGrokX.Data.Index;
using LogGrokX.Data.Monikers;

namespace LogGrokX.Benchmarks;

[MemoryDiagnoser]
[InProcess]
public class IndexedLinesProviderBenchmark
{
    private const int LineCount = 2_000_000;

    private readonly int[] _page = new int[128];
    private IIndexedLinesProvider _all = null!;
    private IIndexedLinesProvider _filtered = null!;
    private int _position;

    [Params(200, 20_000)]
    public int KeyCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var keys = CreateKeys(KeyCount);
        var indexer = new Indexer();
        for (var line = 0; line < LineCount; line++)
            indexer.Add(keys[line * 7L % KeyCount], line);

        _all = indexer.GetIndexedLinesProvider(new Dictionary<int, IEnumerable<string>>());
        _filtered = indexer.GetIndexedLinesProvider(new Dictionary<int, IEnumerable<string>> { [0] = ["info"] });
    }

    // Every second key has the level "info".
    internal static IndexKey[] CreateKeys(int count)
    {
        var meta = new LogMetaInformation(new LogFormat
        {
            Regex = @"^(?'Level'\w+) (?'Thread'\w+)$",
            IndexedFields = ["Level", "Thread"]
        });
        var parser = new RegexBasedLineParser(meta, true);
        return Enumerable.Range(0, count)
            .Select(i => CreateKey(parser, $"{(i % 2 == 0 ? "info" : "error")} {i}"))
            .ToArray();
    }

    private static IndexKey CreateKey(RegexBasedLineParser parser, string line)
    {
        const int componentCount = 2;
        var placeholder = new int[LineMetaInformation.GetSizeInts(componentCount)];
        var lineMeta = new LineMetaInformation(placeholder.AsSpan(), componentCount);
        if (!parser.TryParse(line, 0, line.Length, lineMeta.ParsedLineComponents, out _))
            throw new InvalidOperationException();
        return new IndexKey(string.Concat(MemoryMarshal.Cast<int, char>(placeholder.AsSpan()), line), 0, componentCount);
    }

    [Benchmark]
    public void ScrollAllLines() => FetchNextPage(_all, _page.Length);

    [Benchmark]
    public void ScrollFilteredLines() => FetchNextPage(_filtered, _page.Length);

    [Benchmark]
    public void JumpFilteredLines() => FetchNextPage(_filtered, 300_007);

    [Benchmark]
    public int FindFilteredLine() => _filtered.GetIndexByValue(LineCount / 3);

    private void FetchNextPage(IIndexedLinesProvider provider, int step)
    {
        _position = (_position + step) % (provider.Count - _page.Length);
        provider.Fetch(_position, _page);
    }
}
