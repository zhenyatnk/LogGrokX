using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LogGrokX.Bootstrap;

public sealed class SingleInstanceManager : IDisposable
{
    private const string SingleInstanceMutexName = @"Local\2A7759B1-AA14-4ABA-A05C-CFFEF9CE1D5A";
    private const string PipeNamePrefix = "01DD1D8E-322A-4AA1-B9BB-E7B4A69C8986";
    private const string MessageSeparator = "|:|";
    private const int ConnectionTimeoutMilliseconds = 5000;
    private static readonly Encoding ArgumentEncoding = new UTF8Encoding(false, true);

    private readonly Mutex _singleInstanceMutex;
    private readonly bool _isFirstInstance;
    private readonly string _pipeName;

    public SingleInstanceManager() : this(SingleInstanceMutexName, GetCurrentPipeName()) { }

    internal SingleInstanceManager(string mutexName, string pipeName)
    {
        _pipeName = pipeName;
        _singleInstanceMutex = new Mutex(false, mutexName, out _isFirstInstance);
    }

    private static string GetCurrentPipeName()
    {
        using var process = Process.GetCurrentProcess();
        return GetPipeName(process.SessionId);
    }

    internal static string GetPipeName(int sessionId) =>
        $"{PipeNamePrefix}-{sessionId.ToString(CultureInfo.InvariantCulture)}";

    public void Run(string[] args, Func<App> createApp)
    {
        if (!_isFirstInstance)
        {
            if (args.Length > 0)
                TryTransferArguments(_pipeName, args);
            return;
        }

        using var exitCancellation = new CancellationTokenSource();
        var app = createApp();
        var listener = ListenAsync(_pipeName, commandLine =>
            app.Dispatcher.BeginInvoke(new Action(() => app.OnNextInstanceStared(commandLine))),
            exitCancellation.Token);
        try
        {
            app.Run();
        }
        finally
        {
            exitCancellation.Cancel();
            listener.GetAwaiter().GetResult();
        }
    }

    public void Dispose() => _singleInstanceMutex.Dispose();

    internal static async Task ListenAsync(string pipeName, Action<string[]> onNextInstanceStarted, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Message, PipeOptions.Asynchronous);
                string message;
                try
                {
                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                    using var reader = new StreamReader(server, ArgumentEncoding, detectEncodingFromByteOrderMarks: false,
                        leaveOpen: true);
                    message = await reader.ReadToEndAsync(token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException or DecoderFallbackException)
                {
                    token.ThrowIfCancellationRequested();
                    Trace.TraceWarning($"Could not receive arguments from another instance: {e.Message}");
                    continue;
                }

                token.ThrowIfCancellationRequested();
                if (message.Length > 0)
                {
                    Trace.TraceInformation($"Another instance started with parameters: {message}");
                    onNextInstanceStarted(message.Split(MessageSeparator));
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not listen for other instances: {e.Message}");
        }
    }

    internal static bool TryTransferArguments(string pipeName, string[] args, int timeoutMilliseconds = ConnectionTimeoutMilliseconds)
    {
        try
        {
            Trace.TraceInformation($"Transfer {args.Length} arguments to another instance.");
            var message = ArgumentEncoding.GetBytes(string.Join(MessageSeparator, args));
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
            client.Connect(timeoutMilliseconds);
            client.Write(message);
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException or EncoderFallbackException)
        {
            Trace.TraceWarning($"Could not transfer arguments to the first instance: {e.Message}");
            return false;
        }
    }
}
