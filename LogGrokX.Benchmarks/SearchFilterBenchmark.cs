using System;
using System.Text.RegularExpressions;
using System.Threading;
using BenchmarkDotNet.Attributes;
using LogGrokX.Data;

namespace LogGrokX.Benchmarks;

public enum SearchedText
{
    // Every block is skipped: the best case.
    Missing,
    // Most blocks are skipped.
    Rare,
    // No block is skipped: the first blocks are decoded twice until the filter turns itself off.
    InEveryLine
}

// Ratio shows what skipping of the blocks without the searched text gives or costs.
[MemoryDiagnoser]
public class SearchFilterBenchmark
{
    private SampleLog _log = null!;
    private LogModelFacade _model = null!;
    private LineProvider _lines = null!;
    private Regex _filtered = null!;
    private Regex _unfiltered = null!;

    [ParamsAllValues]
    public SearchedText Text { get; set; }

    // Usual logs have lines of 60 to 1000 characters. The files have the same size.
    [Params(100, 1000)]
    public int LineLength { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var text = Text switch
        {
            SearchedText.Missing => "timeout",
            SearchedText.Rare => "/api/orders/4242",
            _ => "Request"
        };
        const RegexOptions options = RegexOptions.Compiled | RegexOptions.IgnoreCase;
        _filtered = new Regex(text, options, UserRegex.MatchTimeout);
        // The group does not change the matches, but the filter accepts only patterns without regex syntax.
        _unfiltered = new Regex($"(?:{text})", options, UserRegex.MatchTimeout);
        _log = new SampleLog(50_000_000 / LineLength, LineLength);
        _model = _log.Load(out _lines);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _lines.Dispose();
        _log.Dispose();
    }

    [Benchmark(Baseline = true)]
    public int EveryLine() => Search(_unfiltered);

    [Benchmark]
    public int SkipBlocks() => Search(_filtered);

    private int Search(Regex regex)
    {
        var (progress, _, lines) = Data.Search.Search.CreateSearchIndex(_model, regex, CancellationToken.None);
        progress.Completion.GetAwaiter().GetResult();
        return progress.Error == null
            ? lines.Count
            : throw new InvalidOperationException("The search failed.", progress.Error);
    }
}
