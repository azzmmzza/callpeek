using System.Drawing;
using System.Windows.Forms;
using CallPeek.Core;

namespace CallPeek.Tray;

/// <summary>
/// The one window CallPeek has. The same fields serve as the installer on a new PC and as
/// the settings page afterwards; only the heading and the main button differ.
/// </summary>
internal sealed class SettingsForm : Form
{
    private readonly WatcherConfig _original;
    private readonly Func<WatcherConfig, bool, Task> _apply;

    private readonly Label _status;
    private readonly TextBox _extension = new() { Width = 120 };
    private readonly TextBox _password = new() { Width = 240, UseSystemPasswordChar = true };
    private readonly TextBox _server = new() { Width = 240 };
    private readonly CheckBox _autostart = NewCheck("Start CallPeek when I sign in to Windows");
    private readonly CheckBox _removeOld = NewCheck("Remove the old version of CallPeek");
    private readonly CheckBox _banner = NewCheck("Show a card on screen while a call is ringing");

    private readonly TableLayoutPanel _advanced;
    private readonly NumericUpDown _serverPort = NewNumber(1, 65535);
    private readonly NumericUpDown _localPort = NewNumber(0, 65535);
    private readonly NumericUpDown _expiry = NewNumber(30, 86400);
    private readonly NumericUpDown _clearDelay = NewNumber(0, 60);
    private readonly CheckBox _logging = NewCheck("Keep a log (last 7 days)");

    private readonly Button _ok;
    private readonly Button _close;
    private bool _busy;

    public bool RemoveOldVersion => _removeOld.Checked;

    /// <param name="oldFolders">Where old versions were found; empty hides the option to remove them.</param>
    /// <param name="startWithWindows">Null hides the option, for a copy that is not installed.</param>
    public SettingsForm(
        string title, string intro, string actionText,
        WatcherConfig cfg, bool? startWithWindows,
        Func<WatcherConfig, bool, Task> apply,
        IReadOnlyList<string>? oldFolders = null)
    {
        _original = cfg;
        _apply = apply;

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.75f);
        Text = title;
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        BackColor = SystemColors.Window;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var root = NewTable(1);
        root.Padding = new Padding(20, 16, 20, 16);

        root.Controls.Add(NewLabel(title, new Font("Segoe UI Semibold", 15f), new Padding(0, 0, 0, 2)));
        root.Controls.Add(NewLabel(intro, null, new Padding(0, 0, 0, 10)));

        _status = NewLabel("", new Font("Segoe UI Semibold", 9.75f), new Padding(0, 0, 0, 12));
        _status.Visible = false;
        root.Controls.Add(_status);

        var fields = NewTable(2);
        AddRow(fields, "&Extension", _extension);
        AddRow(fields, "", NewHint("Each PC needs its own extension."));
        AddRow(fields, "&Password", _password);
        AddRow(fields, "", NewHint("Leave empty if the extension has none."));
        var show = NewCheck("Show password");
        show.CheckedChanged += (_, _) => _password.UseSystemPasswordChar = !show.Checked;
        AddRow(fields, "", show);
        AddRow(fields, "PBX &address", _server);
        root.Controls.Add(fields);

        _autostart.Margin = new Padding(3, 12, 3, 3);
        if (startWithWindows is not null) root.Controls.Add(_autostart);
        root.Controls.Add(_banner);

        if (oldFolders is { Count: > 0 })
        {
            _removeOld.Checked = true;
            root.Controls.Add(_removeOld);
            var where = NewHint(string.Join(Environment.NewLine, oldFolders));
            where.UseMnemonic = false;
            where.MaximumSize = new Size(400, 0);
            where.Margin = new Padding(20, 0, 3, 3);
            root.Controls.Add(where);
        }

        _advanced = NewTable(2);
        AddRow(_advanced, "PBX port", _serverPort);
        AddRow(_advanced, "Local port", _localPort);
        AddRow(_advanced, "", NewHint("Change this only if another program uses it. 0 picks a free port."));
        AddRow(_advanced, "Renew login", WithUnit("every", _expiry, "seconds"));
        AddRow(_advanced, "Keep card", WithUnit("for", _clearDelay, "seconds after the call"));
        AddRow(_advanced, "", _logging);
        _advanced.Visible = false;

        var toggle = new LinkLabel
        {
            Text = "Show advanced settings",
            AutoSize = true,
            Margin = new Padding(3, 10, 3, 6),
            LinkBehavior = LinkBehavior.HoverUnderline,
        };
        toggle.LinkClicked += (_, _) =>
        {
            _advanced.Visible = !_advanced.Visible;
            toggle.Text = _advanced.Visible ? "Hide advanced settings" : "Show advanced settings";
        };
        root.Controls.Add(toggle);
        root.Controls.Add(_advanced);

