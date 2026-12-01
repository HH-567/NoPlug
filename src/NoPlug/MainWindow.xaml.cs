using System.IO;
using System.Text;
using System.Windows;
using MessageBox = System.Windows.MessageBox;

namespace NoPlug;

/// <summary>可视化主界面：所有开关即时生效并写回 settings.json。</summary>
public partial class MainWindow : Window
{
    private readonly App _app;
    private readonly AppConfig _cfg;
    private readonly MonitorService _monitor;
    private readonly OverlayManager _overlay;
    private readonly List<string> _events = new();
    private bool _loading;

    public MainWindow(App app, AppConfig cfg, MonitorService monitor, OverlayManager overlay)
    {
        InitializeComponent();
        _app = app;
        _cfg = cfg;
        _monitor = monitor;
        _overlay = overlay;

        LoadFromConfig();
        Closing += (_, e) =>
        {
            // 关窗口 = 收回托盘，不退出程序；同时把全屏提示恢复回来
            e.Cancel = true;
            Hide();
            _app.ResumeAfterWindowHidden();
        };
    }

    // ---------------- 载入 / 保存 ----------------

    private void LoadFromConfig()
    {
        _loading = true;
        try
        {
            AllowStorageSwitch.IsChecked = !_cfg.WatchStorage;
            AutoEjectSwitch.IsChecked = _cfg.AutoEjectStorage;
            AllowVpnSwitch.IsChecked = !_cfg.WatchVirtualNic;
            AutoDisableNicSwitch.IsChecked = _cfg.AutoDisableVirtualNic;
            AllowProxySwitch.IsChecked = !_cfg.WatchProxy;
            AutoDisableProxySwitch.IsChecked = _cfg.AutoDisableProxy;
            AutoStartSwitch.IsChecked = StartupRegistrar.IsEnabled();
            ShowReasonSwitch.IsChecked = _cfg.ShowReasonOnOverlay;
            MinStayBox.Text = _cfg.OverlayMinSeconds.ToString();
            HoldBox.Text = _cfg.RemediationHoldSeconds.ToString();
            SelectFillMode(_cfg.OverlayFillMode);
            QuitPasswordBox.Password = _cfg.QuitPassword;
            HotkeyPanicBox.Text = _cfg.HotkeyPanic;
            RestoreProxyButton.Visibility = Remediation.HasProxyBackup ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _loading = false;
        }
        RefreshHints();
    }

    private void Persist()
    {
        if (_loading) return;
        _cfg.Save();
        _app.ApplyConfigChanged();
        RefreshHints();
        AddEvent("设置已保存");
    }

