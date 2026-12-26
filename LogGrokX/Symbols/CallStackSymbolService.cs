using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LogGrokX.Data.Symbols;
using LogGrokX.Platform;

namespace LogGrokX.Symbols;

// Resolves call stack frames ("0# module.dll!GUID,age!rva") to function names and source lines: finds the PDB along
// the symbol path (downloading it from symbol servers into the cache), reads it with the platform symbol reader and
// locates the source files through the source path and the source server data of the PDB (#89).
public sealed class CallStackSymbolService : IDisposable
{
    // The address of a source file comes from the PDB, so the response is limited in size and time.
    internal const int MaxSourceSize = 32 * 1024 * 1024;
    private static readonly TimeSpan SourceDownloadTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan SourceCommandTimeout = TimeSpan.FromMinutes(2);

    private readonly ISymbolReader _reader;
    private readonly ICallStackPresenter _presenter;
    private readonly IDesktopService _desktop;
    private readonly IUiDispatcher _dispatcher;
    private readonly HttpClient _http;
    internal SettingsMonitor Settings { get; }
    private readonly object _sync = new();
    private bool _disposed;
    private readonly SymbolDownloadMonitor _downloads;
    private Session _session;
    private int _version;

    public CallStackSymbolService(ISymbolReader reader, ICallStackPresenter presenter, IDesktopService desktop,
        IUiDispatcher dispatcher, HttpClient http, SettingsMonitor settings, SymbolDownloadMonitor downloads)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _presenter = presenter ?? throw new ArgumentNullException(nameof(presenter));
        _desktop = desktop ?? throw new ArgumentNullException(nameof(desktop));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _http = http ?? throw new ArgumentNullException(nameof(http));
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _downloads = downloads ?? throw new ArgumentNullException(nameof(downloads));
        _session = CreateSession(settings.Current.Symbols);
        _downloads.CancelRequested += CancelDownloads;
        Settings.Changed += OnOptionsChanged;
        OnOptionsChanged();
    }

    public int Version => Volatile.Read(ref _version);

    internal int RequestedFrameCount => _session.Frames.Count;

    public bool IsEnabled => Settings.Current.Symbols.Enabled;

    public SymbolOptions Options => _session.Options;

    public event Action? Reset;

    public FrameSymbol Get(CallStackFrame frame)
    {
        var task = GetTask(frame);
        return task.IsCompletedSuccessfully ? task.Result : FrameSymbol.Pending;
    }

    public Task<FrameSymbol> ResolveAsync(CallStackFrame frame) => GetTask(frame);

    public Task<FrameSymbol[]> ResolveAllAsync(IEnumerable<CallStackFrame> frames) =>
        Task.WhenAll(frames.Select(GetTask));

    public Task<SourceFileResult> FindSourceAsync(FrameSymbol symbol)
    {
        if (symbol.Symbol?.File is not { Length: > 0 } file)
            return Task.FromResult(new SourceFileResult(null, null));

        var key = (symbol.PdbPath ?? string.Empty) + "|" + file;
        var session = _session;
        return session.Sources.GetOrAdd(key, _ => new Lazy<Task<SourceFileResult>>(
            () => Task.Run(() => FindSourceAsync(symbol.PdbPath, file, session)))).Value;
    }

    public void ShowCallStack(string text)
    {
        var frames = CallStackParser.Parse(text);
        if (frames.Count == 0)
            return;
        RetryCancelled();
        _presenter.Show(new CallStackViewModel(frames, this, _desktop, _dispatcher));
    }

    // Stops the running PDB searches. Their frames stay unresolved until the user asks for symbols again.
    public void CancelDownloads()
    {
        CancellationTokenSource downloads;
        lock (_sync)
            downloads = _session.ReplaceDownloads();
        _ = downloads.CancelAsync();
    }

    public void RetryCancelled() => _session.RemoveCancelled();

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            Settings.Changed -= OnOptionsChanged;
            _downloads.CancelRequested -= CancelDownloads;
        }

        _session.Close();
        _reader.Reset();
    }

    private Task<FrameSymbol> GetTask(CallStackFrame frame)
    {
        var session = _session;
        return session.Frames.GetOrAdd((frame.Module.ToLowerInvariant(), frame.Pdb, frame.Offset),
            _ => new Lazy<Task<FrameSymbol>>(() => ResolveFrameAsync(frame, session))).Value;
    }

    private async Task<FrameSymbol> ResolveFrameAsync(CallStackFrame frame, Session session)
    {
        try
        {
            var search = await session.Pdbs.GetOrAdd((frame.PdbFileName.ToLowerInvariant(), frame.Pdb), _ =>
                {
                    var cancellationToken = session.DownloadToken;
                    return new Lazy<Task<SymbolSearchResult>>(() => Task.Run(
                        () => session.Store.FindAsync(frame.PdbFileName, frame.Pdb, cancellationToken), cancellationToken));
                })
                .Value.ConfigureAwait(false);
            if (search.Path == null)
                return new FrameSymbol(FrameSymbolStatus.NoSymbols, null, null, search.Attempts);

            var symbol = await Task.Run(() =>
            {
                session.Lifetime.ThrowIfCancellationRequested();
                return _reader.Resolve(search.Path, frame.Offset);
            }).ConfigureAwait(false);
            return new FrameSymbol(symbol == null ? FrameSymbolStatus.NotResolved : FrameSymbolStatus.Resolved, symbol,
                search.Path, search.Attempts);
        }
        catch (OperationCanceledException)
        {
            return new FrameSymbol(FrameSymbolStatus.NoSymbols, null, null, [Localization.Strings.Get("SymbolDownloadCancelled")])
            {
                IsCancelled = true
            };
        }
        // A frame without a result would stay in the "resolving" state forever, so no error may escape.
        catch (Exception e)
        {
            Trace.TraceWarning($"Cannot resolve {frame}: {e}");
            return new FrameSymbol(FrameSymbolStatus.NoSymbols, null, null, [e.Message]);
        }
    }

    private async Task<SourceFileResult> FindSourceAsync(string? pdbPath, string file, Session session)
    {
        try
        {
            return await FindSourceCoreAsync(pdbPath, file, session).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Cannot find the source file {file}: {e}");
            return new SourceFileResult(null, $"{file}: {e.Message}");
        }
    }

    private async Task<SourceFileResult> FindSourceCoreAsync(string? pdbPath, string file, Session session)
    {
        var options = session.Options;
        var roots = SourcePathResolver.ParseRoots(options.SourcePath);
        var trustedHosts = new TrustedHosts(session.SymbolPath.Locations.Concat(roots));
        var local = SourcePathResolver.Find(file, roots, trustedHosts);
        if (local != null)
            return new SourceFileResult(local, null);

        if (pdbPath == null || !SourcePathResolver.UsesSourceServer(options.SourcePath))
            return new SourceFileResult(null, Localization.Strings.Format("SourceFileNotFound", file));

        var data = session.SourceServers.GetOrAdd(pdbPath, path => new Lazy<SourceServerData?>(() =>
            PdbFile.ReadSourceServerStream(path) is { } text ? SourceServerData.Parse(text) : null)).Value;
        var targetRoot = Path.Combine(options.EffectiveCachePath, "src");
        if (data == null || !data.TryGetTarget(file, targetRoot, out var target))
            return new SourceFileResult(null, Localization.Strings.Format("SourceFileNotFound", file));

        if (Uri.TryCreate(target.Target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            return await DownloadSourceAsync(uri, targetRoot, session.Lifetime).ConfigureAwait(false);

        if (!trustedHosts.Allows(target.Target))
            return new SourceFileResult(null, Localization.Strings.Format("SourceHostNotTrusted", target.Target));

        if (File.Exists(target.Target))
            return new SourceFileResult(target.Target, null);

        if (target.Command == null)
            return new SourceFileResult(null, Localization.Strings.Format("SourceFileNotFound", target.Target));

        if (!options.AllowSourceServerCommands)
            return new SourceFileResult(null, Localization.Strings.Format("SourceServerCommandDisabled", target.Command));

        return RunSourceCommand(target);
    }

    private async Task<SourceFileResult> DownloadSourceAsync(Uri uri, string targetRoot, CancellationToken cancellationToken)
    {
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(segment => string.Concat(Uri.UnescapeDataString(segment).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)))
            .Where(segment => segment is not ("." or ".."));
        var target = Path.Combine([targetRoot, uri.Host, .. segments]);
        if (File.Exists(target))
            return new SourceFileResult(target, null);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(SourceDownloadTimeout);
            using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(MaxSourceSize, timeout.Token).ConfigureAwait(false);
            var content = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await File.WriteAllBytesAsync(target, content, CancellationToken.None).ConfigureAwait(false);
            return new SourceFileResult(target, null);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return new SourceFileResult(null, $"{uri}: {e.Message}");
        }
    }

    private static SourceFileResult RunSourceCommand(SourceServerTarget target)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target.Target)!);
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c " + target.Command)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            });
            if (process == null)
                return new SourceFileResult(null, target.Command);

            var error = process.StandardError.ReadToEndAsync();
            _ = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(SourceCommandTimeout))
            {
                process.Kill(entireProcessTree: true);
                return new SourceFileResult(null, target.Command);
            }

            return File.Exists(target.Target)
                ? new SourceFileResult(target.Target, null)
                : new SourceFileResult(null, $"{target.Command}{Environment.NewLine}{error.GetAwaiter().GetResult()}".Trim());
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new SourceFileResult(null, $"{target.Command}: {e.Message}");
        }
    }

    private Session CreateSession(SymbolOptions options)
    {
        var path = SymbolPath.Parse(options.EffectiveSymbolPath, options.EffectiveCachePath);
        return new Session(options, path, new SymbolStore(path, _http, _downloads));
    }

    // Forgets downloaded data and failures, so the next request searches the symbol path again.
    public void Refresh() => Refresh(force: true);

    private void OnOptionsChanged() => Refresh(force: false);

    private void Refresh(bool force)
    {
        Session previous;
        lock (_sync)
        {
            var options = Settings.Current.Symbols;
            if (_disposed || (!force && options == _session.Options))
                return;

            previous = _session;
            _session = CreateSession(options);
            _reader.Reset();
            Interlocked.Increment(ref _version);
        }
        previous.Close();
        Reset?.Invoke();
    }

    // Results that belong to one state of the settings. A late search writes to its own session only.
    private sealed class Session(SymbolOptions options, SymbolPath symbolPath, SymbolStore store)
    {
        private readonly CancellationTokenSource _lifetime = new();
        private CancellationTokenSource _downloads = new();

        public SymbolOptions Options { get; } = options;

        public SymbolPath SymbolPath { get; } = symbolPath;

        public SymbolStore Store { get; } = store;

        public ConcurrentDictionary<(string file, PdbIdentity? pdb), Lazy<Task<SymbolSearchResult>>> Pdbs { get; } = new();

        public ConcurrentDictionary<(string module, PdbIdentity? pdb, ulong offset), Lazy<Task<FrameSymbol>>> Frames { get; } = new();

        public ConcurrentDictionary<string, Lazy<SourceServerData?>> SourceServers { get; } = new(StringComparer.OrdinalIgnoreCase);

        public ConcurrentDictionary<string, Lazy<Task<SourceFileResult>>> Sources { get; } = new(StringComparer.OrdinalIgnoreCase);

        public CancellationToken Lifetime => _lifetime.Token;

        public CancellationToken DownloadToken => Volatile.Read(ref _downloads).Token;

        public CancellationTokenSource ReplaceDownloads() =>
            Interlocked.Exchange(ref _downloads, CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token));

        public void Close()
        {
            _lifetime.Cancel();
            Volatile.Read(ref _downloads).Cancel();
        }

        public void RemoveCancelled()
        {
            foreach (var entry in Pdbs)
            {
                if (entry.Value is { IsValueCreated: true, Value.IsCanceled: true })
                    Pdbs.TryRemove(entry);
            }

            foreach (var entry in Frames)
            {
                if (entry.Value is { IsValueCreated: true, Value: { IsCompletedSuccessfully: true, Result.IsCancelled: true } })
                    Frames.TryRemove(entry);
            }
        }
    }
}
