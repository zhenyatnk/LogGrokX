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
using LogGrokX.Platform;
using LogGrokX.Localization;

namespace LogGrokX;

public class UpdateCheckService : IUpdateService, IDisposable
{
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/zhenyatnk/LogGrokX/releases/latest";
    private const string LatestReleasePageUrl = "https://github.com/zhenyatnk/LogGrokX/releases/latest";
    private const string ReleaseApiUrlPrefix = "https://api.github.com/repos/zhenyatnk/LogGrokX/releases/tags/";
    private const string ReleasePageUrlPrefix = "https://github.com/zhenyatnk/LogGrokX/releases/tag/";
    private const string ReleaseDownloadUrlPrefix = "https://github.com/zhenyatnk/LogGrokX/releases/download/";
    private const string ChecksumsAssetName = "SHA256SUMS.txt";
    private const string AvailableReleaseFile = "available-update.json";
    private const string LastCheckFile = "last-update-check.settings";
    private const string PendingReleaseFile = "pending-update.json";
    private const string RestartFilesFile = "update-restart.json";
    private const string SkippedVersionFile = "skipped-update.settings";
    internal const string RestoreFilesArgument = "--restore-update";

    internal static string FallbackReleaseNotes => Strings.Get("ReleaseNotesUnavailable");

    // Unauthenticated GitHub API allows only 60 requests per hour per IP address, and users behind
    // a corporate NAT/proxy share that quota (#40). The latest tag is therefore resolved through the
    // redirect of the releases/latest web page, which does not consume the API quota; the API is
    // called only when a newer version is found, to get release notes and assets.
    private readonly Dictionary<string, ReleaseInfo> _releaseCache = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _apiRateLimitedUntilUtc = DateTime.MinValue;

    private readonly ApplicationSettings _settings;
    private string? _pendingInstallerPath;
    private ReleaseInfo? _availableRelease;
    private bool _isWindowOpen;
    private bool _isDownloading;

    private readonly IUpdatePresenter _presenter;
    private readonly IUiDispatcher _dispatcher;
    private readonly IApplicationLifetime _applicationLifetime;
    private readonly Func<TimeSpan, bool, HttpClient> _createClient;
    private readonly Func<string, string> _getDataFilePath;
    private readonly string _downloadDirectory;
    private readonly string _installDirectory;
    private readonly Action<ProcessStartInfo> _startProcess;
    private IUiTimer? _checkTimer;
    private bool _disposed;
    private bool _restartAfterInstall;

    public UpdateCheckService(ApplicationSettings settings, IUpdatePresenter presenter, IUiDispatcher dispatcher,
        IApplicationLifetime applicationLifetime)
        : this(settings, presenter, dispatcher, applicationLifetime, CreateClient,
            HomeDirectoryPathProvider.GetDataFileFullPath, Path.Combine(Path.GetTempPath(), "LogGrokX", "Update"),
            AppContext.BaseDirectory, StartProcess)
    {
    }

    internal UpdateCheckService(ApplicationSettings settings, IUpdatePresenter presenter, IUiDispatcher dispatcher,
        IApplicationLifetime applicationLifetime, Func<TimeSpan, bool, HttpClient> createClient,
        Func<string, string> getDataFilePath, string downloadDirectory, string installDirectory,
        Action<ProcessStartInfo> startProcess)
    {
        _settings = settings;
        _presenter = presenter ?? throw new ArgumentNullException(nameof(presenter));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _applicationLifetime = applicationLifetime ?? throw new ArgumentNullException(nameof(applicationLifetime));
        _createClient = createClient;
        _getDataFilePath = getDataFilePath;
        _downloadDirectory = downloadDirectory;
        _installDirectory = installDirectory;
        _startProcess = startProcess;
        RestoreAvailableRelease();
    }

    private void RestoreAvailableRelease()
    {
        var path = _getDataFilePath(AvailableReleaseFile);
        var release = ReadAvailableRelease(path, BuildInfo.Version);
        if (release == null)
            return;
        if (string.Equals(ReadSkippedVersion(), release.Tag, StringComparison.OrdinalIgnoreCase))
        {
            DeleteAvailableRelease(path);
            return;
        }

        _availableRelease = release;
        Status = new UpdateStatus(UpdateState.Available, release.Tag, 0);
    }

    public UpdateStatus Status { get; private set; } = new(UpdateState.None, null, 0);

    public event Action? StatusChanged;

