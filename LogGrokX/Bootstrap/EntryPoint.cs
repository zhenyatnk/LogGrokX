using System;
using System.IO;
using System.Linq;
using System.Windows;
using LogGrokX.Diagnostics;
using LogGrokX.Localization;
using LogGrokX.Platform;

namespace LogGrokX.Bootstrap
{
    static class EntryPoint
    {
        private const string EnableWerOnly = "EnableWerOnly";
        private const string DisableWerOnly = "DisableWerOnly";
        private const string ApplySetupUpdateMode = "--apply-setup-update-mode";

        [STAThread]
        public static void Main(string[] args)
        {
            if (args.Any(a => string.Equals(a, "--version", StringComparison.OrdinalIgnoreCase)))
            {
                Console.WriteLine(BuildInfo.Version);
                return;
            }

            var command = args.FirstOrDefault();
            if (command == ApplySetupUpdateMode)
            {
                Environment.ExitCode = ApplyUpdateMode(args);
                return;
            }

            var dumpCommand = command == EnableWerOnly ? CrashDumpCommand.Enable
                : command == DisableWerOnly ? CrashDumpCommand.Disable : CrashDumpCommand.Configure;
            ApplicationSettings loadedSettings;
            try
            {
                loadedSettings = ApplicationSettings.Load(SettingsFileLocation.ForCurrentUser(AppContext.BaseDirectory));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Logger.Get(nameof(EntryPoint)).Error("Cannot initialize application settings: {0}", e);
                MessageBox.Show(Strings.Format("SaveSettingsFailed", e.Message), "LogGrokX",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                Environment.ExitCode = 1;
                return;
            }
            using var settings = loadedSettings;
            ICrashDumpService dumps = new WindowsCrashDumpService();
            dumps.Configure(settings.DebugSettings.EnableCrashDumps, settings.DebugSettings.MaxDumpsCount, dumpCommand);

            if (dumpCommand != CrashDumpCommand.Configure)
                return;

            var fullPaths = args.Select(arg => arg == UpdateCheckService.RestoreFilesArgument ? arg : Path.GetFullPath(arg)).ToArray();
            using var manager = new SingleInstanceManager();
            manager.Run(fullPaths, () => new App(settings));
        }

        private static int ApplyUpdateMode(string[] args)
        {
            if (args is not [_, "check" or "install"])
                return 2;

            var mode = args[1] == "install" ? ViewSettings.UpdateModeKind.Install : ViewSettings.UpdateModeKind.Check;
            try
            {
                ApplicationSettings.ApplySetupUpdateMode(SettingsFileLocation.ForCurrentUser(AppContext.BaseDirectory), mode);
                return 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or YamlDotNet.Core.YamlException)
            {
                Logger.Get(nameof(EntryPoint)).Error("Cannot apply the setup update preference: {0}", e);
                return 1;
            }
        }

    }
}
