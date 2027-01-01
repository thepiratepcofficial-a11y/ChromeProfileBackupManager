# User manual — Chrome Profile Backup & Restore Manager v0.1.5

## The one job this app is built for

You have 10, 50, 100+ Chrome profiles. Before reinstalling Windows you back
them all up in **one operation** into one `.cpb` package (external SSD).
After reinstalling Windows + Chrome + this app, you restore the package and
**all profiles appear in Chrome's profile picker with their original names**.
You then open each profile and sign in to its Gmail account again.

> Saved passwords / cookies / Gmail sessions are locked by Windows (DPAPI +
> Chrome app-bound encryption) to the old Windows user and cannot be unlocked
> on a new Windows/PC by copying files. Chrome will ask you to sign in again
> — expected, and **no data loss**: history, bookmarks, extensions, settings
> and open tabs are restored. See "Login transfer help" below.

## Dashboard

Shows Chrome install status/version, detected profile count, total profile
size, last backup date and known packages. **Refresh detection** re-scans.

## Detected Profiles

Every profile found in Chrome's User Data folder: avatar (Google profile
picture when present, otherwise a coloured initial), name, directory
(`Default`, `Profile 1`, …), account e-mail, size, last modified, health.

- All profiles are ticked by default.
- Search by name/e-mail/folder; sort by profile order, name or size.
- **Select All / Deselect All / Refresh**.
- Health: `OK`, `Incomplete` (e.g. missing Preferences/Bookmarks/History —
  hover for details), `Missing folder`, `Not accessible`. Incomplete profiles
  are still backed up exactly as they are; the health check warns you.

## Create Backup

1. **Backup mode:** **Live backup (default)** — Chrome can stay open with
   your work/tabs untouched. The app takes a Windows Volume Shadow Copy
   snapshot (one admin/UAC prompt; approve it) and copies from the
   snapshot, then deletes the snapshot. If you decline the prompt or the
   snapshot fails, the app asks before using a shared-read fallback copy —
   very recent history/tabs may be missing and a database could be
   inconsistent; the package is marked `live-shared-copy` in its manifest.
   **Closed-Chrome backup** is the most consistent and needs no admin, but
   Chrome must be fully closed. The app never closes Chrome for you.
2. Destination folder is **auto-selected**: an external/removable drive
   first, otherwise another partition of your disk
   (`<drive>:\ChromeProfileBackups`) — a backup on the Windows/Chrome
   drive (`C:`) can be lost with a Windows reinstall or drive failure.
   The note under the folder shows which drive was picked and its free
   space. Plug in an external drive and press **Auto-select best drive**
   to re-pick, or **Browse…**/type your own folder — a folder you choose
   yourself is never overridden. File name is auto-named
   `Chrome_Backup_YYYY_MM_DD.cpb` by default. If a backup with that name
   already exists it is **never overwritten** — the new backup is saved
   with a time suffix instead and the app tells you the final name.
3. **Encryption ON (recommended):** set a password (min 8 characters) and
   confirm it. The password is never stored; forgetting it means the backup
   can never be opened. Turning encryption off shows a warning — the package
   would contain cookies/history/password files readable by anyone.
4. **Include cache** is off by default: cache folders are regenerable and can
   be many GB. Tick only if you really want them.
5. **Registry keys** tick is **off by default and optional**. Profiles do not
   live in the registry; `Local State` + profile folders are always backed
   up. Only tick registry backup if you specifically want Chrome's registry
   settings carried over (they can be incompatible on a fresh Windows).
6. Compression and verify-after-backup levels (Optimal + Quick recommended;
   Full verifies every file checksum).
7. **Run Pre-Backup Health Check** — accessible profiles, incomplete list,
   destination drive + free space (same drive as Windows/Chrome = warning;
   not enough space = backup blocked), temp space for encryption,
   Chrome-closed check.
8. **Start Backup** → confirm the summary. Progress shows current profile,
   files/bytes, percentage and ETA. **Cancel** is safe: the partial package
   is removed and Chrome data is untouched.
9. Files that cannot be read are listed in the log and the package is marked
   **incomplete** — nothing is silently skipped. A detailed log file is saved
   (Settings → log folder).

## Restore Backup

1. Install Chrome, open it once, **close it completely** — including the
   background/tray icon (system tray ^ arrow → right-click Chrome → Exit),
   because Chrome can keep running with no window open.
