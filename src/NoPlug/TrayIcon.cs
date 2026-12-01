using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Forms;
using WF = System.Windows.Forms;

namespace NoPlug;

/// <summary>托盘图标与菜单。</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly ToolStripMenuItem _autoStartItem;
    private readonly MonitorService _monitor;
    private readonly OverlayManager _overlay;
    private readonly bool _quiet;
    private DateTime _lastBalloon = DateTime.MinValue;

    public event Action? RequestOpenWindow;
    public event Action? RequestTogglePause;
    public event Action? RequestQuit;
    public event Action? RequestTestStorage;
    public event Action? RequestTestProxy;
    public event Action? RequestReshow;
    public event Action? RequestHotkeyHelp;

    public TrayIcon(MonitorService monitor, OverlayManager overlay, bool quiet = false)
    {
        _monitor = monitor;
        _overlay = overlay;
        _quiet = quiet;

        var menu = new ContextMenuStrip { ShowImageMargin = false };

        _statusItem = new ToolStripMenuItem("状态：正在监控") { Enabled = false };
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());

        var openWindow = new ToolStripMenuItem("打开主界面（设置）") { Font = new Font(menu.Font, System.Drawing.FontStyle.Bold) };
        openWindow.Click += (_, _) => RequestOpenWindow?.Invoke();
        menu.Items.Add(openWindow);

        menu.Items.Add(new ToolStripSeparator());

        _pauseItem = new ToolStripMenuItem("暂停监控") { CheckOnClick = false };
        _pauseItem.Click += (_, _) => RequestTogglePause?.Invoke();
        menu.Items.Add(_pauseItem);

        var testInsert = new ToolStripMenuItem("测试：显示“不给插入”");
        testInsert.Click += (_, _) => RequestTestStorage?.Invoke();
        menu.Items.Add(testInsert);

        var testProxy = new ToolStripMenuItem("测试：显示“不给起飞”");
        testProxy.Click += (_, _) => RequestTestProxy?.Invoke();
        menu.Items.Add(testProxy);

        var reshow = new ToolStripMenuItem("重新显示当前提示");
        reshow.Click += (_, _) => RequestReshow?.Invoke();
        menu.Items.Add(reshow);

        menu.Items.Add(new ToolStripSeparator());

        var openLog = new ToolStripMenuItem("查看日志");
        openLog.Click += (_, _) => OpenLog();
        menu.Items.Add(openLog);

        var openSettings = new ToolStripMenuItem("打开配置文件");
        openSettings.Click += (_, _) => OpenSettings();
        menu.Items.Add(openSettings);

        var hotkeyHelp = new ToolStripMenuItem("快捷键 / 退出暗号…");
        hotkeyHelp.Click += (_, _) => RequestHotkeyHelp?.Invoke();
        menu.Items.Add(hotkeyHelp);

        _autoStartItem = new ToolStripMenuItem("随 Windows 启动") { CheckOnClick = true };
        _autoStartItem.Checked = StartupRegistrar.IsEnabled();
        _autoStartItem.Click += (_, _) =>
        {
            var want = _autoStartItem.Checked;
            var ok = StartupRegistrar.Set(want);
            if (!ok)
            {
                _autoStartItem.Checked = !want;
                ShowBalloon("设置失败", "无法写入开机启动项（HKCU\\...\\Run）。", ToolTipIcon.Error);
                return;
            }
            AppConfig.Current.AutoStart = want;
            AppConfig.Current.Save();
            ShowBalloon("已更新", want ? "下次登录将自动启动监控。" : "已取消开机自动启动。", ToolTipIcon.Info);
        };
        menu.Items.Add(_autoStartItem);

        menu.Items.Add(new ToolStripSeparator());
        var quit = new ToolStripMenuItem("退出（需密码）…");
        quit.Click += (_, _) => RequestQuit?.Invoke();
        menu.Items.Add(quit);

        _icon = new NotifyIcon
        {
            Icon = BuildIcon(),
            Text = "阻止违规连接 · 后台监控中",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _icon.DoubleClick += (_, _) => RequestOpenWindow?.Invoke();

        _icon.BalloonTipClicked += (_, _) => { };
        _monitor.ViolationsChanged += OnViolationsChanged;
        UpdateStatus();
    }

    private void OnViolationsChanged(IReadOnlyList<Violation> list)
    {
        UpdateStatus();
        if (_quiet) return;
        if (list.Count == 0) return;
        if (DateTime.UtcNow - _lastBalloon < TimeSpan.FromSeconds(30)) return;
        _lastBalloon = DateTime.UtcNow;

        var kinds = string.Join("、", list.Select(v => v.Kind switch
        {
            ViolationKind.Storage => "存储设备",
            ViolationKind.Proxy => "HTTP 代理",
            ViolationKind.VirtualNic => "虚拟网卡",
            _ => "未知",
        }).Distinct());
        ShowBalloon("检测到违规连接", $"已触发：{kinds}", ToolTipIcon.Warning);
    }

    public void UpdateStatus()
    {
        var count = _monitor.Violations.Count;
        if (_monitor.Paused)
        {
            _statusItem.Text = "状态：已暂停（不检测）";
            _icon.Text = "阻止违规连接 · 已暂停";
            _pauseItem.Text = "恢复监控";
            return;
        }

        _pauseItem.Text = "暂停监控";
        if (count == 0)
        {
            _statusItem.Text = "状态：正在监控，无违规";
            _icon.Text = "阻止违规连接 · 监控中";
        }
        else
        {
            _statusItem.Text = $"状态：{count} 项违规正在提示";
            _icon.Text = "阻止违规连接 · 正在阻断";
        }
    }

    private void ShowStatusBalloon()
    {
        var list = _monitor.Violations;
        var body = list.Count == 0
            ? "没有检测到违规连接。\n\n监视中：存储设备插入 / HTTP 代理更改 / 虚拟网卡启动。"
            : string.Join("\n", list.Select(v => "• " + v.Detail).Take(6));
        ShowBalloon("阻止违规连接", body, list.Count == 0 ? ToolTipIcon.Info : ToolTipIcon.Warning, 8000);
    }

    public void ShowBalloon(string title, string text, ToolTipIcon icon, int timeoutMs = 5000, bool force = false)
    {
        if (_quiet && !force) return;
        try
        {
            _icon.BalloonTipTitle = title;
            _icon.BalloonTipText = text;
            _icon.BalloonTipIcon = icon;
            _icon.ShowBalloonTip(timeoutMs);
        }
        catch
        {
            // ignore
        }
    }

    private static void OpenLog()
    {
        try
        {
            var path = Path.Combine(AppPaths.DataDir, "log.txt");
            Directory.CreateDirectory(AppPaths.DataDir);
            if (!File.Exists(path)) File.WriteAllText(path, "");
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("打开日志失败：" + ex.Message);
        }
    }

    private static void OpenSettings()
    {
        try
        {
            if (!File.Exists(AppConfig.DefaultPath))
            {
                AppConfig.Current.Save();
            }
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{AppConfig.DefaultPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("打开配置失败：" + ex.Message);
        }
    }

    private static Icon BuildIcon()
    {
        // 1) 程序图标（内嵌）
        try
        {
            var asm = typeof(TrayIcon).Assembly;
            using var stream = asm.GetManifestResourceStream("NoPlug.Assets.app.ico");
            if (stream != null)
            {
                using var tmp = new Icon(stream, 32, 32);
                return (Icon)tmp.Clone();
            }
        }
        catch (Exception ex)
        {
            Log.Warn("加载内嵌图标失败：" + ex.Message);
        }

        // 2) 程序目录下的 icon.ico
        try
        {
            var custom = Path.Combine(AppPaths.ExeDir, "icon.ico");
            if (File.Exists(custom))
            {
                return new Icon(custom, 32, 32);
            }
        }
        catch
        {
            // ignore
        }

        // 3) 现场画一个：蓝色圆底 + 白色禁止符号
        try
        {
            using var bmp = new Bitmap(64, 64);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using var bg = new SolidBrush(Color.FromArgb(255, 22, 106, 234));
                g.FillEllipse(bg, 2, 2, 60, 60);
                using var pen = new Pen(Color.White, 7f);
                g.DrawEllipse(pen, 17, 17, 30, 30);
                g.DrawLine(pen, 20, 44, 44, 20);
            }

            var hIcon = bmp.GetHicon();
            try
            {
                using var tmp = Icon.FromHandle(hIcon);
                return (Icon)tmp.Clone();
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }
        catch
        {
            return SystemIcons.Shield;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);

    public void Dispose()
    {
        _monitor.ViolationsChanged -= OnViolationsChanged;
        try
        {
            _icon.Visible = false;
            _icon.Dispose();
        }
        catch
        {
            // ignore
        }
    }
}