    public bool CanInstall(ReleaseInfo release) => IsInstalledAt(_installDirectory) && GetInstallerAssetName(release) != null;

    public static bool IsInstalled => IsInstalledAt(AppContext.BaseDirectory);

    private static bool IsInstalledAt(string directory) => File.Exists(Path.Combine(directory, "unins000.exe"));

    public bool HasPendingInstall => _pendingInstallerPath != null;

    public async void CheckOnStartup()
    {
        _checkTimer?.Dispose();
        _checkTimer = _dispatcher.CreateTimer(TimeSpan.FromHours(1), () => _ = CheckAutomaticallyAsync());
        _checkTimer.Start();
        await CheckAutomaticallyAsync();
    }

    public void Dispose()
    {
        _disposed = true;
        _checkTimer?.Dispose();
        _checkTimer = null;
    }

    private void SetStatus(UpdateStatus status)
    {
        Status = status;
        if (_disposed)
            return;
        if (_dispatcher.CheckAccess())
            StatusChanged?.Invoke();
        else
            _dispatcher.Post(() =>
            {
                if (!_disposed)
                    StatusChanged?.Invoke();
            });
    }

    public async Task<ReleaseInfo?> CheckNowAsync()
    {
        var tag = await GetLatestTagAsync();
        WriteLastCheck(DateTime.UtcNow);
        if (tag == null)
            return null;
        if (!UpdateVersion.IsNewer(tag, BuildInfo.Version))
            return new ReleaseInfo(tag, GetReleasePageUrl(tag), string.Empty, new Dictionary<string, string>());

        var release = await GetReleaseDetailsAsync(tag);
        ShowUpdateWindow(release);
        return release;
    }

    // Проверка выполняется при первом запуске (или тике таймера) в новом календарном дне
    // по локальному времени, а не через 24 часа после предыдущей проверки.
    public static bool IsCheckDue(DateTime? lastCheckUtc, DateTime nowUtc) =>
        lastCheckUtc == null || IsCheckDueLocal(lastCheckUtc.Value.ToLocalTime(), nowUtc.ToLocalTime());

    public static bool IsCheckDueLocal(DateTime lastCheckLocal, DateTime nowLocal) =>
        lastCheckLocal.Date != nowLocal.Date;

    private async Task CheckAutomaticallyAsync()
    {
        var mode = _settings.ViewSettings.UpdateMode;
        if (_disposed || mode == ViewSettings.UpdateModeKind.Disabled || _isWindowOpen || HasPendingInstall || _isDownloading)
            return;
        if (!IsCheckDue(ReadLastCheck(), DateTime.UtcNow))
            return;

        try
        {
            var tag = await GetLatestTagAsync();
            WriteLastCheck(DateTime.UtcNow);
            if (tag == null || !UpdateVersion.IsNewer(tag, BuildInfo.Version))
                return;
            if (string.Equals(ReadSkippedVersion(), tag, StringComparison.OrdinalIgnoreCase))
                return;

            var release = await GetReleaseDetailsAsync(tag);

            if (mode == ViewSettings.UpdateModeKind.Install && CanInstall(release))
            {
                await DownloadInBackgroundAsync(release);
                return;
            }

            ShowUpdateWindow(release);
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Update check failed: {e.Message}");
        }
    }

    private async Task DownloadInBackgroundAsync(ReleaseInfo release)
    {
        _isDownloading = true;
        try
        {
            await DownloadInstallerAsync(release, new Progress<double>(), CancellationToken.None);
            Trace.TraceInformation($"Update {release.Tag} downloaded and will be installed on exit.");
        }
        finally
        {
            _isDownloading = false;
        }
    }

    public async Task DownloadAvailableAsync()
    {
        var release = _availableRelease;
        if (release == null || Status.State != UpdateState.Available || _isDownloading)
            return;
        if (!CanInstall(release))
        {
            ShowUpdateWindow(release);
            return;
        }
        try
        {
            await DownloadInBackgroundAsync(release);
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Update download failed: {e.Message}");
        }
    }

    private void ShowUpdateWindow(ReleaseInfo release)
    {
        if (_disposed || _isWindowOpen)
            return;
        SetAvailableRelease(release);
        SetStatus(new UpdateStatus(UpdateState.Available, release.Tag, 0));
        _isWindowOpen = true;
        try { _presenter.ShowUpdate(this, release, () => _isWindowOpen = false); }
        catch { _isWindowOpen = false; throw; }
    }

