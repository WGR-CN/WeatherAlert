<p align="center">
  <img src="docs/images/icon.png" width="112" alt="天气预警图标">
</p>

<h1 align="center">天气预警</h1>

<p align="center">一款常驻 Windows 托盘的辖区恶劣天气提醒工具：按你选定的省 / 市 / 区县监控气象预警，所有级别推送 Windows 系统通知，橙色 / 红色预警直接在屏幕顶部弹出置顶小窗。</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20x64-0078D6?logo=windows&logoColor=white">
  <img alt=".NET" src="https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white">
  <img alt="License" src="https://img.shields.io/badge/license-MIT-green">
  <a href="../../releases/latest"><img alt="Release" src="https://img.shields.io/github/v/release/WGR-CN/WeatherAlert?color=orange"></a>
  <a href="../../actions/workflows/build.yml"><img alt="Build" src="https://github.com/WGR-CN/WeatherAlert/actions/workflows/build.yml/badge.svg"></a>
</p>

---

## 功能特性

- **接入小米天气预警**：使用小米天气客户端接口按区县编码拉取当前生效的全部预警（标题、类型、等级、详情、发布时间、发布台、防御指南），并对省台 / 市台预警做区县本地化。
- **官方源兜底**：内置中央气象台预警作为备用数据源；小米接口异常时自动切换，也可手动指定“仅小米 / 仅官方”。
- **自选辖区**：内置全国 34 个省级、386 个地级、3203 个区县（含天气编码、经纬度、行政区划代码），省 / 市 / 区县三级联动选择，预警严格按所选区县匹配。默认辖区：湖北省 · 黄石市 · 下陆区。
- **四级颜色预警**：蓝（IV 级 · 一般）、黄（III 级 · 较重）、橙（II 级 · 严重）、红（I 级 · 特别严重），界面、通知、小窗配色统一。
- **Windows 系统通知（Toast）**：所有级别预警都会推送原生通知；点击通知唤起主界面并定位到对应预警。
- **橙 / 红预警顶部置顶小窗**：深色渐变卡片，含级别徽章、标题、详情、发布台、倒计时进度条；自动避让屏幕顶部其他置顶挂件（如课表工具条），不会被普通窗口盖住。
- **显示时长可自定义**：小窗停留时间 3–600 秒（默认 15 秒），倒计时进度条同步变化；支持点击查看详情或点 ✕ 提前收起。
- **提醒去重**：同一条预警只通知一次（保留 45 天、最多 600 条记录），重启不重复打扰。
- **托盘常驻 + 开机自启**：关闭主窗口即隐藏到托盘继续监控；可一键开启开机自启（`--minimized` 静默启动）。
- **单文件绿色版**：自包含 .NET 运行时，约 70 MB，单个 exe 拷走即用；配置与日志保存在 `%APPDATA%\天气预警\`，不污染系统目录。

## 界面预览

主界面（实时状态条、等级图例、预警卡片与防御指南）：

![主界面](docs/images/main-window.png)

设置窗口（辖区三级联动、显示时长、刷新间隔、数据源、测试推送）：

<p align="left">
  <img src="docs/images/settings.png" width="520" alt="设置窗口">
</p>

## 下载与使用

1. 前往 [Releases](../../releases/latest) 下载最新版 `WeatherAlert-vX.Y.Z-win-x64.exe`（或自行从源码构建）。
2. 双击运行。首次启动默认辖区为 **湖北省 · 黄石市 · 下陆区**，并立即拉取一次预警。
3. 不在该辖区？点击主界面右上角 **设置**，在“预警辖区”选择自己所在的 省 / 市 / 区县，点击 **保存并应用** 即可。
4. 关闭主窗口 = 隐藏到托盘继续监控；需要彻底退出时右键托盘图标 → **退出**。

> 系统要求：Windows 10（1809 及以上，x64）/ Windows 11，需要联网。不需要安装 .NET 或任何运行库。

更详细的说明（设置项、命令行参数、分发与清理、已知限制等）见 [docs/使用说明.md](docs/使用说明.md)。

## 预警分级与提醒方式

| 等级 | 颜色 | 含义 | 提醒方式 |
| --- | --- | --- | --- |
| IV 级 | 蓝色 `#2563EB` | 一般 | Windows 系统通知 |
| III 级 | 黄色 `#EAB308` | 较重 | Windows 系统通知 |
| II 级 | 橙色 `#EA580C` | 严重 | 系统通知 + 屏幕顶部置顶小窗 + 可选提示音 |
| I 级 | 红色 `#DC2626` | 特别严重 | 系统通知 + 屏幕顶部置顶小窗 + 可选提示音 |

