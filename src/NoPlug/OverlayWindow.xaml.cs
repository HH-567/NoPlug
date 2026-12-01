using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using System.Windows.Threading;

namespace NoPlug;

/// <summary>单块屏幕上的全屏提示窗口。</summary>
public partial class OverlayWindow : Window
{
    private readonly DispatcherTimer _guard;
    private bool _allowClose;
    private IntPtr _hwnd;
    private bool _hasRect;
    private int _rectX, _rectY, _rectW, _rectH;

    public ViolationKind Kind { get; }

    public OverlayWindow(ViolationKind kind)
    {
        InitializeComponent();
        Kind = kind;
        WindowStartupLocation = WindowStartupLocation.Manual;

        _guard = new DispatcherTimer(DispatcherPriority.Send)
        {
            Interval = TimeSpan.FromMilliseconds(800),
        };
        _guard.Tick += (_, _) => EnforceTopmost();

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closing += OnClosing;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    /// <summary>
    /// 铺满一整块屏幕。
    /// 说明：WPF 的 Left/Top/Width/Height 是 DIP，Windows 的屏幕边界是物理像素。
    /// 在 125% / 150% 缩放下如果把物理像素直接塞给 WPF，内容会按 DPI 放大再被裁掉，
    /// 所以这里用 dpiScale（物理像素 / DIP）换算。
    /// </summary>
    public void PlaceOverScreen(int leftPx, int topPx, int widthPx, int heightPx, double dpiScale)
    {
        var scale = dpiScale > 0.1 ? dpiScale : 1.0;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = leftPx / scale;
        Top = topPx / scale;
        Width = Math.Max(1, widthPx / scale);
        Height = Math.Max(1, heightPx / scale);
        _rectX = leftPx;
        _rectY = topPx;
        _rectW = Math.Max(1, widthPx);
        _rectH = Math.Max(1, heightPx);
        _hasRect = true;
    }

    private void ApplyRect()
    {
        if (!_hasRect) return;
        try
        {
            if (_hwnd == IntPtr.Zero) _hwnd = new WindowInteropHelper(this).Handle;
            if (_hwnd == IntPtr.Zero) return;
            // 用物理像素再兜一次，保证边缘严丝合缝（不受 WPF 取整影响）
            SetWindowPos(_hwnd, IntPtr.Zero, _rectX, _rectY, _rectW, _rectH,
                SwpNoZOrder | SwpNoActivate | SwpShowWindow);
        }
        catch
        {
            // ignore
        }
    }

    /// <summary>
    /// 设置全屏图片。
    /// fillMode: Cover = 等比放大铺满（裁掉左右多余部分，默认，无黑边）；Contain = 完整显示（留边）；Stretch = 拉伸铺满（会变形）。
    /// </summary>
    public void SetImage(string? absolutePath, string? fillMode = "Cover")
    {
        var source = LoadImage(absolutePath, Kind);
        Picture.Source = source;

        Picture.Stretch = fillMode switch
        {
            "Contain" => Stretch.Uniform,
            "Stretch" => Stretch.Fill,
            _ => Stretch.UniformToFill,
        };

        // 背景用图片上下边缘的颜色做渐变：万一有 1px 缝隙或选了 Contain，也不会出现突兀的黑边
        Background = BuildEdgeBrush(source as BitmapSource) ?? System.Windows.Media.Brushes.Black;

        if (source != null)
        {
            TextPanel.Visibility = Visibility.Visible;
        }
    }

    /// <summary>取图片最上一行、最下一行的平均色，做一条竖直渐变当背景。</summary>
    private static System.Windows.Media.Brush? BuildEdgeBrush(BitmapSource? source)
    {
        try
        {
            if (source == null || source.PixelWidth == 0 || source.PixelHeight == 0) return null;

            var src = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

            var w = src.PixelWidth;
            var stride = w * 4;

            var top = new byte[stride];
            src.CopyPixels(new Int32Rect(0, 0, w, 1), top, stride, 0);

            var bottom = new byte[stride];
            src.CopyPixels(new Int32Rect(0, src.PixelHeight - 1, w, 1), bottom, stride, 0);

            static Color Average(byte[] row)
            {
                long b = 0, g = 0, r = 0;
                for (var i = 0; i + 3 < row.Length; i += 4)
                {
                    b += row[i];
                    g += row[i + 1];
                    r += row[i + 2];
                }
                var n = Math.Max(1, row.Length / 4);
                return Color.FromRgb((byte)(r / n), (byte)(g / n), (byte)(b / n));
            }

            var brush = new LinearGradientBrush(Average(top), Average(bottom), new Point(0, 0), new Point(0, 1));
            brush.Freeze();
            return brush;
        }
        catch
        {
            return null;
        }
    }

    public void SetReason(string reason, bool show)
    {
        ReasonText.Text = reason;
        TextPanel.Visibility = show && !string.IsNullOrWhiteSpace(reason) ? Visibility.Visible : Visibility.Collapsed;
        HintText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    public void CloseNow()
    {
        _allowClose = true;
        _guard.Stop();
        if (AppConfig.Current.BlockWindowsKeys)
        {
            try { SetKeyBlocking(false); } catch { }
        }
        try
        {
            Close();
        }
        catch
        {
            // ignore
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyRect();
        EnforceTopmost();
        Activate();
        Focus();
        _guard.Start();
        if (AppConfig.Current.BlockWindowsKeys)
        {
            try { SetKeyBlocking(true); } catch { }
        }
        try
        {
            GetWindowRect(_hwnd, out var r);
            Log.Info($"提示窗口就绪：rect=({r.Left},{r.Top})-({r.Right},{r.Bottom}) " +
                     $"size={r.Right - r.Left}x{r.Bottom - r.Top}px " +
                     $"dpi={VisualTreeHelper.GetDpi(this).PixelsPerDip:F3} " +
                     $"img={(Picture.Source is System.Windows.Media.Imaging.BitmapSource bs ? $"{bs.PixelWidth}x{bs.PixelHeight}" : "null")} " +
                     $"imgBox={Picture.ActualWidth:F1}x{Picture.ActualHeight:F1}dip");
        }
        catch
        {
            // ignore
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose && !ShuttingDown)
        {
            // 用户按 Alt+F4 / 任务栏关闭时，不真的关窗，只把它顶回最前
            e.Cancel = true;
            Log.Warn("拦截了一次关闭全屏提示的尝试。");
            EnforceTopmost();
            Activate();
        }
    }

    /// <summary>程序退出时置 true，避免关闭流程被“拦截关闭”挡住、日志里出现误导性的记录。</summary>
    public static bool ShuttingDown { get; set; }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        // 只屏蔽“关闭窗口”的常规快捷键；不屏蔽 Win 键，用户仍可以锁屏 / 打开任务管理器
        var alt = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Alt) != 0;
        var ctrl = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0;
        if (e.Key == System.Windows.Input.Key.Escape ||
            (alt && e.Key == System.Windows.Input.Key.F4) ||
            (ctrl && e.Key == System.Windows.Input.Key.W))
        {
            e.Handled = true;
        }
    }

    // ---------------- 可选的按键屏蔽（BlockWindowsKeys） ----------------

    private static readonly object HookGate = new();
    private static int _hookRefs;
    private static IntPtr _hookHandle;
    private static LowLevelKeyboardProc? _hookProc;

    /// <summary>全屏期间拦截 Win 键 / Alt+Tab（默认不启用，避免把机器锁死）。</summary>
    public static void SetKeyBlocking(bool enabled)
    {
        lock (HookGate)
        {
            if (enabled)
            {
                _hookRefs++;
                if (_hookHandle != IntPtr.Zero) return;
                _hookProc = HookCallback;
                _hookHandle = SetWindowsHookEx(WhKeyboardLl, _hookProc, GetModuleHandle(null), 0);
                if (_hookHandle == IntPtr.Zero)
                {
                    Log.Warn($"安装键盘钩子失败（错误码 {Marshal.GetLastWin32Error()}），按键屏蔽未生效。");
                }
                else
                {
                    Log.Info("已启用按键屏蔽（Win / Alt+Tab）。");
                }
                return;
            }

            _hookRefs = Math.Max(0, _hookRefs - 1);
            if (_hookRefs > 0) return;
            if (_hookHandle != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookHandle);
                _hookHandle = IntPtr.Zero;
                Log.Info("已解除按键屏蔽。");
            }
        }
    }

