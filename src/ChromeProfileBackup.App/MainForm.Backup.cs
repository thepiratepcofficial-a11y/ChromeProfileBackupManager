using System.Diagnostics;
using ChromeProfileBackup.Core;

namespace ChromeProfileBackup.App;

public sealed partial class MainForm
{
    private Label _backupSummary = null!, _backupStatus = null!, _registryKeysLabel = null!,
                  _destinationNote = null!;
    private bool _settingDestination;   // true while code (auto-select/browse) sets the folder text
    private TextBox _backupFolder = null!, _backupFileName = null!,
                    _backupPassword = null!, _backupPasswordConfirm = null!, _backupLog = null!;
    private CheckBox _backupEncrypt = null!, _backupShowPassword = null!,
                     _backupIncludeCache = null!, _backupRegistry = null!;
    private RadioButton _modeLive = null!, _modeClosed = null!;
    private BackupMode SelectedBackupMode =>
        _modeLive != null && _modeLive.Checked ? BackupMode.Live : BackupMode.ClosedChrome;
    private ComboBox _backupCompression = null!, _backupVerify = null!;
    private ProgressBar _backupProgress = null!;
    private Button _backupStart = null!, _backupCancel = null!, _backupOpenFolder = null!;
    private CancellationTokenSource? _backupCts;
    private string? _lastBackupPackage;