小窗停留时长、是否播放提示音、是否启用系统通知、刷新间隔（1 / 3 / 5 / 10 / 15 / 30 分钟）均可在设置中调整。

## 数据源说明

### 小米天气（主源）

- 接口：`https://weatherapi.market.xiaomi.com/wtr-v3/weather/all`，携带 `locationKey=weathercn:<区县编码>`、经纬度及客户端参数，无需登录。
- 返回 `alerts` 数组，包含预警标题、类型、等级、详情、发布时间、发布单位与防御指南；对省台 / 市台发布的预警，小米会按所选区县本地化标题（例如“下陆大雾黄色预警”）。
- 接口参数格式参考公开文档：<https://gitee.com/BaiGuiCai/Api/blob/master/XiaomiWeather.md>。

### 中央气象台预警（官方备用源）

- 列表接口：`https://www.nmc.cn/rest/findAlarm`，详情取自 `https://www.nmc.cn{url}` 页面正文。
- 辖区过滤规则（避免邻县预警误报）：
  - 区县级气象台发布的预警：直接纳入；
  - 市级气象台发布的预警：对“市辖区”默认纳入；对县 / 县级市，仅当正文点名该县市或写明“全市 / 全域”时纳入；
  - 省级气象台发布的预警：仅当正文提到本市 / 本县或“全省”时纳入。
- 触发时机：数据源为“自动选择”时，小米天气请求失败 / 超时 / 返回异常会自动切换官方源，主界面状态条与日志会标明当前实际使用的来源。

### 辖区数据

