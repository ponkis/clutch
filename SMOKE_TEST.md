# Clutch Smoke Test

Use this checklist before cutting a release or after changes that touch WinUI 3 views, theme/accent/animation settings, localization, 8-digit PIN authentication, LocalSend, File Explorer integration, or installer packaging.

## Build and automated tests

```powershell
cargo fmt --check
cargo clippy --locked --all-targets -- -D warnings
cargo test --locked
cargo clippy --manifest-path shell/Cargo.toml --all-targets -- -D warnings
dotnet run --project tests/Clutch.Tests/Clutch.Tests.csproj -c Release
./scripts/Build.ps1 -Test -Zip
./scripts/Build.ps1 -Standalone -Zip
./installer/Build-Installer.ps1
```

Confirm all commands exit with code 0 and produce:

- `out/Clutch-win-x64.zip`
- `out/Clutch-standalone-win-x64.zip`
- `out/installer/Clutch-<version>-win-x64-setup.exe`

## App launch and single instance

- Launch `Clutch.exe` from the published folder.
- Confirm the main window opens centered at the medium default (`620 × 680` DIPs, or the last saved size), with Mica backdrop and the Clutch icon in the title bar and taskbar.
- Resize the window smoothly down to minimum (`480 × 540` DIPs) and up to maximum (`820 × 860` DIPs):
  - Confirm Minimize (`—`), Maximize (`□`), and Close (`×`) all appear in the title bar:
    - Clicking **Minimize** (`—`) minimizes Clutch to the taskbar and clicking the taskbar icon restores it cleanly.
    - Clicking **Maximize** (`□`), double-clicking the title bar, or pressing `Win+Up` resizes the window to its current max size (`820 × 860` DIPs, capped to the current monitor work area) without entering fullscreen, and triggering it again restores the previous size.
  - Verify Home, Share Composer (including Custom expiration date/time), Active Share (Browser + LocalSend tabs), and Settings (especially Appearance swatches and About rows) reflow cleanly without clipping, and that the chosen window size persists after restart.
- Launch `Clutch.exe` a second time and confirm the existing window comes to the foreground instead of starting a second instance.
- Run `Clutch.exe --share "C:\Windows\win.ini"` while Clutch is already open and confirm the existing window switches to the share composer pre-filled with that file.

## Appearance: theme, accent color, and animations

- Open **Settings → Appearance**.
- **Theme**: Verify default is **System**. Switch to **Dark**, then **Light**, then back to **System**:
  - Confirm window surface, cards, dividers, secondary text, title bar caption buttons (`—`, `□`, `×`), and confirmation dialogs (`Keep sharing?`, `Share by path`) adapt immediately with readable contrast in both modes.
  - Restart Clutch and verify the chosen theme persists.
- **Accent color**: Verify default is **System**.
  - Select several preset swatches (including **Clutch Blue**, **Emerald**, **Amber**, **Coral**, and **Violet**) and verify buttons, toggle switches, drop-zone gradient/folder illustration, status badges, and active segment tabs tint immediately.
  - Open **Custom color**, pick a very bright color (e.g. `#FFE000`) and a dark color (e.g. `#101840`), click **Apply**, and confirm button/checkmark text contrast stays readable.
  - Click **System** and confirm Windows' native accent color returns immediately.
  - Restart Clutch and confirm the selected accent persists.
- **Animations**: Verify default is **On**.
  - Hover over a truncated file name, long folder path, share URL, LocalSend device name, or narrow breadcrumb for ~1.5 seconds and confirm it smoothly scrolls with soft edge fades, pauses cleanly at the origin, and eases back to rest when the cursor leaves.
  - Toggle **Animations** **Off**: switch between Home, Settings subpages, Composer, Browser/LocalSend tabs, trigger a toast notification, drag a file over the DropZone, copy a link, and hover a truncated label — confirm transitions snap cleanly and truncated text reveals via a native tooltip instead of marquee scrolling.
  - Toggle **Animations** back **On** and verify smooth transitions, spring physics, and hover marquee scrolling return.
  - Restart Clutch and verify persistence.

## Languages and custom translations

