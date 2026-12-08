using System.Buffers.Binary;
using ZHIMulToolkit.Core.Maps;
using Xunit;

namespace ZHIMulToolkit.Tests;

public sealed class DifOperationTests
{
    private static readonly MapDimensions SmallMap = MapDimensions.Create(16, 8);

    [Fact]
    public void GenerateInspectVerifyAndApplyRoundTripTerrainAndStatics()
    {
        using var root = new TemporaryDirectory();
        var original = Directory.CreateDirectory(Path.Combine(root.Path, "original")).FullName;
        var modified = Directory.CreateDirectory(Path.Combine(root.Path, "modified")).FullName;
        var dif = Directory.CreateDirectory(Path.Combine(root.Path, "dif")).FullName;
        var output = Directory.CreateDirectory(Path.Combine(root.Path, "merged")).FullName;

        var originalTerrain = NewTerrain();
        var modifiedTerrain = NewTerrain();
        modifiedTerrain[1][12] = 0x6A;
        WriteTerrain(original, 9, originalTerrain);
        WriteTerrain(modified, 9, modifiedTerrain);

        var a = StaticRecord(0x0010, 1, 2, 3, 0x0040);
        var b = StaticRecord(0x0020, 4, 5, 6, 0x0080);
        var c = StaticRecord(0x0030, 7, 1, -2, 0x0100);
        WriteStatics(original, 9, [Join(a, a, b), []]);
        WriteStatics(modified, 9, [Join(b, a, a), c]);
        var request = new MapPatchRequest(original, modified, dif, 9, SmallMap, MapPatchTypes.Both);

        var generated = DifGenerator.Generate(request);

        Assert.Equal(1, generated.ChangedTerrainBlocks);
        Assert.Equal(1, generated.ChangedStaticBlocks);
        Assert.Equal(0, generated.EmptiedStaticBlocks);
        using (var terrain = new TerrainDiffReader(Path.Combine(dif, "mapdif9.mul"), Path.Combine(dif, "mapdifl9.mul"), SmallMap.BlockCount))
            Assert.Equal(1u, Assert.Single(terrain.Entries).BaseBlockIndex);
        using (var statics = new StaticDiffReader(Path.Combine(dif, "stadif9.mul"), Path.Combine(dif, "stadifi9.mul"), Path.Combine(dif, "stadifl9.mul"), SmallMap.BlockCount))
            Assert.Equal(1u, Assert.Single(statics.Entries).BaseBlockIndex);

        var inspection = DifInspector.Inspect(dif, 9, SmallMap, MapPatchTypes.Both);
        Assert.Equal(2, inspection.Entries.Count);
        Assert.Contains(inspection.Files, line => line.StartsWith("mapdif9.mul:", StringComparison.Ordinal));

        var verification = DifVerifier.Verify(original, dif, modified, 9, SmallMap, MapPatchTypes.Both);
        Assert.True(verification.ComparedWithExpectedFiles);
        Assert.Equal(0, verification.TerrainMismatches);
        Assert.Equal(0, verification.StaticMismatches);

        var applied = DifApplier.Apply(request, output);

        Assert.Equal(1, applied.ChangedTerrainBlocks);
        Assert.Equal(1, applied.ChangedStaticBlocks);
        Assert.Equal(File.ReadAllBytes(Path.Combine(modified, "map9.mul")), File.ReadAllBytes(Path.Combine(output, "map9.mul")));
        using var merged = new StaticsMapReader(Path.Combine(output, "staidx9.mul"), Path.Combine(output, "statics9.mul"), SmallMap);
        Assert.True(StaticBlockComparison.ContentEquals(Join(b, a, a), merged.ReadBlock(0)));
        Assert.True(StaticBlockComparison.ContentEquals(c, merged.ReadBlock(1)));
    }