    private void RefreshHints()
    {
        StorageHint.Text = _cfg.WatchStorage
            ? "未允许：插入后立即全屏阻断，直到拔出"
            : "已放行：插入存储设备不会被拦截";
        StorageHint.Foreground = _cfg.WatchStorage
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xB3, 0x26, 0x1E))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1B, 0x7A, 0x4B));

        VpnHint.Text = _cfg.WatchVirtualNic
            ? "未允许：虚拟网卡一启用就全屏阻断，直到断开"
            : "已放行：VPN / 虚拟机网卡不拦截";
        VpnHint.Foreground = _cfg.WatchVirtualNic
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xB3, 0x26, 0x1E))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1B, 0x7A, 0x4B));

        ProxyHint.Text = _cfg.WatchProxy
            ? "未允许：系统代理被启用或改掉就全屏阻断"
            : "已放行：系统代理怎么改都不拦截";
        ProxyHint.Foreground = _cfg.WatchProxy
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xB3, 0x26, 0x1E))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1B, 0x7A, 0x4B));

        DisableNicHint.Text = Remediation.IsAdministrator
            ? "需要管理员权限（当前已具备）：命中后直接禁用该网卡"
            : "需要管理员权限（当前不是管理员，开启后可能无法生效）";
    }

    // ---------------- 开关 ----------------

    private void AllowStorage_OnClick(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _cfg.WatchStorage = AllowStorageSwitch.IsChecked != true;
        Persist();
        _app.MonitorConfigChanged();
    }

    private void AutoEject_OnClick(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _cfg.AutoEjectStorage = AutoEjectSwitch.IsChecked == true;
        Persist();
    }

    private void AllowVpn_OnClick(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _cfg.WatchVirtualNic = AllowVpnSwitch.IsChecked != true;
        Persist();
        _app.MonitorConfigChanged();
    }

    private void AutoDisableNic_OnClick(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _cfg.AutoDisableVirtualNic = AutoDisableNicSwitch.IsChecked == true;
        Persist();
    }

    private void AllowProxy_OnClick(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _cfg.WatchProxy = AllowProxySwitch.IsChecked != true;
        Persist();
        _app.MonitorConfigChanged();
    }

    private void AutoDisableProxy_OnClick(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _cfg.AutoDisableProxy = AutoDisableProxySwitch.IsChecked == true;
        Persist();
    }

    private void AutoStart_OnClick(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var want = AutoStartSwitch.IsChecked == true;
        if (!StartupRegistrar.Set(want))
        {
            AutoStartSwitch.IsChecked = !want;
            MessageBox.Show(this, "写入开机启动项失败（HKCU\\...\\Run）。", "设置失败",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _cfg.AutoStart = want;
        Persist();
    }

    private void ShowReason_OnClick(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _cfg.ShowReasonOnOverlay = ShowReasonSwitch.IsChecked == true;
        Persist();
        _app.MonitorConfigChanged();
    }

    private void MinStay_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (!int.TryParse(MinStayBox.Text.Trim(), out var v) || v < 0 || v > 600)
        {
            MinStayBox.Text = _cfg.OverlayMinSeconds.ToString();
            return;
        }
        if (v == _cfg.OverlayMinSeconds) return;
        _cfg.OverlayMinSeconds = v;
        Persist();
    }

    private void Hold_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (!int.TryParse(HoldBox.Text.Trim(), out var v) || v < 0 || v > 60)
        {
            HoldBox.Text = _cfg.RemediationHoldSeconds.ToString();
            return;
        }
        if (v == _cfg.RemediationHoldSeconds) return;
        _cfg.RemediationHoldSeconds = v;
        Persist();
    }

    private void SelectFillMode(string mode)
    {
        var index = 0;
        for (var i = 0; i < FillModeBox.Items.Count; i++)
        {
            if (FillModeBox.Items[i] is System.Windows.Controls.ComboBoxItem item &&
                string.Equals(item.Tag as string, mode, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }
        FillModeBox.SelectedIndex = index;
    }

    private void FillMode_OnChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (FillModeBox.SelectedItem is not System.Windows.Controls.ComboBoxItem item) return;
        var mode = item.Tag as string ?? "Cover";
        if (mode == _cfg.OverlayFillMode) return;
        _cfg.OverlayFillMode = mode;
        Persist();
        AddEvent($"全屏铺满方式：{item.Content}");
    }

    private void QuitPassword_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var pwd = QuitPasswordBox.Password;
        if (string.IsNullOrWhiteSpace(pwd))
        {
            QuitPasswordBox.Password = _cfg.QuitPassword;
            return;
        }
        if (pwd == _cfg.QuitPassword) return;
        _cfg.QuitPassword = pwd;
        Persist();
    }

    private void HotkeyPanic_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var text = HotkeyPanicBox.Text.Trim();
        if (text.Length == 0)
        {
            // 留空 = 关闭退出暗号
            if (_cfg.HotkeyPanic.Length == 0) return;
            _cfg.HotkeyPanic = "";
            Persist();
            return;
        }

        if (!GlobalHotkey.TryParse(text, out _, out _))
        {
            MessageBox.Show(this,
                $"“{text}”不是有效的组合键。\n\n写法示例：Alt+K、Ctrl+Alt+K、Ctrl+Shift+F12。\n至少需要一个修饰键（Ctrl / Alt / Shift / Win）加一个字母或 F1~F24。",
                "格式不对", MessageBoxButton.OK, MessageBoxImage.Warning);
            HotkeyPanicBox.Text = _cfg.HotkeyPanic;
            return;
        }

        if (text == _cfg.HotkeyPanic) return;
        _cfg.HotkeyPanic = text;
        Persist();
        AddEvent($"退出暗号已改为 {text}");
    }

    // ---------------- 动作 ----------------

    private void Pause_OnClick(object sender, RoutedEventArgs e) => _app.TogglePauseFromUi();

    private void TestStorage_OnClick(object sender, RoutedEventArgs e) => _app.TestOverlayFromUi(ViolationKind.Storage);

    private void TestProxy_OnClick(object sender, RoutedEventArgs e) => _app.TestOverlayFromUi(ViolationKind.Proxy);

    private void OpenLog_OnClick(object sender, RoutedEventArgs e) => _app.OpenLogFromUi();

    private void Quit_OnClick(object sender, RoutedEventArgs e) => _app.RequestQuitFromUi();

    private void RestoreProxy_OnClick(object sender, RoutedEventArgs e)
    {
        var (ok, message) = Remediation.RestoreProxy();
        AddEvent(message);
        MessageBox.Show(this, message, ok ? "已恢复" : "恢复失败",
            MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        RestoreProxyButton.Visibility = Remediation.HasProxyBackup ? Visibility.Visible : Visibility.Collapsed;
        _app.MonitorConfigChanged();
    }

    // ---------------- 外部刷新 ----------------

    public void UpdatePauseState(bool paused)
    {
        PauseButton.Content = paused ? "恢复" : "暂停";
        StatusText.Text = paused ? "已暂停" : "监控中";
        StatusDot.Fill = paused
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xC1, 0x07))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x8C, 0xF0, 0xA6));
    }

    public void UpdateViolations(IReadOnlyList<Violation> list)
    {
        if (list.Count == 0)
        {
            ViolationsText.Text = "当前无违规";
            ViolationsText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x7A, 0x86, 0x9A));
            return;
        }

        ViolationsText.Text = $"当前 {list.Count} 项违规";
        ViolationsText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xB3, 0x26, 0x1E));
        foreach (var v in list)
        {
            AddEvent(v.Detail);
        }
    }

    public void AddEvent(string text)
    {
        var line = $"{DateTime.Now:HH:mm:ss}  {text}";
        if (_events.Count > 0 && _events[^1].EndsWith(text, StringComparison.Ordinal)) return; // 去重
        _events.Add(line);
        if (_events.Count > 60) _events.RemoveRange(0, _events.Count - 60);

        var sb = new StringBuilder();
        foreach (var e in _events.TakeLast(12)) sb.AppendLine(e);
        EventText.Text = sb.ToString().TrimEnd();
    }

    public void RefreshRestoreButton() =>
        RestoreProxyButton.Visibility = Remediation.HasProxyBackup ? Visibility.Visible : Visibility.Collapsed;
}
