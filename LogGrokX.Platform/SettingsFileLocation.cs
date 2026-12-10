namespace LogGrokX.Platform;

public sealed class SettingsFileLocation
{
    private const string SettingsFileName = "appsettings.yaml";
    private readonly string _legacyFilePath;
    private readonly string _defaultsFilePath;

    public SettingsFileLocation(string userConfigurationRoot, string applicationDirectory)
    {
        UserFilePath = Path.GetFullPath(Path.Combine(userConfigurationRoot, "LogGrokX", SettingsFileName));
        _legacyFilePath = Path.GetFullPath(Path.Combine(applicationDirectory, SettingsFileName));
        _defaultsFilePath = Path.GetFullPath(Path.Combine(applicationDirectory, "appsettings.defaults.yaml"));
    }

    public string UserFilePath { get; }

    public static SettingsFileLocation ForCurrentUser(string applicationDirectory)
    {
        var folder = OperatingSystem.IsWindows()
            ? Environment.SpecialFolder.LocalApplicationData
            : Environment.SpecialFolder.ApplicationData;
        var userConfigurationRoot = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrEmpty(userConfigurationRoot))
            throw new DirectoryNotFoundException($"Cannot locate the user configuration directory ({folder}).");

        return new SettingsFileLocation(userConfigurationRoot, applicationDirectory);
    }

    public string? Initialize()
    {
        if (File.Exists(UserFilePath))
            return null;

        Directory.CreateDirectory(Path.GetDirectoryName(UserFilePath)!);
        try
        {
            using var legacy = OpenIfPresent(_legacyFilePath);
            using var defaults = legacy == null ? OpenIfPresent(_defaultsFilePath) : null;
            var source = legacy ?? defaults;
            if (source != null)
                AtomicFile.Write(UserFilePath, source.CopyTo, overwrite: false);
            return legacy?.Name;
        }
        catch (IOException) when (File.Exists(UserFilePath))
        {
            // Another instance initialized the user file first.
            return null;
        }
    }

    private static FileStream? OpenIfPresent(string path)
    {
        try
        {
            return File.OpenRead(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }
}
