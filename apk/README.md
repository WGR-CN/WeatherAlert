# 天气预警 · 远程控制（Android APK）

配套 Windows 端「天气预警」v1.2.0 的 Android 手机远程控制应用，包名 `com.wgrcn.weatheralert.remote`，版本 `1.0.1`（versionCode 2），最低 Android 7.0（API 24），targetSdk 34。

## v1.0.1 连接稳定性修复（2026-12-18）

- **根因**：MQTT 3.1.1 的 KeepAlive 要求「客户端 → Broker」持续发送控制报文；v1.0.0 只订阅接收电脑状态而未发送 PINGREQ，公共 Broker 在 1.5 × 45 秒（约 67.5 秒）后按协议断开连接，客户端随即重连，表现为“每隔约一分钟连上又重连”。
- **心跳保活**：`RemoteClient` 连接期间每 15 秒发送 `PINGREQ`；`MqttLite` 记录最近收到 Broker 任意报文（含 `PINGRESP`）的时间，超过 40 秒无下行报文判定半开连接并主动重连。
- **快速恢复**：`RemoteService` 注册 `ConnectivityManager.NetworkCallback`，Wi-Fi ↔ 移动网络切换或网络恢复时通过 `RemoteClient.nudge()` 立即唤醒退避等待并重连，不等 3–30 秒指数退避。
- **休眠保活**：前台服务持有 `PARTIAL_WAKE_LOCK`，锁屏 / 休眠时仍能按时发送心跳（服务销毁时释放）。
- **实测**：`KeepAliveTest` 连续 101 秒连接电脑真实中继，结果 `connects=1 disconnects=0 states=127 connectedAtEnd=true`，全程无断线重连；14 项协议联调测试回归全部通过。APK v1.0.1 SHA-256：`52BE682F008933CF62B7EDB990321FA321042B68C1FD1D21E30ABCECBF83E07D`。

## 功能

- 输入电脑端设置页「手机远程控制（公网）」的 20 位配对码建立公网连接（`broker.emqx.io`，优先 TLS 8883，失败回退 1883）。
- 远程修改并同步电脑全部设置：辖区三级联动（从电脑端获取 34 省 / 386 市 / 3203 区县完整树）、预警小窗时长、刷新间隔、数据源、通知 / 提示音 / 自启、地震启用 / 警报声 / 烈度阈值 / 通知震级 / 全屏时长、6 位退出码。
- 查看电脑状态：在线状态、版本、辖区、天气与预警摘要、EEW / 官方台网在线状态、最新地震、全屏倒计时与自动结束剩余秒。
- 接收电脑推送的天气预警、本辖区全屏地震预警、其他辖区地震预警与全屏解除通知（系统通知）。
- 电脑全屏霸屏时，App 顶部显示红色应急卡片与实时 S 波倒计时；输入 6 位退出码即可远程解除（连续错误 5 次锁定 60 秒）。
- 「电脑端全屏测试」按钮（带二次确认）可让电脑立即进入 15 秒倒计时 / 30 秒自动结束的测试全屏；**电脑有人授课或使用时切勿触发**。
- 使用前台服务常驻（低优先级常驻通知 + PARTIAL_WAKE_LOCK），每 15 秒 MQTT 心跳保活，网络恢复 / 切换时立即重连；部分国产 ROM 需在系统设置中允许自启动、关闭电池优化以保持后台连接。

## 安全模型

- 20 位配对码 → `secret = SHA256("WeatherAlert-Remote-Key-v1|" + 配对码)`，`encKey = HMAC-SHA256(secret, "enc")`，频道 = `lower(hex(SHA256("WeatherAlert-Remote-Channel-v1|" + 配对码)))[0..20]`。
- 主题：`wa/v2/{channel}/state`（电脑状态，retained）、`cmd`（手机指令）、`evt`（电脑回复 / 推送事件）。
- 载荷：Base64(`[0x01][12 字节随机 nonce][AES-256-GCM 密文 + 16 字节 tag]`)，AAD 分别为 `wa-cmd-v2` / `wa-state-v2` / `wa-evt-v2`。
- 公共 Broker 无法读取或篡改消息；配对码即唯一密钥，请勿泄露。配对码泄露后可在电脑设置页点「重新生成」。
- 指令带 `id`（10 分钟去重）与 `ts`（与电脑时间偏差超过 5 分钟拒绝）。**首次使用请确认手机时间自动校准准确**。

## 目录结构

```
apk/
├─ AndroidManifest.xml
├─ res/                         字符串、主题、矢量图标
├─ src/com/wgrcn/weatheralert/remote/
│  ├─ RemoteCrypto.java         配对码派生 + AES-256-GCM（与电脑端逐字节一致）
│  ├─ MqttLite.java             无依赖 MQTT 3.1.1（TLS / 明文、QoS1、keepalive 45s、下行时间戳检测）
│  ├─ RemoteClient.java         连接循环、15 秒 PINGREQ 保活、半开连接检测、网络恢复即时重连、加解密与去重
│  ├─ RemoteService.java        前台服务、通知渠道、WakeLock、网络回调、状态缓存、最近事件持久化
│  ├─ MainActivity.java         原生控件界面（连接、全屏应急卡片、状态、推送、设置表单、测试）
│  └─ BootReceiver.java         开机后尝试恢复前台服务
├─ test/                        桌面 JVM 联调测试（ProtocolTest、KeepAliveTest、TlsProbe）
├─ WeatherAlert-Remote-v1.0.1.apk   已签名安装包
└─ WeatherAlertRemote.jks       签名密钥（PKCS12，别名 weatheralert，口令 WeatherAlert2026!）
```

