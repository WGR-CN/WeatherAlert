<p align="center">
  <img src="docs/images/icon.png" width="112" alt="天气预警图标">
</p>

<h1 align="center">天气预警</h1>

<p align="center">一款常驻 Windows 托盘的辖区恶劣天气与地震预警工具：按你选定的省 / 市 / 区县监控气象预警和全国地震，所有级别推送 Windows 系统通知；橙色 / 红色气象预警在屏幕顶部弹出置顶小窗；本辖区预估地震烈度达到阈值时全屏霸屏闪红并显示 S 波到达倒计时。v1.2.0 新增 Android 手机远程控制：公网加密同步全部设置、接收天气 / 地震推送，并在全屏霸屏时输入 6 位退出码远程解除。</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20x64-0078D6?logo=windows&logoColor=white">
  <img alt=".NET" src="https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white">
  <img alt="License" src="https://img.shields.io/badge/license-MIT-green">
  <a href="../../releases/latest"><img alt="Release" src="https://img.shields.io/github/v/release/WGR-CN/WeatherAlert?color=orange"></a>
  <a href="../../actions/workflows/build.yml"><img alt="Build" src="https://github.com/WGR-CN/WeatherAlert/actions/workflows/build.yml/badge.svg"></a>
</p>

---

## 功能特性

### 气象预警

- **接入小米天气预警**：使用小米天气客户端接口按区县编码拉取当前生效的全部预警（标题、类型、等级、详情、发布时间、发布台、防御指南），并对省台 / 市台预警做区县本地化。
- **官方源兜底**：内置中央气象台预警作为备用数据源；小米接口异常时自动切换，也可手动指定“仅小米 / 仅官方”。
- **自选辖区**：内置全国 34 个省级、386 个地级、3203 个区县（含天气编码、经纬度、行政区划代码），省 / 市 / 区县三级联动选择，预警严格按所选区县匹配。默认辖区：湖北省 · 黄石市 · 下陆区。
- **四级颜色预警**：蓝（IV 级 · 一般）、黄（III 级 · 较重）、橙（II 级 · 严重）、红（I 级 · 特别严重），界面、通知、小窗配色统一。
- **Windows 系统通知（Toast）**：所有级别预警都会推送原生通知；点击通知唤起主界面并定位到对应预警。
- **橙 / 红预警顶部置顶小窗**：深色渐变卡片，含级别徽章、标题、详情、发布台、倒计时进度条；自动避让屏幕顶部其他置顶挂件（如课表工具条），不会被普通窗口盖住。
- **显示时长可自定义**：小窗停留时间 3–600 秒（默认 15 秒），倒计时进度条同步变化；支持点击查看详情或点 ✕ 提前收起。
- **提醒去重**：同一条预警只通知一次（保留 45 天、最多 600 条记录），重启不重复打扰。

### 地震预警（v1.1.0 新增）

- **双数据源**：秒级地震预警（EEW）来自中国地震预警网公开中转（`api.capquake.top`，备用 `api.wolfx.jp`）；正式测定速报来自中国地震台网中心（CEIC）公开数据目录；EEW 不可用时自动降级为仅官方速报。
- **全国地震实时播报**：全国及周边国内地震，震级达到设定阈值（默认 M ≥ 3.0）即推送 Windows 系统通知，自动过滤国外地震与历史旧事件。
- **本辖区全屏霸屏预警**：按所选区县经纬度估算震中距、震源距与本地预估烈度，达到阈值（默认 ≥ 5.0 度，可调 3–12 度）时全屏闪红、置顶锁定并循环播放警报声，显示**震级、震中、预估本地烈度、S 波到达倒计时**与避险指引。
- **其他辖区只通知**：不满足本地阈值的国内地震只推送系统通知，不弹全屏、不播警报声、不倒计时。
- **退出码保护**：全屏时可输入 6 位数字退出码（默认 `123456`，可在设置中修改；手机远程控制同样使用该 6 位码）后按 Enter 提前解除；输入错误会提示并继续锁定；到达设定的持续时长（默认 60 秒）后自动关闭。
- **可调参数**：启用开关、警报声、全屏触发烈度阈值、全国通知最低震级、全屏持续时长、应急退出码全部可在设置中调整。
- **内置测试**：设置页可设置模拟 S 波倒计时秒数，一键“模拟本辖区强震（全屏）”或“模拟外地（仅通知）”验证效果；测试不保存设置、不写入真实通知记录。

### 手机远程控制（v1.2.0 新增）

