using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace LogGrokX
{
    public enum BulkCopyResult
    {
        Copied,
        TooLarge
    }

    public static class BulkSelection
    {
        public const int MaxClipboardCharacters = 64_000_000;
        private const int BatchSize = 128;

        public static async Task ProcessAsync<T>(IEnumerable<T> items, Action<T> action, CancellationToken cancellationToken,
            Action<long>? report = null)
        {
            var count = 0L;
            using var enumerator = items.GetEnumerator();
            while (!cancellationToken.IsCancellationRequested && enumerator.MoveNext())
            {
                action(enumerator.Current);
                count++;
                if (count % BatchSize != 0)
                    continue;
                report?.Invoke(count);
                await YieldToUiAsync();
            }
            cancellationToken.ThrowIfCancellationRequested();
        }

        public static async Task<BulkCopyResult> CopyAsync(IEnumerable<string?> lines, Action<string> setClipboardText,
            CancellationToken cancellationToken, Action<long>? report = null)
        {
            var text = new StringBuilder();
            try
            {
                await ProcessAsync(lines, line =>
                {
                    var value = line.AsSpan().TrimEnd();
                    var remaining = MaxClipboardCharacters - text.Length - 2;
                    if (remaining < 0 || value.Length > remaining && value.Length - value.Count('\0') > remaining)
                        throw new ClipboardLimitException();
                    AppendLine(text, value);
                }, cancellationToken, report);
            }
            catch (ClipboardLimitException)
            {
                return BulkCopyResult.TooLarge;
            }

            setClipboardText(text.ToString());
            return BulkCopyResult.Copied;
        }

        public static async Task SaveAsync(IEnumerable<string?> lines, string fileName, CancellationToken cancellationToken,
            Action<long>? report = null)
        {
            fileName = Path.GetFullPath(fileName);
            var temporaryPath = Path.Combine(Path.GetDirectoryName(fileName)!, $".{Guid.NewGuid():N}.tmp");
            var temporaryFileCreated = false;
            try
            {
                await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write))
                {
                    temporaryFileCreated = true;
                    await using var writer = new StreamWriter(stream, Encoding.UTF8);
                    await WriteLinesAsync(lines, writer, cancellationToken, report);
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporaryPath, fileName, overwrite: true);
                temporaryFileCreated = false;
            }
            finally
            {
                if (temporaryFileCreated)
                {
                    try
                    {
                        File.Delete(temporaryPath);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        // Keep the original error reported to the caller.
                    }
                }
            }
        }

        private static async Task WriteLinesAsync(IEnumerable<string?> lines, StreamWriter writer,
            CancellationToken cancellationToken, Action<long>? report)
        {
            var batch = new StringBuilder();
            var count = 0;
            using var enumerator = lines.GetEnumerator();
            while (!cancellationToken.IsCancellationRequested && enumerator.MoveNext())
            {
                AppendLine(batch, enumerator.Current.AsSpan().TrimEnd());
                if (++count % BatchSize != 0)
                    continue;
                await writer.WriteAsync(batch.ToString());
                batch.Clear();
                report?.Invoke(count);
                await YieldToUiAsync();
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (batch.Length > 0)
                await writer.WriteAsync(batch.ToString());
        }

        private static void AppendLine(StringBuilder target, ReadOnlySpan<char> value)
        {
            for (var index = value.IndexOf('\0'); index >= 0; index = value.IndexOf('\0'))
            {
                target.Append(value[..index]);
                value = value[(index + 1)..].TrimStart('\0');
            }

            target.Append(value).Append("\r\n");
        }

        private static async Task YieldToUiAsync()
        {
            var dispatcher = Dispatcher.FromThread(Thread.CurrentThread);
            if (dispatcher is null)
            {
                await Task.Yield();
                return;
            }

            await dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Background);
        }

        private sealed class ClipboardLimitException : Exception;
    }
}
