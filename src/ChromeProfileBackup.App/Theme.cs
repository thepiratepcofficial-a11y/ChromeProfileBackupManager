namespace ChromeProfileBackup.App;

/// <summary>
/// Dark purple theme (matching the owner's reference screenshot) + light theme.
/// Every control created through these factories is registered with a role, so
/// toggling the theme recolors the whole UI in one pass.
/// </summary>
public sealed class Theme
{
    public bool Dark { get; private set; } = true;

    public Color Bg => Dark ? Color.FromArgb(23, 20, 43) : Color.FromArgb(244, 244, 250);
    public Color Panel => Dark ? Color.FromArgb(34, 30, 61) : Color.White;
    public Color PanelAlt => Dark ? Color.FromArgb(42, 37, 74) : Color.FromArgb(238, 236, 248);
    public Color Border => Dark ? Color.FromArgb(74, 64, 120) : Color.FromArgb(205, 200, 228);
    public Color Text => Dark ? Color.FromArgb(238, 236, 255) : Color.FromArgb(32, 28, 58);
    public Color Muted => Dark ? Color.FromArgb(168, 160, 205) : Color.FromArgb(105, 98, 140);
    public Color Accent => Color.FromArgb(124, 92, 255);
    public Color AccentHover => Color.FromArgb(145, 116, 255);
    public Color OnAccent => Color.White;
    public Color Input => Dark ? Color.FromArgb(28, 24, 52) : Color.White;
    public Color Good => Color.FromArgb(52, 199, 123);
    public Color Warn => Color.FromArgb(245, 176, 65);
    public Color Bad => Color.FromArgb(240, 84, 84);

    private enum Role { Bg, Panel, PanelAlt, Text, Muted, AccentButton, GhostButton, Input, Grid, NavButton, NavButtonActive }
    private readonly List<(Control Control, Role Role)> _registered = new();

    public void SetDark(bool dark)
    {
        Dark = dark;
        foreach (var (control, role) in _registered)
            if (!control.IsDisposed) Apply(control, role);
    }

    private T Register<T>(T control, Role role) where T : Control
    {
        _registered.Add((control, role));
        Apply(control, role);
        return control;
    }

    private void Apply(Control c, Role role)
    {
        switch (role)
        {
            case Role.Bg: c.BackColor = Bg; c.ForeColor = Text; break;
            case Role.Panel: c.BackColor = Panel; c.ForeColor = Text; break;
            case Role.PanelAlt: c.BackColor = PanelAlt; c.ForeColor = Text; break;
            case Role.Text: c.ForeColor = Text; c.BackColor = Color.Transparent; break;
            case Role.Muted: c.ForeColor = Muted; c.BackColor = Color.Transparent; break;
            case Role.AccentButton:
                c.BackColor = Accent; c.ForeColor = OnAccent;
                if (c is Button b) { b.FlatAppearance.BorderColor = Accent; }
                break;
            case Role.GhostButton:
                c.BackColor = PanelAlt; c.ForeColor = Text;
                if (c is Button gb) { gb.FlatAppearance.BorderColor = Border; }
                break;
            case Role.Input: c.BackColor = Input; c.ForeColor = Text; break;
            case Role.NavButton: c.BackColor = Color.Transparent; c.ForeColor = Muted; break;
            case Role.NavButtonActive: c.BackColor = Accent; c.ForeColor = OnAccent; break;
            case Role.Grid:
                if (c is DataGridView g)
                {
                    g.BackgroundColor = Panel;
                    g.GridColor = Border;
                    g.DefaultCellStyle.BackColor = Panel;
                    g.DefaultCellStyle.ForeColor = Text;
                    g.DefaultCellStyle.SelectionBackColor = Accent;
                    g.DefaultCellStyle.SelectionForeColor = OnAccent;
                    g.AlternatingRowsDefaultCellStyle.BackColor = PanelAlt;
                    g.AlternatingRowsDefaultCellStyle.ForeColor = Text;
                    g.ColumnHeadersDefaultCellStyle.BackColor = PanelAlt;
                    g.ColumnHeadersDefaultCellStyle.ForeColor = Text;
                    g.ColumnHeadersDefaultCellStyle.SelectionBackColor = PanelAlt;
                }
                break;
        }
    }

    // ---------- Control factories (consistent professional look) ----------

    public Panel MakePanel(bool alt = false) => Register(new Panel(), alt ? Role.PanelAlt : Role.Panel);
    public Panel MakeBgPanel() => Register(new Panel(), Role.Bg);

    public Label MakeLabel(string text, float size = 10f, bool bold = false, bool muted = false) =>
        Register(new Label
        {
            Text = text,
            AutoSize = true,
            Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
        }, muted ? Role.Muted : Role.Text);

