#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using DryIoc;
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

    internal sealed class TestApp : IDisposable
    {
        private readonly Container _root = new();
        private readonly ApplicationSettings _settings;

        public TestApp(ApplicationSettings? settings = null, UpdatesStub? updates = null, IAppDialogs? dialogs = null, IDesktopService? desktop = null)
        {
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
                throw new InvalidOperationException("UI fixtures require an STA thread.");
            var dispatcher = new WpfUiDispatcher(Dispatcher.CurrentDispatcher);
            _settings = settings ?? new ApplicationSettings(TestEnvironment.NewPath("appsettings.yaml"));
            Bootstrap.App.RegisterDependencies(_root, _settings, dispatcher, desktop ?? Desktop);
            _root.RegisterInstance(CreateAutocompleteCache(), IfAlreadyRegistered.Replace);
            _root.RegisterInstance(CreateSavedSearchStore(), IfAlreadyRegistered.Replace);
            _root.RegisterInstance(CreateThemeService(), IfAlreadyRegistered.Replace);
            _root.RegisterInstance<IAppDialogs>(dialogs ?? Dialogs, IfAlreadyRegistered.Replace);
            _root.RegisterInstance<IUpdateService>(updates ?? Updates, IfAlreadyRegistered.Replace);
            _root.RegisterInstance(new MainWindowFiles(TestEnvironment.NewPath("layout.settings"),
                TestEnvironment.NewPath("window.settings")), IfAlreadyRegistered.Replace);
            Main = _root.Resolve<MainWindowViewModel>();
        }

        public MainWindowViewModel Main { get; }
        public T Resolve<T>() => _root.Resolve<T>();
        public DocumentContainer Open(string path, ProfileSettings profile) =>
            _root.Resolve<Func<string, ProfileSettings, DocumentContainer>>()(path, profile);

        public void Dispose()
        {
            _root.Dispose();
            _settings.Dispose();
        }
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
