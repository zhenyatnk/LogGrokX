using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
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
using System.Text.RegularExpressions;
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
    private static readonly Regex ReleaseTagPattern = new(@"\A[vV]?[0-9]+(?:\.[0-9]+){1,3}(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?\z");
    internal const string RestoreFilesArgument = "--restore-update";

    internal static string FallbackReleaseNotes => Strings.Get("ReleaseNotesUnavailable");

    // Unauthenticated GitHub API allows only 60 requests per hour per IP address, and users behind
    // a corporate NAT/proxy share that quota (#40). The latest tag is therefore resolved through the
    // redirect of the releases/latest web page, which does not consume the API quota; the API is
    // called only when a newer version is found, to get release notes and assets.
    private readonly Dictionary<string, ReleaseInfo> _releaseCache = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _apiRateLimitedUntilUtc = DateTime.MinValue;

    private readonly ApplicationSettings _settings;
    private (string Path, string Checksum, long Length)? _pendingInstaller;
    private ReleaseInfo? _availableRelease;
    private bool _isWindowOpen;
    private bool _isDownloading;

    private readonly IUpdatePresenter _presenter;
    private readonly IUiDispatcher _dispatcher;
    private readonly IApplicationLifetime _applicationLifetime;
    private readonly Func<HttpMessageHandler> _createHandler;
    private readonly Func<string, string> _getDataFilePath;
    private readonly string _downloadDirectory;
    private readonly string _installDirectory;
    private readonly Action<ProcessStartInfo> _startProcess;
    private readonly TimeSpan _downloadTimeout;
    private IUiTimer? _checkTimer;
    private bool _disposed;
    private bool _restartAfterInstall;

    public UpdateCheckService(ApplicationSettings settings, IUpdatePresenter presenter, IUiDispatcher dispatcher,
        IApplicationLifetime applicationLifetime)
        : this(settings, presenter, dispatcher, applicationLifetime, CreateHandler,
            HomeDirectoryPathProvider.GetDataFileFullPath, Path.Combine(Path.GetTempPath(), "LogGrokX", "Update"),
            AppContext.BaseDirectory, StartProcess, TimeSpan.FromMinutes(10))
    {
    }

    internal UpdateCheckService(ApplicationSettings settings, IUpdatePresenter presenter, IUiDispatcher dispatcher,
        IApplicationLifetime applicationLifetime, Func<HttpMessageHandler> createHandler,
        Func<string, string> getDataFilePath, string downloadDirectory, string installDirectory,
        Action<ProcessStartInfo> startProcess, TimeSpan downloadTimeout)
    {
        _settings = settings;
        _presenter = presenter ?? throw new ArgumentNullException(nameof(presenter));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _applicationLifetime = applicationLifetime ?? throw new ArgumentNullException(nameof(applicationLifetime));
        _createHandler = createHandler;
        _getDataFilePath = getDataFilePath;
        _downloadDirectory = downloadDirectory;
        _installDirectory = installDirectory;
        _startProcess = startProcess;
        _downloadTimeout = downloadTimeout;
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

    public bool CanInstall(ReleaseInfo release) =>
        IsInstalledAt(_installDirectory) &&
        GetInstallerAssetName(release) is { } assetName &&
        GetAssetUri(release, assetName) != null && GetAssetUri(release, ChecksumsAssetName) != null;

    public static bool IsInstalled => IsInstalledAt(AppContext.BaseDirectory);

    private static bool IsInstalledAt(string directory) => File.Exists(Path.Combine(directory, "unins000.exe"));

    public bool HasPendingInstall => _pendingInstaller != null;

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
            if (release != null && IsReleaseTag(release.Tag) && UpdateVersion.IsNewer(release.Tag, currentVersion))
                return release with { PageUrl = GetReleasePageUrl(release.Tag) };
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
        if (!IsReleaseTag(release.Tag))
            return null;

        var arch = RuntimeInformation.ProcessArchitecture == Architecture.X86 ? "x86" : "x64";
        var version = release.Tag.TrimStart('v', 'V');
        var name = $"LogGrokX-{version}-{arch}-setup.exe";
        return release.Assets?.ContainsKey(name) == true ? name : null;
    }

    public async Task DownloadInstallerAsync(ReleaseInfo release, IProgress<double> progress, CancellationToken cancellationToken)
    {
        SetAvailableRelease(release);
        SetStatus(new UpdateStatus(UpdateState.Downloading, release.Tag, 0));
        using var download = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        download.CancelAfter(_downloadTimeout);
        var token = download.Token;
        string? partialPath = null;
        var ready = false;
        try
        {
            var assetName = GetInstallerAssetName(release) ?? throw new InvalidOperationException(Strings.Get("InstallerUnavailable"));
            var installerUri = GetAssetUri(release, assetName) ?? throw new InvalidOperationException(Strings.Get("InstallerUnavailable"));
            var sumsUri = GetAssetUri(release, ChecksumsAssetName) ?? throw new InvalidOperationException(Strings.Get("ChecksumUnavailable"));
            Directory.CreateDirectory(_downloadDirectory);
            var path = Path.Combine(_downloadDirectory, assetName);
            partialPath = Path.Combine(_downloadDirectory, Path.GetRandomFileName());

            using var client = CreateClient(Timeout.InfiniteTimeSpan);
            client.MaxResponseContentBufferSize = 128 * 1024;
            using (var response = await GetAssetAsync(client, installerUri, HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength;
                await using var input = await response.Content.ReadAsStreamAsync(token);
                await using var output = File.Create(partialPath);
                var buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, token)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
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

            string expected;
            using (var sumsResponse = await GetAssetAsync(client, sumsUri, HttpCompletionOption.ResponseContentRead, token))
            {
                if (sumsResponse.StatusCode == HttpStatusCode.NotFound)
                    throw new InvalidOperationException(Strings.Get("ChecksumUnavailable"));
                sumsResponse.EnsureSuccessStatusCode();
                var sums = await sumsResponse.Content.ReadAsStringAsync(token);
                var checksum = FindChecksum(sums, assetName);
                if (checksum is not { Length: 64 } || !checksum.All(Uri.IsHexDigit))
                    throw new InvalidOperationException(Strings.Get("ChecksumUnavailable"));
                expected = checksum;
            }

            long length;
            await using (var stream = File.OpenRead(partialPath))
            {
                length = stream.Length;
                var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
                if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(Strings.Get("ChecksumMismatch"));
            }

            token.ThrowIfCancellationRequested();
            File.Move(partialPath, path, overwrite: true);
            partialPath = null;
            _pendingInstaller = (path, expected, length);
            SavePendingRelease(release);
            ready = true;
            SetStatus(new UpdateStatus(UpdateState.Ready, release.Tag, 100));
        }
        catch (OperationCanceledException e) when (download.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(Strings.Get("UpdateDownloadTimeout"), e);
        }
        finally
        {
            if (partialPath != null)
            {
                try { File.Delete(partialPath); }
                catch (Exception e) { Trace.TraceWarning($"Failed to delete partial installer: {e.Message}"); }
            }
            if (!ready)
                SetStatus(new UpdateStatus(UpdateState.Available, release.Tag, 0));
        }
    }

    public bool RestartAndInstall(IEnumerable<UpdateRestartDocument> documents)
    {
        if (Status.State != UpdateState.Ready || _pendingInstaller is not { } pending)
            return false;
        if (!IsPendingInstallerIntact(pending.Path, pending.Checksum, pending.Length))
        {
            _pendingInstaller = null;
            SetStatus(new UpdateStatus(UpdateState.Available, Status.Version, 0));
            return false;
        }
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
        if (_pendingInstaller is not { } pending)
            return;

        try
        {
            if (!_restartAfterInstall && !IsPendingInstallerIntact(pending.Path, pending.Checksum, pending.Length))
                return;

            var perMachine = IsPerMachineInstall();
            var installerArgs = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /AUTOUPDATE=1 /LANG=" +
                LocalizationService.InstallerLanguage + " " + (perMachine ? "/ALLUSERS" : "/CURRENTUSER");
            var verb = perMachine ? " -Verb RunAs" : string.Empty;
            var restart = string.Empty;
            if (_restartAfterInstall)
            {
                var appPath = Path.Combine(_installDirectory, "LogGrokX.exe").Replace("'", "''");
                restart = $@"Microsoft.PowerShell.Management\Start-Process -FilePath '{appPath}' -ArgumentList '{RestoreFilesArgument}'";
            }

            // The helper waits for this process to exit, so verify again while holding the installer open through launch.
            var script = $$"""
                $ErrorActionPreference = 'Stop'
                $env:PSModulePath = [IO.Path]::Combine($PSHOME, 'Modules')
                Microsoft.PowerShell.Management\Wait-Process -Id {{Environment.ProcessId}} -ErrorAction SilentlyContinue
                try {
                    $installerPath = '{{pending.Path.Replace("'", "''")}}'
                    $installer = [IO.File]::Open($installerPath, 'Open', 'Read', 'Read')
                    try {
                        if ($installer.Length -ne {{pending.Length.ToString(CultureInfo.InvariantCulture)}}) {
                            throw 'Update installer size mismatch.'
                        }
                        $hash = (Microsoft.PowerShell.Utility\Get-FileHash -InputStream $installer -Algorithm SHA256).Hash
                        if ($hash -ne '{{pending.Checksum}}') {
                            throw 'Update installer checksum mismatch.'
                        }
                        $signature = Microsoft.PowerShell.Security\Get-AuthenticodeSignature -LiteralPath $installerPath
                        if ($signature.Status -ne 'Valid' -and $signature.Status -ne 'NotSigned') {
                            throw 'Update installer Authenticode signature is invalid.'
                        }
                        Microsoft.PowerShell.Management\Start-Process -FilePath $installerPath -ArgumentList '{{installerArgs}}'{{verb}} -Wait
                    } finally {
                        $installer.Dispose()
                    }
                } finally {
                    {{restart}}
                }
                """;
            _startProcess(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {Convert.ToBase64String(Encoding.Unicode.GetBytes(script))}",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            _pendingInstaller = null;
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Failed to launch update installer: {e.Message}");
        }
    }

    private static bool IsPendingInstallerIntact(string path, string checksum, long length)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length == length &&
                string.Equals(checksum, Convert.ToHexString(SHA256.HashData(stream)), StringComparison.OrdinalIgnoreCase))
                return true;
            Trace.TraceWarning("The pending update installer no longer matches its verified checksum.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not verify the pending update installer: {e.Message}");
        }

        return false;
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

    private HttpClient CreateClient(TimeSpan timeout)
    {
        var client = new HttpClient(_createHandler(), disposeHandler: true) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LogGrokX");
        return client;
    }

    // Corporate proxies often require NTLM/Kerberos authentication (HTTP 407).
    // Use the system proxy and pass the current Windows user's credentials to it.
    internal static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseProxy = true,
        DefaultProxyCredentials = CredentialCache.DefaultCredentials
    };

    // Resolves the latest release tag from the redirect of https://github.com/.../releases/latest
    // (-> .../releases/tag/<tag>). Falls back to the API only if the redirect cannot be parsed.
    private async Task<string?> GetLatestTagAsync()
    {
        using (var client = CreateClient(TimeSpan.FromSeconds(10)))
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
        var releasePath = new Uri(ReleasePageUrlPrefix).AbsolutePath;
        if (url == null || !IsHttpsHost(url, "github.com") || !url.AbsolutePath.StartsWith(releasePath, StringComparison.Ordinal))
            return null;

        var tag = Uri.UnescapeDataString(url.AbsolutePath[releasePath.Length..]);
        return IsReleaseTag(tag) ? tag : null;
    }

    private static bool IsReleaseTag([NotNullWhen(true)] string? tag) =>
        tag is { Length: <= 128 } && ReleaseTagPattern.IsMatch(tag);

    private static bool IsHttpsHost(Uri uri, string host) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        string.Equals(uri.IdnHost, host, StringComparison.OrdinalIgnoreCase);

    private static Uri? GetAssetUri(ReleaseInfo release, string name)
    {
        var expected = new Uri(GetReleaseAssetUrl(release.Tag, name));
        return release.Assets.TryGetValue(name, out var url) && Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
               IsHttpsHost(uri, "github.com") && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
               string.Equals(Uri.UnescapeDataString(uri.AbsolutePath), Uri.UnescapeDataString(expected.AbsolutePath),
                   StringComparison.Ordinal)
            ? expected
            : null;
    }

    private static async Task<HttpResponseMessage> GetAssetAsync(HttpClient client, Uri uri,
        HttpCompletionOption completion, CancellationToken token)
    {
        for (var redirects = 0; redirects < 5; redirects++)
        {
            var response = await client.GetAsync(uri, completion, token);
            if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
                HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
                return response;

            var location = response.Headers.Location;
            response.Dispose();
            if (location == null || !Uri.TryCreate(uri, location, out var next) ||
                !(IsHttpsHost(next, "release-assets.githubusercontent.com") || IsHttpsHost(next, "objects.githubusercontent.com")))
                throw new HttpRequestException(Strings.Get("InstallerUnavailable"));
            uri = next;
        }

        throw new HttpRequestException(Strings.Get("InstallerUnavailable"));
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
            using var client = CreateClient(TimeSpan.FromSeconds(10));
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
        var assets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { $"LogGrokX-{version}-x64-setup.exe", $"LogGrokX-{version}-x86-setup.exe", ChecksumsAssetName })
            assets[name] = GetReleaseAssetUrl(tag, name);

        return new ReleaseInfo(tag, GetReleasePageUrl(tag), FallbackReleaseNotes, assets);
    }

    private static string GetReleasePageUrl(string tag) => ReleasePageUrlPrefix + Uri.EscapeDataString(tag);

    private static string GetReleaseAssetUrl(string tag, string name) =>
        ReleaseDownloadUrlPrefix + Uri.EscapeDataString(tag) + "/" + Uri.EscapeDataString(name);

    private static ReleaseInfo? ParseRelease(JsonElement root)
    {
        var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
        if (!IsReleaseTag(tag))
            return null;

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

        return new ReleaseInfo(tag, GetReleasePageUrl(tag), notes ?? string.Empty, assets);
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