        _ok = NewButton(actionText);
        _close = NewButton("Close");
        _ok.Click += async (_, _) => await ApplyAsync();
        _close.Click += (_, _) => Close();
        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, 14, 0, 0),
        };
        buttons.Controls.Add(_close);
        buttons.Controls.Add(_ok);
        root.Controls.Add(buttons);

        Controls.Add(root);
        AcceptButton = _ok;
        CancelButton = _close;

        _extension.Text = cfg.Extension;
        _password.Text = cfg.Password;
        _server.Text = cfg.Server;
        _autostart.Checked = startWithWindows ?? false;
        _banner.Checked = cfg.ShowBanner;
        SetNumber(_serverPort, cfg.ServerPort);
        SetNumber(_localPort, cfg.LocalPort);
        SetNumber(_expiry, cfg.RegisterExpirySeconds);
        SetNumber(_clearDelay, cfg.ClearDelaySeconds);
        _logging.Checked = cfg.LogToFile;

        ResumeLayout(false);
        PerformLayout();
    }

    public void SetStatus(string text, Color colour)
    {
        _status.Text = text;
        _status.ForeColor = colour;
        _status.Visible = text.Length > 0;
    }

    private async Task ApplyAsync()
    {
        if (_busy) return;

        var cfg = _original.Clone();
        cfg.Extension = _extension.Text.Trim();
        cfg.Password = _password.Text;
        cfg.Server = _server.Text.Trim();
        cfg.ShowBanner = _banner.Checked;
        cfg.ServerPort = (int)_serverPort.Value;
        cfg.LocalPort = (int)_localPort.Value;
        cfg.RegisterExpirySeconds = (int)_expiry.Value;
        cfg.ClearDelaySeconds = (int)_clearDelay.Value;
        cfg.LogToFile = _logging.Checked;

        _busy = true;
        _ok.Enabled = _close.Enabled = false;
        UseWaitCursor = true;
        try
        {
            cfg.Validate();
            await _apply(cfg, _autostart.Checked);
        }
        catch (Exception ex)
        {
            Logging.Write($"settings not applied: {ex}");
            SetStatus(ex.Message, StatusColours.Bad);
        }
        finally
        {
            _busy = false;
            if (!IsDisposed)
            {
                UseWaitCursor = false;
                _ok.Enabled = _close.Enabled = true;
            }
        }
    }

    /// <summary>Opening the advanced settings makes the window taller; keep the buttons on screen.</summary>
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (!Visible) return;

        var area = Screen.FromControl(this).WorkingArea;
        Location = new Point(
            Math.Max(area.Left, Math.Min(Left, area.Right - Width)),
            Math.Max(area.Top, Math.Min(Top, area.Bottom - Height)));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Closing halfway through an install would leave it half done.
        if (_busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        base.OnFormClosing(e);
    }

    // ---------------------------------------------------------------- control helpers

    private static TableLayoutPanel NewTable(int columns)
    {
        var table = new TableLayoutPanel
        {
            ColumnCount = columns,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty,
        };
        for (int i = 0; i < columns; i++) table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        return table;
    }

    private static void AddRow(TableLayoutPanel table, string label, Control control)
    {
        int row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(new Label
        {
            Text = label,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            // The same minimum in every table lines up the basic and advanced fields.
            MinimumSize = new Size(95, 0),
            Margin = new Padding(3, 3, 14, 3),
        }, 0, row);
        control.Anchor = AnchorStyles.Left;
        table.Controls.Add(control, 1, row);
    }

    private static FlowLayoutPanel WithUnit(string before, Control input, string after)
    {
        var panel = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = Padding.Empty,
        };
        panel.Controls.Add(new Label { Text = before, AutoSize = true, Anchor = AnchorStyles.Left });
        panel.Controls.Add(input);
        panel.Controls.Add(new Label { Text = after, AutoSize = true, Anchor = AnchorStyles.Left });
        return panel;
    }

    private static Label NewLabel(string text, Font? font, Padding margin)
    {
        var label = new Label { Text = text, AutoSize = true, MaximumSize = new Size(420, 0), Margin = margin };
        if (font is not null) label.Font = font;
        return label;
    }

    private static Label NewHint(string text) => new()
    {
        Text = text,
        AutoSize = true,
        MaximumSize = new Size(250, 0),
        ForeColor = Color.FromArgb(0x60, 0x60, 0x60),
        Margin = new Padding(3, 0, 3, 8),
    };

    private static CheckBox NewCheck(string text) => new() { Text = text, AutoSize = true };

    private static Button NewButton(string text) => new()
    {
        Text = text,
        AutoSize = true,
        MinimumSize = new Size(96, 32),
        Margin = new Padding(8, 0, 0, 0),
        UseVisualStyleBackColor = true,
    };

    private static NumericUpDown NewNumber(int min, int max) =>
        new() { Minimum = min, Maximum = max, Width = 90 };

    private static void SetNumber(NumericUpDown box, int value) =>
        box.Value = Math.Clamp(value, box.Minimum, box.Maximum);
}

/// <summary>Darker than the tray colours so the text is readable on a white window.</summary>
internal static class StatusColours
{
    public static readonly Color Good = Color.FromArgb(0x1E, 0x7B, 0x3A);
    public static readonly Color Bad = Color.FromArgb(0xB3, 0x26, 0x1E);
    public static readonly Color Neutral = Color.FromArgb(0x60, 0x60, 0x60);
}
