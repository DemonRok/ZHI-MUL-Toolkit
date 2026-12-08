# ZHI MUL Toolkit

## Overview

ZHI MUL Toolkit is a Windows desktop application for comparing Ultima Online MUL maps and creating, inspecting, verifying, applying, and rebasing DIF patches. It is built with C# and Windows Forms. Map processing is kept in a separate library so the file engine can be tested without the interface.

## Features

- Discover map identifiers from MUL and DIF filenames across the selected folders.
- Generate terrain and static DIF patches, including empty static blocks.
- Inspect patch block identifiers, approximate map coordinates, static record counts, file sizes, and validation results; export reports as CSV or text.
- Verify DIF structure and, when the modified MUL files are available, compare the logically patched content with them.
- Apply verified patches to a separate output directory by default. Explicit replacement of the original files creates a dated backup first.
- Rebase patches incrementally (B to C) or as a consolidated patch (A to C), with baseline conflict checks.
- Select standard or custom map dimensions. Generated patch metadata stores SHA-256 baselines separately from standard DIF files.
- Run processing asynchronously with progress reporting and cancellation.
- Check GitHub Releases for stable application updates when a repository is configured at build time.
- Generate a Windows x64 single-file release with an RSA-SHA256 signed update manifest through GitHub Actions.

## Requirements

- Windows 11 x64, or a Windows 10 Enterprise/LTSC version supported by .NET 10.
- Microsoft .NET 10 Desktop Runtime (x64). The application is framework-dependent and does not bundle the runtime.
- Download the runtime from [Microsoft .NET 10 downloads](https://dotnet.microsoft.com/download/dotnet/10.0).

## Download

Download `ZHIMulToolkit.exe` from the repository's GitHub Releases page. Releases include `SHA256SUMS.txt` and an RSA-SHA256 signed update manifest.

## Usage

1. Select the original MUL directory and the modified MUL directory.
2. Select the DIF directory for generated or existing patches and the output directory for merged maps.
3. Select a discovered map identifier, map dimensions, and terrain and/or statics.
4. Run the operations in order: Generate DIF, Inspect DIF, Verify DIF, Apply DIF, then Rebase DIF when needed. Each successful step unlocks the next one.
5. Review the processing log and export the inspection report if needed.

Applying a patch writes merged files to the output directory by default. Enable **Replace original files** only when you intend to replace the selected original files; the application asks for confirmation and keeps a dated backup folder.

## Updates

The application checks for stable GitHub Releases at startup and from the Help menu. Before offering a newer version, it verifies the manifest signature against the public key pinned in the application and checks that the signed hash matches the SHA256SUMS.txt file. The repository is embedded at build time with `-p:GitHubRepository=OWNER/REPOSITORY`. Update checks open the release page; downloading and replacing the running executable are not currently implemented.

The release workflow requires the matching PEM private key as the repository Actions secret `UPDATE_SIGNING_PRIVATE_KEY`. The Toolkit uses its own RSA signing key. Keep the matching private PEM in the local .local-signing folder and add it as the repository Actions secret `UPDATE_SIGNING_PRIVATE_KEY`. GitHub secrets are repository-scoped. Never commit the private key.

## Building from Source

Install the .NET 10 SDK.

```powershell
dotnet restore
dotnet build -c Release
dotnet test -c Release
```

Publish the Windows Forms project as a framework-dependent single-file executable:

```powershell
dotnet publish src/ZHIMulToolkit/ZHIMulToolkit.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:PublishTrimmed=false
```

## License

Licensed under the MIT License. Copyright (c) 2026 DemonRokZHI.

See [LICENSE](LICENSE).
