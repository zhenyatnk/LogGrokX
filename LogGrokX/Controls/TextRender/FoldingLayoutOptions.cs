using System;

namespace LogGrokX.Controls.TextRender;

public sealed class FoldingLayoutOptions
{
    private bool _useMessageGutter = true;

    public static FoldingLayoutOptions Instance { get; } = new();

    public bool UseMessageGutter
    {
        get => _useMessageGutter;
        set => UpdateMessageGutter(value)?.Invoke();
    }

    internal Action? UpdateMessageGutter(bool value)
    {
        if (_useMessageGutter == value) return null;
        _useMessageGutter = value;
        return () => Changed?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? Changed;
}