2. Choose the `.cpb` package, enter its password if encrypted, click
   **Open / Inspect**. The package's profiles are listed with names,
   accounts and sizes; invalid/corrupt packages and wrong passwords give a
   clear error and change nothing.
3. Tick profiles (all ticked by default) and check the destination
   (default: `%LOCALAPPDATA%\Google\Chrome\User Data`).
4. Options:
   - **Safety backup (recommended, on):** copies the existing `Local State`
     and any profile folders that would be overwritten into a timestamped
     `ChromeProfileSafetyBackup_...` folder first. It contains sensitive
     data — keep it private or delete it after a good restore.
   - **Same Windows user / keep encryption key:** tick when restoring on the
     same Windows user. **Untick on a fresh Windows** so Chrome creates a
     fresh encryption key for new passwords.
   - **Verify every restored file checksum:** slower, safest.
   - **Registry restore (optional):** only if the package contains registry
     keys. Separate confirmation; existing keys are safety-exported first;
     policy keys are skipped unless separately ticked (managed settings
     warning); HKLM keys need "Run as administrator". Registry failure never
     fails the profile restore.
5. If this PC already has profiles with the same folder names as the backup
   (very common — e.g. both PCs have `Default` and `Profile 1`), a dialog
   asks what to do. **Add as new profiles (recommended, pre-selected):**
   existing profiles stay exactly as they are, restored profiles are added
   beside them in the next free `Profile N` folders with their original
   names — both appear in Chrome's profile picker. The dialog previews the
   exact mapping (e.g. `Default → Profile 2`). The alternatives are
   **Overwrite existing** (⚠ replaces this PC's profiles; safety backup
   first if ticked) and **Skip existing** (those backup profiles are not
   restored). Nothing is overwritten silently, and Cancel restores nothing.
6. If a backed-up profile's **account or name already exists on this PC**
   (including restoring the same backup twice), a warning asks: add anyway,
   skip those, or cancel — so you do not end up with confusing duplicate
   profiles in the picker.
7. **Start Restore.** Progress + a full restore report/log are shown,
   including the original → restored folder mapping, exactly what was done
   to `Local State`, and how many old Windows-user paths were updated.
   **Every Windows has its own username** (`C:\Users\Isaac PC` vs
   `C:\Users\Ahmed`): absolute paths inside restored profiles are rewritten
   to this PC's user folders automatically. A corrupt destination
   `Local State` is kept aside as `Local State.corrupt-<time>` and rebuilt;
   stale registrations (folder missing) are reported, not deleted. Space is
   checked for profiles + safety backup + temp decrypted package together.
8. The restore-complete dialog lists **every restored profile** (scrollable,
   100+ safe) with an **Open in Chrome** button each, plus **Login transfer
   help** and **Open Password Manager** buttons; its Close button is always
   visible at the bottom. Or open Chrome → profile icon (top-right) → your
   profiles should be listed with original names/avatars. Chrome will ask
   you to sign in again (see below) — your open tabs/session come back via
   Chrome's restore prompt.
9. Changed your mind? **Undo Last Restore** (Restore page, Chrome closed)
   removes the profiles that restore added and puts back the previous
   `Local State` and any overwritten profiles from the safety backup.

## Backup History

Packages this app created or opened on this PC: file, date, profiles, size,
encrypted?, verified?, location.
**Open Location / Verify Backup** (full checksum) **/ View Contents /
Restore Backup / Delete Backup** (deletes only the package file, after
confirmation — Chrome profiles are never touched).

## Settings

Default backup folder, auto-select backup drive (external/other partition,
on by default; never overrides a folder you chose), default restore
destination, custom Chrome User Data path (portable Chrome / another
Windows user; empty = auto-detect), temp folder (encryption staging), log
folder, encryption/cache/registry defaults, auto naming, compression,
verify level, dark/light theme.
The backup password is **never** a setting and is never stored.

## Login transfer help — why Chrome asks you to sign in again

Saved passwords, cookies and Gmail/website sessions are encrypted by Windows
(DPAPI) and Chrome's app-bound encryption, tied to the **old Windows user
account**. On a new Windows or another PC those files cannot be unlocked by
copying them, and there is no safe permanent way around that. This app does
not extract passwords or bypass Windows encryption.

