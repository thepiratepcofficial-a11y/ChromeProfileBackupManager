# Privacy policy — Chrome Profile Backup & Restore Manager

Last updated: 2027-01-01 · Applies to version 0.1.5 and later.

## The short version

Your Chrome profile data never leaves your PC. This app has **no telemetry,
no analytics, no advertising, no account, and no cloud upload**. Everything —
detection, backup, encryption, restore, verification — happens locally on
your Windows PC.

## What the app reads

- Your Google Chrome **User Data** folder (by default
  `%LOCALAPPDATA%\Google\Chrome\User Data`), including the mandatory
  **Local State** file, to detect profiles (names, avatars, sizes) and to
  back up the profiles you select: history, bookmarks (including account
  bookmarks, merged on restore so they show without sign-in), extensions and
  their settings, preferences, sessions/open tabs, cookies and saved-password
  files exactly as Chrome stored them.
- Optionally, only if you tick the box (off by default), Chrome-related
  **Windows registry keys**, exported into the backup package. Registry
  restore is a separate, explicitly confirmed step; managed policy keys are
  skipped unless you separately opt in.
- Drive information (letters, free space) to auto-select a backup
  destination on an external drive or another partition.

## What the app writes

- One backup package (`.cpb`) in the folder you choose. Encryption with a
  password (AES-256) is on by default and strongly recommended, because a
  backup contains sensitive browsing data. **Your backup password is never
  stored anywhere** — not in the package, not in settings, not in logs. If
  you forget it, the backup cannot be opened.
- Local app data under `%LOCALAPPDATA%\ChromeProfileBackupManager`:
  settings, backup history (file names, dates, sizes, paths), logs and
  restore/undo records. Logs contain profile names and file paths from your
  own PC; they are never sent anywhere.
- On restore: the restored profile folders and merged Local State
  registration at the destination you confirm, plus a safety backup of what
  was there before (on by default) so the restore can be undone.
- Temporary files during encrypted backup/restore, deleted afterwards.

## What the app never does

- Never uploads profile data, backups, logs or usage data to any server.
- Never closes or kills Chrome for you. Live backup uses a Windows Volume
  Shadow Copy snapshot (one admin prompt) so Chrome can stay open; restore
  asks you to close Chrome first.
- Never extracts saved passwords or bypasses Windows DPAPI / Chrome
  app-bound encryption. Saved passwords, cookies and Gmail sessions are
  locked to the old Windows user and cannot be unlocked on a new PC by
  copying files; you sign in once per profile, or use Chrome's official
  password export/import (CSV) — the app explains how and warns you to
  delete the plain-text CSV afterwards.
- Never overwrites existing profiles, registry entries or backup files
  without your explicit confirmation.

## Your responsibility

A backup package contains sensitive data. Keep it encrypted, store it
somewhere safe (external drive recommended), and remember the password.
Anyone who gets an unencrypted package — or the encrypted package plus its
password — can read the profile data inside it.

## Contact

Questions: open an issue on the project repository,
<https://github.com/thepiratepcofficial-a11y/ChromeProfileBackupManager>.
