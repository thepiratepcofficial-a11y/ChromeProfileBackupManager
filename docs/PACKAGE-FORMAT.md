# `.cpb` backup package format (format version 1)

A `.cpb` file is either a plain Zip64 archive, or that same archive wrapped in
the AES-256 encryption format below. Everything is streamed in 1 MiB buffers,
so multi-gigabyte packages (50 GB+) do not need to fit in RAM.

## Plain package (zip entries)

| Entry | Contents |
|---|---|
| `manifest.json` | Package manifest (see below). Written last. |
| `Local State` | **Mandatory.** Full original Chrome `Local State` file. Contains `profile.info_cache` registrations (directory → name / user_name / avatar) used to make restored profiles appear in Chrome's profile picker. |
| `profiles/<DirectoryName>/...` | Each selected profile folder, original directory name (`Default`, `Profile 1`, …) and internal structure preserved exactly. Cache folders (`Cache`, `Code Cache`, `GPUCache`, `DawnCache`, `CacheStorage`, …) are excluded unless the user ticked "Include cache". Lock files (`SingletonLock` etc.) are never included. |
| `userdata/Last Version`, `userdata/First Run` | Optional top-level helper files when present in the source. Restored only if the destination does not already have them. |
| `registry/<name>.reg` | Only when the optional registry backup was ticked. Standard `reg.exe export` files. |

Entry timestamps preserve the source files' last-write times (UTC).

## `manifest.json`

```jsonc
{
  "formatVersion": 1,
  "appName": "Chrome Profile Backup & Restore Manager",
  "appVersion": "0.1.5",
  // profiles[] entries carry "bookmarkCount" (v0.1.4+): bookmarks counted
  // in that profile's local Bookmarks file at backup time; 0 = none/missing.
  // "accountBookmarkCount" (v0.1.5+): bookmarks in "Account Bookmarks"
  // (signed-in Chrome; merged into local Bookmarks on restore so they show
  // without login). Older packages lack both fields; restore merge still
  // works because it reads the restored files, not the counts.
  "createdUtc": "2027-01-01T05:00:00Z",
  "backupId": "<unique package id, v0.1.3+; absent in older packages>",
  "sourceUserDataPath": "C:\\Users\\Isaac PC\\AppData\\Local\\Google\\Chrome\\User Data",
  "sourceUserProfilePath": "C:\\Users\\Isaac PC",   // v0.1.3+; older: derived from sourceUserDataPath
  "sourceUserName": "Isaac PC",                      // v0.1.3+
  "sourceMachineName": "DESKTOP-...",
  "encrypted": true,
  "backupMode": "live-vss",    // closed-chrome | live-vss | live-shared-copy (absent in v0.1.0 = closed-chrome)
  "includeCache": false,
  "complete": true,            // false if any file could not be read (see "errors")
  "profiles": [
    { "directoryName": "Profile 42", "displayName": "Person 42",
      "userName": "person42@example.com", "avatarIcon": "chrome://theme/...",
      "sizeBytes": 123456789, "fileCount": 4321 }
  ],
  "files": [
    { "entryPath": "profiles/Profile 42/Bookmarks", "size": 1234,
      "sha256": "<hex of uncompressed content>", "profileDirectory": "Profile 42" }
    // ... every file, including "Local State" (profileDirectory: null)
  ],
  "registry": [
    { "keyPath": "HKEY_CURRENT_USER\\Software\\Google\\Chrome",
      "entryPath": "registry/HKCU-Software-Google-Chrome.reg", "isPolicyKey": false }
  ],
  "errors": []
}
```

Verification = every manifest file exists in the archive with the recorded
size; Full mode additionally checks every SHA-256. Quick mode checks
`Local State`, the first file of each profile, and every 50th file.

## Encrypted package

Binary wrapper around the zip above. All integers little-endian.