    [Fact]
    public void StaticDiffPreservesDuplicateCountsAndRepresentsEmptiedBlocks()
    {
        using var root = new TemporaryDirectory();
        var original = Directory.CreateDirectory(Path.Combine(root.Path, "original")).FullName;
        var modified = Directory.CreateDirectory(Path.Combine(root.Path, "modified")).FullName;
        var dif = Directory.CreateDirectory(Path.Combine(root.Path, "dif")).FullName;
        WriteStatics(original, 4, [Join(StaticRecord(12, 1, 1, 0, 0), StaticRecord(12, 1, 1, 0, 0)), []]);
        WriteStatics(modified, 4, [StaticRecord(12, 1, 1, 0, 0), []]);
        var request = new MapPatchRequest(original, modified, dif, 4, SmallMap, MapPatchTypes.Statics);

        var result = DifGenerator.Generate(request);

        Assert.Equal(1, result.ChangedStaticBlocks);
        using var reader = new StaticDiffReader(Path.Combine(dif, "stadif4.mul"), Path.Combine(dif, "stadifi4.mul"), Path.Combine(dif, "stadifl4.mul"), SmallMap.BlockCount);
        var entry = Assert.Single(reader.Entries);
        Assert.Equal(0u, entry.BaseBlockIndex);
        Assert.False(entry.IsEmpty);
        Assert.Equal(1, reader.ReadPatchBlock(entry.PatchOrdinal).Length / StaticsMapReader.StaticRecordSize);

        var emptyDiff = Directory.CreateDirectory(Path.Combine(root.Path, "empty-dif")).FullName;
        WriteStatics(modified, 4, [[], []]);
        DifGenerator.Generate(request with { DiffDirectory = emptyDiff }, overwriteExisting: false);
        using var emptyReader = new StaticDiffReader(Path.Combine(emptyDiff, "stadif4.mul"), Path.Combine(emptyDiff, "stadifi4.mul"), Path.Combine(emptyDiff, "stadifl4.mul"), SmallMap.BlockCount);
        Assert.True(Assert.Single(emptyReader.Entries).IsEmpty);
        Assert.Empty(emptyReader.ReadPatchBlock(0));
    }

    [Fact]
    public void RebaseChecksThePriorTargetAndWritesIncrementalMetadata()
    {
        using var root = new TemporaryDirectory();
        var a = Directory.CreateDirectory(Path.Combine(root.Path, "A")).FullName;
        var b = Directory.CreateDirectory(Path.Combine(root.Path, "B")).FullName;
        var c = Directory.CreateDirectory(Path.Combine(root.Path, "C")).FullName;
        var dif = Directory.CreateDirectory(Path.Combine(root.Path, "dif")).FullName;
        var aBlocks = NewTerrain();
        var bBlocks = NewTerrain();
        bBlocks[0][7] = 0x15;
        var cBlocks = NewTerrain();
        cBlocks[0][7] = 0x15;
        cBlocks[1][8] = 0x25;
        WriteTerrain(a, 2, aBlocks);
        WriteTerrain(b, 2, bBlocks);
        WriteTerrain(c, 2, cBlocks);
        var first = new MapPatchRequest(a, b, dif, 2, SmallMap, MapPatchTypes.Terrain);
        DifGenerator.Generate(first);
        var incremental = first with { OriginalDirectory = b, ModifiedDirectory = c };

        Assert.Empty(DifRebaser.FindConflicts(incremental, DifRebaseMode.Incremental));
        var result = DifRebaser.Rebase(incremental, DifRebaseMode.Incremental, overwriteExisting: true);

        Assert.Equal(1, result.ChangedTerrainBlocks);
        Assert.Equal("incremental", DifFileMetadata(dif, 2).PatchKind);
        var conflicts = DifRebaser.FindConflicts(incremental with { OriginalDirectory = a }, DifRebaseMode.Incremental);
        Assert.NotEmpty(conflicts);
    }

