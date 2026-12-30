using LogGrokX.Platform.Colors;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Input;
using LogGrokX.AvalonDockExtensions;
using LogGrokX.Controls.TextRender;
using LogGrokX.Data;
using LogGrokX.Localization;
using LogGrokX.MarkedLines;
using LogGrokX.MergedView;
using LogGrokX.Search;
using LogGrokX.Platform;
using LogGrokX.Settings;
using LogGrokX.Symbols;

namespace LogGrokX
{
    public class MainWindowViewModel : ViewModelBase, IContentProvider, IDisposable
    {
        private DocumentViewModel? _currentDocument;
        private readonly ApplicationSettings _applicationSettings;
        private readonly SearchAutocompleteCache _searchAutocompleteCache;
        private readonly SavedSearchPatternStore _savedSearchPatternStore;
        private readonly IThemeService _themeService;
        private readonly IColorValidator _colorValidator;
        private readonly TimelinePlacementService _timelinePlacementService;
        private readonly TextZoomService _textZoomService;
        private readonly ThreadGroupingService _threadGroupingService;
        private readonly MergedFilesViewService _mergedFilesViewService;
        private readonly IAppDialogs _dialogs;
        private readonly Dictionary<DocumentViewModel, DocumentContainer> _containers = new();
        private readonly IUiDispatcher _dispatcher;
        private readonly Func<string, ProfileSettings, DocumentContainer> _openDocument;
        private readonly UpdateIndicatorService _updateIndicatorService;
        private readonly IUpdateService _updates;
        private bool _disposed;
        private ProfileSettings _selectedProfile;
        private ProfileSettings _appliedProfile;
        private ProfileSettings? _lastFailedProfile;
        private bool _refreshingProfiles;

        public ObservableCollection<ProfileSettings> Profiles { get; }

        public ObservableCollection<DocumentViewModel> Documents { get; }

        public MarkedLinesViewModel MarkedLinesViewModel { get; }

        public MergedViewModel MergedViewModel { get; }

        public BulkOperationService BulkOperations { get; }

        public SymbolDownloadMonitor SymbolDownloads { get; }

        public ICommand OpenFileCommand { get; }

        public ICommand OnDocumentCloseCommand { get; }

        public ICommand DropCommand { get; }

