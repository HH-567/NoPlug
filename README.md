# 不给插入 · 不给起飞

后台静默运行的小工具：**插入存储设备** → 全屏「不给插入」；**HTTP 代理被改 / 虚拟网卡启用** → 全屏「不给起飞」。
带一个可视化设置界面，可以单独开关“允许插 U 盘 / 允许用 VPN / 允许改代理”，并可选**自动弹出 U 盘、自动关闭代理、自动禁用虚拟网卡**。

![全屏提示效果](docs/overlay-proxy.png)

---

## 1. 怎么用

```text
dist\
  NoPlug.exe          单文件程序（自带 .NET 运行时，Win10/11 x64 双击即用）
  settings.json       配置（界面里改更方便，改完立即生效）
  不给插入.png
  不给起飞.png
  install.ps1         一键：写开机自启 + 启动
  uninstall.ps1       一键：停进程 + 移除开机自启
```

1. 双击 `dist\NoPlug.exe`：没有窗口，右下角托盘出现**蓝色禁止图标**；
2. **打开设置界面**：双击托盘图标，或右键 → **打开主界面（设置）**；
3. 想开机自启：界面里勾 **随 Windows 启动**，或托盘菜单勾选，或运行 `install.ps1`；
4. **退出**：托盘菜单 → **退出（需密码）…**，默认密码 `noPlug`；
   **被全屏挡住、点不到托盘时**：直接按 **`Alt+K`** —— 这是“退出暗号”，按一下就退出程序，**不需要密码**；
   想看/改暗号：托盘菜单 →「快捷键 / 退出暗号…」，或主界面「程序设置 → 退出暗号」。

> 打开设置界面时，全屏提示会暂时收起（否则界面被盖住）；关掉设置窗口后提示自动恢复。
> 被全屏挡住又急着退出？按 **`Alt+K`**（退出暗号，不用密码）。

---

## 2. 设置界面

![设置界面](docs/ui-main.png)

所有开关**即时生效**并写回 `settings.json`，不需要重启。

| 开关 | 打开时 | 关闭时（默认） |
| --- | --- | --- |
| 允许插入 U 盘 / 移动硬盘 | 插入不拦截 | 插入即全屏阻断，直到拔出 |
| 自动弹出 U 盘 | 检测到就卸载该卷，盘符从资源管理器消失 | 只提示，不动盘 |
| 允许使用 VPN / 虚拟网卡 | 虚拟网卡不拦截 | 一启用就全屏阻断，直到断开 |
| 自动禁用虚拟网卡 | 命中后直接禁用该网卡（**需要管理员**，失败会记原因） | 只提示 |
| 允许更改系统 HTTP 代理 | 代理怎么改都不拦截 | 代理被启用/改掉就阻断 |
| 自动关闭系统代理 | 立即关掉代理（原设置备份，可一键恢复） | 只提示 |
| 随 Windows 启动 | 登录后自动后台运行 | 不自启 |
| 全屏时显示触发原因 | 左下角显示一行小字 | 画面干净，不显示原因 |

还可以改：全屏最短停留秒数、退出密码、**退出暗号**、**全屏铺满方式**、处置后提示停留秒数。

**全屏铺满方式**（`OverlayFillMode`）：默认 `Cover` —— 图片等比放大铺满整屏，裁掉左右少量边缘，**上下不会有黑边**；`Contain` 是完整显示整张图（会留边）；`Stretch` 是拉伸铺满（会轻微变形）。界面上「程序设置 → 全屏铺满方式」可切换。

### 退出暗号（`Alt+K`）

* 全屏提示、设置窗口、任何状态下都生效；按下**立即退出程序**，不需要密码；
* 设置界面「程序设置 → 退出暗号」可改成别的组合（如 `Ctrl+Alt+K`），留空 = 关闭；
* 另一个 `Ctrl+Alt+Shift+Q` 是“退出对话框”，按下会弹密码框（默认密码 `noPlug`）；
* 两个热键都被别的软件占用时，日志里会写“注册全局热键失败”，换个组合即可。

### 自动处置说明

* **自动弹出 U 盘**：按“安全删除硬件”的流程锁卷 → 卸载 → 弹出，成功后盘符消失，需要重新插拔才会回来。**如果盘里有文件正被打开，会弹出失败并记录原因**，不会强拔丢数据。
* **自动关闭系统代理**：先把原代理设置备份到 `dist\data\proxy-backup.json`，再关掉 `ProxyEnable` / PAC / 自动检测。设置界面里会出现 **“恢复上次被自动关闭的代理设置”** 按钮，点一下还原。WinHTTP 代理是机器级的，重置需要管理员，普通权限下会在事件里标注。
* **自动禁用虚拟网卡**：用 `netsh interface set interface` 禁用命中的网卡，只对**关键字命中的虚拟网卡**生效，不会碰物理网卡。需要管理员权限，非管理员时会明确提示失败原因。

