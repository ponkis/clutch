<div align="center">

# Clutch

<img src="desktop/Assets/ClutchLogo.png" alt="Clutch logo" width="96" height="96">

Direct local file, folder, and drive sharing for Windows — to any browser or LocalSend device on your trusted network.

[![Windows 10/11 x64](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4?logo=windows&logoColor=white)](https://www.microsoft.com/windows)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Rust](https://img.shields.io/badge/Rust-2024-DEA584?logo=rust&logoColor=black)](https://www.rust-lang.org/)
[![CI](https://github.com/ponkis/clutch/actions/workflows/ci.yml/badge.svg)](https://github.com/ponkis/clutch/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

</div>

Clutch pairs a native Windows **WinUI 3** desktop app with a lightweight **Rust** transfer engine (`clutch-host`). Drop files, folders, or drives onto the app — or right-click them in File Explorer — to share a direct LAN link, QR code, or TLS-encrypted **LocalSend v2.1** transfer. Files stay on your disk until requested, with zero cloud relays, accounts, or telemetry.

## Features

- **Direct browser sharing (zero JavaScript)**: Recipients scan a QR code or open a link in any desktop or mobile browser. Supports inline image/video/audio/PDF/text previews, resumable byte-range downloads, and streamed ZIP downloads for folders and multi-item batches.
- **Read & Read & write modes**: Share folders or drives read-only, or enable **Read & write** to let browser recipients upload files, create folders, delete items, and push files from LocalSend straight into the shared folder.
- **8-digit PIN protection**: Enable **8-digit PIN** to guard shares with a cryptographically random 8-digit numeric code. Browser links show a clean zero-JS PIN entry screen backed by an `HttpOnly` session cookie with wrong-PIN lockout throttling; LocalSend transfers enforce the same PIN natively.
- **Built-in LocalSend v2.1**: Discover nearby iPhone, Android, macOS, Windows, and Linux devices via UDP multicast (`224.0.0.167:53317`) or direct IP, and push/receive files over TLS-encrypted LocalSend v2.1. Each app session generates a fresh random dictionary device name ending in `Clutch` (for example, `Swift Falcon Clutch`) instead of exposing your PC's hostname.
- **Windows 11 File Explorer menu & Turbo mode**: Register a native Windows 11 top-level `IExplorerCommand` context menu entry (with automatic classic menu fallback when Developer Mode is off) and optional **Turbo mode** to create and copy links immediately using per-category defaults.
- **Drag-and-drop & Ctrl+V clipboard sharing**: Paste files/folders from Explorer, screenshots, local paths, or plain text snippets directly into the dashboard.
- **Theme, accent colors, and animations**: Choose **System** (default), **Dark**, or **Light** theme; follow your **System** Windows accent color, pick one of 8 preset swatches, or select any custom color with the built-in color picker; and toggle interface animations on or off at any time.
- **Scalable localization**: Bundled in English (default), Spanish, Portuguese (Brazil), French, and Simplified Chinese (Mandarin), translating both the desktop UI and the recipient browser share pages live. Drop custom JSON packs into the translations folder to customize strings or add new languages without rebuilding.

## Requirements

For released builds:

- Windows 10 version 2004 (build 19041) or newer (Windows 11 recommended for Mica and the top-level File Explorer menu).
- **Installer (`setup.exe`)** and **standalone ZIP** bundle both the .NET 10 and Windows App SDK runtimes — no extra downloads required.
- The smaller **framework-dependent ZIP** requires the x64 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) and [Windows App Runtime 1.8](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads).
- Recipients need only a browser or LocalSend — no Clutch installation required.

For contributors building from source:

- Stable Rust with the MSVC toolchain (`rustfmt` and `clippy` components).
- Visual Studio C++ build tools and Windows SDK `10.0.26100`.
- .NET 10 SDK.
- Inno Setup 6 (only when building the Windows installer).

## Install

Download the installer (`Clutch-<version>-win-x64-setup.exe`), standalone portable ZIP, or framework-dependent portable ZIP from [GitHub Releases](https://github.com/ponkis/clutch/releases). Verify downloads against the published `SHA256SUMS.txt`. Builds are unsigned.

## Quick start

1. Launch **Clutch** (installed or extracted into a permanent folder with all companion files beside `Clutch.exe`).
2. Drop one or more files or folders onto the dashboard, press **Ctrl+V** to paste files, screenshots, or text, use **Files**, **Folder**, or **Drive**, or click the path button to enter a local path.
3. Choose the network adapter, expiration time, permissions, **8-digit PIN**, and **LocalSend** options, then select **Create link**. For local testing on the same PC, select **This PC only**.
4. Share the link or QR code. When **8-digit PIN** is enabled, share the 8-digit code separately (the recipient enters it on the browser unlock page or in LocalSend).
5. Keep the PC awake and Clutch running (minimize it to continue sharing). Select any active link to reopen its QR code, PIN, or LocalSend devices. **Stop sharing** immediately revokes that link and cancels in-flight transfers. Exiting closes all links.

### Right-click sharing & Turbo mode

In **Settings → General**, turn on **File Explorer menu**. Clutch registers a native Windows 11 top-level `IExplorerCommand` sparse package (when Windows Developer Mode is enabled, appearing as a single entry in both the modern menu and *Show more options*) or falls back to the classic context menu verb when Developer Mode is off.

Right-clicking opens the share composer pre-filled with the saved defaults for that item category (**Folders**, **Images**, **Media**, **Files**, or **Drives**). Enable **Turbo mode** to create and copy the link immediately from Explorer. Sharing a full drive always asks for confirmation first. If the saved IP address disappears, Clutch prompts you to choose a connection again.

### Access options

| Option | What the recipient can do |
| --- | --- |
| Read | Browse folders or multi-item batches, preview supported attachments inline, download individual files (with resumable byte ranges), and download folders/batches as streamed ZIPs |
| Read & write | Everything in Read, plus uploading files, creating folders, deleting items via the browser, and receiving files pushed from LocalSend into the shared folder (single folders and drives) |
| 8-digit PIN | Require the randomly generated 8-digit PIN on the zero-JS browser unlock page (`HttpOnly` session cookie with wrong-PIN lockout) and as the LocalSend PIN for inbound/download sessions |
| LocalSend | Discover nearby iPhone, Android, macOS, Windows, and Linux devices running LocalSend via UDP multicast (`224.0.0.167:53317`) or direct IP, and push files over TLS-encrypted LocalSend v2.1 using a random `<Adjective> <Noun> Clutch` session device name |

Files, multi-item batches, and folders all support LocalSend (entire drives use the browser link).

## Appearance & customization

Open **Settings → Appearance**:

- **App theme**: Choose **System** (default, follows Windows), **Dark**, or **Light**. The window, Mica backdrop, title bar caption buttons, and dialogs update immediately.
- **Accent color**: Choose **System** (default, follows your Windows accent color), click any of the 8 preset swatches (**Clutch Blue**, **Cobalt**, **Teal**, **Emerald**, **Amber**, **Coral**, **Rose**, **Violet**), or select **Custom color** to mix any color with the built-in color picker. Clutch computes a full contrast-safe accent ramp and updates controls and illustrations live.
- **Animations**: Toggle page transitions, spring physics, and list animations **On** (default) or **Off** immediately.

Open **Settings → About** to inspect the installed version, the current session's random LocalSend device name, active protocols, settings folder shortcut, credits, and third-party notices.

## Interface & web page languages

Open **Settings → General → Language** and choose **English** (default), **Español**, **Français**, **Português (Brasil)**, or **简体中文** (Mandarin, Simplified Chinese). Language changes take effect immediately across both the Clutch desktop interface and shared browser pages (refresh an open browser tab to see the updated language).

### Edit a translation or add a language

Select **Open translations folder** under **Settings → General → Language**. Clutch creates `%LOCALAPPDATA%\Clutch\Languages\` and writes an `en.json.example` reference file containing every translatable key (including `Web.*` keys for the recipient browser page). Changes in this folder survive app updates.

For example, save this UTF-8 file as `es.json` to override just two labels:

```json
{
  "Name": "Español",
  "Strings": {
    "Settings": "Ajustes",
    "Web.PinSubmit": "Abrir"
  }
}
```

Use the same filename as a bundled pack to override individual strings:

| Language | File |
| --- | --- |
| English | [Languages/en.json](Languages/en.json) |
| Español | [Languages/es.json](Languages/es.json) |
| Français | [Languages/fr.json](Languages/fr.json) |
| Português (Brasil) | [Languages/pt-BR.json](Languages/pt-BR.json) |
| 简体中文 | [Languages/zh-Hans.json](Languages/zh-Hans.json) |

To add a brand-new language without rebuilding Clutch, copy `en.json.example` to a new filename such as `it.json` (or `de.json`), set `Name` to the native language label, keep keys on the left, and translate values on the right. Keep placeholders such as `{0}` and `{1}` intact (in any order). Omitted, blank, or invalid placeholder entries safely fall back to the bundled pack or English. Reopen Clutch to pick up newly added files.

To contribute a bundled translation, add the JSON file to [Languages/](Languages/) — the build and test suite automatically bundle and validate new packs.

## Network and privacy

**Only use browser links on a trusted private network.** Browser links use unencrypted HTTP. Anyone able to intercept LAN traffic can read links, PINs, and files. An unprotected URL grants access to anyone on the network who has the link. Use **Read & write** carefully and enable **8-digit PIN** protection whenever writing is allowed on shared networks. Avoid sharing sensitive content, opening public firewall ports, or forwarding ports on a router.

Each link binds a separate ephemeral TCP port on the chosen private IPv4 interface or loopback. There is no relay, internet rendezvous, NAT traversal, telemetry, or cloud storage. Windows Firewall, guest Wi-Fi isolation, and adapter IP changes can block access.

The folder view is live — newly added items become visible. Hidden, system, dot-prefixed, and reparse-point descendants are skipped. A shared file or folder handle is held open while active, which can prevent renaming, deletion, and some editors' replacement saves until the link is stopped.

Limits: 24 live links, 48 simultaneous connections, and 3 concurrent ZIP streams. Each folder supports up to 10,000 entries, 64 nesting levels, and 4,096 UTF-8 bytes per relative path. A ZIP supports up to 100,000 members and 16 MiB of combined entry names.

## Settings storage

Preferences live in:

```text
%LOCALAPPDATA%\Clutch\settings.json
```

Custom/override translation packs live in:

```text
%LOCALAPPDATA%\Clutch\Languages\
```

Active share links, 8-digit PINs, session cookies, and random session device names exist only in memory and are cleared when links stop or Clutch exits.

## Build from source

From PowerShell in the repository root:

```powershell
# Build, run Rust + C# tests, and produce framework-dependent portable build + ZIP
./scripts/Build.ps1 -Test -Zip
./out/Clutch-win-x64/Clutch.exe

# Produce self-contained standalone portable build + ZIP
./scripts/Build.ps1 -Standalone -Zip
```

To open the desktop composer from another program, pass `Clutch.exe --share "C:\Photos"`.

### Build the Windows installer

Install Inno Setup 6 (`winget install JRSoftware.InnoSetup`), build the standalone folder first, and then run:

```powershell
./scripts/Build.ps1 -Standalone
./installer/Build-Installer.ps1
```

The installer is written to `out\installer\Clutch-<version>-win-x64-setup.exe`.

## Testing

Run the Rust host and integration test suite:

```powershell
cargo fmt --check
cargo clippy --locked --all-targets -- -D warnings
cargo test --locked
cargo clippy --manifest-path shell/Cargo.toml --all-targets -- -D warnings
```

Run the headless C# desktop unit test suite (validates all bundled translation packs, placeholder safety, user overrides, preferences migration, accent color ramps/contrast, and share categories):

```powershell
dotnet run --project tests/Clutch.Tests/Clutch.Tests.csproj -c Release
```

GitHub Actions runs all Rust and C# checks on every push and pull request in [.github/workflows/ci.yml](.github/workflows/ci.yml). Before cutting a release, also complete the Windows manual checklist in [SMOKE_TEST.md](SMOKE_TEST.md).

## Versioning and releases

The .NET application version is centralized in [Directory.Build.props](Directory.Build.props) (`VersionPrefix`; Debug builds automatically append `-dev`), and the Rust crate versions live in [Cargo.toml](Cargo.toml) and [shell/Cargo.toml](shell/Cargo.toml). Keep `VersionPrefix` and `Cargo.toml` aligned when bumping versions.

Production releases are built and published automatically by [.github/workflows/release.yml](.github/workflows/release.yml) when a `vX.Y.Z` tag is pushed (or triggered manually via `workflow_dispatch`):

```powershell
git tag v0.1.0
git push origin v0.1.0
```

Or promote `dev` into `main` and tag a release in one step using [scripts/Promote-DevToMain.ps1](scripts/Promote-DevToMain.ps1):

```powershell
./scripts/Promote-DevToMain.ps1 -Release
```

Each GitHub Release attaches:

- `Clutch-<version>-win-x64-setup.exe` (Inno Setup Windows installer)
- `Clutch-<version>-standalone-win-x64.zip` (self-contained portable archive)
- `Clutch-<version>-win-x64.zip` (framework-dependent portable archive)
- `SHA256SUMS.txt` (SHA-256 checksums for all release assets)

## Code map

- `desktop/` — Native WinUI 3 C# and XAML UI, single-instance activation (`Activation.cs`), Explorer menu registration (`ExplorerMenu.cs`), preferences (`Preferences.cs`), accent ramp engine (`AccentPalette.cs`), localization loader (`Localization.cs`), settings/appearance/about views (`Settings.cs`), share flows (`Sharing.cs`), and the private stdio host client (`HostClient.cs`).
- `Languages/` — Editable UTF-8 JSON translation packs (`en.json`, `es.json`, `fr.json`, `pt-BR.json`, `zh-Hans.json`) shared by the desktop UI and recipient web pages.
- `src/` — Rust `clutch-host` transfer engine: control pipe (`control.rs`), session lifetimes/PIN/throttling (`session.rs`), dictionary session device names (`names.rs`), confined filesystem boundary (`files/` & `files.rs`), HTTP/1 browser server & zero-JS PIN cookie auth (`http.rs`, `http/transfers.rs`), localized zero-JS recipient HTML/CSS/SVG (`page.rs`, `guest/`), and TLS LocalSend v2.1 (`localsend.rs`).
- `shell/` — Native Windows 11 `IExplorerCommand` COM shell extension (`clutch_shell.dll`).
- `tests/` — Rust end-to-end host/HTTP/LocalSend integration tests (`tests/host.rs`) and headless C# desktop unit tests (`tests/Clutch.Tests/`).
- `installer/` & `scripts/` — Build automation, third-party notice generation, branch promotion, and Inno Setup packaging.

## License and notices

Clutch is available under the [MIT License](LICENSE). See [NOTICE.md](NOTICE.md) for asset and protocol attribution, [SECURITY.md](SECURITY.md) for reporting vulnerabilities, and [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) for community standards.
