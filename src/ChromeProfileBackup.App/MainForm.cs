using ChromeProfileBackup.Core;

namespace ChromeProfileBackup.App;

/// <summary>
/// Main window: sidebar navigation (Dashboard / Detected Profiles / Create Backup /
/// Restore Backup / Backup History / Settings / About), dark purple theme like the
/// owner's reference design, light theme toggle. All real work is in Core;
/// this form only collects choices, confirms, and reports honestly.
/// </summary>
public sealed partial class MainForm : Form
{
    private readonly Theme _theme = new();
    private readonly string _appDataDir;
    private readonly string _settingsPath;
    private readonly AppSettings _settings;
    private readonly HistoryStore _history;

    private DetectionResult? _detection;
    private readonly HashSet<string> _selectedProfiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Bitmap> _avatarCache = new(StringComparer.OrdinalIgnoreCase);
    private bool _busy;

    private readonly Dictionary<string, Panel> _pages = new();
    private readonly Dictionary<string, Button> _navButtons = new();
    private Panel _content = null!;

    // Dashboard
    private Label _dashChrome = null!, _dashProfiles = null!, _dashSize = null!,
                  _dashLastBackup = null!, _dashPackages = null!, _dashPath = null!;
    // Profiles page
    private DataGridView _profilesGrid = null!;
    private TextBox _profileSearch = null!;
    private ComboBox _profileSort = null!;
    private Label _profileCounts = null!;

