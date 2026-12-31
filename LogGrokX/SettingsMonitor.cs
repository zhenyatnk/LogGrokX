using System;
using System.Threading;
using LogGrokX.Controls.TextRender;
using LogGrokX.Data;
using LogGrokX.Symbols;

namespace LogGrokX;

public readonly record struct TextOptions(ViewSettings.ViewBigLine BigLine, int BigLineSize, int CollapseToLines = 20)
{
    public static TextOptions FromSettings(ViewSettings view) => new(view.BigLine, view.BigLineSize, view.CollapseToLines);
    public static TextOptions Default { get; } = FromSettings(new ViewSettings());
}

public sealed record SettingsSnapshot(BinaryDetectionOptions Detection, ValueMapper Mapper,
    SymbolOptions Symbols, TextOptions Text, long Version);

public sealed class SettingsMonitor
{
    private SettingsSnapshot _current = new(BinaryDetectionOptions.All, ValueMapper.Empty,
        SymbolOptions.Default, TextOptions.Default, 0);

    public SettingsSnapshot Current => Volatile.Read(ref _current);
    public event Action? Changed;
    public FoldingLayoutOptions FoldingLayout { get; } = new();

    internal void Publish(BinaryDetectionOptions? detection = null, ValueMapper? mapper = null,
        SymbolOptions? symbols = null, TextOptions? text = null) =>
        Update(detection, mapper, symbols, text)?.Invoke();

    internal Action? Update(BinaryDetectionOptions? detection, ValueMapper? mapper,
        SymbolOptions? symbols, TextOptions? text)
    {
        while (true)
        {
            var previous = Current;
            var next = previous with
            {
                Detection = detection ?? previous.Detection,
                Mapper = mapper ?? previous.Mapper,
                Symbols = symbols ?? previous.Symbols,
                Text = text ?? previous.Text
            };
            if (next == previous)
                return null;

            next = next with { Version = previous.Version + 1 };
            if (ReferenceEquals(Interlocked.CompareExchange(ref _current, next, previous), previous))
                return Changed;
        }
    }
}
