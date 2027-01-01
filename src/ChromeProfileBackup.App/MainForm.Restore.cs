using ChromeProfileBackup.Core;

namespace ChromeProfileBackup.App;

public sealed partial class MainForm
{
    private TextBox _restorePackage = null!, _restorePassword = null!,
                    _restoreDestination = null!, _restoreLog = null!;
    private Label _restoreInfo = null!, _restoreStatus = null!;
    private DataGridView _restoreGrid = null!;
    private CheckBox _restoreSafety = null!, _restoreKeepOsCrypt = null!,
                     _restoreRegistry = null!, _restorePolicies = null!, _restoreVerifyHashes = null!;
    private ProgressBar _restoreProgress = null!;
    private Button _restoreStart = null!, _restoreCancel = null!, _restoreInspect = null!,
                   _restoreUndo = null!;
    private CancellationTokenSource? _restoreCts;
    private BackupManifest? _restoreManifest;
    private string? _restoreInspectedPackage;

    private void BuildRestorePage()
    {
        var body = AddPage("Restore Backup", "Restore Backup",
            "Open a .cpb package, choose profiles, and restore them into Chrome's User Data with original names — beside existing profiles if this PC already has some.");

        var top = new Panel { Dock = DockStyle.Top, Height = 236 };
        body.Controls.Add(top);
        int y = 0;
        Control Row(Control control, int height, int x = 0, int width = 1040)
        {
            control.Location = new Point(x, y);
            control.Width = width;
            control.Height = height;
            top.Controls.Add(control);
            y += height + 7;
            return control;
        }
        Label Caption(string text) => _theme.MakeLabel(text, 10f, bold: true, muted: true);

        Row(Caption("Backup package (.cpb)"), 20);
        _restorePackage = _theme.MakeTextBox();
        Row(_restorePackage, 30, width: 760);
        var browse = _theme.MakeButton("Browse…", width: 120);
        browse.Location = new Point(770, _restorePackage.Location.Y);
        browse.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog
            {
                Title = "Choose a Chrome profile backup package",
                Filter = "Chrome backup package (*.cpb)|*.cpb|All files (*.*)|*.*",
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                SetRestorePackage(dialog.FileName);
        };
        top.Controls.Add(browse);
        _restoreInspect = _theme.MakeButton("Open / Inspect", accent: true, width: 150);
        _restoreInspect.Location = new Point(900, _restorePackage.Location.Y);
        _restoreInspect.Click += async (_, _) => await InspectRestorePackageAsync();
        top.Controls.Add(_restoreInspect);

        Row(Caption("Package password (only if the backup was encrypted)"), 20);
        _restorePassword = _theme.MakeTextBox(password: true);
        Row(_restorePassword, 30, width: 420);
        _restoreInfo = _theme.MakeLabel("No package opened yet.", 10f, muted: true);
        _restoreInfo.AutoSize = false;
        _restoreInfo.Location = new Point(440, _restorePassword.Location.Y);
        _restoreInfo.Width = 610;
        _restoreInfo.Height = 52;
        top.Controls.Add(_restoreInfo);

        Row(Caption("Restore destination (Chrome User Data folder)"), 20);
        _restoreDestination = _theme.MakeTextBox(
            string.IsNullOrWhiteSpace(_settings.DefaultRestoreUserDataPath)
                ? ProfileDetector.DefaultUserDataPath()
                : _settings.DefaultRestoreUserDataPath);
        Row(_restoreDestination, 30, width: 900);
        var browseDest = _theme.MakeButton("Browse…", width: 130);
        browseDest.Location = new Point(910, _restoreDestination.Location.Y);
        browseDest.Click += (_, _) =>
        {
            var picked = PickFolder("Choose the Chrome User Data folder to restore into",
                _restoreDestination.Text);
            if (picked != null) _restoreDestination.Text = picked;
        };
        top.Controls.Add(browseDest);

        var dpapi = _theme.MakeLabel(
            "⚠ " + LoginTransferHelp.ShortExplanation + " Full steps: Dashboard → Login transfer help.",
            9.5f, muted: true);
        dpapi.AutoSize = false;
        Row(dpapi, 40);

        // Profile selection grid (middle, fills)
        _restoreGrid = _theme.MakeGrid();
        _restoreGrid.Columns.Add(new DataGridViewCheckBoxColumn
            { Name = "sel", HeaderText = "✓", Width = 44, FillWeight = 8 });
        _restoreGrid.Columns.Add(new DataGridViewImageColumn
            { Name = "avatar", HeaderText = "", Width = 52, FillWeight = 10, ImageLayout = DataGridViewImageCellLayout.Zoom });
        _restoreGrid.Columns.Add(new DataGridViewTextBoxColumn
            { Name = "name", HeaderText = "Profile name", ReadOnly = true, FillWeight = 34 });
        _restoreGrid.Columns.Add(new DataGridViewTextBoxColumn
            { Name = "dir", HeaderText = "Directory", ReadOnly = true, FillWeight = 20 });
        _restoreGrid.Columns.Add(new DataGridViewTextBoxColumn
            { Name = "email", HeaderText = "Account", ReadOnly = true, FillWeight = 34 });
        _restoreGrid.Columns.Add(new DataGridViewTextBoxColumn
            { Name = "size", HeaderText = "Size in backup", ReadOnly = true, FillWeight = 20 });
        _restoreGrid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_restoreGrid.IsCurrentCellDirty)
                _restoreGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        body.Controls.Add(_restoreGrid);
        _restoreGrid.BringToFront();

