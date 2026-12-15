using System;
using System.IO;

namespace LogGrokX.Symbols;

public sealed record SymbolOptions(bool Enabled, string SymbolPath, string SourcePath, string CachePath,
    bool AllowSourceServerCommands)
{
    public static SymbolOptions Default { get; } = FromSettings(new SymbolSettings());

    public string EffectiveSymbolPath =>
        string.IsNullOrWhiteSpace(SymbolPath) ? Environment.GetEnvironmentVariable("_NT_SYMBOL_PATH") ?? string.Empty : SymbolPath;

    public string EffectiveCachePath =>
        string.IsNullOrWhiteSpace(CachePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogGrokX", "Symbols")
            : Environment.ExpandEnvironmentVariables(CachePath.Trim());

    public static SymbolOptions FromSettings(SymbolSettings settings) =>
        new(settings.Enabled, settings.SymbolPath?.Trim() ?? string.Empty, settings.SourcePath?.Trim() ?? string.Empty,
            settings.CachePath?.Trim() ?? string.Empty, settings.AllowSourceServerCommands);
}
