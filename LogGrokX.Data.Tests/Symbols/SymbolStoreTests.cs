using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LogGrokX.Data.Symbols;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Data.Tests.Symbols;

[TestClass]
public class SymbolStoreTests
{
    private static readonly Guid Signature = Guid.Parse("38B3DC8D-3D1D-FADD-E67B-593D48ABEC14");
    private static readonly PdbIdentity Pdb = new("test_.pdb", Signature, 1);
    private string _root = string.Empty;

    [TestInitialize]
    public void Initialize()
    {
        _root = Path.Combine(Path.GetTempPath(), "LogGrokX.SymbolStoreTests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    public async Task FindsPdbInSymbolStoreLayout()
    {
        var expected = Write(Path.Combine("store", "test_.pdb", Pdb.Index, "test_.pdb"), PdbBuilder.Build(Signature, 1));
        var store = new SymbolStore(SymbolPath.Parse(Path.Combine(_root, "store"), _root), null);

        var result = await store.FindAsync("test_.pdb", Pdb, CancellationToken.None);

        Assert.AreEqual(expected, result.Path);
    }

    [TestMethod]
    public async Task FlatPdbMustMatchIdentity()
    {
        Write(Path.Combine("flat", "test_.pdb"), PdbBuilder.Build(Guid.NewGuid(), 1));
        var store = new SymbolStore(SymbolPath.Parse(Path.Combine(_root, "flat"), _root), null);

        var result = await store.FindAsync("test_.pdb", Pdb, CancellationToken.None);

        Assert.IsNull(result.Path);
        Assert.IsTrue(result.Attempts.Count > 0);
    }

    [TestMethod]
    public async Task FlatPdbWithoutIdentityIsAccepted()
    {
        var expected = Write(Path.Combine("flat", "kernel32.pdb"), new byte[] { 1 });
        var store = new SymbolStore(SymbolPath.Parse(Path.Combine(_root, "flat"), _root), null);

        var result = await store.FindAsync("kernel32.pdb", null, CancellationToken.None);

        Assert.AreEqual(expected, result.Path);
    }

    [TestMethod]
    public async Task DownloadsPdbFromHttpServerIntoCache()
    {
        var content = PdbBuilder.Build(Signature, 1);
        var handler = new StubHandler(request => request.RequestUri!.AbsoluteUri ==
                                                 $"https://symbols.example.com/test_.pdb/{Pdb.Index}/test_.pdb"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        var cache = Path.Combine(_root, "cache");
        var store = new SymbolStore(SymbolPath.Parse($"srv*{cache}*https://symbols.example.com", _root), new HttpClient(handler));

        var result = await store.FindAsync("test_.pdb", Pdb, CancellationToken.None);

        var expected = Path.Combine(cache, "test_.pdb", Pdb.Index, "test_.pdb");
        Assert.AreEqual(expected, result.Path);
        CollectionAssert.AreEqual(content, File.ReadAllBytes(expected));

        var cached = await new SymbolStore(SymbolPath.Parse($"srv*{cache}*https://symbols.example.com", _root), null)
            .FindAsync("test_.pdb", Pdb, CancellationToken.None);
        Assert.AreEqual(expected, cached.Path);
    }

    [TestMethod]
    public async Task FollowsFilePointerOnHttpServer()
    {
        var target = Write(Path.Combine("share", "test_.pdb"), PdbBuilder.Build(Signature, 1));
        var requests = new List<string>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request.RequestUri!.AbsolutePath);
            return request.RequestUri.AbsolutePath.EndsWith("/file.ptr", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("PATH:" + target) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var store = new SymbolStore(SymbolPath.Parse($"srv*{Path.Combine(_root, "cache")}*https://symbols.example.com", _root),
            new HttpClient(handler));

        var result = await store.FindAsync("test_.pdb", Pdb, CancellationToken.None);

        Assert.AreEqual(target, result.Path);
        Assert.AreEqual(2, requests.Count);
    }

    [TestMethod]
    public async Task ServerErrorsAreReportedInAttempts()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("offline"));
        var store = new SymbolStore(SymbolPath.Parse($"srv*{Path.Combine(_root, "cache")}*https://symbols.example.com", _root),
            new HttpClient(handler));

        var result = await store.FindAsync("test_.pdb", Pdb, CancellationToken.None);

        Assert.IsNull(result.Path);
        Assert.IsTrue(result.Attempts[^1].EndsWith("offline", StringComparison.Ordinal), result.Attempts[^1]);
    }

    [TestMethod]
    public async Task DownloadedPdbWithAnotherIdentityIsNotCached()
    {
        var handler = new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(request.RequestUri!.Host == "good.example.com"
                ? PdbBuilder.Build(Signature, 1)
                : PdbBuilder.Build(Guid.NewGuid(), 1))
        });
        var wrongCache = Path.Combine(_root, "wrong");
        var goodCache = Path.Combine(_root, "good");
        var store = new SymbolStore(SymbolPath.Parse(
            $"srv*{wrongCache}*https://wrong.example.com;srv*{goodCache}*https://good.example.com", _root), new HttpClient(handler));

