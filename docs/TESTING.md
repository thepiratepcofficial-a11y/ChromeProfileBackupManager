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

Latest local run (Linux VM, .NET 8 SDK): **84 passed, 0 failed** (v0.1.1;
v0.1.0 was 66).
The WinForms app also compile-checks on Linux via `EnableWindowsTargeting`,
and the self-contained win-x64 publish was verified locally
(single-file exe ≈ 72 MB compressed). The app itself can only *run* on
Windows — see manual tests below.

## CI

`.github/workflows/build.yml` (windows-latest): runs the Core tests,
publishes the self-contained win-x64 app, compiles the Inno Setup installer,
uploads `ChromeProfileBackup-Setup-v0.1.1.exe`.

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
   uninstall (packages/profiles untouched), version shown as v0.1.1 in
   installer, app title and About.
9. **100+ real profiles:** detection/backup/restore timing with the owner's
   real profile count.
10. **Auto destination drive (v0.1.1):** with partitions/external drive
    present, Create Backup auto-selects external first, else another
    partition (`<drive>:\ChromeProfileBackups`), note shows drive + free
    space; Browse to a custom folder, restart app — custom folder kept;
    destination on `C:` shows same-drive warning in note + health check;
    health check blocks when destination free space is clearly insufficient.

Record results (profile count, package size, times, screenshots of the
profile picker) before any public release.
