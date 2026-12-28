using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LogGrokX.Data.Symbols;

public sealed record SymbolSearchResult(string? Path, IReadOnlyList<string> Attempts);

public enum SymbolDownloadState
{
    Connecting,
    Downloading,
    Finished
}

// State of one PDB search on http(s) servers; Id tells apart searches for files with the same name.
public sealed record SymbolDownloadProgress(long Id, string FileName, SymbolDownloadState State, long Received = 0,
    long? Total = null);

// Looks a PDB up along a symbol path the way symsrv does: flat directories, symbol store layout
// "<file>/<GUID><age>/<file>", downstream caches and http(s) symbol servers (with "file.ptr" redirects).
public sealed class SymbolStore
{
    // Large PDBs may take longer than any fixed limit, so only a server that sends nothing is given up.
    public static readonly TimeSpan DefaultStallTimeout = TimeSpan.FromMinutes(1);

    private const int MaxPointerLength = 64 * 1024;
    private const int UnknownSizeReportStep = 256 * 1024;
    private const int MaxStoreAttempts = 10;
    private static readonly TimeSpan StoreRetryDelay = TimeSpan.FromMilliseconds(50);
    private static long _lastSearchId;

    private readonly SymbolPath _path;
    private readonly HttpClient? _http;
    private readonly IProgress<SymbolDownloadProgress>? _progress;
    private readonly TimeSpan _stallTimeout;
    private readonly TrustedHosts _trustedHosts;

    public SymbolStore(SymbolPath path, HttpClient? http, IProgress<SymbolDownloadProgress>? progress = null,
        TimeSpan? stallTimeout = null)
    {
        _path = path;
        _http = http;
        _progress = progress;
        _stallTimeout = stallTimeout ?? DefaultStallTimeout;
        _trustedHosts = new TrustedHosts(path.Locations);
    }

    public async Task<SymbolSearchResult> FindAsync(string fileName, PdbIdentity? pdb, CancellationToken cancellationToken)
    {
        var attempts = new List<string>();
        if (fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return new SymbolSearchResult(null, [$"{fileName}: invalid file name"]);

        var search = new Search(Interlocked.Increment(ref _lastSearchId), fileName, _progress);
        try
        {
            foreach (var element in _path.Elements)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var found = element switch
                {
                    SymbolDirectory directory => FindInDirectory(directory.Path, fileName, pdb, attempts),
                    SymbolServer server when pdb != null =>
                        await FindOnServerAsync(server, pdb, attempts, search, cancellationToken).ConfigureAwait(false),
                    _ => null
                };
                if (found != null)
                    return new SymbolSearchResult(found, attempts);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new SymbolSearchResult(null, attempts);
        }
        finally
        {
            search.Finish();
        }
    }

    private static string? FindInDirectory(string directory, string fileName, PdbIdentity? pdb, List<string> attempts)
    {
        if (pdb != null)
        {
            var stored = Path.Combine(directory, pdb.FileName, pdb.Index, pdb.FileName);
            if (Accept(stored, pdb, attempts))
                return stored;
        }

        var flat = Path.Combine(directory, fileName);
        return Accept(flat, pdb, attempts) ? flat : null;
    }

    private static bool Accept(string path, PdbIdentity? pdb, List<string> attempts)
    {
        attempts.Add(path);
        if (!File.Exists(path))
            return false;
        if (pdb == null || Matches(path, pdb))
            return true;

        attempts.Add($"{path}: the PDB does not match {pdb.Index}");
        return false;
    }

    private static bool Matches(string path, PdbIdentity pdb) =>
        PdbFile.TryReadIdentity(path, out var signature, out var age, out var dbiAge) &&
        signature == pdb.Signature && (age == pdb.Age || dbiAge == pdb.Age);

    private async Task<string?> FindOnServerAsync(SymbolServer server, PdbIdentity pdb, List<string> attempts,
        Search search, CancellationToken cancellationToken)
    {
        var relative = Path.Combine(pdb.FileName, pdb.Index, pdb.FileName);
        foreach (var cache in server.Caches)
        {
            var cached = Path.Combine(cache, relative);
            if (Accept(cached, pdb, attempts))
                return cached;
        }

        if (!server.IsHttp)
        {
            var stored = Path.Combine(server.Server, relative);
            if (Accept(stored, pdb, attempts))
                return stored;

            return FollowPointer(ReadPointer(Path.Combine(server.Server, pdb.FileName, pdb.Index, "file.ptr")), pdb, attempts);
        }

        if (_http == null || server.Caches.Count == 0)
            return null;

        var baseUrl = server.Server.TrimEnd('/') + "/" + Uri.EscapeDataString(pdb.FileName) + "/" + pdb.Index + "/";
        var url = baseUrl + Uri.EscapeDataString(pdb.FileName);
        attempts.Add(url);
        search.Connect();
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            stall.CancelAfter(_stallTimeout);
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stall.Token)
                .ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                var target = Path.Combine(server.Caches[0], relative);
                if (await SaveAsync(response, target, pdb, search, stall).ConfigureAwait(false))
                    return target;
                attempts.Add($"{url}: the PDB does not match {pdb.Index}");
                return null;
            }

