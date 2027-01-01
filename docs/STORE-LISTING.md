# Microsoft Store listing — Profile Backup & Restore Manager for Chrome

Status: FINAL text for submission (owner test passed on v0.1.5, Store upload
authorised 2027-01-01). Owner supplies screenshots (~16, from his PC);
captions below map to them in order. Package:
`ChromeProfileBackup-Store-v0.1.5.msix` from CI (package version 1.1.5.0,
app shows 0.1.5), identity from Partner Centre via repository variables
(see "Submission checklist").

## Title

**Profile Backup & Restore Manager for Chrome**

Trademark note: "Chrome" is a Google trademark. The title uses it
nominatively ("for Chrome" = compatibility), not as the product's own brand,
which is the safer Store pattern. In-app name stays "Chrome Profile Backup &
Restore Manager". Not affiliated with Google — stated in the description and
About page.

## Short description (Store "short description", ≤1000 chars)

Back up all your Google Chrome profiles — 10, 50, 100 or more — into one
encrypted package, and restore them on a fresh Windows or another PC with
their original names and avatars in Chrome's profile picker. Live backup
works while Chrome stays open, bookmarks show even before you sign in, and
everything is processed locally — nothing is uploaded anywhere.

## Long description (with step-by-step using guide)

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

### How to back up your profiles (step by step)

1. Open the app. The Dashboard detects Chrome and all your profiles
   automatically.
2. Go to **Detected Profiles** and tick the profiles you want — or leave
   all ticked to back up everything.
3. Go to **Create Backup**. The destination is auto-selected on an external
   drive or another partition (not the Windows drive); change it with
   Browse if you prefer another folder.
4. Keep **Encrypt backup** ON and set a strong password you will remember.
   The password is never stored anywhere — if you forget it, the backup
   cannot be opened.
5. Click **Run Pre-Backup Health Check** and fix anything marked ✗.
6. Click **Start Backup**. Chrome can stay open (Live backup); approve the
   one admin (UAC) prompt so Windows can take the snapshot.
7. When it finishes, keep the `.cpb` file and its password somewhere safe,
   ideally on the external drive.

### How to restore on a fresh Windows or another PC (step by step)

1. Install Google Chrome, open it once, then close it completely
   (including the background/tray icon).
2. Install this app and go to **Restore Backup**.
3. Open your `.cpb` package and enter its password. Tick the profiles you
   want back and keep the safety backup ON.
4. If the PC already has profiles with the same folder names, choose
   **"Add as new profiles"** (recommended) — your restored profiles are
   added beside the existing ones, nothing is overwritten.
5. Click **Start Restore** and wait for the completion report. It shows how
   many bookmarks were restored per profile.
6. Open Chrome and click the profile icon (top-right): your profiles are
   listed with their original names and avatars. Open each one — bookmarks,
   history, extensions, settings and open tabs are back.
7. Sign in to each profile's Gmail account once. Saved passwords, cookies
   and sessions are locked by Windows (DPAPI) to the old Windows user, so
   they cannot move to a new PC; after this one sign-in Chrome remembers it.

### How to move saved passwords too (optional, step by step)

1. On the old PC, open the profile in Chrome and go to
   `chrome://password-manager/settings`.
2. Choose **Export passwords** and save the CSV file somewhere private.
3. On the new PC, open the restored profile, go to the same page and
   choose **Import passwords**, then select the CSV.
4. Delete the CSV securely afterwards (it is plain text): delete the file
   and empty the Recycle Bin. Repeat per profile. The app's
   **Login transfer help** button opens the right page for you.

**Honest limits, stated up front:** saved passwords, cookies and Gmail
sessions are locked by Windows (DPAPI + Chrome app-bound encryption) to the
old Windows user, so you sign in once per profile after restore — history,
bookmarks, extensions, settings and open tabs are restored. Registry backup
is optional and off by default, so incompatible settings are never restored
onto a fresh Windows by accident.

**Private by design:** no telemetry, no account, no cloud. Your profiles
never leave your PC. Free and open source. Not affiliated with Google;
"Chrome" is a trademark of Google LLC.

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

## Keywords (max 7 terms, 30 chars each)

1. chrome profile backup
2. chrome profile restore
3. backup chrome profiles
4. chrome user data backup
5. migrate chrome profiles
6. browser profile manager
7. new pc chrome profiles

## Category and age rating

- Category: **Utilities + tools** (secondary: Productivity).
- Age rating: **Everyone / 3+** — no ads, no in-app purchases, no
  location, no personal data collection, no user interaction. Answer the
  IARC questionnaire accordingly.

## Privacy policy and support

