# Chrome Profile Backup & Restore Manager

**Version 0.1.5** · Windows 10 / 11 (64-bit) · C# .NET 8 WinForms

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
- **Live backup — Chrome can stay open (default)** — a Windows Volume
  Shadow Copy snapshot of the User Data volume is taken (one admin/UAC
  prompt; the app itself normally runs without admin) and files are copied
  from the snapshot, point-in-time consistent, while you keep working.
  The snapshot is always deleted afterwards. If the snapshot is unavailable
  or the prompt is declined, you may explicitly confirm a shared-read
  fallback copy (recent data may be missing / a database may be
  inconsistent — the package is marked `live-shared-copy`). Or choose
  **Closed-Chrome backup** for the most consistent result with no admin.
  Restore still requires Chrome closed (Chrome would overwrite restored
  data when it exits).
- **Auto destination drive** — the backup folder is auto-selected on an
  **external/removable drive first, then another partition** of the same
  disk (`<drive>:\ChromeProfileBackups`), never silently on the Windows/
  Chrome drive, where a reinstall or drive failure would take the backup
  with it. A folder you browse/type yourself is never overridden;
  "Auto-select best drive" re-picks on demand.
- **Pre-backup health check** — profiles accessible, incomplete profiles
  flagged, destination drive + free space (same-drive destination warns,
  insufficient space blocks), temp disk space, Chrome-closed check, final
  confirmation summary.
- **One `.cpb` package** — selected profile folders with original directory
  names/structure **plus the mandatory `Local State` file**, a manifest with
  per-file SHA-256 checksums, progress with ETA, safe cancellation, and
  verification after creation. Streaming/Zip64: 50 GB+ packages, low RAM.
- **AES-256 encryption (recommended, on by default)** — password-protected
  package (PBKDF2-HMAC-SHA256, 600,000 iterations, chunked AES-GCM).
  The password is never stored. Unencrypted packages show a strong warning.
- **Restore that registers profiles** — restores profile folders (original
  directory names, or a fresh `Profile N` when added beside existing
  profiles) and *merges* the backed-up `profile.info_cache` registrations
  into the destination `Local State` under the directory each profile was
  restored as (preserving the destination's settings, encryption key and
  existing profiles, never creating duplicates). On a fresh Windows the
  backed-up `Local State` is restored pruned to the selected profiles.
- **Restore beside existing profiles (Add as new, recommended)** — restoring
  on a PC that already has Chrome profiles (e.g. its own logged-in `Default`)
  no longer forces overwrite-or-skip: colliding backup profiles are restored
  under the next free `Profile N` folder with their original name/avatar/
  account, so **existing and restored profiles both appear** in Chrome's
  profile picker and nothing existing is touched. Overwrite and Skip remain
  available as explicit choices; a safety backup of the existing
  `Local State` and any overwritten profiles is created first (default on).
  Nothing is ever overwritten silently.
- **Different Windows username handled** — every Windows has its own
  username (`C:\Users\Isaac PC\...` vs `C:\Users\Ahmed\...`). On restore,
  absolute paths inside profile files are rewritten to the destination
  user's folders (plain, JSON-escaped and forward-slash spellings), so
  download folders and extension paths point at the right PC.
- **No-confusing-duplicates safeguards** — restoring a profile whose account
  or name already exists on this PC (including restoring the same backup
  twice) warns first: add anyway, skip those, or cancel. A backup file name
  that already exists is never overwritten — the new backup gets a
  time-suffixed name. Stale registrations (folder missing) are reported,
  a corrupt destination `Local State` is kept aside as
  `Local State.corrupt-<time>` and rebuilt, and restore space checks include
  the safety backup + temp decrypted package.
- **Undo Last Restore + open-profile check** — one click puts the PC back
  as it was before the last restore (from the safety backup), and the
  restore-complete dialog can open each restored profile directly in Chrome.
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

Saved passwords, cookies and Gmail login sessions are locked by Windows
DPAPI + Chrome app-bound encryption to the **old Windows user account**.
Restoring on a new Windows / another PC cannot unlock them by copying files,
and there is no safe permanent way around that — this app does not extract
passwords or bypass Windows encryption. Expect Chrome to ask you to **sign
in once in each profile**; after that Chrome keeps you signed in. **No data
loss:** history, bookmarks, extensions, settings, profile names/avatars and
open tabs/session are restored. Bookmarks are counted per profile at backup
(local + account separately) and recounted at restore, so the app proves
"128 bookmarks restored" vs "0 bookmarks (none in backup)". Signed-in Chrome
keeps bookmarks in an "Account Bookmarks" file that only shows while signed
in; restore merges it into the local Bookmarks file, so bookmarks show
**without signing in** (Ctrl+Shift+B shows the bar; check
chrome://bookmarks, incl. Other bookmarks). See [PRIVACY.md](PRIVACY.md).

**Official password transfer (optional, per profile):** on the source PC open
`chrome://password-manager/settings` → **Export passwords** (confirm with
your Windows sign-in) and save the CSV somewhere safe; on the destination PC,
in the matching restored profile, open the same page → **Import passwords**
and choose the CSV. ⚠ The CSV is **plain text** — delete it securely right
after importing (and empty the Recycle Bin). If the profile was signed in to
Chrome with sync on, Google Password Manager may already hold its passwords.
Cookies/Gmail sessions cannot be transferred — signing in once per profile is
the supported route. The app's **Login transfer help** button (Dashboard,
About, restore-complete dialog) walks through this.

Also: if you encrypt a backup and forget the password, nobody can open it.
Live backup works with Chrome open; restore needs Chrome closed. The app
never closes Chrome for you.
Everything is processed **locally**; nothing is uploaded anywhere.

## Install

Download `ChromeProfileBackup-Setup-v0.1.5.exe` and run it (per-user install,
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
uploads `ChromeProfileBackup-Setup-v0.1.5.exe` as an artifact.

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

## Microsoft Store build

CI also builds the Store package beside the installer:
`ChromeProfileBackup-Store-v0.1.5.msix` (unsigned, for Partner Centre —
Microsoft signs it; package version 1.1.5.0, app shows 0.1.5) and
`ChromeProfileBackup-Store-TEST-v0.1.5.msix` (self-signed sideload test
package + `.cer`, own PC only). Identity comes from the repository
variables `STORE_IDENTITY_NAME`, `STORE_PUBLISHER`, `STORE_PUBLISHER_NAME`
(Partner Centre → Product identity), falling back to `store/identity.json`.
Logo assets are generated by `scripts/make-store-logos.py`; packaging is
`scripts/build-msix.ps1`. Listing text, step-by-step guide, screenshot
captions and certification notes: [docs/STORE-LISTING.md](docs/STORE-LISTING.md).
Privacy: [PRIVACY.md](PRIVACY.md).