    private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var vk = Marshal.ReadInt32(lParam);
            // VK_LWIN / VK_RWIN / VK_TAB（Alt+Tab 由系统热键处理，屏蔽 Tab 本身即可）
            if (vk is 0x5B or 0x5C or 0x09)
            {
                return new IntPtr(1); // 吞掉
            }
        }
        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    private const int WhKeyboardLl = 13;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        try
        {
            // 不进 Alt+Tab、不在任务栏
            var exStyle = GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64();
            exStyle |= WsExToolWindow | WsExNoActivate;
            SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(exStyle));
        }
        catch
        {
            // ignore
        }
    }

    private void EnforceTopmost()
    {
        try
        {
            if (_hwnd == IntPtr.Zero) _hwnd = new WindowInteropHelper(this).Handle;
            if (_hwnd == IntPtr.Zero) return;

            if (!IsWindowVisible(_hwnd)) return;

            // 周期性把窗口顶到最前，避免被后来的置顶窗口盖住
            SetWindowPos(_hwnd, HwndTopmost, 0, 0, 0, 0,
                SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
        }
        catch
        {
            // ignore
        }
    }

    // ---------------- 图片加载 ----------------

    private static ImageSource? LoadImage(string? absolutePath, ViolationKind kind)
    {
        // 1) 先用同目录的外部图片（用户可以直接替换，不用重新编译）
        if (!string.IsNullOrWhiteSpace(absolutePath))
        {
            try
            {
                var path = AppPaths.Resolve(absolutePath!);
                if (File.Exists(path))
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                    bmp.UriSource = new Uri(path, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
                Log.Warn($"找不到提示图片：{path}，改用内嵌图片。");
            }
            catch (Exception ex)
            {
                Log.Warn($"加载提示图片失败（{ex.Message}），改用内嵌图片。");
            }
        }

        // 2) 回退到内嵌资源
        var resource = kind == ViolationKind.Storage ? "NoPlug.Assets.noinsert.png" : "NoPlug.Assets.notakeoff.png";
        try
        {
            var asm = typeof(OverlayWindow).Assembly;
            var stream = asm.GetManifestResourceStream(resource);
            if (stream == null) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = stream;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex)
        {
            Log.Warn("加载内嵌图片失败：" + ex.Message);
            return null;
        }
    }

    // ---------------- Win32 ----------------

    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080;
    private const long WsExNoActivate = 0x08000000;
    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
        int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);
}
