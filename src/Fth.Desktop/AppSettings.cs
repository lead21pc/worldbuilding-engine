using System.Text.Json;

namespace Fth.Desktop;

internal sealed class AppSettings
{
    private static readonly JsonSerializerOptions options = new() { WriteIndented = true };

    public string? CorpusPath { get; set; }

    public string Model { get; set; } = Workspace.Models[0];

    // The user agrees once per provider before any lore is sent to it.
    public List<string> ApprovedProviders { get; set; } = [];

    // A listed corpus must already have a store. A missing store is then reported instead of silently recreated.
    public List<string> OpenedCorpora { get; set; } = [];

    // The home directory is used because packaged hosts can redirect writes to the application data directories.
    internal static string DirectoryPath => Path.GetFullPath(Environment.GetEnvironmentVariable("FTH_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".feather-core"));

    internal static string ControlsPath => Path.Combine(DirectoryPath, "controls");

    private static string FilePath => Path.Combine(DirectoryPath, "settings.json");

    internal static AppSettings Load() => File.Exists(FilePath)
        ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new() : new();

    internal void Save()
    {
        Directory.CreateDirectory(DirectoryPath);
        var temporaryPath = FilePath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(this, options));
        File.Move(temporaryPath, FilePath, true);
    }
}
