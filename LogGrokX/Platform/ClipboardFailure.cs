using System;
using System.Windows;
using LogGrokX.Localization;

namespace LogGrokX.Platform;

/// <summary>
/// Reports a clipboard write failure (for example, the clipboard is locked by another process)
/// instead of letting the exception escape from async void handlers.
/// </summary>
internal static class ClipboardFailure
{
    public static void Show(Exception exception, Window? owner = null)
    {
        if (Application.Current == null) return;
        owner ??= Application.Current.MainWindow;
        var message = Strings.Format("ClipboardCopyFailed", exception.Message);
        var title = Strings.Get("Copy");
        if (owner != null)
            MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        else
            MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
