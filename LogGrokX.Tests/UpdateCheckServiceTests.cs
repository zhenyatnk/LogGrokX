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
using System.Text;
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
    [DataRow("date")]
    [DataRow("json")]
    [DataRow("tag")]
    [DataRow("network")]
    public async Task ReleaseIsOfferedWithoutNotesWhenTheApiFails(string failure)
    {
        using var fixture = new Fixture();
        fixture.ExpectLatestRedirect(NewerTag);
        fixture.Expect(ReleasesApi + "tags/" + NewerTag, () =>
        {
            if (failure == "network")
                throw new HttpRequestException("Connection reset");
            var response = new HttpResponseMessage(failure == "date" ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK)
            {
                Content = new StringContent(failure == "json" ? "{" : "{\"tag_name\": \"..\"}")
            };
            if (failure == "date")
                response.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddHours(1));
            return response;
        });

        var release = await fixture.Service.CheckNowAsync();

        Assert.IsNotNull(release);
        Assert.AreEqual(NewerTag, release.Tag);
        Assert.AreEqual(UpdateCheckService.FallbackReleaseNotes, release.Notes);
    }

    [TestMethod]
    public void MetadataAndDownloadsKeepSeparatePoliciesAndShareHandlerLifetime()
    {
        var handler = new Handler(_ => throw new InvalidOperationException());
        var clients = new UpdateHttpClients(handler);
        Assert.AreEqual(TimeSpan.FromSeconds(10), clients.Metadata.Timeout);
        Assert.AreEqual(Timeout.InfiniteTimeSpan, clients.Assets.Timeout);
        Assert.AreEqual(128 * 1024L, clients.Assets.MaxResponseContentBufferSize);
        Assert.IsEmpty(clients.Metadata.DefaultRequestHeaders.Accept);
        clients.Metadata.Dispose();
        Assert.IsFalse(handler.IsDisposed);
        clients.Dispose();
        Assert.IsTrue(handler.IsDisposed);
    }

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
        fixture.Expect(ReleasesPage + "latest", () => new HttpResponseMessage(HttpStatusCode.OK));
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
    public async Task DownloadInstallerAsyncRejectsMissingChecksumAsset()
    {
        using var fixture = new Fixture();
        var assets = new Dictionary<string, string>(fixture.Release.Assets);
        assets.Remove(ChecksumName);

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => fixture.DownloadAsync(fixture.Release with { Assets = assets }));

        Assert.AreEqual(Strings.Get("ChecksumUnavailable"), exception.Message);
        fixture.AssertDownloadDiscarded();
    }

    [TestMethod]
    [DataRow(HttpStatusCode.NotFound, "")]
    [DataRow(HttpStatusCode.OK, "a checksum for another installer")]
    [DataRow(HttpStatusCode.OK, "invalid *{installer}")]
    public async Task DownloadInstallerAsyncRejectsMissingOrInvalidChecksumEntry(HttpStatusCode status, string manifest)
    {
        using var fixture = new Fixture();
        fixture.ExpectInstaller();
        fixture.Expect(fixture.Release.Assets[ChecksumName], () => new HttpResponseMessage(status)
        {
            Content = new StringContent(manifest.Replace("{installer}", fixture.InstallerName))
        });

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => fixture.DownloadAsync());

        Assert.AreEqual(Strings.Get("ChecksumUnavailable"), exception.Message);
        fixture.AssertDownloadDiscarded();
    }

    [TestMethod]
    [DataRow("https://updates.example/installer", false)]
    [DataRow("http://github.com/zhenyatnk/LogGrokX/releases/download/{tag}/{asset}", false)]
    [DataRow("https://github.com/other/LogGrokX/releases/download/{tag}/{asset}", false)]
    [DataRow("https://updates.example/checksums", true)]
    public async Task DownloadInstallerAsyncRejectsUntrustedAssetUrl(string url, bool checksum)
    {
        using var fixture = new Fixture();
        var asset = checksum ? ChecksumName : fixture.InstallerName;
        var assets = new Dictionary<string, string>(fixture.Release.Assets)
        {
            [asset] = url.Replace("{tag}", NewerTag).Replace("{asset}", asset)
        };
        var release = fixture.Release with { Assets = assets, PageUrl = "https://updates.example/" };
        Directory.CreateDirectory(fixture.InstallDirectory);
        File.WriteAllBytes(Path.Combine(fixture.InstallDirectory, "unins000.exe"), []);
        File.WriteAllText(fixture.DataPath("available-update.json"), JsonSerializer.Serialize(release));
        using var restored = fixture.CreateService();

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => fixture.DownloadAsync(release));

        Assert.AreEqual(Strings.Get(checksum ? "ChecksumUnavailable" : "InstallerUnavailable"), exception.Message);
        Assert.AreEqual(UpdateState.Available, restored.Status.State);
        await restored.DownloadAvailableAsync();
        Assert.AreEqual(fixture.Release.PageUrl, fixture.Presenter.Shown.Single().PageUrl);
        fixture.AssertDownloadDiscarded();
    }

    [TestMethod]
    public async Task DownloadInstallerAsyncFollowsGitHubReleaseAssetRedirects()
    {
        using var fixture = new Fixture();
        const string installer = "https://release-assets.githubusercontent.com/installer?token=example";
        const string checksums = "https://objects.githubusercontent.com/checksums?token=example";
        fixture.Expect(fixture.Release.Assets[fixture.InstallerName], () => Redirect(installer));
        fixture.ExpectInstaller(installer);
        fixture.Expect(fixture.Release.Assets[ChecksumName], () => Redirect(checksums));
        fixture.ExpectChecksum(checksums);

        await fixture.DownloadAsync();

        Assert.IsTrue(fixture.Service.HasPendingInstall);
        CollectionAssert.AreEqual(InstallerBytes, File.ReadAllBytes(fixture.InstallerPath));
    }

    [TestMethod]
    [DataRow("https://updates.example/installer")]
    [DataRow("http://release-assets.githubusercontent.com/installer")]
    public async Task DownloadInstallerAsyncRejectsUntrustedRedirect(string redirect)
    {
        using var fixture = new Fixture();
        fixture.Expect(fixture.Release.Assets[fixture.InstallerName], () => Redirect(redirect));

        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => fixture.DownloadAsync());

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
    [DataRow(false)]
    [DataRow(true)]
    public async Task DownloadInstallerAsyncTimesOutWhileReadingBody(bool checksum)
    {
        using var fixture = new Fixture(downloadTimeout: TimeSpan.FromSeconds(1));
        using var stream = new StalledStream();
        if (checksum) fixture.ExpectInstaller();
        fixture.Expect(fixture.Release.Assets[checksum ? ChecksumName : fixture.InstallerName], () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(stream)
        });

        var exception = await Assert.ThrowsExactlyAsync<TimeoutException>(
            () => fixture.DownloadAsync().WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.AreEqual(Strings.Get("UpdateDownloadTimeout"), exception.Message);
        Assert.IsTrue(stream.ReadStarted.Task.IsCompletedSuccessfully);
        fixture.AssertDownloadDiscarded();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DisposedClientIsCancellationOnlyDuringShutdown(bool shutdown)
    {
        using var fixture = new Fixture();
        fixture.Expect(fixture.Release.Assets[fixture.InstallerName], () =>
        {
            if (shutdown) fixture.Service.Dispose();
            throw new ObjectDisposedException(nameof(HttpClient));
        });

        if (shutdown)
            await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.DownloadAsync());
        else
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => fixture.DownloadAsync());
        fixture.AssertDownloadDiscarded();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DisposingUpdaterCancelsInFlightDownloadAndDiscardsPartialFile(bool checksum)
    {
        using var fixture = new Fixture();
        using var stream = new StalledStream();
        if (checksum) fixture.ExpectInstaller();
        fixture.Expect(fixture.Release.Assets[checksum ? ChecksumName : fixture.InstallerName],
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
        var download = fixture.DownloadAsync();
        await stream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        fixture.Service.Dispose();

        await Assert.ThrowsAsync<OperationCanceledException>(() => download.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.IsTrue(download.IsCanceled);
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
                fixture.Restart.TakeRestartDocuments().Single().DocumentId);
        }

        fixture.Service.LaunchPendingInstaller();

        var startInfo = fixture.Launched.Single();
        Assert.AreEqual(fixture.InstallerPath, startInfo.FileName);
        Assert.IsFalse(startInfo.UseShellExecute);
        Assert.IsEmpty(startInfo.Verb);
        var expected = new List<string>
        {
            "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/AUTOUPDATE=1",
            "/LANG=" + LocalizationService.InstallerLanguage,
            perMachine ? "/ALLUSERS" : "/CURRENTUSER",
            "/WAITPID=" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
            "/UPDATELOG=" + UpdateCheckService.UpdateLogPath
        };
        if (restart)
            expected.Add("/RESTARTAPP=" + Path.Combine(fixture.InstallDirectory, "LogGrokX.exe"));
        CollectionAssert.AreEqual(expected, startInfo.ArgumentList.ToArray());
        Assert.IsTrue(fixture.InstallerWasLockedAtLaunch);

        File.Delete(fixture.InstallerPath);
        fixture.Service.LaunchPendingInstaller();
        Assert.HasCount(1, fixture.Launched);
    }

    [TestMethod]
    public async Task LaunchPendingInstallerRejectsChangedInstaller()
    {
        using var fixture = new Fixture(perMachine: true);
        fixture.ExpectDownload();
        await fixture.DownloadAsync();
        File.WriteAllBytes(fixture.InstallerPath, [1, 2, 3, 5]);

        fixture.Service.LaunchPendingInstaller();

        Assert.IsEmpty(fixture.Launched);
    }

    [TestMethod]
    public async Task LaunchPendingInstallerRejectsInvalidSignature()
    {
        using var fixture = new Fixture { SignatureAcceptable = false };
        fixture.ExpectDownload();
        await fixture.DownloadAsync();

        fixture.Service.LaunchPendingInstaller();

        Assert.IsEmpty(fixture.Launched);
    }

    [TestMethod]
    public void InstallerSignatureAcceptsUnsignedAndRejectsDamagedExecutables()
    {
        var directory = Directory.CreateTempSubdirectory("LogGrokX-signature-");
        try
        {
            var path = Path.Combine(directory.FullName, "app.exe");
            File.Copy(typeof(UpdateCheckService).Assembly.Location, path);
            Assert.IsTrue(InstallerSignature.IsValidOrAbsent(path));

            // The runtime library carries an embedded Microsoft signature.
            File.Copy(typeof(object).Assembly.Location, path, overwrite: true);
            Assert.IsTrue(InstallerSignature.IsValidOrAbsent(path));

            var bytes = File.ReadAllBytes(path);
            bytes[bytes.Length / 2] ^= 0xFF;
            File.WriteAllBytes(path, bytes);
            Assert.IsFalse(InstallerSignature.IsValidOrAbsent(path));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task RestartAndInstallRejectsChangedInstallerBeforeShuttingDown()
    {
        using var fixture = new Fixture(perMachine: true);
        fixture.ExpectDownload();
        await fixture.DownloadAsync();
        File.WriteAllBytes(fixture.InstallerPath, [1, 2, 3, 5]);

        Assert.IsFalse(fixture.Service.RestartAndInstall([new UpdateRestartDocument("session.log")]));

        Assert.IsFalse(fixture.Lifetime.ShutdownRequested);
        Assert.IsFalse(fixture.Service.HasPendingInstall);
        Assert.AreEqual(UpdateState.Available, fixture.Service.Status.State);
        Assert.IsFalse(File.Exists(fixture.DataPath("update-restart.json")));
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

    [TestMethod]
    public void AutomaticCheckRunsOnceADayUntilTheServiceStops()
    {
        using var fixture = new Fixture();
        using var service = fixture.CreateService(new TimerDispatcher(out var timers));
        fixture.ExpectLatestRedirect(NewerTag);
        fixture.Expect(ReleasesApi + "tags/" + NewerTag, () => ReleaseResponse(fixture.Release));

        service.CheckOnStartup();
        Assert.AreEqual(NewerTag, fixture.Presenter.Shown.Single().Tag);
        timers.Single().Tick();
        Assert.HasCount(1, fixture.Presenter.Shown);

        File.WriteAllText(fixture.DataPath("last-update-check.settings"), "damaged");
        fixture.ExpectLatestRedirect(NewerTag);
        timers.Single().Tick();
        Assert.HasCount(2, fixture.Presenter.Shown);

        service.Dispose();
        Assert.IsFalse(timers.Single().IsEnabled);
        File.Delete(fixture.DataPath("last-update-check.settings"));
        timers.Single().Tick();
        Assert.HasCount(2, fixture.Presenter.Shown);
    }

    [TestMethod]
    public void AutomaticCheckIgnoresSkippedVersionAndNetworkFailure()
    {
        using var fixture = new Fixture();
        using var service = fixture.CreateService(new TimerDispatcher(out var timers));
        File.WriteAllText(fixture.DataPath("skipped-update.settings"), NewerTag);
        fixture.ExpectLatestRedirect(NewerTag);
        service.CheckOnStartup();

        File.Delete(fixture.DataPath("last-update-check.settings"));
        fixture.Expect(ReleasesPage + "latest", () => throw new HttpRequestException("offline"));
        timers.Single().Tick();

        File.Delete(fixture.DataPath("last-update-check.settings"));
        fixture.ExpectLatestRedirect($"v{UpdateVersion.Parse(BuildInfo.Version)}");
        timers.Single().Tick();

        Assert.IsEmpty(fixture.Presenter.Shown);
        Assert.AreEqual(UpdateState.None, service.Status.State);
    }

    [TestMethod]
    public void DisabledAutomaticCheckDoesNotUseTheNetwork()
    {
        using var fixture = new Fixture();
        fixture.UpdateMode = ViewSettings.UpdateModeKind.Disabled;
        using var service = fixture.CreateService(new TimerDispatcher(out _));

        service.CheckOnStartup();

        Assert.IsEmpty(fixture.Presenter.Shown);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InstalledApplicationDownloadsTheUpdateInBackground(bool fails)
    {
        using var fixture = new Fixture();
        fixture.UpdateMode = ViewSettings.UpdateModeKind.Install;
        Directory.CreateDirectory(fixture.InstallDirectory);
        File.WriteAllBytes(Path.Combine(fixture.InstallDirectory, "unins000.exe"), []);
        using var service = fixture.CreateService(new TimerDispatcher(out _));
        fixture.ExpectLatestRedirect(NewerTag);
        fixture.Expect(ReleasesApi + "tags/" + NewerTag, () => ReleaseResponse(fixture.Release));
        if (fails)
            fixture.Expect(fixture.Release.Assets[fixture.InstallerName], () => throw new HttpRequestException("offline"));
        else
            fixture.ExpectDownload();

        service.CheckOnStartup();
        await WaitAsync(() => service.Status.State == (fails ? UpdateState.Available : UpdateState.Ready));

        Assert.AreEqual(!fails, service.HasPendingInstall);
        if (fails)
        {
            fixture.ExpectDownload();
            await service.DownloadAvailableAsync();
            Assert.AreEqual(UpdateState.Ready, service.Status.State);
        }
        await service.DownloadAvailableAsync();
        Assert.IsEmpty(fixture.Presenter.Shown);
    }

    [TestMethod]
    public async Task FailedManualDownloadKeepsTheUpdateAvailable()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(fixture.InstallDirectory);
        File.WriteAllBytes(Path.Combine(fixture.InstallDirectory, "unins000.exe"), []);
        File.WriteAllText(fixture.DataPath("available-update.json"), JsonSerializer.Serialize(fixture.Release));
        using var service = fixture.CreateService();
        fixture.Expect(fixture.Release.Assets[fixture.InstallerName], () => throw new HttpRequestException("offline"));

        await service.DownloadAvailableAsync();

        Assert.AreEqual(new UpdateStatus(UpdateState.Available, NewerTag, 0), service.Status);
        Assert.IsFalse(service.RestartAndInstall([]));
    }

    [TestMethod]
    public async Task UnavailableDataDirectoryDoesNotBreakTheCheck()
    {
        using var fixture = new Fixture();
        foreach (var name in new[] { "last-update-check.settings", "available-update.json", "skipped-update.settings" })
            Directory.CreateDirectory(fixture.DataPath(name));
        using var service = fixture.CreateService();
        fixture.ExpectLatestRedirect(NewerTag);
        fixture.Expect(ReleasesApi + "tags/" + NewerTag, () => ReleaseResponse(fixture.Release));

        await service.CheckNowAsync();
        Assert.AreEqual(UpdateState.Available, service.Status.State);
        service.SkipVersion(NewerTag);

        Assert.AreEqual(UpdateState.None, service.Status.State);
    }

    [TestMethod]
    public async Task DamagedAvailableReleaseAndLostInstallerAreDropped()
    {
        using var fixture = new Fixture();
        File.WriteAllText(fixture.DataPath("available-update.json"), "{");
        using (var restored = fixture.CreateService())
            Assert.AreEqual(UpdateState.None, restored.Status.State);
        Assert.IsFalse(File.Exists(fixture.DataPath("available-update.json")));

        fixture.ExpectDownload();
        await fixture.DownloadAsync();
        File.Delete(fixture.InstallerPath);
        fixture.Service.LaunchPendingInstaller();
        Assert.IsEmpty(fixture.Launched);
        Assert.IsFalse(fixture.Service.RestartAndInstall([]));
        Assert.AreEqual(UpdateState.Available, fixture.Service.Status.State);
    }

    [TestMethod]
    public async Task EndlessRedirectIsRejected()
    {
        using var fixture = new Fixture();
        const string url = "https://release-assets.githubusercontent.com/installer";
        fixture.Expect(fixture.Release.Assets[fixture.InstallerName], () => Redirect(url));
        fixture.Repeat(url, () => Redirect(url));

        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => fixture.DownloadAsync());

        fixture.AssertDownloadDiscarded();
    }

    private static async Task WaitAsync(Func<bool> ready)
    {
        for (var i = 0; i < 500 && !ready(); i++)
            await Task.Delay(10);
        Assert.IsTrue(ready());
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

    private static HttpResponseMessage Redirect(string url) => new(HttpStatusCode.Redirect)
    {
        Headers = { Location = new Uri(url, UriKind.RelativeOrAbsolute) }
    };

    [TestMethod]
    public async Task PendingReleaseIsVersionGatedAndConsumedOnlyOnce()
    {
        using var fixture = new Fixture();
        fixture.ExpectDownload();
        await fixture.DownloadAsync();
        var readers = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(fixture.Restart.TakePendingReleaseForCurrentVersion));
        var results = await Task.WhenAll(readers);
        var pending = results.OfType<PendingRelease>().Single();
        Assert.AreEqual(fixture.Release.Notes, pending.Notes);
        Assert.AreEqual(fixture.Release.PageUrl, pending.PageUrl);

        fixture.Restart.SavePendingRelease(fixture.Release);
        var otherVersion = new UpdateRestartStore(fixture.DataPath, "1.0");
        Assert.IsNull(otherVersion.TakePendingReleaseForCurrentVersion());
        Assert.IsNull(fixture.Restart.TakePendingReleaseForCurrentVersion());
    }

    [TestMethod]
    public async Task OnlyOneConcurrentReaderGetsTheCompleteSession()
    {
        using var fixture = new Fixture();
        var store = fixture.Restart;
        Assert.IsTrue(store.TrySaveRestartDocuments([new("a.log"), new("b.log")]));
        var readers = Enumerable.Range(0, 8).Select(_ => Task.Run(store.TakeRestartDocuments));
        var session = (await Task.WhenAll(readers)).Single(items => items.Count != 0);
        CollectionAssert.AreEqual(new[] { "a.log", "b.log" }, session.Select(item => item.DocumentId).ToArray());
        Assert.IsEmpty(store.TakeRestartDocuments());
    }

    [TestMethod]
    public void DamagedRestartFilesAreConsumedAndFailedWritesAreReported()
    {
        using var fixture = new Fixture();
        foreach (var invalid in new[] { "{", "{}" })
        {
            var path = fixture.DataPath("update-restart.json");
            File.WriteAllText(path, invalid);
            Assert.IsEmpty(fixture.Restart.TakeRestartDocuments());
            Assert.IsFalse(File.Exists(path));
        }
        File.WriteAllText(fixture.DataPath("pending-update.json"), "{");
        Assert.IsNull(fixture.Restart.TakePendingReleaseForCurrentVersion());
        var unavailable = new UpdateRestartStore(_ => throw new IOException(), NewerTag);
        Assert.IsFalse(unavailable.TrySaveRestartDocuments([new("a.log")]));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("LogGrokX'update-");
        private readonly ApplicationSettings _settings = new(TestEnvironment.NewPath("appsettings.yaml"));
        private readonly Queue<(string Url, Func<HttpResponseMessage> Respond)> _requests = new();
        private readonly TimeSpan _downloadTimeout;
        private (string Url, Func<HttpResponseMessage> Respond)? _repeated;
        private readonly UpdateHttpClients _clients;

        public Fixture(bool perMachine = false, TimeSpan? downloadTimeout = null)
        {
            Restart = new UpdateRestartStore(DataPath, NewerTag);
            _downloadTimeout = downloadTimeout ?? TimeSpan.FromMinutes(10);
            var architecture = RuntimeInformation.ProcessArchitecture == Architecture.X86 ? "x86" : "x64";
            InstallerName = $"LogGrokX-{NewerTag[1..]}-{architecture}-setup.exe";
            Release = new ReleaseInfo(NewerTag, ReleasesPage + "tag/" + NewerTag, Notes, new Dictionary<string, string>
            {
                [InstallerName] = $"{ReleasesPage}download/{NewerTag}/{InstallerName}",
                [ChecksumName] = $"{ReleasesPage}download/{NewerTag}/{ChecksumName}"
            });
            DownloadDirectory = Path.Combine(_root.FullName, "download");
            InstallDirectory = perMachine
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LogGrokX")
                : Path.Combine(_root.FullName, "install");
            _clients = new UpdateHttpClients(CreateHandler());
            Service = CreateService();
        }

        public UpdateCheckService Service { get; }
        public UpdateRestartStore Restart { get; }
        public PresenterStub Presenter { get; } = new();
        public LifetimeStub Lifetime { get; } = new();
        public List<ProcessStartInfo> Launched { get; } = [];
        public bool SignatureAcceptable { get; init; } = true;
        public bool InstallerWasLockedAtLaunch { get; private set; }
        public ReleaseInfo Release { get; }
        public string InstallerName { get; }
        public string DownloadDirectory { get; }
        public string InstallDirectory { get; }
        public string InstallerPath => Path.Combine(DownloadDirectory, InstallerName);

        public string DataPath(string name) => Path.Combine(_root.FullName, name);

        public ViewSettings.UpdateModeKind UpdateMode { set => _settings.ViewSettings.UpdateMode = value; }

        public UpdateCheckService CreateService(IUiDispatcher? dispatcher = null) =>
            new(_settings, Presenter, dispatcher ?? TestServices.Inline, Lifetime, _clients, DataPath,
                DownloadDirectory, InstallDirectory, Launch, _ => SignatureAcceptable, _downloadTimeout, Restart);

        private void Launch(ProcessStartInfo startInfo)
        {
            Launched.Add(startInfo);
            try
            {
                using var stream = File.Open(InstallerPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            }
            catch (IOException)
            {
                InstallerWasLockedAtLaunch = true;
            }
        }

        public Task DownloadAsync(ReleaseInfo? release = null) =>
            Service.DownloadInstallerAsync(release ?? Release, new ProgressReporter(_ => { }), CancellationToken.None);

        public void Expect(string url, Func<HttpResponseMessage> respond) => _requests.Enqueue((url, respond));

        public void Repeat(string url, Func<HttpResponseMessage> respond) => _repeated = (url, respond);

        public void ExpectLatestRedirect(string tag) =>
            Expect(ReleasesPage + "latest", () => Redirect("/zhenyatnk/LogGrokX/releases/tag/" + tag));

        public void ExpectDownload(string? checksum = null)
        {
            ExpectInstaller();
            ExpectChecksum(Release.Assets[ChecksumName], checksum);
        }

        public void ExpectInstaller(string? url = null) =>
            Expect(url ?? Release.Assets[InstallerName], () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(InstallerBytes)
            });

        public void ExpectChecksum(string url, string? checksum = null)
        {
            checksum ??= Convert.ToHexString(SHA256.HashData(InstallerBytes)).ToLowerInvariant();
            Expect(url, () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"{checksum}  {InstallerName}\n")
            });
        }

        public void AssertDownloadDiscarded()
        {
            Assert.AreEqual(new UpdateStatus(UpdateState.Available, NewerTag, 0), Service.Status);
            Assert.IsFalse(Service.HasPendingInstall);
            if (Directory.Exists(DownloadDirectory))
                Assert.IsEmpty(Directory.GetFiles(DownloadDirectory));
            Assert.IsFalse(File.Exists(DataPath("pending-update.json")));
        }

        private HttpMessageHandler CreateHandler() => new Handler(request =>
        {
            if (_repeated is { } repeated && _requests.Count == 0)
            {
                Assert.AreEqual(repeated.Url, request.RequestUri?.AbsoluteUri);
                return repeated.Respond();
            }
            Assert.IsTrue(_requests.TryDequeue(out var expected), $"Unexpected HTTP request: {request.RequestUri}");
            Assert.AreEqual(expected.Url, request.RequestUri?.AbsoluteUri);
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual("LogGrokX", request.Headers.UserAgent.ToString());
            Assert.AreEqual(expected.Url.StartsWith(ReleasesApi, StringComparison.Ordinal)
                ? "application/vnd.github+json" : string.Empty, request.Headers.Accept.ToString());
            return expected.Respond!();
        });

        public void Dispose()
        {
            Service.Dispose();
            _clients.Dispose();
            _settings.Dispose();
            _root.Delete(recursive: true);
            Assert.IsEmpty(_requests);
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public bool IsDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class StalledStream : MemoryStream
    {
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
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

    private sealed class TimerDispatcher : IUiDispatcher
    {
        private readonly List<Timer> _timers = [];

        public TimerDispatcher(out IReadOnlyList<Timer> timers) => timers = _timers;

        public bool CheckAccess() => true;
        public IDisposable Post(Action action) => throw new InvalidOperationException("Unexpected dispatch.");

        public IUiTimer CreateTimer(TimeSpan interval, Action tick, UiTimerPriority priority = UiTimerPriority.Normal)
        {
            _timers.Add(new Timer(interval, tick));
            return _timers[^1];
        }

        public sealed class Timer(TimeSpan interval, Action tick) : IUiTimer
        {
            public TimeSpan Interval { get; set; } = interval;
            public bool IsEnabled { get; private set; }
            public void Tick() => tick();
            public void Start() => IsEnabled = true;
            public void Stop() => IsEnabled = false;
            public void Dispose() => Stop();
        }
    }

    private sealed class LifetimeStub : IApplicationLifetime
    {
        public bool ShutdownRequested { get; private set; }

        public void Shutdown() => ShutdownRequested = true;
    }
}
