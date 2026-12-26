using System;
using System.Collections.Generic;

namespace LogGrokX.Data.Symbols;

// Checks paths that come from downloaded data ("file.ptr", the contents of a PDB). Opening a UNC path sends the
// user's NTLM credentials to that host, so only the hosts the user has configured are allowed.
public sealed class TrustedHosts
{
    private readonly HashSet<string> _hosts = new(StringComparer.OrdinalIgnoreCase);

    public TrustedHosts(IEnumerable<string> configuredLocations)
    {
        foreach (var location in configuredLocations)
        {
            if (Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                _hosts.Add(uri.Host);
            else if (TryGetUncHost(location, out var host) && host.Length > 0)
                _hosts.Add(host);
        }
    }

    public bool Allows(string path) => !TryGetUncHost(path, out var host) || _hosts.Contains(host);

    // Device paths ("\\?\UNC\host", "\\.\pipe") are reported as UNC paths without a host, so they are never allowed.
    private static bool TryGetUncHost(string path, out string host)
    {
        host = string.Empty;
        path = path.Trim().Replace('/', '\\');
        if (path.StartsWith(@"\??\", StringComparison.Ordinal))
            return true;
        if (!path.StartsWith(@"\\", StringComparison.Ordinal))
            return false;

        var end = path.IndexOf('\\', 2);
        var name = end < 0 ? path[2..] : path[2..end];
        if (name is not ("?" or "."))
            host = name;
        return true;
    }
}
