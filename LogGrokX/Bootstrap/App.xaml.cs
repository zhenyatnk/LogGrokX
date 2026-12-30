using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Windows;
using DryIoc;
using LogGrokX.Data;
using LogGrokX.Diagnostics;
using LogGrokX.Localization;
using LogGrokX.MarkedLines;
using LogGrokX.Search;
using LogGrokX.Symbols;
using LogGrokX.Theming;
using LogGrokX.Platform;

namespace LogGrokX.Bootstrap
{
    public partial class App
    {
        internal const string SymbolClientKey = "Symbols";

        private readonly ApplicationSettings _settings;
        private readonly string _columnWidthsPath = HomeDirectoryPathProvider.GetDataFileFullPath("ColumnWidths.json");
        private readonly Container _container;
        private readonly UnhandledExceptionHandler _unhandledExceptions;

        public App(ApplicationSettings settings)
        {
            _settings = settings;
            var dispatcher = new WpfUiDispatcher(Dispatcher);
            _settings.StartColumnWidthPersistence(_columnWidthsPath, dispatcher);
            LocalizationService.Initialize(settings.ViewSettings.Language);
            TracesLogger.Initialize();
            ExceptionsLogger.Initialize();
            // Windows Error Reporting is configured only at startup, so later changes of the setting must not apply here.
            _unhandledExceptions = new UnhandledExceptionHandler(Dispatcher,
                canContinue: () => MainWindow is { IsLoaded: true },
                keepCrashDumps: settings.DebugSettings.EnableCrashDumps,
                ShowUnhandledException);
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            _container = new Container();

            Trace.TraceInformation($"Git info: {ThisAssembly.Git.Branch}:{ThisAssembly.Git.Commit}");

            RegisterDependencies(_container, settings, dispatcher, new WindowsDesktopService());
            Trace.TraceInformation("Initialization complete.");

            InitializeComponent();
        }

