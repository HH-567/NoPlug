using System.Runtime.InteropServices;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace NoPlug;

/// <summary>
/// 全屏提示的调度器：把“当前生效的违规”按类型映射成每块屏幕上的一个窗口。
/// 同时负责“最少停留时间 / 最长停留时间 / 关掉后重新拉起”这些守护行为。
/// </summary>
public sealed class OverlayManager : IDisposable
{
    private readonly Dictionary<(ViolationKind Kind, string ScreenKey), OverlayWindow> _windows = new();
    private readonly Dictionary<ViolationKind, DateTime> _shownAt = new();
    private readonly DispatcherTimer _maxGuard;
    private readonly DispatcherTimer _recheck;
    private readonly DispatcherTimer _holdTimer;

    private IReadOnlyList<Violation> _latest = Array.Empty<Violation>();
    private readonly List<Violation> _testViolations = new();
    private bool _suspended;
    private DateTime _holdUntil = DateTime.MinValue;
    private readonly Dictionary<ViolationKind, string> _holdReasons = new();

    public event Action? Changed;

    public OverlayManager()
    {
        _maxGuard = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _maxGuard.Tick += (_, _) => EnforceMaxDuration();
        _maxGuard.Start();

        _recheck = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        _recheck.Tick += (_, _) => EnsureWindowsAlive();
        _recheck.Start();

        // 处置后的停留期一到，主动重排一次，把已经解除的提示收起来
        _holdTimer = new DispatcherTimer();
        _holdTimer.Tick += (_, _) =>
        {
            _holdTimer.Stop();
            Sync();
        };
    }

    public bool IsShowing => _windows.Count > 0;

    public int WindowCount => _windows.Count;

    public IReadOnlyList<Violation> Latest => _latest;

    /// <summary>由 MonitorService 调用（已切到 UI 线程）。</summary>
    public void Update(IReadOnlyList<Violation> violations)
    {
        _latest = violations;
        Sync();
    }

    /// <summary>强制把当前违规重新铺一遍（托盘菜单“重新提示”）。</summary>
    public void Reshow()
    {
        CloseAllWindows();
        _shownAt.Clear();
        Sync();
    }

    /// <summary>显示一条“仅测试”的提示（不进入真实违规清单，下一次真实变更时自动恢复）。</summary>
    public void ShowTest(ViolationKind kind, string detail)
    {
        _testViolations.RemoveAll(v => v.Kind == kind);
        _testViolations.Add(new Violation { Kind = kind, Id = "test", Detail = detail });
        Sync();
    }

    /// <summary>结束某个类型的测试提示，恢复到真实违规状态。</summary>
    public void ClearTest(ViolationKind kind)
    {
        if (_testViolations.RemoveAll(v => v.Kind == kind) > 0) Sync();
    }

    public void CloseAllWindows()
    {
        foreach (var w in _windows.Values.ToList())
        {
            try { w.CloseNow(); } catch { }
        }
        _windows.Clear();
    }

    /// <summary>
    /// 临时收起所有全屏窗口（例如要弹“退出密码框”）。
    /// 挂起期间即使 MonitorService 再次推送违规，也不会重新建窗；Resume 后按当前清单恢复。
    /// </summary>
    public void Suspend()
    {
        _suspended = true;
        CloseAllWindows();
    }

    /// <summary>按当前违规清单重新铺开（与 Suspend 配对使用）。</summary>
    public void Resume()
    {
        _suspended = false;
        Sync();
    }

    /// <summary>
    /// 自动处置完成后，让该类提示再停留一段时间（即使违规已经解除），
    /// 并把“已处置”的说明显示在提示上。
    /// </summary>
    public void HoldFor(ViolationKind kind, string reason, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) return;
        _holdUntil = DateTime.UtcNow + duration;
        _holdReasons[kind] = reason;
        Log.Info($"提示将在处置后继续停留 {duration.TotalSeconds:0} 秒：{kind}");
        Sync();

