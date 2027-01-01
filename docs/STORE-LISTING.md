# Microsoft Store listing draft — Profile Backup & Restore Manager

Status: DRAFT for owner review. Do not submit until the owner test pass on
the final build and owner-supplied screenshots are ready.

## Title options (trademark caution)

"Chrome" is a Google trademark. Using it as the product's own brand
("Chrome Profile Backup & Restore Manager") risks Store certification
rejection. Nominative use ("for Chrome") describing compatibility is the
safer pattern.

1. **Recommended: `Profile Backup & Restore Manager for Chrome`**
2. `Chrome Profiles Backup & Restore` (higher trademark risk)
3. `Apna Profile Backup for Chrome` (owner brand family: ApnaDesk,
   ApnaRecorder)

Short name / search name: `ChromeProfileBackup`

## Short description (Store "short description", ≤1000 chars)

Back up all your Google Chrome profiles — 10, 50, 100 or more — into one
encrypted package, and restore them on a fresh Windows or another PC with
their original names and avatars in Chrome's profile picker. Live backup
works while Chrome stays open. Everything is processed locally; nothing is
uploaded anywhere.

## Long description

**Profile Backup & Restore Manager for Chrome** is built for people who use
many Chrome profiles — one per Gmail account, client, shop or project — and
need them all back after reinstalling Windows or moving to a new PC, without
copying profile folders by hand.

The app automatically detects every Chrome profile, shows names, avatars,
sizes and health, and lets you select one, many, or all of them. A
pre-backup health check verifies profiles are accessible, counts bookmarks
(local + account), checks destination space, and auto-selects an external
drive or another partition for the backup. Profiles plus the mandatory
Local State registration data go into a single `.cpb` package, encrypted
with AES-256 and your password by default.

**Live backup:** Chrome can stay open while you work. The app takes a
Windows Volume Shadow Copy snapshot (one admin prompt) and copies from the
snapshot, so tabs and profiles are never closed for a backup.

**Restore that actually shows up:** restored profiles are registered in
Chrome properly, so they appear in the profile picker with their original
names and avatars. Restoring onto a PC that already has profiles adds yours
beside the existing ones — nothing is overwritten without your explicit
choice, a safety backup is taken first, and one-click Undo can put the PC
back as it was. Account bookmarks are merged into the local Bookmarks file
so bookmarks show even before you sign in, and old Windows username paths
are rewritten for the new PC automatically.

**Honest limits, stated up front:** saved passwords, cookies and Gmail
sessions are locked by Windows (DPAPI + Chrome app-bound encryption) to the
old Windows user, so you sign in once per profile after restore — history,
bookmarks, extensions, settings and open tabs are restored. The app guides
you through Chrome's official password export/import if you want passwords
moved too. Registry backup is optional and off by default, so incompatible
settings are never restored onto a fresh Windows by accident.

**Private by design:** no telemetry, no account, no cloud. Your profiles
never leave your PC. Free and open source.

## Features (Store feature list)

- Automatic detection of 100+ Chrome profiles with names, avatars, sizes
- Select one, many, or all profiles; search and sort
- Pre-backup health check: accessibility, bookmark counts, disk space
- Auto backup destination: external drive / other partition preferred
- Live backup while Chrome stays open (Volume Shadow Copy snapshot)
- One encrypted `.cpb` package (AES-256, password never stored)
- Restore with original names/avatars in Chrome's profile picker
- Add-as-new restore beside existing profiles; safety backup + Undo
- Account bookmarks merged so bookmarks show without signing in
- Windows username path remapping for a different PC/user
- Backup history with verify, view contents, delete, restore
- Optional registry backup (off by default), separately confirmed restore
- Detailed logs and restore reports; dark and light themes
- Local-only processing — no telemetry, no cloud upload

## Keywords

chrome profile backup, chrome profile restore, backup chrome profiles,
restore chrome profiles, chrome user data backup, profile manager,
browser backup, migrate chrome profiles, new pc chrome, windows reinstall

## System requirements

- Windows 10 version 1809 (64-bit) or later / Windows 11 (64-bit)
- Google Chrome installed (for restore/profile picker)
- Disk space: enough for the backup package on an external drive or
  another partition (recommended); admin prompt once per live backup
  (Volume Shadow Copy snapshot)

## Privacy summary (for Store privacy fields)

The app collects no personal data and transmits nothing. It reads the
user's own Chrome profile folders locally to create/restore backups the
user requests, and stores settings/history/logs locally under
`%LOCALAPPDATA%`. Full policy: PRIVACY.md in the repository (publish the
same text at a public URL for the Store privacy-policy field).

## Screenshots (owner to supply)

1. Dashboard with detected profiles count
2. Detected Profiles grid (names/avatars/sizes, checkboxes)
3. Create Backup with health check + auto destination
4. Restore conflict dialog (Add as new profiles)
5. Restore-complete dialog with bookmark counts + Open in Chrome
6. Backup History

## Submission notes (internal)

- Needs MSIX/Store package with reserved product identity (like
  ApnaRecorder), full-trust desktop app; declare restricted capabilities
  honestly (file access to Chrome User Data chosen by the user, optional
  registry export/import, VSS snapshot via admin helper).
- Store edition must keep the same behaviour; test install from Store
  package on a clean PC before submission.
- Every update after Store launch also goes to the Store (owner rule from
  ApnaDesk).