处置成功的那一刻，全屏提示会在“处置后提示停留”（默认 4 秒）内继续显示并注明「已自动关闭系统代理 / 已自动弹出该存储设备」，然后自动收起。

---

## 3. 检测规则（为什么弹 / 什么时候收）

| 类型 | 触发 | 自动收起 |
| --- | --- | --- |
| 存储设备 | 新的卷出现，且是「可移动盘」或「USB 总线上的磁盘」（USB 固态、移动硬盘盒、NVMe 硬盘盒都能识别，靠 `IOCTL_STORAGE_QUERY_PROPERTY` 读总线类型，不靠盘符/驱动器类型猜） | 盘拔掉 |
| HTTP 代理 | 系统代理 / PAC / WinHTTP 与启动基线不同且**处于开启状态** | 改回原样 / 关闭代理 |
| 虚拟网卡 | 之前不在 Up、现在 Up，且网卡名或描述命中关键字（VMware、VirtualBox、Hyper-V、AnyConnect、Clash…） | 网卡断开 |

* 以**卷序列号**而不是盘符判重，换一支盘插同一个口一样会弹；
* `IncludePreexistingViolations: true`（默认）表示“开机时就插着的盘 / 开着的虚拟网卡也弹到解除为止”，设 `false` 则只对启动之后的新动作提示；
* 本机常驻的 **Radmin VPN 已加入默认放行名单**（`VirtualNicExclusions`），不会一启动就弹图；其它 VPN / 虚拟机网卡照常提示。

---

## 4. 配置（`settings.json`）

界面里的开关会同步写这里；也可以直接改文件（改完保存，重开或点一下界面开关即时生效）。支持 `//` 注释和结尾逗号。

| 配置项 | 默认 | 说明 |
| --- | --- | --- |
| `ImageInsert` / `ImageProxy` | `不给插入.png` / `不给起飞.png` | 图片路径，相对程序目录；文件缺失时用**内嵌图片**兜底 |
| `WatchStorage` / `WatchProxy` / `WatchVirtualNic` | 全 `true` | 分别开关三类检测 |
| `StorageScope` | `RemovableAndUsb` | `Removable` 只认可移动盘；`RemovableAndUsb` 再加 USB 总线磁盘 |
| `IgnoredVolumeLabels` | `["恢复","SYSTEM"]` | 这些卷标不提示 |
| `IgnoredDriveLetters` | `[]` | 这些盘符不提示，如 `["D","E"]` |
| `VirtualNicKeywords` | 40+ 词 | 网卡名+描述包含任一词即判定（忽略大小写） |
| `VirtualNicExclusions` | 回环/Teredo/ISATAP | 放行名单；本机常驻的虚拟网卡写这里 |
| `IncludePreexistingViolations` | `true` | 启动时已存在的违规是否也提示 |
| `TriggerOnProxyDisabled` | `false` | 关掉代理算不算违规（默认只对“被设置/被更改”提示） |
| `OverlayMinSeconds` | `2` | 最少停留秒数（防一闪而过） |
| `OverlayMaxSeconds` | `0` | 最多停留秒数，`0` = 不限制 |
| `ShowReasonOnOverlay` | `true` | 左下角显示触发原因（排查用，正式用可关） |
| `OverlayFillMode` | `Cover` | 全屏铺满方式：`Cover` 裁切铺满（无黑边）/ `Contain` 完整显示留边 / `Stretch` 拉伸铺满 |
| `QuitPassword` | `noPlug` | 退出密码 |
| `HotkeyQuit` | `Ctrl+Alt+Shift+Q` | 全局兜底退出热键（弹密码框） |
| `HotkeyPanic` | `Alt+K` | 退出暗号：按一下直接退出，不需要密码；留空关闭 |
| `StayResident` | `true` | 提示被关掉后自动重拉 |
| `AutoStart` | `true` | 随登录自启（托盘勾选后立即写注册表） |
| `AutoEjectStorage` | `false` | 检测到存储设备后自动弹出（卸载卷） |
| `AutoDisableProxy` | `true` | 检测到代理被启用/更改后自动关闭（先备份） |
| `AutoDisableVirtualNic` | `false` | 检测到虚拟网卡启用后自动禁用（需管理员） |
| `RemediationHoldSeconds` | `4` | 自动处置后全屏提示额外停留秒数 |
| `PollMilliseconds` | `1000` | 轮询间隔（最小 250） |

