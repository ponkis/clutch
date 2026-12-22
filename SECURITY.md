# Security Policy

## Supported versions

Security fixes are provided for the latest released version of Clutch. Older releases are not maintained.

| Version | Supported |
| --- | --- |
| 0.1.x | :white_check_mark: |
| < 0.1 | :x: |

## Reporting a vulnerability

**Please do not report security vulnerabilities through public GitHub issues, discussions, or pull requests.**

Instead, report them privately through GitHub's private vulnerability reporting:

1. Go to the repository's **Security** tab.
2. Click **Report a vulnerability** (<https://github.com/ponkis/clutch/security/advisories/new>).
3. Provide as much detail as you can (see below).

> If private vulnerability reporting is not yet enabled for the repository, a maintainer can enable it under **Settings → Security → Advanced Security → Private vulnerability reporting**.

Alternatively, you can email the maintainer directly at **ponkis@ponkis.xyz**.

### What to include

- A description of the vulnerability and its impact.
- The Clutch version and build type (Installer, Standalone ZIP, Framework-dependent ZIP, or built from source).
- Your Windows version.
- Steps to reproduce, proof-of-concept, or affected code paths.
- Any suggested remediation, if you have one.

### What to expect

- **Acknowledgement** of your report within a few days.
- An assessment and, where applicable, a coordinated fix and release.
- Credit for the discovery once a fix is public, unless you prefer to remain anonymous.

## Scope notes

- **In scope**:
  - Path traversal, symlink/junction/reparse-point escapes, or short-name alias bypasses in `src/files/` (`Scope`).
  - Authentication bypasses, cookie scoping flaws, open redirects, or throttling bypasses in the 8-digit PIN gate (`src/http.rs`, `src/session.rs`) and LocalSend v2.1 endpoints (`src/localsend.rs`).
  - HTML/XSS injection in the recipient browser page (`src/page.rs`), including via filenames or custom localization packs.
  - Cross-user or cross-session hijacking of the single-instance named pipe (`desktop/Activation.cs`) or COM shell extension (`shell/src/lib.rs`).
  - Denial-of-service vulnerabilities bypassing connection, ZIP, or request-size bounds in `clutch-host`.
- **Known design boundaries (out of scope unless bypassed unexpectedly)**:
  - Browser share links intentionally use local unencrypted HTTP for zero-certificate-friction access on trusted private LANs, as warned in the UI and `README.md`.
  - Sharing a full drive intentionally exposes that drive's readable contents after explicit user confirmation.