- Open **Settings → General → Language**.
- Verify default is **English**.
- Switch live through **Español**, **Français**, **Português (Brasil)**, and **简体中文**:
  - Confirm Home, Settings, Appearance, About, Share Composer, Share Result, and dialogs update immediately without clipping or restarting.
  - Create a PIN-protected share while set to **Español** or **简体中文**, open the browser URL on this PC, and confirm both the zero-JS PIN entry page and the unlocked folder/file page render in the selected language with matching `<html lang="...">`.
- Click **Open translations folder**, verify `%LOCALAPPDATA%\Clutch\Languages\en.json.example` is created, add a temporary `test.json` with `{"Name":"Test","Strings":{"Settings":"Test Settings","Web.PinSubmit":"Open Now"}}`, relaunch Clutch, select **Test**, and verify both desktop and web overrides apply while omitted keys fall back to English. Delete `test.json` and restore **English**.

## 8-digit PIN authentication and throttling

- Create a folder share on **This PC only** with **8-digit PIN** enabled.
- Confirm the Share Result card displays an **8-DIGIT PIN** formatted as `XXXX XXXX` (no username row), the eye button hides/reveals it (`•••• ••••`), and the copy button copies the raw 8 digits without spaces.
- Open the link in a browser:
  - Confirm no browser Basic Auth popup appears; instead, Clutch renders its styled zero-JS **PIN required** HTML page.
  - Enter a wrong PIN and confirm the page shows an invalid PIN alert.
  - Enter the valid 8-digit PIN (also test entering it with a space, e.g. `1234 5678`) and confirm it unlocks and redirects straight to the shared folder without JavaScript.
  - Refresh the page and download a file / ZIP to confirm the `HttpOnly` cookie persists for that share.
  - In a private/incognito window on another share, enter 5 consecutive wrong PINs and confirm the 5th attempt triggers lockout (`429`) with the rate-limit alert.

## Random session device name and LocalSend v2.1

- Open **Settings → About** and note the **Session device name**; confirm it follows `<Adjective> <Noun> Clutch` (3 words ending in `Clutch`, never your Windows computer name).
- Create a share with **LocalSend** enabled on a LAN adapter and switch to the **LocalSend** tab:
  - Confirm the status banner displays `Visible as <same session device name>`.
  - Open LocalSend on a nearby phone/Mac/PC on the same Wi-Fi and confirm Clutch appears under that exact random name.
  - Push a file from Clutch to the peer (and with **Read & write** enabled, send a file from the peer back into the shared folder).
  - Test **Add IP** with a peer's IPv4 address.
- Fully exit and relaunch Clutch, open **Settings → About**, and confirm a fresh random `<Adjective> <Noun> Clutch` name is generated for the new session.

## Core sharing, drag-and-drop, Ctrl+V, and File Explorer

- Drag and drop a single file, a multi-file selection, and a folder onto the DropZone.
- Select supported attachments (image, video, audio, PDF, text/code) and confirm:
  - Compose shows a compact inline preview card + header thumbnail, and clicking **Expand** / **Play** opens the full preview dialog (including playable video/audio via `MediaPlayerElement`, multi-page PDF navigation, and full text snippet) without locking the file on disk.
  - Active Links on Home show full-height icon/thumbnail badges matching the text height, and Active Share shows a thumbnail + preview button in the header card.
  - LocalSend tab shows the Wi-Fi icon filling the vertical height of the status text, and **Refresh** / **Add IP** / **Settings → Network** refresh & randomize use the global top `ProgressBar` and inline `ProgressRing`s (no scanning toast) tied to real host loading completion.
  - Input fields enforce live sanitization and constraints: **Add IP** restricts strictly to IPv4[:port] (max 21 chars), **Receiver PIN** strips control chars (max 32 chars), **Share by path** strips invalid path chars/quotes and validates rooted local paths, **Device name** strips control chars (max 64 chars), and web **PIN** / **New folder** enforce numeric/valid filename rules.