        public MainWindowViewModel(ApplicationSettings applicationSettings,
            SearchAutocompleteCache searchAutocompleteCache,
            SavedSearchPatternStore savedSearchPatternStore,
            IThemeService themeService,
            TimelinePlacementService timelinePlacementService,
            TextZoomService textZoomService,
            ThreadGroupingService threadGroupingService,
            MergedFilesViewService mergedFilesViewService,
            IAppDialogs dialogs,
            Func<ObservableCollection<DocumentViewModel>, MarkedLinesViewModel> markedLinesViewModelFactory,
            IColorValidator colorValidator, IUiDispatcher dispatcher,
            Func<string, ProfileSettings, DocumentContainer> openDocument, UpdateIndicatorService updateIndicatorService, IUpdateService updates,
            BulkOperationService bulkOperations, SymbolDownloadMonitor symbolDownloads)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _openDocument = openDocument ?? throw new ArgumentNullException(nameof(openDocument));
            _updateIndicatorService = updateIndicatorService ?? throw new ArgumentNullException(nameof(updateIndicatorService));
            _updates = updates ?? throw new ArgumentNullException(nameof(updates));
            BulkOperations = bulkOperations ?? throw new ArgumentNullException(nameof(bulkOperations));
            SymbolDownloads = symbolDownloads ?? throw new ArgumentNullException(nameof(symbolDownloads));
            _applicationSettings = applicationSettings;
            Profiles = new ObservableCollection<ProfileSettings>(applicationSettings.GetProfiles());
            var selectedProfile = Profiles.First(profile => string.Equals(profile.Name,
                applicationSettings.GetSelectedProfile().Name, StringComparison.OrdinalIgnoreCase));
            _selectedProfile = ResolveStartupProfile(applicationSettings, selectedProfile);
            _appliedProfile = _selectedProfile;
            _searchAutocompleteCache = searchAutocompleteCache;
            _savedSearchPatternStore = savedSearchPatternStore;
            _themeService = themeService;
            _colorValidator = colorValidator;
            _timelinePlacementService = timelinePlacementService;
            _textZoomService = textZoomService;
            _threadGroupingService = threadGroupingService;
            _mergedFilesViewService = mergedFilesViewService;
            _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
            _timelinePlacementService.Changed += OnTimelinePlacementChanged;
            _threadGroupingService.Changed += OnThreadGroupingChanged;
            _mergedFilesViewService.Changed += OnMergedFilesViewChanged;
            Documents = new ObservableCollection<DocumentViewModel>();
            Documents.CollectionChanged += OnDocumentsChanged;
            MarkedLinesViewModel = markedLinesViewModelFactory(Documents);
            MergedViewModel = new MergedViewModel(Documents, _searchAutocompleteCache, _savedSearchPatternStore, _applicationSettings, _threadGroupingService, _timelinePlacementService, _colorValidator, _dispatcher, _dialogs, BulkOperations) { IsActive = _mergedFilesViewService.IsEnabled };
            _applicationSettings.ProfilesChanged += OnProfilesChanged;
            _applicationSettings.SaveFailed += OnSettingsSaveFailed;
            OpenFileCommand = new DelegateCommand(OpenFile);
            OnDocumentCloseCommand = DelegateCommand.Create((DocumentViewModel document) => document.CloseFile());
            DropCommand = new DelegateCommand(obj => OpenFiles((IEnumerable<string>)obj), o => o is IEnumerable<string>);
            OpenSettings = new DelegateCommand(OpenSettingsWindow);
            OpenSupportCommand = new DelegateCommand(OpenSupport);
            SetLightThemeCommand = new DelegateCommand(() => SetTheme(false));
            SetDarkThemeCommand = new DelegateCommand(() => SetTheme(true));
            ShowTimelineAtTopCommand = new DelegateCommand(() => _timelinePlacementService.SetPlacement(true, true));
            ShowTimelineAtBottomCommand = new DelegateCommand(() => _timelinePlacementService.SetPlacement(false, true));
            HideTimelineCommand = new DelegateCommand(() => _timelinePlacementService.SetPlacement(_timelinePlacementService.IsAtTop, false));
            ZoomInCommand = new DelegateCommand(() => _textZoomService.Increase());
            ZoomOutCommand = new DelegateCommand(() => _textZoomService.Decrease());
            ResetZoomCommand = new DelegateCommand(() => _textZoomService.Reset());
            ActivateSearchCommand = new DelegateCommand(() => ExecuteActiveSearchCommand(search => search.Activate, document => document.SearchViewModel.Activate));
            ClearSearchCommand = new DelegateCommand(() => ExecuteActiveSearchCommand(search => search.ClearSearchCommand, document => document.SearchViewModel.ClearSearchCommand));
            FindNextCommand = new DelegateCommand(() => ExecuteActiveSearchCommand(search => search.FindNextCommand, document => document.FindNextCommand));
            FindPreviousCommand = new DelegateCommand(() => ExecuteActiveSearchCommand(search => search.FindPreviousCommand, document => document.FindPreviousCommand));
            UpdateCommand = new DelegateCommand(ExecuteUpdate);
            _updateIndicatorService.Changed += OnUpdateIndicatorChanged;
            _updates.StatusChanged += OnUpdateStatusChanged;

            MarkedLinesViewModel.NavigationRequested += (document, index) =>
            {
                if (IsMergedViewActive && MergedViewModel.TryNavigateToDocumentLine(document, index))
                    return;

                CurrentDocument = document;
                document.NavigateTo(index);
            };
        }

