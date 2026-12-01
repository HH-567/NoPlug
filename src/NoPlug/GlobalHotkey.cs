using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace NoPlug;

/// <summary>
/// 全局热键兜底：即使全屏提示盖住了托盘、任务栏，也能用 Ctrl+Alt+Shift+Q 调出退出框。
/// （可用 settings.json 里的 HotkeyQuit 改成别的组合，格式："Ctrl+Alt+Shift+Q"）
/// </summary>
public sealed class GlobalHotkey : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int HotkeyId = 0x4E50; // "NP"
    private readonly IntPtr _hwnd;
    private readonly HwndSource _source;
    private readonly Action _callback;
    private bool _registered;

    public GlobalHotkey(Action callback, string spec)
    {
        _callback = callback;
        var parameters = new HwndSourceParameters("NoPlugHotkeyWindow")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
        _hwnd = _source.Handle;

        if (!TryParse(spec, out var modifiers, out var vk))
        {
            Log.Warn($"热键格式无法识别：{spec}，已跳过。示例：Ctrl+Alt+Shift+Q");
            return;
        }

        _registered = RegisterHotKey(_hwnd, HotkeyId, modifiers, vk);
        if (_registered) Log.Info($"已注册全局热键：{spec}");
        else Log.Warn($"注册全局热键失败（错误码 {Marshal.GetLastWin32Error()}）：{spec}，可能已被其它程序占用。");
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            try { _callback(); } catch (Exception ex) { Log.Error("热键回调失败：" + ex); }
        }
        return IntPtr.Zero;
    }

    public static bool TryParse(string spec, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        if (string.IsNullOrWhiteSpace(spec)) return false;

        foreach (var raw in spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToUpperInvariant())
            {
                case "CTRL": case "CONTROL": modifiers |= 0x0002; break;
                case "ALT": modifiers |= 0x0001; break;
                case "SHIFT": modifiers |= 0x0004; break;
                case "WIN": modifiers |= 0x0008; break;
                default:
                    if (raw.Length == 1 && char.IsLetter(raw[0]))
                    {
                        vk = (uint)char.ToUpperInvariant(raw[0]);
                    }
                    else if (raw.StartsWith('F') && int.TryParse(raw[1..], out var fn) && fn is >= 1 and <= 24)
                    {
                        vk = (uint)(0x70 + fn - 1);
                    }
                    else
                    {
                        return false;
                    }
                    break;
            }
        }

        return modifiers != 0 && vk != 0;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public void Dispose()
    {
        try
        {
            if (_registered) UnregisterHotKey(_hwnd, HotkeyId);
            _source.RemoveHook(WndProc);
            _source.Dispose();
        }
        catch
        {
            // ignore
        }
    }
}