- **Android APK**：仓库 [`apk/WeatherAlert-Remote-v1.0.1.apk`](apk/WeatherAlert-Remote-v1.0.1.apk)（GitHub Release 同步提供 `WeatherAlert-Remote-v1.0.1.apk`），最低 Android 7.0（API 24）。v1.0.1 修复了 MQTT KeepAlive 心跳缺失导致的约 67.5 秒周期性重连，并新增半开连接检测与网络恢复即时重连。
- **公网远程**：电脑端与手机端通过免费公共 MQTT 中继 `broker.emqx.io` 通信（优先 TLS 8883，失败自动回退 1883），无需公网 IP、端口映射或登录账号。
- **配对与安全**：电脑端「设置 → 手机远程控制（公网）」生成 20 位配对码；派生频道哈希与 AES-256-GCM 密钥，指令 / 状态 / 推送均端到端加密并带 AAD 校验；频道主题只含不可逆哈希，公共 Broker 无法读取或篡改内容。配对码即唯一密钥，请勿泄露。
- **手机修改并同步全部设置**：辖区三级联动（34 省 / 386 市 / 3203 区县）、小窗时长、刷新间隔、数据源、通知 / 提示音 / 自启开关、地震启用 / 警报声 / 烈度阈值 / 通知震级 / 全屏时长、6 位退出码；保存后电脑立即应用并写入 `settings.json`。
- **手机查看电脑状态**：在线状态、电脑版本、辖区、天气与预警摘要、EEW / 官方台网在线状态、最新地震、全屏倒计时与自动结束剩余秒。
- **手机推送天气与地震**：电脑收到天气预警、本辖区全屏地震预警、其他辖区地震预警或全屏解除时，手机端弹出系统通知（高优先级渠道，带振动）；仅本辖区全屏事件附带 S 波倒计时，其他辖区只推通知、不倒计时、不霸屏。
- **手机远程解除全屏霸屏**：电脑进入全屏地震预警时，手机 App 顶部出现红色应急卡片与实时倒计时，输入 6 位退出码即可远程解除；连续错误 5 次锁定 60 秒防暴力尝试。
- **手机触发电脑全屏测试**：仅用于用户主动验证，点击前有二次确认弹窗；测试会真实触发电脑全屏，电脑有人使用时切勿触发。
- **前台保活**：Android 端使用前台服务（常驻低优先级通知 + PARTIAL_WAKE_LOCK）维持连接，每 15 秒发送 MQTT 心跳，40 秒无下行报文判定半开连接并重连，网络切换 / 恢复时立即重连；支持开机广播尝试恢复（部分国产 ROM 需手动允许自启动 / 关闭电池优化）。

### 通用

- **托盘常驻 + 开机自启**：关闭主窗口即隐藏到托盘继续监控；可一键开启开机自启（`--minimized` 静默启动）。
- **单文件绿色版**：自包含 .NET 运行时，约 70 MB，单个 exe 拷走即用；配置与日志保存在 `%APPDATA%\天气预警\`，不污染系统目录。

## 界面预览

主界面（实时天气状态条、等级图例、地震状态条、预警卡片与防御指南）：

![主界面](docs/images/main-window.png)

设置窗口（辖区三级联动、显示时长、刷新间隔、数据源、测试推送）：

<p align="left">
  <img src="docs/images/settings.png" width="520" alt="设置窗口">
</p>

设置窗口 · 地震预警卡片（阈值、震级、时长、退出码与测试按钮）：

<p align="left">
  <img src="docs/images/settings-quake.png" width="520" alt="地震预警设置">
</p>

本辖区强震全屏预警画面（测试模式，红色闪屏 + S 波倒计时 + 退出码输入）：

![全屏地震预警](docs/images/quake-fullscreen.png)

## 下载与使用

1. 前往 [Releases](../../releases/latest) 下载最新版 `WeatherAlert-vX.Y.Z-win-x64.exe`（或自行从源码构建）。
2. 双击运行。首次启动默认辖区为 **湖北省 · 黄石市 · 下陆区**，并立即拉取一次天气预警与地震数据。
3. 不在该辖区？点击主界面右上角 **设置**，在“预警辖区”选择自己所在的 省 / 市 / 区县，点击 **保存并应用** 即可（地震的震中距、本地烈度估算同样按此辖区计算）。
4. 关闭主窗口 = 隐藏到托盘继续监控；需要彻底退出时右键托盘图标 → **退出**。
5. 需要手机远程控制：下载 Release 中的 `WeatherAlert-Remote-v1.0.1.apk` 安装到 Android 手机；在电脑「设置 → 手机远程控制（公网）」复制 20 位配对码，打开 App 输入配对码并点击「连接并保存」。

> 系统要求：Windows 10（1809 及以上，x64）/ Windows 11，需要联网。不需要安装 .NET 或任何运行库。

更详细的说明（设置项、命令行参数、分发与清理、已知限制等）见 [docs/使用说明.md](docs/使用说明.md)。

## 气象预警分级与提醒方式

| 等级 | 颜色 | 含义 | 提醒方式 |
| --- | --- | --- | --- |
| IV 级 | 蓝色 `#2563EB` | 一般 | Windows 系统通知 |
| III 级 | 黄色 `#EAB308` | 较重 | Windows 系统通知 |
| II 级 | 橙色 `#EA580C` | 严重 | 系统通知 + 屏幕顶部置顶小窗 + 可选提示音 |
| I 级 | 红色 `#DC2626` | 特别严重 | 系统通知 + 屏幕顶部置顶小窗 + 可选提示音 |

