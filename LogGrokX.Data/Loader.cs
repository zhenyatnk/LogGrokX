using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace LogGrokX.Data
{
    public class Loader : IDisposable
    {
        private readonly Task _loadingTask;
        private readonly CancellationTokenSource _cancellationTokenSource;
        private int _disposed;
        private const int BufferSize = 1024 * 1024;

        public Loader(
            LogFile logFile,
            ILineDataConsumer lineProcessor,
            ILogger logger)
        {
            var encoding = logFile.Encoding;
            var loaderImpl = new LoaderImpl(BufferSize, lineProcessor);
            _cancellationTokenSource = new CancellationTokenSource();
            var cancellationToken = _cancellationTokenSource.Token;

            Trace.TraceInformation($"Start loading {logFile.FilePath}.");
            var timeStamp = DateTime.Now;
            _loadingTask = Task.Run(() =>
            {
                long bytesProcessed = 0;
                using var registration = cancellationToken.Register(lineProcessor.Cancel);
                Exception? error = null;
                try
                {
                    using var stream = logFile.OpenForSequentialRead();
                    bytesProcessed = SkipPreamble(stream, encoding);
                    loaderImpl.ReadLines(stream, encoding.GetBytes("\r"), encoding.GetBytes("\n"),
                        cancellationToken, ref bytesProcessed);
                }
                catch (Exception exception)
                {
                    error = exception;
                }

                try
                {
                    lineProcessor.CompleteAdding(bytesProcessed, error);
                }
                catch (Exception exception)
                {
                    error = error == null ? exception : new AggregateException(error, exception);
                }

                if (error != null)
                    logger.LogError(error, "Failed to load {FilePath}.", logFile.FilePath);
                else if (cancellationToken.IsCancellationRequested)
                    logger.LogInformation("Loading of {FilePath} was cancelled.", logFile.FilePath);
                else
                    Trace.TraceInformation($"Loaded {logFile.FilePath}, time spent: {DateTime.Now - timeStamp}.");
            });
        }

        private static long SkipPreamble(Stream stream, Encoding encoding)
        {
            var preamble = encoding.Preamble;
            Span<byte> start = stackalloc byte[preamble.Length];
            var length = stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
            if (start[..length].SequenceEqual(preamble))
                return length;

            stream.Position = 0;
            return 0;
        }

        public bool IsLoading => !_loadingTask.IsCompleted;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            try
            {
                _cancellationTokenSource.Cancel();
                _loadingTask.GetAwaiter().GetResult();
            }
            finally
            {
                _cancellationTokenSource.Dispose();
            }
        }
    }
}
