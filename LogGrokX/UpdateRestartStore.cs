using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using LogGrokX.Platform;

namespace LogGrokX;

/// <summary>
/// Serializes reads and writes for callers sharing this instance within one process.
/// Separate instances and processes can still read the same restart state.
/// </summary>
public sealed class UpdateRestartStore(Func<string, string> getPath, string currentVersion)
{
    private const string PendingReleaseFile = "pending-update.json";
    private const string RestartFilesFile = "update-restart.json";
    private readonly object _sync = new();

    internal void SavePendingRelease(ReleaseInfo release) =>
        TryWrite(PendingReleaseFile, new PendingRelease(release.Tag, release.Notes, release.PageUrl));

    public PendingRelease? TakePendingReleaseForCurrentVersion()
    {
        try
        {
            var json = Take(PendingReleaseFile);
            if (json == null)
                return null;

            var pending = JsonSerializer.Deserialize<PendingRelease>(json);
            return pending != null &&
                   string.Equals(NormalizeVersion(pending.Version), NormalizeVersion(currentVersion),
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

    internal bool TrySaveRestartDocuments(IEnumerable<UpdateRestartDocument> documents) =>
        TryWrite(RestartFilesFile, documents);

    private bool TryWrite<T>(string fileName, T data)
    {
        try
        {
            var json = JsonSerializer.Serialize(data);
            lock (_sync)
                File.WriteAllText(getPath(fileName), json);
            return true;
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Failed to save {fileName} for update restart: {e.Message}");
            return false;
        }
    }

    private string? Take(string fileName)
    {
        lock (_sync)
        {
            var path = getPath(fileName);
            if (!File.Exists(path))
                return null;
            var json = File.ReadAllText(path);
            File.Delete(path);
            return json;
        }
    }

    public IReadOnlyList<UpdateRestartDocument> TakeRestartDocuments()
    {
        try
        {
            var json = Take(RestartFilesFile);
            if (json == null)
                return [];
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
}