小窗停留时长、是否播放提示音、是否启用系统通知、刷新间隔（1 / 3 / 5 / 10 / 15 / 30 分钟）均可在设置中调整。

## 地震预警规则与提醒方式

| 场景 | 触发条件 | 提醒方式 |
| --- | --- | --- |
| 本辖区强震 | 预估本地烈度 ≥ 阈值（默认 5.0 度） | **全屏霸屏闪红**（置顶锁定、警报声、S 波到达倒计时、退出码解除 / 到时自动关闭）；不重复发送通知 |
| 其他辖区 / 弱震 | 国内地震且震级 ≥ 通知最低震级（默认 3.0 级） | Windows 系统通知，**不弹全屏、不播警报声、不倒计时** |
| 测试 · 本辖区 | 设置页“模拟本辖区强震（全屏）” | 立即进入全屏测试，带【测试模式】标识；不写入真实通知记录 |
| 测试 · 外地 | 设置页“模拟外地（仅通知）”或 `--demo-quake remote` | 仅发送一条测试通知，不弹全屏 |

- **颜色区分**：全屏画面统一以红色闪烁 + 亮 / 暗帧交替呈现；预估本地烈度同时以阿拉伯数字与罗马数字标注（如“预估本地烈度 5.4 度（Ⅴ）”），并配合震级、震中地名与倒计时大字，不单纯依赖颜色传达信息。
- **S 波倒计时**：按 `震源距 ÷ 3.5 km/s`（S 波近似速度）计算 S 波到达时刻，`倒计时 = ceil(发震时刻 + 震源距 / 3.5 − 当前时间)`；已过到达时刻时显示“地震波已到达”。
- **自动与手动解除**：到达全屏持续时长后自动结束；也可输入退出码后按 Enter 提前解除（全屏期间只放行数字、退格、回车键，点击关闭按钮、Alt+F4 均被拦截）。
- **EEW 修订与取消**：同一地震的 EEW 报告序号递增时会刷新全屏中的震级 / 预估烈度 / 倒计时；官方发布取消（`is_cancel`）时自动解除全屏。

## 数据源说明

### 天气：小米天气（主源）

- 接口：`https://weatherapi.market.xiaomi.com/wtr-v3/weather/all`，携带 `locationKey=weathercn:<区县编码>`、经纬度及客户端参数，无需登录。
- 返回 `alerts` 数组，包含预警标题、类型、等级、详情、发布时间、发布单位与防御指南；对省台 / 市台发布的预警，小米会按所选区县本地化标题（例如“下陆大雾黄色预警”）。
- 接口参数格式参考公开文档：<https://gitee.com/BaiGuiCai/Api/blob/master/XiaomiWeather.md>。

### 天气：中央气象台预警（官方备用源）

- 列表接口：`https://www.nmc.cn/rest/findAlarm`，详情取自 `https://www.nmc.cn{url}` 页面正文。
- 辖区过滤规则（避免邻县预警误报）：
  - 区县级气象台发布的预警：直接纳入；
  - 市级气象台发布的预警：对“市辖区”默认纳入；对县 / 县级市，仅当正文点名该县市或写明“全市 / 全域”时纳入；
  - 省级气象台发布的预警：仅当正文提到本市 / 本县或“全省”时纳入。
- 触发时机：数据源为“自动选择”时，小米天气请求失败 / 超时 / 返回异常会自动切换官方源，主界面状态条与日志会标明当前实际使用的来源。

### 地震：EEW 秒级预警（公开中转，非官方直连）

