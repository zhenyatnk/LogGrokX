using System.Collections.Generic;
using System.Threading;
using BenchmarkDotNet.Attributes;
using LogGrokX.Data;
using LogGrokX.Data.Index;
using LogGrokX.Data.Search;
using LogGrokX.Search;

namespace LogGrokX.Benchmarks;

// The marks of search matches on the timeline when every second line matches.
[MemoryDiagnoser]
[InProcess]
public class MatchBucketsBenchmark
{
    private const int MatchCount = 1_000_000;
    private const int KeyCount = 200;

    private readonly SearchLineIndex _matches = new(new LineIndex());
    private readonly Indexer _indexer = new();

    [GlobalSetup]
    public void Setup()
    {
        var keys = IndexedLinesProviderBenchmark.CreateKeys(KeyCount);
        for (var i = 0; i < MatchCount; i++)
        {
            _indexer.Add(keys[i * 7L % KeyCount], i);
            _matches.Add(i * 2);
        }
    }

    // Runs on the UI thread.
    [Benchmark]
    public bool[] AllMatches() => MatchBuckets.Build(_matches, MatchCount * 2);

    // Runs on a worker.
    [Benchmark]
    public bool[] FilteredMatches() => MatchBuckets.Build(
        _indexer.GetIndexedLinesProvider(new Dictionary<int, IEnumerable<string>> { [0] = ["info"] }),
        _matches, MatchCount * 2, CancellationToken.None);
}