    private void BuildBackupPage()
    {
        var body = AddPage("Create Backup", "Create Backup",
            "One .cpb package with the selected profiles + mandatory Local State. Registry backup is optional (off by default).");

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        body.Controls.Add(scroll);
        int y = 0;
        Control Row(Control control, int height, int x = 0, int width = 1040)
        {
            control.Location = new Point(x, y);
            control.Width = width;
            control.Height = height;
            scroll.Controls.Add(control);
            y += height + 8;
            return control;
        }
        Label Caption(string text) => _theme.MakeLabel(text, 10f, bold: true, muted: true);

        _backupSummary = _theme.MakeLabel("", 11f, bold: true);
        Row(_backupSummary, 28);

        Row(Caption("Backup mode"), 22);
        _modeLive = _theme.MakeRadioButton(
            "Live backup — Chrome can stay open (recommended; snapshot, one admin/UAC prompt)",
            _settings.LiveBackupDefault);
        Row(_modeLive, 26);
        _modeClosed = _theme.MakeRadioButton(
            "Closed-Chrome backup — most consistent (close Chrome first, no admin needed)",
            !_settings.LiveBackupDefault);
        Row(_modeClosed, 26);
        _modeLive.CheckedChanged += (_, _) =>
        {
            if (!_modeLive.Checked) return;
            _settings.LiveBackupDefault = true;
            SettingsStore.Save(_settingsPath, _settings);
        };
        _modeClosed.CheckedChanged += (_, _) =>
        {
            if (!_modeClosed.Checked) return;
            _settings.LiveBackupDefault = false;
            SettingsStore.Save(_settingsPath, _settings);
        };

        Row(Caption("Destination folder — external drive or other partition recommended (auto-selected)"), 22);
        _backupFolder = _theme.MakeTextBox(
            string.IsNullOrWhiteSpace(_settings.DefaultBackupFolder)
                ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
                : _settings.DefaultBackupFolder);
        Row(_backupFolder, 30, width: 720);
        var browseFolder = _theme.MakeButton("Browse…", width: 130);
        browseFolder.Location = new Point(730, _backupFolder.Location.Y);
        browseFolder.Click += (_, _) =>
        {
            var picked = PickFolder("Choose where the backup package will be saved", _backupFolder.Text);
            if (picked != null) SetDestination(picked, auto: false);
        };
        scroll.Controls.Add(browseFolder);
        var autoDrive = _theme.MakeButton("Auto-select best drive", width: 180);
        autoDrive.Location = new Point(870, _backupFolder.Location.Y);
        autoDrive.Click += (_, _) => AutoSelectDestination();
        scroll.Controls.Add(autoDrive);
        _backupFolder.TextChanged += (_, _) =>
        {
            if (_settingDestination) return;
            // Manual typing = the user's own choice; auto-select must not override it.
            _settings.BackupDestinationUserChosen = true;
            _settings.BackupDestinationIsAuto = false;
            UpdateDestinationNote();
        };
        _backupFolder.Leave += (_, _) =>
        {
            _settings.DefaultBackupFolder = _backupFolder.Text.Trim();
            SettingsStore.Save(_settingsPath, _settings);
        };
        _destinationNote = _theme.MakeLabel("", 9.5f, muted: true);
        _destinationNote.AutoSize = false;
        Row(_destinationNote, 40);

        Row(Caption("Backup file name"), 22);
        _backupFileName = _theme.MakeTextBox();
        Row(_backupFileName, 30, width: 520);

        _backupEncrypt = _theme.MakeCheckBox(
            "Encrypt backup with a password (AES-256) — strongly recommended", _settings.EncryptionDefaultOn);
        _backupEncrypt.CheckedChanged += (_, _) => UpdateBackupEncryptionUi();
        Row(_backupEncrypt, 26);

        Row(Caption("Backup password (never stored anywhere — if you forget it, the backup cannot be opened)"), 22);
        _backupPassword = _theme.MakeTextBox(password: true);
        Row(_backupPassword, 30, width: 420);
        _backupPasswordConfirm = _theme.MakeTextBox(password: true);
        _backupPasswordConfirm.PlaceholderText = "Confirm password";
        _backupPasswordConfirm.Location = new Point(430, _backupPassword.Location.Y);
        _backupPasswordConfirm.Width = 420;
        _backupPasswordConfirm.Height = 30;
        scroll.Controls.Add(_backupPasswordConfirm);
        _backupShowPassword = _theme.MakeCheckBox("Show");
        _backupShowPassword.Location = new Point(860, _backupPassword.Location.Y + 4);
        _backupShowPassword.CheckedChanged += (_, _) =>
        {
            _backupPassword.UseSystemPasswordChar = !_backupShowPassword.Checked;
            _backupPasswordConfirm.UseSystemPasswordChar = !_backupShowPassword.Checked;
        };
        scroll.Controls.Add(_backupShowPassword);

        _backupIncludeCache = _theme.MakeCheckBox(
            "Include cache folders (Cache, Code Cache, GPUCache… — regenerable, can add many GB)",
            _settings.IncludeCacheDefault);
        Row(_backupIncludeCache, 26);

        _backupRegistry = _theme.MakeCheckBox(
            "Also back up Chrome registry keys (OPTIONAL — not needed for profiles; off is safer for fresh Windows)",
            _settings.RegistryBackupDefault);
        _backupRegistry.CheckedChanged += (_, _) => UpdateRegistryKeysLabel();
        Row(_backupRegistry, 26);
        _registryKeysLabel = _theme.MakeLabel("", 9.5f, muted: true);
        _registryKeysLabel.AutoSize = false;
        Row(_registryKeysLabel, 66);

        Row(Caption("Compression"), 22);
        _backupCompression = _theme.MakeCombo("None (fastest, biggest)", "Fastest", "Optimal (recommended)", "Smallest size (slowest)");
        _backupCompression.SelectedIndex = (int)_settings.Compression;
        _backupCompression.Location = new Point(0, y);
        _backupCompression.Width = 300;
        scroll.Controls.Add(_backupCompression);
        var verifyCaption = Caption("Verify after backup");
        verifyCaption.Location = new Point(330, y - 30);
        scroll.Controls.Add(verifyCaption);
        _backupVerify = _theme.MakeCombo("Off", "Quick (sample checksums)", "Full (every file checksum)");
        _backupVerify.SelectedIndex = (int)_settings.VerifyAfterBackup;
        _backupVerify.Location = new Point(330, y);
        _backupVerify.Width = 300;
        scroll.Controls.Add(_backupVerify);
        y += 42;

        var healthButton = _theme.MakeButton("✓  Run Pre-Backup Health Check", width: 300);
        healthButton.Click += (_, _) => RunHealthCheck(showDialog: false);
        Row(healthButton, 36);

        _backupLog = _theme.MakeLogBox();
        Row(_backupLog, 150);

        _backupProgress = _theme.MakeProgress();
        Row(_backupProgress, 18);
        _backupStatus = _theme.MakeLabel("", 10f, muted: true);
        _backupStatus.AutoSize = false;
        Row(_backupStatus, 26);

        var buttons = new FlowLayoutPanel { Location = new Point(0, y), Width = 1040, Height = 48 };
        _backupStart = _theme.MakeButton("▶  Start Backup", accent: true, width: 200);
        _backupStart.Click += async (_, _) => await StartBackupAsync();
        _backupCancel = _theme.MakeButton("Cancel", width: 130);
        _backupCancel.Enabled = false;
        _backupCancel.Click += (_, _) => _backupCts?.Cancel();
        _backupOpenFolder = _theme.MakeButton("Open backup folder", width: 190);
        _backupOpenFolder.Enabled = false;
        _backupOpenFolder.Click += (_, _) =>
        {
            var folder = _lastBackupPackage != null
                ? Path.GetDirectoryName(_lastBackupPackage) : _backupFolder.Text;
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        };
        buttons.Controls.AddRange(new Control[] { _backupStart, _backupCancel, _backupOpenFolder });
        scroll.Controls.Add(buttons);

        UpdateBackupEncryptionUi();
    }

