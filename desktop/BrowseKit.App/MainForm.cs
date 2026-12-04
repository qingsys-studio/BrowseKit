using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using BrowseKit.App.Services;
using BrowseKit.Shell;
using Microsoft.Web.WebView2.Core;

namespace BrowseKit.App;

internal sealed class MainForm : Form
{
    private const int TitleBarHeight = 36;
    private const int ResizeGrip = 6;
    private const int WmNcHitTest = 0x0084;
    private const int WmNcLButtonDblClk = 0x00A3;
    private const int WmHotkey = 0x0312;
    private const int HtClient = 1;
    private const int HtCaption = 2;
    private const int HtLeft = 10;
    private const int HtRight = 11;
    private const int HtTop = 12;
    private const int HtTopLeft = 13;
    private const int HtTopRight = 14;
    private const int HtBottom = 15;
    private const int HtBottomLeft = 16;
    private const int HtBottomRight = 17;

    private readonly Panel _titleBar;
    private readonly Panel _leftCluster;
    private readonly Label _titleLabel;
    private readonly ServiceLamp _webUiLamp;
    private readonly ServiceLamp _mcpLamp;
    private readonly ServiceLamp _mcpoLamp;
    private readonly ServiceLamp _chromeLamp;
    private readonly Label _statusLabel;
    private readonly Button _refreshButton;
    private readonly Button _dockButton;
    private readonly Button _tasksButton;
    private readonly Button _startButton;
    private readonly Button _stopButton;
    private readonly Button _logButton;
    private readonly Button _minimizeButton;
    private readonly Button _maximizeButton;
    private readonly Button _closeButton;
    private readonly Microsoft.Web.WebView2.WinForms.WebView2 _webView;
    private readonly ToolTip _toolTip = new();
    private readonly NotifyIcon _tray;
    private readonly Icon _trayIcon;
    private readonly ContextMenuStrip _trayMenu;

    private ServiceHealthMonitor? _health;
    private ServiceHealthSnapshot _latest = ServiceHealthSnapshot.Unknown;
    private Rectangle? _savedBounds;
    private string _hotkeyBinding = "";
    private int _hotkeyError;
    private int _dockGate;
    private bool _docked;
    private bool _hotkeyRegistered;
    private bool _showingBootstrap;
    private bool _autoNavigatedToWebUi;
    private bool _exitRequested;
    private readonly SidecarManager _sidecar = new();
    private LogWindow? _logWindow;

    public MainForm()
    {
        Text = "BrowseKit";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1280, 820);
        MinimumSize = new Size(1280, 640);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.FromArgb(18, 18, 18);
        Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

        _titleBar = new Panel
        {
            Dock = DockStyle.Top,
            Height = TitleBarHeight,
            BackColor = Color.FromArgb(31, 31, 31)
        };

        _titleLabel = CreateTitleLabel();
        _webUiLamp = new ServiceLamp("WebUI");
        _mcpLamp = new ServiceLamp("MCP");
        _mcpoLamp = new ServiceLamp("MCPO");
        _chromeLamp = new ServiceLamp("Chrome");
        _leftCluster = new Panel
        {
            Dock = DockStyle.Left,
            Height = TitleBarHeight,
            BackColor = _titleBar.BackColor
        };
        PlaceLeftCluster();

