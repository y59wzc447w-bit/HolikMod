# HolikLauncher for Linux

Native Linux desktop edition of HolikLauncher.

## Supported target

- Linux x64 (glibc)
- X11 desktops and Wayland desktops through XWayland
- .NET 10 runtime is bundled in the self-contained build
- Java is required to run Minecraft. Leave the Java field empty for automatic detection, or enter the full path to the `java` executable.

## Install

### Debian / Ubuntu / Linux Mint

Download `HolikLauncher-linux-x64.deb` and install it:

```bash
sudo apt install ./HolikLauncher-linux-x64.deb
```

Launch it from the applications menu or run `holiklauncher`.

### Portable archive

Extract `HolikLauncher-linux-x64.tar.gz`, enter the extracted directory and run:

```bash
chmod +x HolikLauncher
./HolikLauncher
```

To install the portable build only for the current user, copy the `launcher/linux/install-user.sh` script next to the extracted files and run it.

## System libraries

On Debian/Ubuntu based systems, install these libraries if the desktop app reports missing native dependencies:

```bash
sudo apt install libx11-6 libice6 libsm6 libfontconfig1
```

## Current feature set

- Microsoft login and offline profile selection
- Minecraft release version selector
- Fabric, Quilt, Forge and NeoForge loader version selection
- Minecraft installation and launch
- HolikMod build selector, install, update and removal
- Fabric API installation for the HolikMod-compatible profile
- RAM, Java path and fullscreen settings
- Persistent account and launcher settings

The first Linux release does not yet include the Windows edition's Modrinth browser, worlds/resource-pack manager, or Windows self-updater. Linux releases are published separately in GitHub Releases.
