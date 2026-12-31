using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using LogGrokX.Platform;
using LogGrokX.Platform.Colors.Configuration;
using LogGrokX.Controls.ListControls;
using LogGrokX.Controls.TextRender;
using LogGrokX.Data;
using LogGrokX.Diagnostics;
using LogGrokX.Settings;
using LogGrokX.Symbols;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;
using NetEscapades.Configuration.Yaml;

namespace LogGrokX
{
    public class ApplicationSettings : IDisposable
    {
        public const string LegacyProfileName = "Default";
        private static readonly Logger Logger = Logger.Get(nameof(ApplicationSettings));
        private readonly object _settingsLock = new();
        private readonly string? _fileName;
        private IDisposable? _reloadSubscription;
        private IDisposable? _configuration;
        private volatile bool _disposed;
        private bool _saveErrorReported;

        public static string SettingsFileName => SettingsFileLocation.ForCurrentUser(AppContext.BaseDirectory).UserFilePath;

        internal SettingsMonitor Monitor { get; } = new();

        public DebugSettings DebugSettings { get; set; } = new();

        public ColorSettings ColorSettings { get; private set; } = new();

        public ViewSettings ViewSettings { get; private set; } = new();

        public SymbolSettings SymbolSettings { get; private set; } = new();

        public LogFormat[] LogFormats { get; set; } =
            Array.Empty<LogFormat>();

        public ValueMappingList[] ValueMappings { get; set; } =
            Array.Empty<ValueMappingList>();

        public ProfileSettings[] Profiles { get; set; } = Array.Empty<ProfileSettings>();
        public string SelectedProfile { get; set; } = LegacyProfileName;
        public event Action? ProfilesChanged;

        // Raised once until the settings are saved again: zooming saves the font size on every step.
        public event Action<Exception>? SaveFailed;
        internal bool ReportSaveErrors { get; set; } = true;
        internal string FileName => _fileName ?? throw new InvalidOperationException("Settings have no backing file.");

        public IReadOnlyList<ProfileSettings> GetProfiles()
        {
            var configured = Profiles
                .Where(profile => !string.IsNullOrWhiteSpace(profile.Name))
                .GroupBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .Select(profile => new ProfileSettings
                {
                    Name = profile.Name,
                    InheritLegacySettings = profile.InheritLegacySettings,
                    ColorSettings = profile.ColorSettings ??
                        (profile.InheritLegacySettings == false ? new ColorSettings() : ColorSettings),
                    LogFormats = profile.LogFormats ??
                        (profile.InheritLegacySettings == false ? Array.Empty<LogFormat>() : LogFormats)
                }).ToArray();
            return configured.Length > 0 ? configured : [GetLegacyProfile()];
        }

        internal ProfileSettings GetLegacyProfile() => new()
        {
            Name = LegacyProfileName,
            ColorSettings = ColorSettings,
            LogFormats = LogFormats
        };

        public ProfileSettings GetSelectedProfile()
        {
            var profiles = GetProfiles();
            return profiles.FirstOrDefault(profile =>
                string.Equals(profile.Name, SelectedProfile, StringComparison.OrdinalIgnoreCase)) ?? profiles[0];
        }

        public void SetSelectedProfile(string name)
        {
            SelectedProfile = name;
            SaveValue("Settings", "SelectedProfile", SettingsYamlRenderer.FormatScalar(name));
        }

        internal void UpdateProfiles(ProfileSettings[] profiles, string selectedProfile)
        {
            Profiles = profiles;
            SelectedProfile = selectedProfile;
            ProfilesChanged?.Invoke();
        }

        private readonly Dictionary<string, ColumnSettings> _columnSettingsMap = new();
        private IUiTimer? _columnWidthSaveTimer;
        private Action? _saveColumnWidths;

        public ColumnSettings GetColumnSettings(string logFormat)
        {
            if (!_columnSettingsMap.TryGetValue(logFormat, out var columnSettings))
            {
                columnSettings = new ColumnSettings();
                columnSettings.ManualWidthsChanged += ScheduleColumnWidthSave;
                _columnSettingsMap[logFormat] = columnSettings;
            }

            return columnSettings;
        }

