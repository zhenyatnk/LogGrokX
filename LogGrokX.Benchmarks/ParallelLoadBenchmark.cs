using System;
using System.IO;
using System.Threading;
using BenchmarkDotNet.Attributes;
using LogGrokX.Data;
using LogGrokX.Data.Index;
using Microsoft.Extensions.Logging.Abstractions;

namespace LogGrokX.Benchmarks;

public enum LoadedLines
{
    // Usual logs. The files have the same size, so the shorter the lines, the more records are parsed and indexed.
    Length100,
    Length300,
    Length1000,
    // Filling the indexes in file order takes most of the time and limits the gain.
    VeryShort,
    // The text does not fit into the pooled buffers: one line at a time is parsed to save memory.
    Huge,
    // The same for a file without line breaks, which is split into 8 MB parts.
    NoLineBreaks
}

// Ratio shows what the parsing workers give, Allocated shows the price of the queued batches.
[MemoryDiagnoser]
public class ParallelLoadBenchmark
{
    private const int UsualFileSize = 50_000_000;
    private const int HugeLineCount = 12;
    private const int HugeLineSize = 7 * 1024 * 1024;

    private SampleLog? _log;
    private string _path = string.Empty;
    private LogMetaInformation _meta = null!;

    [ParamsAllValues]
    public LoadedLines Lines { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var usualLength = Lines switch
        {
            LoadedLines.Length100 => 100,
            LoadedLines.Length300 => 300,
            LoadedLines.Length1000 => 1000,
            _ => 0
        };
        if (usualLength > 0)
        {
            _log = new SampleLog(UsualFileSize / usualLength, usualLength);
            _path = _log.FilePath;
            _meta = new LogMetaInformation(SampleLog.Format);
            return;
        }

        _path = Path.Combine(Path.GetTempPath(), $"loggrokx-benchmark-{Guid.NewGuid():N}.log");
        _meta = Lines == LoadedLines.NoLineBreaks
            ? LogMetaInformation.CreateTextFileMetaInformation()
            : new LogMetaInformation(new LogFormat { Regex = "^(?<Level>INFO) (?<Message>.*)", IndexedFields = ["Level"] });
        using var writer = new StreamWriter(_path);
        switch (Lines)
        {
            case LoadedLines.VeryShort:
                for (var i = 0; i < 1_000_000; i++)
                    writer.Write("INFO ok\n");
                break;
            case LoadedLines.Huge:
                for (var i = 0; i < HugeLineCount; i++)
                    writer.Write("INFO " + new string('x', HugeLineSize) + "\n");
                break;
            case LoadedLines.NoLineBreaks:
                for (var i = 0; i < HugeLineCount; i++)
                    writer.Write(new string('x', HugeLineSize));
                break;
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        if (_log != null)
            _log.Dispose();
        else
            File.Delete(_path);
    }

    [Benchmark(Baseline = true)]
    public int OneWorker() => Load(1);

    [Benchmark]
    public int FourWorkers() => Load(4);

    private int Load(int workers)
    {
        var file = new LogFile(_path, 0);
        var lines = new LineIndex();
        using var consumer = new ParsedBufferConsumer(lines, new Indexer(), _meta, new StringPool(), new TimeIndex(),
            () => new RegexBasedLineParser(_meta, true), workers);
        using var loader = new Loader(file, new LineProcessor(file, consumer), NullLogger.Instance);
        SpinWait.SpinUntil(() => lines.IsFinished);
        return lines.Error == null
            ? lines.Count
            : throw new InvalidOperationException("The file was not loaded.", lines.Error);
    }
}
