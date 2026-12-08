namespace ZHIMulToolkit.Core.Maps;

[Flags]
public enum MapPatchTypes
{
    None = 0,
    Terrain = 1,
    Statics = 2,
    Both = Terrain | Statics
}

public sealed record MapOperationProgress(long Completed, long Total, string Message);

public sealed record MapOperationResult(
    int MapId,
    long ExaminedBlocks,
    long ChangedTerrainBlocks,
    long ChangedStaticBlocks,
    long EmptiedStaticBlocks,
    IReadOnlyList<string> OutputFiles,
    IReadOnlyList<string> Warnings,
    TimeSpan Duration);

public sealed record MapInspectionEntry(
    string PatchType,
    uint BlockIndex,
    int BlockX,
    int BlockY,
    int StaticRecordCount,
    bool IsEmpty)
{
    public int MapTileX => checked(BlockX * MapDimensions.TilesPerBlock);

    public int MapTileY => checked(BlockY * MapDimensions.TilesPerBlock);
}

public sealed record MapInspectionReport(
    int MapId,
    MapDimensions Dimensions,
    IReadOnlyList<MapInspectionEntry> Entries,
    IReadOnlyList<string> ValidationResults,
    IReadOnlyList<string> Files);

public sealed record MapVerificationResult(
    int MapId,
    long TerrainMismatches,
    long StaticMismatches,
    bool ComparedWithExpectedFiles,
    IReadOnlyList<uint> TerrainMismatchBlocks,
    IReadOnlyList<uint> StaticMismatchBlocks,
    IReadOnlyList<string> ValidationResults,
    IReadOnlyList<string> Warnings);

public enum DifRebaseMode
{
    Incremental,
    Consolidated
}

public sealed record MapPatchMetadata(
    int SchemaVersion,
    int MapId,
    string PatchType,
    int WidthTiles,
    int HeightTiles,
    string PatchKind,
    DateTimeOffset CreatedUtc,
    IReadOnlyDictionary<string, string> BaselineSha256,
    IReadOnlyDictionary<string, string> TargetSha256,
    IReadOnlyDictionary<string, string>? PatchSha256 = null);

public sealed record MapPatchRequest(
    string OriginalDirectory,
    string ModifiedDirectory,
    string DiffDirectory,
    int MapId,
    MapDimensions Dimensions,
    MapPatchTypes PatchTypes);