```
magic        8 bytes   "CPBENC01"
salt        16 bytes   random per package
iterations   int32     PBKDF2-HMAC-SHA256 iterations (600,000 since v0.1.0)
chunkSize    int32     plaintext bytes per chunk (1 MiB)
repeated chunks until EOF:
  nonce      12 bytes  random per chunk (AES-GCM)
  cipherLen  int32
  tag        16 bytes  AES-GCM authentication tag
  ciphertext cipherLen bytes
```

Key = PBKDF2-HMAC-SHA256(password, salt, iterations, 32 bytes) → AES-256-GCM.
A wrong password fails authentication on the first chunk and is reported as a
clean "wrong password" error. The password is never stored in the package or
anywhere else.

During backup, the zip is staged in the temp folder, encrypted to
`<name>.cpb.partial`, then moved into place; temp/partial files are deleted
on success, failure and cancellation. During restore/verify, an encrypted
package is decrypted to a temp zip that is deleted when the operation ends.

## Restore / Local State merge rules

1. Profile folders are extracted to their original directory names, except
   profiles restored with the **Add-as-new** conflict decision (below), which
   land in the next free `Profile N` directory (N after the highest existing
   destination profile number, counting folders and `info_cache`
   registrations; destination gaps are not reused). Zip entries that would
   escape the destination folder are rejected. The package format itself is
   unchanged — remapping is a restore-time decision, packages from older
   versions restore the same way.
2. A selected profile collides when its folder already exists with files at
   the destination **or** the destination `Local State` already registers
   that directory. Collisions need an explicit per-profile decision, never a
   silent overwrite: **Add as new** (recommended when merging — existing
   profile untouched, restored profile added beside it with original
   name/avatar/account), **Overwrite**, or **Skip**. A safety backup of the
   existing `Local State` (and any profile about to be overwritten) is
   created first by default. Absolute old-folder paths inside a remapped
   profile's `Preferences`/`Secure Preferences` are rewritten to the new
   folder; Chrome otherwise keeps profile data relative to the profile
   folder and tolerates the new directory name when the `info_cache`
   registration matches.
3. `Local State` registration:
   - **Destination has a `Local State`** → only the `profile.info_cache`
     entries of restored profiles are copied in, keyed by the directory each
     was restored as (same directory = replaced, never duplicated; Add-as-new
     entries land under their fresh key). Everything else at the destination
     — including `os_crypt` and other profiles' registrations — is
     preserved. The destination's `profile.last_used` /
     `last_active_profiles` are kept (restored profiles are not added to
     `last_active_profiles`, so Chrome does not open them all on next
     launch); `profiles_order` is cleaned and restored profiles appended.
   - **No destination `Local State`** (fresh Windows) → the backed-up file is
     restored with `info_cache` pruned to the restored profiles. The user
     chooses whether the backed-up `os_crypt.encrypted_key` is kept (same
     Windows user) or removed so Chrome creates a fresh key (fresh Windows).
   - **Destination `Local State` is unreadable** → it is kept beside the new
     one as `Local State.unreadable-<timestamp>`, never silently destroyed.
4. Registry `.reg` entries are only extracted; importing is a separate,
   explicitly confirmed step (safety export first, policy keys skipped unless
   separately ticked, HKLM may need administrator).

## DPAPI note

Profile files are preserved byte-for-byte, but Chrome encrypts saved
passwords/cookies with Windows DPAPI (`os_crypt`). On a different Windows
installation those secrets may not decrypt. The format makes no attempt to
bypass OS protection; manual re-login is the expected path.

## Restore-time path remapping (v0.1.3)

Every Windows has its own username, so absolute paths stored inside profile
text/JSON files (`Preferences`, `Secure Preferences`, `Bookmarks`, small
`*.json`) and in the merged `Local State` are rewritten on restore:
old profile folder → folder actually restored as, old User Data path →
destination User Data, old `C:\Users\<old name>` → destination user root.
Plain, JSON-escaped (`C:\\Users\\...`) and forward-slash spellings are all
handled, case-insensitively, at path boundaries only. Binary stores
(LevelDB/SQLite) are never rewritten. Packages from v0.1.1/v0.1.2 restore
unchanged (missing manifest fields are derived from `sourceUserDataPath`).