    public Button MakeButton(string text, bool accent = false, int width = 0)
    {
        var b = new Button
        {
            Text = text,
            Height = 34,
            AutoSize = width == 0,
            Width = width == 0 ? 120 : width,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI", 10f, accent ? FontStyle.Bold : FontStyle.Regular),
            Cursor = Cursors.Hand,
            Padding = new Padding(10, 0, 10, 0),
        };
        b.FlatAppearance.BorderSize = 1;
        b.MouseEnter += (_, _) => { if (accent) b.BackColor = AccentHover; };
        b.MouseLeave += (_, _) => { if (accent) b.BackColor = Accent; };
        return Register(b, accent ? Role.AccentButton : Role.GhostButton);
    }

    public Button MakeNavButton(string text)
    {
        var b = new Button
        {
            Text = "   " + text,
            Dock = DockStyle.Top,
            Height = 44,
            FlatStyle = FlatStyle.Flat,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Segoe UI", 10.5f),
            Cursor = Cursors.Hand,
        };
        b.FlatAppearance.BorderSize = 0;
        return Register(b, Role.NavButton);
    }

    /// <summary>Mark one nav button active, others inactive (re-registers roles).</summary>
    public void SetNavActive(Button active, IEnumerable<Button> all)
    {
        foreach (var b in all)
        {
            var role = b == active ? Role.NavButtonActive : Role.NavButton;
            for (int i = 0; i < _registered.Count; i++)
                if (_registered[i].Control == b) _registered[i] = (b, role);
            Apply(b, role);
            b.Font = new Font("Segoe UI", 10.5f, b == active ? FontStyle.Bold : FontStyle.Regular);
        }
    }

    public TextBox MakeTextBox(string text = "", bool password = false) =>
        Register(new TextBox
        {
            Text = text,
            Height = 30,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 10f),
            UseSystemPasswordChar = password,
        }, Role.Input);

    public ComboBox MakeCombo(params string[] items)
    {
        var c = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Height = 30,
            Font = new Font("Segoe UI", 10f),
            FlatStyle = FlatStyle.Flat,
        };
        c.Items.AddRange(items);
        if (items.Length > 0) c.SelectedIndex = 0;
        return Register(c, Role.Input);
    }

    public CheckBox MakeCheckBox(string text, bool isChecked = false) =>
        Register(new CheckBox
        {
            Text = text,
            Checked = isChecked,
            AutoSize = true,
            Font = new Font("Segoe UI", 10f),
            Cursor = Cursors.Hand,
        }, Role.Text);

    public RadioButton MakeRadioButton(string text, bool isChecked = false) =>
        Register(new RadioButton
        {
            Text = text,
            Checked = isChecked,
            AutoSize = true,
            Font = new Font("Segoe UI", 10f),
            Cursor = Cursors.Hand,
        }, Role.Text);

    public DataGridView MakeGrid() =>
        Register(new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            ReadOnly = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 10f),
            ColumnHeadersHeight = 36,
            RowTemplate = { Height = 40 },
            EnableHeadersVisualStyles = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        }, Role.Grid);

    public ProgressBar MakeProgress() => new()
    {
        Height = 18,
        Style = ProgressBarStyle.Continuous,
        Minimum = 0,
        Maximum = 1000,
    };

    public TextBox MakeLogBox() =>
        Register(new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Consolas", 9f),
            WordWrap = true,
        }, Role.Input);

    /// <summary>Coloured initial avatar (used when a profile has no Google picture).</summary>
    public static Bitmap InitialAvatar(string name, int size = 32)
    {
        var palette = new[]
        {
            Color.FromArgb(124, 92, 255), Color.FromArgb(38, 166, 154), Color.FromArgb(239, 108, 0),
            Color.FromArgb(216, 27, 96), Color.FromArgb(30, 136, 229), Color.FromArgb(67, 160, 71),
            Color.FromArgb(142, 36, 170), Color.FromArgb(0, 137, 123),
        };
        var color = palette[Math.Abs(name.GetHashCode()) % palette.Length];
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, 0, 0, size - 1, size - 1);
        var letter = string.IsNullOrWhiteSpace(name) ? "?" : name.Trim()[..1].ToUpperInvariant();
        using var font = new Font("Segoe UI", size * 0.45f, FontStyle.Bold);
        var textSize = g.MeasureString(letter, font);
        g.DrawString(letter, font, Brushes.White,
            (size - textSize.Width) / 2, (size - textSize.Height) / 2);
        return bmp;
    }

    public static Bitmap? LoadAvatar(string? picturePath, string fallbackName, int size = 32)
    {
        if (!string.IsNullOrEmpty(picturePath) && File.Exists(picturePath))
        {
            try
            {
                using var fs = new FileStream(picturePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var img = Image.FromStream(fs);
                return new Bitmap(img, size, size);
            }
            catch { /* fall through to initial avatar */ }
        }
        return InitialAvatar(fallbackName, size);
    }
}
