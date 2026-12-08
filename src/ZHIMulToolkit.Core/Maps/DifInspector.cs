using System.Globalization;
using System.Text;

namespace ZHIMulToolkit.Core.Maps;

public static class DifInspector
{
    public static MapInspectionReport Inspect(string diffDirectory, int mapId, MapDimensions dimensions,
        MapPatchTypes patchTypes = MapPatchTypes.Both, CancellationToken cancellationToken = default,
        IProgress<MapOperationProgress>? progress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(diffDirectory);
        ArgumentNullException.ThrowIfNull(dimensions);
        if (mapId < 0) throw new ArgumentOutOfRangeException(nameof(mapId));
        if (patchTypes == MapPatchTypes.None) throw new ArgumentException("Select terrain, statics, or both.", nameof(patchTypes));
        if (!Directory.Exists(diffDirectory)) throw new DirectoryNotFoundException($"DIF directory does not exist: {diffDirectory}");

        var entries = new List<MapInspectionEntry>();
        var validations = new List<string>();
        var files = new List<string>();
        var found = false;
        if (patchTypes.HasFlag(MapPatchTypes.Terrain))
        {
            var dataPath = DifFileSet.MapFile(diffDirectory, "mapdif", mapId);
            var lookupPath = DifFileSet.MapFile(diffDirectory, "mapdifl", mapId);
            if (File.Exists(dataPath) || File.Exists(lookupPath))
            {
                RequirePair(dataPath, lookupPath);
                using var reader = new TerrainDiffReader(dataPath, lookupPath, dimensions.BlockCount, cancellationToken);
                for (var index = 0; index < reader.Entries.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var item = reader.Entries[index];
                    var (x, y) = dimensions.GetBlockCoordinates(item.BaseBlockIndex);
                    entries.Add(new MapInspectionEntry("Terrain", item.BaseBlockIndex, x, y, 0, false));
                    if ((index & 0x3FF) == 0) progress?.Report(new MapOperationProgress(index, reader.Entries.Count, "Inspecting terrain DIF entries..."));
                }
                AddFile(dataPath);
                AddFile(lookupPath);
                validations.Add($"Terrain DIF is structurally valid ({reader.Entries.Count:N0} modified blocks).");
                found = true;
            }
        }

        if (patchTypes.HasFlag(MapPatchTypes.Statics))
        {
            var dataPath = DifFileSet.MapFile(diffDirectory, "stadif", mapId);
            var indexPath = DifFileSet.MapFile(diffDirectory, "stadifi", mapId);
            var lookupPath = DifFileSet.MapFile(diffDirectory, "stadifl", mapId);
            if (File.Exists(dataPath) || File.Exists(indexPath) || File.Exists(lookupPath))
            {
                RequireSet(dataPath, indexPath, lookupPath);
                using var reader = new StaticDiffReader(dataPath, indexPath, lookupPath, dimensions.BlockCount, cancellationToken);
                for (var index = 0; index < reader.Entries.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var item = reader.Entries[index];
                    var (x, y) = dimensions.GetBlockCoordinates(item.BaseBlockIndex);
                    var count = item.IsEmpty ? 0 : checked((int)(item.IndexEntry.Length / StaticsMapReader.StaticRecordSize));
                    entries.Add(new MapInspectionEntry("Statics", item.BaseBlockIndex, x, y, count, item.IsEmpty));
                    if ((index & 0x3FF) == 0) progress?.Report(new MapOperationProgress(index, reader.Entries.Count, "Inspecting static DIF entries..."));
                }
                AddFile(dataPath);
                AddFile(indexPath);
                AddFile(lookupPath);
                var emptyCount = reader.Entries.Count(entry => entry.IsEmpty);
                validations.Add($"Static DIF is structurally valid ({reader.Entries.Count:N0} modified blocks, {emptyCount:N0} emptied blocks).");
                found = true;
            }
        }

        if (!found) throw new FileNotFoundException($"No selected DIF patch files were found for map {mapId} in {diffDirectory}.");
        return new MapInspectionReport(mapId, dimensions, entries, validations, files);

        void AddFile(string path)
        {
            files.Add($"{Path.GetFileName(path)}: {new FileInfo(path).Length:N0} bytes");
        }
    }

    public static void ExportCsv(MapInspectionReport report, string path)
    {
        ArgumentNullException.ThrowIfNull(report);
        using var writer = new StreamWriter(path, false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.WriteLine("PatchType,BlockIndex,BlockX,BlockY,ApproxMapTileX,ApproxMapTileY,StaticRecordCount,Empty");
        foreach (var entry in report.Entries)
            writer.WriteLine(string.Join(',', Csv(entry.PatchType), entry.BlockIndex.ToString(CultureInfo.InvariantCulture),
                entry.BlockX.ToString(CultureInfo.InvariantCulture), entry.BlockY.ToString(CultureInfo.InvariantCulture),
                entry.MapTileX.ToString(CultureInfo.InvariantCulture), entry.MapTileY.ToString(CultureInfo.InvariantCulture),
                entry.StaticRecordCount.ToString(CultureInfo.InvariantCulture), entry.IsEmpty ? "true" : "false"));
    }

    public static void ExportText(MapInspectionReport report, string path)
    {
        ArgumentNullException.ThrowIfNull(report);
        using var writer = new StreamWriter(path, false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.WriteLine($"Map {report.MapId} — {report.Dimensions.WidthTiles} x {report.Dimensions.HeightTiles} tiles");
        foreach (var validation in report.ValidationResults) writer.WriteLine(validation);
        foreach (var file in report.Files) writer.WriteLine(file);
        writer.WriteLine("Type, Block, Coordinates, Static records, Empty");
        foreach (var entry in report.Entries)
            writer.WriteLine($"{entry.PatchType}, {entry.BlockIndex}, block {entry.BlockX},{entry.BlockY}, approx. tile {entry.MapTileX},{entry.MapTileY}, {entry.StaticRecordCount}, {entry.IsEmpty}");
    }

    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static void RequirePair(string first, string second)
    {
        if (!File.Exists(first) || !File.Exists(second))
            throw new FileNotFoundException($"Terrain DIF requires both {Path.GetFileName(first)} and {Path.GetFileName(second)}.");
    }

    private static void RequireSet(string data, string index, string lookup)
    {
        if (!File.Exists(data) || !File.Exists(index) || !File.Exists(lookup))
            throw new FileNotFoundException("Static DIF requires stadif, stadifi, and stadifl files for the selected map.");
    }
}
