using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using LogGrokX.Data;
using LogGrokX.Data.Index;
using Microsoft.Extensions.Logging.Abstractions;

namespace LogGrokX.Benchmarks;

// A temporary log file and everything that is needed to load it the way the application does.
internal sealed class SampleLog : IDisposable
{
    public const string RegexText =
        @"^(?<Time>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}) \[(?<Level>[A-Z]+)\] (?<Thread>\d+) (?<Message>.*)";

    private static readonly string[] Levels = ["INFO", "DEBUG", "WARN", "ERROR"];

    private const string Details = " user=alice session=1f3a9c role=admin region=eu-west cache=hit retries=0";

    // Usual logs have lines of 60 to 1000 characters. Shorter lines are padded to the given length.
    public SampleLog(int lineCount, int lineLength = 0)
    {
        var padding = string.Concat(Enumerable.Repeat(Details, lineLength / Details.Length + 1));
        FilePath = Path.Combine(Path.GetTempPath(), $"loggrokx-benchmark-{Guid.NewGuid():N}.log");
        using var writer = new StreamWriter(FilePath, false, new UTF8Encoding(false));
        var time = new DateTime(2024, 1, 15, 8, 0, 0);
        for (var i = 0; i < lineCount; i++)
        {
            var line = $"{time.AddMilliseconds(i):yyyy-MM-dd HH:mm:ss.fff} [{Levels[i % Levels.Length]}] {i % 32} " +
                       $"Request {i} completed in {i % 977} ms for /api/orders/{i % 5000}";
            writer.Write(line);
            writer.Write(padding.AsSpan(0, Math.Max(0, lineLength - line.Length)));
            writer.Write("\r\n");
        }
    }

    public string FilePath { get; }

    public static LogFormat Format => new()
    {
        Regex = RegexText,
        IndexedFields = ["Level", "Thread"],
        TimeField = "Time",
        TimeFormat = "yyyy-MM-dd HH:mm:ss.fff"
    };

    public LogModelFacade Load(out LineProvider lineProvider)
    {
        var meta = new LogMetaInformation(Format);
        var file = new LogFile(FilePath, 0);
        var lineIndex = new LineIndex();
        var indexer = new Indexer();
        var timeIndex = new TimeIndex();
        var pool = new StringPool();
        using (var consumer = new ParsedBufferConsumer(lineIndex, indexer, meta, pool, timeIndex))
        {
            var processor = new LineProcessor(file, meta, new RegexBasedLineParser(meta, true), consumer, pool, timeIndex);
            using var loader = new Loader(file, processor, NullLogger.Instance);
            // Disposing the loader cancels it, so wait until the whole file is indexed.
            SpinWait.SpinUntil(() => lineIndex.IsFinished);
        }

        if (lineIndex.Error != null)
            throw new InvalidOperationException("The sample log was not loaded.", lineIndex.Error);
        lineProvider = new LineProvider(lineIndex, file);
        return new LogModelFacade(file, lineIndex, lineProvider, new RegexBasedLineParser(meta), indexer, meta);
    }

    public void Dispose() => File.Delete(FilePath);
}
