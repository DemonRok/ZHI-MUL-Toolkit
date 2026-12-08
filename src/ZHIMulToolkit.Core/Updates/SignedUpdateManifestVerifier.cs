using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ZHIMulToolkit.Core.Updates;

public sealed record SignedUpdateManifest(string Version, string TagName, string AssetName, string Sha256);

public sealed class SignedUpdateManifestVerifier
{
    private const int MaximumManifestBytes = 64 * 1024;
    private const int MaximumSignatureBytes = 8 * 1024;
    private readonly string _publicKeyPem;

    public SignedUpdateManifestVerifier(string? publicKeyPem = null)
    {
        _publicKeyPem = publicKeyPem ?? UpdateSigningPublicKey.Pem;
    }

    public SignedUpdateManifest Verify(ReadOnlySpan<byte> manifestBytes, ReadOnlySpan<byte> signatureBytes)
    {
        if (manifestBytes.Length is 0 or > MaximumManifestBytes)
        {
            throw new InvalidDataException("The update manifest is empty or too large.");
        }

        if (signatureBytes.Length is 0 or > MaximumSignatureBytes)
        {
            throw new InvalidDataException("The update manifest signature is empty or too large.");
        }

        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(Encoding.UTF8.GetString(signatureBytes).Trim());
        }
        catch (FormatException exception)
        {
            throw new InvalidDataException("The update manifest signature is not valid Base64.", exception);
        }

        using var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(_publicKeyPem);
        }
        catch (Exception exception) when (exception is ArgumentException or CryptographicException)
        {
            throw new InvalidDataException("The pinned update signing public key is invalid.", exception);
        }

        bool signatureIsValid;
        try
        {
            signatureIsValid = rsa.VerifyData(manifestBytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (CryptographicException exception)
        {
            throw new InvalidDataException("The update manifest signature is malformed.", exception);
        }

        if (!signatureIsValid)
        {
            throw new InvalidDataException("The update manifest signature could not be verified.");
        }

        SignedUpdateManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<SignedUpdateManifest>(manifestBytes);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The signed update manifest is not valid JSON.", exception);
        }

        if (manifest is null ||
            !SemanticVersion.TryParse(manifest.Version, out _) ||
            !SemanticVersion.TryParse(manifest.TagName, out _) ||
            string.IsNullOrWhiteSpace(manifest.AssetName) ||
            manifest.AssetName != Path.GetFileName(manifest.AssetName) ||
            manifest.AssetName.Contains('/') ||
            manifest.AssetName.Contains('\\') ||
            string.IsNullOrWhiteSpace(manifest.Sha256) ||
            manifest.Sha256.Length != 64 ||
            !manifest.Sha256.All(Uri.IsHexDigit))
        {
            throw new InvalidDataException("The signed update manifest contains invalid release metadata.");
        }

        return manifest;
    }
}
