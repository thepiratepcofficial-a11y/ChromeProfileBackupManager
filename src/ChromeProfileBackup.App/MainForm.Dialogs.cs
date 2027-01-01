using ChromeProfileBackup.Core;

namespace ChromeProfileBackup.App;

/// <summary>
/// Flexible dialog helpers. Owner test (v0.1.3) found the restore-complete
/// popup's Close button cut off at the bottom: dialogs were FixedDialog with
/// hand-placed controls, which clip at 125/150% DPI scaling and small
/// screens. Every dialog now uses layout panels: content area scrolls,
/// button bar is anchored at the bottom and always fully visible, the
/// window is resizable with a sensible minimum size, and AutoScaleMode.Dpi
/// handles display scaling.
/// </summary>
public sealed partial class MainForm
{
    /// <summary>Resizable, DPI-aware dialog sized to fit the working area.</summary>
    private Form MakeFlexibleDialog(string title, int width, int height,
        int minWidth = 520, int minHeight = 420)
    {
        var area = Screen.FromControl(this).WorkingArea;
        var form = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.Sizable,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = true,
            MinimizeBox = false,
            ShowInTaskbar = false,
            AutoScaleMode = AutoScaleMode.Dpi,
            BackColor = _theme.Bg,
            MinimumSize = new Size(
                Math.Min(minWidth, Math.Max(360, area.Width - 24)),
                Math.Min(minHeight, Math.Max(320, area.Height - 24))),
        };
        form.ClientSize = new Size(
            Math.Clamp(width, form.MinimumSize.Width, Math.Max(form.MinimumSize.Width, area.Width - 24)),
            Math.Clamp(height, form.MinimumSize.Height, Math.Max(form.MinimumSize.Height, area.Height - 24)));
        return form;
    }

    /// <summary>Bottom button bar: buttons right-aligned, always fully visible
    /// because it lives in its own AutoSize layout row, never overlapped by content.</summary>
    private Panel MakeDialogButtonBar(params Button[] buttons)
    {
        var bar = new Panel { Dock = DockStyle.Fill, Height = 52, Padding = new Padding(0, 8, 0, 0) };
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
        };
        foreach (var button in buttons)
        {
            button.Height = 38;
            button.Margin = new Padding(8, 0, 0, 0);
            flow.Controls.Add(button);
        }
        bar.Controls.Add(flow);
        return bar;
    }

    /// <summary>Wrapping label that grows with its layout row instead of clipping.</summary>
    private Label MakeWrapLabel(string text, float size = 10f, bool bold = false, bool muted = false)
    {
        var label = _theme.MakeLabel(text, size, bold, muted);
        label.AutoSize = true;
        label.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        label.Margin = new Padding(0, 0, 0, 8);
        return label;
    }

    /// <summary>Scrollable container whose inner table tracks the visible width,
    /// so rows never hide under the scrollbar at any window size / DPI.</summary>
    private Panel MakeScrollArea(TableLayoutPanel inner)
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        inner.Dock = DockStyle.Top;
        inner.AutoSize = true;
        inner.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        void FitWidth() =>
            inner.Width = Math.Max(200, scroll.ClientSize.Width -
                (scroll.VerticalScroll.Visible ? SystemInformation.VerticalScrollBarWidth : 0));
        scroll.Resize += (_, _) => FitWidth();
        scroll.Controls.Add(inner);
        FitWidth();
        return scroll;
    }

    /// <summary>"Login transfer help": honest DPAPI explanation + official Chrome
    /// password export/import steps. No password extraction, no decryption bypass.</summary>
    private void ShowLoginTransferHelpDialog()
    {
        using var form = MakeFlexibleDialog("Login transfer help — why Chrome asks you to sign in again",
            760, 680, minWidth: 560, minHeight: 460);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(18, 14, 18, 14),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var text = _theme.MakeLogBox();
        text.Text = LoginTransferHelp.FullText.Replace("\n", "\r\n");
        text.Dock = DockStyle.Fill;
        text.Font = new Font("Segoe UI", 10.5f);
        root.Controls.Add(text, 0, 0);

        var openPasswords = _theme.MakeButton("Open Chrome Password Manager settings", width: 330);
        openPasswords.Click += (_, _) =>
        {
            if (!ChromeLocator.OpenPasswordManagerSettings())
                MessageBox.Show(form, "Google Chrome was not found on this PC. " +
                    "Install Chrome, then open " + LoginTransferHelp.PasswordManagerSettingsUrl,
                    AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
        var close = _theme.MakeButton("Close", accent: true, width: 150);
        close.DialogResult = DialogResult.OK;
        root.Controls.Add(MakeDialogButtonBar(openPasswords, close), 0, 1);

        form.Controls.Add(root);
        form.AcceptButton = close;
        form.CancelButton = close;
        form.ShowDialog(this);
    }
}