## 构建方式（无需 Gradle / AndroidX）

构建环境需要 JDK 17、Android SDK `platforms;android-34` 与 `build-tools;34.0.0`（本机解压后的目录名为 `android-14`，`source.properties` 中 `Pkg.Revision=34.0.0`）。

```bash
SDK=$ANDROID_HOME; BT=$SDK/build-tools/34.0.0; AJ=$SDK/platforms/android-34/android.jar
mkdir -p out/gen out/classes out/dex
$BT/aapt2 compile --dir res -o out/res.zip
$BT/aapt2 link -I "$AJ" --manifest AndroidManifest.xml -o out/base.apk -R out/res.zip --java out/gen --auto-add-overlay
find src out/gen -name '*.java' > out/sources.txt
javac --release 8 -encoding UTF-8 -classpath "$AJ" -d out/classes @out/sources.txt
$BT/d8 --release --min-api 24 --lib "$AJ" --output out/dex $(find out/classes -name '*.class')
# 将 out/dex/classes.dex 以根目录路径加入 out/base.apk 得到 out/unaligned.apk
$BT/zipalign -f 4 out/unaligned.apk out/aligned.apk
$BT/apksigner sign --ks WeatherAlertRemote.jks --ks-key-alias weatheralert \
  --ks-pass 'pass:WeatherAlert2026!' --key-pass 'pass:WeatherAlert2026!' \
  --out WeatherAlert-Remote-v1.0.1.apk out/aligned.apk
```

> 注：`javac` 使用 `--release 8 -classpath android.jar` 而不是 `-bootclasspath android.jar`，否则 JDK 17 编译 lambda 时会因 Android 存根缺少 `LambdaMetafactory` 报错；d8 负责把 lambda 脱糖为 Android API 24 可用的字节码。

## 桌面 JVM 协议联调测试

`test/ProtocolTest.java` 直接复用 `RemoteCrypto` / `MqttLite` / `RemoteClient`，使用 `org.json` 与电脑端运行中的 v1.2.0 通过公共 Broker 通信：

```bash
javac --release 8 -cp json-20240303.jar -d out/test-classes \
  src/com/wgrcn/weatheralert/remote/{RemoteCrypto,MqttLite,RemoteClient}.java test/ProtocolTest.java
java -cp out/test-classes:json-20240303.jar ProtocolTest <20位配对码> <电脑日志中的频道>
```

测试内容：配对码派生频道与电脑日志一致、AES-GCM 加解密往返 / 错 AAD / 错密钥 / 篡改密文拒绝、接收并解密电脑状态（含 `locationProvince/locationCity/locationDistrict`）、`hello` 回复、`locations scope=all` 完整辖区树（34 省 / 386 市 / 3203 区县）、无全屏时 `unlock` 被安全拒绝、非法 `set` 被拒绝且不写配置、未知指令回复。联调时**不得发送会修改配置的有效 `set` 或 `test_fullscreen`**（除非确认电脑空闲）。

长连接稳定性测试（需保持 ≥ 90 秒以覆盖 67.5 秒 KeepAlive 超时点）：

```bash
javac --release 8 -cp json-20240303.jar -d out/test-classes \
  src/com/wgrcn/weatheralert/remote/{RemoteCrypto,MqttLite,RemoteClient}.java test/KeepAliveTest.java
java -cp out/test-classes:json-20240303.jar KeepAliveTest <20位配对码> 100
```

通过条件：`connects=1 disconnects=0` 且持续收到电脑状态（约每秒 1 条）。v1.0.1 实测 101 秒：`connects=1 disconnects=0 states=127 connectedAtEnd=true`。v1.0.0（无心跳）会在约 67.5 秒被 Broker 断开并重连，因此会失败。

桌面 JVM 若处于会替换 TLS 证书的代理环境中，`TlsProbe` 可能因系统信任库不含代理根证书而回退 1883（应用层仍为 AES-256-GCM）；真实 Android 手机使用系统 CA 通常可正常 TLS 8883。

## 已知限制

- 本构建环境无 Android 真机 / 模拟器，APK 已通过 `aapt2 dump badging`、`apksigner verify`（v2/v3 签名有效）与桌面 JVM 协议联调，但**未在真机上实测**通知弹出、后台保活、开机恢复与远程解除。
- 某些国产 ROM 会限制后台前台服务或拦截通知，需手动允许自启动、关闭电池优化，并将通知权限设为允许。
- 仅支持 Android 7.0 及以上；iOS 无法安装 APK，无 iOS 版本。
- 公共 Broker `broker.emqx.io` 不保证可用性；断线时手机会自动重连，状态超过 15 秒未更新则提示电脑可能离线。