        public DocumentViewModel? CurrentDocument
        {
            get => _currentDocument;
            set
            {
                if (_currentDocument == value) return;

                if (_currentDocument != null)
                    _currentDocument.IsCurrentDocument = false;

                _currentDocument = value;

                if (_currentDocument != null)
                    _currentDocument.IsCurrentDocument = true;

                InvokePropertyChanged();
            }
        }

        public ProfileSettings SelectedProfile
        {
            get => _selectedProfile;
            set
            {
                if (value == null || _refreshingProfiles || ReferenceEquals(_selectedProfile, value))
                    return;
                if (TryApplyProfile(value))
                {
                    _selectedProfile = value;
                    _applicationSettings.SetSelectedProfile(value.Name);
                }
                InvokePropertyChanged();
            }
        }

        // The message opens after the command that changed the setting has finished.
        private void OnSettingsSaveFailed(Exception error) => _dispatcher.Post(() =>
        {
            if (!_disposed)
                _dialogs.ShowWarning(Strings.Format("SaveSettingsFailed", error.Message), Strings.Get("Settings"));
        });

        private void OnProfilesChanged()
        {
            var dispatcher = _dispatcher;
            if (!dispatcher.CheckAccess())
            {
                _ = dispatcher.Post(OnProfilesChanged);
                return;
            }
            if (_disposed)
                return;
            var profiles = _applicationSettings.GetProfiles();
            var selected = profiles.First(profile => string.Equals(profile.Name,
                _applicationSettings.GetSelectedProfile().Name, StringComparison.OrdinalIgnoreCase));
            if (!TryApplyProfile(selected, notify: false))
                selected = profiles.FirstOrDefault(profile => string.Equals(profile.Name,
                    _appliedProfile.Name, StringComparison.OrdinalIgnoreCase)) ?? _appliedProfile;
            _refreshingProfiles = true;
            try
            {
                Profiles.Clear();
                foreach (var profile in profiles)
                    Profiles.Add(profile);
                _selectedProfile = selected;
                InvokePropertyChanged(nameof(SelectedProfile));
            }
            finally
            {
                _refreshingProfiles = false;
            }
        }

        private ProfileSettings ResolveStartupProfile(ApplicationSettings applicationSettings, ProfileSettings selected)
        {
            if (LogFormatValidation.GetInvalidProfileError(selected) == null)
                return selected;

            LogFormatValidation.GetValidFormats(selected);
            var fallback = Profiles.FirstOrDefault(profile =>
                string.Equals(profile.Name, ApplicationSettings.LegacyProfileName, StringComparison.OrdinalIgnoreCase) &&
                LogFormatValidation.GetInvalidProfileError(profile) == null) ?? applicationSettings.GetLegacyProfile();
            if (!Profiles.Contains(fallback))
                Profiles.Insert(0, fallback);
            return fallback;
        }

