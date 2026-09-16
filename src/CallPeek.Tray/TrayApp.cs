using System.Drawing;
using System.Windows.Forms;
using CallPeek.Core;

namespace CallPeek.Tray;

/// <summary>Owns the tray icon, the banner and the lifetime of the SIP watcher.</summary>
public sealed class TrayApp : ApplicationContext
{
    private readonly WatcherConfig _cfg;
    private readonly SipWatcher _watcher;
    private readonly NotifyIcon _tray;
    private readonly BannerForm _banner;
    private readonly ToolStripMenuItem _statusItem;
    private readonly Action<string> _log;

    // A hidden window gives us a reliable handle to marshal watcher events onto the UI thread.
    private readonly Form _pump;

    private Icon? _currentIcon;
    private int _liveCalls;

    public TrayApp(WatcherConfig cfg, Action<string> log)
    {
        _cfg = cfg;
        _log = log;

        _pump = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            ShowInTaskbar = false,
            WindowState = FormWindowState.Minimized,
            Opacity = 0,
            Size = new Size(1, 1),
        };
        _pump.Load += (_, _) => _pump.Hide();
        _pump.Show();
        _pump.Hide();

        _banner = new BannerForm();

        _statusItem = new ToolStripMenuItem("Starting…") { Enabled = false };

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open log folder", null, (_, _) => OpenLogFolder());
        menu.Items.Add("About CallPeek", null, (_, _) => ShowAbout());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => QuitAsync());

        _tray = new NotifyIcon
        {
            Visible = true,
            ContextMenuStrip = menu,
            Text = "CallPeek — starting",
        };
        SetIcon(TrayIcons.Offline, filled: false);

        _tray.DoubleClick += (_, _) => ShowAbout();

        _watcher = new SipWatcher(cfg, log);
        _watcher.StateChanged += OnStateChanged;
        _watcher.CallStarted += OnCallStarted;
        _watcher.CallEnded += OnCallEnded;

        _ = StartWatcherAsync();
    }

    private async Task StartWatcherAsync()
    {
        try
        {
            await _watcher.StartAsync();
        }
        catch (Exception ex)
        {
            _log($"start failed: {ex}");
            OnUi(() =>
            {
                SetIcon(TrayIcons.Error, filled: true);
                _statusItem.Text = "Failed to start";
                _tray.Text = Trim($"CallPeek — {ex.Message}");
                MessageBox.Show(
                    $"CallPeek could not start:\n\n{ex.Message}",
                    "CallPeek", MessageBoxButtons.OK, MessageBoxIcon.Error);
            });
        }
    }

    /// <summary>Marshals onto the UI thread — watcher events arrive on background threads.</summary>
    private void OnUi(Action action)
    {
        if (_pump.IsDisposed) return;
        try
        {
            if (_pump.InvokeRequired) _pump.BeginInvoke(action);
            else action();
        }
        catch (ObjectDisposedException)
        {
            // Shutting down; nothing to update.
        }
    }

    private void SetIcon(Color colour, bool filled)
    {
        var next = TrayIcons.Build(colour, filled);
        _tray.Icon = next;

        // Dispose the icon we replaced, not the one now in use.
        _currentIcon?.Dispose();
        _currentIcon = next;
    }

    /// <summary>NotifyIcon.Text throws above 63 characters.</summary>
    private static string Trim(string s) => s.Length <= 63 ? s : s[..60] + "…";

    private void OnStateChanged(object? sender, StateChangedEventArgs e) => OnUi(() =>
    {
        // A live call owns the icon colour; don't overwrite it with registration state.
        if (_liveCalls > 0) return;

        switch (e.State)
        {
            case WatcherState.Registered:
                SetIcon(TrayIcons.Online, filled: false);
                _statusItem.Text = $"Registered as {_cfg.Extension}";
                _tray.Text = Trim($"CallPeek — registered as {_cfg.Extension}");
                break;

            case WatcherState.Registering:
                SetIcon(TrayIcons.Offline, filled: false);
                _statusItem.Text = "Registering…";
                _tray.Text = "CallPeek — registering";
                break;

            case WatcherState.RegistrationFailed:
                SetIcon(TrayIcons.Error, filled: true);
                _statusItem.Text = $"Not registered: {e.Detail}";
                _tray.Text = Trim($"CallPeek — {e.Detail}");
                break;

            case WatcherState.Stopped:
                SetIcon(TrayIcons.Offline, filled: false);
                _statusItem.Text = "Stopped";
                _tray.Text = "CallPeek — stopped";
                break;
        }
    });

    private void OnCallStarted(object? sender, CallStartedEventArgs e) => OnUi(() =>
    {
        _liveCalls++;
        SetIcon(TrayIcons.Accent, filled: true);

        var label = e.Call.Label;
        _tray.Text = Trim($"CallPeek — {label}");

        var subtitle = string.IsNullOrWhiteSpace(e.Call.DisplayName)
            ? $"Ringing since {e.Call.ArrivedAt:HH:mm:ss}"
            : $"{e.Call.Number}   ·   ringing since {e.Call.ArrivedAt:HH:mm:ss}";

        if (_cfg.ShowBanner) _banner.ShowCall(label, subtitle);

        _tray.BalloonTipTitle = "Incoming call";
        _tray.BalloonTipText = label;
        _tray.BalloonTipIcon = ToolTipIcon.Info;
        _tray.ShowBalloonTip(5000);
    });

    private void OnCallEnded(object? sender, CallEndedEventArgs e) => OnUi(() =>
    {
        _liveCalls = Math.Max(0, _liveCalls - 1);
        if (_liveCalls > 0) return;

        var delay = Math.Max(0, _cfg.ClearDelaySeconds) * 1000;
        var timer = new System.Windows.Forms.Timer { Interval = Math.Max(1, delay) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            timer.Dispose();
            if (_liveCalls > 0) return;

            _banner.Hide();
            bool registered = _watcher.State == WatcherState.Registered;
            SetIcon(registered ? TrayIcons.Online : TrayIcons.Offline, filled: false);
            _tray.Text = Trim(registered
                ? $"CallPeek — registered as {_cfg.Extension}"
                : "CallPeek — not registered");
        };
        timer.Start();
    });

    private void OpenLogFolder()
    {
        try
        {
            var dir = Logging.LogDirectory;
            Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not open the log folder:\n{ex.Message}",
                "CallPeek", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ShowAbout() =>
        MessageBox.Show(
            $"""
            CallPeek 1.0

            Shows who is calling. It cannot answer, hang up or dial —
            there is no audio code in this program at all.

            Extension : {_cfg.Extension}
            PBX       : {_cfg.Server}:{_cfg.ServerPort}
            Status    : {_watcher.State}
            """,
            "About CallPeek", MessageBoxButtons.OK, MessageBoxIcon.Information);

    private async void QuitAsync()
    {
        _tray.Visible = false;
        try
        {
            await _watcher.StopAsync();
        }
        catch (Exception ex)
        {
            _log($"shutdown error: {ex.Message}");
        }
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _currentIcon?.Dispose();
            _banner.Dispose();
            _pump.Dispose();
        }
        base.Dispose(disposing);
    }
}