- Press **Ctrl+V** on Home with: copied files in Explorer, a screenshot on the clipboard, and plain text on the clipboard — confirm each opens the composer cleanly and temporary clipboard files are cleaned up when stopped or cancelled.
- Verify **Read** vs **Read & write** in a browser: inline preview (image, PDF, text), single download, ZIP download, multipart upload, create folder, and delete item.
- In **Settings → General**, enable **File Explorer menu**, right-click a file and a multi-file selection in Explorer, and verify **Share with Clutch** opens Clutch pre-filled. Test **Turbo mode** on a file (copies link automatically) and on a drive (still asks for confirmation).

## About / Credits, system tray, and clean exit

- Open **Settings → About** and verify the Clutch logo, version badge, description, session device name, protocols, runtime info, **Open folder**, **GitHub**, **Report an issue**, **Third-party notices**, and **MIT License** buttons all work cleanly.
- With **Settings → General → Close to system tray** set to **Off** (default):
  - Confirm no tray icon is shown while the window is open, and closing (`×`) with no active links exits cleanly.
  - While at least one link is active, click `×` and confirm the **Keep sharing?** dialog offers **Minimize**, **Stop and exit**, and **Cancel**.
- Enable **Settings → General → Close to system tray**:
  - Click `×` and confirm Clutch hides to the system tray (the tray icon appears only while hidden, with its tooltip reflecting any active links) and any active links keep serving.
  - Right-click the tray icon and verify the native Windows context menu displays the **Clutch** icon and bold name, **Turbo mode** (checked when active), **Settings**, and **Exit**, following Windows/Clutch dark and light themes and active language.
  - Click **Clutch** in the tray menu and confirm Clutch restores to the foreground; hide back to tray and click **Settings** to confirm Clutch restores directly to Settings.
  - Hide back to tray and toggle **Turbo mode** from the tray menu: turning **On** surfaces the existing **Enable Turbo mode?** confirmation dialog and returns Clutch to the tray afterward; turning **Off** updates silently while staying in the tray and syncs with the status bar and Settings toggle.
  - Right-click the tray icon and click **Exit** (test both with 0 active links and with 1+ active links): confirm Clutch's confirmation dialog appears, **Cancel** returns Clutch to the tray, and **Exit** / **Stop and exit** cleanly terminates Clutch and removes the tray icon.
  - Click the tray icon (or relaunch `Clutch.exe` / share from Explorer) and confirm Clutch restores to the foreground and removes the tray icon.
  - Launch `Clutch.exe --startup` (with **Close to system tray** both Off and On) and confirm Clutch starts directly in the system tray without flashing a window or taskbar entry, supports the tray menu immediately, and surfaces cleanly when clicked in the tray, relaunched, or invoked via Explorer.

## Updates and auto-updates

- Open **Settings → Updates** and verify the current version card and three cascading toggles (**Check for updates automatically**, **Download updates in the background**, **Install updates on next launch**) default to **On**, and disabling a parent toggle disables its dependent child toggles.
- Click **Check for updates** (also verify clicking the version pill in **Settings → About**):
  - When up to date, confirm the **No updates found** dialog reports the running version cleanly.
  - When a newer GitHub Release exists, confirm the prompt warns about closing Clutch (and mentions active links if any are live), shows live download progress with a working **Cancel** button, and offers **Retry** on interrupted downloads.
- Verify background updates trigger native Windows desktop notifications (update available, live download progress, update ready with **Install update** action, and deduplicated offline/error alerts) and that the bottom status bar and tray context menu surface a staged update when ready.
- On an Inno-installed Release copy with a staged update and all three auto-update toggles enabled:
  - Relaunch `Clutch.exe` (and separately `Clutch.exe --startup`) and confirm the verified setup runs silently (`/VERYSILENT /NORESTART /CLUTCHRESTART=app|tray`), restarts Clutch cleanly in the expected mode (window vs. system tray), and shows the **Update installed** dialog with a **What's new?** GitHub compare link when opened.
  - Verify portable ZIP copies and Debug builds never run silent auto-install on launch.

## Installer verification

- Run `Clutch-<version>-win-x64-setup.exe` on a clean folder (per-user install without admin elevation, and optionally all-users).
- Confirm Start Menu shortcut launches Clutch cleanly, all 5 languages are present under `Languages\`, and **Uninstall** removes the application cleanly without leaving stale `Clutch.Share` Explorer context menu keys or `AppUserModelId\ponkis.Clutch` registry entries.