    public MainForm(string? packageToOpen = null)
    {
        _appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ChromeProfileBackupManager");
        Directory.CreateDirectory(_appDataDir);
        _settingsPath = Path.Combine(_appDataDir, "settings.json");
        _settings = SettingsStore.Load(_settingsPath);
        _history = new HistoryStore(Path.Combine(_appDataDir, "history.json"));
        _theme.SetDark(_settings.DarkTheme);

        Text = $"{AppInfo.Name}  v{AppInfo.Version}";
        Width = 1220;
        Height = 800;
        MinimumSize = new Size(1020, 660);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10f);
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "app.ico");
            if (File.Exists(iconPath)) Icon = new Icon(iconPath);
        }
        catch { /* icon is cosmetic */ }

        BuildShell();
        BuildDashboardPage();
        BuildProfilesPage();
        BuildBackupPage();
        BuildRestorePage();
        BuildHistoryPage();
        BuildSettingsPage();
        BuildAboutPage();
        _theme.SetDark(_settings.DarkTheme);   // apply to every registered control

        Shown += async (_, _) =>
        {
            await RefreshDetectionAsync();
            if (!string.IsNullOrEmpty(packageToOpen))
            {
                ShowPage("Restore Backup");
                SetRestorePackage(packageToOpen);
            }
        };
    }

    private string LastRestoreRecordPath =>
        Path.Combine(_appDataDir, "last-restore.json");

    private string LogFolder =>
        string.IsNullOrWhiteSpace(_settings.LogFolder)
            ? Path.Combine(_appDataDir, "logs")
            : _settings.LogFolder;

    private string NewLogPath(string kind)
    {
        Directory.CreateDirectory(LogFolder);
        return Path.Combine(LogFolder, $"{kind}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
    }

    private string UserDataPath =>
        string.IsNullOrWhiteSpace(_settings.CustomUserDataPath)
            ? ProfileDetector.DefaultUserDataPath()
            : _settings.CustomUserDataPath;

    // ---------------- Shell ----------------

    private void BuildShell()
    {
        var sidebar = _theme.MakePanel(alt: true);
        sidebar.Dock = DockStyle.Left;
        sidebar.Width = 238;

        var title = _theme.MakeLabel("Chrome Profile\nBackup & Restore", 15f, bold: true);
        title.Location = new Point(18, 18);
        var version = _theme.MakeLabel($"Manager  •  v{AppInfo.Version}", 9.5f, muted: true);
        version.Location = new Point(18, 78);
        sidebar.Controls.Add(title);
        sidebar.Controls.Add(version);

        var navPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 118, 10, 10) };
        sidebar.Controls.Add(navPanel);
        navPanel.BringToFront();
        title.BringToFront();
        version.BringToFront();

        string[] pages = { "Dashboard", "Detected Profiles", "Create Backup", "Restore Backup",
                           "Backup History", "Settings", "About" };
        // Dock.Top stacks in reverse add order, so add bottom-up.
        for (int i = pages.Length - 1; i >= 0; i--)
        {
            var page = pages[i];
            var button = _theme.MakeNavButton(page);
            button.Click += (_, _) => ShowPage(page);
            navPanel.Controls.Add(button);
            _navButtons[page] = button;
        }

        var themeButton = _theme.MakeButton(_settings.DarkTheme ? "☀  Light theme" : "☾  Dark theme");
        themeButton.Dock = DockStyle.Bottom;
        themeButton.Height = 40;
        themeButton.Click += (_, _) =>
        {
            _settings.DarkTheme = !_settings.DarkTheme;
            _theme.SetDark(_settings.DarkTheme);
            themeButton.Text = _settings.DarkTheme ? "☀  Light theme" : "☾  Dark theme";
            BackColor = _theme.Bg;
            SettingsStore.Save(_settingsPath, _settings);
            SyncSettingsPage();
        };
        sidebar.Controls.Add(themeButton);

        _content = _theme.MakeBgPanel();
        _content.Dock = DockStyle.Fill;

        Controls.Add(_content);
        Controls.Add(sidebar);
        BackColor = _theme.Bg;
    }

    private Panel AddPage(string name, string heading, string subheading)
    {
        var page = _theme.MakeBgPanel();
        page.Dock = DockStyle.Fill;
        page.Padding = new Padding(24, 18, 24, 18);
        page.Visible = false;

        var head = _theme.MakeLabel(heading, 17f, bold: true);
        head.Dock = DockStyle.Top;
        head.Height = 34;
        var sub = _theme.MakeLabel(subheading, 10f, muted: true);
        sub.Dock = DockStyle.Top;
        sub.Height = 26;

        var body = _theme.MakeBgPanel();
        body.Dock = DockStyle.Fill;
        body.AutoScroll = true;   // small windows / high DPI: scroll, never clip

        page.Controls.Add(body);
        page.Controls.Add(sub);
        page.Controls.Add(head);
        _content.Controls.Add(page);
        _pages[name] = page;
        return body;
    }

    private void ShowPage(string name)
    {
        foreach (var (key, page) in _pages) page.Visible = key == name;
        _theme.SetNavActive(_navButtons[name], _navButtons.Values);
        if (name == "Create Backup") OnBackupPageShown();
        if (name == "Backup History") RefreshHistoryGrid();
        if (name == "Dashboard") UpdateDashboard();
    }

    // ---------------- Dashboard ----------------

    private void BuildDashboardPage()
    {
        var body = AddPage("Dashboard", "Dashboard",
            "Back up all your Chrome profiles into one package. Restore them on a fresh Windows with original names.");

        var cards = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 150,
            ColumnCount = 4,
            RowCount = 1,
        };
        for (int i = 0; i < 4; i++) cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

        Panel Card(string title, out Label value, out Label sub)
        {
            var card = _theme.MakePanel();
            card.Margin = new Padding(0, 0, 14, 0);
            card.Padding = new Padding(16);
            var t = _theme.MakeLabel(title, 9.5f, bold: true, muted: true);
            t.Dock = DockStyle.Top;
            value = _theme.MakeLabel("—", 20f, bold: true);
            value.Dock = DockStyle.Top;
            value.Height = 42;
            sub = _theme.MakeLabel("", 9.5f, muted: true);
            sub.Dock = DockStyle.Fill;
            card.Controls.Add(sub);
            card.Controls.Add(value);
            card.Controls.Add(t);
            return card;
        }

        cards.Controls.Add(Card("DETECTED PROFILES", out _dashProfiles, out var profilesSub), 0, 0);
        profilesSub.Text = "Default + Profile 1, 2, 3 … (100+ supported)";
        cards.Controls.Add(Card("TOTAL PROFILE SIZE", out _dashSize, out var sizeSub), 1, 0);
        sizeSub.Text = "Cache excluded from backup by default";
        cards.Controls.Add(Card("LAST BACKUP", out _dashLastBackup, out var lastSub), 2, 0);
        lastSub.Text = "From Backup History on this PC";
        cards.Controls.Add(Card("BACKUP PACKAGES", out _dashPackages, out var pkgSub), 3, 0);
        pkgSub.Text = "Known .cpb packages on this PC";

        _dashChrome = _theme.MakeLabel("Checking Chrome…", 11f, bold: true);
        _dashChrome.Dock = DockStyle.Top;
        _dashChrome.Height = 30;
        _dashPath = _theme.MakeLabel("", 9.5f, muted: true);
        _dashPath.Dock = DockStyle.Top;
        _dashPath.Height = 24;

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 52, Padding = new Padding(0, 8, 0, 0) };
        var refresh = _theme.MakeButton("↻  Refresh detection");
        refresh.Click += async (_, _) => await RefreshDetectionAsync();
        var backup = _theme.MakeButton("Create Backup", accent: true);
        backup.Click += (_, _) => ShowPage("Create Backup");
        var restore = _theme.MakeButton("Restore Backup");
        restore.Click += (_, _) => ShowPage("Restore Backup");
        var loginHelp = _theme.MakeButton("🔑  Login transfer help");
        loginHelp.Click += (_, _) => ShowLoginTransferHelpDialog();
        buttons.Controls.AddRange(new Control[] { refresh, backup, restore, loginHelp });

        var note = _theme.MakeLabel(
            "Important, honestly: history, bookmarks, extensions and settings are preserved as files. " +
            "Saved passwords, cookies and Gmail login sessions are protected by Windows (DPAPI) and may not work " +
            "after reinstalling Windows — you will sign in to each Gmail account again manually. " +
            "Profiles will appear in Chrome's profile picker with their original names and avatars.\n\n" +
            "Backup encryption (AES-256) is strongly recommended: one package holds all your profiles. " +
            "Everything is processed locally — nothing is uploaded anywhere.",
            10f, muted: true);
        note.Dock = DockStyle.Top;
        note.AutoSize = false;
        note.Height = 110;

        body.Controls.Add(note);
        body.Controls.Add(buttons);
        body.Controls.Add(_dashPath);
        body.Controls.Add(_dashChrome);
        body.Controls.Add(cards);
        ShowPage("Dashboard");
    }

    private void UpdateDashboard()
    {
        var chromeExe = ChromeLocator.FindChromeExe();
        var version = ChromeLocator.ChromeVersion();
        _dashChrome.Text = chromeExe != null
            ? $"✓ Google Chrome installed{(version != null ? $"  (version {version})" : "")}" +
              (ProfileDetector.IsChromeRunning() ? "  —  Chrome is RUNNING (close it before backup/restore)" : "  —  Chrome is closed")
            : "✗ Google Chrome not found in the usual install locations. Install Chrome first, or set a custom User Data path in Settings.";
        _dashPath.Text = "User Data: " + UserDataPath;

        if (_detection != null)
        {
            _dashProfiles.Text = _detection.Profiles.Count.ToString();
            _dashSize.Text = FormatHelpers.Bytes(_detection.TotalSizeBytes);
        }
        var last = _history.Entries.OrderByDescending(e => e.CreatedUtc).FirstOrDefault();
        _dashLastBackup.Text = last != null ? last.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd") : "Never";
        _dashPackages.Text = _history.Entries.Count.ToString();
    }

    // ---------------- Profiles page ----------------

    private void BuildProfilesPage()
    {
        var body = AddPage("Detected Profiles", "Detected Profiles",
            "Tick the profiles to back up. All profiles are selected by default — one operation backs up everything.");

        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(0, 4, 0, 4) };
        _profileSearch = _theme.MakeTextBox();
        _profileSearch.Width = 260;
        _profileSearch.PlaceholderText = "Search name, e-mail or folder…";
        _profileSearch.TextChanged += (_, _) => RebuildProfilesGrid();
        _profileSort = _theme.MakeCombo("Sort: profile order", "Sort: name A–Z", "Sort: size (largest first)");
        _profileSort.Width = 210;
        _profileSort.SelectedIndexChanged += (_, _) => RebuildProfilesGrid();
        var selectAll = _theme.MakeButton("Select All");
        selectAll.Click += (_, _) =>
        {
            if (_detection != null)
                foreach (var p in _detection.Profiles) _selectedProfiles.Add(p.DirectoryName);
            RebuildProfilesGrid();
        };
        var selectNone = _theme.MakeButton("Deselect All");
        selectNone.Click += (_, _) => { _selectedProfiles.Clear(); RebuildProfilesGrid(); };
        var refresh = _theme.MakeButton("↻  Refresh");
        refresh.Click += async (_, _) => await RefreshDetectionAsync();
        var toBackup = _theme.MakeButton("Create Backup →", accent: true);
        toBackup.Click += (_, _) => ShowPage("Create Backup");
        toolbar.Controls.AddRange(new Control[]
            { _profileSearch, _profileSort, selectAll, selectNone, refresh, toBackup });

        _profilesGrid = _theme.MakeGrid();
        _profilesGrid.Columns.Add(new DataGridViewCheckBoxColumn
            { Name = "sel", HeaderText = "✓", Width = 44, FillWeight = 8 });
        _profilesGrid.Columns.Add(new DataGridViewImageColumn
            { Name = "avatar", HeaderText = "", Width = 52, FillWeight = 10, ImageLayout = DataGridViewImageCellLayout.Zoom });
        _profilesGrid.Columns.Add(new DataGridViewTextBoxColumn
            { Name = "name", HeaderText = "Profile name", ReadOnly = true, FillWeight = 34 });
        _profilesGrid.Columns.Add(new DataGridViewTextBoxColumn
            { Name = "dir", HeaderText = "Directory", ReadOnly = true, FillWeight = 20 });
        _profilesGrid.Columns.Add(new DataGridViewTextBoxColumn
            { Name = "email", HeaderText = "Account", ReadOnly = true, FillWeight = 34 });
        _profilesGrid.Columns.Add(new DataGridViewTextBoxColumn
            { Name = "size", HeaderText = "Size", ReadOnly = true, FillWeight = 16 });
        _profilesGrid.Columns.Add(new DataGridViewTextBoxColumn
            { Name = "modified", HeaderText = "Last modified", ReadOnly = true, FillWeight = 22 });
        _profilesGrid.Columns.Add(new DataGridViewTextBoxColumn
            { Name = "health", HeaderText = "Health", ReadOnly = true, FillWeight = 20 });
        _profilesGrid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_profilesGrid.IsCurrentCellDirty)
                _profilesGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _profilesGrid.CellValueChanged += (_, e) =>
        {
            if (e.RowIndex < 0 || _profilesGrid.Columns[e.ColumnIndex].Name != "sel") return;
            var row = _profilesGrid.Rows[e.RowIndex];
            if (row.Tag is ChromeProfileInfo p)
            {
                if (row.Cells["sel"].Value is true) _selectedProfiles.Add(p.DirectoryName);
                else _selectedProfiles.Remove(p.DirectoryName);
                UpdateProfileCounts();
            }
        };

        _profileCounts = _theme.MakeLabel("", 10.5f, bold: true);
        _profileCounts.Dock = DockStyle.Bottom;
        _profileCounts.Height = 34;

        body.Controls.Add(_profilesGrid);
        body.Controls.Add(_profileCounts);
        body.Controls.Add(toolbar);
    }

    private async Task RefreshDetectionAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            _dashChrome.Text = "Detecting Chrome profiles…";
            var firstDetection = _detection == null;
            _detection = await ProfileDetector.DetectAsync(UserDataPath);
            if (firstDetection)
                foreach (var p in _detection.Profiles) _selectedProfiles.Add(p.DirectoryName);
            else
                _selectedProfiles.IntersectWith(_detection.Profiles.Select(p => p.DirectoryName));

            foreach (var bmp in _avatarCache.Values) bmp.Dispose();
            _avatarCache.Clear();
            RebuildProfilesGrid();
            UpdateDashboard();

            if (!_detection.UserDataExists)
                MessageBox.Show(this,
                    $"Chrome User Data folder was not found:\n{UserDataPath}\n\n" +
                    "Install Google Chrome and open it once, or set a custom User Data path in Settings.",
                    "Chrome data not found", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else if (_detection.LocalStateError != null)
                MessageBox.Show(this, _detection.LocalStateError, "Local State problem",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Profile detection failed:\n" + ex.Message, AppInfo.Name,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { _busy = false; }
    }

    private void RebuildProfilesGrid()
    {
        if (_detection == null) return;
        var search = _profileSearch.Text.Trim();
        IEnumerable<ChromeProfileInfo> profiles = _detection.Profiles;
        if (search.Length > 0)
            profiles = profiles.Where(p =>
                p.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                p.DirectoryName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                p.UserName.Contains(search, StringComparison.OrdinalIgnoreCase));
        profiles = _profileSort.SelectedIndex switch
        {
            1 => profiles.OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase),
            2 => profiles.OrderByDescending(p => p.SizeBytes),
            _ => profiles,
        };

        _profilesGrid.Rows.Clear();
        foreach (var p in profiles)
        {
            if (!_avatarCache.TryGetValue(p.DirectoryName, out var avatar))
            {
                avatar = Theme.LoadAvatar(p.GoogleProfilePicturePath, p.DisplayName)!;
                _avatarCache[p.DirectoryName] = avatar;
            }
            var rowIndex = _profilesGrid.Rows.Add(
                _selectedProfiles.Contains(p.DirectoryName),
                avatar,
                p.DisplayName,
                p.DirectoryName,
                p.UserName,
                FormatHelpers.Bytes(p.SizeBytes),
                p.LastModifiedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "—",
                p.HealthLabel);
            var row = _profilesGrid.Rows[rowIndex];
            row.Tag = p;
            if (!p.IsHealthy)
                row.Cells["health"].Style.ForeColor = _theme.Warn;
            if (p.Issues.Count > 0)
                row.Cells["health"].ToolTipText = string.Join("\n", p.Issues);
        }
        UpdateProfileCounts();
    }

    private void UpdateProfileCounts()
    {
        if (_detection == null) { _profileCounts.Text = ""; return; }
        var selectedSize = _detection.Profiles
            .Where(p => _selectedProfiles.Contains(p.DirectoryName)).Sum(p => p.SizeBytes);
        _profileCounts.Text =
            $"Detected Profiles: {_detection.Profiles.Count}    •    " +
            $"Selected Profiles: {_selectedProfiles.Count}    •    " +
            $"Estimated Backup Size: {FormatHelpers.Bytes(selectedSize)} (before compression, cache excluded)";
    }

    private List<string> SelectedProfileDirs() =>
        _detection?.Profiles.Where(p => _selectedProfiles.Contains(p.DirectoryName))
            .Select(p => p.DirectoryName).ToList() ?? new List<string>();

    // ---------------- Shared helpers ----------------

    private static string? PickFolder(string description, string? initial = null)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = description,
            UseDescriptionForTitle = true,
            InitialDirectory = !string.IsNullOrEmpty(initial) && Directory.Exists(initial) ? initial : "",
        };
        return dialog.ShowDialog() == DialogResult.OK ? dialog.SelectedPath : null;
    }

    private string? AskPassword(string title, string prompt)
    {
        using var form = MakeFlexibleDialog(title, 480, 260, minWidth: 400, minHeight: 230);
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
            Padding = new Padding(18, 14, 18, 14),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(MakeWrapLabel(prompt), 0, 0);
        var box = _theme.MakeTextBox(password: true);
        box.Dock = DockStyle.Fill;
        box.Height = 34;
        root.Controls.Add(box, 0, 1);
        var cancel = _theme.MakeButton("Cancel", width: 140);
        cancel.DialogResult = DialogResult.Cancel;
        var ok = _theme.MakeButton("Open package", accent: true, width: 170);
        ok.DialogResult = DialogResult.OK;
        root.Controls.Add(MakeDialogButtonBar(cancel, ok), 0, 2);
        form.Controls.Add(root);
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        return form.ShowDialog(this) == DialogResult.OK ? box.Text : null;
    }

    private void SetBusy(bool busy, params Button[] keepEnabled)
    {
        _busy = busy;
        foreach (var button in _navButtons.Values) button.Enabled = !busy;
        foreach (var b in keepEnabled) b.Enabled = true;
    }
}
