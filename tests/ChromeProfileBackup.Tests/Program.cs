using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ChromeProfileBackup.Core;

// Console test suite for the Core engine. Runs anywhere (Linux CI / Windows).
// Builds a fake Chrome User Data folder with 100 profiles and exercises
// detection, backup, encryption, restore/merge, conflicts, verification and cache rules.
// Exit code 0 = all passed.

int passed = 0, failed = 0;
void Check(bool condition, string name)
{
    if (condition) { passed++; Console.WriteLine($"  PASS  {name}"); }
    else { failed++; Console.WriteLine($"  FAIL  {name}"); }
}
void Section(string name) => Console.WriteLine($"\n== {name} ==");

var root = Path.Combine(Path.GetTempPath(), "cpb-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
Console.WriteLine($"Test workspace: {root}");

try
{
    // ---------- Build fake Chrome User Data with 100 profiles ----------
    Section("Setup: fake User Data, 100 profiles");
    var userData = Path.Combine(root, "User Data");
    Directory.CreateDirectory(userData);
    var infoCache = new JsonObject();
    var dirNames = new List<string> { "Default" };
    for (int i = 1; i < 100; i++) dirNames.Add($"Profile {i}");

    foreach (var (dir, idx) in dirNames.Select((d, i) => (d, i)))
    {
        var p = Path.Combine(userData, dir);
        Directory.CreateDirectory(Path.Combine(p, "Extensions", "ext" + idx));
        Directory.CreateDirectory(Path.Combine(p, "Cache", "Cache_Data"));
        Directory.CreateDirectory(Path.Combine(p, "Network"));
        File.WriteAllText(Path.Combine(p, "Preferences"),
            JsonSerializer.Serialize(new { profile = new { name = $"Person {idx}" }, homepage = "https://example.com" }));
        File.WriteAllText(Path.Combine(p, "Bookmarks"),
            JsonSerializer.Serialize(new { roots = new { bookmark_bar = new { children = new[] { new { name = $"BM {idx}", url = "https://example.com/" + idx } } } } }));
        File.WriteAllBytes(Path.Combine(p, "History"), Encoding.UTF8.GetBytes("fake-history-db-" + idx + new string('h', 500)));
        File.WriteAllBytes(Path.Combine(p, "Network", "Cookies"), Encoding.UTF8.GetBytes("fake-cookies-" + idx));
        File.WriteAllText(Path.Combine(p, "Extensions", "ext" + idx, "manifest.json"), "{\"name\":\"ext" + idx + "\"}");
        File.WriteAllBytes(Path.Combine(p, "Cache", "Cache_Data", "data_0"), new byte[4096]);
        File.WriteAllBytes(Path.Combine(p, "Google Profile Picture.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        infoCache[dir] = new JsonObject
        {
            ["name"] = $"Person {idx}",
            ["user_name"] = $"person{idx}@example.com",
            ["avatar_icon"] = "chrome://theme/IDR_PROFILE_AVATAR_" + (idx % 30),
            ["is_using_default_name"] = false,
            ["is_using_default_avatar"] = false,
        };
    }
    // System folders that must never appear as profiles.
    foreach (var sys in new[] { "Crashpad", "ShaderCache", "System Profile", "Guest Profile", "GrShaderCache" })
    {
        Directory.CreateDirectory(Path.Combine(userData, sys));
        File.WriteAllText(Path.Combine(userData, sys, "junk.txt"), "junk");
    }
    var localState = new JsonObject
    {
        ["os_crypt"] = new JsonObject { ["encrypted_key"] = "RFBBUEktZmFrZS1rZXk=" },
        ["profile"] = new JsonObject
        {
            ["info_cache"] = infoCache,
            ["last_used"] = "Profile 5",
            ["profiles_order"] = new JsonArray(dirNames.Select(d => (JsonNode)d).ToArray()),
        },
        ["browser"] = new JsonObject { ["check_default_browser"] = true },
    };
    File.WriteAllText(Path.Combine(userData, "Local State"), localState.ToJsonString());
    File.WriteAllText(Path.Combine(userData, "Last Version"), "131.0.0.0");
    Check(true, "fake User Data created");

    // ---------- Detection ----------
    Section("Detection");
    var detection = await ProfileDetector.DetectAsync(userData);
    Check(detection.Profiles.Count == 100, $"100 profiles detected (got {detection.Profiles.Count})");
    Check(detection.Profiles[0].DirectoryName == "Default", "Default profile first");
    Check(detection.Profiles[1].DirectoryName == "Profile 1" && detection.Profiles[99].DirectoryName == "Profile 99",
        "numeric profile order");
    Check(detection.Profiles.All(p => p.DisplayName.StartsWith("Person ")), "display names from Local State info_cache");
    Check(detection.Profiles.All(p => p.UserName.EndsWith("@example.com")), "user_name read from info_cache");
    Check(!detection.Profiles.Any(p => ProfileDetector.SystemFolderNames.Contains(p.DirectoryName)),
        "system folders excluded");
    Check(detection.Profiles.All(p => p.SizeBytes > 0 && p.HasPreferences && p.HasBookmarks && p.HasHistory),
        "sizes + key files detected");
    Check(detection.LocalStateExists && detection.LocalStateError == null, "Local State parsed");

    // Incomplete profile flagging (separate small fixture so the 100 stay clean).
    var brokenData = Path.Combine(root, "Broken User Data");
    Directory.CreateDirectory(Path.Combine(brokenData, "Default"));
    File.WriteAllText(Path.Combine(brokenData, "Local State"),
        "{\"profile\":{\"info_cache\":{\"Default\":{\"name\":\"Broken\"},\"Profile 7\":{\"name\":\"Ghost\"}}}}");
    var broken = await ProfileDetector.DetectAsync(brokenData);
    Check(broken.Profiles.Any(p => p.DirectoryName == "Default" && p.Issues.Count > 0),
        "incomplete profile (no Preferences) flagged");
    Check(broken.Profiles.Any(p => p.DirectoryName == "Profile 7" && !p.FolderExists),
        "registered-but-missing profile shown, not dropped");

    // ---------- Health check ----------
    Section("Pre-backup health check");
    var health = HealthChecker.CheckBeforeBackup(detection, dirNames, root,
        encryptionOn: true, tempFolder: root, includeCache: false);
    Check(health.CanProceed, "health check passes for clean 100-profile fixture");
    Check(health.TotalSelectedBytes > 0, "health check reports selected size");
    var healthPlain = HealthChecker.CheckBeforeBackup(detection, dirNames, root,
        encryptionOn: false, tempFolder: root, includeCache: false);
    Check(healthPlain.Items.Any(i => i.Level == HealthLevel.Warning && i.Text.Contains("Encryption is OFF")),
        "unencrypted warning present");

    // ---------- Backup all 100, plain, cache excluded ----------
    Section("Backup all 100 (plain, cache excluded)");
    var pkgAll = Path.Combine(root, "Chrome_Backup_all.cpb");
    var metadata = detection.Profiles.ToDictionary(p => p.DirectoryName, StringComparer.OrdinalIgnoreCase);
    var backupAll = await BackupEngine.CreateBackupAsync(new BackupOptions
    {
        UserDataPath = userData,
        SelectedDirectories = dirNames,
        DestinationFile = pkgAll,
        Password = null,
        IncludeCache = false,
        VerifyAfter = VerifyMode.Full,
        CheckChromeRunning = false,
        ProfileMetadata = metadata,
        LogFilePath = Path.Combine(root, "backup-all.log"),
    });
    Check(backupAll.Success && backupAll.Complete, $"backup all success+complete (errors: {string.Join("; ", backupAll.Errors)})");
    Check(backupAll.ProfileCount == 100, "manifest profile count 100");
    Check(backupAll.Verified, "full verification after backup passed");
    Check(File.Exists(pkgAll) && backupAll.PackageSizeBytes > 0, "package file written");
    using (var zip = ZipFile.OpenRead(pkgAll))
    {
        Check(zip.GetEntry("Local State") != null, "Local State inside package (mandatory)");
        Check(zip.GetEntry("manifest.json") != null, "manifest.json inside package");
        Check(zip.GetEntry("profiles/Profile 99/Bookmarks") != null, "Profile 99 bookmarks preserved");
        Check(!zip.Entries.Any(e => e.FullName.Contains("/Cache/")), "cache excluded by default");
        Check(zip.GetEntry("userdata/Last Version") != null, "top-level Last Version included");
    }

    // ---------- Cache toggle ----------
    Section("Cache inclusion toggle");
    var pkgCache = Path.Combine(root, "cache.cpb");
    var backupCache = await BackupEngine.CreateBackupAsync(new BackupOptions
    {
        UserDataPath = userData,
        SelectedDirectories = new[] { "Profile 3" },
        DestinationFile = pkgCache,
        IncludeCache = true,
        VerifyAfter = VerifyMode.None,
        CheckChromeRunning = false,
    });
    Check(backupCache.Success, "cache backup success");
    using (var zip = ZipFile.OpenRead(pkgCache))
        Check(zip.GetEntry("profiles/Profile 3/Cache/Cache_Data/data_0") != null, "cache included when ticked");

    // ---------- Encrypted subset + restore to fresh destination ----------
    Section("Encrypted backup + restore to fresh Windows-like destination");
    var subset = new[] { "Default", "Profile 1", "Profile 42" };
    var pkgEnc = Path.Combine(root, "subset.cpb");
    var backupEnc = await BackupEngine.CreateBackupAsync(new BackupOptions
    {
        UserDataPath = userData,
        SelectedDirectories = subset,
        DestinationFile = pkgEnc,
        Password = "correct horse battery staple",
        VerifyAfter = VerifyMode.Full,
        CheckChromeRunning = false,
        TempFolder = root,
        ProfileMetadata = metadata,
    });
    Check(backupEnc.Success && backupEnc.Verified, $"encrypted backup success+verified ({string.Join("; ", backupEnc.Errors)})");
    Check(PackageEncryption.IsEncryptedFile(pkgEnc), "package detected as encrypted");
    var rawHead = File.ReadAllBytes(pkgEnc).Take(2).ToArray();
    Check(!(rawHead[0] == 'P' && rawHead[1] == 'K'), "encrypted package is not a plain zip");

    bool wrongPasswordThrew = false;
    try { using var _ = await PackageIO.OpenAsync(pkgEnc, "wrong password", root); }
    catch (InvalidPackagePasswordException) { wrongPasswordThrew = true; }
    Check(wrongPasswordThrew, "wrong password = clean InvalidPackagePasswordException");

    bool noPasswordThrew = false;
    try { using var _ = await PackageIO.OpenAsync(pkgEnc, null, root); }
    catch (InvalidPackagePasswordException) { noPasswordThrew = true; }
    Check(noPasswordThrew, "missing password = clean error");

    var freshDest = Path.Combine(root, "Fresh", "User Data");
    var restoreFresh = await RestoreEngine.RestoreAsync(new RestoreOptions
    {
        PackagePath = pkgEnc,
        Password = "correct horse battery staple",
        DestinationUserDataPath = freshDest,
        SelectedDirectories = subset,
        CheckChromeRunning = false,
        TempFolder = root,
        KeepBackupOsCryptWhenNoDestination = false,   // fresh Windows: strip old DPAPI key
        VerifyRestoredHashes = true,
        LogFilePath = Path.Combine(root, "restore-fresh.log"),
    });
    Check(restoreFresh.Success, $"fresh restore success ({string.Join("; ", restoreFresh.Errors)})");
    Check(restoreFresh.RestoredProfiles.Count == 3, "3 profiles restored");
    Check(File.Exists(Path.Combine(freshDest, "Profile 42", "Bookmarks")), "restored bookmarks file exists");
    Check(File.ReadAllText(Path.Combine(freshDest, "Profile 42", "Bookmarks")).Contains("BM 42"),
        "restored bookmarks content preserved");
    Check(!Directory.Exists(Path.Combine(freshDest, "Profile 42", "Cache")), "cache not restored (was excluded)");
    var freshRegs = LocalStateService.ReadRegistrations(Path.Combine(freshDest, "Local State"));
    Check(freshRegs.Count == 3, $"Local State pruned to 3 registrations (got {freshRegs.Count})");
    Check(freshRegs.TryGetValue("Profile 42", out var reg42) && reg42.Name == "Person 42" &&
          reg42.UserName == "person42@example.com", "original name/e-mail registration preserved");
    var freshLocalState = JsonNode.Parse(File.ReadAllText(Path.Combine(freshDest, "Local State"))) as JsonObject;
    Check(freshLocalState?["os_crypt"]?["encrypted_key"] == null,
        "old DPAPI os_crypt key stripped for fresh Windows");
    Check(freshLocalState?["profile"]?["last_used"]?.GetValue<string>() is string lu && freshRegs.ContainsKey(lu),
        "last_used points at a restored profile");

    // ---------- Restore merge into existing destination with conflicts ----------
    Section("Restore merge into existing destination (conflict skip + overwrite)");
    var existingDest = Path.Combine(root, "Existing", "User Data");
    Directory.CreateDirectory(Path.Combine(existingDest, "Profile 1"));
    Directory.CreateDirectory(Path.Combine(existingDest, "Profile 9"));
    File.WriteAllText(Path.Combine(existingDest, "Profile 1", "Preferences"), "{\"existing\":true}");
    File.WriteAllText(Path.Combine(existingDest, "Profile 1", "ONLY-IN-EXISTING.txt"), "keep me");
    File.WriteAllText(Path.Combine(existingDest, "Profile 9", "Preferences"), "{\"nine\":true}");
    var existingLocalState = new JsonObject
    {
        ["os_crypt"] = new JsonObject { ["encrypted_key"] = "REVTVC1LRVk=" },
        ["profile"] = new JsonObject
        {
            ["info_cache"] = new JsonObject
            {
                ["Profile 1"] = new JsonObject { ["name"] = "Existing One", ["user_name"] = "old@example.com" },
                ["Profile 9"] = new JsonObject { ["name"] = "Nine", ["user_name"] = "nine@example.com" },
            },
            ["last_used"] = "Profile 9",
        },
    };
    File.WriteAllText(Path.Combine(existingDest, "Local State"), existingLocalState.ToJsonString());

    // No decisions -> must abort, change nothing.
    var restoreUndecided = await RestoreEngine.RestoreAsync(new RestoreOptions
    {
        PackagePath = pkgEnc,
        Password = "correct horse battery staple",
        DestinationUserDataPath = existingDest,
        SelectedDirectories = subset,
        CheckChromeRunning = false,
        TempFolder = root,
    });
    Check(!restoreUndecided.Success && restoreUndecided.Errors.Any(e => e.Contains("no Skip/Overwrite")),
        "undecided conflict aborts restore");
    Check(File.Exists(Path.Combine(existingDest, "Profile 1", "ONLY-IN-EXISTING.txt")),
        "nothing changed after aborted restore");

    // Skip Profile 1, restore Default + Profile 42.
    var restoreMerge = await RestoreEngine.RestoreAsync(new RestoreOptions
    {
        PackagePath = pkgEnc,
        Password = "correct horse battery staple",
        DestinationUserDataPath = existingDest,
        SelectedDirectories = subset,
        ConflictDecisions = new Dictionary<string, ConflictAction> { ["Profile 1"] = ConflictAction.Skip },
        CheckChromeRunning = false,
        TempFolder = root,
    });
    Check(restoreMerge.Success, $"merge restore success ({string.Join("; ", restoreMerge.Errors)})");
    Check(restoreMerge.SkippedProfiles.Contains("Profile 1"), "Profile 1 skipped by decision");
    Check(File.Exists(Path.Combine(existingDest, "Profile 1", "ONLY-IN-EXISTING.txt")),
        "skipped profile untouched");
    Check(Directory.Exists(Path.Combine(existingDest, "Profile 42")), "new profile added beside existing ones");
    var mergedRegs = LocalStateService.ReadRegistrations(Path.Combine(existingDest, "Local State"));
    Check(mergedRegs.Count == 4, $"merged registrations = 4, no duplicates (got {mergedRegs.Count})");
    Check(mergedRegs["Profile 9"].Name == "Nine", "existing Profile 9 registration preserved");
    Check(mergedRegs["Profile 1"].Name == "Existing One", "skipped profile registration preserved");
    Check(mergedRegs["Profile 42"].Name == "Person 42", "restored profile registration added");
    var mergedLs = JsonNode.Parse(File.ReadAllText(Path.Combine(existingDest, "Local State"))) as JsonObject;
    Check(mergedLs?["os_crypt"]?["encrypted_key"]?.GetValue<string>() == "REVTVC1LRVk=",
        "destination os_crypt preserved during merge");
    Check(restoreMerge.SafetyBackupPath != null && Directory.Exists(restoreMerge.SafetyBackupPath),
        "safety backup created");
    Check(File.Exists(Path.Combine(restoreMerge.SafetyBackupPath!, "Local State")),
        "safety backup contains previous Local State");

    // Overwrite Profile 1 explicitly.
    var restoreOverwrite = await RestoreEngine.RestoreAsync(new RestoreOptions
    {
        PackagePath = pkgEnc,
        Password = "correct horse battery staple",
        DestinationUserDataPath = existingDest,
        SelectedDirectories = new[] { "Profile 1" },
        ConflictDecisions = new Dictionary<string, ConflictAction> { ["Profile 1"] = ConflictAction.Overwrite },
        CheckChromeRunning = false,
        TempFolder = root,
    });
    Check(restoreOverwrite.Success, "overwrite restore success");
    Check(!File.Exists(Path.Combine(existingDest, "Profile 1", "ONLY-IN-EXISTING.txt")),
        "overwrite replaced old folder (no stale file mixing)");
    Check(File.ReadAllText(Path.Combine(existingDest, "Profile 1", "Bookmarks")).Contains("BM 1"),
        "overwritten profile has backed-up content");
    Check(File.Exists(Path.Combine(restoreOverwrite.SafetyBackupPath!, "Profile 1", "ONLY-IN-EXISTING.txt")),
        "safety backup holds the overwritten profile");
    var afterOverwriteRegs = LocalStateService.ReadRegistrations(Path.Combine(existingDest, "Local State"));
    Check(afterOverwriteRegs.Count == 4 && afterOverwriteRegs["Profile 1"].Name == "Person 1",
        "overwrite updates registration, still no duplicates");

    // ---------- Corruption detection ----------
    Section("Verification catches corruption");
    var pkgCorrupt = Path.Combine(root, "corrupt.cpb");
    File.Copy(pkgCache, pkgCorrupt);
    using (var zip = ZipFile.Open(pkgCorrupt, ZipArchiveMode.Update))
    {
        var entry = zip.GetEntry("profiles/Profile 3/Bookmarks")!;
        var length = entry.Length;
        entry.Delete();
        var replacement = zip.CreateEntry("profiles/Profile 3/Bookmarks");
        using var s = replacement.Open();
        var bytes = Encoding.UTF8.GetBytes(new string('X', (int)length));   // same size, wrong content
        s.Write(bytes, 0, bytes.Length);
    }
    var verifyCorrupt = await PackageIO.VerifyAsync(pkgCorrupt, null, VerifyMode.Full, root);
    Check(!verifyCorrupt.Success && verifyCorrupt.Errors.Any(e => e.Contains("Checksum mismatch")),
        "same-size corruption caught by SHA-256");

    var verifyGood = await PackageIO.VerifyAsync(pkgAll, null, VerifyMode.Quick, root);
    Check(verifyGood.Success, "quick verify passes on good package");

    bool corruptThrew = false;
    var notAPackage = Path.Combine(root, "not-a-package.cpb");
    File.WriteAllText(notAPackage, "hello, I am not a backup");
    try { using var _ = await PackageIO.OpenAsync(notAPackage, null, root); }
    catch (CorruptPackageException) { corruptThrew = true; }
    Check(corruptThrew, "non-package file = clean CorruptPackageException");

    // ---------- Registry entries (optional module plumbing) ----------
    Section("Optional registry entries in package");
    var regFile = Path.Combine(root, "HKCU-Chrome.reg");
    File.WriteAllText(regFile, "Windows Registry Editor Version 5.00\r\n\r\n[HKEY_CURRENT_USER\\Software\\Google\\Chrome]\r\n");
    var pkgReg = Path.Combine(root, "with-registry.cpb");
    var backupReg = await BackupEngine.CreateBackupAsync(new BackupOptions
    {
        UserDataPath = userData,
        SelectedDirectories = new[] { "Default" },
        DestinationFile = pkgReg,
        VerifyAfter = VerifyMode.None,
        CheckChromeRunning = false,
        RegistryFiles = new[]
        {
            new RegistryFileToInclude
            {
                KeyPath = @"HKEY_CURRENT_USER\Software\Google\Chrome",
                FilePath = regFile,
                IsPolicyKey = false,
            },
        },
    });
    Check(backupReg.Success, "backup with registry file success");
    var regExtract = Path.Combine(root, "reg-extract");
    var restoreReg = await RestoreEngine.RestoreAsync(new RestoreOptions
    {
        PackagePath = pkgReg,
        DestinationUserDataPath = Path.Combine(root, "RegDest", "User Data"),
        SelectedDirectories = new[] { "Default" },
        CheckChromeRunning = false,
        TempFolder = root,
        RegistryExtractFolder = regExtract,
    });
    Check(restoreReg.Success && restoreReg.RegistryEntriesExtracted.Count == 1 &&
          File.Exists(Path.Combine(regExtract, "HKCU-Chrome.reg")),
        "registry .reg extracted for optional, separately-confirmed import");

    // ---------- Cancellation leaves no partial package ----------
    Section("Cancellation");
    var pkgCancel = Path.Combine(root, "cancelled.cpb");
    using var cts = new CancellationTokenSource();
    cts.Cancel();
    var backupCancel = await BackupEngine.CreateBackupAsync(new BackupOptions
    {
        UserDataPath = userData,
        SelectedDirectories = dirNames,
        DestinationFile = pkgCancel,
        CheckChromeRunning = false,
    }, null, cts.Token);
    Check(backupCancel.Cancelled && !File.Exists(pkgCancel) && !File.Exists(pkgCancel + ".partial"),
        "cancelled backup leaves no partial package");

    // ---------- Settings / history stores ----------
    Section("Settings + history stores");
    var settingsPath = Path.Combine(root, "settings.json");
    var settings = new AppSettings { DarkTheme = false, EncryptionDefaultOn = true, RegistryBackupDefault = false };
    SettingsStore.Save(settingsPath, settings);
    var loaded = SettingsStore.Load(settingsPath);
    Check(!loaded.DarkTheme && loaded.EncryptionDefaultOn && !loaded.RegistryBackupDefault,
        "settings round-trip (registry default OFF)");
    var history = new HistoryStore(Path.Combine(root, "history.json"));
    history.AddOrUpdate(new HistoryEntry { PackagePath = pkgAll, ProfileCount = 100, Verified = true });
    history.SetVerified(pkgAll, false);
    var history2 = new HistoryStore(Path.Combine(root, "history.json"));
    Check(history2.Entries.Count == 1 && history2.Entries[0].Verified == false, "history persists");

    // Temp decrypted files must not linger.
    var leftovers = Directory.GetFiles(root, "cpb-decrypted-*.zip");
    Check(leftovers.Length == 0, $"no decrypted temp files left behind (found {leftovers.Length})");
}
catch (Exception ex)
{
    failed++;
    Console.WriteLine($"\nUNEXPECTED EXCEPTION: {ex}");
}
finally
{
    try { Directory.Delete(root, recursive: true); } catch { }
}

Console.WriteLine($"\nRESULT: {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