        private bool TryApplyProfile(ProfileSettings profile, bool notify = true)
        {
            if (_appliedProfile.HasSameConfiguration(profile))
            {
                _appliedProfile = profile;
                _lastFailedProfile = null;
                return true;
            }
            var documents = Documents.ToArray();
            var currentIndex = CurrentDocument == null ? -1 : Array.IndexOf(documents, CurrentDocument);
            var replacements = new List<(DocumentViewModel document, DocumentContainer container)>();
            Platform.Colors.ColorRuleSet colors;
            try
            {
                var logFormatError = LogFormatValidation.GetInvalidProfileError(profile);
                if (logFormatError != null)
                    throw new InvalidOperationException(logFormatError);
                colors = new Platform.Colors.ColorRuleSet(profile.ColorSettings ?? new Platform.Colors.Configuration.ColorSettings(), _colorValidator);
                if (_appliedProfile.HasSameLogFormats(profile))
                {
                    foreach (var document in documents)
                        document.SetColorSettings(colors);
                    MergedViewModel.SetColorSettings(colors);
                    _appliedProfile = profile;
                    _lastFailedProfile = null;
                    return true;
                }
                foreach (var document in documents)
                {
                    var replacement = CreateDocumentResources(document.DocumentId, profile);
                    replacements.Add(replacement);
                    foreach (var line in document.MarkedLines)
                        replacement.document.MarkedLines.Add(line);
                }
            }
            catch (Exception e)
            {
                foreach (var replacement in replacements)
                {
                    replacement.document.CloseFile();
                    replacement.container.Dispose();
                }
                if (_lastFailedProfile == null || !_lastFailedProfile.HasSameConfiguration(profile))
                {
                    _lastFailedProfile = profile;
                    Trace.TraceError($"Cannot apply profile '{profile.Name}': {e}");
                }
                if (notify)
                    _dialogs.ShowWarning(Strings.Format("ProfileChangeError", profile.Name, e.Message), Strings.Get("ProfileChangeFailed"));
                return false;
            }
            for (var i = 0; i < replacements.Count; i++)
            {
                var replacement = replacements[i];
                _containers.Add(replacement.document, replacement.container);
                Documents[i] = replacement.document;
            }
            CurrentDocument = currentIndex >= 0 ? replacements[currentIndex].document : null;
            MergedViewModel.SetColorSettings(colors);
            _appliedProfile = profile;
            _lastFailedProfile = null;
            return true;
        }

        public ICommand OpenSettings { get; }

        public ICommand OpenSupportCommand { get; }

        public ICommand SetLightThemeCommand { get; }

        public ICommand SetDarkThemeCommand { get; }

        public ICommand ShowTimelineAtTopCommand { get; }

        public ICommand ShowTimelineAtBottomCommand { get; }

        public ICommand HideTimelineCommand { get; }

        public ICommand ZoomInCommand { get; }

        public ICommand ZoomOutCommand { get; }

        public ICommand ResetZoomCommand { get; }

        public ICommand ActivateSearchCommand { get; }

        public ICommand ClearSearchCommand { get; }

        public ICommand FindNextCommand { get; }

        public ICommand FindPreviousCommand { get; }

        public ICommand UpdateCommand { get; }

        private void ExecuteActiveSearchCommand(Func<SearchViewModel, ICommand> mergedCommand,
            Func<DocumentViewModel, ICommand> documentCommand)
        {
            var command = IsMergedViewActive && IsMergedView
                ? mergedCommand(MergedViewModel.Search)
                : CurrentDocument is { } document ? documentCommand(document) : null;

            if (command?.CanExecute(null) == true)
                command.Execute(null);
        }

        public bool IsDarkTheme => _themeService.IsDark;

        public bool IsLightTheme => !IsDarkTheme;

        public string WindowTitle => $"LogGrokX {BuildInfo.Version}";

        public bool IsUpdateVisible => _updateIndicatorService.IsVisible && _updates.Status.State != UpdateState.None;

        private void OnUpdateIndicatorChanged() => InvokePropertyChanged(nameof(IsUpdateVisible));

        public bool IsUpdateAvailable => _updates.Status.State == UpdateState.Available;

        public bool IsUpdateDownloading => _updates.Status.State == UpdateState.Downloading;

        public bool IsUpdateReady => _updates.Status.State == UpdateState.Ready;

        public bool IsUpdateActionAvailable => IsUpdateAvailable || IsUpdateReady;

        public double UpdateProgress => _updates.Status.Progress;

        public string UpdateText
        {
            get
            {
                var status = _updates.Status;
                return status.State switch
                {
                    UpdateState.Available => Strings.Format("UpdateActionAvailable", status.Version ?? string.Empty),
                    UpdateState.Downloading => Strings.Format("UpdateActionDownloading", status.Progress),
                    UpdateState.Ready => Strings.Format("UpdateActionReady", status.Version ?? string.Empty),
                    _ => string.Empty
                };
            }
        }

