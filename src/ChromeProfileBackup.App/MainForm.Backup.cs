using System.Diagnostics;
using ChromeProfileBackup.Core;

namespace ChromeProfileBackup.App;

public sealed partial class MainForm
{
    private Label _backupSummary = null!, _backupStatus = null!, _registryKeysLabel = null!;
    private TextBox _backupFolder = null!, _backupFileName = null!,
                    _backupPassword = null!, _backupPasswordConfirm = null!, _backupLog = null!;
    private CheckBox _backupEncrypt = null!, _backupShowPassword = null!,
                     _backupIncludeCache = null!, _backupRegistry = null!;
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

        Row(Caption("Destination folder (external SSD / USB recommended)"), 22);
        _backupFolder = _theme.MakeTextBox(
            string.IsNullOrWhiteSpace(_settings.DefaultBackupFolder)
                ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
                : _settings.DefaultBackupFolder);
        Row(_backupFolder, 30, width: 900);
        var browseFolder = _theme.MakeButton("Browse…", width: 130);
        browseFolder.Location = new Point(910, _backupFolder.Location.Y);
        browseFolder.Click += (_, _) =>
        {
            var picked = PickFolder("Choose where the backup package will be saved", _backupFolder.Text);
            if (picked != null) _backupFolder.Text = picked;
        };
        scroll.Controls.Add(browseFolder);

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

    private void OnBackupPageShown()
    {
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
            _backupEncrypt.Checked, _settings.TempFolder, _backupIncludeCache.Checked);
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

        if (File.Exists(destination))
        {
            var overwrite = MessageBox.Show(this,
                $"This file already exists:\n{destination}\n\nReplace it with the new backup?",
                "Replace existing backup?", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (overwrite != DialogResult.Yes) return;
        }

        var health = RunHealthCheck(showDialog: false);
        if (health == null || !health.CanProceed)
        {
            MessageBox.Show(this, "Pre-backup health check found problems (see the log box). " +
                "Fix the ✗ items first — for example close Chrome completely.",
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
            $"Local State: always included (mandatory)\n\n" +
            "Chrome must stay closed during the backup. Start now?";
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

            var report = await BackupEngine.CreateBackupAsync(new BackupOptions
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
                ProfileMetadata = _detection.Profiles.ToDictionary(
                    p => p.DirectoryName, StringComparer.OrdinalIgnoreCase),
            }, progress, _backupCts.Token);

            _backupLog.Text = report.LogText;
            _backupProgress.Value = report.Success ? 1000 : 0;

            if (File.Exists(destination) && !report.Cancelled)
            {
                _lastBackupPackage = destination;
                _backupOpenFolder.Enabled = true;
                _history.AddOrUpdate(new HistoryEntry
                {
                    PackagePath = destination,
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
                    $"Package: {destination}\nSize: {FormatHelpers.Bytes(report.PackageSizeBytes)}\n" +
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
}
