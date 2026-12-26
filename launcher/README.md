# HolikLauncher

Windows x64 launcher for **HolikMod** on Minecraft Java 1.21.11.

## Features

- Microsoft account sign-in through the CmlLib authentication flow for online-mode servers and Realms.
- Optional offline profile with a selectable 3–16 character nickname. Use it only on servers whose owner has configured `online-mode=false`, such as your own local test server.
- An offline profile is not authenticated by Microsoft and cannot join online-mode servers or Realms. Those servers reject offline sessions.
- Offline-mode servers do not verify player identity. Another person may be able to join using the same nickname, so only use this mode on trusted servers you own or administer.
- Uses the official Minecraft version files and Fabric installer.
- Installs a compatible Fabric Loader (0.19.3 or newer).
- Downloads the latest HolikMod JAR from the project's GitHub Releases.
- Includes a built-in Modrinth catalog for searching, installing, and removing Fabric mods compatible with Minecraft 1.21.11.
- Loads up to 100 mods per page, with a Show More button to continue through all matching results.
- Supports sorting by popularity, relevance, newest, recently updated, and followers.
- Installs required Modrinth dependencies automatically and verifies downloaded JAR hashes.
- Protects the HolikMod and Fabric API files from accidental removal. The Graphene browser dependency is bundled in the HolikMod release JAR.
- Verifies published file checksums when available.
- Installs into an isolated folder: `%AppData%\HolikLauncher\game`.
- Lets the player select 2, 4, 6, or 8 GB of RAM.
- Supports cancelling installation and downloads.\n- Automatically checks for HolikLauncher updates on startup and provides a manual check button.\n- Downloads updates from dedicated HolikLauncher GitHub Releases, verifies the EXE with SHA-256, then replaces and restarts the launcher safely.
- Lists installed JAR mods from the launcher's isolated mods folder.

## Account modes

Choose **Microsoft** for servers with `online-mode=true` and Realms.

Choose **Оффлайн-профиль** only when connecting to a server configured by its owner with `online-mode=false`. The launcher cannot reliably detect a remote server's setting before joining; if you try to join an online-mode server with an offline profile, the server will reject the connection. The launcher does not change server settings.

## Build locally

Install the .NET 10 SDK, then run:

```powershell
dotnet restore launcher/HolikLauncher/HolikLauncher.csproj
dotnet publish launcher/HolikLauncher/HolikLauncher.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o artifacts
```

The executable is written to `artifacts/HolikLauncher.exe`.

## GitHub Actions

The workflow `.github/workflows/launcher-build.yml` builds the Windows executable whenever the `launcher` branch is updated. Each build receives a version number and is published as a dedicated `holiklauncher-v*` GitHub Release as well as an Actions artifact. Launcher releases are kept separate from HolikMod mod releases.

The offline profile does not sign in to Microsoft, and the launcher never attempts to change a server's authentication configuration.