- Privacy policy URL (PRIVACY.md in the repository):
  `https://github.com/thepiratepcofficial-a11y/ChromeProfileBackupManager/blob/main/PRIVACY.md`
- Support contact: GitHub Issues
  `https://github.com/thepiratepcofficial-a11y/ChromeProfileBackupManager/issues`
  (also in the app's About page). No account, nothing is sent anywhere.

## Screenshots and captions (owner supplies ~16; use in this order)

Store needs at least 1 screenshot (1366×768 or larger recommended, PNG).
Pick the clearest 8–10 of the owner's ~16; captions:

1. Dashboard — Chrome and all profiles detected automatically
2. Detected Profiles — names, avatars, sizes, select one or all
3. Create Backup — destination auto-selected on another partition
4. Pre-backup health check — profiles, bookmarks and space verified
5. Live backup running — Chrome stays open while you work
6. Backup complete — one encrypted .cpb package with report
7. Restore Backup — open a package and choose profiles
8. Add as new profiles — restored beside existing profiles, no overwrite
9. Restore complete — bookmark counts and Open in Chrome per profile
10. Chrome profile picker — restored profiles with original names
11. Bookmarks bar restored — visible even before signing in
12. Open tabs restored — session restore brings your tabs back
13. Backup History — verify, view contents, restore or delete
14. Login transfer help — move saved passwords the official way
15. Settings — encryption, compression, theme and folders
16. About — version, privacy and open-source information

Store icon `store/listing/store-icon-300x300.png` and box art
`store/listing/box-art-1080x1080.png` are generated by
`scripts/make-store-logos.py` (original shield/profile artwork, redrawn at
1024px because the shipped icon is only 256px).

## Certification notes (paste into "Notes for certification")

Full-trust desktop app (runFullTrust) — justification:

- The app's sole purpose is backing up and restoring the signed-in user's
  own Google Chrome profile folders
  (`%LOCALAPPDATA%\Google\Chrome\User Data`), which the user explicitly
  selects/confirms in the UI. A sandboxed app cannot access another app's
  profile folders, so full trust is required. File-system and registry
  write virtualization are disabled in the manifest so restore writes the
  real Chrome folders (not a package-private copy).
- Live backup takes a Windows Volume Shadow Copy snapshot so Chrome can
  stay open. Creating a snapshot needs administrator rights, so the app
  relaunches itself once with a UAC prompt (`--elevated-backup` helper);
  the backup password is passed over a one-time named pipe, never stored.
  Declining the prompt offers a clearly-warned shared-copy fallback or
  closing Chrome instead. Chrome is never closed or killed by the app.
- Optional registry module (off by default, separate confirmation on
  restore): exports/imports only the five well-known Google Chrome keys
  (HKCU/HKLM `Software\Google\Chrome`, WOW6432Node, and Policies keys only
  if separately ticked) via the native `reg.exe`, with a safety export
  before any change.
- No internet capability is declared and the app makes no network calls:
  no telemetry, no account, no cloud upload. All processing is local.
  Settings/history/logs are stored under
  `%LOCALAPPDATA%\ChromeProfileBackupManager`.
- Honest limits are stated in the listing and in-app: saved
  passwords/cookies/sessions are DPAPI-locked to the old Windows user and
  cannot be transferred; the user signs in once per profile. The app does
  not extract or decrypt credentials.
- Test steps for the reviewer: install Chrome, create 2 profiles with a
  bookmark each, run the app, Create Backup (approve the UAC prompt),
  then Restore Backup with "Add as new profiles" and open Chrome's profile
  picker to see the restored profiles beside the originals.

Restricted capabilities declared: `runFullTrust` only. No other restricted
capabilities, no device capabilities, no internet capability.

## Submission checklist (internal)

1. Partner Centre: reserve the name **Profile Backup & Restore Manager
   for Chrome**; copy Product identity values into GitHub repository
   variables `STORE_IDENTITY_NAME`, `STORE_PUBLISHER`,
   `STORE_PUBLISHER_NAME` (Settings → Secrets and variables → Actions →
   Variables). `STORE_DISPLAY_NAME` only if the reserved name differs.
2. Push; CI builds Setup.exe + Store MSIX + Store-TEST MSIX. Download the
   TEST package + `.cer`, install the certificate (Local Machine →
   Trusted People), sideload the TEST MSIX and run a full
   backup → restore cycle from the packaged app (live backup UAC helper,
   restore into real Chrome folders, .cpb double-click association).
3. Upload the unsigned `ChromeProfileBackup-Store-v0.1.5.msix` to Partner
   Centre; paste title/descriptions/features/keywords from this file;
   upload owner's screenshots with captions; privacy URL + support link;
   age-rating questionnaire; certification notes above.
4. Every update after Store launch also goes to the Store (owner rule).
