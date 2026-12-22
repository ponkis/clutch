# Clutch

Clutch shares a file, folder or local drive directly from a Windows PC to a browser on the same trusted network. The sender runs a native WinUI 3 app and a small Rust process. The recipient opens a link or scans a QR code. Files stay on the sender's disk until requested.

## Send something

1. Extract the Windows x64 build into a permanent folder and open **Clutch.exe**. Keep the other files beside it.
2. Drop one or more files or folders onto the dashboard, press **Ctrl+V** to paste files, screenshots, or text, use **Files**, **Folder** or **Drive**, or paste a local path with the clipboard button.
3. Choose the connection, expiration and permissions. Select **Create link**. For a test on the sender alone, select **This PC only**.
4. Send the link or show the QR code. With password protection enabled, share the temporary password separately (any username works; `clutch` is displayed by default).
5. Keep the PC awake and Clutch running. Minimize it to continue sharing. Select an active item to retrieve its QR code, link, password, or LocalSend devices. **Stop sharing** revokes that link and interrupts ongoing transfers. Exiting closes all links.

### Right-click sharing

In **Settings › General**, turn on **File Explorer menu**. Clutch registers a native Windows 11 top-level `IExplorerCommand` sparse package (when Windows Developer Mode is enabled, appearing as a single entry in both the modern menu and *Show more options*) or falls back to the classic context menu verb when Developer Mode is off. Right-clicking opens the share composer pre-filled with the saved defaults for that item category (**Folders**, **Images**, **Media**, **Files**, or **Drives**). Enable **Turbo mode** to create and copy the link immediately from Explorer. A full drive still requires confirmation. If the saved IP address disappears, Clutch asks you to select a connection again.

Preferences live in `%LOCALAPPDATA%\Clutch\settings.json`. Active links and passwords live in memory.

### Access

| Option | What the recipient can do |
| --- | --- |
| Read | Browse folders or multi-item batches, preview supported attachments inline, download individual files (with resumable byte ranges), and download folders/batches as streamed ZIPs |
| Read & write | Everything in Read, plus uploading files, creating folders, deleting items via the browser, and receiving files pushed from LocalSend into the shared folder (single folders and drives) |
| Temporary password | Require the generated credentials via HTTP Basic Auth for browser links and as the LocalSend PIN for inbound/download sessions |
| LocalSend | Discover nearby iPhone, Android, macOS, Windows, and Linux devices running LocalSend via UDP multicast (`224.0.0.167:53317`) or direct IP, and push files over TLS-encrypted LocalSend v2.1 |

Files, multi-item batches, and folders all support LocalSend (entire drives use the browser link). Clutch embeds a native TLS-encrypted LocalSend v2.1 server, UDP multicast discovery pinned to the selected adapter, and an outbound push client — requiring no Windows accounts, system SMB shares, or Admin elevation.

## Network and privacy

**Only use this version on a trusted private network.** It uses HTTP. Anyone able to intercept the traffic can read links, credentials and files. An unprotected URL grants access to anyone who can reach the sender and has the link. Use **Read & write** carefully and enable a temporary password whenever writing is allowed on shared networks. Avoid sharing sensitive content, opening public firewall ports or forwarding ports on a router.

Each link binds a separate ephemeral TCP port on the chosen private IPv4 interface or loopback. A private IP alone does not establish trust. Check the adapter, particularly on VPNs and public Wi-Fi. There is no relay, internet rendezvous, NAT traversal, telemetry or cloud storage. Windows Firewall, guest Wi-Fi isolation and changes to the sender's address can block access. If a phone cannot connect, check the devices are on the same trusted network, that the selected address is reachable, and that local policy permits inbound connections to `clutch-host.exe`.

The folder view is live. Newly added items become visible. Hidden, system, dot-prefixed and reparse-point descendants are skipped. A selected file or folder is held open while sharing, which can prevent renaming, deletion and some editors' replacement saves. Stop the link first. A drive can expose personal data across many directories. Prefer the smallest useful selection.

Limits are 24 live links, 48 simultaneous connections and three concurrent ZIPs. Each folder can contain up to 10,000 entries and browsing is limited to 64 levels and 4,096 UTF-8 bytes per relative path. A ZIP supports up to 100,000 members and 16 MiB of combined names. Very large or inaccessible trees, concurrent edits and expired links can interrupt a download. Choose a smaller folder if needed.

## Build on Windows x64

Install stable Rust with the MSVC toolchain, Visual Studio C++ build tools, Windows SDK 10.0.26100, and the .NET 10 SDK. From PowerShell in the repository root, run

```powershell
./scripts/Build.ps1 -Test -Zip
./out/Clutch-win-x64/Clutch.exe
```

The smaller build uses the x64 [.NET 10 runtime](https://dotnet.microsoft.com/download/dotnet/10.0) and [Windows App Runtime 1.8](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads). To bundle the runtimes, use `./scripts/Build.ps1 -Standalone -Zip`. Only the sender needs a Windows runtime. Builds are unsigned.

For host development, run `cargo test --locked` and `cargo clippy --locked --all-targets -- -D warnings`. The integration tests launch real host processes on loopback with disposable fixtures. To open the desktop composer from another program, pass `Clutch.exe --share "C:\Photos"`.

## Code map

* `desktop/` contains C# and XAML, single-instance activation, Explorer registration, preferences and the private process client. All sender controls are native. The Windows App SDK supplies some transitive WebView2 assemblies, but Clutch never creates a WebView.
* `src/control.rs` and `src/session.rs` manage the line-delimited JSON control pipe, random capabilities, QR data, lifetimes and cancellation. There is no remote management API. Losing the parent pipe shuts down the host.
* `src/files/` and `src/files.rs` enforce a common filesystem boundary for browser browsing, uploads, and ZIP downloads. Windows handle checks reject path redirects and short-name aliases.
* `src/http/`, `src/http.rs` and `src/localsend.rs` implement HTTP/1 browser transfers and TLS-encrypted LocalSend v2.1 discovery, push, receive, and download endpoints. `src/page.rs` and `src/guest/` render the recipient page without JavaScript or external assets.

Clutch is available under the [MIT license](LICENSE).
