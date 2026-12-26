#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LogGrokX.Data.Symbols;
using LogGrokX.Platform;
using LogGrokX.Symbols;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public sealed class CallStackSymbolDownloadTests
{
    private const string Message = "0# test_.dll!38B3DC8D-3D1D-FADD-E67B-593D48ABEC14,1!86da0";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly HangingHandler _handler = new();
    private readonly SettingsMonitor _settings = new();
    private readonly SymbolDownloadMonitor _downloads = new(new Dispatcher());
    private HttpClient _client = null!;
    private string _root = string.Empty;

    [TestInitialize]
    public void Initialize()
    {
        _client = new HttpClient(_handler);
        _root = Path.Combine(Path.GetTempPath(), "LogGrokX.CallStackSymbolDownloadTests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _settings.Publish(symbols: new SymbolOptions(true, $"srv*{_root}*https://symbols.example.com", "srv*", _root, false));
    }

    [TestCleanup]
    public void Cleanup()
    {
        _client.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    [TestMethod]
    public async Task CancelledFrameIsNotDownloadedAgainUntilRequested()
    {
        using var service = CreateService(new Reader());
        var frame = CallStackParser.Parse(Message).Single();
        var first = service.ResolveAsync(frame);
        await _handler.WaitForRequestAsync();
        Assert.AreEqual(FrameSymbolStatus.Pending, service.Get(frame).Status);
        Assert.IsFalse(string.IsNullOrEmpty(_downloads.Text));

        _downloads.CancelCommand.Execute(null);

        var symbol = await first.WaitAsync(Timeout);
        Assert.AreEqual(FrameSymbolStatus.NoSymbols, symbol.Status);
        Assert.IsTrue(symbol.IsCancelled);
        Assert.AreSame(symbol, service.Get(frame));
        Assert.AreEqual(1, _handler.RequestCount);

        service.RetryCancelled();
        var second = service.ResolveAsync(frame);
        await _handler.WaitForRequestAsync();
        Assert.IsFalse(second.IsCompleted);
        Assert.AreEqual(2, _handler.RequestCount);

        service.Dispose();
        Assert.IsTrue((await second.WaitAsync(Timeout)).IsCancelled);
    }

    [TestMethod]
    public async Task SymbolToggleRetriesCancelledDownload()
    {
        using var service = CreateService(new Reader());
        using var monitor = new DisplaySettingsMonitor(new Dispatcher(), _settings, service);
        var part = new LinePartViewModel(1, Message, monitor) { IsSymbolsResolved = true };
        _ = part.TextModel;
        await _handler.WaitForRequestAsync();
        service.CancelDownloads();
        await service.ResolveAsync(CallStackParser.Parse(Message).Single()).WaitAsync(Timeout);
        _ = part.TextModel;
        Assert.AreEqual(1, _handler.RequestCount);

        part.IsSymbolsResolved = false;
        part.IsSymbolsResolved = true;
        _ = part.TextModel;

        await _handler.WaitForRequestAsync();
        Assert.AreEqual(2, _handler.RequestCount);
    }

    [TestMethod]
    public async Task RefreshInOneCallStackWindowRestartsDownloadsOfAnother()
    {
        var presenter = new Presenter();
        using var dispatcher = new QueueDispatcher();
        using var service = new CallStackSymbolService(new Reader(_ => new SymbolInfo("Run", 0, null, 0)), presenter,
            TestServices.Desktop, dispatcher, _client, _settings, _downloads);
        await dispatcher.RunAsync(() => service.ShowCallStack(Message));
        await _handler.WaitForRequestAsync();
        await dispatcher.RunAsync(() => service.ShowCallStack("0# other.dll!10"));
        var (loading, other) = (presenter.Shown[0], presenter.Shown[1]);
        await other.Completion.WaitAsync(Timeout);
        await dispatcher.RunAsync(() => Assert.IsFalse(other.IsResolving));
        Assert.AreEqual(FrameSymbolStatus.Pending, loading.Frames[0].Status);

        _handler.Respond = _ => PdbResponse();
        await dispatcher.RunAsync(() => other.RefreshCommand.Execute(null));

        await loading.Completion.WaitAsync(Timeout);
        await dispatcher.RunAsync(() =>
        {
            Assert.AreEqual(FrameSymbolStatus.Resolved, loading.Frames[0].Status);
            Assert.IsFalse(loading.IsResolving);
        });
        Assert.AreEqual(2, _handler.RequestCount);
    }

    [TestMethod]
    public async Task WaitingRowIsResolvedAfterSettingsChange()
    {
        using var dispatcher = new QueueDispatcher();
        using var service = CreateService(new Reader(_ => new SymbolInfo("Run", 0, null, 0)));
        using var monitor = new DisplaySettingsMonitor(dispatcher, _settings, service);
        var part = new LinePartViewModel(1, Message, monitor) { IsSymbolsResolved = true };
        var resolved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        part.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(part.TextModel) && part.TextModel.GetDisplayedText(null).Contains("test_.dll!Run"))
                resolved.TrySetResult();
        };
        await dispatcher.RunAsync(() => _ = part.TextModel);
        await _handler.WaitForRequestAsync();

        _handler.Respond = _ => PdbResponse();
        await dispatcher.RunAsync(() => _settings.Publish(symbols: _settings.Current.Symbols with
        {
            SymbolPath = $"srv*{_root}*https://other.example.com"
        }));

        await resolved.Task.WaitAsync(Timeout);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SettingsChangeAndDisposalStopDownloads(bool dispose)
    {
        using var service = CreateService(new Reader());
        var pending = service.ResolveAsync(CallStackParser.Parse(Message).Single());
        await _handler.WaitForRequestAsync();

        if (dispose)
            service.Dispose();
        else
            _settings.Publish(symbols: _settings.Current.Symbols with { SymbolPath = _root });

        Assert.IsTrue((await pending.WaitAsync(Timeout)).IsCancelled);
        await _handler.WaitForCancellationAsync();
        Assert.IsFalse(_downloads.IsVisible);
    }

    [TestMethod]
    public async Task DisposedServiceIgnoresTheCancelButton()
    {
        var service = CreateService(new Reader());
        service.Dispose();

        _downloads.CancelCommand.Execute(null);

        Assert.IsTrue((await service.ResolveAsync(CallStackParser.Parse(Message).Single()).WaitAsync(Timeout)).IsCancelled);
    }

    [TestMethod]
    public async Task AnyReaderFailureCompletesTheFrame()
    {
        File.WriteAllBytes(Path.Combine(_root, "test_.pdb"), [1]);
        _settings.Publish(symbols: _settings.Current.Symbols with { SymbolPath = _root });
        using var service = CreateService(new Reader(_ => throw new OutOfMemoryException("hostile")));

        var symbol = await service.ResolveAsync(CallStackParser.Parse("0# test_.dll!10").Single()).WaitAsync(Timeout);

        Assert.AreEqual(FrameSymbolStatus.NoSymbols, symbol.Status);
        Assert.IsFalse(symbol.IsCancelled);
        CollectionAssert.AreEqual(new[] { "hostile" }, symbol.Attempts.ToArray());
    }

    [TestMethod]
    [DataRow(@"\\evil.example.com\share\main.cpp")]
    [DataRow("//evil.example.com/share/main.cpp")]
    [DataRow(@"\\?\UNC\evil.example.com\share\main.cpp")]
    public async Task SourceOnUnknownHostIsNotOpened(string target)
    {
        using var service = CreateService(new Reader());

        var result = await service.FindSourceAsync(SymbolWithSource(target)).WaitAsync(Timeout);

        Assert.IsNull(result.Path);
        Assert.AreEqual(Localization.Strings.Format("SourceHostNotTrusted", target), result.Message);
    }

    [TestMethod]
    public async Task SourceIsDownloadedFromTheSourceServer()
    {
        _handler.Respond = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("int main() {}") };
        using var service = CreateService(new Reader());

        var result = await service.FindSourceAsync(SymbolWithSource("https://source.example.com/lib/main.cpp")).WaitAsync(Timeout);

        Assert.AreEqual(Path.Combine(_root, "src", "source.example.com", "lib", "main.cpp"), result.Path);
        Assert.AreEqual("int main() {}", File.ReadAllText(result.Path!));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task TooLargeSourceIsNotSaved(bool sizeIsKnown)
    {
        var content = new byte[CallStackSymbolService.MaxSourceSize + 1];
        _handler.Respond = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = sizeIsKnown ? new ByteArrayContent(content) : new StreamContent(new UnknownLengthStream(content))
        };
        using var service = CreateService(new Reader());

        var result = await service.FindSourceAsync(SymbolWithSource("https://source.example.com/lib/main.cpp")).WaitAsync(Timeout);

        Assert.IsNull(result.Path);
        StringAssert.StartsWith(result.Message, "https://source.example.com/lib/main.cpp");
        Assert.IsFalse(Directory.Exists(Path.Combine(_root, "src")));
    }

    [TestMethod]
    public async Task CancelledDownloadIsNotShownAsMissingSymbols()
    {
        var presenter = new Presenter();
        using var dispatcher = new QueueDispatcher();
        using var service = new CallStackSymbolService(new Reader(), presenter, TestServices.Desktop, dispatcher, _client, _settings, _downloads);
        using var monitor = new DisplaySettingsMonitor(new Dispatcher(), _settings, service);
        await dispatcher.RunAsync(() => service.ShowCallStack(Message));
        await _handler.WaitForRequestAsync();

        service.CancelDownloads();

        await presenter.Shown[0].Completion.WaitAsync(Timeout);
        var cancelled = Localization.Strings.Get("SymbolDownloadCancelled");
        await dispatcher.RunAsync(() => Assert.AreEqual(cancelled, presenter.Shown[0].Frames[0].Function));
        // Turning the toggle on would retry the download, so the state is restored as for a recreated row.
        var state = new DecodedPartsState();
        state.For(1, 0).Set(new DecodedPartState(Data.Base64Content.None, false, true));
        var part = new LinePartViewModel(1, Message, monitor, decodedState: state.For(1, 0));
        StringAssert.Contains(part.TextModel.GetDisplayedText(null), $"({cancelled})");
        Assert.AreEqual(1, _handler.RequestCount);
    }

    [TestMethod]
    public async Task ClosedCallStackWindowDoesNotRestartDownloads()
    {
        var presenter = new Presenter();
        using var dispatcher = new QueueDispatcher();
        using var service = new CallStackSymbolService(new Reader(), presenter, TestServices.Desktop, dispatcher, _client, _settings, _downloads);
        await dispatcher.RunAsync(() => service.ShowCallStack(Message));
        await _handler.WaitForRequestAsync();

        await dispatcher.RunAsync(() =>
        {
            presenter.Shown[0].Dispose();
            service.Refresh();
        });

        await presenter.Shown[0].Completion.WaitAsync(Timeout);
        await dispatcher.RunAsync(() => { });
        Assert.AreEqual(0, service.RequestedFrameCount);
        Assert.AreEqual(1, _handler.RequestCount);
    }

    [TestMethod]
    public async Task TurningSymbolsOffDoesNotRestartDownloads()
    {
        var presenter = new Presenter();
        using var dispatcher = new QueueDispatcher();
        using var service = new CallStackSymbolService(new Reader(), presenter, TestServices.Desktop, dispatcher, _client, _settings, _downloads);
        await dispatcher.RunAsync(() => service.ShowCallStack(Message));
        await _handler.WaitForRequestAsync();

        await dispatcher.RunAsync(() => _settings.Publish(symbols: _settings.Current.Symbols with { Enabled = false }));

        await presenter.Shown[0].Completion.WaitAsync(Timeout);
        await dispatcher.RunAsync(() => Assert.IsFalse(presenter.Shown[0].IsResolving));
        Assert.AreEqual(1, _handler.RequestCount);
    }

    [TestMethod]
    public async Task DisposalStopsSourceDownload()
    {
        using var service = CreateService(new Reader());
        var pending = service.FindSourceAsync(SymbolWithSource("https://source.example.com/lib/main.cpp"));
        await _handler.WaitForRequestAsync();
        Assert.IsFalse(pending.IsCompleted);

        service.Dispose();

        var result = await pending.WaitAsync(Timeout);
        Assert.IsNull(result.Path);
        StringAssert.StartsWith(result.Message, "https://source.example.com/lib/main.cpp");
    }

    private static HttpResponseMessage PdbResponse() => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(Data.Tests.Symbols.PdbBuilder.Build(Guid.Parse("38B3DC8D-3D1D-FADD-E67B-593D48ABEC14"), 1))
    };

    private FrameSymbol SymbolWithSource(string target)
    {
        const string file = @"C:\missing\src\main.cpp";
        var pdb = Path.Combine(_root, "source.pdb");
        File.WriteAllBytes(pdb, Data.Tests.Symbols.PdbBuilder.Build(Guid.NewGuid(), 1, sourceServer:
            "SRCSRV: variables ------------------------------------------\n" +
            "SRCSRVTRG=%var2%\n" +
            "SRCSRV: source files ---------------------------------------\n" +
            $"{file}*{target}\n"));
        return new FrameSymbol(FrameSymbolStatus.Resolved, new SymbolInfo("Run", 0, file, 1), pdb, []);
    }

    private CallStackSymbolService CreateService(ISymbolReader reader) =>
        new(reader, new Presenter(), TestServices.Desktop, new Dispatcher(), _client, _settings, _downloads);

    private sealed class Reader(Func<string, SymbolInfo?>? resolve = null) : ISymbolReader
    {
        public SymbolInfo? Resolve(string pdbPath, ulong offset) => resolve?.Invoke(pdbPath);
        public void Reset() { }
    }

    private sealed class Presenter : ICallStackPresenter
    {
        public List<CallStackViewModel> Shown { get; } = [];
        public void Show(CallStackViewModel viewModel) => Shown.Add(viewModel);
    }

    private sealed class UnknownLengthStream(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;
    }

    // Runs queued actions one by one on its own thread, like the UI thread.
    private sealed class QueueDispatcher : IUiDispatcher, IDisposable
    {
        private readonly BlockingCollection<Action> _actions = new();
        private readonly Thread _thread;

        public QueueDispatcher()
        {
            _thread = new Thread(() =>
            {
                foreach (var action in _actions.GetConsumingEnumerable())
                    action();
            })
            { IsBackground = true };
            _thread.Start();
        }

        public bool CheckAccess() => Thread.CurrentThread == _thread;

        public IDisposable Post(Action action)
        {
            _actions.Add(action);
            return new CancellationTokenSource();
        }

        public IUiTimer CreateTimer(TimeSpan interval, Action tick, UiTimerPriority priority = UiTimerPriority.Normal) =>
            throw new InvalidOperationException("Unexpected timer.");

        public async Task RunAsync(Action action)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(() =>
            {
                try
                {
                    action();
                    completion.SetResult();
                }
                catch (Exception e)
                {
                    completion.SetException(e);
                }
            });
            await completion.Task.WaitAsync(Timeout);
        }

        public void Dispose()
        {
            _actions.CompleteAdding();
            Assert.IsTrue(_thread.Join(Timeout));
        }
    }

    // Runs everything in place and never fires timers.
    private sealed class Dispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;

        public IDisposable Post(Action action)
        {
            action();
            return new Timer();
        }

        public IUiTimer CreateTimer(TimeSpan interval, Action tick, UiTimerPriority priority = UiTimerPriority.Normal) => new Timer();

        private sealed class Timer : IUiTimer
        {
            public TimeSpan Interval { get; set; }
            public bool IsEnabled { get; private set; }
            public void Start() => IsEnabled = true;
            public void Stop() => IsEnabled = false;
            public void Dispose() => Stop();
        }
    }

    // Does not answer until the request is cancelled, unless a response is set.
    private sealed class HangingHandler : HttpMessageHandler
    {
        private readonly SemaphoreSlim _requests = new(0);
        private readonly SemaphoreSlim _cancellations = new(0);
        private int _requestCount;

        public Func<HttpRequestMessage, HttpResponseMessage>? Respond { get; set; }

        public int RequestCount => Volatile.Read(ref _requestCount);

        public async Task WaitForRequestAsync() => Assert.IsTrue(await _requests.WaitAsync(Timeout));

        public async Task WaitForCancellationAsync() => Assert.IsTrue(await _cancellations.WaitAsync(Timeout));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);
            _requests.Release();
            if (Respond != null)
                return Respond(request);

            try
            {
                await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken);
            }
            finally
            {
                _cancellations.Release();
            }

            throw new InvalidOperationException();
        }
    }
}
