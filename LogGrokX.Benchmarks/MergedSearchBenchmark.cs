using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using BenchmarkDotNet.Attributes;
using LogGrokX.Data;
using LogGrokX.Data.Search;

namespace LogGrokX.Benchmarks;

public enum SearchedFiles
{
    // Usual logs of the same size with lines of 100 and 1000 characters: the parallel search wins in time and memory.
    Large100,
    Large1000,
    // Several blocks per file: the search is faster only while its start is cheap.
    ManySmall,
    // One block per file: nothing to parallelize, so the start of the pipeline makes the search slower.
    ManyTiny
}

// The search over the documents of the merged view. Ratio and Alloc Ratio compare the parallel pipeline with
// a sequential search that creates a string for every line.
[MemoryDiagnoser]
public class MergedSearchBenchmark
{
    private SampleLog[] _logs = [];
    private LogModelFacade[] _models = [];

    [ParamsAllValues]
    public SearchedFiles Files { get; set; }

    // Rare matches, a match in every line and a complex regex.
    [Params("/api/orders/4242", "Request", @"completed in 9\d\d ms")]
    public string Pattern { get; set; } = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        var (fileCount, lineCount, lineLength) = Files switch
        {
            SearchedFiles.Large100 => (1, 500_000, 100),
            SearchedFiles.Large1000 => (1, 50_000, 1000),
            SearchedFiles.ManySmall => (100, 5_000, 300),
            _ => (100, 200, 300)
        };
        _logs = Enumerable.Range(0, fileCount).Select(_ => new SampleLog(lineCount, lineLength)).ToArray();
        _models = _logs.Select(log => log.Load(out _)).ToArray();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        foreach (var model in _models)
            ((IDisposable)model.LineProvider).Dispose();
        foreach (var log in _logs)
            log.Dispose();
    }

    [Benchmark(Baseline = true)]
    public int LineByLine()
    {
        var regex = CreateRegex();
        var lines = new (int, string Text)[4096];
        var count = 0;
        foreach (var model in _models)
        {
            for (var start = 0; start < model.LineCount; start += lines.Length)
            {
                var chunk = lines.AsSpan(0, Math.Min(lines.Length, model.LineCount - start));
                model.LineProvider.Fetch(start, chunk);
                foreach (var (_, text) in chunk)
                    if (regex.IsMatch(text.AsSpan().TrimEnd("\r\n")))
                        count++;
            }
        }

        return count;
    }

    [Benchmark]
    public int Parallel()
    {
        var regexPool = new RegexPool(CreateRegex());
        var count = 0;
        foreach (var model in _models)
            count += Data.Search.Search.FindMatchingLinesAsync(model, regexPool, model.LineCount, CancellationToken.None)
                .GetAwaiter().GetResult().Length;
        return count;
    }

    // Every search of the application compiles its regex.
    private Regex CreateRegex() =>
        new(Pattern, RegexOptions.Compiled | RegexOptions.IgnoreCase, UserRegex.MatchTimeout);
}
