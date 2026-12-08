namespace ZHIMulToolkit.Core.Maps;

public static class DifRebaser
{
    public static IReadOnlyList<string> FindConflicts(MapPatchRequest request, DifRebaseMode mode, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var warnings = new List<string>();
        if (request.PatchTypes.HasFlag(MapPatchTypes.Terrain)) Check("terrain", new[] { ("map", $"map{request.MapId}.mul") });
        if (request.PatchTypes.HasFlag(MapPatchTypes.Statics)) Check("statics", new[] { ("staidx", $"staidx{request.MapId}.mul"), ("statics", $"statics{request.MapId}.mul") });
        return warnings;

        void Check(string patchType, (string Key, string Name)[] files)
        {
            var metadata = DifFileSet.ReadMetadata(request.DiffDirectory, request.MapId, patchType);
            if (metadata is null)
            {
                warnings.Add($"The existing {patchType} patch has no Toolkit baseline metadata; its ancestry cannot be confirmed.");
                return;
            }
            var expectedHashes = mode == DifRebaseMode.Incremental ? metadata.TargetSha256 : metadata.BaselineSha256;
            foreach (var (key, name) in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!expectedHashes.TryGetValue(key, out var expected))
                {
                    warnings.Add($"Existing {patchType} metadata does not contain a {key} hash.");
                    continue;
                }
                var path = Path.Combine(request.OriginalDirectory, name);
                DifGenerator.RequireFile(path);
                if (!DifFileSet.ComputeSha256(path, cancellationToken).Equals(expected, StringComparison.OrdinalIgnoreCase))
                    warnings.Add($"{name} conflicts with the existing {patchType} patch ancestry.");
            }
            if (metadata.PatchSha256 is null)
            {
                warnings.Add($"Existing {patchType} metadata has no patch hashes; patch integrity cannot be confirmed.");
                return;
            }
            var patchFiles = patchType == "terrain"
                ? new[] { ("data", $"mapdif{request.MapId}.mul"), ("lookup", $"mapdifl{request.MapId}.mul") }
                : new[] { ("data", $"stadif{request.MapId}.mul"), ("index", $"stadifi{request.MapId}.mul"), ("lookup", $"stadifl{request.MapId}.mul") };
            foreach (var (key, name) in patchFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!metadata.PatchSha256.TryGetValue(key, out var expected))
                {
                    warnings.Add($"Existing {patchType} metadata has no hash for {name}.");
                    continue;
                }
                var path = Path.Combine(request.DiffDirectory, name);
                DifGenerator.RequireFile(path);
                if (!DifFileSet.ComputeSha256(path, cancellationToken).Equals(expected, StringComparison.OrdinalIgnoreCase))
                    warnings.Add($"{name} has changed since it was generated.");
            }
        }
    }

    public static MapOperationResult Rebase(MapPatchRequest request, DifRebaseMode mode,
        bool overwriteExisting = false, bool allowConflicts = false,
        IProgress<MapOperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var conflicts = FindConflicts(request, mode, cancellationToken);
        if (conflicts.Count > 0 && !allowConflicts)
            throw new InvalidDataException("Rebase conflicts need explicit confirmation: " + string.Join(" ", conflicts));
        var kind = mode == DifRebaseMode.Incremental ? "incremental" : "consolidated";
        return DifGenerator.Generate(request, kind, overwriteExisting, progress, cancellationToken);
    }
}
