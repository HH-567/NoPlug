using System.Net.NetworkInformation;

namespace NoPlug;

/// <summary>
/// 监控核心：定时轮询“存储设备 / HTTP 代理 / 虚拟网卡”，维护一份当前生效的违规清单。
/// 判定口径统一：
///   · 存储设备 —— 插着就提示，拔掉就消失；
///   · 虚拟网卡 —— 处于 Up 就提示，断开就消失；
///   · HTTP 代理 —— 与启动基线不同就提示，改回原样就消失。
/// </summary>
public sealed class MonitorService : IDisposable
{
    private readonly System.Threading.Timer _timer;
    private readonly object _gate = new();
    private readonly List<Violation> _violations = new();

    private ProxyState _baseProxy = new(); // 默认“无代理”：IncludePreexistingViolations=true 时，开机就开着代理也算违规
    private HashSet<string> _baselineVolumes = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _baselineVirtualNics = new(StringComparer.OrdinalIgnoreCase);
    private bool _initialTick = true;
    private bool _started;
    private volatile bool _paused;

    public event Action<IReadOnlyList<Violation>>? ViolationsChanged;

    public bool Paused
    {
        get => _paused;
        set
        {
            _paused = value;
            Log.Info(value ? "监控已暂停。" : "监控已恢复。");
            if (value) ClearAll();
        }
    }

    public IReadOnlyList<Violation> Violations
    {
        get { lock (_gate) return _violations.ToList(); }
    }

