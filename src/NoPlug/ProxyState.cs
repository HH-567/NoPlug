using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace NoPlug;

/// <summary>
/// HTTP 代理状态快照。同时读两个来源：
///   1. WinINET（“设置 → 网络和 Internet → 代理”，HKCU\...\Internet Settings，浏览器与大多数程序都用它）
///   2. WinHTTP（netsh winhttp，系统服务用；落在 HKLM\...\Internet Settings\Connections 的二进制值里）
/// 任一层“被设置 / 被更改”都算违规。
/// </summary>
public sealed class ProxyState
{
    public bool WinInetEnabled { get; init; }
    public string WinInetServer { get; init; } = "";
    public string WinInetAutoConfigUrl { get; init; } = "";
    public bool WinInetAutoDetect { get; init; }

    public bool WinHttpEnabled { get; init; }
    public string WinHttpServer { get; init; } = "";

    /// <summary>是否有任何一层代理处于开启状态。</summary>
    public bool AnyProxyActive => WinInetEnabled || WinHttpEnabled || WinInetAutoConfigUrl.Length > 0;

    public string Signature
    {
        get
        {
            var raw = string.Join("|",
                WinInetEnabled ? "1" : "0",
                WinInetServer.ToLowerInvariant(),
                WinInetAutoConfigUrl.ToLowerInvariant(),
                WinInetAutoDetect ? "1" : "0",
                WinHttpEnabled ? "1" : "0",
                WinHttpServer.ToLowerInvariant());
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
            return Convert.ToHexString(hash, 0, 6);
        }
    }

    public bool SameAs(ProxyState other) => Signature == other.Signature;

    public string Describe()
    {
        var parts = new List<string>();
        if (WinInetEnabled)
            parts.Add($"系统 HTTP 代理 = {(WinInetServer.Length > 0 ? WinInetServer : "(已启用)")}");
        if (WinInetAutoConfigUrl.Length > 0) parts.Add($"PAC 脚本 = {WinInetAutoConfigUrl}");
        if (WinInetAutoDetect) parts.Add("自动检测 = 开");
        if (WinHttpEnabled)
            parts.Add($"WinHTTP 代理 = {(WinHttpServer.Length > 0 ? WinHttpServer : "(已启用)")}");
        return parts.Count == 0 ? "未设置代理" : string.Join("；", parts);
    }

    public static ProxyState Read()
    {
        var enabled = false;
        var server = "";
        var autoConfig = "";
        var autoDetect = false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (key != null)
            {
                // ProxyEnable 可能是 int，也可能是被某些工具写坏的字符串，两种都认。
                var v = key.GetValue("ProxyEnable");
                enabled = v switch
                {
                    int i => i != 0,
                    long l => l != 0,
                    string s => s is "1" or "true",
                    _ => false,
                };
                server = key.GetValue("ProxyServer") as string ?? "";
                autoConfig = key.GetValue("AutoConfigURL") as string ?? "";
                var ad = key.GetValue("AutoDetect");
                autoDetect = ad switch
                {
                    int i => i != 0,
                    string s => s is "1" or "true",
                    _ => false,
                };
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"读取 WinINET 代理失败：{ex.Message}");
        }

        var whEnabled = false;
        var whServer = "";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings\Connections");
            var raw = key?.GetValue("DefaultConnectionSettings") as byte[];
            if (raw != null && raw.Length >= 16)
            {
                // 结构：4 字节版本 + 4 字节计数器 + 4 字节标志(小端) + 4 字节代理长度 + 代理串 + 4 字节旁路长度 + 旁路串
                var flags = BitConverter.ToInt32(raw, 8);
                var offset = 12;
                var proxyLen = BitConverter.ToInt32(raw, offset);
                offset += 4;
                if (proxyLen > 0 && offset + proxyLen <= raw.Length)
                {
                    whServer = Encoding.UTF8.GetString(raw, offset, proxyLen).Trim('\0', ' ');
                }
                // 0x02 = 已配置代理服务器（CONNECTION_PROXY_SERVER）
                if ((flags & 0x02) != 0 && whServer.Length > 0)
                {
                    whEnabled = true;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"读取 WinHTTP 代理失败：{ex.Message}");
        }

        return new ProxyState
        {
            WinInetEnabled = enabled,
            WinInetServer = server,
            WinInetAutoConfigUrl = autoConfig,
            WinInetAutoDetect = autoDetect,
            WinHttpEnabled = whEnabled,
            WinHttpServer = whServer,
        };
    }
}