**No data loss:** history, bookmarks, extensions, settings, profile
names/avatars and open tabs/session are restored. You sign in **once** in
each profile and Chrome keeps you signed in after that. If a profile was
signed in to Chrome with sync on, Google Password Manager may already hold
its passwords and they return with sync after sign-in.

**Official Chrome password transfer (CSV), per profile:**

1. On the **source PC**, in each profile, open
   `chrome://password-manager/settings`, click **Export passwords**, confirm
   with your Windows sign-in, save the CSV somewhere safe (USB/external).
2. On **this PC**, in the matching restored profile, open the same page,
   click **Import passwords**, choose that profile's CSV. (No Import button?
   Update Chrome first.)
3. ⚠ The CSV is **plain text** — anyone who gets it can read every password.
   **Delete it securely right after importing** (delete + empty Recycle Bin)
   on both PCs and the USB drive.

Cookies/Gmail sessions cannot be transferred this way — signing in once per
profile is the supported route. In the app: **Dashboard / About / restore-
complete dialog → Login transfer help**.

## Troubleshooting

| Message | Meaning / fix |
|---|---|
| "Google Chrome is running" | Closed-Chrome backup/restore needs Chrome closed (restore always does — Chrome would overwrite restored data on exit). Chrome may be running in the background/tray with no window: tray ^ arrow → right-click Chrome → Exit. For backup, switch to Live backup to keep Chrome open. |
| "Possible duplicate profiles" | Same account/name already on this PC, or this exact backup was already restored here. Add anyway only if you really want a second copy. |
| Admin (UAC) prompt during live backup | Normal: creating a Volume Shadow Copy snapshot needs admin. Approve it, or decline and confirm the shared-read fallback (less consistent). |
| "Chrome User Data folder not found" | Install Chrome and open it once, or set a custom path in Settings. |
| "Local State file is missing/corrupted" | Chrome's registration file is damaged; backup is blocked because profiles could not be registered on restore. Open Chrome once to let it repair, or restore from an older package. |
| "Wrong password" | The package password does not match. There is no recovery — check caps lock / keyboard layout. |
| "Not enough disk space" | Free space or choose a bigger destination (external SSD). Encrypted backups also need temp staging space. |
| Backup marked **incomplete** | Some files could not be read (listed in the log). Back up again with the snapshot live mode or closed Chrome. |
| Restored profiles don't show in Chrome | Make sure Chrome was fully closed during restore and you restored into the correct User Data folder. Check the restore report's Local State line. |
| Passwords/Gmail sessions don't work after restore | Expected on a new Windows/PC (DPAPI + app-bound encryption locked to the old Windows user). No data loss — sign in once per profile, or use Chrome's official password export/import CSV per profile (see Login transfer help). Delete the CSV securely after import. |

## Privacy

Local only. No uploads, no cloud, no telemetry in this app. Backup packages
contain sensitive profile data — encrypt them and store them safely.


## Bookmarks — counted at backup, proven at restore, shown without login

When a profile is signed in, Chrome keeps its bookmarks in a separate
**Account Bookmarks** file that is only shown while signed in; the local
Bookmarks file can be empty. On restore this app **merges Account Bookmarks
into the local Bookmarks file** (deduplicated by folder + name + URL,
original kept as `Bookmarks.before-merge` when changed), so bookmarks show
**without signing in** — only the login itself is yours to redo.

The app counts local + account bookmarks per profile at backup (health
check + package manifest) and recounts them in the restored folder, so the
restore-complete dialog shows e.g. "128 bookmark(s) restored (40 account
bookmark(s) merged — bookmarks now show without login)" or "0 bookmarks
(none in backup)" per profile. If a profile shows 0, it had no local or
account bookmarks on the source PC at backup time — nothing was lost in
restore.

Bookmarks restored but not visible? Press **Ctrl+Shift+B** to show the
bookmarks bar, and check **chrome://bookmarks** (look in "Other bookmarks"
too). Signing in with Chrome Sync may merge cloud bookmarks with the
restored ones.

Account-vs-device files checked: account bookmarks are merged as above;
"Login Data For Account" (account passwords) and "Account Web Data"
(account autofill) are encrypted databases tied to the old Windows user and
are **not** extracted — passwords move by Chrome's official CSV
export/import (Login transfer help), autofill returns after sign-in/sync.
