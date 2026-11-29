using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using LogGrokX.Localization;
using TextCopy;

namespace LogGrokX.Platform;

internal static class WpfClipboard
{
    public static void SetText(string text, Window? owner = null) =>
        SetText(text, ClipboardService.SetText, (message, title) => ShowWarning(owner, message, title));

    internal static void SetText(string text, Action<string> writeText, Action<string, string> showWarning)
    {
        try
        {
            writeText(text);
        }
        catch (ExternalException error)
        {
            showWarning(Strings.Format("ClipboardCopyFailed", error.Message), Strings.Get("Copy"));
        }
    }

    private static void ShowWarning(Window? owner, string message, string title)
    {
        var app = Application.Current;
        owner ??= app?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? app?.MainWindow;
        if (owner != null)
            MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        else
            MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
