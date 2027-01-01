using System.Diagnostics;
using ChromeProfileBackup.Core;

namespace ChromeProfileBackup.App;

public sealed partial class MainForm
{
    private DataGridView _historyGrid = null!;
    private Label _historyStatus = null!;

    // Settings controls
    private TextBox _setBackupFolder = null!, _setRestorePath = null!, _setCustomUserData = null!,
                    _setTempFolder = null!, _setLogFolder = null!;
    private CheckBox _setEncryption = null!, _setCache = null!, _setRegistry = null!,
                     _setAutoNaming = null!, _setDarkTheme = null!, _setAutoDrive = null!;
    private ComboBox _setCompression = null!, _setVerify = null!;

    // ---------------- Backup History ----------------

    private void BuildHistoryPage()
    {
        var body = AddPage("Backup History", "Backup History",
            "Backup packages this app created or opened on this PC. Verify, inspect, restore or delete them.");

        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(0, 4, 0, 4) };
        Button Btn(string text, bool accent = false)
        {
            var b = _theme.MakeButton(text, accent);
            toolbar.Controls.Add(b);
            return b;
        }
        Btn("↻  Refresh").Click += (_, _) => RefreshHistoryGrid();
        Btn("Open Location").Click += (_, _) => HistoryOpenLocation();
        Btn("Verify Backup").Click += async (_, _) => await HistoryVerifyAsync();
        Btn("View Contents").Click += async (_, _) => await HistoryViewContentsAsync();
        Btn("Restore Backup", accent: true).Click += (_, _) =>
        {
            var entry = SelectedHistoryEntry();
            if (entry == null) return;
            ShowPage("Restore Backup");
            SetRestorePackage(entry.PackagePath);
        };
        Btn("Delete Backup").Click += (_, _) => HistoryDelete();

        _historyGrid = _theme.MakeGrid();
        _historyGrid.Columns.Add(new DataGridViewTextBoxColumn
            { Name = "file", HeaderText = "Backup file", ReadOnly = true, FillWeight = 30 });
        _historyGrid.Columns.Add(new DataGridViewTextBoxColumn
            { Name = "date", HeaderText = "Date", ReadOnly = true, FillWeight = 20 });
        _historyGrid.Columns.Add(new DataGridViewTextBoxColumn
            { Name = "profiles", HeaderText = "Profiles", ReadOnly = true, FillWeight = 12 });
        _historyGrid.Columns.Add(new DataGridViewTextBoxColumn
            { Name = "size", HeaderText = "Size", ReadOnly = true, FillWeight = 14 });
        _historyGrid.Columns.Add(new DataGridViewTextBoxColumn
            { Name = "encrypted", HeaderText = "Encrypted", ReadOnly = true, FillWeight = 14 });
        _historyGrid.Columns.Add(new DataGridViewTextBoxColumn
            { Name = "verified", HeaderText = "Verified", ReadOnly = true, FillWeight = 16 });
        _historyGrid.Columns.Add(new DataGridViewTextBoxColumn
            { Name = "path", HeaderText = "Location", ReadOnly = true, FillWeight = 44 });
        _historyGrid.ReadOnly = true;

        _historyStatus = _theme.MakeLabel("", 10f, muted: true);
        _historyStatus.Dock = DockStyle.Bottom;
        _historyStatus.Height = 30;

