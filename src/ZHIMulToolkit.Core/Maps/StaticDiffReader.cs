using System.Buffers.Binary;

namespace ZHIMulToolkit.Core.Maps;

public sealed record StaticDiffEntry(uint BaseBlockIndex, int PatchOrdinal, StaticIndexEntry IndexEntry)
{
    public bool IsEmpty => IndexEntry.IsEmpty;
}

public sealed class StaticDiffReader : IDisposable
{
    private readonly FileStream _data;
    private readonly StaticDiffEntry[] _entries;

    public StaticDiffReader(string dataPath, string indexPath, string lookupPath, long baseBlockCount, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(indexPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(lookupPath);
        if (baseBlockCount <= 0) throw new ArgumentOutOfRangeException(nameof(baseBlockCount));

        _data = new FileStream(dataPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess);
        try
        {
            using var lookup = new FileStream(lookupPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
            using var indexes = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
            if (lookup.Length % sizeof(uint) != 0)
                throw new InvalidDataException("Static DIF lookup length is not a whole number of 32-bit block identifiers.");
            if (indexes.Length % StaticsMapReader.IndexRecordSize != 0)
                throw new InvalidDataException("Static DIF index length is not a whole number of 12-byte records.");
            var countLong = lookup.Length / sizeof(uint);
            if (indexes.Length / StaticsMapReader.IndexRecordSize != countLong)
                throw new InvalidDataException("Static DIF lookup and index contain different numbers of patch entries.");
            if (countLong > int.MaxValue) throw new InvalidDataException("Static DIF contains too many patch entries to index safely.");
            var count = checked((int)countLong);

            _entries = new StaticDiffEntry[count];
            var seen = new HashSet<uint>();
            Span<byte> lookupRecord = stackalloc byte[sizeof(uint)];
            Span<byte> indexRecord = stackalloc byte[StaticsMapReader.IndexRecordSize];
            for (var ordinal = 0; ordinal < count; ordinal++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                lookup.ReadExactly(lookupRecord);
                indexes.ReadExactly(indexRecord);
                var block = BinaryPrimitives.ReadUInt32LittleEndian(lookupRecord);
                if (block >= baseBlockCount) throw new InvalidDataException($"Static DIF references block {block}, outside the base map.");
                if (!seen.Add(block)) throw new InvalidDataException($"Static DIF references block {block} more than once.");
                var entry = new StaticIndexEntry(
                    BinaryPrimitives.ReadUInt32LittleEndian(indexRecord),
                    BinaryPrimitives.ReadUInt32LittleEndian(indexRecord[4..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(indexRecord[8..]));
                StaticsMapReader.ValidateEntry(entry, block, _data.Length, "Static DIF index");
                _entries[ordinal] = new StaticDiffEntry(block, ordinal, entry);
            }
        }
        catch
        {
            _data.Dispose();
            throw;
        }
    }

    public IReadOnlyList<StaticDiffEntry> Entries => _entries;

    public byte[] ReadPatchBlock(int patchOrdinal)
    {
        if ((uint)patchOrdinal >= (uint)_entries.Length) throw new ArgumentOutOfRangeException(nameof(patchOrdinal));
        var entry = _entries[patchOrdinal].IndexEntry;
        if (entry.IsEmpty) return [];
        var bytes = new byte[entry.Length];
        StaticsMapReader.ReadExactlyAt(_data, bytes, entry.Lookup);
        return bytes;
    }

    public void Dispose() => _data.Dispose();
}
