using System;
using System.IO;
using System.Text.Json;

namespace HeiListen.Desktop;

internal sealed record Preferences
{
    public double Size { get; init; } = 26;
    public double Bottom { get; init; } = 72;
    public double Opacity { get; init; } = 72;
    public int DelayMs { get; init; } = 450;
    public string? Screen { get; init; }
    public string? Browser { get; init; }
    public bool UseWindow { get; init; }

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Heiting", "settings.json");

    public static Preferences Load()
    {
#if CHECK
        return new();
#else
        try { return JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return new(); }
#endif
    }

    public void Save()
    {
#if !CHECK
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
#endif
    }
}
