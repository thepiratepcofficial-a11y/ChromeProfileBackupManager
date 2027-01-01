# Testing guide

## Automated Core tests (run anywhere)

```bash
dotnet run --project tests/ChromeProfileBackup.Tests -c Release
```

The console suite builds a fake Chrome User Data folder with **100 profiles**
(`Default` + `Profile 1` … `Profile 99`, with `Local State` `info_cache`
names/e-mails/avatars, Preferences/Bookmarks/History/Cookies/Extensions/
Cache/profile picture, plus system folders) and checks, with a pass/fail
line each and a non-zero exit code on failure:

1. Detection: 100 profiles, numeric order, names/e-mails from Local State,
   system folders excluded, sizes/key files, incomplete + missing-folder
   profiles flagged.
2. Pre-backup health check passes; unencrypted warning present.
3. Backup all 100 (plain, cache excluded): manifest, Local State inside,
   cache absent, full verification passes.
4. Cache toggle: cache present when ticked.
5. Encrypted subset backup: not a plain zip, wrong/missing password = clean
   error, restore to a fresh destination (names/e-mails registered, Local
   State pruned to selected profiles, old DPAPI `os_crypt` stripped when
   requested, `last_used` repaired, content preserved).
6. Restore merge into an existing destination: undecided conflict aborts and
   changes nothing; Skip preserves the existing profile + registration;
   destination `os_crypt` preserved; no duplicate registrations; safety
   backup created; Overwrite replaces the folder (no stale-file mixing) and
   the safety backup holds the old profile.
7. Verification catches same-size corruption via SHA-256; non-package files
   give a clean error.
8. Optional registry entries are stored and extracted for separate import.
9. Cancellation leaves no partial package.
10. Settings/history persistence (registry default OFF); no decrypted temp
    files left behind.
11. Auto destination drive selection (v0.1.1): external preferred over
    partition, partition over `C:`, most-free wins, estimate + 5% margin,
    insufficient space flagged, only-`C:` fallback same-drive flag,
    not-ready drives ignored; fresh defaults encryption ON / cache OFF /
    auto-drive ON; v0.1.0 saved settings choices preserved on upgrade.

12. Live backup (v0.1.1): Chrome running blocks closed mode, warns in live
    mode; shared-read copy of a History file held open for writing
    (incl. `-wal` sidecar); exclusively locked file = error + incomplete;
    fake snapshot provider records `live-vss` and is always disposed;
    manifest `backupMode` recorded for all three modes. Real VSS +
    elevation cannot be tested on Linux — owner PC test required.

13. Restore Add-as-new remapping (v0.1.2): allocation after destination max
    (folders + registrations, gaps not reused, reserved names skipped only
    when hit); backup `Default` + `Profile 1` restored into a destination
    that already has both → existing folders/registrations/`last_used`/
    `last_active_profiles`/`os_crypt` untouched, restored land in
    `Profile 2` + `Profile 3` with original names/accounts, no duplicates,
    `profiles_order` appended, safety backup holds `Local State` only;
    mixed collision/non-collision keeps original dirs for the rest;
    absolute old-folder paths in a remapped profile's `Preferences` are
    rewritten to the new folder.

14. v0.1.3 hardening: Windows username path remapping with Windows-style
    paths on Linux (`C:\Users\Isaac PC\...` space-in-username, JSON-escaped,
    plain and forward-slash spellings, `Profile 1` vs `Profile 12` boundary);
    backup filename collision auto-renames and never overwrites; duplicate
    account/name detection; stale registration reporting; corrupt destination
    `Local State` kept as `.corrupt-<time>` + fresh registration; undo restore
    (added profile removed, previous `Local State` restored exactly, second
    undo refused); history missing-file marker. The remapped-Preferences check
    parses the JSON value — on Windows the raw file holds the path
    JSON-escaped, which is what failed the v0.1.2 Windows CI run (test bug,
    rewrite itself was correct).

Latest local run (Linux VM, .NET 8 SDK): **170 passed, 0 failed** (v0.1.5;
v0.1.4 was 156, v0.1.3 was 139, v0.1.2 was 110, v0.1.1 was 84, v0.1.0 was 66).
v0.1.5 adds account-bookmarks merge tests: account-only (local created),
both-with-duplicates + nested folders + id/guid conflicts, local-only
untouched, corrupt account (local untouched), corrupt local (preserved as
.before-merge, rebuilt), detection/health/manifest local+account counts,
and backup→restore integration proving bookmarks land in local Bookmarks.
The WinForms app also compile-checks on Linux via `EnableWindowsTargeting`,
and the self-contained win-x64 publish was verified locally
(single-file exe ≈ 72 MB compressed). The app itself can only *run* on
Windows — see manual tests below.