    // ---------- Auto destination: external drive / other partition ----------

    private long EstimatedBackupBytes()
    {
        if (_detection == null) return 0;
        var selected = _detection.Profiles
            .Where(p => _selectedProfiles.Contains(p.DirectoryName)).Sum(p => p.SizeBytes);
        return selected > 0 ? selected : _detection.TotalSizeBytes;
    }

    private void SetDestination(string folder, bool auto)
    {
        _settingDestination = true;
        _backupFolder.Text = folder;
        _settingDestination = false;
        _settings.DefaultBackupFolder = folder;
        _settings.BackupDestinationIsAuto = auto;
        _settings.BackupDestinationUserChosen = !auto;
        SettingsStore.Save(_settingsPath, _settings);
        UpdateDestinationNote();
    }

    /// <summary>Pick external drive, else other partition, else best non-system drive.
    /// Never called over a destination the user explicitly chose (except via the button).</summary>
    private void AutoSelectDestination()
    {
        var fallback = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        DriveChoice choice;
        try
        {
            choice = DriveSelector.Choose(
                DriveEnumerator.Enumerate(UserDataPath),
                EstimatedBackupBytes(), fallback, UserDataPath);
        }
        catch
        {
            UpdateDestinationNote();
            return;   // drive enumeration must never break the backup page
        }
        SetDestination(choice.Folder, auto: true);
        _destinationNote.Text = choice.Kind switch
        {
            DriveChoiceKind.ExternalDrive =>
                $"✓ Auto-selected {choice.Folder} — {choice.Reason}. " +
                "Backup stays safe even if Windows is reinstalled.",
            DriveChoiceKind.OtherPartition =>
                $"✓ Auto-selected {choice.Folder} — {choice.Reason}. " +
                "Safer than the Windows drive; an external drive is even better.",
            DriveChoiceKind.InsufficientSpace =>
                $"⚠ Auto-selected {choice.Folder} — {choice.Reason}. " +
                "Free space there or connect a bigger external drive before backing up.",
            _ =>
                $"⚠ {choice.Folder} — {choice.Reason}. Connect an external drive or free a " +
                "partition, then press \"Auto-select best drive\". A same-drive backup can be " +
                "lost with a Windows reinstall or drive failure.",
        };
        _destinationNote.ForeColor =
            choice.Kind is DriveChoiceKind.ExternalDrive or DriveChoiceKind.OtherPartition
                ? _theme.Good : _theme.Warn;
    }