**多显示器**：每块屏幕都会铺满；分辨率、DPI（125%/150%）都已适配（截图验证过 2560×1600 @150%）。
**图片替换**：直接覆盖程序目录里的同名 png 即可，不用重新编译。
仓库里另留了一个**私有海报**入口：把自定义图放到根目录 `images-private\不给插入.png`、`images-private\不给起飞.png`，`build.ps1` 会优先用它们并把图嵌进 exe；该目录已写进 `.gitignore`，不会提交到仓库。

---

## 5. 现场排查

### 5.1 体检模式（不弹全屏、不改任何设置）

```powershell
.\dist\NoPlug.exe --check
```

弹一张报告并写到 `dist\data\check.txt`：

* 每个卷的盘符 / 卷标 / 总线（USB？SCSI？NVMe？）/ 会不会触发；
* 当前代理（系统代理 / PAC / WinHTTP）/ 是否在违规；
* 每块网卡是否 Up、命中哪个关键字、是否在放行名单。

### 5.2 放行 / 收紧某些虚拟网卡

本机常驻的 Radmin VPN 已默认放行。要放行别的（例如 Hyper-V 默认交换机），把它的名称或描述片段加进去：

```jsonc
// settings.json
"VirtualNicExclusions": [ "Loopback Pseudo-Interface", "Software Loopback", "Teredo Tunneling", "ISATAP", "Radmin VPN", "vEthernet (Default Switch)" ],
```

反过来，只想对“启动之后新发生的动作”提示：

```jsonc
"IncludePreexistingViolations": false
```

### 5.3 日志

`dist\data\log.txt`（超过 2MB 轮转一份），每次触发 / 解除都带时间、原因、总线、卷标。

---

## 6. 自己编译

需要 .NET 8 SDK：

```powershell
.\build.ps1                       # 单文件、自带运行时（约 68MB）
.\build.ps1 -FrameworkDependent   # 体积小，目标机需装 .NET 8 桌面运行时
```

源码结构：

```text
src\NoPlug\
  App.xaml(.cs)           启动、单实例、托盘装配、违规 → 处置编排、--check 体检
  MainWindow.xaml(.cs)    可视化设置界面（开关即时生效并写回 settings.json）
  Remediation.cs          自动处置：弹出卷 / 关闭代理（含备份恢复）/ 禁用虚拟网卡
  MonitorService.cs       核心轮询：存储 / 代理 / 虚拟网卡 → 违规清单
  DeviceTree.cs           卷信息 + 总线类型（判断 U 盘 / USB 固态 / 移动硬盘）
  ProxyState.cs           系统代理 + WinHTTP 代理快照与差异
  OverlayManager.cs       多显示器 × 违规类型 → 全屏窗口调度（停留/自动关/重拉）
  OverlayWindow.xaml(.cs) 全屏窗口：按物理像素铺满、置顶、拦截关闭
  TrayIcon.cs             托盘图标与菜单
  PasswordDialog.xaml(.cs) 退出密码框
  GlobalHotkey.cs         全局兜底退出热键
  StartupRegistrar.cs     HKCU Run 开机自启
  settings.json           默认配置
tools\                    开发期自测脚本（截图 / UI 自动化 / 处置验证）
```

---

## 7. 已知边界

* **不是安全边界**：自动处置（弹盘 / 关代理）是“尽量做”，失败会如实记录；真要防绕过得配组策略 / EDR / 设备管控。
* **自动弹出 U 盘**在有文件占用时会失败（这是保护数据），失败原因写日志并在界面事件里显示。
* **自动关闭代理**只关当前用户的 WinINET/WinHTTP；管理员策略级代理（组策略）改不动。
* **自动禁用虚拟网卡**需要管理员权限；以普通用户运行时会在事件里提示失败。
* **只覆盖当前用户会话**：普通用户权限，读 HKCU 的系统代理和本机网卡列表；别的用户会话里改代理看不到。
* **手机 MTP 模式**不挂载盘符，不算存储设备。
* **PE / 恢复分区**可能误判，用 `IgnoredVolumeLabels` / `IgnoredDriveLetters` 排除。
* **Hyper-V / WSL2 / Docker** 的虚拟交换机会命中 `vEthernet`，把本机必须保留的写进 `VirtualNicExclusions`。
* 全屏期间**不屏蔽 Win 键 / 任务管理器**（`BlockWindowsKeys` 默认 `false`），这是刻意留的逃生口。