        public void OnNextInstanceStared(IEnumerable<string> commandLine)
        {
            ProcessCommandLine(commandLine);

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (MainWindow == null) throw new InvalidOperationException();
                if (MainWindow.WindowState == WindowState.Minimized)
                {
                    MainWindow.WindowState = WindowState.Normal;
                }

                MainWindow.Activate();
                MainWindow.Topmost = true;
                MainWindow.Topmost = false;
                MainWindow.Focus();
            }));
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            PerfProbe.Start();

            _container.Resolve<UiThemeService>().ApplySavedTheme(
                _settings.ViewSettings.AccentColor);

            var mainWindow = _container.Resolve<MainWindow>();
            mainWindow.Show();
            ShowWhatsNewIfAny(mainWindow);
            _container.Resolve<UpdateCheckService>().CheckOnStartup();

            ProcessCommandLine(e.Args.Where(item => item != null));
        }

        private void ShowWhatsNewIfAny(Window owner)
        {
            var pending = _container.Resolve<UpdateRestartStore>().TakePendingReleaseForCurrentVersion();
            if (pending == null)
                return;

            var create = _container.Resolve<Func<PendingRelease, WhatsNewViewModel>>();
            var window = new WhatsNewWindow(create(pending));
            if (owner.IsVisible)
                window.Owner = owner;
            window.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            base.OnExit(e);
            var updates = _container.Resolve<UpdateCheckService>();
            updates.LaunchPendingInstaller();
            updates.Dispose();
            _container.Resolve<SearchAutocompleteCache>().Save();
            _container.Resolve<SavedSearchPatternStore>().Save();
            _settings.SaveColumnWidths(_columnWidthsPath);
            _container.Dispose();
            _unhandledExceptions.Dispose();
        }

        private void ShowUnhandledException(Exception exception, bool isFatal)
        {
            var message = Strings.Format(isFatal ? "FatalError" : "UnexpectedError", exception.Message);
            var image = isFatal ? MessageBoxImage.Error : MessageBoxImage.Warning;
            if (MainWindow is { IsLoaded: true } owner)
                MessageBox.Show(owner, message, "LogGrokX", MessageBoxButton.OK, image);
            else
                MessageBox.Show(message, "LogGrokX", MessageBoxButton.OK, image);
        }

        internal static void RegisterDependencies(Container container, ApplicationSettings settings,
            IUiDispatcher dispatcher, IDesktopService desktop)
        {
            LoggerRegistrationHelper.Register(container);
            DocumentContainer.Register(container);
            // The settings are owned and disposed by the caller, not by the container.
            container.RegisterInstance(settings, setup: Setup.With(preventDisposal: true));
            container.Register<MainWindowViewModel>(Reuse.Singleton);
            container.Register<BulkOperationService>(Reuse.Singleton);
            container.Register<SearchAutocompleteCache>(Reuse.Singleton);
            container.Register<SavedSearchPatternStore>(Reuse.Singleton);
            container.RegisterInstance<IUiDispatcher>(dispatcher);
            container.RegisterDelegate(c => c.Resolve<ApplicationSettings>().Monitor, Reuse.Singleton);
            container.Register<DisplaySettingsMonitor>(Reuse.Singleton,
                Made.Of(() => new DisplaySettingsMonitor(Arg.Of<IUiDispatcher>(), Arg.Of<SettingsMonitor>(), Arg.Of<CallStackSymbolService>())));
            container.Register<ISymbolReader, DbgHelpSymbolReader>(Reuse.Singleton);
            container.Register<ICallStackPresenter, WpfCallStackPresenter>(Reuse.Singleton);
            container.RegisterDelegate(_ =>
            {
                var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
                var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Microsoft-Symbol-Server/10.0.0.0");
                client.DefaultRequestHeaders.UserAgent.ParseAdd("LogGrokX");
                return client;
            }, Reuse.Singleton, serviceKey: SymbolClientKey);
            container.Register<SymbolDownloadMonitor>(Reuse.Singleton);
            container.Register<CallStackSymbolService>(Reuse.Singleton,
                made: Parameters.Of.Type<HttpClient>(serviceKey: SymbolClientKey));
            container.RegisterInstance<IDesktopService>(desktop);
            container.Register<IUpdatePresenter, WpfUpdatePresenter>(Reuse.Singleton);
            container.Register<IAppDialogs, WpfAppDialogs>(Reuse.Singleton);
            container.Register<IColorValidator, WpfColorValidator>(Reuse.Singleton);
            container.Register<Settings.SettingsViewModel>();
            container.Register<UiThemeService>(Reuse.Singleton);
            container.RegisterMapping<IThemeService, UiThemeService>();
            container.Register<TimelinePlacementService>(Reuse.Singleton);
            container.Register<ITextSizePresenter, WpfTextSizePresenter>(Reuse.Singleton);
            container.Register<TextZoomService>(Reuse.Singleton);
            container.Register<ThreadGroupingService>(Reuse.Singleton);
            container.Register<MergedFilesViewService>(Reuse.Singleton);
            container.Register<UpdateIndicatorService>(Reuse.Singleton);
            container.Register<IApplicationLifetime, WpfApplicationLifetime>(Reuse.Singleton);
            container.Register<UpdateHttpClients>(Reuse.Singleton);
            container.RegisterDelegate(_ => new UpdateRestartStore(
                HomeDirectoryPathProvider.GetDataFileFullPath, BuildInfo.Version), Reuse.Singleton);
            container.Register<SupportViewModel>();
            container.Register<WhatsNewViewModel>();
            container.Register<UpdateCheckService>(Reuse.Singleton);
            container.RegisterMapping<IUpdateService, UpdateCheckService>();
            container.Register<MarkedLinesViewModel>(setup: Setup.With(allowDisposableTransient: true));
            container.RegisterDelegate(_ => new MainWindowFiles(
                HomeDirectoryPathProvider.GetDataFileFullPath("layout.settings"),
                HomeDirectoryPathProvider.GetDataFileFullPath("window.settings")), Reuse.Singleton);
            container.Register<MainWindow>();
        }

        private void ProcessCommandLine(IEnumerable<string> commandLine)
        {
            var mainVm = _container.Resolve<MainWindowViewModel>();
            foreach (var item in commandLine)
            {
                if (item == UpdateCheckService.RestoreFilesArgument)
                {
                    var documents = _container.Resolve<UpdateRestartStore>().TakeRestartDocuments();
                    Dispatcher.BeginInvoke(new Action(() => mainVm.RestoreDocuments(documents)));
                }
                else
                {
                    Dispatcher.BeginInvoke(new Action(() => mainVm.AddDocument(item)));
                }
            }
        }
    }
}
