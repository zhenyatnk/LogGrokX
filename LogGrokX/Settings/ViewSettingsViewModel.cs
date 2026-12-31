using LogGrokX.Platform;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LogGrokX.Localization;
using LogGrokX.Theming;

namespace LogGrokX.Settings
{
    public sealed class ViewSettingsViewModel : ViewModelBase
    {
        private string _language;
        private ViewSettings.ViewBigLine _bigLine;
        private AccentColorKind _accentColor;
        private string _bigLineSizeText;
        private string _collapseToLinesText;
        private bool _timelineAtTop;
        private bool _timelineVisible;
        private double _logFontSize;
        private bool _rememberColumnWidths;
        private bool _groupByThread;
        private bool _showThreadGroupSeparators;
        private bool _useMessageFoldingGutter;
        private bool _mergedFilesView;
        private bool _detectBinary;
        private bool _detectPem;
        private bool _detectBase64;
        private bool _detectHex;
        private ViewSettings.UpdateModeKind _updateMode;
        private bool _showUpdateIndicator;

        public ViewSettingsViewModel(ViewSettings settings)
        {
            _language = LocalizationService.NormalizeLanguage(settings.Language);
            _bigLine = settings.BigLine;
            _accentColor = AccentColorPalette.Normalize(settings.AccentColor);
            _bigLineSizeText = settings.BigLineSize.ToString(CultureInfo.InvariantCulture);
            _collapseToLinesText = settings.CollapseToLines.ToString(CultureInfo.InvariantCulture);
            _timelineAtTop = settings.TimelineAtTop;
            _timelineVisible = settings.TimelineVisible;
            _logFontSize = settings.LogFontSize;
            _rememberColumnWidths = settings.RememberColumnWidths;
            _groupByThread = settings.GroupByThread;
            _showThreadGroupSeparators = settings.ShowThreadGroupSeparators;
            _useMessageFoldingGutter = settings.UseMessageFoldingGutter;
            _detectBinary = settings.DetectBinary;
            _detectPem = settings.DetectPem;
            _detectBase64 = settings.DetectBase64;
            _detectHex = settings.DetectHex;
            _updateMode = settings.UpdateMode;
            _showUpdateIndicator = settings.ShowUpdateIndicator;
        }

        public IReadOnlyList<LanguageOption> LanguageOptions => LocalizationService.Languages;

        public string Language
        {
            get => _language;
            set
            {
                var language = LocalizationService.NormalizeLanguage(value);
                if (_language == language)
                    return;
                _language = language;
                InvokePropertyChanged();
            }
        }

        public IReadOnlyList<AccentColorOption> AccentColorOptions { get; } = AccentColorPalette.All
            .Select(option => new AccentColorOption(option.Value, Strings.Get(option.TitleResource),
                option.Color))
            .ToArray();

        public AccentColorKind AccentColor
        {
            get => _accentColor;
            set
            {
                value = AccentColorPalette.Normalize(value);
                if (_accentColor == value)
                    return;
                _accentColor = value;
                InvokePropertyChanged();
            }
        }

        public IReadOnlyList<BigLineOption> BigLineOptions { get; } =
            new[]
            {
                new BigLineOption(ViewSettings.ViewBigLine.Prune, Strings.Get("BigLinePrune")),
                new BigLineOption(ViewSettings.ViewBigLine.Break, Strings.Get("BigLineBreak"))
            };

        public ViewSettings.ViewBigLine BigLine
        {
            get => _bigLine;
            set
            {
                if (_bigLine == value)
                    return;
                _bigLine = value;
                InvokePropertyChanged();
            }
        }

        public string BigLineSizeText
        {
            get => _bigLineSizeText;
            set
            {
                if (_bigLineSizeText == value)
                    return;
                _bigLineSizeText = value;
                InvokePropertyChanged();
            }
        }

        public string CollapseToLinesText
        {
            get => _collapseToLinesText;
            set
            {
                if (_collapseToLinesText == value)
                    return;
                _collapseToLinesText = value;
                InvokePropertyChanged();
            }
        }