        var result = await store.FindAsync("test_.pdb", Pdb, CancellationToken.None);

        Assert.AreEqual(Path.Combine(goodCache, "test_.pdb", Pdb.Index, "test_.pdb"), result.Path);
        Assert.AreEqual(0, Files(wrongCache).Length);
        Assert.IsTrue(result.Attempts.Any(attempt =>
            attempt.StartsWith("https://wrong.example.com", StringComparison.Ordinal) && attempt.Contains("does not match")));
    }

    [TestMethod]
    public async Task WrongFileInTheCacheIsDownloadedAgain()
    {
        var cached = Write(Path.Combine("cache", "test_.pdb", Pdb.Index, "test_.pdb"), "<html>Sign in</html>"u8.ToArray());
        var content = PdbBuilder.Build(Signature, 1);
        var store = CreateHttpStore(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) });

        var result = await store.FindAsync("test_.pdb", Pdb, CancellationToken.None);

        Assert.AreEqual(cached, result.Path);
        CollectionAssert.AreEqual(content, File.ReadAllBytes(cached));
    }

    [TestMethod]
    [DataRow(@"PATH:\\evil.example.com\share\test_.pdb")]
    [DataRow("PATH://evil.example.com/share/test_.pdb")]
    [DataRow(@"PATH:\\?\UNC\evil.example.com\share\test_.pdb")]
    [DataRow(@"PATH:share\test_.pdb")]
    public async Task FilePointerToUnknownHostIsNotFollowed(string pointer)
    {
        var store = CreateHttpStore(request => request.RequestUri!.AbsolutePath.EndsWith("/file.ptr", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(pointer) }
            : new HttpResponseMessage(HttpStatusCode.NotFound));

        var result = await store.FindAsync("test_.pdb", Pdb, CancellationToken.None);

        Assert.IsNull(result.Path);
        Assert.AreEqual($"{pointer[5..]}: the host of file.ptr is not in the symbol path", result.Attempts[^1]);
    }

    [TestMethod]
    public async Task FilePointerInSymbolDirectoryIsChecked()
    {
        Write(Path.Combine("server", "test_.pdb", Pdb.Index, "file.ptr"), @"PATH:\\evil.example.com\share\test_.pdb"u8.ToArray());
        var store = new SymbolStore(SymbolPath.Parse($"srv*{Path.Combine(_root, "cache")}*{Path.Combine(_root, "server")}", _root), null);

        var result = await store.FindAsync("test_.pdb", Pdb, CancellationToken.None);

        Assert.IsNull(result.Path);
        StringAssert.Contains(result.Attempts[^1], "is not in the symbol path");
    }

    [TestMethod]
    public async Task FilePointerTargetMustMatchIdentity()
    {
        var target = Write(Path.Combine("share", "test_.pdb"), PdbBuilder.Build(Guid.NewGuid(), 1));
        var store = CreateHttpStore(request => request.RequestUri!.AbsolutePath.EndsWith("/file.ptr", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("PATH:" + target) }
            : new HttpResponseMessage(HttpStatusCode.NotFound));

        var result = await store.FindAsync("test_.pdb", Pdb, CancellationToken.None);

        Assert.IsNull(result.Path);
        StringAssert.Contains(result.Attempts[^1], "does not match");
    }

    [TestMethod]
    [DataRow("C:test_.pdb")]
    [DataRow(@"..\test_.pdb")]
    public async Task FileNameWithPathIsRejected(string fileName)
    {
        var store = CreateHttpStore(_ => throw new InvalidOperationException("Unexpected request."));

        var result = await store.FindAsync(fileName, Pdb with { FileName = fileName }, CancellationToken.None);

        Assert.IsNull(result.Path);
        Assert.AreEqual(1, result.Attempts.Count);
    }

    [TestMethod]
    public async Task CancellationStopsTheDownloadAndRemovesThePartialFile()
    {
        var progress = new RecordingProgress();
        var store = CreateHttpStore(_ => Respond(new StalledStream(PdbBuilder.Build(Signature, 1)[..1000])), progress);
        using var cancellation = new CancellationTokenSource();

        var search = store.FindAsync("test_.pdb", Pdb, cancellation.Token);
        await progress.WaitForAsync(value => value.State == SymbolDownloadState.Downloading);
        Assert.IsFalse(search.IsCompleted);
        cancellation.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => search.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.AreEqual(0, Files(Path.Combine(_root, "cache")).Length);
        Assert.AreEqual(SymbolDownloadState.Finished, progress.Values[^1].State);
    }

    [TestMethod]
    public async Task DownloadWithoutNewDataIsAborted()
    {
        var store = CreateHttpStore(_ => Respond(new StalledStream(PdbBuilder.Build(Signature, 1)[..1000])),
            stallTimeout: TimeSpan.FromMilliseconds(100));

        var result = await store.FindAsync("test_.pdb", Pdb, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.IsNull(result.Path);
        StringAssert.EndsWith(result.Attempts[^1], "the server has stopped responding");
        Assert.AreEqual(0, Files(Path.Combine(_root, "cache")).Length);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SilentServerIsAbortedBeforeHeaders(bool silentPointer)
    {
        var handler = new SilentHandler(request => !silentPointer ||
                                                   request.RequestUri!.AbsolutePath.EndsWith("/file.ptr", StringComparison.Ordinal));
        var store = new SymbolStore(SymbolPath.Parse($"srv*{Path.Combine(_root, "cache")}*https://symbols.example.com", _root),
            new HttpClient(handler), stallTimeout: TimeSpan.FromMilliseconds(100));

        var result = await store.FindAsync("test_.pdb", Pdb, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.IsNull(result.Path);
        StringAssert.EndsWith(result.Attempts[^1], "the server has stopped responding");
    }

    [TestMethod]
    public async Task ProgressIsReportedOncePerSearch()
    {
        var content = PdbBuilder.Build(Signature, 1);
        var progress = new RecordingProgress();
        var store = new SymbolStore(SymbolPath.Parse(
                $"srv*{Path.Combine(_root, "a")}*https://empty.example.com;srv*{Path.Combine(_root, "b")}*https://good.example.com", _root),
            new HttpClient(new StubHandler(request => request.RequestUri!.Host == "good.example.com"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) }
                : new HttpResponseMessage(HttpStatusCode.NotFound))), progress);

        await store.FindAsync("test_.pdb", Pdb, CancellationToken.None);

        var values = progress.Values;
        Assert.AreEqual(1, values.Select(value => value.Id).Distinct().Count());
        Assert.IsTrue(values.All(value => value.FileName == "test_.pdb"));
        CollectionAssert.AreEqual(
            new[] { SymbolDownloadState.Connecting, SymbolDownloadState.Downloading, SymbolDownloadState.Finished },
            values.Select(value => value.State).Distinct().ToArray());
        Assert.AreEqual(SymbolDownloadState.Finished, values[^1].State);
        Assert.AreEqual(1, values.Count(value => value.State == SymbolDownloadState.Finished));
        Assert.AreEqual((content.Length, content.Length), (values[^2].Received, values[^2].Total));
    }

    [TestMethod]
    public async Task LocalSearchDoesNotReportDownloads()
    {
        Write(Path.Combine("flat", "test_.pdb"), PdbBuilder.Build(Signature, 1));
        var progress = new RecordingProgress();
        var store = new SymbolStore(SymbolPath.Parse(Path.Combine(_root, "flat"), _root), null, progress);

        Assert.IsNotNull((await store.FindAsync("test_.pdb", Pdb, CancellationToken.None)).Path);

        Assert.AreEqual(0, progress.Values.Length);
    }

    [TestMethod]
    public async Task ConcurrentSearchesOfTheSamePdbBothFindIt()
    {
        const int searchCount = 8;
        var content = PdbBuilder.Build(Signature, 1);
        using var allRequested = new CountdownEvent(searchCount);
        var store = CreateHttpStore(_ =>
        {
            allRequested.Signal();
            Assert.IsTrue(allRequested.Wait(TimeSpan.FromSeconds(30)));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
        });

        var results = await Task.WhenAll(Enumerable.Range(0, searchCount).Select(_ => Task.Factory.StartNew(
            () => store.FindAsync("test_.pdb", Pdb, CancellationToken.None), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap()));

        var expected = Path.Combine(_root, "cache", "test_.pdb", Pdb.Index, "test_.pdb");
        foreach (var result in results)
            Assert.AreEqual(expected, result.Path, string.Join(Environment.NewLine, result.Attempts));
        CollectionAssert.AreEqual(new[] { expected }, Files(Path.Combine(_root, "cache")));
        CollectionAssert.AreEqual(content, File.ReadAllBytes(expected));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task PdbStoredAndOpenedByAnotherSearchIsUsed(bool matches)
    {
        var target = Path.Combine("cache", "test_.pdb", Pdb.Index, "test_.pdb");
        FileStream? opened = null;
        var store = CreateHttpStore(_ =>
        {
            var path = Write(target, PdbBuilder.Build(matches ? Signature : Guid.NewGuid(), 1));
            opened = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(PdbBuilder.Build(Signature, 1))
            };
        });

        try
        {
            var result = await store.FindAsync("test_.pdb", Pdb, CancellationToken.None);

            Assert.AreEqual(matches ? Path.Combine(_root, target) : null, result.Path,
                string.Join(Environment.NewLine, result.Attempts));
            Assert.AreEqual(1, Files(Path.Combine(_root, "cache")).Length);
        }
        finally
        {
            opened?.Dispose();
        }
    }

    [TestMethod]
    public async Task CancelledSearchDoesNotAffectAnotherSearchOfTheSamePdb()
    {
        var content = PdbBuilder.Build(Signature, 1);
        var progress = new RecordingProgress();
        var requests = 0;
        var store = CreateHttpStore(_ => Interlocked.Increment(ref requests) == 1
            ? Respond(new StalledStream(content[..1000]))
            : Respond(new MemoryStream(content)), progress);
        using var cancellation = new CancellationTokenSource();
        var cancelled = store.FindAsync("test_.pdb", Pdb, cancellation.Token);
        await progress.WaitForAsync(value => value.State == SymbolDownloadState.Downloading);

        var result = await store.FindAsync("test_.pdb", Pdb, CancellationToken.None);
        cancellation.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled.WaitAsync(TimeSpan.FromSeconds(10)));
        CollectionAssert.AreEqual(new[] { result.Path }, Files(Path.Combine(_root, "cache")));
        CollectionAssert.AreEqual(content, File.ReadAllBytes(result.Path!));
    }

    private SymbolStore CreateHttpStore(Func<HttpRequestMessage, HttpResponseMessage> respond,
        IProgress<SymbolDownloadProgress>? progress = null, TimeSpan? stallTimeout = null) =>
        new(SymbolPath.Parse($"srv*{Path.Combine(_root, "cache")}*https://symbols.example.com", _root),
            new HttpClient(new StubHandler(respond)), progress, stallTimeout);

    private static HttpResponseMessage Respond(Stream content) =>
        new(HttpStatusCode.OK) { Content = new StreamContent(content) };

    private static string[] Files(string directory) =>
        Directory.Exists(directory) ? Directory.GetFiles(directory, "*", SearchOption.AllDirectories) : [];

    private string Write(string relative, byte[] content)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class SilentHandler(Func<HttpRequestMessage, bool> isSilent) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (isSilent(request))
                await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private sealed class RecordingProgress : IProgress<SymbolDownloadProgress>
    {
        private readonly List<SymbolDownloadProgress> _values = new();
        private readonly SemaphoreSlim _changed = new(0);

        public SymbolDownloadProgress[] Values
        {
            get
            {
                lock (_values)
                    return _values.ToArray();
            }
        }

        public void Report(SymbolDownloadProgress value)
        {
            lock (_values)
                _values.Add(value);
            _changed.Release();
        }

        public async Task WaitForAsync(Func<SymbolDownloadProgress, bool> condition)
        {
            while (!Values.Any(condition))
                Assert.IsTrue(await _changed.WaitAsync(TimeSpan.FromSeconds(10)));
        }
    }

    // Returns the data and then waits until the reading is cancelled.
    private sealed class StalledStream(byte[] content) : MemoryStream(content)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position == Length)
                await Task.Delay(Timeout.Infinite, cancellationToken);
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }
}
