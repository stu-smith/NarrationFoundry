using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using NarrationFoundry.Core;
using WhiteLightRising.Foundry;

namespace NarrationFoundry.App.Services;

/// <summary>Small per-user settings file (%APPDATA%\NarrationFoundry\settings.json).</summary>
public sealed class AppSettings
{
    /// <summary>Projects opened or saved lately, newest first. Change it with <see cref="RecentProjects"/>.</summary>
    public List<string> RecentFiles { get; set; } = [];

    /// <summary>The only recent project, as earlier versions kept it. Read once, to start the list.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastProject { get; set; }

    public bool AutoRender { get; set; } = true;
    public bool SnapToWords { get; set; } = true;
    public WindowBounds? Window { get; set; }

    /// <summary>Height of the pitch and timing view, set by the splitter above it.</summary>
    public double? PitchViewHeight { get; set; }

    /// <summary>Widths of the left (project and samples) and right (properties) columns, set by their splitters.</summary>
    public double? LeftPaneWidth { get; set; }
    public double? RightPaneWidth { get; set; }

    /// <summary>Height of the samples list below the project settings, set by the splitter above it.</summary>
    public double? SamplesListHeight { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<ThemeChoice>))]
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;

    /// <summary>The folder holding the settings file.</summary>
    public static string FolderPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NarrationFoundry");

    private static string FilePath => Path.Combine(FolderPath, "settings.json");

    /// <summary>The settings file under the app's earlier name (TTS Studio), read until the first save.</summary>
    private static string LegacyFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TtsStudio", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            string path = File.Exists(FilePath) ? FilePath : LegacyFilePath;
            var settings = File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new() : new();
            settings.RecentFiles = RecentProjects.Restore(settings.RecentFiles, settings.LastProject);
            settings.LastProject = null;
            return settings;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
