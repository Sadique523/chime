using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Chime.Models;
using Chime.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Chime;

public sealed class MainForm : Form
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly SettingsStore _settings;
    private readonly AncsBleService _ble;
    private readonly ToastService _toasts;
    private readonly bool _startMinimized;

    private readonly object _notifLock = new();
    private readonly List<NotificationItem> _notifications = new();
    private uint _testUidCounter = 900_000;

    private readonly WebView2 _webView;
    private readonly NotifyIcon _trayIcon;
    private readonly Icon _idleIcon;
    private readonly Icon _connectedIcon;
    private readonly ToolStripMenuItem _dndMenuItem;
    private readonly ToolStripMenuItem _startupMenuItem;
    private readonly ToolStripMenuItem _statusMenuItem;

    private bool _webViewReady;
    private bool _isExiting;
    private bool _isDarkTheme;

    public MainForm(
        SettingsStore settings,
        AncsBleService ble,
        ToastService toasts,
        bool startMinimized)
    {
        _settings = settings;
        _ble = ble;
        _toasts = toasts;
        _startMinimized = startMinimized;

        Text = "Chime";
        Width = 560;
        Height = 660;
        MinimumSize = new Size(400, 480);
        StartPosition = FormStartPosition.CenterScreen;

        _isDarkTheme = IsSystemDarkMode();
        ApplyWindowChromeTheme(_isDarkTheme);

        _idleIcon = LoadIconAsset("chime.ico");
        _connectedIcon = LoadIconAsset("chime-connected.ico", fallback: _idleIcon);
        Icon = _idleIcon;

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = _isDarkTheme
                ? Color.FromArgb(0x11, 0x11, 0x13)
                : Color.FromArgb(0xFF, 0xFF, 0xFF)
        };
        Controls.Add(_webView);

        _statusMenuItem = new ToolStripMenuItem("Waiting for iPhone") { Enabled = false };
        _dndMenuItem = new ToolStripMenuItem("Do Not Disturb")
        {
            CheckOnClick = true,
            Checked = _settings.Current.DoNotDisturb
        };
        _dndMenuItem.Click += (_, _) =>
        {
            _settings.SetDoNotDisturb(_dndMenuItem.Checked);
            PushStateToUi();
        };

        _startupMenuItem = new ToolStripMenuItem("Start with Windows")
        {
            CheckOnClick = true,
            Checked = _settings.Current.StartWithWindows
        };
        _startupMenuItem.Click += (_, _) =>
        {
            _settings.SetStartWithWindows(_startupMenuItem.Checked);
            _startupMenuItem.Checked = _settings.Current.StartWithWindows;
            PushStateToUi();
        };

        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add(_statusMenuItem);
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("Open Chime", null, (_, _) => ShowCompanionWindow());
        trayMenu.Items.Add(_dndMenuItem);
        trayMenu.Items.Add("Reconnect iPhone", null, (_, _) => _ = _ble.ReconnectAsync());
        trayMenu.Items.Add(_startupMenuItem);
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("Quit", null, (_, _) => ExitApplication());

        _trayIcon = new NotifyIcon
        {
            Icon = _idleIcon,
            Text = "Chime — Waiting for iPhone",
            Visible = true,
            ContextMenuStrip = trayMenu
        };
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                if (Visible && WindowState != FormWindowState.Minimized)
                {
                    Hide();
                }
                else
                {
                    ShowCompanionWindow();
                }
            }
        };

        _ble.StatusChanged += OnBleStatusChanged;
        _ble.NotificationReceived += OnBleNotificationReceived;
        _ble.NotificationRemoved += OnBleNotificationRemoved;

        _toasts.OpenAppRequested += () => BeginInvoke(ShowCompanionWindow);
        _toasts.NotificationActionRequested += (uid, positive) =>
        {
            _ = HandleNotificationActionAsync(uid, positive);
        };

        Load += OnFormLoad;
        Shown += OnFormShown;
        FormClosing += OnFormClosing;
    }

    private async void OnFormLoad(object? sender, EventArgs e)
    {
        ApplyWindowChromeTheme(_isDarkTheme);
        await InitializeWebViewAsync();
        await _ble.StartAsync();
    }

    private void OnFormShown(object? sender, EventArgs e)
    {
        if (_startMinimized)
        {
            Hide();
        }
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            var userDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Chime",
                "WebView2");
            Directory.CreateDirectory(userDataDir);

            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataDir);
            await _webView.EnsureCoreWebView2Async(env);

            var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "chime.local",
                wwwroot,
                CoreWebView2HostResourceAccessKind.Allow);

            _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            _webView.CoreWebView2.Settings.IsZoomControlEnabled = false;

            _webView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            _webView.CoreWebView2.NavigationCompleted += (_, _) =>
            {
                _webViewReady = true;
                PushStateToUi();
            };

            _webView.CoreWebView2.Navigate("https://chime.local/index.html");
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Chime requires Microsoft Edge WebView2 Runtime to display its window.\n\n{ex.Message}",
                "Chime",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var cmd = JsonSerializer.Deserialize<UiCommand>(e.WebMessageAsJson, JsonOptions);
            if (cmd is null)
            {
                return;
            }

            switch (cmd.Type)
            {
                case "ready":
                    _webViewReady = true;
                    PushStateToUi();
                    break;

                case "themeChanged":
                    _isDarkTheme = string.Equals(cmd.Theme, "dark", StringComparison.OrdinalIgnoreCase);
                    ApplyWindowChromeTheme(_isDarkTheme);
                    break;

                case "connectDevice" when !string.IsNullOrWhiteSpace(cmd.DeviceId):
                    _ = _ble.ConnectToDeviceAsync(cmd.DeviceId, userInitiated: true);
                    break;

                case "reconnect":
                    _ = _ble.ReconnectAsync();
                    break;

                case "refreshDevices":
                    _ = _ble.RefreshPairedDevicesAsync();
                    break;

                case "setAdvertising" when cmd.Value.HasValue:
                    _ = _ble.SetAdvertisingAsync(cmd.Value.Value);
                    break;

                case "setDnd" when cmd.Value.HasValue:
                    _settings.SetDoNotDisturb(cmd.Value.Value);
                    _dndMenuItem.Checked = cmd.Value.Value;
                    PushStateToUi();
                    break;

                case "setStartup" when cmd.Value.HasValue:
                    _settings.SetStartWithWindows(cmd.Value.Value);
                    _startupMenuItem.Checked = _settings.Current.StartWithWindows;
                    PushStateToUi();
                    break;

                case "setAppMuted" when !string.IsNullOrWhiteSpace(cmd.AppIdentifier) && cmd.Muted.HasValue:
                    _settings.SetAppMuted(cmd.AppIdentifier, cmd.Muted.Value);
                    PushStateToUi();
                    break;

                case "notificationAction" when cmd.Uid.HasValue:
                    var isPositive = string.Equals(cmd.Action, "positive", StringComparison.OrdinalIgnoreCase);
                    _ = HandleNotificationActionAsync(cmd.Uid.Value, isPositive);
                    break;

                case "clearHistory":
                    lock (_notifLock)
                    {
                        _notifications.Clear();
                    }
                    _toasts.ClearAll();
                    PushStateToUi();
                    break;

                case "sendTestNotification":
                    SendTestNotification();
                    break;

                case "openBluetoothSettings":
                    Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true });
                    break;
            }
        }
        catch
        {
            // Ignore malformed UI messages
        }
    }

    private void OnBleStatusChanged(ConnectionSnapshot snapshot)
    {
        if (IsDisposed)
        {
            return;
        }

        BeginInvoke(() =>
        {
            var isConnected = string.Equals(snapshot.Phase, "connected", StringComparison.OrdinalIgnoreCase);
            _trayIcon.Icon = isConnected ? _connectedIcon : _idleIcon;
            _statusMenuItem.Text = isConnected
                ? $"Connected · {snapshot.ConnectedDeviceName ?? "iPhone"}"
                : snapshot.StatusText;

            var tooltip = isConnected
                ? $"Chime — Connected ({snapshot.ConnectedDeviceName ?? "iPhone"})"
                : $"Chime — {snapshot.StatusText}";
            _trayIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
            PushStateToUi();
        });
    }

    private void OnBleNotificationReceived(NotificationItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.AppIdentifier))
        {
            _settings.RecordAppSeen(item.AppIdentifier, item.AppName);
        }

        lock (_notifLock)
        {
            var existingIdx = _notifications.FindIndex(n => n.Uid == item.Uid);
            if (existingIdx >= 0)
            {
                _notifications.RemoveAt(existingIdx);
            }

            _notifications.Insert(0, item);
            if (_notifications.Count > 150)
            {
                _notifications.RemoveAt(_notifications.Count - 1);
            }
        }

        var shouldToast = !_settings.Current.DoNotDisturb &&
                          !_settings.IsAppMuted(item.AppIdentifier) &&
                          (!item.PreExisting || _settings.Current.ShowPreExistingToasts);

        if (shouldToast)
        {
            _toasts.Show(item);
        }

        if (!IsDisposed)
        {
            BeginInvoke(PushStateToUi);
        }
    }

    private void OnBleNotificationRemoved(uint uid)
    {
        _toasts.Remove(uid);

        lock (_notifLock)
        {
            var existing = _notifications.FirstOrDefault(n => n.Uid == uid);
            if (existing is not null)
            {
                existing.Dismissed = true;
            }
        }

        if (!IsDisposed)
        {
            BeginInvoke(PushStateToUi);
        }
    }

    private async Task HandleNotificationActionAsync(uint uid, bool positive)
    {
        NotificationItem? item;
        lock (_notifLock)
        {
            item = _notifications.FirstOrDefault(n => n.Uid == uid);
        }

        if (item is not null && !item.IsTest)
        {
            await _ble.PerformNotificationActionAsync(uid, positive);
        }

        _toasts.Remove(uid);
        if (item is not null)
        {
            item.Dismissed = true;
        }

        if (!IsDisposed)
        {
            BeginInvoke(PushStateToUi);
        }
    }

    private void SendTestNotification()
    {
        var uid = Interlocked.Increment(ref _testUidCounter);
        var item = new NotificationItem
        {
            Uid = uid,
            AppIdentifier = "com.apple.MobileSMS",
            AppName = "Messages",
            Title = "iPhone Preview",
            Subtitle = "Chime",
            Message = "Windows notifications and the live feed are working.",
            Category = "Social",
            ReceivedAt = DateTimeOffset.Now,
            HasNegativeAction = true,
            NegativeActionLabel = "Dismiss",
            IsTest = true
        };

        OnBleNotificationReceived(item);
    }

    private void PushStateToUi()
    {
        if (!_webViewReady || _webView.CoreWebView2 is null || IsDisposed)
        {
            return;
        }

        List<NotificationItem> snapshotNotifs;
        lock (_notifLock)
        {
            snapshotNotifs = _notifications.ToList();
        }

        var payload = new UiStatePayload
        {
            Connection = _ble.GetSnapshot(),
            Settings = _settings.Current,
            Notifications = snapshotNotifs
        };

        PostEventToUi("state", payload);
    }

    private void PostEventToUi(string type, object data)
    {
        if (!_webViewReady || _webView.CoreWebView2 is null || IsDisposed)
        {
            return;
        }

        try
        {
            var json = JsonSerializer.Serialize(new { type, data }, JsonOptions);
            _webView.CoreWebView2.PostWebMessageAsJson(json);
        }
        catch
        {
            // Ignore if WebView2 is tearing down
        }
    }

    private void ShowCompanionWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
        PushStateToUi();
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_isExiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        if (!ReferenceEquals(_connectedIcon, _idleIcon))
        {
            _connectedIcon.Dispose();
        }
        _idleIcon.Dispose();
        _toasts.Dispose();
        _ = _ble.DisposeAsync();
    }

    private void ExitApplication()
    {
        _isExiting = true;
        Close();
        Application.Exit();
    }

    private void ApplyWindowChromeTheme(bool dark)
    {
        BackColor = dark
            ? Color.FromArgb(0x11, 0x11, 0x13)
            : Color.FromArgb(0xFF, 0xFF, 0xFF);

        if (_webView is not null && !_webView.IsDisposed)
        {
            _webView.DefaultBackgroundColor = BackColor;
        }

        if (!IsHandleCreated)
        {
            return;
        }

        int useDark = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(Handle, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));

        // COLORREF is 0x00BBGGRR
        int captionColor = dark ? 0x00131111 : 0x00FFFFFF;
        int textColor = dark ? 0x00F5F4F4 : 0x00131111;
        _ = DwmSetWindowAttribute(Handle, DwmwaCaptionColor, ref captionColor, sizeof(int));
        _ = DwmSetWindowAttribute(Handle, DwmwaTextColor, ref textColor, sizeof(int));
    }

    private static bool IsSystemDarkMode()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value)
            {
                return value == 0;
            }
        }
        catch
        {
            // Default to light
        }

        return false;
    }

    private static Icon LoadIconAsset(string fileName, Icon? fallback = null)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", fileName);
            if (File.Exists(path))
            {
                return new Icon(path);
            }
        }
        catch
        {
            // Fall through to executable icon
        }

        if (fallback is not null)
        {
            return fallback;
        }

        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                var extracted = Icon.ExtractAssociatedIcon(exePath);
                if (extracted is not null)
                {
                    return extracted;
                }
            }
        }
        catch
        {
            // Fall through
        }

        return SystemIcons.Application;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
