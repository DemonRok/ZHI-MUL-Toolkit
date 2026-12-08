namespace ZHIMulToolkit.Core.Maps;

public static class DifVerifier
{
    public static MapVerificationResult Verify(string originalDirectory, string diffDirectory, string? expectedModifiedDirectory,
        int mapId, MapDimensions dimensions, MapPatchTypes patchTypes, CancellationToken cancellationToken = default,
        IProgress<MapOperationProgress>? progress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(originalDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(diffDirectory);
        if (patchTypes == MapPatchTypes.None) throw new ArgumentException("Select terrain, statics, or both.", nameof(patchTypes));
        var report = DifInspector.Inspect(diffDirectory, mapId, dimensions, patchTypes, cancellationToken, progress);
        var validations = report.ValidationResults.ToList();
        var warnings = new List<string>();
        var terrainMismatches = 0L;
        var staticMismatches = 0L;
        var terrainBlocks = new List<uint>();
        var staticBlocks = new List<uint>();
        var compareExpected = !string.IsNullOrWhiteSpace(expectedModifiedDirectory) && Directory.Exists(expectedModifiedDirectory);
        if (!compareExpected)
            warnings.Add("No expected modified map directory was supplied; verification covered patch structure and references only.");

        var total = dimensions.BlockCount * ((patchTypes.HasFlag(MapPatchTypes.Terrain) ? 1 : 0) + (patchTypes.HasFlag(MapPatchTypes.Statics) ? 1 : 0));
        long completed = 0;

        if (patchTypes.HasFlag(MapPatchTypes.Terrain))
        {
            var originalPath = DifFileSet.MapFile(originalDirectory, "map", mapId);
            DifGenerator.ValidateTerrainLength(originalPath, dimensions);
            using var original = new TerrainMapReader(originalPath, dimensions);
            using var patch = new TerrainDiffReader(DifFileSet.MapFile(diffDirectory, "mapdif", mapId),
                DifFileSet.MapFile(diffDirectory, "mapdifl", mapId), dimensions.BlockCount, cancellationToken);
            var patchByBlock = patch.Entries.ToDictionary(item => (long)item.BaseBlockIndex, item => item.PatchOrdinal);
            using var expected = compareExpected
                ? new TerrainMapReader(DifFileSet.MapFile(expectedModifiedDirectory!, "map", mapId), dimensions)
                : null;
            if (expected is not null)
            {
                var originalBlock = new byte[TerrainMapReader.BlockSize];
                var expectedBlock = new byte[TerrainMapReader.BlockSize];
                for (long block = 0; block < dimensions.BlockCount; block++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ReadOnlySpan<byte> resulting;
                    if (patchByBlock.TryGetValue(block, out var ordinal)) resulting = patch.ReadPatchRawBlock(ordinal);
                    else
                    {
                        original.ReadRawBlock(block, originalBlock);
                        resulting = originalBlock;
                    }
                    expected.ReadRawBlock(block, expectedBlock);
                    if (!resulting.SequenceEqual(expectedBlock))
                    {
                        terrainMismatches++;
                        if (terrainBlocks.Count < 100) terrainBlocks.Add(checked((uint)block));
                    }
                    completed++;
                    if ((completed & 0x3FF) == 0) progress?.Report(new MapOperationProgress(completed, total, $"Verifying terrain block {block + 1:N0}..."));
                }
                validations.Add(terrainMismatches == 0 ? "Terrain DIF matches the expected modified map." : $"Terrain DIF differs from the expected map in {terrainMismatches:N0} blocks.");
            }
        }

        if (patchTypes.HasFlag(MapPatchTypes.Statics))
        {
            using var original = new StaticsMapReader(DifFileSet.MapFile(originalDirectory, "staidx", mapId),
                DifFileSet.MapFile(originalDirectory, "statics", mapId), dimensions, cancellationToken);
            using var patch = new StaticDiffReader(DifFileSet.MapFile(diffDirectory, "stadif", mapId),
                DifFileSet.MapFile(diffDirectory, "stadifi", mapId), DifFileSet.MapFile(diffDirectory, "stadifl", mapId), dimensions.BlockCount, cancellationToken);
            var patchByBlock = patch.Entries.ToDictionary(item => (long)item.BaseBlockIndex, item => item.PatchOrdinal);
            using var expected = compareExpected
                ? new StaticsMapReader(DifFileSet.MapFile(expectedModifiedDirectory!, "staidx", mapId),
                    DifFileSet.MapFile(expectedModifiedDirectory!, "statics", mapId), dimensions, cancellationToken)
                : null;
            if (!original.IndexHasCompleteCoverage)
                warnings.Add("The original static index is shorter than the selected map dimensions; missing trailing blocks were treated as empty.");
            if (expected is not null && !expected.IndexHasCompleteCoverage)
                warnings.Add("The expected static index is shorter than the selected map dimensions; missing trailing blocks were treated as empty.");
            if (expected is not null)
            {
                for (long block = 0; block < dimensions.BlockCount; block++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var resulting = patchByBlock.TryGetValue(block, out var ordinal) ? patch.ReadPatchBlock(ordinal) : original.ReadBlock(block);
                    if (!StaticBlockComparison.ContentEquals(resulting, expected.ReadBlock(block)))
                    {
                        staticMismatches++;
                        if (staticBlocks.Count < 100) staticBlocks.Add(checked((uint)block));
                    }
                    completed++;
                    if ((completed & 0x3FF) == 0) progress?.Report(new MapOperationProgress(completed, total, $"Verifying static block {block + 1:N0}..."));
                }
                validations.Add(staticMismatches == 0 ? "Static DIF matches the expected modified map content." : $"Static DIF differs from the expected map in {staticMismatches:N0} blocks.");
            }
        }

        if (compareExpected) progress?.Report(new MapOperationProgress(total, total, "DIF verification completed."));
        return new MapVerificationResult(mapId, terrainMismatches, staticMismatches, compareExpected,
            terrainBlocks, staticBlocks, validations, warnings);
    }
}
