using System;
using BenchmarkDotNet.Attributes;

namespace LogGrokX.Benchmarks;

// The whole loading path: Loader -> LineProcessor -> ParsedBufferConsumer -> Indexer.Add.
[MemoryDiagnoser]
public class LoadPipelineBenchmark
{
    private const int LineCount = 200_000;
    private SampleLog _log = null!;

    [GlobalSetup]
    public void Setup() => _log = new SampleLog(LineCount);

    [GlobalCleanup]
    public void Cleanup() => _log.Dispose();

    [Benchmark]
    public int LoadAndIndex()
    {
        var model = _log.Load(out var lines);
        using (lines)
        {
            if (model.LineCount != LineCount)
                throw new InvalidOperationException($"Loaded {model.LineCount} lines instead of {LineCount}.");
            return model.Indexer.GetIndexCountForComponent(0, "ERROR");
        }
    }
}