    /// <summary>Auto-apply on page load when allowed: first run, empty/old system-drive
    /// default (Documents/Downloads on C:), or a previous auto choice (re-check drives,
    /// e.g. an external drive was just plugged in). A user-chosen folder is left alone.</summary>
    private void MaybeAutoSelectDestination()
    {
        if (!_settings.AutoSelectBackupDrive || _settings.BackupDestinationUserChosen)
        {
            UpdateDestinationNote();
            return;
        }
        var current = _backupFolder.Text.Trim();
        bool oldSystemDefault =
            DriveSelector.IsSameDrive(current, UserDataPath) &&
            (current.Equals(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                            StringComparison.OrdinalIgnoreCase) ||
             current.EndsWith(@"\Downloads", StringComparison.OrdinalIgnoreCase) ||
             current.EndsWith(@"\Documents", StringComparison.OrdinalIgnoreCase));
        if (_settings.BackupDestinationIsAuto || string.IsNullOrWhiteSpace(current) || oldSystemDefault)
            AutoSelectDestination();
        else
            UpdateDestinationNote();
    }

    private void UpdateDestinationNote()
    {
        if (_destinationNote == null) return;
        var folder = _backupFolder.Text.Trim();
        if (string.IsNullOrWhiteSpace(folder))
        {
            _destinationNote.Text = "Choose a destination — an external drive or another partition " +
                                    "is recommended, or press \"Auto-select best drive\".";
            _destinationNote.ForeColor = _theme.Warn;
            return;
        }
        if (_settings.BackupDestinationIsAuto &&
            _destinationNote.Text.Contains("Auto-selected", StringComparison.Ordinal))
            return;   // keep the detailed auto-select message
        var root = DriveSelector.RootOfPath(folder) ?? folder;
        long free = PackageIO.FreeSpaceBytes(folder);
        bool sameDrive = DriveSelector.IsSameDrive(folder, UserDataPath);
        _destinationNote.Text = sameDrive
            ? $"⚠ Destination is on {DriveSelector.DisplayRoot(root)} — the same drive as Windows/Chrome " +
              $"({FormatHelpers.Bytes(free)} free). A Windows reinstall or drive failure can take the " +
              "backup with it. External drive / other partition recommended."
            : $"Destination drive {DriveSelector.DisplayRoot(root)} — {FormatHelpers.Bytes(free)} free. " +
              "Not the Windows/Chrome drive ✓";
        _destinationNote.ForeColor = sameDrive ? _theme.Warn : _theme.Muted;
    }

    private void OnBackupPageShown()
    {
        MaybeAutoSelectDestination();
        var selected = SelectedProfileDirs();
        var size = _detection?.Profiles
            .Where(p => _selectedProfiles.Contains(p.DirectoryName)).Sum(p => p.SizeBytes) ?? 0;
        _backupSummary.Text = _detection == null
            ? "Detecting profiles…"
            : $"{selected.Count} of {_detection.Profiles.Count} profiles selected  •  " +
              $"about {FormatHelpers.Bytes(size)} of profile data (cache excluded unless ticked below)";
        if (_settings.AutoNaming)
        {
            var name = $"Chrome_Backup_{DateTime.Now:yyyy_MM_dd}.cpb";
            var candidate = Path.Combine(_backupFolder.Text, name);
            if (File.Exists(candidate))
                name = $"Chrome_Backup_{DateTime.Now:yyyy_MM_dd_HHmmss}.cpb";
            _backupFileName.Text = name;
        }
        UpdateRegistryKeysLabel();
    }

    private void UpdateBackupEncryptionUi()
    {
        bool on = _backupEncrypt.Checked;
        _backupPassword.Enabled = on;
        _backupPasswordConfirm.Enabled = on;
        _backupShowPassword.Enabled = on;
        if (!on)
            _backupStatus.Text = "⚠ Encryption OFF: the package will contain cookies, history and saved-password " +
                                 "files readable by anyone who gets the file.";
        else if (_backupStatus.Text.StartsWith("⚠ Encryption OFF"))
            _backupStatus.Text = "";
    }

