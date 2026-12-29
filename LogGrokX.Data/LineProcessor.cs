using System;
using System.Text;

namespace LogGrokX.Data;

public class LineProcessor : ILineDataConsumer
{
    private readonly Encoding _encoding;
    private readonly ParsedBufferConsumer _consumer;
    private LineBatch? _current;
    private volatile bool _cancelled;

    public LineProcessor(LogFile file, ParsedBufferConsumer consumer)
    {
        _encoding = file.Encoding;
        _consumer = consumer;
    }

    public void AddLineData(long lineOffset, Span<byte> lineData)
    {
        if (_current != null && _current.TryAppend(lineOffset, lineData))
            return;

        Flush();
        _current = new LineBatch(_encoding, lineOffset, lineData.Length, _consumer.ComponentCount);
        _current.TryAppend(lineOffset, lineData);
    }

    public void CompleteAdding(long totalBytesRead, Exception? error = null)
    {
        try
        {
            Flush();
        }
        finally
        {
            _consumer.CompleteAdding(totalBytesRead, error);
        }
    }

    public void Cancel()
    {
        _cancelled = true;
        _consumer.Cancel();
    }

    private void Flush()
    {
        if (_current is not { } batch)
            return;

        _current = null;
        if (_cancelled)
        {
            batch.Dispose();
            return;
        }

        try
        {
            _consumer.Add(batch);
        }
        catch (InvalidOperationException) when (_cancelled)
        {
        }
    }
}