- 首选：`https://api.capquake.top/v3/cea`（社区维护的中国地震预警网公开中转，返回 `event_id → 报告数组`，取最新序号的报告；字段含发震时刻、报告时刻、震中地名、经纬度、震级、深度、最大烈度、报告序号、是否取消）。接口文档：<https://api.capquake.top/docs/>。
- 备用：`https://api.wolfx.jp/cenc_eew.json`（Wolfx 公开中转，字段 `ID / EventID / ReportTime / ReportNum / OriginTime / HypoCenter / Latitude / Longitude / Magnitude / Depth / MaxIntensity`）。接口文档：<https://wolfx.jp/zh/docs/open-api/>。两台中转接口结构不同，程序会统一换算为同一模型；首选失败自动切备用，均失败时 5 秒后重试并等待恢复。
- 轮询间隔约 2 秒；首次启动只把最近 90 秒内的 EEW 视为新事件（之后 180 秒内），避免重启后对旧预警误触发全屏。

### 地震：中国地震台网中心（CEIC）正式速报

- 数据目录：`https://www.ceic.ac.cn/data/data.json`（来源页 <https://www.ceic.ac.cn/>），返回按时间倒序的数组，字段含 `id / time / latitude / longitude / depth / magnitude / location`；实测约 1190 条记录，包含国外地震，程序按国内 34 个省级行政区简称过滤国外事件。
- 轮询间隔约 60 秒（失败 30 秒后重试）；首次启动以 5 分钟前为基线（之后为 30 分钟窗口）静默载入旧事件，不误报历史地震；全国通知默认最低震级 3.0 级。

### 地震：本地烈度与波速估算模型