    private void UpdateRegistryKeysLabel()
    {
        if (!_backupRegistry.Checked)
        {
            _registryKeysLabel.Text =
                "Registry backup is OFF (recommended). Chrome User Data + Local State — the data that actually " +
                "restores your profiles — are always backed up. Registry settings from this Windows can be " +
                "incompatible on a fresh Windows, so they are only included if you tick the box.";
            return;
        }
        var detected = RegistryService.DetectKeys();
        _registryKeysLabel.Text = "Registry keys that will be exported into the package:\n" +
            string.Join("\n", detected.Select(d =>
                $"  {(d.Exists ? "✓ found" : "— not present")}  {d.Key.KeyPath}" +
                (d.Key.IsPolicyKey ? "  (policy key)" : "")));
    }

    private HealthReport? RunHealthCheck(bool showDialog)
    {
        if (_detection == null)
        {
            MessageBox.Show(this, "Profiles are not detected yet. Use Refresh on the Dashboard first.",
                AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
        var health = HealthChecker.CheckBeforeBackup(
            _detection, SelectedProfileDirs(), _backupFolder.Text,
            _backupEncrypt.Checked, _settings.TempFolder, _backupIncludeCache.Checked,
            SelectedBackupMode);
        var lines = health.Items.Select(i => i.Level switch
        {
            HealthLevel.Ok => "✓  " + i.Text,
            HealthLevel.Warning => "⚠  " + i.Text,
            _ => "✗  " + i.Text,
        });
        _backupLog.Text = "Pre-Backup Health Check\r\n" + string.Join("\r\n", lines);
        _backupStatus.Text = health.CanProceed
            ? "Health check passed — ready to back up."
            : "Health check found problems (✗ above). Fix them before backup.";
        return health;
    }

    private async Task StartBackupAsync()
    {
        if (_busy) return;
        var selected = SelectedProfileDirs();
        if (_detection == null || selected.Count == 0)
        {
            MessageBox.Show(this, "No profiles selected. Go to Detected Profiles and tick at least one profile.",
                AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(_backupFolder.Text) || string.IsNullOrWhiteSpace(_backupFileName.Text))
        {
            MessageBox.Show(this, "Choose a destination folder and file name.", AppInfo.Name,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var fileName = _backupFileName.Text.Trim();
        if (!fileName.EndsWith(".cpb", StringComparison.OrdinalIgnoreCase)) fileName += ".cpb";
        var destination = Path.Combine(_backupFolder.Text.Trim(), fileName);

        string? password = null;
        if (_backupEncrypt.Checked)
        {
            if (_backupPassword.Text.Length < 8)
            {
                MessageBox.Show(this, "Backup password must be at least 8 characters. " +
                    "Use a strong password you will remember — it cannot be recovered.",
                    AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (_backupPassword.Text != _backupPasswordConfirm.Text)
            {
                MessageBox.Show(this, "Password and confirmation do not match.", AppInfo.Name,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            password = _backupPassword.Text;
        }
        else
        {
            var confirmPlain = MessageBox.Show(this,
                "Encryption is OFF.\n\nThe backup package will contain cookies, browsing history and " +
                "saved-password files in plain form. Anyone who gets this file can read them.\n\n" +
                "Continue without encryption?",
                "Unencrypted backup warning", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (confirmPlain != DialogResult.Yes) return;
        }

        // Never overwrite an existing backup: auto-suffix with the time and say so.
        if (File.Exists(destination))
        {
            var resolved = BackupEngine.ResolveDestinationFile(destination);
            MessageBox.Show(this,
                $"A backup file already exists:\n{destination}\n\n" +
                $"It will NOT be overwritten. This backup will be saved as:\n{resolved}",
                "Existing backup kept", MessageBoxButtons.OK, MessageBoxIcon.Information);
            destination = resolved;
            _backupFileName.Text = Path.GetFileName(destination);
        }

        var health = RunHealthCheck(showDialog: false);
        if (health == null || !health.CanProceed)
        {
            MessageBox.Show(this, "Pre-backup health check found problems (see the log box). " +
                "Fix the ✗ items first — for example close Chrome for Closed-Chrome mode, " +
                "or switch to Live backup.",
                "Health check", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var size = _detection.Profiles
            .Where(p => _selectedProfiles.Contains(p.DirectoryName)).Sum(p => p.SizeBytes);
        var summary =
            $"Back up {selected.Count} profile(s) (about {FormatHelpers.Bytes(size)} before compression)\n" +
            $"Destination: {destination}\n" +
            $"Encryption: {(password != null ? "AES-256 ON" : "OFF")}\n" +
            $"Cache folders: {(_backupIncludeCache.Checked ? "included" : "excluded (regenerable)")}\n" +
            $"Registry keys: {(_backupRegistry.Checked ? "included (optional module)" : "not included")}\n" +
            $"Local State: always included (mandatory)\n" +
            $"Mode: {(SelectedBackupMode == BackupMode.Live
                ? "LIVE — Chrome can stay open (snapshot; one admin/UAC prompt)"
                : "Closed-Chrome — Chrome must stay closed during the backup")}\n\n" +
            "Start now?";
        if (MessageBox.Show(this, summary, "Confirm backup",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        SetBusy(true, _backupCancel);
        _backupStart.Enabled = false;
        _backupCancel.Enabled = true;
        _backupOpenFolder.Enabled = false;
        _backupCts = new CancellationTokenSource();
        string? registryTempFolder = null;

        try
        {
            var registryFiles = new List<RegistryFileToInclude>();
            if (_backupRegistry.Checked)
            {
                registryTempFolder = Path.Combine(Path.GetTempPath(),
                    "cpb-registry-" + Guid.NewGuid().ToString("N"));
                var (files, reportLines) = RegistryService.ExportExistingKeys(registryTempFolder);
                registryFiles = files;
                _backupLog.Text += "\r\n" + string.Join("\r\n", reportLines);
            }

            var progress = new Progress<OperationProgress>(p =>
            {
                _backupProgress.Value = (int)Math.Clamp(p.Percent * 10, 0, 1000);
                _backupStatus.Text =
                    $"{p.Phase}: {p.Percent:0.0}%  •  {FormatHelpers.Bytes(p.BytesDone)} / {FormatHelpers.Bytes(p.BytesTotal)}" +
                    (p.FilesTotal > 0 ? $"  •  files {p.FilesDone}/{p.FilesTotal}" : "") +
                    (p.Eta != null ? $"  •  about {FormatHelpers.Duration(p.Eta.Value)} left" : "") +
                    (string.IsNullOrEmpty(p.CurrentProfile) ? "" : $"  •  {p.CurrentProfile}");
            });

            var report = await RunBackupRoutedAsync(selected, destination, password,
                registryFiles, progress);

            _backupLog.Text = report.LogText;
            _backupProgress.Value = report.Success ? 1000 : 0;

            if (File.Exists(report.PackagePath) && !report.Cancelled)
            {
                _lastBackupPackage = report.PackagePath;
                _backupOpenFolder.Enabled = true;
                _history.AddOrUpdate(new HistoryEntry
                {
                    PackagePath = report.PackagePath,
                    BackupId = report.BackupId,
                    CreatedUtc = DateTime.UtcNow,
                    ProfileCount = report.ProfileCount,
                    PackageSizeBytes = report.PackageSizeBytes,
                    Encrypted = password != null,
                    Verified = _backupVerify.SelectedIndex == 0 ? null : report.Verified,
                    Complete = report.Complete,
                });
                UpdateDashboard();
            }

            if (report.Cancelled)
            {
                _backupStatus.Text = "Backup cancelled. No partial package was kept; Chrome data untouched.";
            }
            else if (report.Success)
            {
                _backupStatus.Text = $"✓ Backup complete: {FormatHelpers.Bytes(report.PackageSizeBytes)} " +
                                     $"in {FormatHelpers.Duration(report.Duration)}. {report.VerifyDetail}";
                MessageBox.Show(this,
                    $"Backup complete ✓\n\n{report.ProfileCount} profile(s), {report.FileCount} files\n" +
                    $"Package: {report.PackagePath}\nSize: {FormatHelpers.Bytes(report.PackageSizeBytes)}\n" +
                    $"Mode: {report.BackupMode}\n" +
                    $"{report.VerifyDetail}\n\nKeep this package (and its password) somewhere safe, " +
                    "for example an external SSD.",
                    "Backup complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                _backupStatus.Text = "Backup finished with problems — read the log above.";
                MessageBox.Show(this,
                    "Backup did NOT complete cleanly.\n\n" +
                    string.Join("\n", report.Errors.Take(8)) +
                    "\n\nFull details are in the log box and the saved log file.",
                    "Backup problems", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            _backupStatus.Text = "Backup failed: " + ex.Message;
            MessageBox.Show(this, "Backup failed:\n" + ex.Message, AppInfo.Name,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            if (registryTempFolder != null)
                try { Directory.Delete(registryTempFolder, recursive: true); } catch { }
            _backupPassword.Clear();
            _backupPasswordConfirm.Clear();
            _backupCts?.Dispose();
            _backupCts = null;
            _backupStart.Enabled = true;
            _backupCancel.Enabled = false;
            SetBusy(false);
        }
    }

    // ---------- Live / closed backup routing ----------

    private BackupOptions MakeBackupOptions(List<string> selected, string destination,
        string? password, List<RegistryFileToInclude> registryFiles,
        BackupMode mode, bool useSnapshot, bool allowSharedCopyFallback) => new()
    {
        UserDataPath = UserDataPath,
        SelectedDirectories = selected,
        DestinationFile = destination,
        Password = password,
        IncludeCache = _backupIncludeCache.Checked,
        Compression = (CompressionChoice)_backupCompression.SelectedIndex,
        VerifyAfter = (VerifyMode)_backupVerify.SelectedIndex,
        TempFolder = string.IsNullOrWhiteSpace(_settings.TempFolder) ? null : _settings.TempFolder,
        LogFilePath = NewLogPath("backup"),
        RegistryFiles = registryFiles,
        SourceChromeVersion = ChromeLocator.ChromeVersion(),
        ProfileMetadata = _detection!.Profiles.ToDictionary(
            p => p.DirectoryName, StringComparer.OrdinalIgnoreCase),
        Mode = mode,
        SnapshotProvider = useSnapshot ? new VssSnapshotProvider() : null,
        AllowSharedCopyFallback = allowSharedCopyFallback,
    };

    private bool ConfirmSharedCopyFallback(string reason) =>
        MessageBox.Show(this,
            reason + "\n\nFallback: shared-read copy while Chrome stays open, WITHOUT a snapshot.\n\n" +
            "• Very recent history/tabs may be missing.\n" +
            "• A database (History, Cookies, sessions) could be copied mid-write and be inconsistent.\n" +
            "• Unreadable files will be listed as errors and the package marked incomplete — never silently skipped.\n\n" +
            "This is still much better than no backup, but a snapshot or closed-Chrome backup is cleaner. " +
            "Continue with shared-read fallback?",
            "Live backup fallback — confirm", MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning) == DialogResult.Yes;

    private static BackupReport CancelledReport(string destination, string log) => new()
    {
        Cancelled = true, Success = false, PackagePath = destination, LogText = log,
    };

    private async Task<BackupReport> RunBackupRoutedAsync(List<string> selected, string destination,
        string? password, List<RegistryFileToInclude> registryFiles,
        IProgress<OperationProgress> progress)
    {
        var mode = SelectedBackupMode;
        if (mode == BackupMode.ClosedChrome)
            return await BackupEngine.CreateBackupAsync(
                MakeBackupOptions(selected, destination, password, registryFiles,
                    mode, useSnapshot: false, allowSharedCopyFallback: false),
                progress, _backupCts!.Token);

        // Live mode, already elevated: snapshot in-process.
        if (Elevation.IsElevated())
        {
            var report = await BackupEngine.CreateBackupAsync(
                MakeBackupOptions(selected, destination, password, registryFiles,
                    mode, useSnapshot: true, allowSharedCopyFallback: false),
                progress, _backupCts!.Token);
            if (!report.Success && !report.Cancelled &&
                report.Errors.Any(e => e.Contains("snapshot could not", StringComparison.OrdinalIgnoreCase)) &&
                ConfirmSharedCopyFallback("The Volume Shadow Copy snapshot could not be created."))
                return await BackupEngine.CreateBackupAsync(
                    MakeBackupOptions(selected, destination, password, registryFiles,
                        mode, useSnapshot: false, allowSharedCopyFallback: true),
                    progress, _backupCts.Token);
            return report;
        }

        // Live mode, not elevated: one UAC prompt for the snapshot helper,
        // or explicit shared-read fallback, or cancel.
        var choice = MessageBox.Show(this,
            "Live backup takes a Windows Volume Shadow Copy snapshot so Chrome can stay open " +
            "with consistent files. Creating a snapshot needs administrator rights, so Windows " +
            "will show ONE admin (UAC) prompt and this app will run the backup in an elevated " +
            "helper. Your backup password is passed privately to the helper, never stored.\n\n" +
            "Yes — approve the admin prompt and take a snapshot (recommended)\n" +
            "No — skip admin; use shared-read fallback copy (less consistent)\n" +
            "Cancel — do not back up now",
            "Live backup — admin prompt needed", MessageBoxButtons.YesNoCancel,
            MessageBoxIcon.Information);
        if (choice == DialogResult.Cancel)
            return CancelledReport(destination, "Live backup cancelled before starting. Chrome untouched.");
        if (choice == DialogResult.No)
        {
            if (!ConfirmSharedCopyFallback("You chose not to use the admin snapshot."))
                return CancelledReport(destination, "Live backup cancelled. Chrome untouched.");
            return await BackupEngine.CreateBackupAsync(
                MakeBackupOptions(selected, destination, password, registryFiles,
                    mode, useSnapshot: false, allowSharedCopyFallback: true),
                progress, _backupCts!.Token);
        }

        var job = new ElevatedBackupJob
        {
            UserDataPath = UserDataPath,
            SelectedDirectories = selected,
            DestinationFile = destination,
            IncludeCache = _backupIncludeCache.Checked,
            Compression = _backupCompression.SelectedIndex,
            VerifyAfter = _backupVerify.SelectedIndex,
            TempFolder = string.IsNullOrWhiteSpace(_settings.TempFolder) ? null : _settings.TempFolder,
            LogFilePath = NewLogPath("backup"),
            RegistryFiles = registryFiles.Select(r => new JobRegistryFile
            {
                KeyPath = r.KeyPath, FilePath = r.FilePath, IsPolicyKey = r.IsPolicyKey,
            }).ToList(),
            ProfileMetadata = _detection!.Profiles.Select(p => new JobProfileMeta
            {
                DirectoryName = p.DirectoryName, DisplayName = p.DisplayName,
                UserName = p.UserName, AvatarIcon = p.AvatarIcon,
            }).ToList(),
            SourceChromeVersion = ChromeLocator.ChromeVersion(),
        };
        _backupStatus.Text = "Waiting for admin (UAC) approval… snapshot backup will start after approval.";
        var outcome = await ElevatedBackup.RunClientAsync(job, password, progress, _backupCts!.Token);
        if (outcome.Report != null)
        {
            var report = outcome.Report;
            if (!report.Success && !report.Cancelled &&
                report.Errors.Any(e => e.Contains("snapshot could not", StringComparison.OrdinalIgnoreCase)) &&
                ConfirmSharedCopyFallback("The Volume Shadow Copy snapshot could not be created."))
                return await BackupEngine.CreateBackupAsync(
                    MakeBackupOptions(selected, destination, password, registryFiles,
                        mode, useSnapshot: false, allowSharedCopyFallback: true),
                    progress, _backupCts.Token);
            return report;
        }

        // UAC declined / helper failed: graceful fallback offer, never a dead end.
        if (ConfirmSharedCopyFallback(outcome.UacDeclined
                ? "The admin (UAC) prompt was declined, so no snapshot was taken."
                : "The elevated snapshot helper failed: " + outcome.Error))
            return await BackupEngine.CreateBackupAsync(
                MakeBackupOptions(selected, destination, password, registryFiles,
                    mode, useSnapshot: false, allowSharedCopyFallback: true),
                progress, _backupCts.Token);
        return CancelledReport(destination,
            (outcome.Error ?? "Elevated backup did not run.") + " No backup was made; Chrome untouched.");
    }
}