    private void SetAvailableRelease(ReleaseInfo release)
    {
        _availableRelease = release;
        TrySaveAvailableRelease(_getDataFilePath(AvailableReleaseFile), release);
    }

    internal static bool TrySaveAvailableRelease(string fileName, ReleaseInfo release)
    {
        try
        {
            File.WriteAllText(fileName, JsonSerializer.Serialize(release));
            return true;
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Failed to save available update: {e.Message}");
            return false;
        }
    }

    internal static ReleaseInfo? ReadAvailableRelease(string fileName, string currentVersion)
    {
        try
        {
            if (!File.Exists(fileName))
                return null;
            var release = JsonSerializer.Deserialize<ReleaseInfo>(File.ReadAllText(fileName));
            if (release != null && UpdateVersion.IsNewer(release.Tag, currentVersion))
                return release;
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Failed to read available update: {e.Message}");
        }

        DeleteAvailableRelease(fileName);
        return null;
    }

    internal static void DeleteAvailableRelease(string fileName)
    {
        try
        {
            File.Delete(fileName);
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Failed to delete available update: {e.Message}");
        }
    }

    private DateTime? ReadLastCheck()
    {
        try
        {
            var path = _getDataFilePath(LastCheckFile);
            if (!File.Exists(path))
                return null;
            return DateTime.TryParse(File.ReadAllText(path).Trim(), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var value)
                ? value
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void WriteLastCheck(DateTime nowUtc)
    {
        try
        {
            File.WriteAllText(_getDataFilePath(LastCheckFile), nowUtc.ToString("O", CultureInfo.InvariantCulture));
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Failed to save last update check time: {e.Message}");
        }
    }

    private void SavePendingRelease(ReleaseInfo release)
    {
        try
        {
            var pending = new PendingRelease(release.Tag, release.Notes, release.PageUrl);
            File.WriteAllText(_getDataFilePath(PendingReleaseFile), JsonSerializer.Serialize(pending));
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Failed to save pending release notes: {e.Message}");
        }
    }

    public static PendingRelease? TakePendingReleaseForCurrentVersion()
    {
        try
        {
            var path = HomeDirectoryPathProvider.GetDataFileFullPath(PendingReleaseFile);
            if (!File.Exists(path))
                return null;

            var json = File.ReadAllText(path);
            File.Delete(path);

            var pending = JsonSerializer.Deserialize<PendingRelease>(json);
            return pending != null &&
                   string.Equals(NormalizeVersion(pending.Version), NormalizeVersion(BuildInfo.Version),
                       StringComparison.OrdinalIgnoreCase)
                ? pending
                : null;
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Failed to read pending release notes: {e.Message}");
            return null;
        }
    }

    private static string NormalizeVersion(string version) => version.Trim().TrimStart('v', 'V');

    public static string? GetInstallerAssetName(ReleaseInfo release)
    {
        var arch = RuntimeInformation.ProcessArchitecture == Architecture.X86 ? "x86" : "x64";
        var version = release.Tag.TrimStart('v', 'V');
        var name = $"LogGrokX-{version}-{arch}-setup.exe";
        return release.Assets.ContainsKey(name) ? name : null;
    }

    public async Task DownloadInstallerAsync(ReleaseInfo release, IProgress<double> progress, CancellationToken cancellationToken)
    {
        SetAvailableRelease(release);
        SetStatus(new UpdateStatus(UpdateState.Downloading, release.Tag, 0));
        string? partialPath = null;
        try
        {
            var assetName = GetInstallerAssetName(release) ?? throw new InvalidOperationException(Strings.Get("InstallerUnavailable"));
            Directory.CreateDirectory(_downloadDirectory);
            var path = Path.Combine(_downloadDirectory, assetName);
            partialPath = Path.Combine(_downloadDirectory, Path.GetRandomFileName());

            using var client = _createClient(TimeSpan.FromMinutes(10), true);
            using (var response = await client.GetAsync(release.Assets[assetName], HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength;
                await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var output = File.Create(partialPath);
                var buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    received += read;
                    if (total is > 0)
                    {
                        var value = (double)received / total.Value;
                        SetStatus(new UpdateStatus(UpdateState.Downloading, release.Tag, value * 100));
                        progress.Report(value);
                    }
                }

                if (total.HasValue && received != total.Value)
                    throw new IOException("The installer download size does not match Content-Length.");
            }

            if (release.Assets.TryGetValue(ChecksumsAssetName, out var sumsUrl))
            {
                var sums = await client.GetStringAsync(sumsUrl, cancellationToken);
                var expected = FindChecksum(sums, assetName);
                if (expected != null)
                {
                    await using var stream = File.OpenRead(partialPath);
                    var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
                    if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(Strings.Get("ChecksumMismatch"));
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(partialPath, path, overwrite: true);
            _pendingInstallerPath = path;
            SavePendingRelease(release);
            SetStatus(new UpdateStatus(UpdateState.Ready, release.Tag, 100));
        }
        catch
        {
            if (partialPath != null)
            {
                try { File.Delete(partialPath); }
                catch (Exception e) { Trace.TraceWarning($"Failed to delete partial installer: {e.Message}"); }
            }
            SetStatus(new UpdateStatus(UpdateState.Available, release.Tag, 0));
            throw;
        }
    }

    public bool RestartAndInstall(IEnumerable<UpdateRestartDocument> documents)
    {
        if (Status.State != UpdateState.Ready || _pendingInstallerPath == null || !File.Exists(_pendingInstallerPath))
            return false;
        if (!TrySaveRestartDocuments(_getDataFilePath(RestartFilesFile), documents))
            return false;

        _restartAfterInstall = true;
        _applicationLifetime.Shutdown();
        return true;
    }

    internal static bool TrySaveRestartFiles(string fileName, IEnumerable<string> openFiles)
    {
        try
        {
            File.WriteAllText(fileName, JsonSerializer.Serialize(openFiles.ToArray()));
            return true;
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Failed to save files for update restart: {e.Message}");
            return false;
        }
    }

    internal static bool TrySaveRestartDocuments(string fileName, IEnumerable<UpdateRestartDocument> documents)
    {
        try
        {
            File.WriteAllText(fileName, JsonSerializer.Serialize(documents.ToArray()));
            return true;
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Failed to save document state for update restart: {e.Message}");
            return false;
        }
    }

    public static IReadOnlyList<UpdateRestartDocument> TakeRestartDocuments() =>
        TakeRestartDocuments(HomeDirectoryPathProvider.GetDataFileFullPath(RestartFilesFile));

    internal static IReadOnlyList<UpdateRestartDocument> TakeRestartDocuments(string fileName)
    {
        try
        {
            if (!File.Exists(fileName))
                return [];
            var json = File.ReadAllText(fileName);
            File.Delete(fileName);
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return [];

            var states = new List<UpdateRestartDocument>();
            foreach (var element in document.RootElement.EnumerateArray())
            {
                try
                {
                    var state = element.ValueKind switch
                    {
                        JsonValueKind.String when element.GetString() is { } path => new UpdateRestartDocument(path),
                        JsonValueKind.Object => element.Deserialize<UpdateRestartDocument>(),
                        _ => null
                    };
                    if (state == null || string.IsNullOrWhiteSpace(state.DocumentId))
                        continue;
                    states.Add(state with
                    {
                        Searches = (state.Searches ?? []).Where(search => search is { Pattern: not null }).ToArray(),
                        MarkedLines = state.MarkedLines ?? []
                    });
                }
                catch (JsonException e)
                {
                    Trace.TraceWarning($"Failed to read one document for update restart: {e.Message}");
                }
            }
            return states;
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Failed to read document state for update restart: {e.Message}");
            return [];
        }
    }

    public static IReadOnlyList<string> TakeRestartFiles() =>
        TakeRestartFiles(HomeDirectoryPathProvider.GetDataFileFullPath(RestartFilesFile));

    internal static IReadOnlyList<string> TakeRestartFiles(string fileName)
    {
        try
        {
            if (!File.Exists(fileName))
                return [];
            var json = File.ReadAllText(fileName);
            File.Delete(fileName);
            return JsonSerializer.Deserialize<string[]>(json)?.Where(file => !string.IsNullOrWhiteSpace(file)).ToArray() ?? [];
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Failed to read files for update restart: {e.Message}");
            return [];
        }
    }

    public void LaunchPendingInstaller()
    {
        if (_pendingInstallerPath == null || !File.Exists(_pendingInstallerPath))
            return;

        try
        {
            var perMachine = IsPerMachineInstall();
            var installerArgs = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /AUTOUPDATE=1 /LANG=" +
                LocalizationService.InstallerLanguage + " " + (perMachine ? "/ALLUSERS" : "/CURRENTUSER");
            var verb = perMachine ? " -Verb RunAs" : string.Empty;
            var installCommand =
                $"Start-Process -FilePath '{_pendingInstallerPath.Replace("'", "''")}' -ArgumentList '{installerArgs}'{verb}";
            var script = $"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue; ";
            if (_restartAfterInstall)
            {
                var appPath = Path.Combine(_installDirectory, "LogGrokX.exe").Replace("'", "''");
                script += $"try {{ {installCommand} -Wait }} finally {{ " +
                          $"Start-Process -FilePath '{appPath}' -ArgumentList '{RestoreFilesArgument}' }}";
            }
            else
            {
                script += installCommand;
            }

            _startProcess(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -Command \"{script}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Failed to launch update installer: {e.Message}");
        }
    }

    private static void StartProcess(ProcessStartInfo startInfo)
    {
        using var process = Process.Start(startInfo);
    }

    public static string? FindChecksum(string sums, string fileName)
    {
        foreach (var line in sums.Split('\n'))
        {
            var parts = line.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && string.Equals(parts[1].TrimStart('*').Trim(), fileName, StringComparison.OrdinalIgnoreCase))
                return parts[0];
        }

        return null;
    }

    public void SkipVersion(string tag)
    {
        try
        {
            File.WriteAllText(_getDataFilePath(SkippedVersionFile), tag);
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Failed to save skipped update version: {e.Message}");
        }
        _availableRelease = null;
        DeleteAvailableRelease(_getDataFilePath(AvailableReleaseFile));
        SetStatus(new UpdateStatus(UpdateState.None, null, 0));
    }

    private bool IsPerMachineInstall()
    {
        return new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(Environment.GetFolderPath)
            .Where(folder => !string.IsNullOrEmpty(folder))
            .Any(folder => _installDirectory.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
    }

    private static HttpClient CreateClient(TimeSpan timeout, bool allowAutoRedirect)
    {
        var handler = CreateHandler();
        handler.AllowAutoRedirect = allowAutoRedirect;
        var client = new HttpClient(handler, disposeHandler: true) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LogGrokX");
        return client;
    }

    // Corporate proxies often require NTLM/Kerberos authentication (HTTP 407).
    // Use the system proxy and pass the current Windows user's credentials to it.
    internal static SocketsHttpHandler CreateHandler() => new()
    {
        UseProxy = true,
        DefaultProxyCredentials = CredentialCache.DefaultCredentials
    };

    // Resolves the latest release tag from the redirect of https://github.com/.../releases/latest
    // (-> .../releases/tag/<tag>). Falls back to the API only if the redirect cannot be parsed.
    private async Task<string?> GetLatestTagAsync()
    {
        using (var client = _createClient(TimeSpan.FromSeconds(10), false))
        using (var response = await client.GetAsync(LatestReleasePageUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            var location = response.Headers.Location;
            if (location != null && !location.IsAbsoluteUri)
                location = new Uri(new Uri(LatestReleasePageUrl), location);

            var tag = ParseTagFromReleaseUrl(location);
            if (tag != null)
                return tag;

            Trace.TraceWarning(
                $"Could not resolve the latest release from {LatestReleasePageUrl} (status {(int)response.StatusCode}), falling back to GitHub API.");
        }

        var release = await GetReleaseFromApiAsync(LatestReleaseApiUrl);
        return release?.Tag;
    }

    internal static string? ParseTagFromReleaseUrl(Uri? url)
    {
        if (url == null || !url.IsAbsoluteUri)
            return null;

        var segments = url.AbsolutePath.Trim('/').Split('/');
        if (segments.Length < 2 || !string.Equals(segments[^2], "tag", StringComparison.OrdinalIgnoreCase))
            return null;

        var tag = Uri.UnescapeDataString(segments[^1]).Trim();
        return tag.Length == 0 ? null : tag;
    }

    // Gets release notes and assets for a tag. If the API is unavailable (e.g. rate limit exceeded),
    // returns a release with the well-known asset URLs published by the release workflow.
    private async Task<ReleaseInfo> GetReleaseDetailsAsync(string tag)
    {
        if (_releaseCache.TryGetValue(tag, out var cached))
            return cached;

        var release = await GetReleaseFromApiAsync(ReleaseApiUrlPrefix + Uri.EscapeDataString(tag));
        if (release != null && string.Equals(release.Tag, tag, StringComparison.OrdinalIgnoreCase))
            return release;

        return CreateFallbackRelease(tag);
    }

    private async Task<ReleaseInfo?> GetReleaseFromApiAsync(string url)
    {
        var nowUtc = DateTime.UtcNow;
        if (nowUtc < _apiRateLimitedUntilUtc)
        {
            Trace.TraceInformation($"GitHub API rate limit is exceeded until {_apiRateLimitedUntilUtc:O}, skipping request.");
            return null;
        }

        try
        {
            using var client = _createClient(TimeSpan.FromSeconds(10), true);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            using var response = await client.GetAsync(url);
            if (!response.IsSuccessStatusCode)
            {
                // Status is checked without EnsureSuccessStatusCode to avoid first-chance exceptions in the log.
                var resetUtc = GetRateLimitResetUtc(response.StatusCode, response.Headers, nowUtc);
                if (resetUtc != null)
                {
                    _apiRateLimitedUntilUtc = resetUtc.Value;
                    Trace.TraceWarning($"GitHub API rate limit exceeded, next request after {resetUtc.Value:O}.");
                }
                else
                {
                    Trace.TraceWarning($"GitHub API request failed: {(int)response.StatusCode} ({response.ReasonPhrase}).");
                }

                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync();
            using var document = await JsonDocument.ParseAsync(stream);
            var release = ParseRelease(document.RootElement);
            if (release != null)
                _releaseCache[release.Tag] = release;
            return release;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            Trace.TraceWarning($"GitHub API request failed: {e.Message}");
            return null;
        }
    }

    // Returns the time until which GitHub API requests should not be made, or null if the response
    // is not a rate limit error. See https://docs.github.com/rest/using-the-rest-api/rate-limits-for-the-rest-api
    internal static DateTime? GetRateLimitResetUtc(HttpStatusCode statusCode, HttpResponseHeaders headers, DateTime nowUtc)
    {
        if (statusCode != HttpStatusCode.Forbidden && statusCode != HttpStatusCode.TooManyRequests)
            return null;

        var retryAfter = headers.RetryAfter;
        if (retryAfter?.Delta is { } delta)
            return nowUtc + delta;
        if (retryAfter?.Date is { } date)
            return date.UtcDateTime;

        if (TryGetHeader(headers, "X-RateLimit-Remaining") == "0" &&
            long.TryParse(TryGetHeader(headers, "X-RateLimit-Reset"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var reset))
            return DateTimeOffset.FromUnixTimeSeconds(reset).UtcDateTime;

        // Secondary rate limit without explicit reset time: wait at least a minute.
        return statusCode == HttpStatusCode.TooManyRequests || TryGetHeader(headers, "X-RateLimit-Remaining") == "0"
            ? nowUtc.AddMinutes(1)
            : null;
    }

    private static string? TryGetHeader(HttpResponseHeaders headers, string name) =>
        headers.TryGetValues(name, out var values) ? values.FirstOrDefault()?.Trim() : null;

    internal static ReleaseInfo CreateFallbackRelease(string tag)
    {
        var version = tag.TrimStart('v', 'V');
        var downloadPrefix = ReleaseDownloadUrlPrefix + Uri.EscapeDataString(tag) + "/";
        var assets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { $"LogGrokX-{version}-x64-setup.exe", $"LogGrokX-{version}-x86-setup.exe", ChecksumsAssetName })
            assets[name] = downloadPrefix + Uri.EscapeDataString(name);

        return new ReleaseInfo(tag, GetReleasePageUrl(tag), FallbackReleaseNotes, assets);
    }

    private static string GetReleasePageUrl(string tag) => ReleasePageUrlPrefix + Uri.EscapeDataString(tag);

    private static ReleaseInfo? ParseRelease(JsonElement root)
    {
        var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
        if (string.IsNullOrWhiteSpace(tag))
            return null;

        var url = root.TryGetProperty("html_url", out var urlElement) ? urlElement.GetString() : null;
        var notes = root.TryGetProperty("body", out var bodyElement) ? bodyElement.GetString() : null;

        var assets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("assets", out var assetsElement) && assetsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsElement.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                var download = asset.TryGetProperty("browser_download_url", out var d) ? d.GetString() : null;
                if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(download))
                    assets[name] = download;
            }
        }

        return new ReleaseInfo(tag, string.IsNullOrWhiteSpace(url) ? GetReleasePageUrl(tag) : url, notes ?? string.Empty, assets);
    }

    private string? ReadSkippedVersion()
    {
        try
        {
            var path = _getDataFilePath(SkippedVersionFile);
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