- 震中距（震中到所选辖区质心的地表距离）：Haversine 公式，地球半径取 6371 km。
- 震源距：`Rh = sqrt(震中距² + 震源深度²)`。
- 本地预估烈度：`I = (0.24 + 1.29 × M) − 3.49 × log10(1 + Rh / 10)`，其中 `M` 为震级、`Rh` 单位为 km。该式参考教材中“震中烈度 `I0 = 0.24 + 1.29M`”及 3.49 的衰减系数，做了简化处理（见 [清华大学出版社样章](https://www.tup.tsinghua.edu.cn/upload/books/yz/044059-01.txt)），**仅作参考估算，不等同于中国地震局发布的仪器烈度**。
- 波速：S 波约 3.5 km/s、P 波约 6.0 km/s（地壳近似值）。
- 跨源去重：EEW 与官方速报若发震时刻相差 ±180 秒内且震中距 ≤ 150 km，视为同一次地震，只保留先到的一条并合并后续修订。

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
| `--demo-quake [local\|remote]` | 测试模式：弹出本辖区全屏地震预警（`local`），或仅发送外地地震通知（`remote`） |
| `--demo-countdown N` | 全屏测试的 S 波倒计时初始秒数（也可在设置页调整） |
| `--demo-quake-seconds N` | 全屏测试的自动结束秒数（覆盖设置中的持续时长） |
| `--demo-exitcode CODE` | 全屏测试使用的退出码（6 位数字，默认沿用设置中的退出码） |
| `--selftest-quake <输出json>` | 无界面自检：拉取 EEW 中转与官方速报并写出结果；退出码 0 表示至少一路可用 |
| `--selftest-unlock <输出json>` | 无窗口自检：校验 6 位退出码归一化、配对码 / AES-GCM 加解密与远程退出码解除全屏逻辑 |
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
├─ apk/                        Android 手机远程控制源码与 APK（原生 Java，无 Gradle 依赖）
│  ├─ WeatherAlert-Remote-v1.0.1.apk   已签名安装包（约 45 KB）
│  ├─ AndroidManifest.xml / src/ / res/ / test/
│  └─ WeatherAlertRemote.jks   签名密钥（口令见 apk/README.md）
├─ 源码/
│  ├─ build.bat                 一键编译并复制 exe
│  ├─ WeatherAlert/             .NET 8 WinForms 源码
│  │  ├─ Program.cs             入口、参数解析、单实例、自检
│  │  ├─ TrayAppContext.cs      托盘、定时刷新、通知调度、地震监控接入、远程指令处理、单实例管道
│  │  ├─ RemoteControlService.cs 手机远程控制 MQTT 连接、状态发布与事件推送
│  │  ├─ RemoteCrypto.cs        20 位配对码派生频道与 AES-256-GCM 加解密
│  │  ├─ MqttLiteClient.cs      无依赖极简 MQTT 3.1.1 客户端（TLS 8883 / 明文 1883 回退）
│  │  ├─ MainForm.cs / UiParts.cs / AlertCard.cs   主界面、地震状态条与预警卡片
│  │  ├─ SettingsForm.cs        设置窗口（含地震预警与手机远程控制卡片）
│  │  ├─ BannerForm.cs / BannerManager.cs          顶部置顶小窗与队列
│  │  ├─ QuakeAlertForm.cs      全屏地震预警窗口（置顶锁定、退出码、警报声、倒计时）
│  │  ├─ QuakeMonitor.cs        地震轮询、修订/取消、去重与提醒调度
│  │  ├─ QuakeSources.cs        EEW 中转（CAPQHT / Wolfx）与 CEIC 官方速报解析
│  │  ├─ QuakeModels.cs         地震数据模型、震中距/烈度/波达时间估算
│  │  ├─ ToastService.cs        Windows Toast 通知（天气 + 地震）与 AUMID/协议集成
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

- **地震预警不可用于生命安全决策**：本程序的 EEW 中转均为社区公开接口，非中国地震预警网官方直连，延迟、可用性与准确性无法保证；本地烈度、S 波到达时间为基于均匀地壳速度与简化衰减公式的估算，未考虑区域地质差异、场地放大效应与有限断层破裂，仅供个人提醒与学习参考。请以中国地震台网（[www.ceic.ac.cn](https://www.ceic.ac.cn/)）及当地政府发布的权威信息为准，并遵循所在地应急部门的避险指引。
- **全屏锁定是应用层限制**：全屏窗口使用置顶与低级键盘钩子拦截关闭和普通按键，但**无法屏蔽** `Ctrl+Alt+Del`、任务管理器、`Win` 键系统界面；桌面上若有其他持续置顶的第三方挂件（如课表 / 歌词工具条），可能遮住全屏画面顶部一小块区域。全屏时若有多显示器，仅保证主屏居中显示。
- **第三方 Windows 通知**：开启“专注助手 / 勿扰模式”或关闭通知权限时，Toast 可能静默进入通知中心而不弹出（本机验收时外地测试通知日志已发送成功，但截屏中未弹出，推测与系统通知设置有关，待进一步确认）；若 Toast 发送失败，程序会回退为托盘气泡提示。
- **小米天气为非官方客户端接口**：没有服务等级承诺，未来可能随客户端升级变更参数或触发风控；届时程序会自动回退到中央气象台官方源，但官方源更新可能略滞后，且市级代发预警的过滤规则偏保守（宁可少报、不误报）。
- **顶部避让为启发式规则**：针对顶部 420 px 内、高度不超过 420 px 的其他置顶窗口向下避让；全屏置顶窗口、全屏游戏或演示可能覆盖小窗，此时系统通知仍会送达通知中心。
- **平台限制**：仅提供 Windows x64 版本，不支持 Windows 7 / 8 及 ARM64。
- **手机远程控制依赖公共 Broker**：`broker.emqx.io` 为免费公共服务，不提供 SLA，可能限流、维护或临时不可用；断线期间电脑端会指数退避自动重连，手机端状态超过 15 秒未更新即提示电脑可能离线。消息虽为端到端 AES-256-GCM 加密，但元数据（频道哈希、消息大小、时间）对 Broker 可见。
- **Android 端静态构建验证**：APK 在构建环境通过 `aapt2` / `d8` / `apksigner` 校验，并用同一套 Java 加密与 MQTT 客户端在桌面 JVM 与电脑端完成 14 项协议联调；构建环境无真机 / 模拟器，通知弹出、后台保活、开机自启与真机远程解除未做真机实测，部分国产 ROM 需手动允许自启动与关闭电池优化。
- **远程全屏测试风险**：手机端「电脑端全屏测试」会真实让电脑进入全屏霸屏预警；若电脑正在授课、演示或有人使用，请勿触发。

## 数据来源与致谢

- 小米天气接口参数参考：<https://gitee.com/BaiGuiCai/Api/blob/master/XiaomiWeather.md>
- 中央气象台预警：<https://www.nmc.cn/rest/findAlarm>
- 城市 / 天气编码：<https://github.com/qwd/LocationList>
- 行政区划：<https://github.com/modood/Administrative-divisions-of-China>
- 地震预警公开中转：<https://api.capquake.top/docs/>、<https://wolfx.jp/zh/docs/open-api/>
- 中国地震台网中心速报：<https://www.ceic.ac.cn/>
- 烈度衰减公式参考：<https://www.tup.tsinghua.edu.cn/upload/books/yz/044059-01.txt>

## License

[MIT](LICENSE) © 2026 WGR-CN