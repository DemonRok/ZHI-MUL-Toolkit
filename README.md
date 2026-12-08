# ZHI MUL Toolkit

Windows application for managing Ultima Online MUL maps and terrain/static DIF patches.

## Features

- Generate, inspect, verify, apply, and rebase DIF patches.
- Detect map dimensions or set them manually.
- Apply patches to a separate output folder; replacing source files creates a backup.
- Verify signed update manifests.

## Requirements

- Windows 11 x64 or Windows 10 x64.
- .NET 10 Desktop Runtime (x64).
- [Download the .NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

## Usage

1. Select the original and modified MUL folders, the DIF folder, and the output folder.
2. Select the map, dimensions, and Terrain and/or Statics.
3. Run the steps in order: Generate, Inspect, Verify, Apply. Use Rebase to update an existing patch.

Apply writes merged files to the output folder. Replacing original files creates a dated backup.

## Build

Install the .NET 10 SDK, then run:

```shell
dotnet publish src/ZHIMulToolkit/ZHIMulToolkit.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:PublishTrimmed=false
```

Local builds do not need a signing key. Official GitHub releases require the Actions secret `UPDATE_SIGNING_PRIVATE_KEY`.

## License

MIT. Copyright (c) 2026 DemonRokZHI. See [LICENSE](LICENSE).
