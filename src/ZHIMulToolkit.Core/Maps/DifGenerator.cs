using System.Buffers.Binary;
using System.Diagnostics;

namespace ZHIMulToolkit.Core.Maps;

public static class DifGenerator
{
    public static MapOperationResult Generate(
        MapPatchRequest request,
        string patchKind = "generated",
        bool overwriteExisting = false,
        IProgress<MapOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);
        var timer = Stopwatch.StartNew();
        var outputFiles = new List<string>();
        var warnings = new List<string>();
        var terrainChanged = 0L;
        var staticChanged = 0L;
        var emptied = 0L;
        var total = request.Dimensions.BlockCount * CountKinds(request.PatchTypes);
        long completed = 0;
        var staging = DifFileSet.CreateStagingDirectory(request.DiffDirectory);

        try
        {
            if (request.PatchTypes.HasFlag(MapPatchTypes.Terrain))
            {
                var files = GenerateTerrain(request, staging, progress, cancellationToken, ref completed, total);
                outputFiles.AddRange(files);
                terrainChanged = files.Count > 0 ? new FileInfo(Path.Combine(staging, $"mapdif{request.MapId}.mul")).Length / TerrainMapReader.BlockSize : 0;
            }
            if (request.PatchTypes.HasFlag(MapPatchTypes.Statics))
            {
                var result = GenerateStatics(request, staging, warnings, progress, cancellationToken, ref completed, total);
                outputFiles.AddRange(result.Files);
                staticChanged = result.Changed;
                emptied = result.Emptied;
            }

                WriteMetadata(request, staging, patchKind, cancellationToken);
            if (request.PatchTypes.HasFlag(MapPatchTypes.Terrain))
                outputFiles.Add(DifFileSet.MetadataStagingName(request.MapId, "terrain"));
            if (request.PatchTypes.HasFlag(MapPatchTypes.Statics))
                outputFiles.Add(DifFileSet.MetadataStagingName(request.MapId, "statics"));
            ValidateStagedPatches(request, staging, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            DifFileSet.Install(staging, request.DiffDirectory, outputFiles, overwriteExisting);
            timer.Stop();
            progress?.Report(new MapOperationProgress(total, total, "DIF generation completed."));
            return new MapOperationResult(request.MapId, request.Dimensions.BlockCount, terrainChanged, staticChanged, emptied,
                outputFiles.Select(name => Path.Combine(request.DiffDirectory, name)).ToArray(), warnings, timer.Elapsed);
        }
        finally
        {
            DifFileSet.DeleteStagingDirectory(staging);
        }
    }

    private static IReadOnlyList<string> GenerateTerrain(MapPatchRequest request, string staging,
        IProgress<MapOperationProgress>? progress, CancellationToken cancellationToken, ref long completed, long total)
    {
        var originalPath = DifFileSet.MapFile(request.OriginalDirectory, "map", request.MapId);
        var modifiedPath = DifFileSet.MapFile(request.ModifiedDirectory, "map", request.MapId);
        ValidateTerrainLength(originalPath, request.Dimensions);
        ValidateTerrainLength(modifiedPath, request.Dimensions);
        var dataName = $"mapdif{request.MapId}.mul";
        var lookupName = $"mapdifl{request.MapId}.mul";
        var dataPath = Path.Combine(staging, dataName);
        var lookupPath = Path.Combine(staging, lookupName);
        using var original = OpenRead(originalPath);
        using var modified = OpenRead(modifiedPath);
        using var data = CreateWrite(dataPath);
        using var lookup = CreateWrite(lookupPath);
        var left = new byte[TerrainMapReader.BlockSize];
        var right = new byte[TerrainMapReader.BlockSize];
        Span<byte> blockBytes = stackalloc byte[sizeof(uint)];
        for (long block = 0; block < request.Dimensions.BlockCount; block++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadBlock(original, left);
            ReadBlock(modified, right);
            if (!left.AsSpan().SequenceEqual(right))
            {
                BinaryPrimitives.WriteUInt32LittleEndian(blockBytes, checked((uint)block));
                lookup.Write(blockBytes);
                data.Write(right);
            }
            completed++;
            if ((completed & 0x3FF) == 0) progress?.Report(new MapOperationProgress(completed, total, $"Comparing terrain block {block + 1:N0} of {request.Dimensions.BlockCount:N0}..."));
        }
        data.Flush();
        lookup.Flush();
        return [dataName, lookupName];
    }

