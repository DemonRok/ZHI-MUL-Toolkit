using System.Text;

namespace ZHIMulToolkit.Core.Updates;

public sealed record AvailableUpdate(
    SemanticVersion Version,
    string TagName,
    Uri ReleaseUri,
    Uri? ExecutableUri,
    Uri? ChecksumUri,
    string Sha256);

public sealed class UpdateChecker(
    GitHubReleaseClient releaseClient,
    SignedUpdateManifestVerifier? manifestVerifier = null)
{
    public async Task<AvailableUpdate?> CheckAsync(
        string repository,
        string installedVersionText,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(releaseClient);
        var installedVersion = SemanticVersion.Parse(installedVersionText);
        var release = await releaseClient.GetLatestStableReleaseAsync(repository, cancellationToken).ConfigureAwait(false);
        if (release.IsDraft || release.IsPrerelease)
        {
            return null;
        }

        var releaseVersion = SemanticVersion.Parse(release.TagName);
        if (releaseVersion.CompareTo(installedVersion) <= 0)
        {
            return null;
        }

        var executable = release.Assets.FirstOrDefault(asset => string.Equals(asset.Name, "ZHIMulToolkit.exe", StringComparison.OrdinalIgnoreCase));
        var checksum = release.Assets.FirstOrDefault(asset => string.Equals(asset.Name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));
        var manifestAsset = release.Assets.FirstOrDefault(asset => string.Equals(asset.Name, "update-manifest.json", StringComparison.OrdinalIgnoreCase));
        var signatureAsset = release.Assets.FirstOrDefault(asset => string.Equals(asset.Name, "update-manifest.sig", StringComparison.OrdinalIgnoreCase));
        if (executable is null || checksum is null || manifestAsset is null || signatureAsset is null)
        {
            throw new InvalidDataException("The release is missing its executable, checksum, or signed update manifest.");
        }

        var manifestBytes = await releaseClient.DownloadAssetAsync(manifestAsset.DownloadUri, cancellationToken).ConfigureAwait(false);
        var signatureBytes = await releaseClient.DownloadAssetAsync(signatureAsset.DownloadUri, cancellationToken).ConfigureAwait(false);
        var verifier = manifestVerifier ?? new SignedUpdateManifestVerifier();
        var manifest = verifier.Verify(manifestBytes, signatureBytes);
        if (!string.Equals(manifest.TagName, release.TagName, StringComparison.Ordinal) ||
            !string.Equals(manifest.Version, releaseVersion.ToString(), StringComparison.Ordinal) ||
            !string.Equals(manifest.AssetName, executable.Name, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The signed update manifest does not match the GitHub release.");
        }

        var checksumBytes = await releaseClient.DownloadAssetAsync(checksum.DownloadUri, cancellationToken).ConfigureAwait(false);
        var checksumText = Encoding.UTF8.GetString(checksumBytes);
        var checksumHash = Sha256Checksum.ReadExpectedHash(checksumText, manifest.AssetName);
        if (!string.Equals(checksumHash, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The signed SHA-256 hash does not match the release checksum file.");
        }

        return new AvailableUpdate(releaseVersion, release.TagName, release.ReleaseUri, executable.DownloadUri, checksum.DownloadUri, manifest.Sha256);
    }
}
