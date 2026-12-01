using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace NoPlug;

public partial class App : System.Windows.Application
{
    private const string MutexName = @"Global\NoPlug.Guard.SingleInstance";

    private Mutex? _mutex;
    private MonitorService? _monitor;
    private OverlayManager? _overlay;
    private TrayIcon? _tray;
    private TrayIconHeartbeat? _heartbeat;
    private GlobalHotkey? _hotkeyQuit;
    private GlobalHotkey? _hotkeyPanic;
    private MainWindow? _mainWindow;
    private bool _testStorage;
    private bool _testProxy;
    private bool _uiOnStart;
    private int _testHoldSeconds;

    private IReadOnlyList<Violation> _lastViolations = Array.Empty<Violation>();
    private readonly HashSet<string> _remediated = new();
    private readonly HashSet<string> _remediating = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // 单一实例：已有进程在跑就直接退出（不写日志，免得日志里出现两条“退出”）
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew)
        {
            Shutdown(0);
            return;
        }

        foreach (var arg in e.Args)
        {
            if (arg.Equals("--test-storage", StringComparison.OrdinalIgnoreCase)) _testStorage = true;
            if (arg.Equals("--test-proxy", StringComparison.OrdinalIgnoreCase)) _testProxy = true;
            if (arg.Equals("--ui", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--settings", StringComparison.OrdinalIgnoreCase)) _uiOnStart = true;
            if (arg.StartsWith("--test-hold=", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(arg["--test-hold=".Length..], out var sec)) _testHoldSeconds = Math.Clamp(sec, 1, 600);
            if (arg.Equals("--check", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--dump", StringComparison.OrdinalIgnoreCase))
            {
                RunDiagnosticsAndExit();
                return;
            }
        }

        var cfg = AppConfig.Load();
        Log.Info("========== 启动 ==========");
        Log.Info($"程序目录：{AppPaths.ExeDir}");
        Log.Info($"可执行文件：{StartupRegistrar.ExePath}");
        Log.Info($"配置文件：{AppConfig.DefaultPath}（{(cfg.LoadWarning ?? "已加载")}）");
        Log.Info($"提示图片：插入=\"{cfg.ImageInsert}\" 代理=\"{cfg.ImageProxy}\"");
        Log.Info($"监视项：存储={cfg.WatchStorage} 代理={cfg.WatchProxy} 虚拟网卡={cfg.WatchVirtualNic}");
        Log.Info($"自动处置：弹出盘={cfg.AutoEjectStorage} 关代理={cfg.AutoDisableProxy} 禁网卡={cfg.AutoDisableVirtualNic}");
        if (cfg.LoadWarning != null) Log.Warn(cfg.LoadWarning);

        // 首次运行：把默认配置落盘，方便用户直接改
        if (!File.Exists(AppConfig.DefaultPath))
        {
            cfg.Save();
            Log.Info("已生成默认配置文件 settings.json");
        }

        // 测试模式（--test-*）只演示图片，不叠加真实违规，免得两个全屏窗口互相遮挡
        if ((_testStorage || _testProxy) && cfg.IncludePreexistingViolations)
        {
            cfg.IncludePreexistingViolations = false;
            Log.Info("测试模式：暂时忽略启动时已存在的违规。");
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("未处理异常：" + args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log.Error("后台线程异常：" + args.ExceptionObject);
        };

        _overlay = new OverlayManager();
        _monitor = new MonitorService();
        _monitor.ViolationsChanged += OnViolationsChanged;

        _tray = new TrayIcon(_monitor, _overlay, quiet: _testStorage || _testProxy);
        _tray.RequestOpenWindow += () => Dispatcher.Invoke(ShowMainWindow);
        _tray.RequestTogglePause += () => Dispatcher.Invoke(TogglePause);
        _tray.RequestQuit += () => Dispatcher.Invoke(RequestQuit);
        _tray.RequestTestStorage += () => Dispatcher.Invoke(() => ShowTestOverlay(ViolationKind.Storage));
        _tray.RequestTestProxy += () => Dispatcher.Invoke(() => ShowTestOverlay(ViolationKind.Proxy));
        _tray.RequestReshow += () => Dispatcher.Invoke(() =>
        {
            _overlay?.Resume();
            Log.Info("托盘菜单：重新显示当前提示。");
        });
        _tray.RequestHotkeyHelp += () => Dispatcher.Invoke(ShowHotkeyHelp);

        _monitor.Start();

        RegisterHotkeys(cfg);

        if (_uiOnStart)
        {
            // 等启动流程走完再开界面，否则窗口可能只创建不绘制（--ui 自测时遇到过）
            Dispatcher.BeginInvoke(new Action(ShowMainWindow), DispatcherPriority.ApplicationIdle);
        }
        if (_testStorage) ShowTestOverlay(ViolationKind.Storage);
        if (_testProxy) ShowTestOverlay(ViolationKind.Proxy);

        _heartbeat = new TrayIconHeartbeat(_tray);
    }

    // ==================================================================
    //  主界面
    // ==================================================================

    internal void ShowMainWindow()
    {
        try
        {
            if (_mainWindow == null)
            {
                _mainWindow = new MainWindow(this, AppConfig.Current, _monitor!, _overlay!);
                _mainWindow.Closed += (_, _) => _mainWindow = null;
            }

            _mainWindow.UpdatePauseState(_monitor?.Paused == true);
            _mainWindow.UpdateViolations(_lastViolations);
            _mainWindow.RefreshRestoreButton();
            // 调设置时先把全屏提示收起来，否则界面被盖住看不见；关掉窗口会自动恢复
            _overlay?.Suspend();
            if (!_mainWindow.IsVisible) _mainWindow.Show();
            if (_mainWindow.WindowState == WindowState.Minimized) _mainWindow.WindowState = WindowState.Normal;
            _mainWindow.Activate();
            _mainWindow.Topmost = true;
            _mainWindow.Topmost = false;
            _mainWindow.Focus();
        }
        catch (Exception ex)
        {
            Log.Error("打开主界面失败：" + ex);
        }
    }

    /// <summary>界面里改了配置：尽量立刻生效，不用重启。</summary>
    // ==================================================================
    //  全局热键 / 退出
    // ==================================================================

    private void RegisterHotkeys(AppConfig cfg)
    {
        _hotkeyQuit?.Dispose();
        _hotkeyQuit = null;
        _hotkeyPanic?.Dispose();
        _hotkeyPanic = null;

        try
        {
            if (!string.IsNullOrWhiteSpace(cfg.HotkeyQuit))
            {
                _hotkeyQuit = new GlobalHotkey(() => Dispatcher.Invoke(RequestQuit), cfg.HotkeyQuit);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("注册退出热键失败：" + ex.Message);
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(cfg.HotkeyPanic))
            {
                _hotkeyPanic = new GlobalHotkey(() => Dispatcher.Invoke(PanicExit), cfg.HotkeyPanic);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("注册退出暗号失败：" + ex.Message);
        }
    }

    /// <summary>退出暗号：不需要密码，直接退出（用于被全屏挡住、又不想输密码的场合）。</summary>
    private void PanicExit()
    {
        Log.Warn($"收到退出暗号（{AppConfig.Current.HotkeyPanic}），直接退出程序。");
        OverlayWindow.ShuttingDown = true;
        try { StartupRegistrar.Set(false); } catch { }
        Shutdown(0);
    }

    internal void ShowHotkeyHelp()
    {
        var cfg = AppConfig.Current;
        var panic = string.IsNullOrWhiteSpace(cfg.HotkeyPanic) ? "（未设置）" : cfg.HotkeyPanic;
        var quit = string.IsNullOrWhiteSpace(cfg.HotkeyQuit) ? "（未设置）" : cfg.HotkeyQuit;
        System.Windows.MessageBox.Show(
            $"退出暗号：{panic}\n    按一下就直接退出程序，不需要密码（全屏挡住时也能用）。\n\n" +
            $"退出对话框：{quit}\n    按一下弹出密码框，需输入退出密码。\n\n" +
            "两个快捷键都可以在主界面「程序设置」里改；暗号留空表示关闭。",
            "快捷键说明", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    internal void ApplyConfigChanged()
    {
        try
        {
            RegisterHotkeys(AppConfig.Current);
            _monitor?.ApplyPollInterval();
            _monitor?.RequestTick();
            _overlay?.Resume();
            _tray?.UpdateStatus();
            Log.Info("配置已更新（界面）。");
        }
        catch (Exception ex)
        {
            Log.Warn("应用配置失败：" + ex.Message);
        }
    }

    /// <summary>开关直接影响“要不要检测”，立刻跑一轮让提示状态跟上。</summary>
    internal void MonitorConfigChanged()
    {
        try
        {
            _monitor?.RequestTick();
            _mainWindow?.RefreshRestoreButton();
        }
        catch (Exception ex)
        {
            Log.Warn("刷新监控失败：" + ex.Message);
        }
    }

    internal void TogglePauseFromUi() => TogglePause();

    private void TogglePause()
    {
        if (_monitor == null) return;
        _monitor.Paused = !_monitor.Paused;
        _overlay?.CloseAllWindows();
        _tray?.UpdateStatus();
        _mainWindow?.UpdatePauseState(_monitor.Paused);
        _mainWindow?.AddEvent(_monitor.Paused ? "监控已暂停" : "监控已恢复");
        _tray?.ShowBalloon(_monitor.Paused ? "监控已暂停" : "监控已恢复",
            _monitor.Paused ? "点托盘或主界面的“恢复”可重新开启。" : "继续检测存储设备与网络变化。",
            System.Windows.Forms.ToolTipIcon.Info, force: true);
    }

    internal void TestOverlayFromUi(ViolationKind kind) => ShowTestOverlay(kind);

    internal void OpenLogFromUi()
    {
        try
        {
            var path = Path.Combine(AppPaths.DataDir, "log.txt");
            Directory.CreateDirectory(AppPaths.DataDir);
            if (!File.Exists(path)) File.WriteAllText(path, "");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{path}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warn("打开日志失败：" + ex.Message);
        }
    }

    internal void RequestQuitFromUi() => RequestQuit();

    /// <summary>主界面被收起 / 关闭后，恢复全屏提示。</summary>
    internal void ResumeAfterWindowHidden()
    {
        try
        {
            _overlay?.Resume();
        }
        catch (Exception ex)
        {
            Log.Warn("恢复全屏提示失败：" + ex.Message);
        }
    }

    // ==================================================================
    //  违规事件 → 全屏 + 自动处置
    // ==================================================================

    private void OnViolationsChanged(IReadOnlyList<Violation> list)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                var removed = _lastViolations.Where(v => list.All(n => n.Key != v.Key)).ToList();
                var added = list.Where(v => _lastViolations.All(o => o.Key != v.Key)).ToList();
                _lastViolations = list;

                // 违规解除后，同一个 Key 再来一次要重新处置
                foreach (var r in removed)
                {
                    _remediated.Remove(r.Key);
                    _remediating.Remove(r.Key);
                }

                _overlay?.Update(list);
                _mainWindow?.UpdateViolations(list);
                foreach (var a in added) _mainWindow?.AddEvent(a.Detail);
                foreach (var r in removed) _mainWindow?.AddEvent("已解除：" + r.Detail);

                foreach (var v in added) MaybeRemediate(v);
            }
            catch (Exception ex)
            {
                Log.Error("处理违规事件失败：" + ex);
            }
        }), DispatcherPriority.Send);
    }

    /// <summary>按开关对“新出现的违规”执行处置动作（弹出盘 / 关代理 / 禁网卡）。</summary>
    private void MaybeRemediate(Violation v)
    {
        var cfg = AppConfig.Current;
        if (_monitor?.Paused == true) return;
        if (!_remediated.Add(v.Key)) return;
        if (!_remediating.Add(v.Key)) return;

        var action = v.Kind switch
        {
            ViolationKind.Storage when cfg.WatchStorage && cfg.AutoEjectStorage => "eject",
            ViolationKind.Proxy when cfg.WatchProxy && cfg.AutoDisableProxy => "proxy",
            ViolationKind.VirtualNic when cfg.WatchVirtualNic && cfg.AutoDisableVirtualNic => "nic",
            _ => null,
        };

        if (action == null)
        {
            _remediating.Remove(v.Key);
            return;
        }

        Log.Info($"开始自动处置（{action}）：{v.Detail}");
        _mainWindow?.AddEvent("自动处置中：" + v.Detail);

        Task.Run(() =>
        {
            (bool Ok, string Message) result;
            try
            {
                result = action switch
                {
                    "eject" => Remediation.EjectVolume(v.Target),
                    "proxy" => Remediation.DisableProxy(),
                    _ => Remediation.DisableVirtualNic(v.Target),
                };
            }
            catch (Exception ex)
            {
                result = (false, "处置异常：" + ex.Message);
            }

            Dispatcher.BeginInvoke(new Action(() =>
            {
                _remediating.Remove(v.Key);
                var prefix = result.Ok ? "已自动处置：" : "自动处置失败：";
                var text = prefix + result.Message;
                Log.Info(text);
                _mainWindow?.AddEvent(text);
                _tray?.ShowBalloon(result.Ok ? "已自动处置" : "自动处置失败", result.Message,
                    result.Ok ? System.Windows.Forms.ToolTipIcon.Info : System.Windows.Forms.ToolTipIcon.Warning, force: true);

                if (result.Ok)
                {
                    var hold = TimeSpan.FromSeconds(Math.Max(0, AppConfig.Current.RemediationHoldSeconds));
                    var note = v.Kind switch
                    {
                        ViolationKind.Storage => "已自动弹出该存储设备",
                        ViolationKind.Proxy => "已自动关闭系统代理",
                        _ => "已自动禁用该虚拟网卡",
                    };
                    _overlay?.HoldFor(v.Kind, note, hold);
                    _mainWindow?.RefreshRestoreButton();
                }

                // 处置后立刻复查：成功的话违规应当消失，全屏提示会在停留期后自动收起
                _monitor?.RequestTick();
            }), DispatcherPriority.Normal);
        });
    }

    // ==================================================================
    //  测试 / 退出 / 诊断
    // ==================================================================

    private void ShowTestOverlay(ViolationKind kind)
    {
        try
        {
            var detail = kind == ViolationKind.Storage
                ? "存储设备：E:\\ 卷标=测试U盘 总线=USB 型号=TEST（仅测试）"
                : "HTTP 代理被更改：系统 HTTP 代理 = 127.0.0.1:7897（仅测试）";
            _overlay?.ShowTest(kind, detail);

            var seconds = _testHoldSeconds > 0 ? _testHoldSeconds : 5;
            Log.Info($"已手动触发测试提示：{kind}（{seconds} 秒后自动关闭，可用 --test-hold=N 调整）");
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                // 只撤掉“测试”这条，真实违规仍然继续显示
                _overlay?.ClearTest(kind);
            };
            timer.Start();
        }
        catch (Exception ex)
        {
            Log.Error("测试提示失败：" + ex);
        }
    }

    private void RequestQuit()
    {
        var ow = _overlay;
        // 先把全屏窗口收起来，否则密码框会被置顶的全屏窗口盖住（用户会以为程序卡死）
        var wasShowing = ow?.IsShowing == true;
        try { ow?.Suspend(); } catch { }

        try
        {
            var win = new PasswordDialog(
                "退出监控",
                "退出后本机不再检测存储设备 / 代理 / 虚拟网卡。\n请输入退出密码（可点“暂停监控”临时关闭检测）：");
            var ok = win.ShowDialog() == true && win.PasswordValue == AppConfig.Current.QuitPassword;
            if (!ok)
            {
                _tray?.ShowBalloon("已取消", "密码不正确，继续在后台监控。", System.Windows.Forms.ToolTipIcon.Warning, force: true);
                Log.Warn("退出请求被拒绝（密码错误）。");
                if (wasShowing) ow?.Resume();
                return;
            }
        }
        catch (Exception ex)
        {
            Log.Error("退出确认框异常：" + ex);
            if (wasShowing) ow?.Resume();
            return;
        }

        Log.Info("用户通过托盘 / 主界面 / 热键退出监控。");
        OverlayWindow.ShuttingDown = true;
        StartupRegistrar.Set(false);
        Shutdown(0);
    }

    /// <summary>
    /// 诊断模式（--check）：把“现在这台机器被判定成什么样”写到 data\check.txt 并退出。
    /// 用于现场排查“为什么没提示 / 为什么提示了”，不需要插真设备。
    /// </summary>
    private void RunDiagnosticsAndExit()
    {
        var cfg = AppConfig.Load();
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("===== NoPlug 体检报告 =====");
        sb.AppendLine($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"程序：{StartupRegistrar.ExePath}");
        sb.AppendLine($"配置：{AppConfig.DefaultPath}");
        sb.AppendLine($"监视项：存储={cfg.WatchStorage} 代理={cfg.WatchProxy} 虚拟网卡={cfg.WatchVirtualNic} " +
                      $"存储范围={cfg.StorageScope} 已有违规也提示={cfg.IncludePreexistingViolations}");
        sb.AppendLine($"自动处置：弹出存储={cfg.AutoEjectStorage} 关闭代理={cfg.AutoDisableProxy} " +
                      $"禁用虚拟网卡={cfg.AutoDisableVirtualNic}（管理员={Remediation.IsAdministrator}）");
        sb.AppendLine();

        sb.AppendLine("---- 卷（体积 <-> 判定）----");
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType is not (DriveType.Removable or DriveType.Fixed)) continue;
                var info = DeviceTree.InspectVolume(d.RootDirectory.FullName, d.DriveType == DriveType.Removable);
                if (info == null)
                {
                    sb.AppendLine($"{d.Name} DriveType={d.DriveType} 读取失败（无介质 / 未格式化 / 权限不足）");
                    continue;
                }
                var interesting = cfg.StorageScope switch
                {
                    StorageScope.Removable => info.RemovableDriveType || info.IsUsb,
                    _ => info.IsUsb || info.RemovableDriveType,
                };
                sb.AppendLine($"{info.Describe()} DriveType={d.DriveType} 序列号={info.Serial:X8} " +
                              $"{(interesting ? "→ 会触发提示" : "→ 不提示")}");
            }
            catch (Exception ex)
            {
                sb.AppendLine($"{d.Name} 读取异常：{ex.Message}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("---- HTTP 代理 ----");
        var proxy = ProxyState.Read();
        sb.AppendLine(proxy.Describe());
        sb.AppendLine($"ProxyEnable={proxy.WinInetEnabled} Server={proxy.WinInetServer} " +
                      $"PAC={proxy.WinInetAutoConfigUrl} AutoDetect={proxy.WinInetAutoDetect} " +
                      $"WinHTTP={proxy.WinHttpServer}");
        sb.AppendLine($"代理备份：{(Remediation.HasProxyBackup ? Remediation.BackupPath : "无")}");

        sb.AppendLine();
        sb.AppendLine("---- 虚拟网卡（Up）----");
        foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
            var text = $"{nic.Name} {nic.Description}";
            var excluded = cfg.VirtualNicExclusions.Any(x => text.Contains(x, StringComparison.OrdinalIgnoreCase));
            var matched = cfg.VirtualNicKeywords.FirstOrDefault(k => text.Contains(k, StringComparison.OrdinalIgnoreCase));
            sb.AppendLine($"[{nic.OperationalStatus}] {text} → " +
                          (excluded ? "在放行名单里，不提示" :
                           matched != null ? $"命中关键字“{matched}”，会提示" : "不提示"));
        }

        var text2 = sb.ToString();
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            var path = Path.Combine(AppPaths.DataDir, "check.txt");
            File.WriteAllText(path, text2, System.Text.Encoding.UTF8);
            Log.Info($"体检报告已写入：{path}");
        }
        catch (Exception ex)
        {
            Log.Error("写体检报告失败：" + ex.Message);
        }

        try
        {
            System.Windows.MessageBox.Show(text2, "NoPlug 体检报告",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }
        catch
        {
            // 没有桌面会话就只写文件
        }

        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        OverlayWindow.ShuttingDown = true;
        try
        {
            if (_monitor != null) _monitor.ViolationsChanged -= OnViolationsChanged;
            _hotkeyQuit?.Dispose();
            _hotkeyPanic?.Dispose();
            _monitor?.Dispose();
            _tray?.Dispose();
            _overlay?.Dispose();
        }
        catch
        {
            // ignore
        }

        try
        {
            _mutex?.ReleaseMutex();
            _mutex?.Dispose();
        }
        catch { }

        Log.Info("========== 退出 ==========");
        base.OnExit(e);
    }

    /// <summary>一个空转的小心跳，确保托盘图标在 Explorer 重启后不会丢（NotifyIcon 会自动重加的兜底逻辑）。</summary>
    private sealed class TrayIconHeartbeat
    {
        private readonly DispatcherTimer _timer;
        private readonly TrayIcon _tray;

        public TrayIconHeartbeat(TrayIcon tray)
        {
            _tray = tray;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _timer.Tick += (_, _) => _tray.UpdateStatus();
            _timer.Start();
        }
    }
}
