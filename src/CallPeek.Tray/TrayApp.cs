using System.Drawing;
using System.Windows.Forms;
using CallPeek.Core;

namespace CallPeek.Tray;

/// <summary>Owns the tray icon, the banner and the lifetime of the SIP watcher.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly string _configPath;
    private readonly bool _isPortable;
    private readonly List<IDisposable> _signals = [];
    private WatcherConfig _cfg;
    private SipWatcher? _watcher;
    private SettingsForm? _settings;
    private (string Text, Color Colour) _status = ("Starting…", StatusColours.Neutral);
    private bool _quitting;
    private readonly NotifyIcon _tray;
    private readonly BannerForm _banner;
    private readonly ToolStripMenuItem _statusItem;

    // A hidden window gives us a reliable handle to marshal watcher events onto the UI thread.
    private readonly Form _pump;

    private Icon? _currentIcon;
    private int _liveCalls;
    private object? _failedWatcher;

    public TrayApp(WatcherConfig cfg, string configPath, bool isPortable, string? problem)
    {
        _cfg = cfg;
        _configPath = configPath;
        _isPortable = isPortable;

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
        menu.Items.Add("Settings…", null, (_, _) => ShowSettings());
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

        _tray.DoubleClick += (_, _) => ShowSettings();

        _signals.Add(InstanceSignals.Listen(InstanceSignals.ShowSettings, () => OnUi(ShowSettings)));
        _signals.Add(InstanceSignals.Listen(InstanceSignals.Quit, () => OnUi(QuitAsync)));

        try
        {
            if (problem is not null) throw new InvalidDataException(problem);
            cfg.Validate();
        }
        catch (InvalidDataException ex)
        {
            // Nothing to connect with yet, so ask for it, even when started in the background.
            ShowFailure(ex.Message);
            ShowSettings();
            return;
        }

        _ = StartWatcherAsync();
    }

    // ---------------------------------------------------------------- settings

    public void ShowSettings()
    {
        if (_quitting) return;
        if (_settings is null)
        {
            _settings = new SettingsForm(
                "CallPeek settings",
                "You can close this window. CallPeek keeps running next to the clock.",
                "Save",
                _cfg,
                _isPortable ? null : Installer.StartsWithWindows(),
                ApplySettingsAsync);
            _settings.FormClosed += (_, _) => _settings = null;
            _settings.SetStatus(_status.Text, _status.Colour);
            _settings.Show();
        }
        _settings.Activate();
    }

    private async Task ApplySettingsAsync(WatcherConfig cfg, bool startWithWindows)
    {
        cfg.Save(_configPath);
        if (!_isPortable) Installer.SetStartWithWindows(startWithWindows);

        await StopWatcherAsync();
        if (_quitting) return;

        _cfg = cfg;
        Logging.Init(cfg.LogToFile);
        Logging.Write("settings saved, reconnecting");
        await StartWatcherAsync();
    }

    // ---------------------------------------------------------------- watcher

    private async Task StartWatcherAsync()
    {
        Logging.Write($"extension {_cfg.Extension} -> {_cfg.Server}:{_cfg.ServerPort}");

        var watcher = new SipWatcher(_cfg, Logging.Write);
        watcher.StateChanged += OnStateChanged;
        watcher.CallStarted += OnCallStarted;
        watcher.CallEnded += OnCallEnded;
        _watcher = watcher;

        try
        {
            await watcher.StartAsync();
        }
        catch (Exception ex)
        {
            Logging.Write($"start failed: {ex}");
            ShowFailure(ex.Message);
        }
    }

    private async Task StopWatcherAsync()
    {
        var old = _watcher;
        _watcher = null;   // Its remaining events are ignored from here on.
        _liveCalls = 0;
        _banner.Hide();
        if (old is null) return;

        try
        {
            await old.StopAsync();
        }
        catch (Exception ex)
        {
            Logging.Write($"shutdown error: {ex.Message}");
        }
    }

    private void SetStatus(string text, Color colour)
    {
        _status = (text, colour);
        _statusItem.Text = text;
        _settings?.SetStatus(text, colour);
        if (_liveCalls == 0) _tray.Text = Trim($"CallPeek — {text}");
    }

    private void ShowFailure(string reason)
    {
        if (_liveCalls == 0) SetIcon(TrayIcons.Error, filled: true);
        SetStatus(reason, StatusColours.Bad);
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
        if (sender != _watcher) return;

        switch (e.State)
        {
            case WatcherState.Registered:
                if (_liveCalls == 0) SetIcon(TrayIcons.Online, filled: false);
                SetStatus($"Connected as extension {_cfg.Extension}", StatusColours.Good);
                break;

            case WatcherState.Registering:
                // While retrying, keep showing why the last attempt failed.
                if (_status.Colour == StatusColours.Bad && _failedWatcher == sender) break;
                if (_liveCalls == 0) SetIcon(TrayIcons.Offline, filled: false);
                SetStatus("Connecting…", StatusColours.Neutral);
                break;

            case WatcherState.RegistrationFailed:
                _failedWatcher = sender;
                ShowFailure(e.Detail ?? "Not connected");
                break;
        }
    });

    private void OnCallStarted(object? sender, CallStartedEventArgs e) => OnUi(() =>
    {
        if (sender != _watcher) return;
        _liveCalls++;
        SetIcon(TrayIcons.Accent, filled: true);

        var label = e.Call.Label;
        _tray.Text = Trim($"CallPeek — {label}");

        // The card has a line for each, so the number is not repeated after the name.
        var name = e.Call.DisplayName.Trim();
        bool hasBoth = name.Length > 0 && e.Call.Number.Length > 0 && name != e.Call.Number;
        var subtitle = hasBoth
            ? $"{e.Call.Number}   ·   ringing since {e.Call.ArrivedAt:HH:mm:ss}"
            : $"Ringing since {e.Call.ArrivedAt:HH:mm:ss}";

        if (_cfg.ShowBanner) _banner.ShowCall(hasBoth ? name : label, subtitle);

        _tray.BalloonTipTitle = "Incoming call";
        _tray.BalloonTipText = label;
        _tray.BalloonTipIcon = ToolTipIcon.Info;
        _tray.ShowBalloonTip(5000);
    });

    private void OnCallEnded(object? sender, CallEndedEventArgs e) => OnUi(() =>
    {
        if (sender != _watcher) return;
        _liveCalls = Math.Max(0, _liveCalls - 1);
        if (_liveCalls > 0) return;

        var delay = Math.Max(0, _cfg.ClearDelaySeconds) * 1000;
        var timer = new System.Windows.Forms.Timer { Interval = Math.Max(1, delay) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            timer.Dispose();
            if (_liveCalls > 0 || _quitting) return;

            _banner.Hide();
            bool failed = _status.Colour == StatusColours.Bad;
            bool online = _status.Colour == StatusColours.Good;
            SetIcon(failed ? TrayIcons.Error : online ? TrayIcons.Online : TrayIcons.Offline, filled: failed);
            _tray.Text = Trim($"CallPeek — {_status.Text}");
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
            CallPeek {Application.ProductVersion.Split('+')[0]}

            Shows who is calling. It cannot answer, hang up or dial —
            there is no audio code in this program at all.

            Extension : {_cfg.Extension}
            PBX       : {_cfg.Server}:{_cfg.ServerPort}
            Status    : {_status.Text}
            """,
            "About CallPeek", MessageBoxButtons.OK, MessageBoxIcon.Information);

    private async void QuitAsync()
    {
        if (_quitting) return;
        _quitting = true;
        _tray.Visible = false;
        _settings?.Hide();
        await StopWatcherAsync();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var signal in _signals) signal.Dispose();
            _settings?.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _currentIcon?.Dispose();
            _banner.Dispose();
            _pump.Dispose();
        }
        base.Dispose(disposing);
    }
}
