# Installation instructions — Chrome Profile Backup & Restore Manager v0.1.5

## Requirements

- Windows 10 (64-bit) or Windows 11 (64-bit)
- Google Chrome installed (for the profiles you want to back up / restore into)
- Enough free disk space for the backup package (external SSD/USB recommended).
  For encrypted backups the temp folder also needs staging space.

No separate .NET installation is needed — the installer contains a
self-contained build.

## Install

1. Download **`ChromeProfileBackup-Setup-v0.1.5.exe`**.
2. Double-click it. It installs per-user (no administrator password needed)
   into `%LOCALAPPDATA%\Programs\ChromeProfileBackupManager`.
3. Optional ticks: desktop shortcut, and ".cpb files open with this app".
4. Finish — the app can launch immediately. Start-menu shortcut is created
   under "Chrome Profile Backup & Restore Manager".

If Windows SmartScreen or Smart App Control warns about the unsigned
installer, that is because v0.1.5 is not code-signed yet. Only continue if
you got the file from a source you trust.

## First run

1. The Dashboard detects Chrome and your profiles automatically
   (`%LOCALAPPDATA%\Google\Chrome\User Data`).
2. Go to **Detected Profiles** — all profiles are ticked by default.
3. **Create Backup**: the destination is auto-selected on an external
   drive or another partition (not the Windows drive); keep encryption ON,
   set a strong password you will remember, run the Pre-Backup Health
   Check, then Start Backup. Live backup (default) lets Chrome stay open —
   approve the one admin (UAC) prompt for the snapshot.
4. Keep the `.cpb` package and its password somewhere safe.

## After reinstalling Windows

1. Install Google Chrome, open it once, then close it completely.
2. Install this app again.
3. **Restore Backup**: open your `.cpb` package, enter the password, tick
   all profiles, keep the default destination and safety backup ON.
   If this is a fresh Windows, **untick** "Same Windows user restore — keep
   backed-up encryption key…" so Chrome creates a fresh key.
4. Start Restore. When it finishes, open Chrome and click the profile icon
   (top-right): your profiles should be listed with their original names.
5. Open each profile and sign in to its Gmail account again (saved sessions
   usually do not survive a Windows reinstall — Windows DPAPI protection).

## Uninstall

Windows Settings → Apps → "Chrome Profile Backup & Restore Manager" →
Uninstall. Your backup packages and Chrome profiles are **not** deleted.
App settings/history/logs remain in `%LOCALAPPDATA%\ChromeProfileBackupManager`
and can be deleted manually.

## Microsoft Store edition

The Store edition (**Profile Backup & Restore Manager for Chrome**) is the
same app packaged as MSIX; Windows signs/updates it, so no SmartScreen
warning. Settings, history and logs live in the same
`%LOCALAPPDATA%\ChromeProfileBackupManager` folder, `.cpb` files open with
the app, and live backup still asks for one admin (UAC) prompt for the
snapshot. Uninstalling from Settings → Apps removes the app only; backup
packages and Chrome profiles are not deleted.