        _statusLabel = new Label
        {
            Text = "正在初始化 WebView2…",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(220, 220, 220),
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0),
            AutoEllipsis = true,
            BackColor = _titleBar.BackColor
        };

        _refreshButton = CreateCaptionButton("刷新", 64);
        _refreshButton.Click += (_, _) => _ = RefreshConnectionAsync();
        _dockButton = CreateCaptionButton("展开分屏", 108);
        _dockButton.Click += (_, _) => _ = ToggleBrowserDockAsync();
        _tasksButton = CreateCaptionButton("任务目录", 88);
        _tasksButton.Click += (_, _) => OpenTasksDirectory();
        _startButton = CreateCaptionButton("启动服务", 88);
        _startButton.Click += (_, _) => _ = StartServicesAsync();
        _stopButton = CreateCaptionButton("停止服务", 88);
        _stopButton.Click += (_, _) => _ = StopServicesAsync();
        _logButton = CreateCaptionButton("查看运行日志", 120);
        _logButton.Click += (_, _) => ShowRunLog();
        _minimizeButton = CreateCaptionButton("—", 46);
        _minimizeButton.Click += (_, _) => WindowState = FormWindowState.Minimized;
        _maximizeButton = CreateCaptionButton("□", 46);
        _maximizeButton.Click += (_, _) => ToggleMaximize();
        _closeButton = CreateCaptionButton("×", 46);
        _closeButton.Click += (_, _) => HideToTray();
        _closeButton.MouseEnter += (_, _) => _closeButton.BackColor = Color.FromArgb(196, 43, 28);
        _closeButton.MouseLeave += (_, _) => _closeButton.BackColor = _titleBar.BackColor;

        _titleBar.Controls.Add(_statusLabel);
        _titleBar.Controls.Add(_leftCluster);
        _titleBar.Controls.Add(_refreshButton);
        _titleBar.Controls.Add(_dockButton);
        _titleBar.Controls.Add(_tasksButton);
        _titleBar.Controls.Add(_startButton);
        _titleBar.Controls.Add(_stopButton);
        _titleBar.Controls.Add(_logButton);
        _titleBar.Controls.Add(_minimizeButton);
        _titleBar.Controls.Add(_maximizeButton);
        _titleBar.Controls.Add(_closeButton);

        _webView = new Microsoft.Web.WebView2.WinForms.WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(18, 18, 18)
        };

        Controls.Add(_webView);
        Controls.Add(_titleBar);
        Resize += (_, _) => UpdateMaximizeGlyph();
        UpdateLamps(_latest);
        UpdateDockTooltip();

        _trayIcon = TrayIconFactory.Create();
        _trayMenu = BuildTrayMenu();
        _tray = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = "BrowseKit 桌面壳",
            Visible = true,
            ContextMenuStrip = _trayMenu
        };
        _tray.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ShowFromTray();
            }
        };
        _sidecar.LineReceived += OnSidecarLine;
        _sidecar.BusyChanged += OnSidecarBusy;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RegisterHotkey();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        SynchronizationContext context = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _health = new ServiceHealthMonitor(context);
        _health.Updated += OnHealthUpdated;
        _health.Start();
        _ = InitializeWebViewAsync();
        _ = AutoStartIfRequestedAsync();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exitRequested && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        if (_hotkeyRegistered && IsHandleCreated)
        {
            HotkeyNative.Unregister(Handle);
            _hotkeyRegistered = false;
        }

        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (_health != null)
        {
            _health.Updated -= OnHealthUpdated;
            _health.Dispose();
            _health = null;
        }

        _sidecar.LineReceived -= OnSidecarLine;
        _sidecar.BusyChanged -= OnSidecarBusy;
        _tray.Visible = false;
        _tray.Dispose();
        _trayMenu.Dispose();
        _trayIcon.Dispose();
        _toolTip.Dispose();
        base.OnFormClosed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey && m.WParam == (IntPtr)HotkeyNative.HotkeyId)
        {
            _ = ToggleBrowserDockAsync();
            return;
        }

        if (m.Msg == WmNcLButtonDblClk && m.WParam == (IntPtr)HtCaption)
        {
            ToggleMaximize();
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == WmNcHitTest)
        {
            base.WndProc(ref m);
            if (m.Result != (IntPtr)HtClient)
            {
                return;
            }

            Point client = PointToClient(Cursor.Position);
            if (WindowState != FormWindowState.Maximized)
            {
                int resize = HitTestResizeCore(client);
                if (resize != 0)
                {
                    m.Result = (IntPtr)resize;
                    return;
                }
            }

            if (client.Y >= 0 && client.Y < TitleBarHeight && HitTestLeaf() is not Button)
            {
                m.Result = (IntPtr)HtCaption;
            }

            return;
        }

        base.WndProc(ref m);
    }

    private async Task ToggleBrowserDockAsync()
    {
        if (Interlocked.CompareExchange(ref _dockGate, 1, 0) != 0)
        {
            return;
        }

        try
        {
            if (_docked)
            {
                await CollapseBrowserAsync();
            }
            else
            {
                await ExpandBrowserAsync();
            }
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "分屏操作失败：" + ex.Message;
        }
        finally
        {
            Interlocked.Exchange(ref _dockGate, 0);
            UpdateDockTooltip();
        }
    }

    private async Task ExpandBrowserAsync()
    {
        int port = ChromeLocator.DebugPort;
        long hwnd = await Task.Run(ChromeLocator.FindDedicatedWindow);
        if (hwnd == 0)
        {
            _statusLabel.Text = "未检测到专用 Chrome（" + port + "）";
            return;
        }

        string? moveError = await Task.Run(() => PrepareChromeOnCurrentDesktop(hwnd));
        _savedBounds = WindowState == FormWindowState.Maximized ? RestoreBounds : Bounds;
        try
        {
            WindowActivator.DockSideBySide(Handle, new IntPtr(hwnd), 0.42);
        }
        catch (Exception ex)
        {
            RestoreShellBounds();
            _statusLabel.Text = "分屏停靠失败：" + ex.Message;
            return;
        }

        _docked = true;
        _dockButton.Text = "收起浏览器";
        _statusLabel.Text = moveError == null
            ? "已展开分屏"
            : "已展开分屏，虚拟桌面移动未完成：" + moveError;
    }

    private async Task CollapseBrowserAsync()
    {
        int port = ChromeLocator.DebugPort;
        long hwnd = await Task.Run(ChromeLocator.FindDedicatedWindow);
        string message;
        if (hwnd == 0)
        {
            message = "未检测到专用 Chrome（" + port + "）";
        }
        else
        {
            message = await Task.Run(() => SendChromeAway(hwnd));
        }

        RestoreShellBounds();
        _docked = false;
        _dockButton.Text = "展开分屏";
        _statusLabel.Text = message;
    }

    private static string? PrepareChromeOnCurrentDesktop(long hwnd)
    {
        string? error = null;
        try
        {
            if (!VirtualDesktopHost.IsWindowOnCurrentDesktop(hwnd))
            {
                int current = VirtualDesktopHost.GetCurrentIndex();
                VirtualDesktopHost.MoveWindowToDesktop(hwnd, current);
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        WindowActivator.RestoreAndForeground(hwnd);
        return error;
    }

    private static string SendChromeAway(long hwnd)
    {
        try
        {
            VirtualDesktopHost.MoveWindowToDesktop(hwnd, 1);
            if (!VirtualDesktopHost.IsWindowOnCurrentDesktop(hwnd))
            {
                return "浏览器已送回第 2 桌面";
            }
        }
        catch (Exception ex)
        {
            return HideChrome(hwnd, "虚拟桌面搬移失败：" + ex.Message);
        }

        return HideChrome(hwnd, "窗口仍在当前桌面");
    }

    private static string HideChrome(long hwnd, string reason)
    {
        try
        {
            WindowActivator.HideFallback(new IntPtr(hwnd));
            return reason + "，已隐藏兜底";
        }
        catch (Exception ex)
        {
            return reason + "，隐藏兜底失败：" + ex.Message;
        }
    }

    private void RestoreShellBounds()
    {
        if (_savedBounds is not Rectangle bounds)
        {
            return;
        }

        if (WindowState != FormWindowState.Normal)
        {
            WindowState = FormWindowState.Normal;
        }

        Bounds = bounds;
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            string userDataFolder = ResolveWebViewUserDataFolder();
            Directory.CreateDirectory(userDataFolder);
            CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
            await _webView.EnsureCoreWebView2Async(environment);
            _webView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            _webView.CoreWebView2.NavigationCompleted += (_, _) =>
            {
                if (_showingBootstrap)
                {
                    _ = PushBootstrapStatusAsync(_latest);
                    _ = PushBootstrapHistoryAsync();
                }
            };
            _showingBootstrap = true;
            _webView.CoreWebView2.NavigateToString(BootstrapHtml);
            _statusLabel.Text = "引导页已就绪";
            if (_latest.WebUiOnline)
            {
                NavigateToWebUi(_latest, announce: true);
            }
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "WebView2 初始化失败：" + ex.Message;
        }
    }

    private async Task RefreshConnectionAsync()
    {
        try
        {
            ServiceHealthSnapshot snapshot = await ServiceHealthMonitor.ProbeAsync(CancellationToken.None);
            _latest = snapshot;
            UpdateLamps(snapshot);
            if (_webView.CoreWebView2 == null)
            {
                _statusLabel.Text = "WebView2 尚未就绪";
                return;
            }

            if (snapshot.WebUiOnline)
            {
                NavigateToWebUi(snapshot, announce: true);
            }
            else
            {
                _showingBootstrap = true;
                _webView.CoreWebView2.NavigateToString(BootstrapHtml);
                _statusLabel.Text = "WebUI 离线，显示引导页";
            }
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "刷新连接失败：" + ex.Message;
        }
    }

    private void OnHealthUpdated(object? sender, ServiceHealthSnapshot snapshot)
    {
        if (IsDisposed)
        {
            return;
        }

        _latest = snapshot;
        UpdateLamps(snapshot);
        if (_webView.CoreWebView2 == null)
        {
            return;
        }

        if (snapshot.WebUiOnline && !_autoNavigatedToWebUi)
        {
            NavigateToWebUi(snapshot, announce: true);
            return;
        }

        if (_showingBootstrap)
        {
            _ = PushBootstrapStatusAsync(snapshot);
        }
    }

    private void NavigateToWebUi(ServiceHealthSnapshot snapshot, bool announce)
    {
        if (_webView.CoreWebView2 == null)
        {
            return;
        }

        _autoNavigatedToWebUi = true;
        _showingBootstrap = false;
        _webView.CoreWebView2.Navigate("http://127.0.0.1:" + snapshot.WebUiPort + "/");
        if (announce)
        {
            _statusLabel.Text = "已连接 WebUI";
        }
    }

    private async Task PushBootstrapStatusAsync(ServiceHealthSnapshot snapshot)
    {
        if (_webView.CoreWebView2 == null || !_showingBootstrap)
        {
            return;
        }

        string script = string.Concat(
            "if (typeof setService==='function') {",
            "setService('webui',", JsBool(snapshot.WebUiOnline), ",", snapshot.WebUiPort.ToString(), ");",
            "setService('mcp',", JsBool(snapshot.McpOnline), ",", snapshot.McpPort.ToString(), ");",
            "setService('mcpo',", JsBool(snapshot.McpoOnline), ",", snapshot.McpoPort.ToString(), ");",
            "setService('chrome',", JsBool(snapshot.ChromeOnline), ",", snapshot.ChromePort.ToString(), ");",
            "}");
        try
        {
            await _webView.CoreWebView2.ExecuteScriptAsync(script);
        }
        catch (Exception)
        {
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string message;
        try
        {
            message = e.TryGetWebMessageAsString();
        }
        catch (ArgumentException)
        {
            return;
        }

        if (message == "refresh")
        {
            _ = RefreshConnectionAsync();
        }
        else if (message == "start")
        {
            _ = StartServicesAsync();
        }
        else if (message == "stop")
        {
            _ = StopServicesAsync();
        }
        else if (message == "logs")
        {
            ShowRunLog();
        }
    }

    private void OpenTasksDirectory()
    {
        string tasks = ResolveTasksDirectory();
        if (!Directory.Exists(tasks))
        {
            _statusLabel.Text = "任务目录不存在";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "\"" + tasks + "\"",
                UseShellExecute = true
            });
            _statusLabel.Text = "已打开任务目录";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "无法打开任务目录：" + ex.Message;
        }
    }

    private static string ResolveTasksDirectory()
    {
        string? configured = Environment.GetEnvironmentVariable("BROWSEKIT_WORKSPACE_DIR");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.Combine(Path.GetFullPath(configured.Trim()), "tasks");
        }

        return Path.Combine(FindRepoRoot(), "workspace", "tasks");
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            bool hasScripts = Directory.Exists(Path.Combine(directory.FullName, "scripts"));
            bool hasDesktop = Directory.Exists(Path.Combine(directory.FullName, "desktop"));
            if (hasScripts && hasDesktop)
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return AppContext.BaseDirectory;
    }

    private void RegisterHotkey()
    {
        if (_hotkeyRegistered || !IsHandleCreated)
        {
            return;
        }

        _hotkeyRegistered = HotkeyNative.TryRegisterToggleHotkey(Handle, out string binding, out int error);
        _hotkeyBinding = binding;
        _hotkeyError = error;
        UpdateDockTooltip();
        if (!_hotkeyRegistered)
        {
            _statusLabel.Text = "热键未注册（Win32 " + error + "）";
        }
    }

    private void UpdateDockTooltip()
    {
        string hotkey = _hotkeyRegistered
            ? _hotkeyBinding
            : "热键未注册（Win32 " + _hotkeyError + "）";
        string action = _docked ? "收起浏览器" : "展开分屏";
        _toolTip.SetToolTip(_dockButton, action + "（" + hotkey + "）");
    }

    private void UpdateLamps(ServiceHealthSnapshot snapshot)
    {
        SetLamp(_webUiLamp, "WebUI", snapshot.WebUiOnline, snapshot.WebUiPort);
        SetLamp(_mcpLamp, "MCP", snapshot.McpOnline, snapshot.McpPort);
        SetLamp(_mcpoLamp, "MCPO", snapshot.McpoOnline, snapshot.McpoPort);
        SetLamp(_chromeLamp, "Chrome", snapshot.ChromeOnline, snapshot.ChromePort);
    }

    private void SetLamp(ServiceLamp lamp, string name, bool online, int port)
    {
        lamp.Online = online;
        _toolTip.SetToolTip(lamp, name + " " + port + "：" + (online ? "在线" : "离线"));
    }

    private void HideToTray()
    {
        Hide();
        _statusLabel.Text = "已隐藏到系统托盘";
    }

    private void ShowFromTray()
    {
        Show();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
    }

    private void ExitShell()
    {
        _exitRequested = true;
        BeginInvoke(Close);
    }

    private Task StartServicesAsync()
    {
        _statusLabel.Text = "正在启动服务…";
        return _sidecar.StartAsync();
    }

    private async Task StopServicesAsync()
    {
        _statusLabel.Text = "正在停止服务…";
        bool stopped = await _sidecar.StopAsync();
        if (!stopped && !_sidecar.IsBusy)
        {
            _statusLabel.Text = "停止未完成，服务状态见运行日志";
        }
    }

    private async Task StopServicesAndExitAsync()
    {
        _statusLabel.Text = "正在停止服务并退出…";
        bool stopped = await _sidecar.StopAsync();
        if (!stopped)
        {
            _statusLabel.Text = "停止未完成，桌面壳保持运行";
            ShowFromTray();
            ShowRunLog();
            return;
        }

        ExitShell();
    }

    private async Task AutoStartIfRequestedAsync()
    {
        if (!AutoStartRequested())
        {
            return;
        }

        if (_sidecar.Mode != SidecarMode.Prod)
        {
            const string message = "开发模式只探活，不自动拉起服务";
            _statusLabel.Text = message;
            _sidecar.AppendNote(message);
            return;
        }

        ServiceHealthSnapshot snapshot = await ServiceHealthMonitor.ProbeAsync(CancellationToken.None);
        if (snapshot.WebUiOnline)
        {
            string message = "服务已在线，跳过自动拉起";
            _statusLabel.Text = message;
            _sidecar.AppendNote(message);
            return;
        }

        await StartServicesAsync();
    }

    private static bool AutoStartRequested()
    {
        foreach (string arg in Environment.GetCommandLineArgs())
        {
            if (string.Equals(arg, "--auto-start", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        string? flag = Environment.GetEnvironmentVariable("BROWSEKIT_AUTO_START");
        return flag is "1" or "true" or "yes";
    }

    private void ShowRunLog()
    {
        if (_logWindow == null || _logWindow.IsDisposed)
        {
            _logWindow = new LogWindow(_sidecar);
            _logWindow.Show(this);
            return;
        }

        if (!_logWindow.Visible)
        {
            _logWindow.Show(this);
        }

        _logWindow.Activate();
    }

    private void OnSidecarLine(object? sender, string line)
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(() => OnSidecarLine(sender, line));
            return;
        }

        _statusLabel.Text = line.Length > 120 ? line.Substring(0, 120) : line;
        _ = PushBootstrapLogAsync(line);
    }

    private void OnSidecarBusy(object? sender, EventArgs e)
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(() => OnSidecarBusy(sender, e));
            return;
        }

        bool busy = _sidecar.IsBusy;
        _startButton.Enabled = !busy;
        _stopButton.Enabled = !busy;
    }

    private async Task PushBootstrapLogAsync(string line)
    {
        if (!_showingBootstrap || _webView.CoreWebView2 == null)
        {
            return;
        }

        try
        {
            await _webView.CoreWebView2.ExecuteScriptAsync("appendLog(" + JsString(line) + ");");
        }
        catch (Exception)
        {
        }
    }

    private async Task PushBootstrapHistoryAsync()
    {
        if (!_showingBootstrap || _webView.CoreWebView2 == null)
        {
            return;
        }

        string[] lines = _sidecar.SnapshotLines();
        if (lines.Length == 0)
        {
            return;
        }

        var script = new StringBuilder("if (window.clearLog) clearLog();");
        foreach (string line in lines)
        {
            script.Append("appendLog(").Append(JsString(line)).Append(");");
        }

        try
        {
            await _webView.CoreWebView2.ExecuteScriptAsync(script.ToString());
        }
        catch (Exception)
        {
        }
    }

    private static string JsString(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\r':
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                default:
                    if (c < 32)
                    {
                        builder.Append("\\u").Append(((int)c).ToString("x4"));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    private ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("显示控制台", null, (_, _) => ShowFromTray());
        menu.Items.Add("启动服务", null, (_, _) => _ = StartServicesAsync());
        menu.Items.Add("停止服务", null, (_, _) => _ = StopServicesAsync());
        menu.Items.Add("查看运行日志", null, (_, _) =>
        {
            ShowFromTray();
            ShowRunLog();
        });
        menu.Items.Add("展开/收起浏览器", null, (_, _) => _ = ToggleBrowserDockAsync());
        menu.Items.Add("打开任务目录", null, (_, _) => OpenTasksDirectory());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("停止服务并退出", null, (_, _) => _ = StopServicesAndExitAsync());
        menu.Items.Add("退出桌面壳", null, (_, _) => ExitShell());
        return menu;
    }

    private void PlaceLeftCluster()
    {
        Control[] items = { _titleLabel, _webUiLamp, _mcpLamp, _mcpoLamp, _chromeLamp };
        int x = 8;
        foreach (Control item in items)
        {
            item.Location = new Point(x, 0);
            item.Height = TitleBarHeight;
            _leftCluster.Controls.Add(item);
            x += item.Width;
        }

        _leftCluster.Width = x + 4;
    }

    private Label CreateTitleLabel()
    {
        int width = TextRenderer.MeasureText("BrowseKit", Font).Width + 12;
        return new Label
        {
            Text = "BrowseKit",
            Width = width,
            Height = TitleBarHeight,
            ForeColor = Color.White,
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Color.FromArgb(31, 31, 31)
        };
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == FormWindowState.Maximized
            ? FormWindowState.Normal
            : FormWindowState.Maximized;
        UpdateMaximizeGlyph();
    }

    private void UpdateMaximizeGlyph()
    {
        _maximizeButton.Text = WindowState == FormWindowState.Maximized ? "❐" : "□";
    }

    private int HitTestResizeCore(Point client)
    {
        bool left = client.X <= ResizeGrip;
        bool right = client.X >= ClientSize.Width - ResizeGrip;
        bool top = client.Y <= ResizeGrip;
        bool bottom = client.Y >= ClientSize.Height - ResizeGrip;
        if (top && left) return HtTopLeft;
        if (top && right) return HtTopRight;
        if (bottom && left) return HtBottomLeft;
        if (bottom && right) return HtBottomRight;
        if (left) return HtLeft;
        if (right) return HtRight;
        if (top) return HtTop;
        if (bottom) return HtBottom;
        return 0;
    }

    private Control HitTestLeaf()
    {
        Point screen = Cursor.Position;
        Control current = this;
        while (true)
        {
            Control? child = current.GetChildAtPoint(current.PointToClient(screen), GetChildAtPointSkip.Invisible);
            if (child == null)
            {
                return current;
            }

            current = child;
        }
    }

    private Button CreateCaptionButton(string text, int width)
    {
        var button = new Button
        {
            Text = text,
            Width = width,
            Height = TitleBarHeight,
            Dock = DockStyle.Right,
            FlatStyle = FlatStyle.Flat,
            ForeColor = Color.White,
            BackColor = Color.FromArgb(31, 31, 31),
            TabStop = false,
            Margin = Padding.Empty
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(58, 58, 58);
        button.FlatAppearance.MouseDownBackColor = Color.FromArgb(72, 72, 72);
        return button;
    }

    private static string ResolveWebViewUserDataFolder()
    {
        string? configured = Environment.GetEnvironmentVariable("BROWSEKIT_WEBVIEW_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(configured.Trim());
        }

        string? prodData = SidecarManager.ProdWebViewDataDirectory;
        if (!string.IsNullOrWhiteSpace(prodData))
        {
            return prodData;
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "BrowseKit", "app-shell-webview");
    }

    private static string JsBool(bool value)
    {
        return value ? "true" : "false";
    }

    private const string BootstrapHtml = """
        <!DOCTYPE html>
        <html lang="zh-CN">
        <head>
          <meta charset="utf-8" />
          <title>BrowseKit</title>
          <style>
            html, body { margin: 0; min-height: 100%; background: #121212; color: #f2f2f2; }
            body { font-family: "Segoe UI", sans-serif; }
            main { width: min(640px, calc(100% - 48px)); margin: 32px auto; }
            h1 { margin: 0 0 8px; font-size: 28px; font-weight: 600; }
            p { margin: 0 0 16px; color: #bdbdbd; }
            ul { list-style: none; padding: 0; margin: 0 0 20px; }
            li { display: flex; justify-content: space-between; padding: 10px 0; border-bottom: 1px solid #2a2a2a; }
            .state.on { color: #34c759; }
            .state.off, .state.pending { color: #8a8a8a; }
            .actions { display: flex; gap: 8px; flex-wrap: wrap; margin-bottom: 16px; }
            button { background: #1f6feb; color: white; border: 0; border-radius: 6px; padding: 8px 14px; font: inherit; cursor: pointer; }
            #log { margin: 0; max-height: 220px; overflow: auto; background: #1b1b1b; color: #d0d0d0; padding: 12px; border-radius: 6px; white-space: pre-wrap; font-family: Consolas, monospace; font-size: 12px; }
          </style>
        </head>
        <body>
          <main>
            <h1>BrowseKit 桌面壳</h1>
            <p>引导页显示四项服务探测结果，并滚动最近的启动日志。WebUI 上线后会自动打开控制台。</p>
            <ul>
              <li id="webui"><span>WebUI <span class="port"></span></span><span class="state pending">检测中</span></li>
              <li id="mcp"><span>MCP <span class="port"></span></span><span class="state pending">检测中</span></li>
              <li id="mcpo"><span>MCPO <span class="port"></span></span><span class="state pending">检测中</span></li>
              <li id="chrome"><span>Chrome <span class="port"></span></span><span class="state pending">检测中</span></li>
            </ul>
            <div class="actions">
              <button id="start" type="button">启动服务</button>
              <button id="stop" type="button">停止服务</button>
              <button id="logs" type="button">查看运行日志</button>
              <button id="refresh" type="button">刷新连接</button>
            </div>
            <pre id="log"></pre>
          </main>
          <script>
            function setService(id, online, port) {
              const row = document.getElementById(id);
              if (!row) return;
              const portNode = row.querySelector('.port');
              const state = row.querySelector('.state');
              if (portNode) portNode.textContent = port;
              if (!state) return;
              state.textContent = online ? '在线' : '离线';
              state.className = 'state ' + (online ? 'on' : 'off');
            }
            function clearLog() {
              const el = document.getElementById('log');
              if (el) el.textContent = '';
            }
            function appendLog(line) {
              const el = document.getElementById('log');
              if (!el) return;
              el.textContent += line + '\n';
              el.scrollTop = el.scrollHeight;
            }
            function post(name) {
              if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage(name);
            }
            document.getElementById('refresh').addEventListener('click', function () { post('refresh'); });
            document.getElementById('start').addEventListener('click', function () { post('start'); });
            document.getElementById('stop').addEventListener('click', function () { post('stop'); });
            document.getElementById('logs').addEventListener('click', function () { post('logs'); });
          </script>
        </body>
        </html>
        """;

    private sealed class ServiceLamp : Control
    {
        private bool _online;

        public ServiceLamp(string serviceName)
        {
            ServiceName = serviceName;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Width = TextRenderer.MeasureText(serviceName, SystemFonts.MessageBoxFont).Width + 24;
            Cursor = Cursors.Default;
        }

        public string ServiceName { get; }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Online
        {
            get => _online;
            set
            {
                if (_online == value)
                {
                    return;
                }

                _online = value;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? Color.FromArgb(31, 31, 31));
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Color color = _online ? Color.FromArgb(52, 199, 89) : Color.FromArgb(138, 138, 138);
            int dot = 10;
            int y = (Height - dot) / 2;
            using var brush = new SolidBrush(color);
            e.Graphics.FillEllipse(brush, 0, y, dot, dot);
            TextRenderer.DrawText(
                e.Graphics,
                ServiceName,
                Font,
                new Rectangle(16, 0, Width - 16, Height),
                Color.White,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        }
    }
}
