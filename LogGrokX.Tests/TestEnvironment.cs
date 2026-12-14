#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using LogGrokX.Platform;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class TestEnvironment
{
    private static DirectoryInfo? _directory;
    private static ApplicationSettings? _defaultSettings;

    [AssemblyInitialize]
    public static void Initialize(TestContext _)
    {
        _directory = Directory.CreateTempSubdirectory("LogGrokX.Tests-");
        var location = new SettingsFileLocation(_directory.FullName, AppContext.BaseDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(location.UserFilePath)!);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "appsettings.defaults.yaml"), location.UserFilePath);
        _defaultSettings = ApplicationSettings.Instance(location, reloadOnChange: false);
    }

    [AssemblyCleanup]
    public static void Cleanup()
    {
        _defaultSettings?.Dispose();
        try
        {
            _directory?.Delete(recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Could not remove the test directory '{0}': {1}", _directory?.FullName, exception.Message);
        }
    }

    internal static string NewPath(string fileName) => Path.Combine(_directory!.FullName, $"{Guid.NewGuid():N}-{fileName}");
}
