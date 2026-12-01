using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NoPlug;

/// <summary>违规类型。</summary>
public enum ViolationKind
{
    /// <summary>插入了存储设备（U 盘 / 移动硬盘 / USB 固态）。</summary>
    Storage,
    /// <summary>HTTP 代理被启用 / 被更改。</summary>
    Proxy,
    /// <summary>虚拟网卡启动。</summary>
    VirtualNic,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StorageScope
{
    /// <summary>只看可移动磁盘（U 盘、读卡器、多数移动机械盘）。</summary>
    Removable,
    /// <summary>可移动磁盘 + 所有 USB 总线上的磁盘（含 USB 固态硬盘、移动硬盘盒、NVMe 硬盘盒）。</summary>
    RemovableAndUsb,
}

/// <summary>一条正在生效的违规记录，决定全屏提示是否显示、显示哪张图。</summary>
public sealed class Violation
{
    public ViolationKind Kind { get; init; }
    public string Id { get; init; } = "";
    public string Detail { get; init; } = "";

    /// <summary>处置目标：存储设备=卷根（E:\），虚拟网卡=连接名（netsh 用），代理=空。</summary>
    public string Target { get; init; } = "";

    public string Key => $"{Kind}:{Id}";

    public string ImagePath => Kind == ViolationKind.Storage
        ? AppConfig.Current.ImageInsert
        : AppConfig.Current.ImageProxy;

    public override string ToString() => Detail;
}

public sealed class AppConfig
{
    // ---------- 图片 ----------
    /// <summary>检测到存储设备时全屏显示的图片。相对路径按程序目录解析；文件不存在时自动改用内嵌图片。</summary>
    public string ImageInsert { get; set; } = "不给插入.png";

    /// <summary>检测到代理更改 / 虚拟网卡启动时全屏显示的图片。相对路径按程序目录解析；文件不存在时自动改用内嵌图片。</summary>
    public string ImageProxy { get; set; } = "不给起飞.png";

    // ---------- 存储设备 ----------
    /// <summary>false = 关闭“插入存储设备”检测。</summary>
    public bool WatchStorage { get; set; } = true;

    /// <summary>Removable = 只认可移动磁盘；RemovableAndUsb = 再加上 USB 总线上的磁盘（USB 固态 / 移动硬盘）。</summary>
    public StorageScope StorageScope { get; set; } = StorageScope.RemovableAndUsb;

    /// <summary>不触发提示的卷标（精确匹配，忽略大小写），例如 "恢复"。</summary>
    public List<string> IgnoredVolumeLabels { get; set; } = new();

    /// <summary>不触发提示的盘符，例如 ["D","E"]。</summary>
    public List<string> IgnoredDriveLetters { get; set; } = new();

    // ---------- 网络 ----------
    /// <summary>false = 关闭“HTTP 代理更改”检测。</summary>
    public bool WatchProxy { get; set; } = true;

    /// <summary>false = 关闭“虚拟网卡启动”检测。</summary>
    public bool WatchVirtualNic { get; set; } = true;

    /// <summary>
    /// 启动时已经插着的存储设备 / 已经开着的虚拟网卡 / 已经设置的代理，是否也算违规并一直提示到解除。
    /// 默认 true：只要“处于违规状态”就提示；设为 false 则只对启动之后新发生的动作提示。
    /// </summary>
    public bool IncludePreexistingViolations { get; set; } = true;

    /// <summary>虚拟网卡关键字（对 网卡名称 + 硬件描述 做包含匹配，忽略大小写）。</summary>
    public List<string> VirtualNicKeywords { get; set; } = new()
    {
        "VMware", "VirtualBox", "Hyper-V", "vEthernet", "WSL", "Docker",
        "TAP-", "OpenVPN", "WireGuard", "Tailscale", "ZeroTier", "NordLynx",
        "Radmin VPN", "SoftEther", "Hamachi", "ProtonVPN", "Psiphon",
        "Clash", "Surge", "V2Ray", "Xray", "Shadowsocks", "sing-box", "Mihomo",
        "Sangfor", "EasyConnect", "AnyConnect", "OpenConnect", "GlobalProtect",
        "Citrix", "Fortinet", "SonicWall", "Pulse Secure", "Juniper",
        "TUN", "VPN",
    };

    /// <summary>放行名单：网卡名称或描述包含这些词就当普通网卡（例如本机必须保留的虚拟交换机）。</summary>
    public List<string> VirtualNicExclusions { get; set; } = new()
    {
        // 回环 / Teredo / ISATAP 都是系统伪接口，不是用户启动的虚拟网卡
        "Loopback Pseudo-Interface",
        "Software Loopback",
        "Teredo Tunneling",
        "ISATAP",
        // 本机常驻的 Radmin VPN（用户确认放行）
        "Radmin VPN",
    };

    /// <summary>代理被“关闭”是否也算违规（默认 false：只对“被设置 / 被更改”提示）。</summary>
    public bool TriggerOnProxyDisabled { get; set; } = false;

    // ---------- 守护 / 界面 ----------
    /// <summary>全屏提示最少停留秒数（0 = 违规解除后立即消失）。</summary>
    public int OverlayMinSeconds { get; set; } = 2;

