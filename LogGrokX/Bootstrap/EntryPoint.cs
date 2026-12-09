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

        [STAThread]
        public static void Main(string[] args)
        {
            if (args.Any(a => string.Equals(a, "--version", StringComparison.OrdinalIgnoreCase)))
            {
                Console.WriteLine(BuildInfo.Version);
                return;
            }

            var command = args.FirstOrDefault();

            var dumpCommand = command == EnableWerOnly ? CrashDumpCommand.Enable
                : command == DisableWerOnly ? CrashDumpCommand.Disable : CrashDumpCommand.Configure;
            DebugSettings settings;
            try
            {
                settings = ApplicationSettings.Instance().DebugSettings;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Logger.Get(nameof(EntryPoint)).Error("Cannot initialize application settings: {0}", e);
                MessageBox.Show(Strings.Format("SaveSettingsFailed", e.Message), "LogGrokX",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                Environment.ExitCode = 1;
                return;
            }
            ICrashDumpService dumps = new WindowsCrashDumpService();
            dumps.Configure(settings.EnableCrashDumps, settings.MaxDumpsCount, dumpCommand);

            if (dumpCommand != CrashDumpCommand.Configure)
                return;

            var fullPaths = args.Select(arg => arg == UpdateCheckService.RestoreFilesArgument ? arg : Path.GetFullPath(arg)).ToArray();
            var manager = new SingleInstanceManager();
            manager.Run(fullPaths);
        }

    }
}