        internal void StartColumnWidthPersistence(string path, IUiDispatcher dispatcher)
        {
            LoadColumnWidths(path);
            _columnWidthSaveTimer = dispatcher.CreateTimer(TimeSpan.FromMilliseconds(350), Save, UiTimerPriority.Background);
            _saveColumnWidths = () =>
            {
                if (dispatcher.CheckAccess())
                    Save();
                else
                    _ = dispatcher.Post(Save);
            };

            void Save()
            {
                if (_disposed) return;
                _columnWidthSaveTimer?.Stop();
                SaveColumnWidths(path);
            }
        }

        private void ScheduleColumnWidthSave()
        {
            if (!ViewSettings.RememberColumnWidths || _columnWidthSaveTimer == null)
                return;

            _columnWidthSaveTimer.Stop();
            _columnWidthSaveTimer.Start();
        }

        internal void SetRememberColumnWidths(bool remember)
        {
            UpdateRememberColumnWidths(remember)?.Invoke();
        }

        private Action? UpdateRememberColumnWidths(bool remember)
        {
            if (ViewSettings.RememberColumnWidths == remember)
                return null;

            ViewSettings.RememberColumnWidths = remember;
            return _saveColumnWidths;
        }

        internal void LoadColumnWidths(string path)
        {
            if (!ViewSettings.RememberColumnWidths || !File.Exists(path))
                return;

            try
            {
                using var stream = File.OpenRead(path);
                var saved = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, double>?>>(stream);
                if (saved == null)
                    return;

                foreach (var (format, widths) in saved)
                {
                    if (widths == null)
                        continue;

                    var settings = GetColumnSettings(format);
                    foreach (var (column, width) in widths)
                        settings.SetManualWidth(column, width);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                Logger.Error("Cannot load column widths from '{0}': {1}", path, e);
            }
        }

        internal void SaveColumnWidths(string path)
        {
            try
            {
                var saved = _columnSettingsMap.Where(pair => pair.Value.ManualWidths.Count > 0)
                    .ToDictionary(pair => pair.Key, pair => pair.Value.ManualWidths);
                if (!ViewSettings.RememberColumnWidths || saved.Count == 0)
                {
                    File.Delete(path);
                    return;
                }

                AtomicFile.Write(path, stream => JsonSerializer.Serialize(stream, saved), overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Logger.Error("Cannot save column widths to '{0}': {1}", path, e);
            }
        }

        public void SetTimelineAtTop(bool isAtTop)
        {
            if (ViewSettings.TimelineAtTop == isAtTop)
                return;

            ViewSettings.TimelineAtTop = isAtTop;
            SaveViewSettingValue("TimelineAtTop", isAtTop ? "true" : "false");
        }

        public void SetTimelineVisible(bool isVisible) =>
            SetViewSetting(ViewSettings.TimelineVisible, isVisible,
                value => ViewSettings.TimelineVisible = value, nameof(ViewSettings.TimelineVisible));

        public void SetLogFontSize(double fontSize)
        {
            if (Math.Abs(ViewSettings.LogFontSize - fontSize) < 0.001)
                return;

            ViewSettings.LogFontSize = fontSize;
            SaveViewSettingValue("LogFontSize", fontSize.ToString(CultureInfo.InvariantCulture));
        }

        public void SetGroupByThread(bool groupByThread)
        {
            if (ViewSettings.GroupByThread == groupByThread)
                return;

            ViewSettings.GroupByThread = groupByThread;
            SaveViewSettingValue("GroupByThread", groupByThread ? "true" : "false");
        }

        public void SetShowThreadGroupSeparators(bool showThreadGroupSeparators)
        {
            if (ViewSettings.ShowThreadGroupSeparators == showThreadGroupSeparators)
                return;

            ViewSettings.ShowThreadGroupSeparators = showThreadGroupSeparators;
            SaveViewSettingValue("ShowThreadGroupSeparators", showThreadGroupSeparators ? "true" : "false");
        }

        public void SetShowUpdateIndicator(bool showUpdateIndicator) =>
            SetViewSetting(ViewSettings.ShowUpdateIndicator, showUpdateIndicator,
                value => ViewSettings.ShowUpdateIndicator = value, nameof(ViewSettings.ShowUpdateIndicator));

        public void SetUseMessageFoldingGutter(bool useMessageFoldingGutter)
        {
            SetViewSetting(ViewSettings.UseMessageFoldingGutter, useMessageFoldingGutter,
                value => ViewSettings.UseMessageFoldingGutter = value, nameof(ViewSettings.UseMessageFoldingGutter));
            Monitor.FoldingLayout.UseMessageGutter = ViewSettings.UseMessageFoldingGutter;
        }

        internal void ApplyDisplaySettings(ViewSettings view, SymbolSettings symbols, ValueMappingList[]? mappings)
        {
            Action? notify;
            lock (_settingsLock)
            {
                if (_disposed) return;
                notify = UpdateDisplaySettings(view, symbols, mappings);
            }
            notify?.Invoke();
        }

        private Action? UpdateDisplaySettings(ViewSettings view, SymbolSettings symbols, ValueMappingList[]? mappings)
        {
            ViewSettings.BigLine = view.BigLine;
            ViewSettings.BigLineSize = view.BigLineSize;
            ViewSettings.CollapseToLines = view.CollapseToLines;
            ViewSettings.DetectBinary = view.DetectBinary;
            ViewSettings.DetectPem = view.DetectPem;
            ViewSettings.DetectBase64 = view.DetectBase64;
            ViewSettings.DetectHex = view.DetectHex;
            SymbolSettings = symbols;
            if (mappings != null)
                ValueMappings = mappings;

            return Monitor.Update(BinaryDetectionOptions.FromSettings(view),
                mappings == null ? null : new ValueMapper(mappings), SymbolOptions.FromSettings(symbols),
                TextOptions.FromSettings(view));
        }

        private void SetViewSetting(bool current, bool value, Action<bool> set, string key)
        {
            if (current == value)
                return;

            set(value);
            SaveViewSettingValue(key, value ? "true" : "false");
        }

        private void SaveViewSettingValue(string key, string value) => SaveValue("ViewSettings", key, value);

        internal void SaveFile(YamlSettingsFile file)
        {
            file.Save();
            _saveErrorReported = false;
        }

        private void SaveValue(string section, string key, string value)
        {
            if (_fileName == null) return;
            try
            {
                var file = new YamlSettingsFile(_fileName);
                file.SetScalar(section, key, value);
                SaveFile(file);
            }
            catch (Exception e)
            {
                Logger.Error("Cannot save setting '{0}' to '{1}': {2}", key, _fileName, e);
                if (!ReportSaveErrors || _saveErrorReported)
                    return;
                _saveErrorReported = true;
                SaveFailed?.Invoke(e);
            }
        }

        internal static ApplicationSettings Load(SettingsFileLocation location, bool reloadOnChange = true)
        {
            InitializeSettingsFile(location);
            return LoadFromFile(location.UserFilePath, reloadOnChange);
        }

        internal static void ApplySetupUpdateMode(SettingsFileLocation location, ViewSettings.UpdateModeKind mode)
        {
            InitializeSettingsFile(location);
            var file = new YamlSettingsFile(location.UserFilePath);
            var value = mode.ToString().ToLowerInvariant();
            file.SetScalar("ViewSettings", nameof(ViewSettings.UpdateMode), value);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(file.Contents));
            var provider = new YamlConfigurationProvider(new YamlConfigurationSource());
            provider.Load(stream);
            if (!provider.TryGet("Settings:ViewSettings:UpdateMode", out var applied) || applied != value)
                throw new InvalidDataException("The update mode could not be applied to Settings.ViewSettings.");

            file.Save();
        }

        private static void InitializeSettingsFile(SettingsFileLocation location)
        {
            var legacyPath = location.Initialize();
            if (legacyPath != null)
                Diagnostics.Logger.Get(nameof(ApplicationSettings)).Info(
                    "Migrated settings from '{0}' to '{1}'. Edit the user file to change settings.",
                    legacyPath, location.UserFilePath);
        }

        internal static ApplicationSettings LoadFromFile(string fileName, bool reloadOnChange = false)
        {
            var source = new ProfileYamlConfigurationSource
            {
                Path = fileName,
                Optional = true,
                ReloadOnChange = reloadOnChange
            };
            var builder = new ConfigurationBuilder().Add(source);

            return LoadFromConfiguration(builder.Build(), fileName, () => source.LastLoadFailed);
        }

        internal static ApplicationSettings LoadFromConfiguration(IConfigurationRoot configuration, string fileName,
            Func<bool>? lastLoadFailed = null)
        {
            var settings = BindSettings(configuration, fileName);
            settings.Monitor.FoldingLayout.UseMessageGutter = settings.ViewSettings.UseMessageFoldingGutter;
            settings.ApplyDisplaySettings(settings.ViewSettings, settings.SymbolSettings, settings.ValueMappings);

            settings._configuration = configuration as IDisposable;
            settings._reloadSubscription = ChangeToken.OnChange(() => configuration.GetReloadToken(), () =>
            {
                if (lastLoadFailed?.Invoke() == true)
                    return;

                Action? notify;
                lock (settings._settingsLock)
                {
                    if (settings._disposed) return;
                    var next = BindSettings(configuration, fileName, settings.ViewSettings.BigLineSize,
                        settings.ViewSettings.CollapseToLines);
                    settings.ColorSettings = next.ColorSettings;
                    settings.LogFormats = next.LogFormats;
                    settings.Profiles = next.Profiles;
                    settings.SelectedProfile = next.SelectedProfile;
                    settings.ViewSettings.UseMessageFoldingGutter = next.ViewSettings.UseMessageFoldingGutter;
                    notify = settings.Monitor.FoldingLayout.UpdateMessageGutter(next.ViewSettings.UseMessageFoldingGutter);
                    notify += settings.UpdateRememberColumnWidths(next.ViewSettings.RememberColumnWidths);
                    notify += settings.UpdateDisplaySettings(next.ViewSettings, next.SymbolSettings, next.ValueMappings);
                    notify += settings.ProfilesChanged;
                }
                notify?.Invoke();
            });

            return settings;
        }

        /// <summary>
        /// Stops watching the settings file. Without this, every <see cref="LoadFromFile"/> with
        /// <c>reloadOnChange</c> keeps a file watcher alive for the life of the process.
        /// </summary>
        public void Dispose()
        {
            lock (_settingsLock)
            {
                if (_disposed) return;
                _disposed = true;
            }
            _reloadSubscription?.Dispose();
            _reloadSubscription = null;
            _columnWidthSaveTimer?.Dispose();
            _columnWidthSaveTimer = null;
            _saveColumnWidths = null;
            _configuration?.Dispose();
            _configuration = null;
            GC.SuppressFinalize(this);
        }

        private static ApplicationSettings BindSettings(IConfiguration configuration, string fileName,
            int? previousBigLineSize = null, int? previousCollapseToLines = null)
        {
            var settings = new ApplicationSettings(fileName);
            var section = configuration.GetSection("Settings");
            section.Bind(settings);
            if (settings.ViewSettings.BigLineSize <= 0)
                settings.ViewSettings.BigLineSize = previousBigLineSize ?? new ViewSettings().BigLineSize;
            if (settings.ViewSettings.CollapseToLines <= 0)
                settings.ViewSettings.CollapseToLines = previousCollapseToLines ?? new ViewSettings().CollapseToLines;
            settings.Profiles = section.GetSection(nameof(Profiles)).GetChildren().Select(profileSection =>
            {
                var profile = profileSection.Get<ProfileSettings>() ?? new ProfileSettings();
                var keys = profileSection.GetChildren().Select(child => child.Key).ToArray();
                if (profile.LogFormats == null && keys.Contains(nameof(ProfileSettings.LogFormats), StringComparer.OrdinalIgnoreCase))
                    profile.LogFormats = Array.Empty<LogFormat>();
                if (profile.ColorSettings == null && keys.Contains(nameof(ProfileSettings.ColorSettings), StringComparer.OrdinalIgnoreCase))
                    profile.ColorSettings = new ColorSettings();
                return profile;
            }).ToArray();
            return settings;
        }

        internal ApplicationSettings(string? fileName = null)
        {
            _fileName = fileName;
        }
    }
}
