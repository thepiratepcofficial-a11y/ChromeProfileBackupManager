namespace ChromeProfileBackup.Core;

/// <summary>
/// Honest login-transfer guidance shown after restore (and on Dashboard/About).
/// Saved passwords/cookies are encrypted by Windows DPAPI + Chrome app-bound
/// encryption, tied to the OLD Windows user account. Copying profile files to a
/// new Windows/PC cannot decrypt them, and this app deliberately does NOT try
/// to extract passwords or bypass that encryption. The supported routes are:
/// sign in once per profile, Chrome Sync / Google Password Manager, or Chrome's
/// own official password export/import (CSV) per profile.
/// </summary>
public static class LoginTransferHelp
{
    public const string PasswordManagerSettingsUrl = "chrome://password-manager/settings";

    public const string ShortExplanation =
        "Chrome asks you to sign in again — this is expected and no data is lost. " +
        "Saved passwords, cookies and Gmail sessions are locked by Windows (DPAPI + " +
        "Chrome app-bound encryption) to the old Windows user, so they cannot be " +
        "unlocked on this PC by copying files. History, bookmarks, extensions, " +
        "settings and your open tabs are restored. Sign in once in each profile " +
        "and Chrome will keep you signed in from then on.";

    public const string FullText =
        "Why Chrome asks you to sign in again\n" +
        "Saved passwords, cookies and Gmail/website login sessions are encrypted by " +
        "Windows (DPAPI) and Chrome's app-bound encryption, tied to the OLD Windows " +
        "user account on the old PC. On a new Windows or another PC those files " +
        "cannot be unlocked by copying them, and there is no safe permanent way " +
        "around that — this app does not extract passwords or bypass Windows " +
        "encryption.\n\n" +
        "No data loss: history, bookmarks, extensions, settings, profile names/" +
        "avatars and your open tabs/session are restored. You only sign in once " +
        "in each profile, and Chrome keeps you signed in after that.\n\n" +
        "Option 1 — just sign in (simplest)\n" +
        "Open each restored profile and sign in to its Gmail account and websites " +
        "once. If the profile was signed in to Chrome with sync on, Google " +
        "Password Manager may already hold its passwords and they come back with " +
        "sync after sign-in.\n\n" +
        "Option 2 — official Chrome password transfer (CSV), per profile\n" +
        "On the SOURCE PC, in each profile:\n" +
        "  1. Open chrome://password-manager/settings\n" +
        "  2. Click \"Export passwords\", confirm with your Windows sign-in, and " +
        "save the CSV file somewhere safe (USB/external drive).\n" +
        "On THIS PC, in the matching restored profile:\n" +
        "  3. Open chrome://password-manager/settings\n" +
        "  4. Click \"Import passwords\" and choose that profile's CSV file.\n" +
        "  5. ⚠ The CSV is PLAIN TEXT — anyone who gets it can read every " +
        "password. Delete it securely right after importing (delete the file " +
        "and empty the Recycle Bin), on both PCs and the USB drive.\n" +
        "Repeat per profile; each profile has its own passwords. If you do not " +
        "see Import, update Chrome to the latest version first.\n\n" +
        "Cookies/Gmail sessions cannot be transferred this way — signing in once " +
        "per profile is the supported route for those.\n\n" +
        "Account vs device files (checked): account bookmarks ARE merged into " +
        "the local Bookmarks file on restore, so bookmarks show without login. " +
        "\"Login Data For Account\" (account passwords) and \"Account Web Data\" " +
        "(account autofill) are encrypted databases tied to the old Windows " +
        "user — this app does not extract them; passwords move by the official " +
        "CSV transfer above and autofill returns after sign-in/sync.";
}