        public string UpdateToolTip
        {
            get
            {
                var status = _updates.Status;
                return status.State switch
                {
                    UpdateState.Available => Strings.Format("UpdateAvailableHint", status.Version ?? string.Empty),
                    UpdateState.Ready => Strings.Format("UpdateRestartHint", status.Version ?? string.Empty),
                    UpdateState.Downloading => UpdateText,
                    _ => string.Empty
                };
            }
        }

        private void OnUpdateStatusChanged()
        {
            InvokePropertyChanged(nameof(IsUpdateVisible));
            InvokePropertyChanged(nameof(IsUpdateAvailable));
            InvokePropertyChanged(nameof(IsUpdateDownloading));
            InvokePropertyChanged(nameof(IsUpdateReady));
            InvokePropertyChanged(nameof(IsUpdateActionAvailable));
            InvokePropertyChanged(nameof(UpdateProgress));
            InvokePropertyChanged(nameof(UpdateText));
            InvokePropertyChanged(nameof(UpdateToolTip));
        }

        private async void ExecuteUpdate()
        {
            if (IsUpdateAvailable)
                await _updates.DownloadAvailableAsync();
            else if (IsUpdateReady)
                RestartUpdate();
        }

        private void RestartUpdate()
        {
            if (!_updates.RestartAndInstall(CaptureRestartDocuments()))
                _dialogs.ShowWarning(Strings.Get("UpdateRestartFailed"), Strings.Get("UpdateAvailable"));
        }

        public bool IsTimelineAtTop
        {
            get => _timelinePlacementService.IsAtTop;
            set => _timelinePlacementService.SetAtTop(value);
        }

        public bool IsTimelineVisible => _timelinePlacementService.IsVisible;

        public bool IsTimelineAtTopVisible => IsTimelineVisible && IsTimelineAtTop;

        public bool IsTimelineAtBottom => IsTimelineVisible && !IsTimelineAtTop;

        public bool IsTimelineHidden => !IsTimelineVisible;

        private void OnTimelinePlacementChanged()
        {
            InvokePropertyChanged(nameof(IsTimelineAtTop));
            InvokePropertyChanged(nameof(IsTimelineVisible));
            InvokePropertyChanged(nameof(IsTimelineAtTopVisible));
            InvokePropertyChanged(nameof(IsTimelineAtBottom));
            InvokePropertyChanged(nameof(IsTimelineHidden));
        }

        public bool IsGroupByThread
        {
            get => _threadGroupingService.IsEnabled;
            set => _threadGroupingService.SetEnabled(value);
        }

        private void OnThreadGroupingChanged()
        {
            InvokePropertyChanged(nameof(IsGroupByThread));
        }

        public bool IsMergedView
        {
            get => _mergedFilesViewService.IsEnabled;
            set => _mergedFilesViewService.SetEnabled(value);
        }

        public bool IsMergedViewActive { get; set; }

        private void OnMergedFilesViewChanged()
        {
            MergedViewModel.IsActive = _mergedFilesViewService.IsEnabled;
            InvokePropertyChanged(nameof(IsMergedView));
        }

        private void OpenSupport() => _dialogs.ShowSupport();

        private void OpenSettingsWindow() => _dialogs.ShowSettings();

        private void SetTheme(bool isDark)
        {
            if (IsDarkTheme == isDark)
                return;
            _themeService.Toggle();
            InvokePropertyChanged(nameof(IsDarkTheme));
            InvokePropertyChanged(nameof(IsLightTheme));
        }

        private void OpenFile()
        {
            foreach (var fileName in _dialogs.SelectLogFiles())
            {
                Trace.TraceInformation($"Open document {fileName}.");
                AddDocument(fileName);
            }

            ShowScratchPad?.Invoke(this, new EventArgs());
        }

