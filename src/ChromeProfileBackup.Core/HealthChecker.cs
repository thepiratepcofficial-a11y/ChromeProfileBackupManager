namespace ChromeProfileBackup.Core;

/// <summary>
/// Pre-backup health check (owner-requested): before any backup starts, verify the
/// selected profiles are accessible, flag incomplete/corrupt ones, check Chrome is
/// closed and that destination (and temp, for encryption) disk space is enough.
/// The UI shows this list and asks for final confirmation.
/// </summary>
public static class HealthChecker
{
    public static HealthReport CheckBeforeBackup(
        DetectionResult detection,
        IReadOnlyList<string> selectedDirectories,
        string destinationFolder,
        bool encryptionOn,
        string? tempFolder,
        bool includeCache,
        BackupMode mode = BackupMode.ClosedChrome)
    {
        var report = new HealthReport();
        void Add(HealthLevel level, string text) => report.Items.Add(new HealthItem { Level = level, Text = text });

        if (!detection.UserDataExists)
        {
            Add(HealthLevel.Error, $"Chrome User Data folder not found: {detection.UserDataPath}");
            return report;
        }
        Add(HealthLevel.Ok, $"Chrome User Data found: {detection.UserDataPath}");

        if (!detection.LocalStateExists)
            Add(HealthLevel.Error, "Local State file is missing — backup cannot continue without it " +
                                   "(profiles could not be registered on restore).");
        else if (detection.LocalStateError != null)
            Add(HealthLevel.Error, detection.LocalStateError);
        else
            Add(HealthLevel.Ok, "Local State file present and readable (mandatory profile registration data).");

        if (detection.ChromeRunning && mode == BackupMode.ClosedChrome)
            Add(HealthLevel.Error, "Google Chrome is running and Closed-Chrome backup is selected. " +
                                   "Close all Chrome windows, or switch to Live backup (Chrome can stay open). " +
                                   "This app never closes Chrome for you.");
        else if (detection.ChromeRunning)
            Add(HealthLevel.Warning,
                "Google Chrome is running — Live backup selected, so Chrome can stay open. A Windows " +
                "Volume Shadow Copy snapshot will be taken (one admin/UAC prompt) and files copied from " +
                "the snapshot, point-in-time consistent. If the snapshot is unavailable you will be " +
                "asked before any shared-read fallback copy.");
        else
            Add(HealthLevel.Ok, mode == BackupMode.Live
                ? "Chrome is closed — live snapshot backup will still work and is fully consistent."
                : "Chrome is closed — profile files are consistent for backup.");

        if (selectedDirectories.Count == 0)
        {
            Add(HealthLevel.Error, "No profiles selected.");
            return report;
        }

        var byDir = detection.Profiles.ToDictionary(p => p.DirectoryName, StringComparer.OrdinalIgnoreCase);
        long total = 0;
        int accessible = 0;
        foreach (var dir in selectedDirectories)
        {
            if (!byDir.TryGetValue(dir, out var p))
            {
                Add(HealthLevel.Error, $"Selected profile not detected: {dir}");
                continue;
            }
            total += p.SizeBytes;
            if (!p.FolderExists)
                Add(HealthLevel.Error, $"{dir} ({p.DisplayName}): folder is missing — it cannot be backed up.");
            else if (!p.Accessible)
                Add(HealthLevel.Error, $"{dir} ({p.DisplayName}): folder is not accessible. {string.Join(" ", p.Issues)}");
            else
            {
                accessible++;
                var bookmarks = BookmarksCounter.CountInProfileFolder(p.FullPath);
                var accountBookmarks = BookmarksCounter.CountAccountInProfileFolder(p.FullPath);
                if (bookmarks.Count == 0 && accountBookmarks.Count == 0)
                    Add(HealthLevel.Warning,
                        $"{dir} ({p.DisplayName}): 0 bookmarks — no local or account " +
                        "bookmarks found on this PC, so no bookmarks will restore " +
                        "for this profile.");
                else if (bookmarks.Error != null || accountBookmarks.Error != null)
                    Add(HealthLevel.Warning,
                        $"{dir} ({p.DisplayName}): bookmarks could not be counted " +
                        $"({bookmarks.Error ?? accountBookmarks.Error}). The files will " +
                        "still be backed up as-is.");
                else
                    Add(HealthLevel.Ok,
                        $"{dir} ({p.DisplayName}): {bookmarks.Count} local + " +
                        $"{accountBookmarks.Count} account bookmark(s) will be backed up" +
                        (accountBookmarks.Count > 0
                            ? " (account bookmarks are merged on restore so they show without login)."
                            : "."));
                if (p.Issues.Count > 0)
                {
                    report.IncompleteProfiles.Add(dir);
                    Add(HealthLevel.Warning,
                        $"{dir} ({p.DisplayName}): incomplete — {string.Join(" ", p.Issues)} " +
                        "It will still be backed up exactly as it is.");
                }
            }
        }
        report.TotalSelectedBytes = total;
        Add(accessible == selectedDirectories.Count ? HealthLevel.Ok : HealthLevel.Warning,
            $"{accessible} of {selectedDirectories.Count} selected profile(s) accessible. " +
            $"Selected data size: about {FormatHelpers.Bytes(total)}" +
            (includeCache ? " (cache included)." : " including cache; cache is excluded from the package, so the backup will be smaller."));

        string destRoot = DriveSelector.RootOfPath(destinationFolder) ?? destinationFolder;
        long freeDest = PackageIO.FreeSpaceBytes(destinationFolder);
        Add(HealthLevel.Ok,
            $"Destination drive: {DriveSelector.DisplayRoot(destRoot)} — {FormatHelpers.Bytes(freeDest)} free " +
            $"({destinationFolder}).");
        if (DriveSelector.IsSameDrive(destinationFolder, detection.UserDataPath))
            Add(HealthLevel.Warning,
                "Destination is on the SAME drive as Chrome User Data / Windows. If Windows is " +
                "reinstalled or this drive fails, the backup can be lost with it. An external drive " +
                "or another partition is strongly recommended (use \"Auto-select best drive\").");
        if (freeDest < total / 2)
            Add(HealthLevel.Error,
                $"Not enough destination free space: {FormatHelpers.Bytes(freeDest)} free on " +
                $"{DriveSelector.DisplayRoot(destRoot)} for about {FormatHelpers.Bytes(total)} of profile data. " +
                "Choose a bigger destination (external drive / other partition) or select fewer profiles.");
        else
            Add(HealthLevel.Ok, $"Destination free space is enough: {FormatHelpers.Bytes(freeDest)}.");

        if (encryptionOn)
        {
            var temp = string.IsNullOrWhiteSpace(tempFolder) ? Path.GetTempPath() : tempFolder;
            long freeTemp = PackageIO.FreeSpaceBytes(temp);
            if (freeTemp < total / 2)
                Add(HealthLevel.Warning,
                    $"Encryption stages the package in the temp folder ({temp}, free {FormatHelpers.Bytes(freeTemp)}). " +
                    "Free space there looks low for this backup size.");
            else
                Add(HealthLevel.Ok, "Encryption ON (AES-256). Temp staging space is sufficient.");
        }
        else
        {
            Add(HealthLevel.Warning,
                "Encryption is OFF. The package will contain cookies, history and saved-password files in plain form — " +
                "anyone with the file can read them. Encryption is strongly recommended.");
        }

        Add(HealthLevel.Ok, "Registry backup is optional and " +
                            "separate; Chrome User Data + Local State are always backed up.");
        return report;
    }
}