    private static (IReadOnlyList<string> Files, long Changed, long Emptied) GenerateStatics(MapPatchRequest request, string staging,
        List<string> warnings, IProgress<MapOperationProgress>? progress, CancellationToken cancellationToken, ref long completed, long total)
    {
        var originalIndex = DifFileSet.MapFile(request.OriginalDirectory, "staidx", request.MapId);
        var originalData = DifFileSet.MapFile(request.OriginalDirectory, "statics", request.MapId);
        var modifiedIndex = DifFileSet.MapFile(request.ModifiedDirectory, "staidx", request.MapId);
        var modifiedData = DifFileSet.MapFile(request.ModifiedDirectory, "statics", request.MapId);
        using var original = new StaticsMapReader(originalIndex, originalData, request.Dimensions, cancellationToken);
        using var modified = new StaticsMapReader(modifiedIndex, modifiedData, request.Dimensions, cancellationToken);
        if (!original.IndexHasCompleteCoverage) warnings.Add("The original static index is shorter than the selected map dimensions; missing trailing blocks were treated as empty.");
        if (!modified.IndexHasCompleteCoverage) warnings.Add("The modified static index is shorter than the selected map dimensions; missing trailing blocks were treated as empty.");

        var dataName = $"stadif{request.MapId}.mul";
        var indexName = $"stadifi{request.MapId}.mul";
        var lookupName = $"stadifl{request.MapId}.mul";
        var dataPath = Path.Combine(staging, dataName);
        var indexPath = Path.Combine(staging, indexName);
        var lookupPath = Path.Combine(staging, lookupName);
        long changed = 0;
        long emptied = 0;
        using var data = CreateWrite(dataPath);
        using var index = CreateWrite(indexPath);
        using var lookup = CreateWrite(lookupPath);
        Span<byte> blockBytes = stackalloc byte[sizeof(uint)];
        for (long block = 0; block < request.Dimensions.BlockCount; block++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var oldBlock = original.ReadBlock(block);
            var newBlock = modified.ReadBlock(block);
            if (!StaticBlockComparison.ContentEquals(oldBlock, newBlock))
            {
                BinaryPrimitives.WriteUInt32LittleEndian(blockBytes, checked((uint)block));
                lookup.Write(blockBytes);
                WriteDiffIndex(index, data, newBlock, modified.ReadIndexEntry(block).Extra);
                data.Write(newBlock);
                changed++;
                if (newBlock.Length == 0) emptied++;
            }
            completed++;
            if ((completed & 0x3FF) == 0) progress?.Report(new MapOperationProgress(completed, total, $"Comparing static block {block + 1:N0} of {request.Dimensions.BlockCount:N0}..."));
        }
        data.Flush();
        index.Flush();
        lookup.Flush();
        return ([dataName, indexName, lookupName], changed, emptied);
    }

