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
    Check(!restoreUndecided.Success && restoreUndecided.Errors.Any(e => e.Contains("no Add-as-new/Skip/Overwrite")),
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

    // ---------- Restore AddAsNew remapping (v0.1.3): merge beside existing profiles ----------
    Section("Restore AddAsNew: Default + Profile 1 into a PC that already has both");

    // Allocation: next after destination max, gaps not reused, registrations count,
    // reserved plan names skipped only when the candidate lands on them.
    var allocDest = Path.Combine(root, "Alloc", "User Data");
    Directory.CreateDirectory(Path.Combine(allocDest, "Profile 1"));
    Directory.CreateDirectory(Path.Combine(allocDest, "Profile 3"));   // gap at Profile 2
    File.WriteAllText(Path.Combine(allocDest, "Local State"), new JsonObject
    {
        ["profile"] = new JsonObject
        {
            ["info_cache"] = new JsonObject
            {
                ["Profile 7"] = new JsonObject { ["name"] = "Registered Only" },
            },
        },
    }.ToJsonString());
    Check(RestoreEngine.AllocateProfileDirectory(allocDest) == "Profile 8",
        "allocation starts after destination max incl. registrations, gap not reused");
    Check(RestoreEngine.AllocateProfileDirectory(allocDest, new[] { "Profile 8" }) == "Profile 9",
        "allocation skips a reserved candidate name");
    Check(RestoreEngine.AllocateProfileDirectory(allocDest, new[] { "Profile 42" }) == "Profile 8",
        "reserved high number does not push allocation up");

    // Main scenario: 2nd PC already has Default + Profile 1 (logged in), backup has both.
    var secondPc = Path.Combine(root, "SecondPc", "User Data");
    foreach (var dir in new[] { "Default", "Profile 1" })
    {
        Directory.CreateDirectory(Path.Combine(secondPc, dir));
        File.WriteAllText(Path.Combine(secondPc, dir, "Preferences"), "{\"existing\":true}");
        File.WriteAllText(Path.Combine(secondPc, dir, "ONLY-ON-SECOND-PC.txt"), "keep " + dir);
    }
    File.WriteAllText(Path.Combine(secondPc, "Local State"), new JsonObject
    {
        ["os_crypt"] = new JsonObject { ["encrypted_key"] = "U0VDT05ELVBD" },
        ["profile"] = new JsonObject
        {
            ["info_cache"] = new JsonObject
            {
                ["Default"] = new JsonObject { ["name"] = "Existing Default", ["user_name"] = "mine@example.com" },
                ["Profile 1"] = new JsonObject { ["name"] = "Existing One", ["user_name"] = "one@example.com" },
            },
            ["last_used"] = "Default",
            ["last_active_profiles"] = new JsonArray("Default"),
            ["profiles_order"] = new JsonArray("Default", "Profile 1"),
        },
    }.ToJsonString());

    var restoreAddNew = await RestoreEngine.RestoreAsync(new RestoreOptions
    {
        PackagePath = pkgEnc,
        Password = "correct horse battery staple",
        DestinationUserDataPath = secondPc,
        SelectedDirectories = new[] { "Default", "Profile 1" },
        ConflictDecisions = new Dictionary<string, ConflictAction>
        {
            ["Default"] = ConflictAction.AddAsNew,
            ["Profile 1"] = ConflictAction.AddAsNew,
        },
        CheckChromeRunning = false,
        TempFolder = root,
    });
    Check(restoreAddNew.Success, $"AddAsNew restore success ({string.Join("; ", restoreAddNew.Errors)})");
    Check(restoreAddNew.RestoredDirectoryMap.TryGetValue("Default", out var mapDefault) && mapDefault == "Profile 2",
        "backup Default remapped to Profile 2");
    Check(restoreAddNew.RestoredDirectoryMap.TryGetValue("Profile 1", out var mapP1) && mapP1 == "Profile 3",
        "backup Profile 1 remapped to Profile 3");
    Check(restoreAddNew.RemappedProfiles.Count == 2, "report lists both remappings");
    Check(File.Exists(Path.Combine(secondPc, "Default", "ONLY-ON-SECOND-PC.txt")) &&
          File.Exists(Path.Combine(secondPc, "Profile 1", "ONLY-ON-SECOND-PC.txt")),
        "existing profiles on 2nd PC untouched");
    Check(File.ReadAllText(Path.Combine(secondPc, "Profile 2", "Bookmarks")).Contains("BM 0") &&
          File.ReadAllText(Path.Combine(secondPc, "Profile 3", "Bookmarks")).Contains("BM 1"),
        "restored content landed in the new folders");
    var secondRegs = LocalStateService.ReadRegistrations(Path.Combine(secondPc, "Local State"));
    Check(secondRegs.Count == 4, $"2 existing + 2 restored registrations, no duplicates (got {secondRegs.Count})");
    Check(secondRegs["Default"].Name == "Existing Default" && secondRegs["Profile 1"].Name == "Existing One",
        "existing registrations preserved");
    Check(secondRegs["Profile 2"].Name == "Person 0" && secondRegs["Profile 2"].UserName == "person0@example.com" &&
          secondRegs["Profile 3"].Name == "Person 1" && secondRegs["Profile 3"].UserName == "person1@example.com",
        "restored profiles registered under new dirs with original names/accounts");
    var secondLs = JsonNode.Parse(File.ReadAllText(Path.Combine(secondPc, "Local State"))) as JsonObject;
    Check(secondLs?["profile"]?["last_used"]?.GetValue<string>() == "Default",
        "destination last_used kept on merge");
    var order = (secondLs?["profile"]?["profiles_order"] as JsonArray)?
        .Select(n => n?.GetValue<string>()).ToList();
    Check(order != null && order.SequenceEqual(new[] { "Default", "Profile 1", "Profile 2", "Profile 3" }),
        "profiles_order keeps existing order, restored appended");
    var active = (secondLs?["profile"]?["last_active_profiles"] as JsonArray)?
        .Select(n => n?.GetValue<string>()).ToList();
    Check(active != null && active.SequenceEqual(new[] { "Default" }),
        "last_active_profiles unchanged on merge (Chrome will not open all restored)");
    Check(secondLs?["os_crypt"]?["encrypted_key"]?.GetValue<string>() == "U0VDT05ELVBD",
        "destination os_crypt preserved on AddAsNew merge");
    Check(restoreAddNew.SafetyBackupPath != null &&
          File.Exists(Path.Combine(restoreAddNew.SafetyBackupPath, "Local State")) &&
          !Directory.Exists(Path.Combine(restoreAddNew.SafetyBackupPath, "Default")),
        "safety backup holds Local State, existing profiles not copied (nothing overwritten)");

    // Mixed: one collision remapped, non-colliding profiles keep original directories.
    var mixedDest = Path.Combine(root, "Mixed", "User Data");
    Directory.CreateDirectory(Path.Combine(mixedDest, "Profile 1"));
    File.WriteAllText(Path.Combine(mixedDest, "Profile 1", "ONLY-IN-EXISTING.txt"), "keep me");
    File.WriteAllText(Path.Combine(mixedDest, "Local State"), new JsonObject
    {
        ["profile"] = new JsonObject
        {
            ["info_cache"] = new JsonObject
            {
                ["Profile 1"] = new JsonObject { ["name"] = "Existing One" },
            },
            ["last_used"] = "Profile 1",
        },
    }.ToJsonString());
    var restoreMixed = await RestoreEngine.RestoreAsync(new RestoreOptions
    {
        PackagePath = pkgEnc,
        Password = "correct horse battery staple",
        DestinationUserDataPath = mixedDest,
        SelectedDirectories = subset,   // Default, Profile 1 (collides), Profile 42
        ConflictDecisions = new Dictionary<string, ConflictAction>
            { ["Profile 1"] = ConflictAction.AddAsNew },
        CheckChromeRunning = false,
        TempFolder = root,
    });
    Check(restoreMixed.Success, $"mixed AddAsNew restore success ({string.Join("; ", restoreMixed.Errors)})");
    Check(restoreMixed.RestoredDirectoryMap["Default"] == "Default" &&
          restoreMixed.RestoredDirectoryMap["Profile 42"] == "Profile 42" &&
          restoreMixed.RestoredDirectoryMap["Profile 1"] == "Profile 2",
        "mixed: non-colliding keep original dirs, colliding remapped to Profile 2");
    Check(File.Exists(Path.Combine(mixedDest, "Profile 1", "ONLY-IN-EXISTING.txt")) &&
          Directory.Exists(Path.Combine(mixedDest, "Default")) &&
          Directory.Exists(Path.Combine(mixedDest, "Profile 42")),
        "mixed: existing untouched, others restored beside it");
    var mixedRegs = LocalStateService.ReadRegistrations(Path.Combine(mixedDest, "Local State"));
    Check(mixedRegs.Count == 4 && mixedRegs["Profile 1"].Name == "Existing One" &&
          mixedRegs["Profile 2"].Name == "Person 1" && mixedRegs["Default"].Name == "Person 0",
        "mixed: registrations correct, no duplicates");

    // Preferences absolute-path rewrite on remap.
    var remapSource = Path.Combine(root, "RemapSource", "User Data");
    var remapProfile = Path.Combine(remapSource, "Default");
    Directory.CreateDirectory(remapProfile);
    File.WriteAllText(Path.Combine(remapProfile, "Preferences"),
        JsonSerializer.Serialize(new
        {
            profile = new { name = "Remap Person" },
            download = new { default_directory = Path.Combine(remapProfile, "Downloads") },
        }));
    File.WriteAllText(Path.Combine(remapProfile, "Secure Preferences"),
        "{\"extensions\":{\"settings\":{\"abc\":{\"path\":\"" +
        remapProfile.Replace("\\", "/") + "/Extensions/abc\"}}}}");
    File.WriteAllText(Path.Combine(remapProfile, "Bookmarks"), "{\"roots\":{}}");
    File.WriteAllText(Path.Combine(remapSource, "Local State"), new JsonObject
    {
        ["profile"] = new JsonObject
        {
            ["info_cache"] = new JsonObject
            {
                ["Default"] = new JsonObject
                {
                    ["name"] = "Remap Person",
                    ["user_name"] = "remap@example.com",
                    ["avatar_icon"] = "chrome://theme/IDR_PROFILE_AVATAR_7",
                },
            },
            ["last_used"] = "Default",
        },
    }.ToJsonString());
    var pkgRemap = Path.Combine(root, "remap.cpb");
    var backupRemap = await BackupEngine.CreateBackupAsync(new BackupOptions
    {
        UserDataPath = remapSource,
        SelectedDirectories = new[] { "Default" },
        DestinationFile = pkgRemap,
        VerifyAfter = VerifyMode.None,
        CheckChromeRunning = false,
    });
    Check(backupRemap.Success, "remap-source backup success");
    var remapDest = Path.Combine(root, "RemapDest", "User Data");
    Directory.CreateDirectory(Path.Combine(remapDest, "Default"));
    File.WriteAllText(Path.Combine(remapDest, "Default", "ONLY-IN-EXISTING.txt"), "keep me");
    File.WriteAllText(Path.Combine(remapDest, "Local State"), new JsonObject
    {
        ["profile"] = new JsonObject
        {
            ["info_cache"] = new JsonObject
            {
                ["Default"] = new JsonObject { ["name"] = "Existing Default" },
            },
            ["last_used"] = "Default",
        },
    }.ToJsonString());
    var restoreRemap = await RestoreEngine.RestoreAsync(new RestoreOptions
    {
        PackagePath = pkgRemap,
        DestinationUserDataPath = remapDest,
        SelectedDirectories = new[] { "Default" },
        ConflictDecisions = new Dictionary<string, ConflictAction>
            { ["Default"] = ConflictAction.AddAsNew },
        CheckChromeRunning = false,
        TempFolder = root,
    });
    Check(restoreRemap.Success && restoreRemap.RestoredDirectoryMap["Default"] == "Profile 1",
        $"remap restore lands in Profile 1 ({string.Join("; ", restoreRemap.Errors)})");
    var remappedPrefs = File.ReadAllText(Path.Combine(remapDest, "Profile 1", "Preferences"));
    // Parse the JSON value: on Windows the raw file holds the path JSON-escaped
    // (C:\\Users\\...), so a plain substring check against the single-backslash
    // path fails there even when the rewrite worked. The parsed value is the truth.
    var remappedDownloadDir = JsonNode.Parse(remappedPrefs)?["download"]?["default_directory"]
        ?.GetValue<string>();
    Check(remappedDownloadDir == Path.Combine(remapDest, "Profile 1", "Downloads"),
        "Preferences absolute old-folder path rewritten to new folder");
    var remappedSecure = File.ReadAllText(Path.Combine(remapDest, "Profile 1", "Secure Preferences"));
    Check(remappedSecure.Contains(Path.Combine(remapDest, "Profile 1").Replace("\\", "/")) &&
          !remappedSecure.Contains(remapProfile.Replace("\\", "/")),
        "Secure Preferences forward-slash path rewritten to new folder");
    Check(File.Exists(Path.Combine(remapDest, "Default", "ONLY-IN-EXISTING.txt")),
        "remap: existing Default untouched");
    var remapRegs = LocalStateService.ReadRegistrations(Path.Combine(remapDest, "Local State"));
    Check(remapRegs.Count == 2 && remapRegs["Profile 1"].Name == "Remap Person" &&
          remapRegs["Profile 1"].AvatarIcon == "chrome://theme/IDR_PROFILE_AVATAR_7",
        "remap: name/avatar registered under new directory");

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


    // ---------- Live backup (v0.1.1): modes, shared copy, snapshot ----------
    Section("Live backup modes");
    var detectionRunning = new DetectionResult
    {
        UserDataPath = userData, LocalStatePath = Path.Combine(userData, "Local State"),
        UserDataExists = true, LocalStateExists = true, ChromeRunning = true,
        Profiles = detection.Profiles,
    };
    var healthClosedRunning = HealthChecker.CheckBeforeBackup(detectionRunning, dirNames, root,
        encryptionOn: true, tempFolder: null, includeCache: false, BackupMode.ClosedChrome);
    Check(!healthClosedRunning.CanProceed &&
          healthClosedRunning.Items.Any(i => i.Level == HealthLevel.Error && i.Text.Contains("Closed-Chrome")),
        "Chrome running BLOCKS closed-Chrome mode");
    var healthLiveRunning = HealthChecker.CheckBeforeBackup(detectionRunning, dirNames, root,
        encryptionOn: true, tempFolder: null, includeCache: false, BackupMode.Live);
    Check(healthLiveRunning.CanProceed &&
          healthLiveRunning.Items.Any(i => i.Level == HealthLevel.Warning && i.Text.Contains("Live backup")),
        "Chrome running only WARNS in live mode (snapshot method explained)");

    using (var handleClosed = await PackageIO.OpenAsync(pkgAll, null, null))
        Check(handleClosed.Manifest.BackupMode == BackupModes.ClosedChrome,
            "manifest backupMode recorded: closed-chrome");

    // Shared-read fallback: History held open for writing (like Chrome's SQLite),
    // snapshot provider failing (VSS unavailable) + explicit fallback allowed.
    var liveData = Path.Combine(root, "Live User Data");
    var liveProfile = Path.Combine(liveData, "Default");
    Directory.CreateDirectory(liveProfile);
    File.WriteAllText(Path.Combine(liveData, "Local State"),
        "{\"profile\":{\"info_cache\":{\"Default\":{\"name\":\"Live Person\"," +
        "\"user_name\":\"live@example.com\",\"avatar_icon\":\"\"}}}}");
    File.WriteAllText(Path.Combine(liveProfile, "Preferences"), "{\"profile\":{\"name\":\"Live Person\"}}");
    File.WriteAllText(Path.Combine(liveProfile, "Bookmarks"), "{\"roots\":{}}");
    var historyPath = Path.Combine(liveProfile, "History");
    File.WriteAllBytes(Path.Combine(liveProfile, "History-wal"), Encoding.UTF8.GetBytes("wal-sidecar"));
    await using var historyLock = new FileStream(historyPath, FileMode.Create, FileAccess.Write,
        FileShare.ReadWrite | FileShare.Delete);
    historyLock.Write(Encoding.UTF8.GetBytes("live-history-db-content"));
    historyLock.Flush();

    var pkgLive = Path.Combine(root, "live-shared.cpb");
    var backupLive = await BackupEngine.CreateBackupAsync(new BackupOptions
    {
        UserDataPath = liveData, SelectedDirectories = new[] { "Default" },
        DestinationFile = pkgLive, CheckChromeRunning = false,
        Mode = BackupMode.Live, SnapshotProvider = new FakeSnapshotProvider(null),
        AllowSharedCopyFallback = true, VerifyAfter = VerifyMode.Full,
    });
    Check(backupLive.Success && backupLive.BackupMode == BackupModes.LiveSharedCopy,
        "live shared-copy backup succeeds with History held open for writing");
    using (var handleLive = await PackageIO.OpenAsync(pkgLive, null, null))
        Check(handleLive.Manifest.BackupMode == BackupModes.LiveSharedCopy &&
              handleLive.Manifest.Files.Any(f => f.EntryPath == "profiles/Default/History") &&
              handleLive.Manifest.Files.Any(f => f.EntryPath == "profiles/Default/History-wal"),
            "manifest backupMode live-shared-copy; History + -wal sidecar included");

    // A file locked exclusively must be an error + incomplete, never a silent skip.
    var lockedPath = Path.Combine(liveProfile, "Locked.db");
    await using var exclusiveLock = new FileStream(lockedPath, FileMode.Create, FileAccess.Write, FileShare.None);
    exclusiveLock.Write(Encoding.UTF8.GetBytes("locked"));
    exclusiveLock.Flush();
    var pkgLiveLocked = Path.Combine(root, "live-locked.cpb");
    var backupLiveLocked = await BackupEngine.CreateBackupAsync(new BackupOptions
    {
        UserDataPath = liveData, SelectedDirectories = new[] { "Default" },
        DestinationFile = pkgLiveLocked, CheckChromeRunning = false,
        Mode = BackupMode.Live, SnapshotProvider = new FakeSnapshotProvider(null),
        AllowSharedCopyFallback = true, VerifyAfter = VerifyMode.None,
    });
    Check(!backupLiveLocked.Complete &&
          backupLiveLocked.Errors.Any(e => e.Contains("Locked.db")) &&
          File.Exists(pkgLiveLocked),
        "exclusively locked file = error + incomplete package (never silent)");

    // Snapshot path (fake provider; real VSS needs Windows + admin).
    var fakeSnapshot = new FakeSnapshot(userData);
    var pkgVss = Path.Combine(root, "live-vss.cpb");
    var backupVss = await BackupEngine.CreateBackupAsync(new BackupOptions
    {
        UserDataPath = userData, SelectedDirectories = new[] { "Default" },
        DestinationFile = pkgVss, CheckChromeRunning = false,
        Mode = BackupMode.Live, SnapshotProvider = new FakeSnapshotProvider(fakeSnapshot),
        AllowSharedCopyFallback = false, VerifyAfter = VerifyMode.Quick,
    });
    Check(backupVss.Success && backupVss.BackupMode == BackupModes.LiveVss && fakeSnapshot.Disposed,
        "live snapshot backup: mode live-vss, snapshot always deleted afterwards");
    using (var handleVss = await PackageIO.OpenAsync(pkgVss, null, null))
        Check(handleVss.Manifest.BackupMode == BackupModes.LiveVss,
            "manifest backupMode recorded: live-vss");

    // ---------- Auto destination drive selection (v0.1.1) ----------
    Section("Auto destination drive selection");
    const long GB = 1024L * 1024 * 1024;
    DriveCandidate Cand(string root, DriveType type, long freeGb, bool ready = true,
                        bool system = false, bool userData = false) => new()
    {
        Root = root, Type = type, IsReady = ready, FreeBytes = freeGb * GB,
        TotalBytes = 500 * GB, IsSystemDrive = system, ContainsUserData = userData,
    };
    var cDrive = Cand(@"C:\", DriveType.Fixed, 60, system: true, userData: true);
    const string userDataWin = @"C:\Users\Test\AppData\Local\Google\Chrome\User Data";
    const string fallback = @"C:\Users\Test\Documents";

    var pickExternal = DriveSelector.Choose(
        new[] { cDrive, Cand(@"D:\", DriveType.Fixed, 200), Cand(@"E:\", DriveType.Removable, 100) },
        10 * GB, fallback, userDataWin);
    Check(pickExternal.Kind == DriveChoiceKind.ExternalDrive &&
          pickExternal.Folder == @"E:\ChromeProfileBackups" && pickExternal.EnoughSpace &&
          !pickExternal.SameDriveAsUserData,
        "external drive preferred over other partition");

    var pickPartition = DriveSelector.Choose(
        new[] { cDrive, Cand(@"D:\", DriveType.Fixed, 200) }, 10 * GB, fallback, userDataWin);
    Check(pickPartition.Kind == DriveChoiceKind.OtherPartition &&
          pickPartition.Folder == @"D:\ChromeProfileBackups" && pickPartition.EnoughSpace,
        "other partition preferred over system drive C:");

    var pickMostFree = DriveSelector.Choose(
        new[] { cDrive, Cand(@"D:\", DriveType.Fixed, 50), Cand(@"F:\", DriveType.Fixed, 300) },
        10 * GB, fallback, userDataWin);
    Check(pickMostFree.Root == @"F:\", "most free partition wins");

    var pickShort = DriveSelector.Choose(
        new[] { cDrive, Cand(@"D:\", DriveType.Fixed, 5) }, 10 * GB, fallback, userDataWin);
    Check(pickShort.Kind == DriveChoiceKind.InsufficientSpace && !pickShort.EnoughSpace &&
          pickShort.Folder == @"D:\ChromeProfileBackups",
        "insufficient space: best non-system drive chosen but flagged");

    var pickMargin = DriveSelector.Choose(
        new[] { cDrive, Cand(@"E:\", DriveType.Removable, 10), Cand(@"D:\", DriveType.Fixed, 200) },
        10 * GB, fallback, userDataWin);
    Check(pickMargin.Kind == DriveChoiceKind.OtherPartition,
        "estimate + 5% margin: external with exactly estimate free is not enough");

    var pickOnlyC = DriveSelector.Choose(new[] { cDrive }, 10 * GB, fallback, userDataWin);
    Check(pickOnlyC.Kind == DriveChoiceKind.FallbackSameDrive &&
          pickOnlyC.Folder == fallback && pickOnlyC.SameDriveAsUserData,
        "only C: exists: fallback folder with same-drive flag");

    var pickNotReady = DriveSelector.Choose(
        new[] { cDrive, Cand(@"E:\", DriveType.Removable, 500, ready: false),
                Cand(@"D:\", DriveType.Fixed, 200) },
        10 * GB, fallback, userDataWin);
    Check(pickNotReady.Kind == DriveChoiceKind.OtherPartition && pickNotReady.Root == @"D:\",
        "not-ready drives are ignored");

    Check(DriveSelector.IsSameDrive(@"C:\Users\Test\Downloads", userDataWin) &&
          !DriveSelector.IsSameDrive(@"D:\ChromeProfileBackups", userDataWin),
        "same-drive detection for health-check warning");

    // ---------- Settings / history stores ----------
    Section("Settings + history stores");
    var settingsPath = Path.Combine(root, "settings.json");
    var settings = new AppSettings { DarkTheme = false, EncryptionDefaultOn = true, RegistryBackupDefault = false };
    SettingsStore.Save(settingsPath, settings);
    var loaded = SettingsStore.Load(settingsPath);
    Check(!loaded.DarkTheme && loaded.EncryptionDefaultOn && !loaded.RegistryBackupDefault,
        "settings round-trip (registry default OFF)");
    var fresh = new AppSettings();
    Check(fresh.EncryptionDefaultOn && !fresh.IncludeCacheDefault && fresh.AutoSelectBackupDrive &&
          !fresh.RegistryBackupDefault && fresh.LiveBackupDefault,
        "fresh-install defaults: encryption ON, cache OFF, auto-drive ON, registry OFF, live backup ON");
    // A v0.1.0 settings file (no auto-drive fields) must keep the user's saved
    // encryption/cache choices — never silently flipped by the update.
    var oldSettingsPath = Path.Combine(root, "settings-v010.json");
    File.WriteAllText(oldSettingsPath,
        "{\"defaultBackupFolder\":\"C:\\\\Users\\\\Test\\\\Downloads\"," +
        "\"encryptionDefaultOn\":false,\"includeCacheDefault\":true}");
    var upgraded = SettingsStore.Load(oldSettingsPath);
    Check(!upgraded.EncryptionDefaultOn && upgraded.IncludeCacheDefault &&
          upgraded.AutoSelectBackupDrive && !upgraded.BackupDestinationUserChosen,
        "v0.1.0 saved choices preserved; new auto-drive default ON");
    var history = new HistoryStore(Path.Combine(root, "history.json"));
    history.AddOrUpdate(new HistoryEntry { PackagePath = pkgAll, ProfileCount = 100, Verified = true });
    history.SetVerified(pkgAll, false);
    var history2 = new HistoryStore(Path.Combine(root, "history.json"));
    Check(history2.Entries.Count == 1 && history2.Entries[0].Verified == false, "history persists");


    // ---------- v0.1.3 hardening ----------
    Section("v0.1.3: Windows username path remapping (runs on Linux too)");
    {
        // Source PC: C:\Users\Isaac PC (space in username). Destination: C:\Users\Ahmed.
        var mappings = PathRemapper.BuildMappings(
            @"C:\Users\Isaac PC\AppData\Local\Google\Chrome\User Data", "Default",
            @"C:\Users\Ahmed\AppData\Local\Google\Chrome\User Data", "Profile 2");
        Check(mappings.Count == 3, "mappings: profile folder + User Data + user root");
        Check(PathRemapper.UserProfileRootOf(
                @"C:\Users\Isaac PC\AppData\Local\Google\Chrome\User Data") == @"C:\Users\Isaac PC",
            "user root derived, space in username kept");
        Check(PathRemapper.UserNameOf(
                @"C:\Users\Isaac PC\AppData\Local\Google\Chrome\User Data") == "Isaac PC",
            "username derived");

        // JSON-escaped spelling (what Preferences actually contains on Windows).
        var json = "{\"download\":{\"default_directory\":\"" +
                   @"C:\\Users\\Isaac PC\\AppData\\Local\\Google\\Chrome\\User Data\\Default\\Downloads" +
                   "\"},\"other\":\"" + @"C:\\Users\\Isaac PC\\Documents" + "\"}";
        var (rewrittenJson, jsonCount) = PathRemapper.RewriteText(json, mappings);
        var parsedDir = JsonNode.Parse(rewrittenJson)?["download"]?["default_directory"]?.GetValue<string>();
        Check(parsedDir == @"C:\Users\Ahmed\AppData\Local\Google\Chrome\User Data\Profile 2\Downloads",
            "JSON-escaped path rewritten to new username + remapped folder");
        Check(JsonNode.Parse(rewrittenJson)?["other"]?.GetValue<string>() == @"C:\Users\Ahmed\Documents",
            "user-root path outside Chrome rewritten to new username");
        Check(jsonCount == 2, $"both references counted (got {jsonCount})");

        // Plain + forward-slash spellings.
        var plain = @"path=C:\Users\Isaac PC\AppData\Local\Google\Chrome\User Data\Default\Bookmarks";
        var (rewrittenPlain, _) = PathRemapper.RewriteText(plain, mappings);
        Check(rewrittenPlain.Contains(@"C:\Users\Ahmed\AppData\Local\Google\Chrome\User Data\Profile 2\Bookmarks"),
            "plain backslash path rewritten");
        var fwd = "path=C:/Users/Isaac PC/AppData/Local/Google/Chrome/User Data/Default/Extensions";
        var (rewrittenFwd, _) = PathRemapper.RewriteText(fwd, mappings);
        Check(rewrittenFwd.Contains("C:/Users/Ahmed/AppData/Local/Google/Chrome/User Data/Profile 2/Extensions"),
            "forward-slash path rewritten keeping forward slashes");

        // Boundary: "Profile 1" mapping must not rewrite inside "Profile 12".
        var boundaryMappings = PathRemapper.BuildMappings(
            @"C:\Users\Isaac PC\AppData\Local\Google\Chrome\User Data", "Profile 1",
            @"C:\Users\Ahmed\AppData\Local\Google\Chrome\User Data", "Profile 5");
        var boundary = @"C:\Users\Isaac PC\AppData\Local\Google\Chrome\User Data\Profile 12\Preferences";
        var (rewrittenBoundary, _) = PathRemapper.RewriteText(boundary, boundaryMappings);
        Check(rewrittenBoundary.Contains(@"\Profile 12\Preferences") &&
              !rewrittenBoundary.Contains(@"\Profile 52"),
            "boundary: Profile 1 mapping does not corrupt Profile 12");
    }

    Section("v0.1.3: backup filename collision never overwrites");
    {
        var collisionFile = Path.Combine(root, "Chrome_Backup_2027_01_01.cpb");
        File.WriteAllText(collisionFile, "old backup - do not touch");
        var resolved = BackupEngine.ResolveDestinationFile(collisionFile);
        Check(resolved != collisionFile && !File.Exists(resolved) &&
              File.ReadAllText(collisionFile) == "old backup - do not touch",
            "existing backup kept, new time-suffixed name chosen");
        var freeName = Path.Combine(root, "brand-new.cpb");
        Check(BackupEngine.ResolveDestinationFile(freeName) == freeName,
            "free name returned unchanged");

        // End-to-end: backing up onto an existing file renames instead of overwriting.
        var collisionBackup = await BackupEngine.CreateBackupAsync(new BackupOptions
        {
            UserDataPath = userData,
            SelectedDirectories = new[] { "Default" },
            DestinationFile = collisionFile,
            VerifyAfter = VerifyMode.None,
            CheckChromeRunning = false,
        });
        Check(collisionBackup.Success && collisionBackup.DestinationRenamed &&
              collisionBackup.PackagePath != collisionFile &&
              File.ReadAllText(collisionFile) == "old backup - do not touch" &&
              File.Exists(collisionBackup.PackagePath),
            "backup onto existing file auto-renames, old backup untouched");
        Check(!string.IsNullOrEmpty(collisionBackup.BackupId), "backup carries a BackupId");
    }

    Section("v0.1.3: duplicate + stale detection");
    {
        var dupDest = Path.Combine(root, "DupDest", "User Data");
        Directory.CreateDirectory(Path.Combine(dupDest, "Profile 9"));
        File.WriteAllText(Path.Combine(dupDest, "Profile 9", "Preferences"), "{}");
        File.WriteAllText(Path.Combine(dupDest, "Local State"), new JsonObject
        {
            ["profile"] = new JsonObject
            {
                ["info_cache"] = new JsonObject
                {
                    ["Profile 9"] = new JsonObject
                        { ["name"] = "Someone Else", ["user_name"] = "person0@example.com" },
                    ["Profile 10"] = new JsonObject
                        { ["name"] = "Person 1", ["user_name"] = "other@example.com" },
                    ["Profile 77"] = new JsonObject
                        { ["name"] = "Ghost", ["user_name"] = "ghost@example.com" },
                },
                ["last_used"] = "Profile 9",
            },
        }.ToJsonString());
        using var dupHandle = await PackageIO.OpenAsync(pkgAll, null, root);
        var duplicates = RestoreEngine.FindDuplicates(
            dupHandle.Manifest, new[] { "Default", "Profile 1", "Profile 2" }, dupDest);
        Check(duplicates.Count == 2 &&
              duplicates.Any(d => d.DirectoryName == "Default" && d.Reason.Contains("same account")) &&
              duplicates.Any(d => d.DirectoryName == "Profile 1" && d.Reason.Contains("same profile name")),
            "duplicate account + duplicate name both detected");
        var stale = RestoreEngine.FindStaleRegistrations(dupDest);
        Check(stale.Count == 2 && stale.Any(x => x.StartsWith("Profile 77")) &&
              stale.Any(x => x.StartsWith("Profile 10")),
            "stale registrations (missing folders) reported, existing folder not flagged");
    }

    Section("v0.1.3: corrupt destination Local State + undo restore");
    {
        var undoDest = Path.Combine(root, "UndoDest", "User Data");
        Directory.CreateDirectory(Path.Combine(undoDest, "Default"));
        File.WriteAllText(Path.Combine(undoDest, "Default", "ONLY-IN-EXISTING.txt"), "keep me");
        File.WriteAllText(Path.Combine(undoDest, "Default", "Preferences"), "{\"profile\":{\"name\":\"Existing\"}}");
        File.WriteAllText(Path.Combine(undoDest, "Local State"), "this is { not json !!!");
        var recordPath = Path.Combine(root, "last-restore.json");
        var restoreUndo = await RestoreEngine.RestoreAsync(new RestoreOptions
        {
            PackagePath = pkgRemap,
            DestinationUserDataPath = undoDest,
            SelectedDirectories = new[] { "Default" },
            ConflictDecisions = new Dictionary<string, ConflictAction>
                { ["Default"] = ConflictAction.AddAsNew },
            CheckChromeRunning = false,
            TempFolder = root,
            LastRestoreRecordPath = recordPath,
        });
        Check(restoreUndo.Success, $"restore over corrupt Local State succeeds ({string.Join("; ", restoreUndo.Errors)})");
        Check(Directory.GetFiles(undoDest, "Local State.corrupt-*").Length == 1,
            "corrupt Local State kept aside as .corrupt-<time>");
        Check(restoreUndo.LocalStateAction.Contains("CORRUPT"),
            "corrupt Local State clearly reported");
        Check(restoreUndo.UndoAvailable && File.Exists(recordPath), "undo record saved");
        Check(Directory.Exists(Path.Combine(undoDest, "Profile 1")), "restored profile added beside existing");

        var undo = RestoreEngine.UndoLastRestore(recordPath, checkChromeRunning: false);
        Check(undo.Success, $"undo succeeds ({string.Join("; ", undo.Errors)})");
        Check(!Directory.Exists(Path.Combine(undoDest, "Profile 1")),
            "undo removes the profile the restore added");
        Check(File.Exists(Path.Combine(undoDest, "Default", "ONLY-IN-EXISTING.txt")),
            "undo leaves the pre-existing profile untouched");
        Check(File.ReadAllText(Path.Combine(undoDest, "Local State")) == "this is { not json !!!",
            "undo puts back the previous Local State exactly");
        Check(!File.Exists(recordPath), "undo record cleared (cannot undo twice)");
        var undoAgain = RestoreEngine.UndoLastRestore(recordPath, checkChromeRunning: false);
        Check(!undoAgain.Success, "second undo refused cleanly");
    }

    Section("v0.1.3: history missing marker");
    {
        var entry = new HistoryEntry { PackagePath = Path.Combine(root, "moved-away.cpb") };
        Check(entry.IsMissing, "history entry for moved file marked missing");
        var present = new HistoryEntry { PackagePath = pkgAll };
        Check(!present.IsMissing, "history entry for existing file not missing");
    }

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


    // ---------- v0.1.4: login transfer help (honest DPAPI guidance) ----------
    Section("v0.1.4: login transfer help text");
    Check(LoginTransferHelp.PasswordManagerSettingsUrl == "chrome://password-manager/settings",
        "official Chrome password manager settings URL");
    Check(LoginTransferHelp.FullText.Contains("DPAPI") &&
          LoginTransferHelp.FullText.Contains("app-bound"),
        "explains DPAPI + app-bound encryption lock to old Windows user");
    Check(LoginTransferHelp.FullText.Contains("Export passwords") &&
          LoginTransferHelp.FullText.Contains("Import passwords"),
        "official Chrome CSV export/import steps included");
    Check(LoginTransferHelp.FullText.Contains("PLAIN TEXT") &&
          LoginTransferHelp.FullText.Contains("Delete it securely"),
        "CSV plain-text danger + secure delete warning included");
    Check(LoginTransferHelp.ShortExplanation.Contains("no data is lost") &&
          LoginTransferHelp.ShortExplanation.Contains("open tabs are restored"),
        "short text: no data loss, tabs restored, sign in once");
    Check(!LoginTransferHelp.FullText.Contains("guarantee") &&
          LoginTransferHelp.FullText.Contains("does not extract passwords"),
        "no false promise; no password extraction/bypass");


    // ---------- v0.1.4: bookmarks verification ----------
    Section("v0.1.4: bookmarks counting + restore proof");
    var nestedJson = """
        {"roots":{
          "bookmark_bar":{"type":"folder","children":[
            {"type":"url","name":"A","url":"https://a.example"},
            {"type":"folder","name":"F","children":[
              {"type":"url","name":"B","url":"https://b.example"},
              {"type":"folder","name":"G","children":[
                {"type":"url","name":"C","url":"https://c.example"}]}]}]},
          "other":{"type":"folder","children":[
            {"type":"url","name":"D","url":"https://d.example"}]},
          "synced":{"type":"folder","children":[]}}}
        """;
    var nested = BookmarksCounter.CountInJson(nestedJson);
    Check(nested.Ok && nested.Count == 4, $"nested folders counted across roots (got {nested.Count})");
    var corrupt = BookmarksCounter.CountInJson("{not json");
    Check(corrupt.Count == 0 && corrupt.Error != null, "corrupt Bookmarks JSON = 0 + error, no crash");
    var missing = BookmarksCounter.CountInProfileFolder(Path.Combine(root, "no-such-profile"));
    Check(missing.Count == 0 && !missing.FilePresent, "missing Bookmarks file = 0, FilePresent false");

    // Integration: one profile with 3 bookmarks, one (like owner's TNT) with no
    // Bookmarks file at all — manifest + restore report must prove both.
    var bmData = Path.Combine(root, "Bookmarks User Data");
    Directory.CreateDirectory(Path.Combine(bmData, "Default"));
    Directory.CreateDirectory(Path.Combine(bmData, "Profile 1"));
    File.WriteAllText(Path.Combine(bmData, "Default", "Preferences"), "{\"profile\":{\"name\":\"HasBM\"}}");
    File.WriteAllText(Path.Combine(bmData, "Profile 1", "Preferences"), "{\"profile\":{\"name\":\"TNT\"}}");
    File.WriteAllText(Path.Combine(bmData, "Default", "Bookmarks"), """
        {"roots":{"bookmark_bar":{"type":"folder","children":[
          {"type":"url","name":"1","url":"https://1.example"},
          {"type":"folder","name":"F","children":[
            {"type":"url","name":"2","url":"https://2.example"}]}]},
         "other":{"type":"folder","children":[
          {"type":"url","name":"3","url":"https://3.example"}]}}}
        """);
    File.WriteAllText(Path.Combine(bmData, "Local State"),
        "{\"profile\":{\"info_cache\":{\"Default\":{\"name\":\"HasBM\"},\"Profile 1\":{\"name\":\"TNT\"}},\"last_used\":\"Default\"}}");
    var bmDetection = await ProfileDetector.DetectAsync(bmData);
    var bmHealth = HealthChecker.CheckBeforeBackup(bmDetection,
        new List<string> { "Default", "Profile 1" }, root,
        encryptionOn: true, tempFolder: root, includeCache: false);
    Check(bmHealth.Items.Any(i => i.Text.Contains("3 local + 0 account bookmark(s) will be backed up")),
        "health check reports bookmark count per profile");
    Check(bmHealth.Items.Any(i => i.Level == HealthLevel.Warning &&
                                  i.Text.Contains("0 bookmarks") && i.Text.Contains("TNT")),
        "health check warns 0 bookmarks when Bookmarks file missing (TNT case)");
    var bmPkg = Path.Combine(root, "bookmarks.cpb");
    var bmBackup = await BackupEngine.CreateBackupAsync(new BackupOptions
    {
        UserDataPath = bmData,
        SelectedDirectories = new List<string> { "Default", "Profile 1" },
        DestinationFile = bmPkg,
        CheckChromeRunning = false,
        ProfileMetadata = bmDetection.Profiles.ToDictionary(
            p => p.DirectoryName, StringComparer.OrdinalIgnoreCase),
    });
    Check(bmBackup.Success && bmBackup.Warnings.Any(w => w.Contains("0 bookmarks")),
        "backup warns 0 bookmarks for missing-Bookmarks profile");
    using (var handle = await PackageIO.OpenAsync(bmPkg, null))
    {
        Check(handle.Manifest.Profiles.First(p => p.DirectoryName == "Default").BookmarkCount == 3,
            "manifest stores bookmark count 3");
        Check(handle.Manifest.Profiles.First(p => p.DirectoryName == "Profile 1").BookmarkCount == 0,
            "manifest stores bookmark count 0 for TNT-like profile");
    }
    var bmDest = Path.Combine(root, "Bookmarks Restore Dest");
    var bmRestore = await RestoreEngine.RestoreAsync(new RestoreOptions
    {
        PackagePath = bmPkg,
        DestinationUserDataPath = bmDest,
        SelectedDirectories = new List<string> { "Default", "Profile 1" },
        CheckChromeRunning = false,
    });
    Check(bmRestore.Success &&
          bmRestore.RestoredBookmarkCounts.GetValueOrDefault("Default") == 3 &&
          bmRestore.RestoredBookmarkCounts.GetValueOrDefault("Profile 1") == 0,
        "restore recounts bookmarks per restored profile");
    Check(bmRestore.BookmarkSummary.Any(l => l.Contains("3 bookmark(s) restored")) &&
          bmRestore.BookmarkSummary.Any(l => l.Contains("0 bookmarks (none in backup")),
        "restore summary distinguishes restored vs none-in-backup");
    Check(bmRestore.LogText.Contains("Ctrl+Shift+B"),
        "restore log carries bookmarks visibility note");

    // ---------- v0.1.5: account bookmarks merge (show without login) ----------
    Section("v0.1.5: account bookmarks merge");
    string BmJson(string barChildren, string otherChildren = "") => $$$"""
        {"checksum":"deadbeef","roots":{
          "bookmark_bar":{"type":"folder","name":"Bookmarks bar","id":"1","children":[{{{barChildren}}}]},
          "other":{"type":"folder","name":"Other bookmarks","id":"2","children":[{{{otherChildren}}}]},
          "synced":{"type":"folder","name":"Mobile bookmarks","id":"3","children":[]}},"version":1}
        """;
    string UrlNode(string name, string url, string id = "5", string guid = "guid-x") =>
        $$"""{"type":"url","name":"{{name}}","url":"{{url}}","id":"{{id}}","guid":"{{guid}}"}""";

    // Account-only (owner case): no local Bookmarks -> created from account tree.
    var acctOnly = Path.Combine(root, "merge-acct-only"); Directory.CreateDirectory(acctOnly);
    File.WriteAllText(Path.Combine(acctOnly, "Account Bookmarks"),
        BmJson(UrlNode("Site A", "https://a.example") + "," + UrlNode("Site B", "https://b.example", "6", "guid-y")));
    var r1 = BookmarksMerge.MergeAccountIntoLocal(acctOnly);
    Check(r1.Added == 2 && r1.FinalCount == 2 && r1.Modified &&
          BookmarksCounter.CountInProfileFolder(acctOnly).Count == 2,
        "account-only: local Bookmarks created, bookmarks show without login");
    Check(!File.ReadAllText(Path.Combine(acctOnly, "Bookmarks")).Contains("checksum"),
        "merged Bookmarks has no stale checksum (Chrome regenerates)");

    // Both, with duplicate + nested folder merge + id/guid conflicts.
    var both = Path.Combine(root, "merge-both"); Directory.CreateDirectory(both);
    File.WriteAllText(Path.Combine(both, "Bookmarks"), BmJson(
        UrlNode("Dup", "https://dup.example", "5", "same-guid") + "," +
        """{"type":"folder","name":"Work","id":"7","guid":"folder-guid","children":[""" +
        UrlNode("Inside", "https://inside.example", "8", "inside-guid") + "]}"));
    File.WriteAllText(Path.Combine(both, "Account Bookmarks"), BmJson(
        UrlNode("Dup", "https://dup.example", "5", "same-guid") + "," +
        UrlNode("New", "https://new.example", "5", "same-guid") + "," +
        """{"type":"folder","name":"Work","id":"7","guid":"folder-guid","children":[""" +
        UrlNode("Inside", "https://inside.example", "8", "inside-guid") + "," +
        UrlNode("Deep", "https://deep.example", "9", "deep-guid") + "]}",
        UrlNode("Other1", "https://other.example", "10", "other-guid")));
    var r2 = BookmarksMerge.MergeAccountIntoLocal(both);
    Check(r2.AccountCount == 5 && r2.Added == 3 && r2.DuplicatesSkipped == 2 &&
          r2.FinalCount == 5, $"both: dedupe by folder+name+url, nested merge (added {r2.Added}, dup {r2.DuplicatesSkipped}, final {r2.FinalCount})");
    Check(File.Exists(Path.Combine(both, "Bookmarks.before-merge")),
        "modified local Bookmarks keeps .before-merge copy");
    var mergedText = File.ReadAllText(Path.Combine(both, "Bookmarks"));
    var ids = System.Text.RegularExpressions.Regex.Matches(mergedText, "\"id\":\"(\\d+)\"")
        .Select(m => m.Groups[1].Value).ToList();
    var guids = System.Text.RegularExpressions.Regex.Matches(mergedText, "\"guid\":\"([^\"]+)\"")
        .Select(m => m.Groups[1].Value).ToList();
    Check(ids.Distinct().Count() == ids.Count && guids.Distinct().Count() == guids.Count,
        "merged ids/guids unique despite conflicts in source files");

    // Local-only: no account file -> untouched.
    var localOnlyDir = Path.Combine(root, "merge-local-only"); Directory.CreateDirectory(localOnlyDir);
    File.WriteAllText(Path.Combine(localOnlyDir, "Bookmarks"),
        BmJson(UrlNode("Solo", "https://solo.example")));
    var r3 = BookmarksMerge.MergeAccountIntoLocal(localOnlyDir);
    Check(!r3.AccountFilePresent && !r3.Modified && r3.FinalCount == 1 &&
          !File.Exists(Path.Combine(localOnlyDir, "Bookmarks.before-merge")),
        "local-only: untouched, no merge copy");

    // Corrupt account file: local untouched, error reported.
    var corruptAcct = Path.Combine(root, "merge-corrupt-acct"); Directory.CreateDirectory(corruptAcct);
    File.WriteAllText(Path.Combine(corruptAcct, "Bookmarks"),
        BmJson(UrlNode("Keep", "https://keep.example")));
    File.WriteAllText(Path.Combine(corruptAcct, "Account Bookmarks"), "{broken");
    var r4 = BookmarksMerge.MergeAccountIntoLocal(corruptAcct);
    Check(r4.Error != null && !r4.Modified &&
          BookmarksCounter.CountInProfileFolder(corruptAcct).Count == 1,
        "corrupt Account Bookmarks: local untouched, error reported");

    // Corrupt local + good account: original preserved, rebuilt from account.
    var corruptLocal = Path.Combine(root, "merge-corrupt-local"); Directory.CreateDirectory(corruptLocal);
    File.WriteAllText(Path.Combine(corruptLocal, "Bookmarks"), "{broken local");
    File.WriteAllText(Path.Combine(corruptLocal, "Account Bookmarks"),
        BmJson(UrlNode("Saved", "https://saved.example")));
    var r5 = BookmarksMerge.MergeAccountIntoLocal(corruptLocal);
    Check(r5.FinalCount == 1 &&
          File.ReadAllText(Path.Combine(corruptLocal, "Bookmarks.before-merge")).Contains("broken local"),
        "corrupt local Bookmarks preserved as .before-merge, rebuilt from account");

    // Integration: signed-in profile (account bookmarks only) backup -> restore
    // to a fresh PC; bookmarks must be in local Bookmarks without login.
    var acctData = Path.Combine(root, "Account Bookmarks User Data");
    Directory.CreateDirectory(Path.Combine(acctData, "Default"));
    File.WriteAllText(Path.Combine(acctData, "Default", "Preferences"), "{\"profile\":{\"name\":\"SignedIn\"}}");
    File.WriteAllText(Path.Combine(acctData, "Default", "Account Bookmarks"), BmJson(
        UrlNode("Gmail", "https://mail.google.com") + "," +
        UrlNode("News", "https://news.example", "6", "guid-n")));
    File.WriteAllText(Path.Combine(acctData, "Local State"),
        "{\"profile\":{\"info_cache\":{\"Default\":{\"name\":\"SignedIn\",\"user_name\":\"a@gmail.com\"}},\"last_used\":\"Default\"}}");
    var acctDetection = await ProfileDetector.DetectAsync(acctData);
    Check(acctDetection.Profiles[0].HasAccountBookmarks &&
          !acctDetection.Profiles[0].Issues.Any(i => i.Contains("Bookmarks")),
        "detection: account bookmarks count as bookmarks present (no false issue)");
    var acctHealth = HealthChecker.CheckBeforeBackup(acctDetection,
        new List<string> { "Default" }, root, encryptionOn: true, tempFolder: root,
        includeCache: false);
    Check(acctHealth.Items.Any(i => i.Text.Contains("0 local + 2 account bookmark(s)")),
        "health check counts local + account bookmarks separately");
    var acctPkg = Path.Combine(root, "account-bookmarks.cpb");
    var acctBackup = await BackupEngine.CreateBackupAsync(new BackupOptions
    {
        UserDataPath = acctData,
        SelectedDirectories = new List<string> { "Default" },
        DestinationFile = acctPkg,
        CheckChromeRunning = false,
        ProfileMetadata = acctDetection.Profiles.ToDictionary(
            p => p.DirectoryName, StringComparer.OrdinalIgnoreCase),
    });
    Check(acctBackup.Success && !acctBackup.Warnings.Any(w => w.Contains("0 bookmarks")),
        "backup of account-bookmarks profile has no false 0-bookmarks warning");
    using (var handle = await PackageIO.OpenAsync(acctPkg, null))
        Check(handle.Manifest.Profiles[0].BookmarkCount == 0 &&
              handle.Manifest.Profiles[0].AccountBookmarkCount == 2,
            "manifest stores local 0 + account 2 bookmark counts");
    var acctDest = Path.Combine(root, "Account Bookmarks Restore Dest");
    var acctRestore = await RestoreEngine.RestoreAsync(new RestoreOptions
    {
        PackagePath = acctPkg,
        DestinationUserDataPath = acctDest,
        SelectedDirectories = new List<string> { "Default" },
        CheckChromeRunning = false,
    });
    Check(acctRestore.Success &&
          acctRestore.RestoredBookmarkCounts.GetValueOrDefault("Default") == 2 &&
          acctRestore.MergedAccountBookmarkCounts.GetValueOrDefault("Default") == 2 &&
          BookmarksCounter.CountInProfileFolder(Path.Combine(acctDest, "Default")).Count == 2,
        "restore merges account bookmarks into local Bookmarks (show without login)");
    Check(acctRestore.BookmarkSummary.Any(l => l.Contains("merged") &&
                                               l.Contains("without login")),
        "restore summary says account bookmarks merged, show without login");

Console.WriteLine($"\nRESULT: {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

/// <summary>Test double for the Windows VSS provider (real VSS needs Windows + admin).</summary>
sealed class FakeSnapshot : IBackupSnapshot
{
    public FakeSnapshot(string snapshotUserDataPath) => SnapshotUserDataPath = snapshotUserDataPath;
    public string SnapshotUserDataPath { get; }
    public string Description => "fake snapshot (tests)";
    public bool Disposed { get; private set; }
    public void Dispose() => Disposed = true;
}

sealed class FakeSnapshotProvider : ISnapshotProvider
{
    private readonly IBackupSnapshot? _snapshot;
    public FakeSnapshotProvider(IBackupSnapshot? snapshot) => _snapshot = snapshot;
    public Task<SnapshotAttempt> TryCreateAsync(string userDataPath, CancellationToken ct = default) =>
        Task.FromResult(_snapshot != null
            ? SnapshotAttempt.Ok(_snapshot)
            : SnapshotAttempt.Fail("fake VSS unavailable (tests)"));
}
