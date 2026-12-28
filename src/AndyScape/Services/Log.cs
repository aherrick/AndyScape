namespace AndyScape.Services;

/// <summary>A small log file. A source that fails is skipped quietly, and this is where to see why.</summary>
public static class Log
{
    private const long MaxBytes = 1_000_000;
    private static readonly Lock Gate = new();
    private static string? _file;

    public static void Open(string folder)
    {
        Directory.CreateDirectory(folder);
        _file = Path.Combine(folder, "log.txt");
        if (File.Exists(_file) && new FileInfo(_file).Length > MaxBytes)
        {
            File.Delete(_file);
        }
    }

    public static void Write(string message)
    {
        if (_file is null)
        {
            return;
        }

        try
        {
            lock (Gate)
            {
                File.AppendAllText(_file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A log that can't be written must not stop the app.
        }
    }
}
