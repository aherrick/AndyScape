namespace AndyScape.Services;

/// <summary>A small log file. A source that fails is skipped quietly, and this is where to see why.</summary>
public static class Log
{
    private const long MaxBytes = 1_000_000;
    private static readonly Lock Gate = new();

    public static string? FilePath { get; private set; }

    public static void Open(string folder)
    {
        Directory.CreateDirectory(folder);
        FilePath = Path.Combine(folder, "log.txt");
        if (File.Exists(FilePath) && new FileInfo(FilePath).Length > MaxBytes)
        {
            File.Delete(FilePath);
        }
    }

    public static void Write(string message)
    {
        if (FilePath is null)
        {
            return;
        }

        try
        {
            lock (Gate)
            {
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A log that can't be written must not stop the app.
        }
    }
}
