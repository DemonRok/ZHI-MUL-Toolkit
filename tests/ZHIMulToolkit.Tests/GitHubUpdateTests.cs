using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;
using ZHIMulToolkit.Core.Updates;

namespace ZHIMulToolkit.Tests;

public sealed class GitHubUpdateTests
{
    [Fact]
    public async Task UpdateCheckerReturnsNewerReleaseOnlyAfterManifestVerification()
    {
        using var key = RSA.Create(2048);
        const string hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var manifest = new SignedUpdateManifest("0.2.0", "v0.2.0", "ZHIMulToolkit.exe", hash);
        var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest);
        var signature = Encoding.UTF8.GetBytes(Convert.ToBase64String(
            key.SignData(manifestBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) + "\n");
        const string releaseJson = """
            {
              "tag_name": "v0.2.0",
              "html_url": "https://github.com/example/ZHIMulToolkit/releases/tag/v0.2.0",
              "draft": false,
              "prerelease": false,
              "assets": [
                { "name": "ZHIMulToolkit.exe", "browser_download_url": "https://github.com/example/ZHIMulToolkit/releases/download/v0.2.0/ZHIMulToolkit.exe" },
                { "name": "SHA256SUMS.txt", "browser_download_url": "https://github.com/example/ZHIMulToolkit/releases/download/v0.2.0/SHA256SUMS.txt" },
                { "name": "update-manifest.json", "browser_download_url": "https://github.com/example/ZHIMulToolkit/releases/download/v0.2.0/update-manifest.json" },
                { "name": "update-manifest.sig", "browser_download_url": "https://github.com/example/ZHIMulToolkit/releases/download/v0.2.0/update-manifest.sig" }
              ]
            }
            """;
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["update-manifest.json"] = manifestBytes,
            ["update-manifest.sig"] = signature,
            ["SHA256SUMS.txt"] = Encoding.UTF8.GetBytes(hash + "  ZHIMulToolkit.exe\n")
        };
        using var client = CreateClient(releaseJson, assets);
        var checker = new UpdateChecker(client, new SignedUpdateManifestVerifier(key.ExportSubjectPublicKeyInfoPem()));

        var update = await checker.CheckAsync("example/ZHIMulToolkit", "0.1.0");

        Assert.NotNull(update);
        Assert.Equal("0.2.0", update.Version.ToString());
        Assert.Equal("v0.2.0", update.TagName);
        Assert.Equal("https://github.com/example/ZHIMulToolkit/releases/download/v0.2.0/ZHIMulToolkit.exe", update.ExecutableUri!.AbsoluteUri);
        Assert.Equal("https://github.com/example/ZHIMulToolkit/releases/download/v0.2.0/SHA256SUMS.txt", update.ChecksumUri!.AbsoluteUri);
        Assert.Equal(hash, update.Sha256);

        assets["SHA256SUMS.txt"] = Encoding.UTF8.GetBytes(new string('f', 64) + "  ZHIMulToolkit.exe\n");
        using var mismatchedClient = CreateClient(releaseJson, assets);
        var mismatchedChecker = new UpdateChecker(mismatchedClient, new SignedUpdateManifestVerifier(key.ExportSubjectPublicKeyInfoPem()));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            mismatchedChecker.CheckAsync("example/ZHIMulToolkit", "0.1.0"));
    }

    [Theory]
    [InlineData("v0.1.0", false, false)]
    [InlineData("v0.2.0-beta.1", false, true)]
    [InlineData("v0.2.0", true, false)]
    public async Task UpdateCheckerIgnoresSameVersionDraftAndPrerelease(string tag, bool draft, bool prerelease)
    {
        var json = $$"""
            {
              "tag_name": "{{tag}}",
              "html_url": "https://github.com/example/ZHIMulToolkit/releases/tag/{{tag}}",
              "draft": {{draft.ToString().ToLowerInvariant()}},
              "prerelease": {{prerelease.ToString().ToLowerInvariant()}},
              "assets": []
            }
            """;
        using var client = CreateClient(json);
        var checker = new UpdateChecker(client);

        var update = await checker.CheckAsync("example/ZHIMulToolkit", "0.1.0");

        Assert.Null(update);
    }

    [Fact]
    public async Task ReleaseClientRejectsNonHttpsReleaseLinks()
    {
        const string json = """
            {
              "tag_name": "v0.2.0",
              "html_url": "http://example.com/release",
              "draft": false,
              "prerelease": false,
              "assets": []
            }
            """;
        using var client = CreateClient(json);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.GetLatestStableReleaseAsync("example/ZHIMulToolkit"));
    }

    private static GitHubReleaseClient CreateClient(string responseBody)
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
        });
        return new GitHubReleaseClient(new HttpClient(handler, disposeHandler: true));
    }

    private static GitHubReleaseClient CreateClient(string releaseJson, IReadOnlyDictionary<string, byte[]> assets)
    {
        var handler = new StubHttpMessageHandler(request =>
        {
            var requestPath = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (requestPath.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                };
            }

            var fileName = Path.GetFileName(requestPath);
            return assets.TryGetValue(fileName, out var content)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        return new GitHubReleaseClient(new HttpClient(handler, disposeHandler: true));
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }
}
