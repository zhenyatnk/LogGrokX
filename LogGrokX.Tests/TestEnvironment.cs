#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class TestEnvironment
{
    private static DirectoryInfo? _directory;

    [AssemblyInitialize]
    public static void Initialize(TestContext _) =>
        _directory = Directory.CreateTempSubdirectory("LogGrokX.Tests-");

    [AssemblyCleanup]
    public static void Cleanup()
    {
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
