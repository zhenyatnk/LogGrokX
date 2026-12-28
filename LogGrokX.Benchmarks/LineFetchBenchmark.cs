using BenchmarkDotNet.Attributes;
using LogGrokX.Data;
using LogGrokX.Data.Virtualization;

namespace LogGrokX.Benchmarks;

[MemoryDiagnoser]
public class LineFetchBenchmark
{
    private const int LineCount = 400_000;
    private const int PageSize = 128;

    private readonly (int, string)[] _page = new (int, string)[PageSize];
    private SampleLog _log = null!;
    private LineProvider _lines = null!;
    private VirtualList<(int index, string text), string> _list = null!;
    private int _position;

    [GlobalSetup]
    public void Setup()
    {
        _log = new SampleLog(LineCount);
        _log.Load(out _lines);
        _list = new VirtualList<(int index, string text), string>(_lines, line => line.text);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _lines.Dispose();
        _log.Dispose();
    }

    [Benchmark]
    public void FetchPage()
    {
        _lines.Fetch(NextPosition(PageSize), _page);
    }

    // Every call needs a page that is not cached, so it also evicts the oldest one.
    [Benchmark]
    public string VirtualListNewPage() => _list[NextPosition(PageSize)];

    [Benchmark]
    public string VirtualListCachedPage() => _list[_position = (_position + 1) % PageSize];

    private int NextPosition(int step) => _position = (_position + step) % (LineCount - PageSize);
}
