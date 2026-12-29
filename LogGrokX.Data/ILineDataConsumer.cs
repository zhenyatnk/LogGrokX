using System;

namespace LogGrokX.Data
{
    public interface ILineDataConsumer
    {
        void AddLineData(long offset, Span<byte> lineData);

        void Cancel() { }

        void CompleteAdding(long totalBytesRead, Exception? error = null);
    }
}