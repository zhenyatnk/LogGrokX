#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LogGrokX.Localization;
using LogGrokX.Platform;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class UpdateCheckServiceTests
{
    private const string ReleasesPage = "https://github.com/zhenyatnk/LogGrokX/releases/";
    private const string ReleasesApi = "https://api.github.com/repos/zhenyatnk/LogGrokX/releases/";
    private const string ChecksumName = "SHA256SUMS.txt";
    private const string Notes = "What's new in this release";
    private static readonly string NewerTag = $"v{UpdateVersion.Parse(BuildInfo.Version)!.Major + 1}.0.0";
    private static readonly byte[] InstallerBytes = [1, 2, 3, 4];

    [TestMethod]
    public async Task CheckNowAsyncPublishesNewReleaseFromRedirectAndApi()
    {
        using var fixture = new Fixture();
        fixture.ExpectLatestRedirect(NewerTag);
        fixture.Expect(ReleasesApi + "tags/" + NewerTag, () => ReleaseResponse(fixture.Release));
        var statuses = new List<UpdateStatus>();
        fixture.Service.StatusChanged += () => statuses.Add(fixture.Service.Status);

        var release = await fixture.Service.CheckNowAsync();

        Assert.IsNotNull(release);
        Assert.AreEqual(NewerTag, release.Tag);
        Assert.AreEqual(fixture.Release.PageUrl, release.PageUrl);
        Assert.AreEqual(Notes, release.Notes);
        Assert.AreEqual(fixture.Release.Assets[fixture.InstallerName], release.Assets[fixture.InstallerName]);
        Assert.AreSame(release, fixture.Presenter.Shown.Single());
        CollectionAssert.AreEqual(new[] { new UpdateStatus(UpdateState.Available, NewerTag, 0) }, statuses);
        Assert.IsTrue(File.Exists(fixture.DataPath("last-update-check.settings")));
        using var restored = fixture.CreateService();
        Assert.AreEqual(fixture.Service.Status, restored.Status);
    }

    [TestMethod]
    public async Task CheckNowAsyncDoesNotFetchDetailsOrShowWindowForCurrentVersion()
    {
        using var fixture = new Fixture();
        var currentTag = $"v{UpdateVersion.Parse(BuildInfo.Version)}";
        fixture.ExpectLatestRedirect(currentTag);

        var release = await fixture.Service.CheckNowAsync();

        Assert.IsNotNull(release);
        Assert.AreEqual(currentTag, release.Tag);
        Assert.IsEmpty(release.Assets);
        Assert.IsEmpty(fixture.Presenter.Shown);
        Assert.AreEqual(UpdateState.None, fixture.Service.Status.State);
    }

    [TestMethod]
    public async Task CheckNowAsyncReturnsNullWhenNeitherEndpointIdentifiesLatestRelease()
    {
        using var fixture = new Fixture();
        fixture.Expect(ReleasesPage + "latest", () => new HttpResponseMessage(HttpStatusCode.OK), allowAutoRedirect: false);
        fixture.Expect(ReleasesApi + "latest", () => new HttpResponseMessage(HttpStatusCode.NotFound));

        Assert.IsNull(await fixture.Service.CheckNowAsync());
        Assert.IsEmpty(fixture.Presenter.Shown);
        Assert.AreEqual(UpdateState.None, fixture.Service.Status.State);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Forbidden)]
    [DataRow(HttpStatusCode.TooManyRequests)]
    public async Task CheckNowAsyncUsesFallbackAssetsAndSkipsApiDuringBackoff(HttpStatusCode statusCode)
    {
        using var fixture = new Fixture();
        fixture.ExpectLatestRedirect(NewerTag);
        fixture.Expect(ReleasesApi + "tags/" + NewerTag, () =>
        {
            var response = new HttpResponseMessage(statusCode);
            if (statusCode == HttpStatusCode.Forbidden)
            {
                response.Headers.Add("X-RateLimit-Remaining", "0");
                response.Headers.Add("X-RateLimit-Reset", DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()
                    .ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(1));
            }
            return response;
        });
        fixture.ExpectLatestRedirect(NewerTag);

        var first = await fixture.Service.CheckNowAsync();
        var second = await fixture.Service.CheckNowAsync();

        foreach (var release in new[] { first, second })
        {
            Assert.IsNotNull(release);
            Assert.AreEqual(NewerTag, release.Tag);
            Assert.AreEqual(ReleasesPage + "tag/" + NewerTag, release.PageUrl);
            Assert.AreEqual(UpdateCheckService.FallbackReleaseNotes, release.Notes);
            var download = $"{ReleasesPage}download/{NewerTag}/";
            Assert.AreEqual(download + fixture.InstallerName, release.Assets[fixture.InstallerName]);
            Assert.AreEqual(download + ChecksumName, release.Assets[ChecksumName]);
        }
        Assert.HasCount(2, fixture.Presenter.Shown);
        Assert.AreEqual(new UpdateStatus(UpdateState.Available, NewerTag, 0), fixture.Service.Status);
    }

    [TestMethod]
    public async Task DownloadInstallerAsyncVerifiesChecksumAndPublishesReady()
    {
        using var fixture = new Fixture();
        fixture.ExpectDownload();
        var progress = new List<double>();
        var states = new List<UpdateState>();
        fixture.Service.StatusChanged += () => states.Add(fixture.Service.Status.State);

        await fixture.Service.DownloadInstallerAsync(fixture.Release, new ProgressReporter(progress.Add), CancellationToken.None);

        Assert.IsTrue(fixture.Service.HasPendingInstall);
        Assert.AreEqual(new UpdateStatus(UpdateState.Ready, NewerTag, 100), fixture.Service.Status);
        CollectionAssert.AreEqual(new[] { UpdateState.Downloading, UpdateState.Downloading, UpdateState.Ready }, states);
        CollectionAssert.AreEqual(new[] { 1.0 }, progress);
        CollectionAssert.AreEqual(InstallerBytes, File.ReadAllBytes(fixture.InstallerPath));
        CollectionAssert.AreEqual(new[] { fixture.InstallerPath }, Directory.GetFiles(fixture.DownloadDirectory));
        var pending = JsonSerializer.Deserialize<PendingRelease>(File.ReadAllText(fixture.DataPath("pending-update.json")));
        Assert.AreEqual(new PendingRelease(NewerTag, Notes, fixture.Release.PageUrl), pending);
    }

    [TestMethod]
    public async Task DownloadInstallerAsyncRejectsChecksumMismatch()
    {
        using var fixture = new Fixture();
        fixture.ExpectDownload(Convert.ToHexString(SHA256.HashData(new byte[] { 5 })));

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => fixture.DownloadAsync());

        Assert.AreEqual(Strings.Get("ChecksumMismatch"), exception.Message);
        fixture.AssertDownloadDiscarded();
    }

    [TestMethod]
    public async Task DownloadInstallerAsyncRejectsTruncatedContent()
    {
        using var fixture = new Fixture();
        fixture.Expect(fixture.Release.Assets[fixture.InstallerName], () =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(InstallerBytes) };
            response.Content.Headers.ContentLength = InstallerBytes.Length * 2;
            return response;
        });
        var progress = new List<double>();

        await Assert.ThrowsExactlyAsync<IOException>(() => fixture.Service.DownloadInstallerAsync(fixture.Release,
            new ProgressReporter(progress.Add), CancellationToken.None));

        CollectionAssert.AreEqual(new[] { 0.5 }, progress);
        fixture.AssertDownloadDiscarded();
    }

    [TestMethod]
    public async Task DownloadInstallerAsyncDiscardsPartialFileWhenCancelledAfterFirstWrite()
    {
        using var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        fixture.Expect(fixture.Release.Assets[fixture.InstallerName], () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[100_000])
        });
        var progress = new List<double>();

        await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Service.DownloadInstallerAsync(fixture.Release,
            new ProgressReporter(value =>
            {
                progress.Add(value);
                cancellation.Cancel();
            }), cancellation.Token));

        Assert.IsTrue(progress.Single() is > 0 and < 1);
        fixture.AssertDownloadDiscarded();
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task LaunchPendingInstallerUsesInstallScopeAndRequestedRestart(bool perMachine, bool restart)
    {
        using var fixture = new Fixture(perMachine);
        fixture.Service.LaunchPendingInstaller();
        Assert.IsEmpty(fixture.Launched);
        fixture.ExpectDownload();
        await fixture.DownloadAsync();
        if (restart)
        {
            Assert.IsTrue(fixture.Service.RestartAndInstall([new UpdateRestartDocument("session.log")]));
            Assert.IsTrue(fixture.Lifetime.ShutdownRequested);
            Assert.AreEqual("session.log",
                UpdateCheckService.TakeRestartDocuments(fixture.DataPath("update-restart.json")).Single().DocumentId);
        }

        fixture.Service.LaunchPendingInstaller();

        var startInfo = fixture.Launched.Single();
        Assert.AreEqual("powershell.exe", startInfo.FileName);
        Assert.IsTrue(startInfo.CreateNoWindow);
        Assert.IsFalse(startInfo.UseShellExecute);
        StringAssert.Contains(startInfo.Arguments, $"Wait-Process -Id {Environment.ProcessId}");
        StringAssert.Contains(startInfo.Arguments, $"Start-Process -FilePath '{fixture.InstallerPath.Replace("'", "''")}'");
        StringAssert.Contains(startInfo.Arguments, $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /AUTOUPDATE=1 /LANG={LocalizationService.InstallerLanguage}");
        StringAssert.Contains(startInfo.Arguments, perMachine ? "/ALLUSERS" : "/CURRENTUSER");
        Assert.AreEqual(perMachine, startInfo.Arguments.Contains("-Verb RunAs", StringComparison.Ordinal));
        Assert.AreEqual(restart, startInfo.Arguments.Contains(" -Wait } finally", StringComparison.Ordinal));
        Assert.AreEqual(restart, startInfo.Arguments.Contains("--restore-update", StringComparison.Ordinal));
        if (restart)
            StringAssert.Contains(startInfo.Arguments, Path.Combine(fixture.InstallDirectory, "LogGrokX.exe").Replace("'", "''"));

        File.Delete(fixture.InstallerPath);
        fixture.Service.LaunchPendingInstaller();
        Assert.HasCount(1, fixture.Launched);
    }

    [TestMethod]
    public async Task SkipVersionClearsAvailableUpdateAndSuppressesRestore()
    {
        using var fixture = new Fixture();
        fixture.ExpectLatestRedirect(NewerTag);
        fixture.Expect(ReleasesApi + "tags/" + NewerTag, () => ReleaseResponse(fixture.Release));
        await fixture.Service.CheckNowAsync();
        var availablePath = fixture.DataPath("available-update.json");
        var availableJson = File.ReadAllText(availablePath);
        var statuses = new List<UpdateStatus>();
        fixture.Service.StatusChanged += () => statuses.Add(fixture.Service.Status);

        var skippedTag = NewerTag.ToUpperInvariant();
        fixture.Service.SkipVersion(skippedTag);

        var noUpdate = new UpdateStatus(UpdateState.None, null, 0);
        Assert.AreEqual(skippedTag, File.ReadAllText(fixture.DataPath("skipped-update.settings")));
        Assert.IsFalse(File.Exists(availablePath));
        Assert.AreEqual(noUpdate, fixture.Service.Status);
        CollectionAssert.AreEqual(new[] { noUpdate }, statuses);

        File.WriteAllText(availablePath, availableJson);
        using var restored = fixture.CreateService();
        Assert.AreEqual(noUpdate, restored.Status);
        Assert.IsFalse(File.Exists(availablePath));
    }

    private static HttpResponseMessage ReleaseResponse(ReleaseInfo release) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new
        {
            tag_name = release.Tag,
            html_url = release.PageUrl,
            body = release.Notes,
            assets = release.Assets.Select(asset => new { name = asset.Key, browser_download_url = asset.Value })
        }))
    };

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("LogGrokX'update-");
        private readonly ApplicationSettings _settings = new();
        private readonly Queue<(string Url, bool AllowAutoRedirect, Func<HttpResponseMessage> Respond)> _requests = new();

        public Fixture(bool perMachine = false)
        {
            var architecture = RuntimeInformation.ProcessArchitecture == Architecture.X86 ? "x86" : "x64";
            InstallerName = $"LogGrokX-{NewerTag[1..]}-{architecture}-setup.exe";
            Release = new ReleaseInfo(NewerTag, ReleasesPage + "tag/" + NewerTag, Notes, new Dictionary<string, string>
            {
                [InstallerName] = "https://updates.example/installer",
                [ChecksumName] = "https://updates.example/checksums"
            });
            DownloadDirectory = Path.Combine(_root.FullName, "download");
            InstallDirectory = perMachine
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LogGrokX")
                : Path.Combine(_root.FullName, "install");
            Service = CreateService();
        }

        public UpdateCheckService Service { get; }
        public PresenterStub Presenter { get; } = new();
        public LifetimeStub Lifetime { get; } = new();
        public List<ProcessStartInfo> Launched { get; } = [];
        public ReleaseInfo Release { get; }
        public string InstallerName { get; }
        public string DownloadDirectory { get; }
        public string InstallDirectory { get; }
        public string InstallerPath => Path.Combine(DownloadDirectory, InstallerName);

        public string DataPath(string name) => Path.Combine(_root.FullName, name);

        public UpdateCheckService CreateService() =>
            new(_settings, Presenter, TestServices.Inline, Lifetime, CreateClient, DataPath,
                DownloadDirectory, InstallDirectory, Launched.Add);

        public Task DownloadAsync() =>
            Service.DownloadInstallerAsync(Release, new ProgressReporter(_ => { }), CancellationToken.None);

        public void Expect(string url, Func<HttpResponseMessage> respond, bool allowAutoRedirect = true) =>
            _requests.Enqueue((url, allowAutoRedirect, respond));

        public void ExpectLatestRedirect(string tag) => Expect(ReleasesPage + "latest", () =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("/zhenyatnk/LogGrokX/releases/tag/" + tag, UriKind.Relative);
            return response;
        }, allowAutoRedirect: false);

        public void ExpectDownload(string? checksum = null)
        {
            Expect(Release.Assets[InstallerName], () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(InstallerBytes)
            });
            checksum ??= Convert.ToHexString(SHA256.HashData(InstallerBytes)).ToLowerInvariant();
            Expect(Release.Assets[ChecksumName], () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"{checksum}  {InstallerName}\n")
            });
        }

        public void AssertDownloadDiscarded()
        {
            Assert.AreEqual(new UpdateStatus(UpdateState.Available, NewerTag, 0), Service.Status);
            Assert.IsFalse(Service.HasPendingInstall);
            Assert.IsEmpty(Directory.GetFiles(DownloadDirectory));
            Assert.IsFalse(File.Exists(DataPath("pending-update.json")));
        }

        private HttpClient CreateClient(TimeSpan timeout, bool allowAutoRedirect) => new(new Handler(request =>
        {
            Assert.IsTrue(_requests.TryDequeue(out var expected), $"Unexpected HTTP request: {request.RequestUri}");
            Assert.AreEqual(expected.Url, request.RequestUri?.AbsoluteUri);
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual(expected.AllowAutoRedirect, allowAutoRedirect);
            return expected.Respond!();
        })) { Timeout = timeout };

        public void Dispose()
        {
            Service.Dispose();
            _settings.Dispose();
            _root.Delete(recursive: true);
            Assert.IsEmpty(_requests);
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class ProgressReporter(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    private sealed class PresenterStub : IUpdatePresenter
    {
        public List<ReleaseInfo> Shown { get; } = [];

        public void ShowUpdate(IUpdateService service, ReleaseInfo release, Action closed)
        {
            Shown.Add(release);
            closed();
        }
    }

    private sealed class LifetimeStub : IApplicationLifetime
    {
        public bool ShutdownRequested { get; private set; }

        public void Shutdown() => ShutdownRequested = true;
    }
}
