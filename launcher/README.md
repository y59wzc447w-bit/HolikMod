# HolikLauncher

Windows x64 launcher for **HolikMod** on Minecraft Java 1.21.11.

## Features

- Microsoft account sign-in through the CmlLib authentication flow.
- Uses the official Minecraft version files and Fabric installer.
- Installs a compatible Fabric Loader (0.19.3 or newer).
- Downloads the latest HolikMod JAR from the project's GitHub Releases.
- Resolves Fabric API from Modrinth for Minecraft 1.21.11. The Graphene browser dependency is bundled in the HolikMod release JAR.
- Verifies published file checksums when available.
- Installs into an isolated folder: `%AppData%\HolikLauncher\game`.
- Lets the player select 2, 4, 6, or 8 GB of RAM.

## Account requirement

HolikLauncher uses Microsoft authentication. A Minecraft Java Edition account with game access is required. It does not provide offline/cracked authentication or bypass Minecraft account ownership.

## Build locally

Install the .NET 10 SDK, then run:

```powershell
dotnet restore launcher/HolikLauncher/HolikLauncher.csproj
dotnet publish launcher/HolikLauncher/HolikLauncher.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o artifacts
```

The executable is written to `artifacts/HolikLauncher.exe`.

## GitHub Actions

The workflow `.github/workflows/launcher-build.yml` builds the Windows executable whenever the `launcher` branch is updated. The published build is available as a downloadable Actions artifact.
