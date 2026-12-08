namespace ZHIMulToolkit.Core.Settings;

public sealed class ApplicationSettings
{
    public string OriginalDirectory { get; set; } = string.Empty;

    public string ModifiedDirectory { get; set; } = string.Empty;

    public string DiffDirectory { get; set; } = string.Empty;

    public string OutputDirectory { get; set; } = string.Empty;

    public int? SelectedMapId { get; set; }

    public Dictionary<int, SavedMapSize> MapSizes { get; set; } = [];

    public bool CheckForUpdatesAtStartup { get; set; } = true;
}

public sealed class SavedMapSize
{
    public int WidthTiles { get; set; }

    public int HeightTiles { get; set; }
}