    /// <summary>全屏提示最多停留秒数（0 = 不限制，直到违规解除）。</summary>
    public int OverlayMaxSeconds { get; set; } = 0;

    /// <summary>是否在左下角显示一行小字说明触发原因（排查用）。</summary>
    public bool ShowReasonOnOverlay { get; set; } = true;

    /// <summary>
    /// 全屏铺满方式：Cover = 等比放大裁掉左右铺满（默认，无黑边）；
    /// Contain = 完整显示整张图（上下可能留边）；Stretch = 拉伸铺满（会变形）。
    /// </summary>
    public string OverlayFillMode { get; set; } = "Cover";

    /// <summary>全屏期间是否拦截 Win 键 / Alt+Tab（默认 false：仍允许用户切走）。</summary>
    public bool BlockWindowsKeys { get; set; } = false;

    /// <summary>托盘菜单“退出”所需密码。</summary>
    public string QuitPassword { get; set; } = "noPlug";

    /// <summary>全局兜底热键：全屏时按它可调出退出密码框（托盘被挡住时用）。</summary>
    public string HotkeyQuit { get; set; } = "Ctrl+Alt+Shift+Q";

    /// <summary>
    /// 退出暗号：按一下就**直接退出程序**，不需要密码（全屏挡住时也能用）。
    /// 留空表示关闭。默认 Alt+K。
    /// </summary>
    public string HotkeyPanic { get; set; } = "Alt+K";

    /// <summary>进程被结束 / 提示被关闭后，是否自动重新拉起提示。</summary>
    public bool StayResident { get; set; } = true;

    /// <summary>是否随登录自动启动（写入 HKCU Run）。</summary>
    public bool AutoStart { get; set; } = false;

    // ---------- 自动处置（阻断动作） ----------
    /// <summary>检测到存储设备后自动弹出（卸载卷），让它从资源管理器里消失。</summary>
    public bool AutoEjectStorage { get; set; } = false;

    /// <summary>检测到系统代理被启用 / 更改后自动关闭代理（会先备份原设置，可在界面里恢复）。</summary>
    public bool AutoDisableProxy { get; set; } = true;

    /// <summary>检测到虚拟网卡启用后自动禁用该网卡（需要管理员权限，失败会记录原因）。</summary>
    public bool AutoDisableVirtualNic { get; set; } = false;

    /// <summary>自动处置后，全屏提示额外停留的秒数（让人看清“已处置”）。</summary>
    public int RemediationHoldSeconds { get; set; } = 4;

    // ---------- 轮询 ----------
    /// <summary>轮询间隔毫秒（最小 250）。</summary>
    public int PollMilliseconds { get; set; } = 1000;

    // ---------- 运行期 ----------
    [JsonIgnore] public static AppConfig Current { get; private set; } = new();
    [JsonIgnore] public string? LoadWarning { get; private set; }

    public static string DefaultPath => Path.Combine(AppPaths.ExeDir, "settings.json");

    public static AppConfig Load(string? path = null)
    {
        path ??= DefaultPath;
        var cfg = new AppConfig();
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                // 去掉别人用记事本保存时可能带上的 BOM
                if (json.Length > 0 && json[0] == '\uFEFF') json = json[1..];
                var loaded = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (loaded != null) cfg = loaded;
            }
            else
            {
                cfg.LoadWarning = $"配置文件不存在，已使用默认配置：{path}";
            }
        }
        catch (Exception ex)
        {
            cfg.LoadWarning = $"读取配置失败（{ex.Message}），已使用默认配置。";
        }

        if (string.IsNullOrWhiteSpace(cfg.QuitPassword)) cfg.QuitPassword = "noPlug";
        if (cfg.PollMilliseconds < 250) cfg.PollMilliseconds = 250;
        if (cfg.RemediationHoldSeconds < 0) cfg.RemediationHoldSeconds = 0;
        if (cfg.RemediationHoldSeconds > 60) cfg.RemediationHoldSeconds = 60;
        cfg.OverlayFillMode = cfg.OverlayFillMode switch
        {
            "Contain" or "contain" => "Contain",
            "Stretch" or "stretch" => "Stretch",
            _ => "Cover",
        };
        if (cfg.VirtualNicKeywords == null || cfg.VirtualNicKeywords.Count == 0)
            cfg.VirtualNicKeywords = new AppConfig().VirtualNicKeywords;
        cfg.VirtualNicExclusions ??= new List<string>();
        cfg.IgnoredVolumeLabels ??= new List<string>();
        cfg.IgnoredDriveLetters ??= new List<string>();

        Current = cfg;
        return cfg;
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            var json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(path, json);
        }
        catch (Exception ex)
        {
            Log.Warn($"保存配置失败：{ex.Message}");
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };
}

public static class AppPaths
{
    public static string ExeDir
    {
        get
        {
            var dir = AppContext.BaseDirectory;
            return string.IsNullOrEmpty(dir) ? Environment.CurrentDirectory : dir.TrimEnd('\\');
        }
    }

    public static string Resolve(string pathOrName)
    {
        if (string.IsNullOrWhiteSpace(pathOrName)) return pathOrName;
        if (Path.IsPathRooted(pathOrName)) return pathOrName;
        return Path.GetFullPath(Path.Combine(ExeDir, pathOrName));
    }

    public static string DataDir => Path.Combine(ExeDir, "data");
}
