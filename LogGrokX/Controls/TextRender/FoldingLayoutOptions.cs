using System;
using System.ComponentModel;

namespace LogGrokX.Controls.TextRender;

public sealed class FoldingLayoutOptions : INotifyPropertyChanged
{
    private bool _useMessageGutter = true;

    public bool UseMessageGutter
    {
        get => _useMessageGutter;
        internal set => UpdateMessageGutter(value)?.Invoke();
    }

    internal Action? UpdateMessageGutter(bool value)
    {
        if (_useMessageGutter == value) return null;
        _useMessageGutter = value;
        return () => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UseMessageGutter)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
