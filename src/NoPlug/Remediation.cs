using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace NoPlug;

/// <summary>
/// 自动处置动作：弹出存储设备、关闭系统代理、禁用虚拟网卡。
/// 都尽量用“当前用户权限就能做”的办法；做不到时把失败原因原样带回去，不假装成功。
/// </summary>
public static class Remediation
{
    public static bool IsAdministrator
    {
        get
        {
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }

    // ==================================================================
    //  1) 弹出存储设备
    // ==================================================================

    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x01;
    private const uint FILE_SHARE_WRITE = 0x02;
    private const uint OPEN_EXISTING = 3;
    private const uint FSCTL_LOCK_VOLUME = 0x00090018;
    private const uint FSCTL_DISMOUNT_VOLUME = 0x00090020;
    private const uint IOCTL_STORAGE_MEDIA_REMOVAL = 0x002D4804;
    private const uint IOCTL_STORAGE_EJECT_MEDIA = 0x002D4808;
    private static readonly IntPtr InvalidHandle = new(-1);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr handle, uint ioControlCode,
        IntPtr inBuffer, uint inBufferSize, IntPtr outBuffer, uint outBufferSize,
        out uint bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>
    /// 弹出指定卷（例如 "E:\"）。做法与“安全删除硬件”一致：
    /// 锁卷 → 卸载卷 → 允许移除 → 发送弹出命令。成功后盘符会从资源管理器消失，需要重新插拔才会回来。
    /// </summary>
    public static (bool Ok, string Message) EjectVolume(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
            return (false, "没有拿到盘符，无法弹出。");

        var path = root.EndsWith('\\') ? root : root + "\\";
        var handle = CreateFileW(path, GENERIC_READ | GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle == InvalidHandle || handle == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            return (false, $"打开卷 {path} 失败（Win32 {err}：{Win32Message(err)}）。");
        }

        var notes = new List<string>();
        try
        {
            // 1) 锁卷：确保没有程序正在往里写；被占用是失败最常见的原因
            if (!DeviceIoControl(handle, FSCTL_LOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
            {
                var err = Marshal.GetLastWin32Error();
                if (err == 5) return (false, $"{path} 正被程序占用（拒绝访问），请关闭正在使用该盘的程序后再试。");
                if (err == 32) return (false, $"{path} 正被程序占用（文件正在使用），请关闭正在使用该盘的程序后再试。");
                notes.Add($"锁卷失败(Win32 {err})，继续尝试卸载");
            }

            // 2) 卸载卷
            if (!DeviceIoControl(handle, FSCTL_DISMOUNT_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
            {
                var err = Marshal.GetLastWin32Error();
                notes.Add($"卸载卷失败(Win32 {err})");
            }

            // 3) 允许移除介质
            var allow = Marshal.AllocHGlobal(1);
            try
            {
                Marshal.WriteByte(allow, 0); // PREVENT_MEDIA_REMOVAL = FALSE
                DeviceIoControl(handle, IOCTL_STORAGE_MEDIA_REMOVAL, allow, 1, IntPtr.Zero, 0, out _, IntPtr.Zero);
            }
            finally
            {
                Marshal.FreeHGlobal(allow);
            }

            // 4) 弹出
            if (!DeviceIoControl(handle, IOCTL_STORAGE_EJECT_MEDIA, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
            {
                var err = Marshal.GetLastWin32Error();
                if (err == 5)
                    return (false, $"{path} 弹出被拒绝（访问被占用），请关闭正在使用该盘的文件后再试。");
                return (false, $"{path} 弹出失败（Win32 {err}：{Win32Message(err)}）。" +
                               (notes.Count > 0 ? " " + string.Join("；", notes) : ""));
            }

            Log.Info($"已执行弹出：{path}");
            return (true, $"已弹出 {path}" + (notes.Count > 0 ? "（" + string.Join("；", notes) + "）" : ""));
        }
        catch (Exception ex)
        {
            return (false, "弹出时异常：" + ex.Message);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static string Win32Message(int code) => code switch
    {
        2 => "找不到设备",
        5 => "拒绝访问",
        19 => "设备写保护",
        21 => "设备未就绪",
        32 => "文件正在使用",
        1117 => "I/O 设备错误",
        1167 => "设备未连接",
        _ => new System.ComponentModel.Win32Exception(code).Message,
    };

    // ==================================================================
    //  2) 关闭 / 恢复系统代理
    // ==================================================================

    private const string InetKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private const int InternetOptionRefresh = 37;
    private const int InternetOptionSettingsChanged = 39;

    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

    private sealed class ProxyBackup
    {
        public int ProxyEnable { get; set; }
        public string ProxyServer { get; set; } = "";
        public string AutoConfigUrl { get; set; } = "";
        public int AutoDetect { get; set; }
        public string SavedAt { get; set; } = "";
    }

    public static string BackupPath => Path.Combine(AppPaths.DataDir, "proxy-backup.json");

    public static bool HasProxyBackup => File.Exists(BackupPath);

    /// <summary>是否还有代理处于开启状态（关完以后用来判断成功与否）。</summary>
    public static bool ProxyStillOn => ProxyState.Read().AnyProxyActive;

    /// <summary>
    /// 关闭系统代理：先把当前设置备份到 data\proxy-backup.json（只备份第一次），
    /// 再关掉 ProxyEnable / AutoConfigURL / 自动检测，并通知 WinINET 立即生效。
    /// </summary>
    public static (bool Ok, string Message) DisableProxy()
    {
        try
        {
            var state = ProxyState.Read();
            if (!state.AnyProxyActive)
                return (true, "当前没有开启的代理，无需关闭。");

            if (!HasProxyBackup)
            {
                var backup = new ProxyBackup
                {
                    ProxyEnable = state.WinInetEnabled ? 1 : 0,
                    ProxyServer = state.WinInetServer,
                    AutoConfigUrl = state.WinInetAutoConfigUrl,
                    AutoDetect = state.WinInetAutoDetect ? 1 : 0,
                    SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                };
                Directory.CreateDirectory(AppPaths.DataDir);
                File.WriteAllText(BackupPath,
                    JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true }),
                    new UTF8Encoding(false));
                Log.Info("已备份原代理设置：" + BackupPath);
            }

            using var key = Registry.CurrentUser.OpenSubKey(InetKey, writable: true);
            if (key == null) return (false, "无法打开当前用户的 Internet Settings 注册表键。");

            key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
            key.SetValue("AutoDetect", 0, RegistryValueKind.DWord);
            // 有 PAC 脚本时只关 ProxyEnable 不够，必须把脚本地址清掉
            if (key.GetValue("AutoConfigURL") != null)
            {
                key.DeleteValue("AutoConfigURL", throwOnMissingValue: false);
            }

            InternetSetOption(IntPtr.Zero, InternetOptionSettingsChanged, IntPtr.Zero, 0);
            InternetSetOption(IntPtr.Zero, InternetOptionRefresh, IntPtr.Zero, 0);

            var parts = new List<string> { "已关闭系统代理" };

            // WinHTTP 代理是机器级的，需要管理员 + netsh；普通权限下会失败，这里如实记录
            if (ProxyState.Read().WinHttpEnabled)
            {
                var (ok, output) = RunProcess("netsh", "winhttp reset proxy");
                parts.Add(ok ? "已重置 WinHTTP 代理" : "WinHTTP 代理需要管理员权限才能重置（" + Shorten(output) + "）");
            }

            Log.Info(string.Join("；", parts));
            return (true, string.Join("；", parts));
        }
        catch (Exception ex)
        {
            Log.Error("关闭代理失败：" + ex);
            return (false, "关闭代理失败：" + ex.Message);
        }
    }

    /// <summary>把上次备份的代理设置写回去（卸载程序不会自动恢复，需要时在界面里点一下）。</summary>
    public static (bool Ok, string Message) RestoreProxy()
    {
        try
        {
            if (!HasProxyBackup) return (false, "没有找到代理备份，无法恢复。");

            var backup = JsonSerializer.Deserialize<ProxyBackup>(File.ReadAllText(BackupPath));
            if (backup == null) return (false, "代理备份文件内容无效。");

            using var key = Registry.CurrentUser.OpenSubKey(InetKey, writable: true);
            if (key == null) return (false, "无法打开当前用户的 Internet Settings 注册表键。");

            key.SetValue("ProxyEnable", backup.ProxyEnable, RegistryValueKind.DWord);
            key.SetValue("AutoDetect", backup.AutoDetect, RegistryValueKind.DWord);

            if (!string.IsNullOrWhiteSpace(backup.ProxyServer))
                key.SetValue("ProxyServer", backup.ProxyServer, RegistryValueKind.String);

            if (!string.IsNullOrWhiteSpace(backup.AutoConfigUrl))
                key.SetValue("AutoConfigURL", backup.AutoConfigUrl, RegistryValueKind.String);
            else if (key.GetValue("AutoConfigURL") != null)
                key.DeleteValue("AutoConfigURL", throwOnMissingValue: false);

            InternetSetOption(IntPtr.Zero, InternetOptionSettingsChanged, IntPtr.Zero, 0);
            InternetSetOption(IntPtr.Zero, InternetOptionRefresh, IntPtr.Zero, 0);

            Log.Info("已恢复备份的代理设置。");
            return (true, "已恢复上次的代理设置（备份于 " + backup.SavedAt + "）。");
        }
        catch (Exception ex)
        {
            Log.Error("恢复代理失败：" + ex);
            return (false, "恢复代理失败：" + ex.Message);
        }
    }

    // ==================================================================
    //  3) 禁用虚拟网卡
    // ==================================================================

    /// <summary>禁用一块网卡（按“网络连接”里显示的名字）。需要管理员权限。</summary>
    public static (bool Ok, string Message) DisableVirtualNic(string connectionName)
    {
        if (string.IsNullOrWhiteSpace(connectionName))
            return (false, "没有拿到网卡名称。");

        // 只允许禁用“被判定为虚拟网卡”的网卡，避免误伤物理网卡（配置里改了关键字也不会伤到真网卡）
        var cfg = AppConfig.Current;
        if (!cfg.VirtualNicKeywords.Any(k => connectionName.Contains(k, StringComparison.OrdinalIgnoreCase)))
            return (false, $"“{connectionName}”不在虚拟网卡关键字里，出于安全考虑不自动禁用。");

        var (ok, output) = RunProcess("netsh",
            $"interface set interface name=\"{connectionName}\" admin=disable");

        if (ok)
        {
            Log.Info($"已禁用虚拟网卡：{connectionName}");
            return (true, $"已禁用虚拟网卡“{connectionName}”");
        }

        var hint = IsAdministrator ? "" : "（当前不是管理员，无法禁用网卡；可用管理员身份运行本程序）";
        Log.Warn($"禁用虚拟网卡失败：{connectionName}：{Shorten(output)}");
        return (false, $"禁用虚拟网卡“{connectionName}”失败：{Shorten(output)}{hint}");
    }

    // ==================================================================
    //  工具
    // ==================================================================

    private static (bool Ok, string Output) RunProcess(string file, string args, int timeoutMs = 15000)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = file,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (p == null) return (false, "无法启动进程");

            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(); } catch { }
                return (false, "命令超时");
            }

            var text = (stdout + " " + stderr).Trim();
            return (p.ExitCode == 0, text.Length == 0 ? $"退出码 {p.ExitCode}" : text);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static string Shorten(string text)
    {
        text = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= 120 ? text : text[..120] + "…";
    }
}
