using System.Buffers.Binary;

namespace ZHIMulToolkit.Core.Maps;

public readonly record struct StaticIndexEntry(uint Lookup, uint Length, uint Extra)
{
    public bool IsEmpty => Lookup == uint.MaxValue || Length == 0;
}

public sealed class StaticsMapReader : IDisposable
{
    public const int IndexRecordSize = 12;
    public const int StaticRecordSize = 7;

    private readonly FileStream _index;
    private readonly FileStream _data;
    private readonly object _readLock = new();

    public StaticsMapReader(string indexPath, string dataPath, MapDimensions dimensions, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(indexPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataPath);
        Dimensions = dimensions ?? throw new ArgumentNullException(nameof(dimensions));
        _index = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess);
        try
        {
            _data = new FileStream(dataPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess);
            var expectedLength = checked(dimensions.BlockCount * IndexRecordSize);
            if (_index.Length > expectedLength || _index.Length % IndexRecordSize != 0)
            {
                throw new InvalidDataException($"Static index length is {_index.Length} bytes; it must contain complete 12-byte entries and cannot exceed {expectedLength} bytes.");
            }
            BlockCount = dimensions.BlockCount;
            IndexHasCompleteCoverage = _index.Length == expectedLength;
            ValidateIndex(cancellationToken);
        }
        catch
        {
            _index.Dispose();
            if (_data is not null) _data.Dispose();
            throw;
        }
    }

    public MapDimensions Dimensions { get; }
    public long BlockCount { get; }
    public bool IndexHasCompleteCoverage { get; }
    public long DataLength => _data.Length;

    public StaticIndexEntry ReadIndexEntry(long blockIndex)
    {
        CheckBlockIndex(blockIndex);
        var offset = checked(blockIndex * IndexRecordSize);
        if (offset + IndexRecordSize > _index.Length)
            return new StaticIndexEntry(uint.MaxValue, uint.MaxValue, uint.MaxValue);
        Span<byte> bytes = stackalloc byte[IndexRecordSize];
        ReadExactlyAt(_index, bytes, offset);
        return new StaticIndexEntry(
            BinaryPrimitives.ReadUInt32LittleEndian(bytes),
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]),
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]));
    }

    public byte[] ReadBlock(long blockIndex)
    {
        var entry = ReadIndexEntry(blockIndex);
        ValidateEntry(entry, blockIndex, _data.Length, "Static index");
        if (entry.IsEmpty) return [];
        var bytes = new byte[entry.Length];
        ReadExactlyAt(_data, bytes, entry.Lookup);
        return bytes;
    }

    private void ValidateIndex(CancellationToken cancellationToken)
    {
        for (long block = 0; block < BlockCount; block++)
        {
            if ((block & 0x3FF) == 0) cancellationToken.ThrowIfCancellationRequested();
            var entry = ReadIndexEntry(block);
            ValidateEntry(entry, block, _data.Length, "Static index");
        }
    }

    internal static void ValidateEntry(StaticIndexEntry entry, long blockIndex, long dataLength, string label)
    {
        if (entry.Lookup == uint.MaxValue)
        {
            if (entry.Length != 0 && entry.Length != uint.MaxValue)
                throw new InvalidDataException($"{label} block {blockIndex} has an empty offset but a non-empty length.");
            return;
        }
        if (entry.Length == 0) return;
        if (entry.Length == uint.MaxValue || entry.Length % StaticRecordSize != 0)
            throw new InvalidDataException($"{label} block {blockIndex} length is not a whole number of 7-byte static records.");
        if (entry.Length > int.MaxValue)
            throw new InvalidDataException($"{label} block {blockIndex} exceeds the supported static block size.");
        var end = (ulong)entry.Lookup + entry.Length;
        if (end > (ulong)dataLength)
            throw new InvalidDataException($"{label} block {blockIndex} points outside its static data file.");
    }

    internal static void ReadExactlyAt(FileStream stream, Span<byte> buffer, long offset)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            int read;
            lock (stream)
            {
                read = RandomAccess.Read(stream.SafeFileHandle, buffer[total..], offset + total);
            }
            if (read == 0) throw new EndOfStreamException("The static map file ended during a block read.");
            total += read;
        }
    }

    internal static void ReadExactlyAt(FileStream stream, byte[] buffer, long offset) => ReadExactlyAt(stream, buffer.AsSpan(), offset);

    private void CheckBlockIndex(long blockIndex)
    {
        if ((ulong)blockIndex >= (ulong)BlockCount) throw new ArgumentOutOfRangeException(nameof(blockIndex));
    }

    public void Dispose()
    {
        _index.Dispose();
        _data.Dispose();
    }
}

public static class StaticBlockComparison
{
    public static bool ContentEquals(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        if (left.Length % StaticsMapReader.StaticRecordSize != 0 || right.Length % StaticsMapReader.StaticRecordSize != 0)
            throw new InvalidDataException("Static block data must contain whole 7-byte records.");
        if (left.Length != right.Length) return false;

        var counts = new Dictionary<ulong, int>();
        for (var offset = 0; offset < left.Length; offset += StaticsMapReader.StaticRecordSize)
        {
            var key = RecordKey(left.Slice(offset, StaticsMapReader.StaticRecordSize));
            counts.TryGetValue(key, out var count);
            counts[key] = count + 1;
        }
        for (var offset = 0; offset < right.Length; offset += StaticsMapReader.StaticRecordSize)
        {
            var key = RecordKey(right.Slice(offset, StaticsMapReader.StaticRecordSize));
            if (!counts.TryGetValue(key, out var count)) return false;
            if (count == 1) counts.Remove(key);
            else counts[key] = count - 1;
        }
        return counts.Count == 0;
    }

    private static ulong RecordKey(ReadOnlySpan<byte> record) =>
        BinaryPrimitives.ReadUInt16LittleEndian(record)
        | ((ulong)record[2] << 16)
        | ((ulong)record[3] << 24)
        | ((ulong)record[4] << 32)
        | ((ulong)BinaryPrimitives.ReadUInt16LittleEndian(record[5..]) << 40);
}
