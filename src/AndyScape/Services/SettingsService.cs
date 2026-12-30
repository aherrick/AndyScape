using System.Text.Json;
using System.Text.Json.Serialization;
using AndyScape.Models;

namespace AndyScape.Services;

/// <summary>Everything AndyScape remembers, as small JSON files under one folder.</summary>
public sealed class SettingsService
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public SettingsService(string folder)
    {
        Folder = Directory.CreateDirectory(folder).FullName;
        Settings = Load<Settings>("settings.json");
        State = Load<RotationState>("state.json");
        History = Load<List<string>>("history.json");
        Shown = Load<List<ShownPhoto>>("shown.json");
    }

    public string Folder { get; }

    public Settings Settings { get; }

    public RotationState State { get; }

    /// <summary>IDs of photos already shown, oldest first.</summary>
    public List<string> History { get; }

    /// <summary>The last of them in full, the latest first. A change replaces the list, since several threads read it.</summary>
    public IReadOnlyList<ShownPhoto> Shown { get; set; }

    public void SaveSettings() => Save("settings.json", Settings);

    public void SaveState() => Save("state.json", State);

    public void SaveHistory() => Save("history.json", History);

    public void SaveShown() => Save("shown.json", Shown);

    private T Load<T>(string name)
        where T : new()
    {
        var path = Path.Combine(Folder, name);
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? new T() : new T();
        }
        catch (JsonException e)
        {
            // Start over, but keep the damaged file so nothing is lost for good.
            Log.Write($"{name} couldn't be read, so it was set aside: {e.Message}");
            File.Move(path, path + ".bad", overwrite: true);
            return new T();
        }
    }

    // Written beside the old file and swapped in, so a crash or power cut can't leave half a file.
    private void Save<T>(string name, T value)
    {
        var path = Path.Combine(Folder, name);
        for (var triesLeft = 4; ; triesLeft--)
        {
            try
            {
                File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, Json));
                File.Move(path + ".tmp", path, overwrite: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (triesLeft == 0)
                {
                    Log.Write($"{name} couldn't be saved: {e.Message}");
                    return;
                }

                // A virus scanner or backup program may have the old file open for a moment.
                Thread.Sleep(50);
            }
        }
    }
}