        public bool TimelineAtTop
        {
            get => _timelineAtTop;
            set
            {
                if (_timelineAtTop == value)
                    return;
                _timelineAtTop = value;
                InvokePropertyChanged();
            }
        }

        public bool TimelineVisible
        {
            get => _timelineVisible;
            set
            {
                if (_timelineVisible == value)
                    return;
                _timelineVisible = value;
                InvokePropertyChanged();
            }
        }

        public double LogFontSize
        {
            get => _logFontSize;
            set
            {
                if (Math.Abs(_logFontSize - value) < 0.001)
                    return;
                _logFontSize = value;
                InvokePropertyChanged();
                InvokePropertyChanged(nameof(LogFontSizeText));
            }
        }

        public string LogFontSizeText => _logFontSize.ToString("0.#", CultureInfo.InvariantCulture);

        public bool RememberColumnWidths
        {
            get => _rememberColumnWidths;
            set
            {
                if (_rememberColumnWidths == value)
                    return;
                _rememberColumnWidths = value;
                InvokePropertyChanged();
            }
        }

        public bool GroupByThread
        {
            get => _groupByThread;
            set
            {
                if (_groupByThread == value)
                    return;
                _groupByThread = value;
                InvokePropertyChanged();
            }
        }

        public bool ShowThreadGroupSeparators
        {
            get => _showThreadGroupSeparators;
            set
            {
                if (_showThreadGroupSeparators == value)
                    return;
                _showThreadGroupSeparators = value;
                InvokePropertyChanged();
            }
        }

        public bool UseMessageFoldingGutter
        {
            get => _useMessageFoldingGutter;
            set
            {
                if (_useMessageFoldingGutter == value)
                    return;
                _useMessageFoldingGutter = value;
                InvokePropertyChanged();
            }
        }

        public bool MergedFilesView
        {
            get => _mergedFilesView;
            set
            {
                if (_mergedFilesView == value)
                    return;
                _mergedFilesView = value;
                InvokePropertyChanged();
            }
        }

        public bool DetectBinary
        {
            get => _detectBinary;
            set
            {
                if (_detectBinary == value)
                    return;
                _detectBinary = value;
                InvokePropertyChanged();
            }
        }

        public bool DetectPem
        {
            get => _detectPem;
            set
            {
                if (_detectPem == value)
                    return;
                _detectPem = value;
                InvokePropertyChanged();
            }
        }

        public bool DetectBase64
        {
            get => _detectBase64;
            set
            {
                if (_detectBase64 == value)
                    return;
                _detectBase64 = value;
                InvokePropertyChanged();
            }
        }

        public bool DetectHex
        {
            get => _detectHex;
            set
            {
                if (_detectHex == value)
                    return;
                _detectHex = value;
                InvokePropertyChanged();
            }
        }

        public bool ShowUpdateIndicator
        {
            get => _showUpdateIndicator;
            set
            {
                if (_showUpdateIndicator == value)
                    return;
                _showUpdateIndicator = value;
                InvokePropertyChanged();
            }
        }

        public IReadOnlyList<UpdateModeOption> UpdateModeOptions { get; } =
            new[]
            {
                new UpdateModeOption(ViewSettings.UpdateModeKind.Disabled, Strings.Get("UpdatesDisabled")),
                new UpdateModeOption(ViewSettings.UpdateModeKind.Check, Strings.Get("CheckForUpdates")),
                new UpdateModeOption(ViewSettings.UpdateModeKind.Install, Strings.Get("InstallUpdatesAutomatically"))
            };

        public ViewSettings.UpdateModeKind UpdateMode
        {
            get => _updateMode;
            set
            {
                if (_updateMode == value)
                    return;
                _updateMode = value;
                InvokePropertyChanged();
            }
        }
    }

    public sealed record AccentColorOption(AccentColorKind Value, string Title, string Color);
    public sealed record UpdateModeOption(ViewSettings.UpdateModeKind Value, string Title);
    public sealed record BigLineOption(ViewSettings.ViewBigLine Value, string Title);
}
