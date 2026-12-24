using System.Text.Json;

namespace Budget;

/// <summary>The few things remembered between launches that are not part of anyone's ledger.</summary>
public sealed class AppSettings
{
    private string? _path;

    public Guid? CurrentLedgerId { get; set; }
    /// <summary>Set once the setup guide has been finished or put away, so it only opens itself the first time.</summary>
    public bool SetupGuideDone { get; set; }
    /// <summary>How far the guide got, so it opens there again.</summary>
    public int SetupGuideStep { get; set; }
    /// <summary>Overview shows savings and stocks by account rather than over time.</summary>
    public bool HoldingsByAccount { get; set; }
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    public static AppSettings Load(string path)
    {
        AppSettings? settings = null;
        try
        {
            if (File.Exists(path)) settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // Losing a window position is not worth refusing to start for.
        }
        settings ??= new AppSettings();
        settings._path = path;
        return settings;
    }

    public void Save()
    {
        if (_path is null) return;
        try { File.WriteAllText(_path, JsonSerializer.Serialize(this)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* as above */ }
    }
}