## CI

`.github/workflows/build.yml` (windows-latest): runs the Core tests,
publishes the self-contained win-x64 app, compiles the Inno Setup installer,
uploads `ChromeProfileBackup-Setup-v0.1.5.exe`.

## Manual tests still required before calling it production-ready

These need real Windows + real Chrome and must not be skipped:

1. **Owner PC, real profiles:** install the test build, confirm detection
   count/names/avatars match Chrome's profile picker; back up **all**
   profiles encrypted to an external drive; note package size/time; verify
   (Full) from Backup History.
2. **Fresh-Windows restore:** on a separate Windows installation (or a fresh
   Windows user + clean Chrome), restore all profiles, open Chrome, confirm
   every profile appears in the profile picker with its original name/avatar,
   and spot-check bookmarks/history/extensions in several profiles. Sign in
   to a Gmail account manually and confirm normal use.
3. **Same-PC safety restore:** restore one profile over an existing one
   (Skip and Overwrite paths), confirm the safety backup folder exists and
   the untouched profiles still work.
3b. **Second-PC merge restore (v0.1.2):** on a PC that already has its own
   logged-in `Default`/`Profile 1`, restore a backup containing `Default` +
   `Profile 1` with **Add as new profiles** (default). Confirm: dialog
   previews the mapping, existing profiles still open logged-in as before,
   restored profiles appear beside them in the profile picker with original
   names/avatars, bookmarks/history/extensions spot-check in a remapped
   profile, and the restore report shows the `original → Profile N` mapping.
4. **Chrome-running guard:** Closed-Chrome backup and restore with Chrome
   open must refuse with a clear message and change nothing. **Live
   backup** with Chrome open + work in tabs: approve UAC, backup completes
   from snapshot (`live-vss` in log/manifest), Chrome untouched, snapshot
   gone afterwards (no leftover shadow copies); decline UAC → fallback
   offered only with explicit confirm (`live-shared-copy`); cancel during
   live backup → no partial package, snapshot deleted.
5. **Wrong password / corrupt package:** clear errors, nothing restored.
6. **Large data:** a profile set totalling tens of GB; watch progress/ETA,
   RAM use, cancellation mid-backup (no partial package kept).
7. **Registry module (optional):** tick registry backup, confirm only
   existing keys are exported; restore with registry ticked (policy keys
   skipped by default); HKLM without admin reports cleanly.
8. **Installer:** fresh install, desktop shortcut, `.cpb` association,
   uninstall (packages/profiles untouched), version shown as v0.1.5 in
   installer, app title and About.
9. **100+ real profiles:** detection/backup/restore timing with the owner's
   real profile count.
10. **Auto destination drive (v0.1.1):** with partitions/external drive
    present, Create Backup auto-selects external first, else another
    partition (`<drive>:\ChromeProfileBackups`), note shows drive + free
    space; Browse to a custom folder, restart app — custom folder kept;
    destination on `C:` shows same-drive warning in note + health check;
    health check blocks when destination free space is clearly insufficient.

11. **v0.1.3 safeguards:** restore the same backup twice → duplicate warning;
    back up twice with the same file name → second package time-suffixed, first
    untouched; restore, then **Undo Last Restore** (Chrome closed) → added
    profiles gone, previous state back; restore-complete dialog opens a
    restored profile in Chrome; restore with Chrome in the tray/background →
    message explains how to exit fully.
12. **Different username:** back up under one Windows user, restore under a
    different username (space in name if possible) → profiles in picker,
    download folder points at the new user's folder.

Record results (profile count, package size, times, screenshots of the
profile picker) before any public release.

5. Bookmarks proof: back up a profile with bookmarks and one without a
   Bookmarks file; health check shows local + account counts / 0-bookmarks
   warning; restore-complete dialog shows per-profile counts ("N restored"
   vs "0 (none in backup)"); Ctrl+Shift+B / chrome://bookmarks note visible.
6. Account bookmarks: back up a signed-in profile whose bookmarks live in
   Account Bookmarks, restore on the 2nd PC and — WITHOUT signing in —
   confirm the bookmarks bar already shows them; dialog reports the merged
   count. Then sign in and confirm no duplicates appear.