- 城市与天气编码：[qwd/LocationList](https://github.com/qwd/LocationList) 的 `China-City-List-latest.csv`（数据版本 `v202506200`）
- 行政区划：[modood/Administrative-divisions-of-China](https://github.com/modood/Administrative-divisions-of-China) 的 `pcas-code.json`
- 合并脚本：[`源码/tools/build_locations.py`](源码/tools/build_locations.py)，生成 `源码/WeatherAlert/Assets/locations.json` 并内嵌进 exe。

## 从源码构建

环境要求：Windows 10/11 x64、[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。

```powershell
git clone https://github.com/WGR-CN/WeatherAlert.git
cd WeatherAlert
dotnet publish "源码/WeatherAlert/WeatherAlert.csproj" -c Release -o "源码/publish" -v quiet
Copy-Item "源码/publish/天气预警.exe" "天气预警.exe" -Force
```

也可以直接运行 `源码/build.bat`（编译并复制 exe 到仓库根目录；若已有运行中的天气预警请先退出）。

## 命令行参数

| 参数 | 作用 |
| --- | --- |
| `--minimized` | 启动后不显示主界面，直接最小化到托盘（开机自启即用此参数） |
| `--demo-banner <blue\|yellow\|orange\|red>` | 测试模式：立即弹出对应等级的顶部小窗（不联网、不写自启、不发真实通知） |
| `--demo-seconds N` | 测试模式下的小窗停留秒数 |
| `--exit-after N` | 测试模式：N 秒后自动退出 |
| `--demo-toast [level]` | 测试模式：发送一条示例 Windows 通知 |
| `--show-settings` | 启动并显示主界面后自动打开设置窗口 |
| `--no-fetch` | 启动时不拉取数据 |
| `--selftest <输出json>` | 无界面自检：分别用小米天气、中央气象台拉取指定辖区并写出结果；退出码 0 表示主源均成功 |

## 项目结构

```text
.
├─ README.md
├─ LICENSE                      MIT 许可
├─ docs/
│  ├─ 使用说明.md               完整使用说明
│  └─ images/                   README 截图与图标
├─ 源码/
│  ├─ build.bat                 一键编译并复制 exe
│  ├─ WeatherAlert/             .NET 8 WinForms 源码
│  │  ├─ Program.cs             入口、参数解析、单实例、自检
│  │  ├─ TrayAppContext.cs      托盘、定时刷新、通知调度、单实例管道
│  │  ├─ MainForm.cs / UiParts.cs / AlertCard.cs   主界面与预警卡片
│  │  ├─ SettingsForm.cs        设置窗口
│  │  ├─ BannerForm.cs / BannerManager.cs          顶部置顶小窗与队列
│  │  ├─ ToastService.cs        Windows Toast 通知与 AUMID/协议集成
│  │  ├─ AlertSources.cs        小米天气 + 中央气象台数据源与过滤
│  │  ├─ LocationDB.cs          辖区数据库
│  │  ├─ AppConfig.cs           配置与去重持久化
│  │  ├─ AutoStart.cs           开机自启
│  │  ├─ Theme.cs / Models.cs / Log.cs
│  │  └─ Assets/                图标与 locations.json
│  └─ tools/
│     ├─ build_locations.py     辖区数据合并脚本
│     └─ data/                  原始 CSV / JSON 数据
└─ .github/workflows/build.yml  推送 / 打标签时自动构建
```

## 运行数据位置

| 项目 | 位置 |
| --- | --- |
| 配置文件 | `%APPDATA%\天气预警\settings.json` |
| 运行日志 | `%APPDATA%\天气预警\logs\app.log` |
| 开机自启 | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` → 值名 `天气预警` |
| 开始菜单快捷方式 | `%APPDATA%\Microsoft\Windows\Start Menu\Programs\天气预警.lnk` |
| 通知点击协议 | `HKCU\Software\Classes\weatheralert` |

删除 `settings.json` 即可恢复默认设置；卸载时退出程序后删除 exe、`%APPDATA%\天气预警` 文件夹、上述快捷方式、注册表 Run 值与 `weatheralert` 协议项即可清理干净。

## 已知限制与免责声明

- **小米天气为非官方客户端接口**：没有服务等级承诺，未来可能随客户端升级变更参数或触发风控；届时程序会自动回退到中央气象台官方源，但官方源更新可能略滞后，且市级代发预警的过滤规则偏保守（宁可少报、不误报）。
- **Windows 通知受系统设置影响**：开启“专注助手 / 勿扰模式”或关闭通知权限时，Toast 可能静默进入通知中心；橙 / 红预警仍会弹出顶部小窗。Toast 发送失败时会回退为托盘气泡提示。
- **顶部避让为启发式规则**：针对顶部 420 px 内、高度不超过 420 px 的其他置顶窗口向下避让；全屏置顶窗口、全屏游戏或演示可能覆盖小窗，此时系统通知仍会送达通知中心。
- **平台限制**：仅提供 Windows x64 版本，不支持 Windows 7 / 8 及 ARM64。
- 本项目仅用于个人学习与日常提醒，预警信息请以当地气象部门官方发布为准。

## 数据来源与致谢

- 小米天气接口参数参考：<https://gitee.com/BaiGuiCai/Api/blob/master/XiaomiWeather.md>
- 中央气象台预警：<https://www.nmc.cn/rest/findAlarm>
- 城市 / 天气编码：<https://github.com/qwd/LocationList>
- 行政区划：<https://github.com/modood/Administrative-divisions-of-China>

## License

[MIT](LICENSE) © 2026 WGR-CN