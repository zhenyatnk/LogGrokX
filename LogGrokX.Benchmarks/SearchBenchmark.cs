using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Threading;
using BenchmarkDotNet.Attributes;
using DryIoc;
using LogGrokX.Bootstrap;
using LogGrokX.Data;
using LogGrokX.Platform;

namespace LogGrokX.Benchmarks;

[MemoryDiagnoser]
public class SearchBenchmark
{
    private const int LineCount = 200_000;

    private SampleLog _log = null!;
    private LogModelFacade _model = null!;
    private LineProvider _lines = null!;
    private OpenDocument _document = null!;
    private Regex _regex = null!;

    [Params("/api/orders/4242", "timeout", "Request", @"completed in 9\d\d ms")]
    public string Pattern { get; set; } = string.Empty;

    [Params(false, true)]
    public bool IgnoreCase { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _regex = new Regex(Pattern, RegexOptions.Compiled | (IgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None),
            UserRegex.MatchTimeout);
        _log = new SampleLog(LineCount);
        _model = _log.Load(out _lines);
        _document = new OpenDocument(_log.FilePath);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _document.Dispose();
        _lines.Dispose();
        _log.Dispose();
    }

    [Benchmark]
    public int Pipeline()
    {
        var (progress, _, lines) = Data.Search.Search.CreateSearchIndex(_model, _regex, CancellationToken.None);
        progress.Completion.GetAwaiter().GetResult();
        if (progress.Error != null)
            throw new InvalidOperationException("The search failed.", progress.Error);
        return lines.Count;
    }

    // The search over one document in the merged view.
    [Benchmark]
    public int FindMatchingLines() => _document.ViewModel.FindMatchingLines(_regex, CancellationToken.None).Count;

    // View models belong to the thread that creates them, so it stays alive until the document is closed.
    private sealed class OpenDocument : IDisposable
    {
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _ready = new();
        private Dispatcher? _dispatcher;
        private Exception? _error;

        public OpenDocument(string path)
        {
            _thread = new Thread(() => Run(path)) { IsBackground = true };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            _ready.Wait();
            if (_error != null)
                throw new InvalidOperationException("The document was not opened.", _error);
        }

        public DocumentViewModel ViewModel { get; private set; } = null!;

        public void Dispose()
        {
            _dispatcher?.InvokeShutdown();
            _thread.Join();
            _ready.Dispose();
        }

        private void Run(string path)
        {
            try
            {
                var profile = new ProfileSettings
                {
                    Name = "Benchmark",
                    InheritLegacySettings = false,
                    LogFormats = [SampleLog.Format]
                };
                _dispatcher = Dispatcher.CurrentDispatcher;
                using var settings = new ApplicationSettings(path + ".yaml");
                using var container = new Container();
                App.RegisterDependencies(container, settings, new WpfUiDispatcher(_dispatcher), new WindowsDesktopService());
                using var document = container.Resolve<Func<string, ProfileSettings, DocumentContainer>>()(path, profile);
                ViewModel = document.GetDocumentViewModel();
                ViewModel.LogViewModel.LoadingCompleted += _ready.Set;
                if (!ViewModel.LogViewModel.IsLoading)
                    _ready.Set();
                Dispatcher.Run();
            }
            catch (Exception exception)
            {
                _error = exception;
                _ready.Set();
            }
        }
    }
}
