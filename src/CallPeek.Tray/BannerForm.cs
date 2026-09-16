using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CallPeek.Tray;

/// <summary>
/// A borderless always-on-top card in the corner of the screen, shown for as long
/// as the call is ringing. This is the closest Windows equivalent to the persistent
/// GNOME top-bar label — a balloon tip alone vanishes after a few seconds.
/// </summary>
public sealed class BannerForm : Form
{
    private readonly Label _nameLabel;
    private readonly Label _subLabel;

    private static readonly Color CardBack = Color.FromArgb(0x1E, 0x1E, 0x1E);
    private static readonly Color CardEdge = Color.FromArgb(0x3A, 0x3A, 0x3A);

    public BannerForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = CardBack;
        Size = new Size(430, 118);
        Padding = new Padding(18, 14, 18, 14);
        DoubleBuffered = true;

        var title = new Label
        {
            Text = "Incoming call",
            ForeColor = TrayIcons.Accent,
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(22, 14),
            BackColor = Color.Transparent,
        };

        _nameLabel = new Label
        {
            Text = "",
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 16f, FontStyle.Bold),
            AutoEllipsis = true,
            Location = new Point(20, 34),
            Size = new Size(392, 32),
            BackColor = Color.Transparent,
        };

        _subLabel = new Label
        {
            Text = "",
            ForeColor = Color.FromArgb(0xB0, 0xB0, 0xB0),
            Font = new Font("Segoe UI", 9.5f),
            AutoEllipsis = true,
            Location = new Point(21, 70),
            Size = new Size(390, 22),
            BackColor = Color.Transparent,
        };

        Controls.Add(title);
        Controls.Add(_nameLabel);
        Controls.Add(_subLabel);

        // Clicking anywhere dismisses the banner; the call itself is unaffected.
        Click += (_, _) => Hide();
        foreach (Control c in Controls) c.Click += (_, _) => Hide();
    }

    /// <summary>Never take focus when shown — someone may be mid-sentence in another app.</summary>
    protected override bool ShowWithoutActivation => true;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using var edge = new Pen(CardEdge, 1f);
        g.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);

        // Accent stripe down the left edge.
        using var accent = new SolidBrush(TrayIcons.Accent);
        g.FillRectangle(accent, 0, 0, 5, Height);
    }

    public void ShowCall(string label, string subtitle)
    {
        _nameLabel.Text = label;
        _subLabel.Text = subtitle;

        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Location = new Point(area.Right - Width - 18, area.Bottom - Height - 18);

        if (!Visible)
        {
            // Show without activating so we don't steal focus.
            NativeMethods.ShowWindow(Handle, NativeMethods.SW_SHOWNOACTIVATE);
            Visible = true;
        }
        TopMost = true;
        Invalidate();
    }
}