        _holdTimer.Stop();
        _holdTimer.Interval = duration + TimeSpan.FromMilliseconds(300);
        _holdTimer.Start();
    }

    private void Sync()
    {
        if (_suspended)
        {
            CloseAllWindows();
            return;
        }

        var cfg = AppConfig.Current;
        var now = DateTime.UtcNow;

        var wanted = _latest
            .Concat(_testViolations)
            .GroupBy(v => v.Kind)
            .ToDictionary(g => g.Key, g => g.ToList());

        // 需要显示的 kind 集合（含“最少停留期”和“自动处置后停留期”）
        var kindsToShow = new HashSet<ViolationKind>();
        foreach (var kind in Enum.GetValues<ViolationKind>())
        {
            if (wanted.ContainsKey(kind))
            {
                kindsToShow.Add(kind);
                if (!_shownAt.ContainsKey(kind)) _shownAt[kind] = now;
                continue;
            }

            if (!_shownAt.TryGetValue(kind, out var shownTime)) continue;

            var minStay = TimeSpan.FromSeconds(Math.Max(0, cfg.OverlayMinSeconds));
            var held = now < _holdUntil && _holdReasons.ContainsKey(kind);
            if (held || now - shownTime < minStay)
            {
                kindsToShow.Add(kind);
            }
            else
            {
                _shownAt.Remove(kind);
                _holdReasons.Remove(kind);
            }
        }

        var screens = GetScreens();
        var desired = new HashSet<(ViolationKind, string)>();

        foreach (var kind in kindsToShow)
        {
            string reason;
            if (wanted.TryGetValue(kind, out var items))
            {
                reason = _holdReasons.TryGetValue(kind, out var holdNote)
                    ? holdNote + "\n" + BuildReason(kind, items)
                    : BuildReason(kind, items);
            }
            else
            {
                reason = _holdReasons.TryGetValue(kind, out var hr) ? hr : "";
            }
            foreach (var screen in screens)
            {
                var id = (kind, screen.Key);
                desired.Add(id);

                if (_windows.TryGetValue(id, out var existing))
                {
                    existing.SetReason(reason, cfg.ShowReasonOnOverlay && reason.Length > 0);
                    continue;
                }

                var win = new OverlayWindow(kind);
                win.PlaceOverScreen(screen.Left, screen.Top, screen.Width, screen.Height, screen.Scale);
                win.SetImage(BuildImagePath(kind), AppConfig.Current.OverlayFillMode);
                win.SetReason(reason, cfg.ShowReasonOnOverlay && reason.Length > 0);
                win.Show();
                _windows[id] = win;
                Log.Info($"全屏提示已显示：{kind} @ {screen.Key} ({screen.BoundsText})");
            }
        }

        foreach (var key in _windows.Keys.ToList())
        {
            if (desired.Contains(key)) continue;
            try { _windows[key].CloseNow(); } catch { }
            _windows.Remove(key);
            Log.Info($"全屏提示已关闭：{key.Kind} @ {key.ScreenKey}");
        }

        if (desired.Count > 0 || _windows.Count > 0) Changed?.Invoke();
    }

    private void EnforceMaxDuration()
    {
        var max = AppConfig.Current.OverlayMaxSeconds;
        if (max <= 0 || _windows.Count == 0) return;

        foreach (var kind in _shownAt.Keys.ToList())
        {
            if (DateTime.UtcNow - _shownAt[kind] < TimeSpan.FromSeconds(max)) continue;
            foreach (var kv in _windows.Where(k => k.Key.Kind == kind).ToList())
            {
                try { kv.Value.CloseNow(); } catch { }
                _windows.Remove(kv.Key);
            }
            // 注意：不清 _shownAt，否则下个 tick 会把它当成新事件又弹出来
            _shownAt[kind] = DateTime.UtcNow;
        }
    }

    /// <summary>守护：窗口被外部关掉 / 隐藏时重新拉起。</summary>
    private void EnsureWindowsAlive()
    {
        if (_suspended) return;
        if (!AppConfig.Current.StayResident) return;
        if (_windows.Count == 0) return;

        foreach (var kv in _windows.ToList())
        {
            bool alive;
            try { alive = kv.Value.IsVisible; }
            catch { alive = false; }

            if (alive) continue;

            _windows.Remove(kv.Key);
            Log.Warn($"提示窗口意外消失，重新拉起：{kv.Key.Kind}");
            Sync();
            return;
        }
    }

    private static string BuildImagePath(ViolationKind kind) =>
        kind == ViolationKind.Storage ? AppConfig.Current.ImageInsert : AppConfig.Current.ImageProxy;

    private static string BuildReason(ViolationKind kind, List<Violation> items)
    {
        var head = kind switch
        {
            ViolationKind.Storage => "检测到存储设备接入",
            ViolationKind.Proxy => "检测到 HTTP 代理被更改",
            ViolationKind.VirtualNic => "检测到虚拟网卡启用",
            _ => "检测到违规行为",
        };
        var details = items.Select(i => i.Detail).Distinct().Take(3).ToList();
        return details.Count == 0 ? head : head + "\n" + string.Join("\n", details);
    }

    private sealed record ScreenInfo(string Key, int Left, int Top, int Width, int Height, double Scale)
    {
        public string BoundsText => $"({Left},{Top}) {Width}x{Height}px @{Scale:0.##}x";
    }

    /// <summary>
    /// 取所有显示器的物理像素矩形 + 该屏幕的 DPI 缩放。
    /// WinForms 的 Screen.Bounds 是物理像素；WPF 的窗口尺寸是 DIP，需要用 Scale 换算，否则 150% 下会被裁掉。
    /// </summary>
    private static List<ScreenInfo> GetScreens()
    {
        var list = new List<ScreenInfo>();
        try
        {
            foreach (var s in WF.Screen.AllScreens)
            {
                var b = s.Bounds;
                list.Add(new ScreenInfo(s.DeviceName, b.Left, b.Top, b.Width, b.Height, GetScaleForBounds(b)));
            }
        }
        catch (Exception ex)
        {
            Log.Warn("读取显示器信息失败，改用主屏：" + ex.Message);
        }

        if (list.Count > 0) return list;

        var w = (int)System.Windows.SystemParameters.PrimaryScreenWidth;
        var h = (int)System.Windows.SystemParameters.PrimaryScreenHeight;
        list.Add(new ScreenInfo("primary", 0, 0, w, h, 1.0));
        return list;
    }

    private static double GetScaleForBounds(System.Drawing.Rectangle bounds)
    {
        try
        {
            var point = new Win32Point { X = bounds.Left + 1, Y = bounds.Top + 1 };
            var hmon = MonitorFromPoint(point, MonitorDefaultToNearest);
            if (hmon != IntPtr.Zero &&
                GetDpiForMonitor(hmon, MdtEffectiveDpi, out var dpiX, out _) == 0 &&
                dpiX > 0)
            {
                return dpiX / 96.0;
            }
        }
        catch
        {
            // 老系统没有 Shcore，退回 1.0（100% 缩放下本来就正确）
        }
        return 1.0;
    }

    private const int MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Win32Point pt, int dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    public void Dispose()
    {
        _maxGuard.Stop();
        _recheck.Stop();
        _holdTimer.Stop();
        CloseAllWindows();
    }
}
