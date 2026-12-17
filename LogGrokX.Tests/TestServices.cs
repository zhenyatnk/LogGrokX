#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using LogGrokX.MarkedLines;
using LogGrokX.Platform;
using LogGrokX.Search;
using LogGrokX.Theming;

namespace LogGrokX.Tests;

internal static class TestServices
{
    internal static IDesktopService Desktop { get; } = new DesktopStub();
    internal static IAppDialogs Dialogs { get; } = new DialogsStub();
    internal static UpdatesStub Updates { get; } = new();
    internal static IUiDispatcher Inline { get; } = new InlineDispatcher();
    internal static DisplaySettingsMonitor DisplaySettings { get; } = new(Inline, new SettingsMonitor());

    internal static SearchAutocompleteCache CreateAutocompleteCache() => new(TestEnvironment.NewPath("AutocompleteCache.json"));
    internal static SavedSearchPatternStore CreateSavedSearchStore() => SavedSearchPatternStore.LoadFromFile(TestEnvironment.NewPath("SavedSearches.json"));
    internal static UiThemeService CreateThemeService() => new(TestEnvironment.NewPath("Theme.json"));

    internal static MainWindowViewModel CreateMain(ApplicationSettings settings, UpdatesStub? updates = null, IAppDialogs? dialogs = null)
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException("UI fixtures require an STA thread.");
        var dispatcher = new WpfUiDispatcher(Dispatcher.CurrentDispatcher);
        var bulkOperations = new BulkOperationService(dispatcher);
        return new MainWindowViewModel(settings, CreateAutocompleteCache(), CreateSavedSearchStore(),
            CreateThemeService(), new TimelinePlacementService(settings), new TextZoomService(settings),
            new ThreadGroupingService(settings), new MergedFilesViewService(), dialogs ?? Dialogs,
            documents => new MarkedLinesViewModel(documents, bulkOperations), new WpfColorValidator(), dispatcher, Desktop,
            new DisplaySettingsMonitor(dispatcher, settings.Monitor), new UpdateIndicatorService(settings), updates ?? Updates, bulkOperations);
    }

    private sealed class DesktopStub : IDesktopService
    {
        public void OpenUrl(string url) => throw new InvalidOperationException("Unexpected shell command.");
        public void OpenPath(string path) => throw new InvalidOperationException("Unexpected shell command.");
        public void RevealFile(string path) => throw new InvalidOperationException("Unexpected shell command.");
        public void SetClipboardText(string text) => throw new InvalidOperationException("Unexpected clipboard command.");
    }

    private sealed class DialogsStub : IAppDialogs
    {
        public IReadOnlyList<string> SelectLogFiles() => [];
        public void ShowWarning(string message, string title) { }
        public void ShowSettings() => throw new InvalidOperationException("Unexpected dialog.");
        public void ShowSupport() => throw new InvalidOperationException("Unexpected dialog.");
        public void ShowSavedSearches() => throw new InvalidOperationException("Unexpected dialog.");
    }

    internal sealed class UpdatesStub : IUpdateService
    {
        public UpdateStatus Status { get; private set; } = new(UpdateState.None, null, 0);
        public List<UpdateRestartDocument> RestartDocuments { get; } = [];
        public event Action? StatusChanged;
        public void SetStatus(UpdateStatus status)
        {
            Status = status;
            StatusChanged?.Invoke();
        }
        public bool CanInstall(ReleaseInfo release) => false;
        public Task<ReleaseInfo?> CheckNowAsync() => Task.FromResult<ReleaseInfo?>(null);
        public Task DownloadAvailableAsync() => Task.CompletedTask;
        public Task DownloadInstallerAsync(ReleaseInfo release, IProgress<double> progress, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Unexpected download.");
        public void SkipVersion(string tag) { }
        public bool RestartAndInstall(IEnumerable<UpdateRestartDocument> documents)
        {
            RestartDocuments.AddRange(documents);
            return true;
        }
    }

    private sealed class InlineDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;
        public IDisposable Post(Action action) => throw new InvalidOperationException("Unexpected dispatch.");
        public IUiTimer CreateTimer(TimeSpan interval, Action tick, UiTimerPriority priority = UiTimerPriority.Normal) =>
            throw new InvalidOperationException("Unexpected timer.");
    }
}