        // Options + actions (bottom)
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 252 };
        body.Controls.Add(bottom);
        int by = 6;
        void CheckRow(CheckBox check)
        {
            check.Location = new Point(0, by);
            bottom.Controls.Add(check);
            by += 27;
        }
        _restoreSafety = _theme.MakeCheckBox(
            "Create safety backup first: existing Local State + any profile that would be overwritten (recommended; Add-as-new never touches existing profiles)", true);
        CheckRow(_restoreSafety);
        _restoreKeepOsCrypt = _theme.MakeCheckBox(
            "Same Windows user restore — keep backed-up encryption key if destination has no Local State " +
            "(UNTICK for fresh Windows so Chrome creates a fresh key)", true);
        CheckRow(_restoreKeepOsCrypt);
        _restoreVerifyHashes = _theme.MakeCheckBox(
            "Verify every restored file checksum (slower, safest)", false);
        CheckRow(_restoreVerifyHashes);
        _restoreRegistry = _theme.MakeCheckBox(
            "Also restore Chrome registry keys from the package (OPTIONAL — only if the package contains them)", false);
        CheckRow(_restoreRegistry);
        _restorePolicies = _theme.MakeCheckBox(
            "…including managed Policy keys (⚠ can apply organisation-managed Chrome settings — normally leave OFF)", false);
        CheckRow(_restorePolicies);

        _restoreProgress = _theme.MakeProgress();
        _restoreProgress.Location = new Point(0, by + 4);
        _restoreProgress.Width = 1040;
        bottom.Controls.Add(_restoreProgress);
        by += 28;
        _restoreStatus = _theme.MakeLabel("", 10f, muted: true);
        _restoreStatus.AutoSize = false;
        _restoreStatus.Location = new Point(0, by);
        _restoreStatus.Width = 1040;
        _restoreStatus.Height = 24;
        bottom.Controls.Add(_restoreStatus);
        by += 28;

        var buttons = new FlowLayoutPanel { Location = new Point(0, by), Width = 1040, Height = 46 };
        var selectAll = _theme.MakeButton("Select All", width: 130);
        selectAll.Click += (_, _) => SetRestoreSelection(true);
        var selectNone = _theme.MakeButton("Select None", width: 130);
        selectNone.Click += (_, _) => SetRestoreSelection(false);
        _restoreStart = _theme.MakeButton("▶  Start Restore", accent: true, width: 200);
        _restoreStart.Click += async (_, _) => await StartRestoreAsync();
        _restoreCancel = _theme.MakeButton("Cancel", width: 130);
        _restoreCancel.Enabled = false;
        _restoreCancel.Click += (_, _) => _restoreCts?.Cancel();
        _restoreUndo = _theme.MakeButton("↩  Undo Last Restore", width: 190);
        _restoreUndo.Click += (_, _) => UndoLastRestore();
        buttons.Controls.AddRange(new Control[]
            { selectAll, selectNone, _restoreStart, _restoreCancel, _restoreUndo });
        UpdateUndoButton();
        bottom.Controls.Add(buttons);
        by += 50;

        _restoreLog = _theme.MakeLogBox();
        _restoreLog.Location = new Point(0, by);
        _restoreLog.Width = 1040;
        _restoreLog.Height = Math.Max(40, bottom.Height - by - 4);
        _restoreLog.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
        bottom.Controls.Add(_restoreLog);
    }

    private void SetRestorePackage(string path)
    {
        _restorePackage.Text = path;
        _restoreManifest = null;
        _restoreInspectedPackage = null;
        _restoreGrid.Rows.Clear();
        _restoreInfo.Text = PackageEncryption.IsEncryptedFile(path)
            ? "Encrypted package. Enter its password, then Open / Inspect."
            : "Package selected. Click Open / Inspect to see its profiles.";
    }

    private void SetRestoreSelection(bool selected)
    {
        foreach (DataGridViewRow row in _restoreGrid.Rows)
            row.Cells["sel"].Value = selected;
    }

    private async Task InspectRestorePackageAsync()
    {
        var path = _restorePackage.Text.Trim();
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            MessageBox.Show(this, "Choose an existing .cpb backup package first.", AppInfo.Name,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _restoreInspect.Enabled = false;
        _restoreStatus.Text = "Opening package…";
        try
        {
            using var handle = await PackageIO.OpenAsync(path,
                string.IsNullOrEmpty(_restorePassword.Text) ? null : _restorePassword.Text,
                string.IsNullOrWhiteSpace(_settings.TempFolder) ? null : _settings.TempFolder);
            _restoreManifest = handle.Manifest;
            _restoreInspectedPackage = path;

            _restoreGrid.Rows.Clear();
            foreach (var p in _restoreManifest.Profiles)
            {
                var rowIndex = _restoreGrid.Rows.Add(true,
                    Theme.InitialAvatar(p.DisplayName), p.DisplayName, p.DirectoryName,
                    p.UserName, FormatHelpers.Bytes(p.SizeBytes));
                _restoreGrid.Rows[rowIndex].Tag = p;
            }
            _restoreInfo.Text =
                $"{_restoreManifest.Profiles.Count} profile(s)  •  created " +
                $"{_restoreManifest.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}  •  " +
                $"{(handle.IsEncrypted ? "encrypted" : "NOT encrypted")}  •  " +
                $"{(_restoreManifest.Complete ? "complete backup" : "⚠ INCOMPLETE backup")}  •  " +
                $"registry keys in package: {_restoreManifest.Registry.Count}";
            _restoreStatus.Text = "Package opened. Tick profiles to restore, check the destination, then Start Restore.";
            var currentChrome = ChromeLocator.ChromeVersion();
            if (!string.IsNullOrEmpty(_restoreManifest.SourceChromeVersion) &&
                !string.IsNullOrEmpty(currentChrome) &&
                int.TryParse(_restoreManifest.SourceChromeVersion.Split('.')[0], out var srcMajor) &&
                int.TryParse(currentChrome.Split('.')[0], out var dstMajor) && dstMajor < srcMajor)
            {
                _restoreInfo.Text += $"\n⚠ Backup was made with Chrome {_restoreManifest.SourceChromeVersion}, " +
                    $"this PC has older Chrome {currentChrome}. Update Chrome before restoring — " +
                    "older Chrome may not read newer profile data.";
            }
            _restoreLog.Text =
                $"Package: {path}\r\nSource User Data: {_restoreManifest.SourceUserDataPath}\r\n" +
                $"Created by app v{_restoreManifest.AppVersion} on {_restoreManifest.SourceMachineName}\r\n" +
                string.Join("\r\n", _restoreManifest.Profiles.Select(p =>
                    $"  {p.DirectoryName} — {p.DisplayName} ({p.UserName}) — {FormatHelpers.Bytes(p.SizeBytes)}" +
                    (p.BookmarkCount is int bc
                        ? $" — {bc} local + {p.AccountBookmarkCount ?? 0} account bookmark(s) in backup"
                        : "")));

            _history.AddOrUpdate(new HistoryEntry
            {
                PackagePath = path,
                CreatedUtc = _restoreManifest.CreatedUtc,
                ProfileCount = _restoreManifest.Profiles.Count,
                PackageSizeBytes = new FileInfo(path).Length,
                Encrypted = handle.IsEncrypted,
                Verified = _history.Entries.FirstOrDefault(e =>
                    e.PackagePath.Equals(path, StringComparison.OrdinalIgnoreCase))?.Verified,
                Complete = _restoreManifest.Complete,
                BackupId = _restoreManifest.BackupId,
            });
            UpdateDashboard();
        }
        catch (Exception ex)
        {
            _restoreManifest = null;
            _restoreStatus.Text = "Could not open package.";
            MessageBox.Show(this, ex.Message, "Cannot open backup package",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { _restoreInspect.Enabled = true; }
    }

    private async Task StartRestoreAsync()
    {
        if (_busy) return;
        if (_restoreManifest == null || _restoreInspectedPackage == null ||
            !_restoreInspectedPackage.Equals(_restorePackage.Text.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Open / Inspect the package first so its profiles are listed.",
                AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var selected = _restoreGrid.Rows.Cast<DataGridViewRow>()
            .Where(r => r.Cells["sel"].Value is true && r.Tag is ManifestProfile)
            .Select(r => ((ManifestProfile)r.Tag!).DirectoryName)
            .ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show(this, "Tick at least one profile to restore.", AppInfo.Name,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var destination = _restoreDestination.Text.Trim();
        if (string.IsNullOrEmpty(destination))
        {
            MessageBox.Show(this, "Choose the restore destination (Chrome User Data folder).",
                AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (ProfileDetector.IsChromeRunning())
        {
            MessageBox.Show(this, RestoreEngine.ChromeRunningMessage,
                "Close Chrome first", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var chromeExe = ChromeLocator.FindChromeExe();
        if (chromeExe == null)
        {
            var proceed = MessageBox.Show(this,
                "Google Chrome was not found in the usual install locations.\n\n" +
                "Profiles can still be restored into the User Data folder; install Chrome afterwards " +
                "and it should pick them up. Continue?",
                "Chrome not found", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (proceed != DialogResult.Yes) return;
        }

        // Duplicate warning: same account/name already on this PC (incl. restoring the
        // same backup twice). Add anyway / Skip those / Cancel — never a silent duplicate.
        var duplicates = RestoreEngine.FindDuplicates(_restoreManifest, selected, destination);
        var lastRecord = LastRestoreStore.Load(LastRestoreRecordPath);
        bool sameBackupAgain = !string.IsNullOrEmpty(_restoreManifest.BackupId) &&
            lastRecord != null && !lastRecord.Undone &&
            lastRecord.BackupId == _restoreManifest.BackupId &&
            lastRecord.DestinationUserDataPath.Equals(destination, StringComparison.OrdinalIgnoreCase);
        if (duplicates.Count > 0 || sameBackupAgain)
        {
            var dupChoice = AskDuplicateAction(duplicates, sameBackupAgain);
            if (dupChoice == null) return;               // cancel restore
            if (dupChoice == false)                      // skip duplicates
            {
                var dupDirs = duplicates.Select(d => d.DirectoryName)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                selected = selected.Where(d => !dupDirs.Contains(d)).ToList();
                if (selected.Count == 0)
                {
                    MessageBox.Show(this,
                        "All selected profiles already exist on this PC, so nothing was restored.",
                        AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
            }
        }

        // Explicit conflict decision — never a silent overwrite. Default/recommended is
        // AddAsNew: existing profiles on this PC stay, restored ones are added beside them.
        var decisions = new Dictionary<string, ConflictAction>(StringComparer.OrdinalIgnoreCase);
        var conflicts = RestoreEngine.FindConflicts(_restoreManifest, selected, destination);
        string conflictSummary = "no existing profiles in the way";
        if (conflicts.Count > 0)
        {
            var action = AskConflictAction(conflicts, selected, destination);
            if (action == null) return;   // cancelled: restore nothing
            foreach (var c in conflicts) decisions[c] = action.Value;
            conflictSummary = action.Value switch
            {
                ConflictAction.AddAsNew =>
                    "add restored profiles as NEW profiles beside the existing ones (existing kept)",
                ConflictAction.Overwrite =>
                    "OVERWRITE the existing profiles with the backup versions" +
                    (_restoreSafety.Checked ? " (safety backup first)" : " (⚠ safety backup OFF)"),
                _ => "skip the profiles that already exist, restore only the others",
            };
        }

        bool wantRegistry = _restoreRegistry.Checked && _restoreManifest.Registry.Count > 0;
        if (_restoreRegistry.Checked && _restoreManifest.Registry.Count == 0)
            MessageBox.Show(this, "This package contains no registry backup, so there is nothing " +
                "registry-related to restore. Profiles will still be restored normally.",
                "Registry", MessageBoxButtons.OK, MessageBoxIcon.Information);
        if (wantRegistry)
        {
            var confirm = MessageBox.Show(this,
                "Registry restore is OPTIONAL and separate from profile restore.\n\n" +
                "Keys in this package:\n" +
                string.Join("\n", _restoreManifest.Registry.Select(r =>
                    "  • " + r.KeyPath + (r.IsPolicyKey ? "  (policy)" : ""))) +
                "\n\nExisting keys are safety-exported first. " +
                (_restorePolicies.Checked
                    ? "⚠ Policy keys WILL be restored (managed settings may apply)."
                    : "Policy keys will be skipped.") +
                "\nHKLM keys need administrator rights.\n\nRestore registry keys after the profiles?",
                "Confirm registry restore", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes) wantRegistry = false;
        }

        var confirmRestore = MessageBox.Show(this,
            $"Restore {selected.Count} profile(s) into:\n{destination}\n\n" +
            $"Existing profiles: {conflictSummary}\n" +
            $"Safety backup: {(_restoreSafety.Checked ? "ON" : "OFF ⚠")}\n" +
            $"Registry restore: {(wantRegistry ? "yes (after profiles)" : "no")}\n\n" +
            "Chrome must stay closed during restore. Start now?",
            "Confirm restore", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (confirmRestore != DialogResult.Yes) return;

        SetBusy(true, _restoreCancel);
        _restoreStart.Enabled = false;
        _restoreCancel.Enabled = true;
        _restoreCts = new CancellationTokenSource();
        string? registryExtractFolder = wantRegistry
            ? Path.Combine(Path.GetTempPath(), "cpb-registry-restore-" + Guid.NewGuid().ToString("N"))
            : null;

        try
        {
            var progress = new Progress<OperationProgress>(p =>
            {
                _restoreProgress.Value = (int)Math.Clamp(p.Percent * 10, 0, 1000);
                _restoreStatus.Text =
                    $"{p.Phase}: {p.Percent:0.0}%  •  {FormatHelpers.Bytes(p.BytesDone)} / {FormatHelpers.Bytes(p.BytesTotal)}" +
                    (p.FilesTotal > 0 ? $"  •  files {p.FilesDone}/{p.FilesTotal}" : "") +
                    (p.Eta != null ? $"  •  about {FormatHelpers.Duration(p.Eta.Value)} left" : "") +
                    (string.IsNullOrEmpty(p.CurrentProfile) ? "" : $"  •  {p.CurrentProfile}");
            });

            var report = await RestoreEngine.RestoreAsync(new RestoreOptions
            {
                PackagePath = _restoreInspectedPackage,
                Password = string.IsNullOrEmpty(_restorePassword.Text) ? null : _restorePassword.Text,
                DestinationUserDataPath = destination,
                SelectedDirectories = selected,
                ConflictDecisions = decisions,
                CreateSafetyBackup = _restoreSafety.Checked,
                KeepBackupOsCryptWhenNoDestination = _restoreKeepOsCrypt.Checked,
                TempFolder = string.IsNullOrWhiteSpace(_settings.TempFolder) ? null : _settings.TempFolder,
                LogFilePath = NewLogPath("restore"),
                RegistryExtractFolder = registryExtractFolder,
                VerifyRestoredHashes = _restoreVerifyHashes.Checked,
                LastRestoreRecordPath = LastRestoreRecordPath,
            }, progress, _restoreCts.Token);

            var logText = report.LogText;

            // Optional registry import, only after profiles, only with the confirmations above.
            if (wantRegistry && report.RegistryEntriesExtracted.Count > 0 && registryExtractFolder != null)
            {
                var safetyFolder = Path.Combine(
                    Path.GetDirectoryName(Path.GetFullPath(destination))!,
                    "ChromeRegistrySafetyBackup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                var registryReport = RegistryService.ImportKeys(
                    report.RegistryEntriesExtracted, registryExtractFolder,
                    _restorePolicies.Checked, safetyFolder);
                logText += "\r\n--- Registry restore report ---\r\n" +
                           string.Join("\r\n", registryReport) + "\r\n";
            }

            _restoreLog.Text = logText;
            _restoreProgress.Value = report.Success ? 1000 : 0;

            if (report.Cancelled)
            {
                _restoreStatus.Text = "Restore cancelled. See the report below.";
            }
            else if (report.Success)
            {
                _restoreStatus.Text =
                    $"✓ Restored {report.RestoredProfiles.Count} profile(s) in {FormatHelpers.Duration(report.Duration)}.";
                ShowRestoreSuccessDialog(report);
                UpdateUndoButton();
                await RefreshDetectionAsync();
            }
            else
            {
                _restoreStatus.Text = "Restore finished with problems — read the report below.";
                MessageBox.Show(this,
                    "Restore did NOT complete cleanly.\n\n" +
                    string.Join("\n", report.Errors.Take(8)) +
                    "\n\nFull details are in the report box and the saved log file.",
                    "Restore problems", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            _restoreStatus.Text = "Restore failed: " + ex.Message;
            MessageBox.Show(this, "Restore failed:\n" + ex.Message, AppInfo.Name,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            if (registryExtractFolder != null)
                try { Directory.Delete(registryExtractFolder, recursive: true); } catch { }
            _restoreCts?.Dispose();
            _restoreCts = null;
            _restoreStart.Enabled = true;
            _restoreCancel.Enabled = false;
            SetBusy(false);
        }
    }

    private void UpdateUndoButton()
    {
        var record = LastRestoreStore.Load(LastRestoreRecordPath);
        bool available = record != null && !record.Undone &&
                         record.SafetyBackupPath != null &&
                         Directory.Exists(record.SafetyBackupPath);
        _restoreUndo.Enabled = available;
        _restoreUndo.Text = available
            ? $"↩  Undo Last Restore ({record!.RestoredUtc.ToLocalTime():HH:mm})"
            : "↩  Undo Last Restore";
    }

    private void UndoLastRestore()
    {
        var record = LastRestoreStore.Load(LastRestoreRecordPath);
        if (record == null) { UpdateUndoButton(); return; }
        if (ProfileDetector.IsChromeRunning())
        {
            MessageBox.Show(this, RestoreEngine.ChromeRunningMessage,
                "Close Chrome first", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var confirm = MessageBox.Show(this,
            $"Undo the restore from {record.RestoredUtc.ToLocalTime():yyyy-MM-dd HH:mm}?\n\n" +
            $"Package: {record.PackagePath}\n" +
            $"Destination: {record.DestinationUserDataPath}\n\n" +
            "Profiles that restore added will be removed, overwritten profiles and the " +
            "previous Local State will be put back from the safety backup.\n\n" +
            "Chrome must stay closed. Undo now?",
            "Undo last restore", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (confirm != DialogResult.Yes) return;

        var undo = RestoreEngine.UndoLastRestore(LastRestoreRecordPath);
        _restoreLog.Text = string.Join("\r\n", undo.Lines.Concat(undo.Errors));
        _restoreStatus.Text = undo.Success
            ? "✓ Restore undone. This PC is back as it was before that restore."
            : "Undo finished with problems — read the report below.";
        MessageBox.Show(this,
            (undo.Success ? "Undo complete ✓\n\n" : "Undo problems:\n\n") +
            string.Join("\n", undo.Lines.Concat(undo.Errors)),
            "Undo last restore", MessageBoxButtons.OK,
            undo.Success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        UpdateUndoButton();
        _ = RefreshDetectionAsync();
    }

    /// <summary>Duplicate-profile choice: true = add anyway, false = skip duplicates,
    /// null = cancel restore.</summary>
    private bool? AskDuplicateAction(List<DuplicateProfileWarning> duplicates, bool sameBackupAgain)
    {
        var lines = string.Join("\n", duplicates.Select(d =>
            $"  • {d.DirectoryName} ({d.DisplayName}) — {d.Reason}"));
        var text =
            (sameBackupAgain
                ? "⚠ This exact backup was already restored into this destination. " +
                  "Restoring it again will add duplicate copies of its profiles.\n\n"
                : "") +
            (duplicates.Count > 0
                ? "These profiles look like profiles already on this PC:\n" + lines +
                  "\n\nRestoring them adds a second copy with the same name/account in " +
                  "Chrome's profile picker, which gets confusing with many profiles.\n\n"
                : "") +
            "Yes — add them anyway as extra profiles\n" +
            "No — skip those, restore only the others\n" +
            "Cancel — do not restore now";
        var choice = MessageBox.Show(this, text, "Possible duplicate profiles",
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        return choice switch
        {
            DialogResult.Yes => true,
            DialogResult.No => false,
            _ => null,
        };
    }

    /// <summary>Restore-complete dialog: scrollable list of ALL restored profiles
    /// (100+ safe), each with an "open in Chrome" button, login-transfer help, and a
    /// Close button anchored in its own bottom row so it can never be cut off.</summary>
    private void ShowRestoreSuccessDialog(RestoreReport report)
    {
        using var form = MakeFlexibleDialog("Restore complete", 760, 700,
            minWidth: 560, minHeight: 480);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(18, 14, 18, 14),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));    // summary
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f)); // scrollable profiles
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));    // bookmarks note
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));    // login note
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));    // button bar

        var summary = MakeWrapLabel(
            $"Restore complete ✓  {report.RestoredProfiles.Count} profile(s) restored.\n" +
            (report.RemappedProfiles.Count > 0
                ? $"{report.RemappedProfiles.Count} added as new profiles beside the existing ones " +
                  "(mapping shown per profile below).\n" : "") +
            (report.SkippedProfiles.Count > 0
                ? $"Skipped: {string.Join(", ", report.SkippedProfiles)}\n" : "") +
            (report.PathRewriteCount > 0
                ? $"Updated {report.PathRewriteCount} old Windows-user path(s) to this PC.\n" : "") +
            (report.SafetyBackupPath != null
                ? $"Safety backup: {report.SafetyBackupPath}\n" : "") +
            (report.UndoAvailable
                ? "Changed your mind? 'Undo Last Restore' on the Restore page puts this PC back as it was.\n" : "") +
            "Open a profile below to check it, or click Chrome's profile icon (top-right) " +
            "to see all profiles in the picker with their original names.", 10.5f);
        root.Controls.Add(summary, 0, 0);

        // Scrollable profile rows — every restored profile, not just the first few.
        var rows = new TableLayoutPanel { ColumnCount = 2, RowCount = 0 };
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210f));
        var remapByRestored = report.RestoredDirectoryMap
            .Where(kv => !kv.Key.Equals(kv.Value, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var dir in report.RestoredProfiles)
        {
            var name = _restoreManifest?.Profiles
                .FirstOrDefault(p => report.RestoredDirectoryMap.TryGetValue(p.DirectoryName, out var d) && d == dir)
                ?.DisplayName ?? dir;
            var caption = remapByRestored.TryGetValue(dir, out var original)
                ? $"{name}   ({original} → {dir})"
                : $"{name}   ({dir})";
            if (report.RestoredBookmarkCounts.TryGetValue(dir, out var bookmarkCount))
                caption += bookmarkCount > 0
                    ? $"   •   {bookmarkCount} bookmark(s) restored"
                    : "   •   0 bookmarks (none in backup)";
            if (report.MergedAccountBookmarkCounts.TryGetValue(dir, out var mergedCount) &&
                mergedCount > 0)
                caption += $"   •   {mergedCount} account bookmark(s) merged — " +
                           "bookmarks now show without login";
            var label = MakeWrapLabel(caption, 10.5f);
            label.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            label.Margin = new Padding(2, 8, 8, 8);
            var open = _theme.MakeButton("Open in Chrome", width: 200);
            open.Height = 38;
            open.Margin = new Padding(0, 3, 0, 3);
            var captured = dir;
            open.Click += (_, _) =>
            {
                if (!ChromeLocator.OpenProfile(captured))
                    MessageBox.Show(form, "Google Chrome was not found on this PC. " +
                        "Install Chrome, then open the profile picker.",
                        AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            int row = rows.RowCount++;
            rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rows.Controls.Add(label, 0, row);
            rows.Controls.Add(open, 1, row);
        }
        if (report.RestoredProfiles.Count == 0)
        {
            rows.RowCount = 1;
            rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rows.Controls.Add(MakeWrapLabel("No profiles were restored.", muted: true), 0, 0);
        }
        root.Controls.Add(MakeScrollArea(rows), 0, 1);

        var bookmarksNote = MakeWrapLabel("⭐  " + BookmarksCounter.VisibilityNote, 10f, muted: true);
        root.Controls.Add(bookmarksNote, 0, 2);
        var loginNote = MakeWrapLabel("🔑  " + LoginTransferHelp.ShortExplanation, 10f, muted: true);
        root.Controls.Add(loginNote, 0, 3);

        var loginHelp = _theme.MakeButton("Login transfer help", width: 210);
        loginHelp.Click += (_, _) => ShowLoginTransferHelpDialog();
        var openPasswords = _theme.MakeButton("Open Password Manager", width: 230);
        openPasswords.Click += (_, _) =>
        {
            var first = report.RestoredProfiles.FirstOrDefault();
            if (!ChromeLocator.OpenPasswordManagerSettings(first))
                MessageBox.Show(form, "Google Chrome was not found on this PC. " +
                    "Install Chrome, then open " + LoginTransferHelp.PasswordManagerSettingsUrl,
                    AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
        var close = _theme.MakeButton("Close", accent: true, width: 150);
        close.DialogResult = DialogResult.OK;
        root.Controls.Add(MakeDialogButtonBar(loginHelp, openPasswords, close), 0, 4);

        form.Controls.Add(root);
        form.AcceptButton = close;
        form.CancelButton = close;
        form.ShowDialog(this);
    }

    /// <summary>
    /// Conflict choice dialog. Add-as-new is pre-selected (recommended): on a PC that
    /// already has Chrome profiles, overwriting would destroy the existing logged-in
    /// profile and skipping would mean the restored profile never appears.
    /// Layout-panel based + scrollable mapping preview, so 100 conflicts and
    /// 125/150% DPI scaling cannot clip the buttons.
    /// Returns null when the user cancels (restore nothing).
    /// </summary>
    private ConflictAction? AskConflictAction(List<string> conflicts,
        List<string> selected, string destination)
    {
        // Preview exactly where Add-as-new would put each conflicting profile.
        var previewDecisions = conflicts.ToDictionary(
            c => c, _ => ConflictAction.AddAsNew, StringComparer.OrdinalIgnoreCase);
        var preview = RestoreEngine.PlanDestinationDirectories(
            _restoreManifest!, selected, previewDecisions, destination);
        string NameOf(string dir) => _restoreManifest!.Profiles
            .FirstOrDefault(p => p.DirectoryName == dir)?.DisplayName ?? dir;

        using var form = MakeFlexibleDialog("Profiles already exist on this PC", 720, 700,
            minWidth: 560, minHeight: 520);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 8,
            Padding = new Padding(18, 14, 18, 14),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // intro
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // add-new radio
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // add-new detail
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f)); // mapping preview (scrolls)
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // overwrite radio
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // overwrite detail
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // skip radio + detail
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // button bar

        root.Controls.Add(MakeWrapLabel(
            $"This PC already has {conflicts.Count} Chrome profile folder(s) with the same " +
            "name as in the backup. What should happen to them?", 10.5f), 0, 0);

        var addNew = _theme.MakeRadioButton(
            "Add as new profiles — keep existing + restored both  (recommended)", isChecked: true);
        addNew.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        root.Controls.Add(addNew, 0, 1);
        var addNewDetail = MakeWrapLabel(
            "Existing profiles on this PC stay exactly as they are. Restored profiles are added " +
            "beside them with their original names, so both appear in Chrome's profile picker. " +
            "Exact mapping:", 9.5f, muted: true);
        addNewDetail.Margin = new Padding(24, 0, 0, 6);
        root.Controls.Add(addNewDetail, 0, 2);

        var previewBox = _theme.MakeLogBox();
        previewBox.Text = string.Join("\r\n", conflicts.Select(c =>
            $"  • {c} ({NameOf(c)})  →  {preview.GetValueOrDefault(c, c)}"));
        previewBox.Dock = DockStyle.Fill;
        previewBox.Margin = new Padding(24, 0, 0, 10);
        root.Controls.Add(previewBox, 0, 3);

        var overwrite = _theme.MakeRadioButton("Overwrite existing profiles with the backup versions");
        overwrite.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        root.Controls.Add(overwrite, 0, 4);
        var overwriteDetail = MakeWrapLabel(
            "⚠ The existing profile(s) on this PC are replaced — their current logins, history and " +
            "bookmarks are lost" +
            (_restoreSafety.Checked
                ? " (a safety backup is created first, so you can undo)."
                : " and safety backup is OFF, so this cannot be undone."),
            9.5f, muted: true);
        overwriteDetail.Margin = new Padding(24, 0, 0, 8);
        root.Controls.Add(overwriteDetail, 0, 5);

        var skipPanel = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, Dock = DockStyle.Fill };
        skipPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        var skip = _theme.MakeRadioButton("Skip existing profiles — restore only the others");
        skip.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        skipPanel.Controls.Add(skip, 0, 0);
        var skipDetail = MakeWrapLabel(
            "The conflicting backup profiles are not restored at all and will not appear in Chrome.",
            9.5f, muted: true);
        skipDetail.Margin = new Padding(24, 0, 0, 4);
        skipPanel.Controls.Add(skipDetail, 0, 1);
        root.Controls.Add(skipPanel, 0, 6);

        var cancel = _theme.MakeButton("Cancel restore", width: 170);
        cancel.DialogResult = DialogResult.Cancel;
        var ok = _theme.MakeButton("Continue", accent: true, width: 170);
        ok.DialogResult = DialogResult.OK;
        root.Controls.Add(MakeDialogButtonBar(cancel, ok), 0, 7);

        form.Controls.Add(root);
        form.AcceptButton = ok;
        form.CancelButton = cancel;

        if (form.ShowDialog(this) != DialogResult.OK) return null;
        return addNew.Checked ? ConflictAction.AddAsNew
             : overwrite.Checked ? ConflictAction.Overwrite
             : ConflictAction.Skip;
    }
}
