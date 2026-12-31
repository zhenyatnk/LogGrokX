using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using BenchmarkDotNet.Attributes;
using DryIoc;
using LogGrokX.Controls;
using LogGrokX.Data;
using LogGrokX.Data.Virtualization;
using LogGrokX.MergedView;
using LogGrokX.Platform;
using LogGrokX.Search;

namespace LogGrokX.Benchmarks;

// Creating a page of merged rows, which runs on the UI thread. The rows of two files alternate.
[MemoryDiagnoser]
public class MergedRowsBenchmark
{
    private const int LinesPerFile = 50_000;
    private const int PageSize = 128;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"loggrokx-benchmark-{Guid.NewGuid():N}");
    private Container _container = null!;
    private ApplicationSettings _settings = null!;
    private SampleLog[] _logs = [];
    private DocumentContainer[] _documents = [];
    private VirtualList<MergedLine, ItemViewModel> _rows = null!;
    private int _position;

    [Params(false, true)]
    public bool Json { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        Directory.CreateDirectory(_directory);
        _settings = new ApplicationSettings(Path.Combine(_directory, "appsettings.yaml"));
        _container = new Container();
        Bootstrap.App.RegisterDependencies(_container, _settings, new WpfUiDispatcher(Dispatcher.CurrentDispatcher),
            new WindowsDesktopService());
        // The benchmark must not use the files of the user profile.
        _container.RegisterInstance(new SearchAutocompleteCache(Path.Combine(_directory, "autocomplete.json")),
            IfAlreadyRegistered.Replace);
        _container.RegisterInstance(SavedSearchPatternStore.LoadFromFile(Path.Combine(_directory, "searches.json")),
            IfAlreadyRegistered.Replace);

        var json = Json
            ? " {\"items\":[" + string.Join(',', Enumerable.Range(0, 40)
                .Select(i => $"{{\"id\":{i},\"name\":\"item {i}\",\"ok\":true}}")) + "]}"
            : string.Empty;
        var profile = new ProfileSettings { Name = "Benchmark", LogFormats = [SampleLog.Format] };
        var open = _container.Resolve<Func<string, ProfileSettings, DocumentContainer>>();
        _logs = [new SampleLog(LinesPerFile, 200, json), new SampleLog(LinesPerFile, 200, json)];
        _documents = _logs.Select(log => open(log.FilePath, profile)).ToArray();
        var sources = _documents.Select((document, i) => new MergedDocumentItem(document.GetDocumentViewModel(), i)).ToArray();
        SpinWait.SpinUntil(() => sources.All(source => source.Document.LineCount == LinesPerFile));

        var lines = Enumerable.Range(0, LinesPerFile * 2).Select(i => new MergedLineRef(i % 2, i / 2, i)).ToArray();
        var data = new MergedDataSnapshot(lines, sources, new TimeIndex(), [], true, [LinesPerFile, LinesPerFile]);
        var decodedParts = new DecodedPartsState();
        _rows = new VirtualList<MergedLine, ItemViewModel>(new MergedLineProvider(new MergedViewSnapshot(data, lines, null)),
            row => new MergedLineViewModel(sources[row.Line.SourceIndex], row.Line, row.Text, decodedParts: decodedParts));
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        foreach (var document in _documents)
            document.Dispose();
        _container.Dispose();
        _settings.Dispose();
        foreach (var log in _logs)
            log.Dispose();
        Directory.Delete(_directory, true);
    }

    // Every call needs a page that is not cached.
    [Benchmark]
    public ItemViewModel NewPage() => _rows[_position = (_position + PageSize) % (LinesPerFile * 2 - PageSize)];
}
