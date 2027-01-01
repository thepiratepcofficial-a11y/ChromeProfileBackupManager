# Chrome Profile Backup & Restore Manager

**Version 0.1.0** · Windows 10 / 11 (64-bit) · C# .NET 8 WinForms

Back up **100+ Google Chrome profiles** into one package and restore them on a
fresh Windows installation so every profile appears in Chrome's profile picker
with its original name and avatar. Built for people who run many Chrome
profiles (different Gmail accounts) and reinstall Windows.

## What it does

- **Automatic detection** — reads `%LOCALAPPDATA%\Google\Chrome\User Data` and
  the `Local State` file (`profile.info_cache`) to list every profile:
  `Default`, `Profile 1`, `Profile 2`, … with name, account e-mail, avatar,
  size, last-modified and health. System folders (Crashpad, ShaderCache, …)
  are excluded. No profile-count limit.
- **Select one, many, or all** — search, sort by name/size, Select All /
  Deselect All, detected/selected/estimated-size counts.
- **Pre-backup health check** — profiles accessible, incomplete profiles
  flagged, destination + temp disk space, Chrome-closed check, final
  confirmation summary.
- **One `.cpb` package** — selected profile folders with original directory
  names/structure **plus the mandatory `Local State` file**, a manifest with
  per-file SHA-256 checksums, progress with ETA, safe cancellation, and
  verification after creation. Streaming/Zip64: 50 GB+ packages, low RAM.
- **AES-256 encryption (recommended, on by default)** — password-protected
  package (PBKDF2-HMAC-SHA256, 600,000 iterations, chunked AES-GCM).
  The password is never stored. Unencrypted packages show a strong warning.
- **Restore that registers profiles** — restores original folders and
  *merges* the backed-up `profile.info_cache` registrations into the
  destination `Local State` (preserving the destination's settings and
  encryption key, never creating duplicates). On a fresh Windows the backed-up
  `Local State` is restored pruned to the selected profiles.
- **No silent overwrites** — existing profile folders require an explicit
  Skip/Overwrite choice; a safety backup of the existing `Local State` and
  overwritten profiles is created first (default on).
- **Backup History** — list packages, open location, verify (full checksum),
  view contents, delete, restore.
- **Optional registry module (off by default)** — Chrome User Data + Local
  State are the mandatory backup; Chrome registry keys can optionally be
  exported into the package and restored later with separate confirmation,
  safety export, and policy keys skipped unless separately ticked.
- **Settings** — default folders, encryption/cache/registry defaults,
  compression, verification level, temp/log folders, auto naming, dark/light
  theme (dark purple default).

## Honest limits (DPAPI)

Saved passwords, cookies and Gmail login sessions are protected by Windows
DPAPI. Restoring on a **different Windows installation** may make them
undecryptable — this app preserves the files exactly, but you should expect to
**sign in to each Gmail account again manually**. History, bookmarks,
extensions, settings and profile names/avatars are preserved as files.

Also: if you encrypt a backup and forget the password, nobody can open it.
Close Chrome before backup/restore — the app never closes Chrome for you.
Everything is processed **locally**; nothing is uploaded anywhere.

## Install

Download `ChromeProfileBackup-Setup-v0.1.0.exe` and run it (per-user install,
no administrator needed). See [INSTALL.md](INSTALL.md).
Unsigned builds may trigger a Windows SmartScreen / Smart App Control warning
until the app is code-signed — only install builds you trust.

## Build from source

Requirements: .NET 8 SDK. On Windows:

```powershell
dotnet run --project tests/ChromeProfileBackup.Tests -c Release
dotnet publish src/ChromeProfileBackup.App -c Release -r win-x64 --self-contained true -o publish
# then compile installer\ChromeProfileBackup.iss with Inno Setup 6
```

CI (`.github/workflows/build.yml`, windows-latest) runs the Core tests,
publishes the self-contained app, compiles the Inno Setup installer and
uploads `ChromeProfileBackup-Setup-v0.1.0.exe` as an artifact.

## Layout

```
src/ChromeProfileBackup.Core/   detection, Local State merge, .cpb package,
                                encryption, backup/restore engines, health check
src/ChromeProfileBackup.App/    WinForms UI + Windows registry module
tests/ChromeProfileBackup.Tests console tests (100-profile fixture)
installer/                      Inno Setup script
docs/                           PACKAGE-FORMAT.md, USER-MANUAL.md, TESTING.md
```

## Docs

- [User manual](docs/USER-MANUAL.md)
- [Backup package format](docs/PACKAGE-FORMAT.md)
- [Testing guide](docs/TESTING.md)

Not affiliated with Google. "Chrome" is a trademark of Google LLC; this app
only reads/writes the local Chrome profile data of the signed-in Windows user.
