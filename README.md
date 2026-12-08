# WatchTorrent

WatchTorrent is a BitTorrent video player for **Windows**, **Linux**, and **Android**. It uses libtorrent for downloads and VLC for playback. Each platform has its own interface: the desktop app (Avalonia UI, shared by Windows and Linux) is built for a large window, keyboard, and mouse, and the Android app (.NET MAUI) is built for touch.

Download the **Windows x64** installer, the **Linux x64** installer zip, or the **Android** APK from [GitHub Releases](https://github.com/salimovone/WatchTorrent/releases).

## Features

- **Stream torrents while they download.** Start watching as soon as enough data is available. WatchTorrent prioritizes the pieces needed for playback.
- **Watch together in sync.** Invite a friend and keep playback in sync when either of you plays, pauses, or seeks.
- **Talk while watching.** Use in-app voice calls with a peer-to-peer connection when the network allows it.

### On Windows

- **Desktop layout.** Sidebar navigation and multi-column torrent grids that use the full width of the window.
- **Keyboard and mouse control.** Click to play or pause, double-click for full screen, and scroll to change the volume. Shortcuts are listed below.
- **Picture-in-picture.** Keep the video in a small, resizable window that stays on top of other apps.
- **NVIDIA RTX Video Super Resolution.** Upscale video on supported NVIDIA RTX graphics cards.
- **Uninterrupted downloads.** The computer doesn't go to sleep while downloads are active.

### On Android

- **Touch gestures.** Swipe the left side of the video to change brightness and the right side to change volume. Double-tap the left or right side to skip 10 seconds, and hold to play at 2x speed.
- **Full-screen landscape player.** System bars are hidden while you watch.
- **Picture-in-picture.** Keep watching in a floating window with rewind, play/pause, and forward buttons.
- **HDR output.** Colors and brightness adapt to HDR displays, including Samsung devices.
- **Background downloads.** Downloads can continue with the screen off.
- **Invitation links.** Tap an HTTPS invitation link to open it directly in WatchTorrent.

## Screenshots

### Windows

<p align="center">
  <img src="docs/screenshots/desktop-search.png" width="860" alt="WatchTorrent for Windows showing search results for Big Buck Bunny" />
</p>
<p align="center">
  <img src="docs/screenshots/desktop-details.png" width="425" alt="WatchTorrent for Windows showing torrent details with Watch and Download buttons" />
  <img src="docs/screenshots/desktop-settings.png" width="425" alt="WatchTorrent for Windows Settings page with NVIDIA Super Resolution" />
</p>

### Android

<p align="center">
  <img src="docs/screenshots/android-discover.png" width="230" alt="WatchTorrent Discover screen with trending torrents" />
  <img src="docs/screenshots/android-search.png" width="230" alt="WatchTorrent search results for Big Buck Bunny" />
  <img src="docs/screenshots/android-connection.png" width="230" alt="WatchTorrent Connection screen with invitation options" />
</p>

## Keyboard shortcuts (Windows)

| Key | Action |
| --- | --- |
| `Space` or `K` | Play or pause |
| `←` / `→` or `J` / `L` | Back or forward 10 seconds |
| `↑` / `↓` | Volume up or down |
| `M` | Mute |
| `F` or `F11` | Full screen |
| `P` | Picture-in-picture |
| `N` | Next file |
| `Esc` | Leave full screen or picture-in-picture |

In picture-in-picture, `←` / `→` skip 5 seconds (`Ctrl` skips 10% of the video), `Home` / `End` jump to the start or end, `Shift` + `<` / `>` change the speed, and `Ctrl` + `W` closes the window.

## Getting started

**Watch on your own.** Open **Discover** or **Search**, select a video torrent, and choose **Watch** to start streaming or **Download** to save it. Open **Downloads** to follow progress or return to a video later. Startup time and buffering depend on how quickly peers can supply the pieces you need.

**Watch with a friend.** Install the same WatchTorrent build on both devices. In **Connection**, choose **Send invitation** and share the HTTPS link. Your friend can tap it to open WatchTorrent on Android or paste it into **Enter link**. Choose **Accept invitation** to connect. Once connected, choose **Watch** on a video to send a viewing invitation. The microphone starts muted and asks for permission when first enabled.

Voice and playback controls use a peer-to-peer connection when the network allows it. Invitation setup uses public signaling and STUN services. A paid service or subscription is unnecessary. Some NAT or firewall configurations prevent a direct connection. See [VoiceConnection notes](native/voice/README.md) for implementation and relay details.

## Build from source

The build instructions below use PowerShell on Windows. Run them from the repository root. Install Git, CMake, and the .NET SDK version pinned in [global.json](global.json). The native build script fetches a pinned vcpkg revision and caches its dependencies.

### Windows x64

Install the **Desktop development with C++** workload for Visual Studio 2026, including MSVC x64 and CMake tools. Then run:

```powershell
./scripts/build-native.ps1 -Target Windows
./scripts/build-voice.ps1 -Target Windows
./scripts/build.ps1 -Target Windows
```

Run `WatchTorrent.exe` from `artifacts/windows/`.

The installer uses WiX Toolset v7, which requires accepting the [OSMF EULA](https://wixtoolset.org/osmf/); acceptance is recorded in `WatchTorrent.Installer/Installer.props` (`AcceptEula`). To create the Windows setup executable with WiX, run `./scripts/build.ps1 -Target WindowsInstaller`. The script publishes the app and bundles its runtime and native libraries into the installer in `artifacts/windows-installer/`.

The installer is per-user (`%LOCALAPPDATA%\Programs\WatchTorrent`) and keeps the same WiX `UpgradeCode`, so a newer setup replaces the previous version in place. On the first start after upgrading from a 1.2.x (MAUI/WinUI) build, the Avalonia app copies the old transfers, page cache and settings into `%LOCALAPPDATA%\WatchTorrent` once.

### Android

Install JDK 17, Android SDK Platform 36, Build Tools 36.0.0, NDK 27.2.12479018, and Ninja. Set `JAVA_HOME`, `ANDROID_HOME`, and `ANDROID_NDK_HOME` to the corresponding install directories, or pass the SDK, JDK, and NDK directories through the script parameters.

```powershell
./scripts/build-native.ps1 -Target AndroidArm64
./scripts/build-voice.ps1 -Target Android
./scripts/build.ps1 -Target Android -AndroidRid android-arm64 -RestoreWorkloads
```

The script writes a development-signed APK to `artifacts/android/` for devices running **Android 9 or later**. Install it on a device with the matching architecture. For 32-bit ARM use `AndroidArm` and `android-arm`. For an x64 emulator use `AndroidX64` and `android-x64`.

Opening HTTPS invitations directly requires the APK signing certificate to appear in the site's Android App Links association. When distributing an APK signed with a new certificate, add its SHA-256 fingerprint to the [GitHub Pages deployment](https://github.com/salimovone/salimovone.github.io/blob/main/.well-known/assetlinks.json).

### Linux (Avalonia Desktop)

WatchTorrent includes a native Linux desktop target (`WatchTorrent.Desktop`, powered by Avalonia UI and `LibVLCSharp.Avalonia`). Run the build script on Linux (Ubuntu/Debian/Arch/Fedora or GitHub Actions `ubuntu-latest`) with `cmake`, `git`, `curl`, `unzip`, `python3`, `libssl-dev`, `vlc`, `libvlc-dev`, and the pinned .NET SDK installed:

```bash
chmod +x scripts/build-linux.sh
./scripts/build-linux.sh
```

The script also packages `artifacts/watchtorrent-<version>-linux-x64.zip` (or `-linux-arm64.zip`), which holds the app and `install.sh`. To run the build without installing it, use `./artifacts/linux-x64/run.sh` (or `./artifacts/linux-arm64/run.sh` on ARM64).

On GitHub, the [Linux build workflow](.github/workflows/linux-build.yml) automatically builds `libwatchtorrent_libtorrent.so` and `libvoiceconnection_native.so`, runs `WatchTorrent.EngineTests`, and uploads the zip. When you push a `v*` tag, it also attaches the zip to that GitHub release.

#### Install, update, and uninstall on Linux

Extract the zip and run the installer. It installs for your user and does not need root:

```bash
unzip watchtorrent-1.3.5-linux-x64.zip
bash watchtorrent-1.3.5-linux-x64/install.sh
```

The app is installed to `~/.local/opt/watchtorrent`, and WatchTorrent appears in the application menu. To install for every user under `/opt`, run `sudo bash install.sh --system`. The installer warns you about missing dependencies and offers to install them. VLC (`libvlc`) is required. WebKitGTK 4.1 is optional and is used for Cloudflare-protected sites. On Arch or CachyOS, install both with `sudo pacman -S --needed vlc webkit2gtk-4.1`.

To update, run the `install.sh` from a newer zip, or download and install the latest GitHub release directly:

```bash
~/.local/opt/watchtorrent/install.sh --update
```

An update replaces the app folder as a whole. It does not change your settings (`~/.config/WatchTorrent`), library, or downloads. To uninstall, run `~/.local/opt/watchtorrent/install.sh --uninstall`. Uninstalling keeps your settings and downloads.

To cross-publish only the managed Linux binary from Windows (without Linux `.so` binaries), run:

```powershell
./scripts/build.ps1 -Target Linux -AllowMissingNative
```

### macOS and iOS

I don’t have a Mac to build and test Apple releases. If you have a Mac and Xcode, you can work on Apple builds from source. The iOS target still needs a native VoiceConnection adapter, and macOS needs an app target and native dependencies. [iOS device setup notes](WatchTorrent/Platforms/iOS/README.md)

## Project layout

| Path | Responsibility |
| --- | --- |
| [WatchTorrent.Desktop](WatchTorrent.Desktop/) | Avalonia desktop interface for Windows and Linux, LibVLCSharp player |
| [WatchTorrent](WatchTorrent/) | .NET MAUI interface for Android (and iOS), LibVLCSharp player |
| [WatchTorrent.AppCore](WatchTorrent.AppCore/) | Shared app services: downloads, settings, synchronized playback, voice signaling |
| [WatchTorrent.Core](WatchTorrent.Core/) | Torrent models, magnet parsing, engine contracts, and localization resources |
| [WatchTorrent.Libtorrent](WatchTorrent.Libtorrent/) and [native](native/) | Managed torrent adapter and C++ bridge to libtorrent-rasterbar |
| [TorrentReader](TorrentReader/) | Torrent discovery, search, and details |
| [VoiceConnection](VoiceConnection/) | NTgCalls/WebRTC audio integration for Windows and Android |
| [WatchTorrent.EngineTests](WatchTorrent.EngineTests/) | Engine, streaming, playback, and localization checks |

The torrent engine prioritizes reads around the requested playback position. The player receives verified pieces over a private loopback HTTP endpoint with byte-range support. On a return to cached video, it can drop a stalled input and continue from the new position.

## Tests

Run the managed checks with:

```powershell
./scripts/build.ps1 -Target Tests
```

To include playback checks with the real VLC decoder, supply the directory containing the native VLC libraries:

```powershell
dotnet run --project WatchTorrent.EngineTests -c Release -- --vlc-path "<libvlc-directory>"
```

These checks cover seeking to missing data and returning to cached playback. The Windows native build also runs a local BitTorrent seeder and downloader test.

Third-party components have their own licenses. See the [voice dependency notices](native/voice/THIRD_PARTY_NOTICES.md) for the bundled voice stack.
