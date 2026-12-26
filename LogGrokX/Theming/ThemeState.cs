using System;
using System.ComponentModel;
using Wpf.Ui.Appearance;

namespace LogGrokX.Theming;

public sealed class ThemeState : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public ThemeState()
    {
        // ApplicationThemeManager lives as long as the process, so it must not keep the owning resource dictionary alive.
        var state = new WeakReference<ThemeState>(this);
        ThemeChangedEvent? handler = null;
        handler = (_, _) =>
        {
            if (state.TryGetTarget(out var target))
                target.PropertyChanged?.Invoke(target, new PropertyChangedEventArgs(nameof(IsDark)));
            else
                ApplicationThemeManager.Changed -= handler;
        };
        ApplicationThemeManager.Changed += handler;
    }

    public bool IsDark => ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Dark;
}