    private static void WriteDiffIndex(Stream index, Stream data, byte[] block, uint extra)
    {
        Span<byte> record = stackalloc byte[StaticsMapReader.IndexRecordSize];
        if (block.Length == 0)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(record, uint.MaxValue);
            BinaryPrimitives.WriteUInt32LittleEndian(record[4..], uint.MaxValue);
            BinaryPrimitives.WriteUInt32LittleEndian(record[8..], uint.MaxValue);
        }
        else
        {
            if (data.Position > uint.MaxValue)
                throw new InvalidDataException("Static DIF data exceeds the 32-bit index address limit.");
            BinaryPrimitives.WriteUInt32LittleEndian(record, checked((uint)data.Position));
            BinaryPrimitives.WriteUInt32LittleEndian(record[4..], checked((uint)block.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(record[8..], extra == uint.MaxValue ? 0u : extra);
        }
        index.Write(record);
    }

    private static void WriteMetadata(MapPatchRequest request, string staging, string patchKind, CancellationToken cancellationToken)
    {
        if (request.PatchTypes.HasFlag(MapPatchTypes.Terrain))
            WriteOne("terrain", new[] { ("map", "map" + request.MapId + ".mul") }, cancellationToken);
        if (request.PatchTypes.HasFlag(MapPatchTypes.Statics))
            WriteOne("statics", new[] { ("staidx", "staidx" + request.MapId + ".mul"), ("statics", "statics" + request.MapId + ".mul") }, cancellationToken);

        void WriteOne(string type, (string Key, string Name)[] sourceFiles, CancellationToken token)
        {
            var baseline = sourceFiles.ToDictionary(pair => pair.Key,
                pair => DifFileSet.ComputeSha256(Path.Combine(request.OriginalDirectory, pair.Name), token), StringComparer.OrdinalIgnoreCase);
            var target = sourceFiles.ToDictionary(pair => pair.Key,
                pair => DifFileSet.ComputeSha256(Path.Combine(request.ModifiedDirectory, pair.Name), token), StringComparer.OrdinalIgnoreCase);
            var patchFiles = type == "terrain"
                ? new[] { ("data", $"mapdif{request.MapId}.mul"), ("lookup", $"mapdifl{request.MapId}.mul") }
                : new[] { ("data", $"stadif{request.MapId}.mul"), ("index", $"stadifi{request.MapId}.mul"), ("lookup", $"stadifl{request.MapId}.mul") };
            var patchHashes = patchFiles.ToDictionary(pair => pair.Item1,
                pair => DifFileSet.ComputeSha256(Path.Combine(staging, pair.Item2), token), StringComparer.OrdinalIgnoreCase);
            var metadata = new MapPatchMetadata(1, request.MapId, type, request.Dimensions.WidthTiles, request.Dimensions.HeightTiles,
                patchKind, DateTimeOffset.UtcNow, baseline, target, patchHashes);
            DifFileSet.WriteMetadata(Path.Combine(staging, DifFileSet.MetadataStagingName(request.MapId, type)), metadata);
        }
    }

    private static void ValidateStagedPatches(MapPatchRequest request, string staging, CancellationToken cancellationToken)
    {
        if (request.PatchTypes.HasFlag(MapPatchTypes.Terrain))
        {
            using var reader = new TerrainDiffReader(Path.Combine(staging, $"mapdif{request.MapId}.mul"),
                Path.Combine(staging, $"mapdifl{request.MapId}.mul"), request.Dimensions.BlockCount, cancellationToken);
        }
        if (request.PatchTypes.HasFlag(MapPatchTypes.Statics))
        {
            using var reader = new StaticDiffReader(Path.Combine(staging, $"stadif{request.MapId}.mul"),
                Path.Combine(staging, $"stadifi{request.MapId}.mul"), Path.Combine(staging, $"stadifl{request.MapId}.mul"), request.Dimensions.BlockCount, cancellationToken);
        }
    }

    private static void ValidateRequest(MapPatchRequest request)
    {
        if (request.MapId < 0) throw new ArgumentOutOfRangeException(nameof(request.MapId));
        if (request.PatchTypes == MapPatchTypes.None || (request.PatchTypes & ~MapPatchTypes.Both) != 0)
            throw new ArgumentException("Select terrain, statics, or both.", nameof(request));
        if (request.Dimensions.BlockCount > (long)uint.MaxValue + 1)
            throw new ArgumentException("Map dimensions exceed the 32-bit DIF block identifier limit.", nameof(request));
        foreach (var directory in new[] { request.OriginalDirectory, request.ModifiedDirectory })
            if (!Directory.Exists(directory)) throw new DirectoryNotFoundException($"Map directory does not exist: {directory}");
        if (!Directory.Exists(request.DiffDirectory)) Directory.CreateDirectory(request.DiffDirectory);
        if (request.PatchTypes.HasFlag(MapPatchTypes.Terrain))
        {
            ValidateTerrainLength(DifFileSet.MapFile(request.OriginalDirectory, "map", request.MapId), request.Dimensions);
            ValidateTerrainLength(DifFileSet.MapFile(request.ModifiedDirectory, "map", request.MapId), request.Dimensions);
        }
        if (request.PatchTypes.HasFlag(MapPatchTypes.Statics))
        {
            foreach (var directory in new[] { request.OriginalDirectory, request.ModifiedDirectory })
            {
                RequireFile(DifFileSet.MapFile(directory, "staidx", request.MapId));
                RequireFile(DifFileSet.MapFile(directory, "statics", request.MapId));
            }
        }
    }

    public static void ValidateTerrainLength(string path, MapDimensions dimensions)
    {
        RequireFile(path);
        var expected = checked(dimensions.BlockCount * TerrainMapReader.BlockSize);
        var actual = new FileInfo(path).Length;
        if (actual != expected) throw new InvalidDataException($"Terrain file {Path.GetFileName(path)} is {actual} bytes; dimensions require {expected}.");
    }

    internal static void RequireFile(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException($"Required map file was not found: {path}", path);
    }

    private static int CountKinds(MapPatchTypes types) =>
        (types.HasFlag(MapPatchTypes.Terrain) ? 1 : 0) + (types.HasFlag(MapPatchTypes.Statics) ? 1 : 0);

    private static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
    private static FileStream CreateWrite(string path) => new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.SequentialScan);

    private static void ReadBlock(Stream source, byte[] buffer)
    {
        source.ReadExactly(buffer);
    }
}
