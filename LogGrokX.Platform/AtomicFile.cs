namespace LogGrokX.Platform;

public static class AtomicFile
{
    public static void Write(string path, Action<Stream> write, bool overwrite)
    {
        path = Path.GetFullPath(path);
        var temporaryPath = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        var temporaryFileCreated = false;
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write))
            {
                temporaryFileCreated = true;
                write(stream);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, path, overwrite);
            temporaryFileCreated = false;
        }
        finally
        {
            if (temporaryFileCreated)
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Report the original write or replacement failure.
                }
            }
        }
    }
}
