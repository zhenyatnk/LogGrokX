using System;
using System.Diagnostics;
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
        private const int BufferSize = 1024*1024;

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
                Exception? error = null;
                try
                {
                    using var stream = logFile.OpenForSequentialRead();
                    loaderImpl.ReadLines(stream, encoding.GetBytes("\r"), encoding.GetBytes("\n"),
                        cancellationToken, ref bytesProcessed);
                }
                catch (Exception exception)
                {
                    error = exception;
                }

                try
                {
                    lineProcessor.CompleteAdding(bytesProcessed);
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