    public MonitorService()
    {
        _timer = new System.Threading.Timer(_ => SafeTick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start()
    {
        if (_started) return;
        _started = true;
        Log.Info("监控已启动。");
        // 第一次 tick 在 Start 之后发生，它负责记录启动基线
        _timer.Change(0, AppConfig.Current.PollMilliseconds);
    }

    /// <summary>立刻跑一轮（处置动作完成后用它尽快刷新状态）。</summary>
    public void RequestTick()
    {
        try { _timer.Change(0, AppConfig.Current.PollMilliseconds); } catch { }
    }

    /// <summary>轮询间隔在界面里被改过之后重新排期。</summary>
    public void ApplyPollInterval()
    {
        try { _timer.Change(0, AppConfig.Current.PollMilliseconds); } catch { }
    }

    private void SafeTick()
    {
        if (_paused) return;
        try
        {
            Tick();
        }
        catch (Exception ex)
        {
            Log.Error("监控轮询异常：" + ex);
        }
    }

    private void Tick()
    {
        var cfg = AppConfig.Current;
        var initial = _initialTick;
        // 启动瞬间、且配置为“不把已有违规算进来”时，本轮只记基线不报警
        var suppress = initial && !cfg.IncludePreexistingViolations;
        var current = new List<Violation>();

        // ---------- 1) 存储设备 ----------
        if (cfg.WatchStorage)
        {
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in DeviceTree.EnumerateVolumes())
            {
                if (!IsInterestingVolume(v, cfg)) continue;
                present.Add(v.Key);

                if (suppress)
                {
                    if (!_baselineVolumes.Contains(v.Key))
                        Log.Info($"启动时已存在存储设备，按配置不计为违规：{v.Describe()}");
                    continue;
                }

                current.Add(new Violation
                {
                    Kind = ViolationKind.Storage,
                    Id = v.Key,
                    Detail = "存储设备：" + v.Describe(),
                    Target = v.Root,
                });
            }

            if (initial) _baselineVolumes = present;
        }

        // ---------- 2) HTTP 代理 ----------
        if (cfg.WatchProxy)
        {
            var proxy = ProxyState.Read();
            if (suppress)
            {
                // 启动瞬间以当前代理设置为基线
                _baseProxy = proxy;
            }
            var v = EvaluateProxy(proxy, cfg);
            if (v != null) current.Add(v);
        }

        // ---------- 3) 虚拟网卡 ----------
        if (cfg.WatchVirtualNic)
        {
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in GetVirtualNicsUp(cfg))
            {
                present.Add(kv.Key);

                if (suppress)
                {
                    if (!_baselineVirtualNics.Contains(kv.Key))
                        Log.Info($"启动时已启用的虚拟网卡，按配置不计为违规：{kv.Value.Label}（key={kv.Key}）");
                    continue;
                }

                current.Add(new Violation
                {
                    Kind = ViolationKind.VirtualNic,
                    Id = kv.Key,
                    Detail = "虚拟网卡已启用：" + kv.Value.Label,
                    Target = kv.Value.Name,
                });
            }

            if (initial) _baselineVirtualNics = present;
        }

        _initialTick = false;

        // ---------- 汇总 ----------
        var deduped = current
            .GroupBy(v => v.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(v => v.Kind)
            .ToList();

        bool listChanged;
        List<Violation> added = new(), removed = new();
        lock (_gate)
        {
            listChanged = deduped.Count != _violations.Count ||
                           deduped.Any(v => _violations.All(o => o.Key != v.Key));

            if (listChanged)
            {
                added = deduped.Where(v => _violations.All(o => o.Key != v.Key)).ToList();
                removed = _violations.Where(v => deduped.All(o => o.Key != v.Key)).ToList();
                _violations.Clear();
                _violations.AddRange(deduped);
            }
        }

        foreach (var a in added) Log.Warn("违规生效：" + a.Detail);
        foreach (var r in removed) Log.Info("违规解除：" + r.Detail);

        if (listChanged)
        {
            try
            {
                ViolationsChanged?.Invoke(deduped);
            }
            catch (Exception ex)
            {
                Log.Error("违规变更通知失败：" + ex);
            }
        }
    }

    private Violation? EvaluateProxy(ProxyState proxy, AppConfig cfg)
    {
        if (proxy.SameAs(_baseProxy)) return null;

        if (proxy.AnyProxyActive)
        {
            return new Violation
            {
                Kind = ViolationKind.Proxy,
                Id = "wininet",
                Detail = "HTTP 代理被更改：" + proxy.Describe(),
            };
        }

        if (!cfg.TriggerOnProxyDisabled) return null;

        return new Violation
        {
            Kind = ViolationKind.Proxy,
            Id = "wininet-off",
            Detail = "HTTP 代理被关闭（原：" + _baseProxy.Describe() + "）",
        };
    }

    private void ClearAll()
    {
        lock (_gate)
        {
            if (_violations.Count == 0) return;
            _violations.Clear();
        }
        try
        {
            ViolationsChanged?.Invoke(Array.Empty<Violation>());
        }
        catch
        {
            // ignore
        }
    }

    private static bool IsInterestingVolume(DeviceTree.VolumeInfo v, AppConfig cfg)
    {
        if (cfg.IgnoredVolumeLabels.Any(l => string.Equals(l, v.VolumeLabel, StringComparison.OrdinalIgnoreCase)))
            return false;

        var letter = v.Root.TrimEnd('\\', ':');
        if (cfg.IgnoredDriveLetters.Any(l => string.Equals(l.TrimEnd(':'), letter, StringComparison.OrdinalIgnoreCase)))
            return false;

        return cfg.StorageScope switch
        {
            StorageScope.Removable => v.RemovableDriveType || v.IsUsb,
            StorageScope.RemovableAndUsb => v.IsUsb || v.RemovableDriveType,
            _ => false,
        };
    }

    /// <summary>当前处于 Up 状态、且命中虚拟网卡关键字的网卡（Id → 描述）。</summary>
    private sealed record NicInfo(string Name, string Label);

    private static Dictionary<string, NicInfo> GetVirtualNicsUp(AppConfig cfg)
    {
        var result = new Dictionary<string, NicInfo>(StringComparer.OrdinalIgnoreCase);
        NetworkInterface[] nics;
        try
        {
            nics = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (Exception ex)
        {
            Log.Warn("枚举网卡失败：" + ex.Message);
            return result;
        }

        foreach (var nic in nics)
        {
            try
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;

                var text = $"{nic.Name} {nic.Description}";
                if (cfg.VirtualNicExclusions.Any(e => text.Contains(e, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!cfg.VirtualNicKeywords.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase)))
                    continue;

                result[nic.Id] = new NicInfo(nic.Name, $"{nic.Name}（{nic.Description}）");
            }
            catch
            {
                // 单个网卡读取失败不影响其它
            }
        }
        return result;
    }

    public void Dispose()
    {
        try { _timer.Dispose(); } catch { }
    }
}