            attempts.Add($"{url}: {(int)response.StatusCode} {response.ReasonPhrase}");
            if (response.StatusCode != HttpStatusCode.NotFound)
                return null;

            var pointerUrl = baseUrl + "file.ptr";
            attempts.Add(pointerUrl);
            stall.CancelAfter(_stallTimeout);
            using var pointerResponse = await _http.GetAsync(pointerUrl, HttpCompletionOption.ResponseHeadersRead, stall.Token)
                .ConfigureAwait(false);
            return pointerResponse.IsSuccessStatusCode
                ? FollowPointer(await ReadPointerAsync(pointerResponse, stall).ConfigureAwait(false), pdb, attempts)
                : null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            attempts.Add($"{url}: the server has stopped responding");
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or
                                      InvalidOperationException or FormatException or ArgumentException or NotSupportedException)
        {
            attempts.Add($"{url}: {e.Message}");
            return null;
        }
    }

    private async Task<bool> SaveAsync(HttpResponseMessage response, string target, PdbIdentity pdb, Search search,
        CancellationTokenSource stall)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = File.Create(temporary))
                await CopyAsync(response, file, search, stall).ConfigureAwait(false);
            if (!Matches(temporary, pdb))
                return false;
            await StoreAsync(temporary, target, pdb, stall.Token).ConfigureAwait(false);
            return true;
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    // Another search may be storing the same PDB or may have already stored and opened it.
    private static async Task StoreAsync(string temporary, string target, PdbIdentity pdb, CancellationToken cancellationToken)
    {
        for (var attempt = 1; !Matches(target, pdb); attempt++)
        {
            try
            {
                File.Move(temporary, target, overwrite: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < MaxStoreAttempts)
            {
                await Task.Delay(StoreRetryDelay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task CopyAsync(HttpResponseMessage response, Stream file, Search search, CancellationTokenSource stall)
    {
        var total = response.Content.Headers.ContentLength is > 0 and var length ? length : (long?)null;
        search.Download(0, total);
        await using var content = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
        var buffer = new byte[80 * 1024];
        long received = 0;
        long reported = 0;
        while (true)
        {
            stall.CancelAfter(_stallTimeout);
            var count = await content.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
            if (count == 0)
                break;

            await file.WriteAsync(buffer.AsMemory(0, count), stall.Token).ConfigureAwait(false);
            received += count;
            if (received - reported < (total / 100 ?? UnknownSizeReportStep))
                continue;
            reported = received;
            search.Download(received, total);
        }

        stall.CancelAfter(Timeout.InfiniteTimeSpan);
        search.Download(received, total);
    }

    private async Task<string?> ReadPointerAsync(HttpResponseMessage response, CancellationTokenSource stall)
    {
        stall.CancelAfter(_stallTimeout);
        await using var content = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
        var buffer = new byte[MaxPointerLength];
        var length = await content.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, stall.Token)
            .ConfigureAwait(false);
        return ParsePointer(Encoding.UTF8.GetString(buffer, 0, length));
    }

    private string? FollowPointer(string? pointer, PdbIdentity pdb, List<string> attempts)
    {
        if (pointer == null)
            return null;
        if (!_trustedHosts.Allows(pointer) || !Path.IsPathFullyQualified(pointer))
        {
            attempts.Add($"{pointer}: the host of file.ptr is not in the symbol path");
            return null;
        }

        return Accept(pointer, pdb, attempts) ? pointer : null;
    }

    private static string? ReadPointer(string path)
    {
        try
        {
            return File.Exists(path) && new FileInfo(path).Length <= MaxPointerLength
                ? ParsePointer(File.ReadAllText(path))
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static string? ParsePointer(string content)
    {
        content = content.Trim();
        return content.StartsWith("PATH:", StringComparison.OrdinalIgnoreCase) ? content[5..].Trim() : null;
    }

    private sealed class Search(long id, string fileName, IProgress<SymbolDownloadProgress>? progress)
    {
        private bool _started;

        public void Connect()
        {
            _started = true;
            Report(SymbolDownloadState.Connecting);
        }

        public void Download(long received, long? total) => Report(SymbolDownloadState.Downloading, received, total);

        public void Finish()
        {
            if (_started)
                Report(SymbolDownloadState.Finished);
        }

        private void Report(SymbolDownloadState state, long received = 0, long? total = null) =>
            progress?.Report(new SymbolDownloadProgress(id, fileName, state, received, total));
    }
}
