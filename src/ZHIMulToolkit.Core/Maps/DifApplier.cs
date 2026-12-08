using System.Buffers.Binary;
using System.Diagnostics;

namespace ZHIMulToolkit.Core.Maps;

public static class DifApplier
{
    public static IReadOnlyList<string> GetBaselineWarnings(string originalDirectory, string diffDirectory, int mapId,
        MapPatchTypes patchTypes, CancellationToken cancellationToken = default)
    {
        var warnings = new List<string>();
        if (patchTypes.HasFlag(MapPatchTypes.Terrain)) Check("terrain", new[] { ("map", $"map{mapId}.mul") });
        if (patchTypes.HasFlag(MapPatchTypes.Statics)) Check("statics", new[] { ("staidx", $"staidx{mapId}.mul"), ("statics", $"statics{mapId}.mul") });
        return warnings;

        void Check(string patchType, (string Key, string Name)[] files)
        {
            var metadata = DifFileSet.ReadMetadata(diffDirectory, mapId, patchType);
            if (metadata is null)
            {
                warnings.Add($"No {patchType} baseline metadata is available; compatibility cannot be confirmed.");
                return;
            }
            foreach (var (key, name) in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!metadata.BaselineSha256.TryGetValue(key, out var expected))
                {
                    warnings.Add($"{patchType} baseline metadata has no hash for {name}.");
                    continue;
                }
                var path = Path.Combine(originalDirectory, name);
                DifGenerator.RequireFile(path);
                var actual = DifFileSet.ComputeSha256(path, cancellationToken);
                if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    warnings.Add($"{name} does not match the baseline used to generate this DIF.");
            }
            var patchFiles = patchType == "terrain"
                ? new[] { ("data", $"mapdif{mapId}.mul"), ("lookup", $"mapdifl{mapId}.mul") }
                : new[] { ("data", $"stadif{mapId}.mul"), ("index", $"stadifi{mapId}.mul"), ("lookup", $"stadifl{mapId}.mul") };
            if (metadata.PatchSha256 is null)
            {
                warnings.Add($"No {patchType} DIF file hashes are available; patch integrity cannot be confirmed against its metadata.");
                return;
            }
            foreach (var (key, name) in patchFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!metadata.PatchSha256.TryGetValue(key, out var expected))
                {
                    warnings.Add($"{patchType} metadata has no hash for {name}.");
                    continue;
                }
                var path = Path.Combine(diffDirectory, name);
                DifGenerator.RequireFile(path);
                if (!DifFileSet.ComputeSha256(path, cancellationToken).Equals(expected, StringComparison.OrdinalIgnoreCase))
                    warnings.Add($"{name} has changed since its metadata was written.");
            }
        }
    }

    public static MapOperationResult Apply(MapPatchRequest request, string outputDirectory,
        bool overwriteExisting = false, bool replaceOriginalFiles = false, bool allowBaselineMismatch = false,
        IProgress<MapOperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        if (request.PatchTypes == MapPatchTypes.None) throw new ArgumentException("Select terrain, statics, or both.", nameof(request));
        if (!Directory.Exists(request.OriginalDirectory)) throw new DirectoryNotFoundException($"Original map directory does not exist: {request.OriginalDirectory}");
        if (!Directory.Exists(request.DiffDirectory)) throw new DirectoryNotFoundException($"DIF directory does not exist: {request.DiffDirectory}");

        var destination = replaceOriginalFiles ? request.OriginalDirectory : outputDirectory;
        if (replaceOriginalFiles && Directory.Exists(request.ModifiedDirectory) &&
            Path.GetFullPath(destination).Equals(Path.GetFullPath(request.ModifiedDirectory), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The modified map directory cannot also be the original replacement target.");
        if (!replaceOriginalFiles && Path.GetFullPath(destination).Equals(Path.GetFullPath(request.OriginalDirectory), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a separate output directory or explicitly enable replacement of the original map files.");

        _ = DifInspector.Inspect(request.DiffDirectory, request.MapId, request.Dimensions, request.PatchTypes, cancellationToken);
        var warnings = GetBaselineWarnings(request.OriginalDirectory, request.DiffDirectory, request.MapId, request.PatchTypes, cancellationToken).ToList();
        if (warnings.Count > 0 && !allowBaselineMismatch)
            throw new InvalidDataException("Baseline validation needs user confirmation: " + string.Join(" ", warnings));
        if (HasExpectedModifiedFiles(request))
        {
            var verification = DifVerifier.Verify(request.OriginalDirectory, request.DiffDirectory, request.ModifiedDirectory,
                request.MapId, request.Dimensions, request.PatchTypes, cancellationToken, progress);
            if (verification.TerrainMismatches > 0 || verification.StaticMismatches > 0)
                throw new InvalidDataException($"The DIF no longer matches the expected modified files. Terrain mismatches: {verification.TerrainMismatches:N0}; static mismatches: {verification.StaticMismatches:N0}.");
        }

        var timer = Stopwatch.StartNew();
        CheckAvailableSpace(request, destination, replaceOriginalFiles);
        var staging = DifFileSet.CreateStagingDirectory(destination);
        var outputFiles = new List<string>();
        long changedTerrain = 0;
        long changedStatics = 0;
        long emptiedStatics = 0;
        try
        {
            var total = request.Dimensions.BlockCount * ((request.PatchTypes.HasFlag(MapPatchTypes.Terrain) ? 1 : 0) + (request.PatchTypes.HasFlag(MapPatchTypes.Statics) ? 1 : 0));
            long completed = 0;
            if (request.PatchTypes.HasFlag(MapPatchTypes.Terrain))
            {
                changedTerrain = ApplyTerrain(request, staging, progress, cancellationToken, ref completed, total);
                outputFiles.Add($"map{request.MapId}.mul");
            }
            if (request.PatchTypes.HasFlag(MapPatchTypes.Statics))
            {
                var result = ApplyStatics(request, staging, progress, cancellationToken, ref completed, total);
                changedStatics = result.Changed;
                emptiedStatics = result.Emptied;
                outputFiles.Add($"staidx{request.MapId}.mul");
                outputFiles.Add($"statics{request.MapId}.mul");
            }

            ValidateOutput(request, staging, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var backupDirectory = replaceOriginalFiles
                ? Path.Combine(destination, $"ZHIMulToolkit-Backup-Map{request.MapId}-{DateTime.Now:yyyyMMdd-HHmmssfff}")
                : null;
            DifFileSet.Install(staging, destination, outputFiles, overwriteExisting || replaceOriginalFiles, backupDirectory);
            timer.Stop();
            progress?.Report(new MapOperationProgress(total, total, "DIF application completed."));
            return new MapOperationResult(request.MapId,
                request.Dimensions.BlockCount * ((request.PatchTypes.HasFlag(MapPatchTypes.Terrain) ? 1 : 0) + (request.PatchTypes.HasFlag(MapPatchTypes.Statics) ? 1 : 0)),
                changedTerrain, changedStatics, emptiedStatics,
                outputFiles.Select(name => Path.Combine(destination, name)).ToArray(), warnings, timer.Elapsed);
        }
        finally
        {
            DifFileSet.DeleteStagingDirectory(staging);
        }
    }

    private static long ApplyTerrain(MapPatchRequest request, string staging, IProgress<MapOperationProgress>? progress,
        CancellationToken cancellationToken, ref long completed, long total)
    {
        var sourcePath = DifFileSet.MapFile(request.OriginalDirectory, "map", request.MapId);
        DifGenerator.ValidateTerrainLength(sourcePath, request.Dimensions);
        using var source = new TerrainMapReader(sourcePath, request.Dimensions);
        using var patch = new TerrainDiffReader(DifFileSet.MapFile(request.DiffDirectory, "mapdif", request.MapId),
            DifFileSet.MapFile(request.DiffDirectory, "mapdifl", request.MapId), request.Dimensions.BlockCount, cancellationToken);
        var replacements = patch.Entries.ToDictionary(entry => (long)entry.BaseBlockIndex, entry => entry.PatchOrdinal);
        var outputPath = Path.Combine(staging, $"map{request.MapId}.mul");
        using var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.SequentialScan);
        var sourceBlock = new byte[TerrainMapReader.BlockSize];
        for (long block = 0; block < request.Dimensions.BlockCount; block++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (replacements.TryGetValue(block, out var ordinal)) output.Write(patch.ReadPatchRawBlock(ordinal));
            else
            {
                source.ReadRawBlock(block, sourceBlock);
                output.Write(sourceBlock);
            }
            completed++;
            if ((completed & 0x3FF) == 0) progress?.Report(new MapOperationProgress(completed, total, $"Applying terrain block {block + 1:N0}..."));
        }
        return patch.Entries.Count;
    }

    private static (long Changed, long Emptied) ApplyStatics(MapPatchRequest request, string staging,
        IProgress<MapOperationProgress>? progress, CancellationToken cancellationToken, ref long completed, long total)
    {
        using var source = new StaticsMapReader(DifFileSet.MapFile(request.OriginalDirectory, "staidx", request.MapId),
            DifFileSet.MapFile(request.OriginalDirectory, "statics", request.MapId), request.Dimensions, cancellationToken);
        using var patch = new StaticDiffReader(DifFileSet.MapFile(request.DiffDirectory, "stadif", request.MapId),
            DifFileSet.MapFile(request.DiffDirectory, "stadifi", request.MapId), DifFileSet.MapFile(request.DiffDirectory, "stadifl", request.MapId),
            request.Dimensions.BlockCount, cancellationToken);
        var replacements = patch.Entries.ToDictionary(entry => (long)entry.BaseBlockIndex, entry => entry.PatchOrdinal);
        var indexPath = Path.Combine(staging, $"staidx{request.MapId}.mul");
        var dataPath = Path.Combine(staging, $"statics{request.MapId}.mul");
        using var index = new FileStream(indexPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.SequentialScan);
        using var data = new FileStream(dataPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.SequentialScan);
        long emptied = 0;
        Span<byte> record = stackalloc byte[StaticsMapReader.IndexRecordSize];
        for (long block = 0; block < request.Dimensions.BlockCount; block++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] raw;
            uint extra;
            if (replacements.TryGetValue(block, out var ordinal))
            {
                raw = patch.ReadPatchBlock(ordinal);
                extra = patch.Entries[ordinal].IndexEntry.Extra;
            }
            else
            {
                raw = source.ReadBlock(block);
                extra = source.ReadIndexEntry(block).Extra;
            }
            WriteStaticIndexEntry(index, data, record, raw, extra);
            data.Write(raw);
            if (replacements.ContainsKey(block) && raw.Length == 0) emptied++;
            completed++;
            if ((completed & 0x3FF) == 0) progress?.Report(new MapOperationProgress(completed, total, $"Applying static block {block + 1:N0}..."));
        }
        return (patch.Entries.Count, emptied);
    }

    private static void WriteStaticIndexEntry(Stream index, Stream data, Span<byte> record, byte[] raw, uint extra)
    {
        record.Clear();
        if (raw.Length == 0)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(record, uint.MaxValue);
            BinaryPrimitives.WriteUInt32LittleEndian(record[4..], uint.MaxValue);
            BinaryPrimitives.WriteUInt32LittleEndian(record[8..], uint.MaxValue);
        }
        else
        {
            if (data.Position > uint.MaxValue)
                throw new InvalidDataException("Merged static data exceeds the 32-bit index address limit.");
            BinaryPrimitives.WriteUInt32LittleEndian(record, checked((uint)data.Position));
            BinaryPrimitives.WriteUInt32LittleEndian(record[4..], checked((uint)raw.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(record[8..], extra == uint.MaxValue ? 0u : extra);
        }
        index.Write(record);
    }

    private static void ValidateOutput(MapPatchRequest request, string staging, CancellationToken cancellationToken)
    {
        if (request.PatchTypes.HasFlag(MapPatchTypes.Terrain))
            DifGenerator.ValidateTerrainLength(Path.Combine(staging, $"map{request.MapId}.mul"), request.Dimensions);
        if (request.PatchTypes.HasFlag(MapPatchTypes.Statics))
        {
            using var reader = new StaticsMapReader(Path.Combine(staging, $"staidx{request.MapId}.mul"),
                Path.Combine(staging, $"statics{request.MapId}.mul"), request.Dimensions, cancellationToken);
        }
    }

    private static void CheckAvailableSpace(MapPatchRequest request, string destination, bool replacingOriginals)
    {
        long required = 0;
        if (request.PatchTypes.HasFlag(MapPatchTypes.Terrain))
        {
            var terrain = DifFileSet.MapFile(request.OriginalDirectory, "map", request.MapId);
            DifGenerator.ValidateTerrainLength(terrain, request.Dimensions);
            required = checked(required + new FileInfo(terrain).Length);
        }
        if (request.PatchTypes.HasFlag(MapPatchTypes.Statics))
        {
            var staticsPath = DifFileSet.MapFile(request.OriginalDirectory, "statics", request.MapId);
            DifGenerator.RequireFile(staticsPath);
            var patchDataPath = DifFileSet.MapFile(request.DiffDirectory, "stadif", request.MapId);
            required = checked(required + new FileInfo(staticsPath).Length + new FileInfo(patchDataPath).Length);
            required = checked(required + request.Dimensions.BlockCount * StaticsMapReader.IndexRecordSize);
        }
        var fullPath = Path.GetFullPath(destination);
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(root)) return;
        var available = new DriveInfo(root).AvailableFreeSpace;
        // Replacement still stages complete output and retains a backup of the replaced files.
        if (replacingOriginals) required = checked(required + required);
        if (available < required)
            throw new IOException($"Insufficient free space on {root}. About {required:N0} bytes are needed; {available:N0} are available.");
    }

    private static bool HasExpectedModifiedFiles(MapPatchRequest request)
    {
        if (!Directory.Exists(request.ModifiedDirectory)) return false;
        if (request.PatchTypes.HasFlag(MapPatchTypes.Terrain) &&
            !File.Exists(DifFileSet.MapFile(request.ModifiedDirectory, "map", request.MapId))) return false;
        return !request.PatchTypes.HasFlag(MapPatchTypes.Statics) ||
               (File.Exists(DifFileSet.MapFile(request.ModifiedDirectory, "staidx", request.MapId)) &&
                File.Exists(DifFileSet.MapFile(request.ModifiedDirectory, "statics", request.MapId)));
    }
}