    [Fact]
    public void StaticReaderRejectsOutOfRangeDataOffsets()
    {
        using var root = new TemporaryDirectory();
        var indexPath = Path.Combine(root.Path, "staidx0.mul");
        var dataPath = Path.Combine(root.Path, "statics0.mul");
        var index = new byte[SmallMap.BlockCount * StaticsMapReader.IndexRecordSize];
        BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(0, 4), 12);
        BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(4, 4), 7);
        BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(8, 4), 0);
        WriteEmptyIndex(index.AsSpan(12, 12));
        File.WriteAllBytes(indexPath, index);
        File.WriteAllBytes(dataPath, new byte[7]);

        Assert.Throws<InvalidDataException>(() => new StaticsMapReader(indexPath, dataPath, SmallMap));
    }

    [Fact]
    public void VerifyReportsMismatchAndApplyRefusesChangedBaseline()
    {
        using var root = new TemporaryDirectory();
        var original = Directory.CreateDirectory(Path.Combine(root.Path, "original")).FullName;
        var modified = Directory.CreateDirectory(Path.Combine(root.Path, "modified")).FullName;
        var dif = Directory.CreateDirectory(Path.Combine(root.Path, "dif")).FullName;
        var output = Directory.CreateDirectory(Path.Combine(root.Path, "merged")).FullName;
        var originalBlocks = NewTerrain();
        var modifiedBlocks = NewTerrain();
        modifiedBlocks[1][10] = 0x4A;
        WriteTerrain(original, 1, originalBlocks);
        WriteTerrain(modified, 1, modifiedBlocks);
        var request = new MapPatchRequest(original, modified, dif, 1, SmallMap, MapPatchTypes.Terrain);
        DifGenerator.Generate(request);

        originalBlocks[0][5] = 0x7B;
        WriteTerrain(original, 1, originalBlocks);
        modifiedBlocks[1][10] = 0x5C;
        WriteTerrain(modified, 1, modifiedBlocks);

        var verification = DifVerifier.Verify(original, dif, modified, 1, SmallMap, MapPatchTypes.Terrain);
        Assert.Equal(2, verification.TerrainMismatches);
        Assert.Contains("does not match the baseline", DifApplier.GetBaselineWarnings(original, dif, 1, MapPatchTypes.Terrain)[0]);
        Assert.Throws<InvalidDataException>(() => DifApplier.Apply(request, output));
    }

    [Fact]
    public void ReplacingOriginalsKeepsARecoverableBackup()
    {
        using var root = new TemporaryDirectory();
        var original = Directory.CreateDirectory(Path.Combine(root.Path, "original")).FullName;
        var modified = Directory.CreateDirectory(Path.Combine(root.Path, "modified")).FullName;
        var dif = Directory.CreateDirectory(Path.Combine(root.Path, "dif")).FullName;
        var before = NewTerrain();
        var after = NewTerrain();
        after[0][4] = 0x2A;
        WriteTerrain(original, 3, before);
        WriteTerrain(modified, 3, after);
        var request = new MapPatchRequest(original, modified, dif, 3, SmallMap, MapPatchTypes.Terrain);
        DifGenerator.Generate(request);

        DifApplier.Apply(request, original, overwriteExisting: true, replaceOriginalFiles: true);

        Assert.Equal(File.ReadAllBytes(Path.Combine(modified, "map3.mul")), File.ReadAllBytes(Path.Combine(original, "map3.mul")));
        var backupDirectory = Assert.Single(Directory.GetDirectories(original, "ZHIMulToolkit-Backup-Map3-*"));
        Assert.Equal(File.ReadAllBytes(Path.Combine(original, "map3.mul")).Length, File.ReadAllBytes(Path.Combine(backupDirectory, "map3.mul")).Length);
        Assert.Equal(0, File.ReadAllBytes(Path.Combine(backupDirectory, "map3.mul"))[4]);
    }

    [Fact]
    public void StaticDiffRejectsDuplicateBlockIdentifiers()
    {
        using var root = new TemporaryDirectory();
        var dataPath = Path.Combine(root.Path, "stadif0.mul");
        var indexPath = Path.Combine(root.Path, "stadifi0.mul");
        var lookupPath = Path.Combine(root.Path, "stadifl0.mul");
        File.WriteAllBytes(dataPath, new byte[14]);
        var index = new byte[2 * StaticsMapReader.IndexRecordSize];
        BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(0, 4), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(4, 4), 7);
        BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(12, 4), 7);
        BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(16, 4), 7);
        File.WriteAllBytes(indexPath, index);
        var lookup = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(lookup.AsSpan(0, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(lookup.AsSpan(4, 4), 1);
        File.WriteAllBytes(lookupPath, lookup);

        Assert.Throws<InvalidDataException>(() => new StaticDiffReader(dataPath, indexPath, lookupPath, SmallMap.BlockCount));
    }

    [Fact]
    public void ShortStaticIndexTreatsMissingTrailingBlocksAsEmpty()
    {
        using var root = new TemporaryDirectory();
        var indexPath = Path.Combine(root.Path, "staidx5.mul");
        var dataPath = Path.Combine(root.Path, "statics5.mul");
        File.WriteAllBytes(indexPath, new byte[StaticsMapReader.IndexRecordSize]);
        File.WriteAllBytes(dataPath, []);

        using var reader = new StaticsMapReader(indexPath, dataPath, SmallMap);

        Assert.False(reader.IndexHasCompleteCoverage);
        Assert.Empty(reader.ReadBlock(1));
    }

    private static MapPatchMetadata DifFileMetadata(string directory, int mapId) =>
        System.Text.Json.JsonSerializer.Deserialize<MapPatchMetadata>(File.ReadAllText(Path.Combine(directory, $"zhimultoolkit-map{mapId}-terrain.json")))!;

    private static byte[][] NewTerrain() => [new byte[TerrainMapReader.BlockSize], new byte[TerrainMapReader.BlockSize]];

    private static void WriteTerrain(string directory, int mapId, byte[][] blocks)
    {
        using var stream = File.Create(Path.Combine(directory, $"map{mapId}.mul"));
        foreach (var block in blocks) stream.Write(block);
    }

    private static void WriteStatics(string directory, int mapId, byte[][] blocks)
    {
        var index = new byte[blocks.Length * StaticsMapReader.IndexRecordSize];
        using var data = new MemoryStream();
        for (var block = 0; block < blocks.Length; block++)
        {
            var record = index.AsSpan(block * StaticsMapReader.IndexRecordSize, StaticsMapReader.IndexRecordSize);
            if (blocks[block].Length == 0)
            {
                WriteEmptyIndex(record);
                continue;
            }
            BinaryPrimitives.WriteUInt32LittleEndian(record, checked((uint)data.Position));
            BinaryPrimitives.WriteUInt32LittleEndian(record[4..], checked((uint)blocks[block].Length));
            BinaryPrimitives.WriteUInt32LittleEndian(record[8..], 0);
            data.Write(blocks[block]);
        }
        File.WriteAllBytes(Path.Combine(directory, $"staidx{mapId}.mul"), index);
        File.WriteAllBytes(Path.Combine(directory, $"statics{mapId}.mul"), data.ToArray());
    }

    private static void WriteEmptyIndex(Span<byte> record)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(record, uint.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(record[4..], uint.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(record[8..], uint.MaxValue);
    }

    private static byte[] StaticRecord(ushort graphic, byte x, byte y, sbyte z, ushort hue)
    {
        var record = new byte[StaticsMapReader.StaticRecordSize];
        BinaryPrimitives.WriteUInt16LittleEndian(record, graphic);
        record[2] = x;
        record[3] = y;
        record[4] = unchecked((byte)z);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(5), hue);
        return record;
    }

    private static byte[] Join(params byte[][] records)
    {
        var result = new byte[records.Sum(record => record.Length)];
        var offset = 0;
        foreach (var record in records)
        {
            record.CopyTo(result, offset);
            offset += record.Length;
        }
        return result;
    }
}
