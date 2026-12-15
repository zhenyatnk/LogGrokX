using System;
using LogGrokX.Platform;
using System.Windows.Input;
using LogGrokX.Localization;

namespace LogGrokX;

public sealed class WhatsNewViewModel : ViewModelBase
{
    private readonly string _pageUrl;

    public WhatsNewViewModel(PendingRelease release, IDesktopService desktop)
    {
        _pageUrl = release.PageUrl;
        Version = release.Version.TrimStart('v', 'V');
        ReleaseNotes = string.IsNullOrWhiteSpace(release.Notes) ? Strings.Get("NoReleaseNotes") : release.Notes.Trim();

        OpenReleasePageCommand = new DelegateCommand(() => desktop.OpenUrl(_pageUrl));
        CloseCommand = new DelegateCommand(Close);
    }

    public event Action? CloseRequested;

    public string Version { get; }
    public string UpdatedTitle => Strings.Format("UpdatedTitle", Version);

    public string ReleaseNotes { get; }

    public ICommand OpenReleasePageCommand { get; }

    public ICommand CloseCommand { get; }

    private void Close() => CloseRequested?.Invoke();
}
