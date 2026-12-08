using System.Security.Cryptography;
using System.Text.Json;

namespace ZHIMulToolkit.Core.Maps;

internal static class DifFileSet
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string MapFile(string directory, string prefix, int mapId) => Path.Combine(directory, $"{prefix}{mapId}.mul");

    public static string MetadataFile(string directory, int mapId, string patchType) =>
        Path.Combine(directory, $"zhimultoolkit-map{mapId}-{patchType}.json");

    public static string MetadataStagingName(int mapId, string patchType) => $"zhimultoolkit-map{mapId}-{patchType}.json";

    public static string GetMetadataPath(string directory, int mapId, string patchType) => MetadataFile(directory, mapId, patchType);

    public static MapPatchMetadata? ReadMetadata(string directory, int mapId, string patchType)
    {
        var path = MetadataFile(directory, mapId, patchType);
        if (!File.Exists(path)) return null;
        var metadata = JsonSerializer.Deserialize<MapPatchMetadata>(File.ReadAllText(path));
        if (metadata is null || metadata.SchemaVersion != 1 || metadata.MapId != mapId ||
            !metadata.PatchType.Equals(patchType, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Patch metadata is invalid: {path}");
        return metadata;
    }

    public static void WriteMetadata(string path, MapPatchMetadata metadata) =>
        File.WriteAllText(path, JsonSerializer.Serialize(metadata, JsonOptions));

    public static string ComputeSha256(string path, CancellationToken cancellationToken = default)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 20];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static string CreateStagingDirectory(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var path = Path.Combine(outputDirectory, $".zhimultoolkit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    public static void Install(string stagingDirectory, string outputDirectory, IReadOnlyList<string> fileNames,
        bool overwriteExisting, string? preserveBackupDirectory = null)
    {
        var backups = new List<(string Target, string Backup)>();
        var installed = new List<string>();
        var preservedBackups = new List<string>();
        try
        {
            foreach (var name in fileNames)
            {
                var target = Path.Combine(outputDirectory, name);
                if (File.Exists(target) && !overwriteExisting)
                    throw new IOException($"Output already exists: {target}. Choose a different directory or confirm replacement.");
            }

            foreach (var name in fileNames)
            {
                var source = Path.Combine(stagingDirectory, name);
                var target = Path.Combine(outputDirectory, name);
                if (File.Exists(target))
                {
                    var backup = Path.Combine(stagingDirectory, $"backup-{backups.Count:D3}-{name}");
                    if (preserveBackupDirectory is not null)
                    {
                        Directory.CreateDirectory(preserveBackupDirectory);
                        var preserved = Path.Combine(preserveBackupDirectory, name);
                        if (File.Exists(preserved)) throw new IOException($"Backup already exists: {preserved}");
                        preservedBackups.Add(preserved);
                        File.Copy(target, preserved);
                    }
                    File.Move(target, backup);
                    backups.Add((target, backup));
                }
                File.Move(source, target);
                installed.Add(target);
            }

            foreach (var backup in backups)
            {
                try { File.Delete(backup.Backup); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch
        {
            foreach (var target in installed.AsEnumerable().Reverse())
            {
                if (File.Exists(target)) File.Delete(target);
            }
            foreach (var backup in backups.AsEnumerable().Reverse())
            {
                if (File.Exists(backup.Backup)) File.Move(backup.Backup, backup.Target);
            }
            foreach (var preserved in preservedBackups)
            {
                if (File.Exists(preserved)) File.Delete(preserved);
            }
            throw;
        }
    }

    public static void DeleteStagingDirectory(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }
}