        private void OpenFiles(IEnumerable<string> files)
        {
            foreach (var file in files)
            {
                AddDocument(file);
            }
        }

        private IEnumerable<UpdateRestartDocument> CaptureRestartDocuments() => Documents.Select(document =>
            document.CaptureRestartState() with { IsActive = ReferenceEquals(document, CurrentDocument) });

        public void RestoreDocuments(IEnumerable<UpdateRestartDocument> documents)
        {
            var states = documents.ToArray();
            foreach (var document in states)
                AddDocument(document.DocumentId, document);

            var activeState = states.LastOrDefault(document => document.IsActive);
            if (activeState == null)
                return;
            CurrentDocument = Documents.FirstOrDefault(document => string.Equals(
                document.DocumentId, activeState.DocumentId, StringComparison.OrdinalIgnoreCase)) ?? CurrentDocument;
        }

        public void AddDocument(string fileName) => AddDocument(fileName, null);

        private void AddDocument(string fileName, UpdateRestartDocument? restartState)
        {
            if (!File.Exists(fileName))
            {
                Trace.TraceError($"File {fileName} is not exists");
                return;
            }

            try
            {
                var fullPath = Path.GetFullPath(fileName);
                var alreadyOpen = Documents.FirstOrDefault(document =>
                    string.Equals(document.DocumentId, fullPath, StringComparison.OrdinalIgnoreCase));
                var document = alreadyOpen ?? CreateDocument(fullPath);
                if (restartState != null && alreadyOpen == null)
                    document.RestoreRestartState(restartState);
                CurrentDocument = document;
            }
            catch (Exception e) when (e is FormatException or ArgumentException)
            {
                Trace.TraceError($"Cannot open '{fileName}': {e.Message}");
                _dialogs.ShowWarning(e.Message, Strings.Get("LogFormats"));
            }
        }

        private DocumentViewModel CreateDocument(string fileName)
        {
            var (viewModel, container) = CreateDocumentResources(fileName, _appliedProfile);
            _containers.Add(viewModel, container);
            Documents.Add(viewModel);
            return viewModel;
        }

        private (DocumentViewModel document, DocumentContainer container) CreateDocumentResources(
            string fileName, ProfileSettings profile)
        {
            var container = _openDocument(fileName, profile);
            DocumentViewModel viewModel;
            try
            {
                viewModel = container.GetDocumentViewModel();
            }
            catch
            {
                container.Dispose();
                throw;
            }

            return (viewModel, container);
        }

        private void OnDocumentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                foreach (var (document, container) in _containers)
                {
                    document.CloseFile();
                    container.Dispose();
                }
                _containers.Clear();
                return;
            }

            if (e.OldItems == null)
                return;

            foreach (DocumentViewModel document in e.OldItems)
            {
                if (_containers.Remove(document, out var container))
                {
                    document.CloseFile();
                    container.Dispose();
                }
            }
        }

        public event EventHandler? ShowScratchPad;

        public object? GetContent(string contentId)
        {
            return contentId == Constants.MarkedLinesContentId ? MarkedLinesViewModel : null;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            _applicationSettings.ProfilesChanged -= OnProfilesChanged;
            _applicationSettings.SaveFailed -= OnSettingsSaveFailed;
            _updateIndicatorService.Changed -= OnUpdateIndicatorChanged;
            _updates.StatusChanged -= OnUpdateStatusChanged;
            _timelinePlacementService.Changed -= OnTimelinePlacementChanged;
            _threadGroupingService.Changed -= OnThreadGroupingChanged;
            _mergedFilesViewService.Changed -= OnMergedFilesViewChanged;
            Documents.CollectionChanged -= OnDocumentsChanged;
            MarkedLinesViewModel.Dispose();
            MergedViewModel.Dispose();
            foreach (var (document, container) in _containers)
            {
                document.CloseFile();
                container.Dispose();
            }
            _containers.Clear();
            Documents.Clear();
        }
    }
}
