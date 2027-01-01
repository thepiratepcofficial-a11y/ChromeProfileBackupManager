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
        bool includeCache)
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

        if (detection.ChromeRunning)
            Add(HealthLevel.Error, "Google Chrome is running. Close all Chrome windows before backup " +
                                   "(this app never closes Chrome for you).");
        else
            Add(HealthLevel.Ok, "Chrome is closed — profile files are consistent for backup.");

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

        long freeDest = PackageIO.FreeSpaceBytes(destinationFolder);
        if (freeDest < total / 2)
            Add(HealthLevel.Warning,
                $"Destination free space is {FormatHelpers.Bytes(freeDest)} for about {FormatHelpers.Bytes(total)} of profile data. " +
                "Compression may still make it fit, but a larger destination is safer.");
        else
            Add(HealthLevel.Ok, $"Destination free space: {FormatHelpers.Bytes(freeDest)}.");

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
