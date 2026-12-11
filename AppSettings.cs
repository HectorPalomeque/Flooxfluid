using System.Text.Json;
namespace Flooxfluid;

internal sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;
    public string ColorMode { get; set; } = "Dynamic Album Art";
    public int ArtworkColorCount { get; set; } = 6;
    public int? TransitionColorCount { get; set; }
    public bool ShowProgressBar { get; set; } = true;
    public bool HideMousePointer { get; set; }
    public bool BlockMediaKeys { get; set; }
    public string MediaFilterMode { get; set; } = "Off";
    public string[] MediaFilterApps { get; set; } = [];
    public string PreferredMediaApp { get; set; } = "";
    public double TransitionSeconds { get; set; } = 5;
    public bool ShowNowPlaying { get; set; } = true;
    public string NowPlayingDisplay { get; set; } = "Primary";
    public string SelectedDisplay { get; set; } = "";
    public string WidgetSize { get; set; } = "Small";
    public double ChangeMinutes { get; set; } = 3;
    public bool RandomOrder { get; set; } = true;
    public string TransitionDisplayMode { get; set; } = "Simultaneous";
    public string[] EnabledPalettes { get; set; } = [.. PaletteIds];
    public string[] PaletteOrder { get; set; } = [.. PaletteIds];
    public bool DiagnosticLogging { get; set; }
    public Dictionary<string, double> Advanced { get; set; } = new();
    public static readonly string[] PaletteIds = ["original", "plasma", "poolside", "gumdrop", "silver", "freedom"];
    public static readonly string[] Modes = ["Original", "Plasma", "Poolside", "Gumdrop", "Silver", "Freedom", "Dynamic Album Art", "Transitions Palette"];
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    public void Normalize()
    {
        SchemaVersion = 1;
        if (!Modes.Contains(ColorMode)) ColorMode = "Dynamic Album Art";
        ArtworkColorCount = Math.Clamp(ArtworkColorCount, 6, 10);
        TransitionColorCount = Math.Clamp(TransitionColorCount ?? ArtworkColorCount, 6, 10);
        PreferredMediaApp = (PreferredMediaApp ?? "").Trim();
        if (PreferredMediaApp.Length > 512) PreferredMediaApp = "";
        if (MediaFilterMode is not ("Off" or "Block list" or "Allow list")) MediaFilterMode = "Off";
        MediaFilterApps = (MediaFilterApps ?? []).Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim()).Where(id => id.Length <= 512)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(128).ToArray();
        TransitionSeconds = Clamp(TransitionSeconds, 2, 10, 5);
        ChangeMinutes = Clamp(ChangeMinutes, .5, 60, 3);
        if (!new[] { "Primary", "Selected", "All" }.Contains(NowPlayingDisplay)) NowPlayingDisplay = "Primary";
        SelectedDisplay ??= "";
        if (!new[] { "Small", "Medium", "Large" }.Contains(WidgetSize)) WidgetSize = "Small";
        if (!new[] { "Simultaneous", "Alternate" }.Contains(TransitionDisplayMode)) TransitionDisplayMode = "Simultaneous";
        if (TransitionDisplayMode == "Alternate") RandomOrder = true;
        EnabledPalettes = (EnabledPalettes ?? []).Where(PaletteIds.Contains).Distinct().ToArray();
        if (EnabledPalettes.Length < 2) EnabledPalettes = ["original", "plasma"];
        PaletteOrder = (PaletteOrder ?? []).Concat(PaletteIds).Where(PaletteIds.Contains).Distinct().ToArray();
        Advanced ??= new();
        Advanced = AdvancedSetting.All.ToDictionary(s => s.Key, s => Clamp(Advanced.GetValueOrDefault(s.Key, s.Default), s.Min, s.Max, s.Default));
    }
    private static double Clamp(double v, double min, double max, double fallback) => double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;
    public AppSettings Clone() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, Json), Json)!;
    public bool ShowOnDisplay(string device, bool primary, IEnumerable<string> connected) => ShowNowPlaying &&
        (NowPlayingDisplay == "All" || (NowPlayingDisplay == "Selected" && connected.Contains(SelectedDisplay) ? device == SelectedDisplay : primary));
}

internal static class SettingsStore
{
    public static string DirectoryPath => Environment.GetEnvironmentVariable("FLOOXFLUID_DATA_DIR") is { Length: > 0 } custom ? Path.GetFullPath(custom) : File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.data"))
            ? Path.Combine(AppContext.BaseDirectory, "Data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Flooxfluid");
    public static string FilePath => Path.Combine(DirectoryPath, "settings.json");
    public static string? LoadWarning { get; private set; }
    public static AppSettings Load()
    {
        LoadWarning = null;
        try
        {
            var value = File.Exists(FilePath) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), AppSettings.Json) ?? throw new JsonException("Empty settings") : new();
            if (value.SchemaVersion > 1) throw new JsonException("Settings were created by a newer version");
            value.Normalize(); return value;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            LoadWarning = "Settings could not be loaded. Defaults are in use. The existing file is retained until you save. " + e.Message;
            var defaults = new AppSettings(); defaults.Normalize(); return defaults;
        }
    }
    public static void Save(AppSettings settings)
    {
        settings.Normalize(); Directory.CreateDirectory(DirectoryPath);
        string temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { JsonSerializer.Serialize(stream, settings, AppSettings.Json); stream.Flush(true); }
            if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".bak", true);
            File.Move(temporary, FilePath, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

internal sealed record AdvancedSetting(string Key, string Title, double Default, double Min, double Max, double Step, int Decimals)
{
    public static readonly AdvancedSetting[] All = [
        new("lineLength", "Line length", 450, 50, 1000, 1, 0), new("lineWidth", "Line width", 9, .5, 20, .1, 1),
        new("lineFadeOffset", "Line fade offset", .4, 0, 1, .01, 2), new("variance", "Variance", .55, 0, 1, .01, 2),
        new("gridSpacing", "Grid spacing", 15, 1, 40, 1, 0), new("viscosity", "Viscosity", 5, 0, 10, .1, 1),
        new("velocityDissipation", "Velocity dissipation", 0, 0, 1, .01, 2), new("diffusionIterations", "Diffusion iterations", 3, 1, 20, 1, 0),
        new("pressureIterations", "Pressure iterations", 19, 1, 40, 1, 0), new("noiseStrength", "Noise strength", .5, 0, 1, .01, 2),
        new("noise1Scale", "Channel 1 — scale", 2.8, .1, 50, .1, 1), new("noise1Strength", "Channel 1 — strength", 1, 0, 1, .01, 2), new("noise1Speed", "Channel 1 — speed", 37, 0, 100, 1, 0),
        new("noise2Scale", "Channel 2 — scale", 15, .1, 50, .1, 1), new("noise2Strength", "Channel 2 — strength", .7, 0, 1, .01, 2), new("noise2Speed", "Channel 2 — speed", 55, 0, 100, 1, 0),
        new("noise3Scale", "Channel 3 — scale", 30, .1, 50, .1, 1), new("noise3Strength", "Channel 3 — strength", .5, 0, 1, .01, 2), new("noise3Speed", "Channel 3 — speed", 62, 0, 100, 1, 0)
    ];
}