        body.Controls.Add(_historyGrid);
        body.Controls.Add(_historyStatus);
        body.Controls.Add(toolbar);
    }

    private void RefreshHistoryGrid()
    {
        _historyGrid.Rows.Clear();
        foreach (var e in _history.Entries)
        {
            bool exists = File.Exists(e.PackagePath);
            var rowIndex = _historyGrid.Rows.Add(
                e.FileName + (exists ? "" : "  (missing)"),
                e.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                e.ProfileCount,
                FormatHelpers.Bytes(e.PackageSizeBytes),
                e.Encrypted ? "AES-256" : "No ⚠",
                e.Verified == null ? "Not checked" : e.Verified.Value ? "✓ Passed" : "✗ FAILED",
                Path.GetDirectoryName(e.PackagePath) ?? "");
            var row = _historyGrid.Rows[rowIndex];
            row.Tag = e;
            if (!exists) row.DefaultCellStyle.ForeColor = _theme.Muted;
            if (e.Verified == false) row.Cells["verified"].Style.ForeColor = _theme.Bad;
            if (!e.Complete) row.Cells["file"].ToolTipText = "This backup was marked INCOMPLETE when created.";
        }
        _historyStatus.Text = _history.Entries.Count == 0
            ? "No backup packages yet. Create your first backup from Create Backup."
            : $"{_history.Entries.Count} package(s) known on this PC" +
              (_history.Entries.Any(e => e.IsMissing)
                  ? $" — ⚠ {_history.Entries.Count(e => e.IsMissing)} missing (moved/deleted, marked in the list)."
                  : ".");
        UpdateDashboard();
    }

    private HistoryEntry? SelectedHistoryEntry()
    {
        if (_historyGrid.CurrentRow?.Tag is HistoryEntry entry) return entry;
        MessageBox.Show(this, "Select a backup package in the list first.", AppInfo.Name,
            MessageBoxButtons.OK, MessageBoxIcon.Information);
        return null;
    }

    private void HistoryOpenLocation()
    {
        var entry = SelectedHistoryEntry();
        if (entry == null) return;
        if (File.Exists(entry.PackagePath))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{entry.PackagePath}\"")
                { UseShellExecute = true });
        else
            MessageBox.Show(this, $"File not found (was it moved or deleted?):\n{entry.PackagePath}",
                AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private string? PasswordForPackage(HistoryEntry entry)
    {
        if (!PackageEncryption.IsEncryptedFile(entry.PackagePath)) return "";
        return AskPassword("Encrypted backup",
            $"\"{entry.FileName}\" is encrypted.\nEnter its backup password:");
    }

    private async Task HistoryVerifyAsync()
    {
        var entry = SelectedHistoryEntry();
        if (entry == null) return;
        if (!File.Exists(entry.PackagePath))
        {
            MessageBox.Show(this, "Package file not found:\n" + entry.PackagePath, AppInfo.Name,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var password = PasswordForPackage(entry);
        if (password == null) return;

        _historyStatus.Text = "Verifying (full checksum)…";
        try
        {
            var report = await PackageIO.VerifyAsync(entry.PackagePath,
                string.IsNullOrEmpty(password) ? null : password, VerifyMode.Full,
                string.IsNullOrWhiteSpace(_settings.TempFolder) ? null : _settings.TempFolder);
            _history.SetVerified(entry.PackagePath, report.Success);
            RefreshHistoryGrid();
            MessageBox.Show(this,
                report.Success
                    ? $"✓ Verification passed.\n{report.FilesChecked} file checksums checked." +
                      (report.Warnings.Count > 0 ? "\n\n" + string.Join("\n", report.Warnings) : "")
                    : "✗ Verification FAILED:\n\n" + string.Join("\n", report.Errors.Take(10)) +
                      "\n\nDo not rely on this package.",
                "Verify backup", MessageBoxButtons.OK,
                report.Success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Verify backup",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { RefreshHistoryGrid(); }
    }

    private async Task HistoryViewContentsAsync()
    {
        var entry = SelectedHistoryEntry();
        if (entry == null) return;
        if (!File.Exists(entry.PackagePath))
        {
            MessageBox.Show(this, "Package file not found:\n" + entry.PackagePath, AppInfo.Name,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var password = PasswordForPackage(entry);
        if (password == null) return;
        try
        {
            using var handle = await PackageIO.OpenAsync(entry.PackagePath,
                string.IsNullOrEmpty(password) ? null : password,
                string.IsNullOrWhiteSpace(_settings.TempFolder) ? null : _settings.TempFolder);
            var m = handle.Manifest;
            var text =
                $"{entry.FileName}\n" +
                $"Created: {m.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm} by app v{m.AppVersion}\n" +
                $"Source: {m.SourceUserDataPath} ({m.SourceMachineName})\n" +
                $"Encrypted: {(handle.IsEncrypted ? "AES-256" : "NO")}  •  Complete: {m.Complete}  •  " +
                $"Mode: {m.BackupMode}  •  " +
                $"Cache included: {m.IncludeCache}\n" +
                $"Registry keys: {m.Registry.Count}\n\nProfiles ({m.Profiles.Count}):\n" +
                string.Join("\n", m.Profiles.Take(60).Select(p =>
                    $"  {p.DirectoryName} — {p.DisplayName} ({p.UserName}) — {FormatHelpers.Bytes(p.SizeBytes)}")) +
                (m.Profiles.Count > 60 ? $"\n  … and {m.Profiles.Count - 60} more" : "");
            MessageBox.Show(this, text, "Backup contents", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "View contents",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void HistoryDelete()
    {
        var entry = SelectedHistoryEntry();
        if (entry == null) return;
        var confirm = MessageBox.Show(this,
            $"Delete this backup package file?\n\n{entry.PackagePath}\n\n" +
            "This cannot be undone. (Only the package file is deleted — Chrome profiles are not touched.)",
            "Delete backup", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes) return;
        try
        {
            if (File.Exists(entry.PackagePath)) File.Delete(entry.PackagePath);
            _history.Remove(entry.PackagePath);
            RefreshHistoryGrid();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not delete:\n" + ex.Message, AppInfo.Name,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ---------------- Settings ----------------

    private void BuildSettingsPage()
    {
        var body = AddPage("Settings", "Settings",
            "Defaults for backup and restore. The backup password is never stored — it is asked every time.");
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        body.Controls.Add(scroll);
        int y = 0;
        Label Caption(string text)
        {
            var label = _theme.MakeLabel(text, 10f, bold: true, muted: true);
            label.Location = new Point(0, y);
            scroll.Controls.Add(label);
            y += 24;
            return label;
        }
        TextBox FolderRow(string value, string pickDescription)
        {
            var box = _theme.MakeTextBox(value);
            box.Location = new Point(0, y);
            box.Width = 860;
            box.Height = 30;
            scroll.Controls.Add(box);
            var browse = _theme.MakeButton("Browse…", width: 130);
            browse.Location = new Point(870, y);
            browse.Click += (_, _) =>
            {
                var picked = PickFolder(pickDescription, box.Text);
                if (picked != null) box.Text = picked;
            };
            scroll.Controls.Add(browse);
            y += 40;
            return box;
        }
        CheckBox CheckRow(string text, bool value)
        {
            var check = _theme.MakeCheckBox(text, value);
            check.Location = new Point(0, y);
            scroll.Controls.Add(check);
            y += 30;
            return check;
        }

        Caption("Default backup folder");
        _setBackupFolder = FolderRow(_settings.DefaultBackupFolder, "Default folder for new backup packages");
        Caption("Default restore destination (Chrome User Data)");
        _setRestorePath = FolderRow(
            string.IsNullOrWhiteSpace(_settings.DefaultRestoreUserDataPath)
                ? ProfileDetector.DefaultUserDataPath() : _settings.DefaultRestoreUserDataPath,
            "Default Chrome User Data folder to restore into");
        Caption("Custom Chrome User Data path (leave empty for auto-detect: %LOCALAPPDATA%\\Google\\Chrome\\User Data)");
        _setCustomUserData = FolderRow(_settings.CustomUserDataPath,
            "Custom Chrome User Data folder (for portable Chrome or another Windows user)");
        Caption("Temporary folder (encryption staging; leave empty for Windows temp)");
        _setTempFolder = FolderRow(_settings.TempFolder, "Temporary folder for encryption staging");
        Caption("Log folder (leave empty for app data logs)");
        _setLogFolder = FolderRow(_settings.LogFolder, "Folder for backup/restore log files");

        _setAutoDrive = CheckRow(
            "Auto-select backup drive: external drive first, then other partition (never overrides a folder you chose)",
            _settings.AutoSelectBackupDrive);
        _setEncryption = CheckRow("Encryption ON by default for new backups (recommended)", _settings.EncryptionDefaultOn);
        _setCache = CheckRow("Include cache folders by default (regenerable, adds many GB)", _settings.IncludeCacheDefault);
        _setRegistry = CheckRow("Registry backup ticked by default (optional module — OFF recommended)", _settings.RegistryBackupDefault);
        _setAutoNaming = CheckRow("Automatic backup file naming (Chrome_Backup_YYYY_MM_DD.cpb)", _settings.AutoNaming);
        _setDarkTheme = CheckRow("Dark theme", _settings.DarkTheme);

        Caption("Default compression");
        _setCompression = _theme.MakeCombo("None (fastest, biggest)", "Fastest", "Optimal (recommended)", "Smallest size (slowest)");
        _setCompression.SelectedIndex = (int)_settings.Compression;
        _setCompression.Location = new Point(0, y);
        _setCompression.Width = 320;
        scroll.Controls.Add(_setCompression);
        y += 44;
        Caption("Verify after backup");
        _setVerify = _theme.MakeCombo("Off", "Quick (sample checksums)", "Full (every file checksum)");
        _setVerify.SelectedIndex = (int)_settings.VerifyAfterBackup;
        _setVerify.Location = new Point(0, y);
        _setVerify.Width = 320;
        scroll.Controls.Add(_setVerify);
        y += 52;

        var save = _theme.MakeButton("Save Settings", accent: true, width: 200);
        save.Location = new Point(0, y);
        save.Click += async (_, _) => await SaveSettingsAsync();
        scroll.Controls.Add(save);
        var openLogs = _theme.MakeButton("Open log folder", width: 190);
        openLogs.Location = new Point(215, y);
        openLogs.Click += (_, _) =>
        {
            Directory.CreateDirectory(LogFolder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{LogFolder}\"") { UseShellExecute = true });
        };
        scroll.Controls.Add(openLogs);
    }

    private void SyncSettingsPage()
    {
        if (_setDarkTheme != null) _setDarkTheme.Checked = _settings.DarkTheme;
        if (_setAutoDrive != null) _setAutoDrive.Checked = _settings.AutoSelectBackupDrive;
        if (_setBackupFolder != null && !string.IsNullOrWhiteSpace(_settings.DefaultBackupFolder))
            _setBackupFolder.Text = _settings.DefaultBackupFolder;
    }

    private async Task SaveSettingsAsync()
    {
        var oldCustomPath = _settings.CustomUserDataPath;
        var oldBackupFolder = _settings.DefaultBackupFolder;
        _settings.DefaultBackupFolder = _setBackupFolder.Text.Trim();
        _settings.AutoSelectBackupDrive = _setAutoDrive.Checked;
        if (!_settings.DefaultBackupFolder.Equals(oldBackupFolder, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(_settings.DefaultBackupFolder))
        {
            // Folder typed/browsed here is the user's own choice: auto-select hands off.
            _settings.BackupDestinationUserChosen = true;
            _settings.BackupDestinationIsAuto = false;
        }
        _settings.DefaultRestoreUserDataPath = _setRestorePath.Text.Trim();
        _settings.CustomUserDataPath = _setCustomUserData.Text.Trim();
        _settings.TempFolder = _setTempFolder.Text.Trim();
        _settings.LogFolder = _setLogFolder.Text.Trim();
        _settings.EncryptionDefaultOn = _setEncryption.Checked;
        _settings.IncludeCacheDefault = _setCache.Checked;
        _settings.RegistryBackupDefault = _setRegistry.Checked;
        _settings.AutoNaming = _setAutoNaming.Checked;
        _settings.Compression = (CompressionChoice)_setCompression.SelectedIndex;
        _settings.VerifyAfterBackup = (VerifyMode)_setVerify.SelectedIndex;
        if (_settings.DarkTheme != _setDarkTheme.Checked)
        {
            _settings.DarkTheme = _setDarkTheme.Checked;
            _theme.SetDark(_settings.DarkTheme);
            BackColor = _theme.Bg;
        }
        SettingsStore.Save(_settingsPath, _settings);

        // Apply defaults to the working pages.
        if (!string.IsNullOrWhiteSpace(_settings.DefaultBackupFolder))
        {
            _settingDestination = true;
            _backupFolder.Text = _settings.DefaultBackupFolder;
            _settingDestination = false;
        }
        MaybeAutoSelectDestination();   // no-op when the user chose the folder themselves
        if (!string.IsNullOrWhiteSpace(_settings.DefaultRestoreUserDataPath))
            _restoreDestination.Text = _settings.DefaultRestoreUserDataPath;
        _backupEncrypt.Checked = _settings.EncryptionDefaultOn;
        _backupIncludeCache.Checked = _settings.IncludeCacheDefault;
        _backupRegistry.Checked = _settings.RegistryBackupDefault;
        _backupCompression.SelectedIndex = (int)_settings.Compression;
        _backupVerify.SelectedIndex = (int)_settings.VerifyAfterBackup;

        MessageBox.Show(this, "Settings saved.", AppInfo.Name,
            MessageBoxButtons.OK, MessageBoxIcon.Information);
        if (!oldCustomPath.Equals(_settings.CustomUserDataPath, StringComparison.OrdinalIgnoreCase))
        {
            _detection = null;   // force re-detect + select-all from the new location
            await RefreshDetectionAsync();
        }
    }

    // ---------------- About ----------------

    private void BuildAboutPage()
    {
        var body = AddPage("About", "About",
            $"{AppInfo.Name}  •  version {AppInfo.Version}");

        var text = _theme.MakeLabel(
            "What this app does\n" +
            "• Detects every Google Chrome profile (Default, Profile 1, 2, 3 … — 100+ supported) with its " +
            "original name, account and avatar from Chrome's Local State file.\n" +
            "• Backs up selected or all profiles into ONE .cpb package, preserving the original folder " +
            "structure and the mandatory Local State registration file.\n" +
            "• Optional AES-256 password encryption, checksum verification, pre-backup health check, " +
            "and detailed logs/reports.\n" +
            "• Restores on a fresh Windows / another PC and registers profiles in Local State, so they " +
            "appear in Chrome's profile picker with original names and avatars. Existing profiles are " +
            "never overwritten without your explicit choice, and a safety backup is created first.\n" +
            "• Optional Chrome registry backup/restore (off by default — profiles do not live in the registry).\n\n" +
            "Honest limits\n" +
            "• Saved passwords, cookies and Gmail login sessions are locked by Windows DPAPI + Chrome " +
            "app-bound encryption to the old Windows user, so Chrome asks you to sign in again on a " +
            "new PC — expected, and no data is lost: history, bookmarks, extensions, settings and " +
            "open tabs are restored. Sign in once per profile, or use Chrome's official password " +
            "export/import (CSV) per profile — see the Login transfer help button below. This app " +
            "never extracts passwords or bypasses Windows encryption.\n" +
            "• If you encrypt a backup and forget the password, nobody can open it — including this app.\n" +
            "• Live backup lets Chrome stay open (Volume Shadow Copy snapshot, one admin/UAC prompt; " +
            "shared-read fallback only with your confirmation). Restore needs Chrome closed, because " +
            "Chrome would overwrite restored data when it exits. This app never closes Chrome for you.\n\n" +
            "Privacy\n" +
            "Everything runs locally on this PC. No profile data is uploaded, transmitted or sent to any " +
            "server. The backup password is never stored.\n\n" +
            $"Version {AppInfo.Version} • Windows 10 / 11 (64-bit) • Package format v{AppInfo.PackageFormatVersion}",
            10.5f);
        text.AutoSize = false;
        text.Dock = DockStyle.Fill;
        var loginHelp = _theme.MakeButton("🔑  Login transfer help", accent: true, width: 260);
        loginHelp.Dock = DockStyle.Bottom;
        loginHelp.Height = 42;
        loginHelp.Click += (_, _) => ShowLoginTransferHelpDialog();
        body.Controls.Add(text);
        body.Controls.Add(loginHelp);
    }
}
