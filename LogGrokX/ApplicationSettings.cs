using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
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
        private static ApplicationSettings? instance;
        private readonly object _settingsLock = new();
        private readonly string? _fileName;
        private IDisposable? _reloadSubscription;
        private IDisposable? _configuration;
        private volatile bool _disposed;

        public static string SettingsFileName => SettingsFileLocation.ForCurrentUser(AppContext.BaseDirectory).UserFilePath;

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
            if (_fileName == null) return;
            try
            {
                var file = new YamlSettingsFile(_fileName);
                file.SetScalar("Settings", "SelectedProfile", SettingsYamlRenderer.FormatScalar(name));
                file.Save();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Logger.Error("Cannot save selected profile to '{0}': {1}", _fileName, e);
            }
        }

        internal void UpdateProfiles(ProfileSettings[] profiles, string selectedProfile)
        {
            Profiles = profiles;
            SelectedProfile = selectedProfile;
            ProfilesChanged?.Invoke();
        }

        private readonly Dictionary<string, ColumnSettings> _columnSettingsMap = new();
        public ColumnSettings GetColumnSettings(string logFormat)
        {
            if (!_columnSettingsMap.TryGetValue(logFormat, out var columnSettings))
            {
                columnSettings = new ColumnSettings();
                _columnSettingsMap[logFormat] = columnSettings;
            }

            return columnSettings;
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
            FoldingLayoutOptions.Instance.UseMessageGutter = ViewSettings.UseMessageFoldingGutter;
        }

        public void SetBinaryDetection(bool detectBinary, bool detectPem, bool detectBase64, bool detectHex)
        {
            SetViewSetting(ViewSettings.DetectBinary, detectBinary, v => ViewSettings.DetectBinary = v, nameof(ViewSettings.DetectBinary));
            SetViewSetting(ViewSettings.DetectPem, detectPem, v => ViewSettings.DetectPem = v, nameof(ViewSettings.DetectPem));
            SetViewSetting(ViewSettings.DetectBase64, detectBase64, v => ViewSettings.DetectBase64 = v, nameof(ViewSettings.DetectBase64));
            SetViewSetting(ViewSettings.DetectHex, detectHex, v => ViewSettings.DetectHex = v, nameof(ViewSettings.DetectHex));
            BinaryDetectionOptions.Current = BinaryDetectionOptions.FromSettings(ViewSettings);
        }

        public void SetSymbolSettings(SymbolSettings symbolSettings)
        {
            SymbolSettings = symbolSettings;
            SymbolOptions.Current = SymbolOptions.FromSettings(symbolSettings);
        }

        public void SetValueMappings(ValueMappingList[] valueMappings)
        {
            ValueMappings = valueMappings;
            ValueMapper.Current = new ValueMapper(valueMappings);
        }

        private void SetViewSetting(bool current, bool value, Action<bool> set, string key)
        {
            if (current == value)
                return;

            set(value);
            SaveViewSettingValue(key, value ? "true" : "false");
        }

        private void SaveViewSettingValue(string key, string value)
        {
            if (_fileName == null) return;
            try
            {
                var file = new YamlSettingsFile(_fileName);
                file.SetScalar("ViewSettings", key, value);
                file.Save();
            }
            catch (Exception e)
            {
                Logger.Error("Cannot save view setting '{0}' to '{1}': {2}", key, _fileName, e);
            }
        }

        public static ApplicationSettings Instance() =>
            instance ?? Instance(SettingsFileLocation.ForCurrentUser(AppContext.BaseDirectory));

        internal static ApplicationSettings Instance(SettingsFileLocation location, bool reloadOnChange = true)
        {
            if (instance != null)
            {
                if (!string.Equals(instance.FileName, location.UserFilePath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Application settings are already initialized from '{instance.FileName}'.");
                return instance;
            }

            InitializeSettingsFile(location);
            return instance = LoadFromFile(location.UserFilePath, reloadOnChange);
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
            FoldingLayoutOptions.Instance.UseMessageGutter = settings.ViewSettings.UseMessageFoldingGutter;
            BinaryDetectionOptions.Current = BinaryDetectionOptions.FromSettings(settings.ViewSettings);
            ValueMapper.Current = new ValueMapper(settings.ValueMappings);
            SymbolOptions.Current = SymbolOptions.FromSettings(settings.SymbolSettings);

            settings._configuration = configuration as IDisposable;
            settings._reloadSubscription = ChangeToken.OnChange(() => configuration.GetReloadToken(), () =>
            {
                if (lastLoadFailed?.Invoke() != true)
                {
                    lock (settings._settingsLock)
                        Reload();
                }
            });

            return settings;

            void Reload()
            {
                if (settings._disposed)
                    return;

                var newSettings = BindSettings(configuration, fileName, settings.ViewSettings.BigLineSize);
                settings.ViewSettings.BigLineSize = newSettings.ViewSettings.BigLineSize;
                settings.ColorSettings = newSettings.ColorSettings;
                settings.LogFormats = newSettings.LogFormats;
                settings.ViewSettings.UseMessageFoldingGutter = newSettings.ViewSettings.UseMessageFoldingGutter;
                settings.ViewSettings.DetectBinary = newSettings.ViewSettings.DetectBinary;
                settings.ViewSettings.DetectPem = newSettings.ViewSettings.DetectPem;
                settings.ViewSettings.DetectBase64 = newSettings.ViewSettings.DetectBase64;
                settings.ViewSettings.DetectHex = newSettings.ViewSettings.DetectHex;
                FoldingLayoutOptions.Instance.UseMessageGutter = settings.ViewSettings.UseMessageFoldingGutter;
                BinaryDetectionOptions.Current = BinaryDetectionOptions.FromSettings(settings.ViewSettings);
                settings.SetValueMappings(newSettings.ValueMappings);
                settings.SetSymbolSettings(newSettings.SymbolSettings);
                settings.UpdateProfiles(newSettings.Profiles, newSettings.SelectedProfile);
            }
        }

        /// <summary>
        /// Stops watching the settings file. Without this, every <see cref="LoadFromFile"/> with
        /// <c>reloadOnChange</c> keeps a file watcher alive for the life of the process, and a later
        /// change or deletion of that file rewrites the global options from a stale instance.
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
            _configuration?.Dispose();
            _configuration = null;
            GC.SuppressFinalize(this);
        }

        private static ApplicationSettings BindSettings(IConfiguration configuration, string fileName, int? previousBigLineSize = null)
        {
            var settings = new ApplicationSettings(fileName);
            var section = configuration.GetSection("Settings");
            section.Bind(settings);
            if (settings.ViewSettings.BigLineSize <= 0)
                settings.ViewSettings.BigLineSize = previousBigLineSize ?? new ViewSettings().BigLineSize;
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
