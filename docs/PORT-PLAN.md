# Miliu（觅流）Windows 版移植规划

> 依据：Mac 版 `D:\Projects\miliu`（v30140.48，HEAD bf660848）。
> 规则沿用 Mac 版 `AGENTS.md`：版本号 `v<代码总行数>.<修复轮数>`；fixRound 属于项目历史事实，
> Windows 版从 Mac 版当前 `fixRound=48` 继续计数，不重置、不猜测。
> 中文名统一：**觅流**。

## 0. 目标与验收口径

- 功能依旧在：Mac 版功能清单逐项在 Windows 版可复现。
- 边界依旧在：URLPolicy/IPAddressPolicy/TLS 信任/隐私策略/失败诊断等安全边界行为一致。
- 一致性误差 ≤ 5%：以「Mac 版测试套件断言语义」为基准，Windows 版等价断言套件的
  通过率 ≥ 95%，且**边界类断言（URL 安全、TLS、隐私、WAL 完整性）必须 100% 通过**，
  不允许边界项落入 5% 容差。

## 1. 技术选型

| 层 | Mac 版 | Windows 版 |
|---|---|---|
| UI | AppKit（纯代码） | WPF（纯代码 XAML 最小化，MVVM） |
| 动态渲染腿 | WebKit（WKWebView） | WebView2（本机 Runtime 158.0.4370.45 已装） |
| 静态解析腿 | StaticHTMLDiscoveryPageProbe | C# HtmlAgilityPack / 正则同构移植 |
| HTTP 客户端 | NSURLSession + curl 回退栈 | HttpClient + 系统 `C:\Windows\System32\curl.exe` 回退栈（8.13.0） |
| 合流/转封装 | 随包 ffmpeg（LGPL，源码在 third_party） | 随包 `ffmpeg.exe`（LGPL 构建，放 tools/） |
| 预览 | AVPlayer + 环回钉选清单 | WebView2 hls.js / MediaElement 直链；HLS AES-128 走 ffmpeg 解码预览 |
| 日志 | RDLog（分级/轮转/诊断导出） | C# 移植，同格式文件布局 |
| 偏好 | NSUserDefaults 语义 | `%LOCALAPPDATA%\Miliu\prefs.json`（语义同构） |
| 队列恢复 | RDQueueWAL JSON 行 | 同一 WAL 格式 C# 移植（与 Mac 版字段一致） |

## 2. 组件映射（源码级）

| Mac 源 | 行数 | Windows 目标 | 移植方式 |
|---|---|---|---|
| `ResourceDetectorApp.m` | 4143 | `App/MainWindow` + `AppController` | 重写（UI 语义 1:1：双栏、探测页、下载页、设置页、版本控件右下角） |
| `WebProbe.m` | 1746 | `Probe/DynamicProbe`（WebView2） | 重写：ExecuteScript 注入 + DevTools 协议抓网络帧（含 WebSocket） |
| `StaticHTMLDiscoveryPageProbe.m` | 957 | `Probe/StaticProbe` | 同构移植（og:video、JSON-LD、脚本直链、全文兜底） |
| `SubpageLinkExtractor.m` | 473 | `Probe/SubpageLinkExtractor` | 同构移植 |
| `RDManifestParser.m`（HLS/DASH） | 203 | `Media/ManifestParser` | 同构移植（METHOD/KEYFORMAT 双条件判定、METHOD=NONE 不误报） |
| `RDQualityTier.m`（360p–2160p 六档） | 227 | `Media/QualityTier` | 同构移植 |
| `URLPolicy.m` + `IPAddressPolicy.m` | 296 | `Policy/UrlPolicy` + `IpPolicy` | **逐字移植**（含 fake-ip 198.18.0/15 放行、保留段拦截） |
| `RDTLSTrust`（证书吊销窄容错） | 370 | `Policy/TlsTrust` | 同构移植（Schannel 差异记录在案） |
| `DownloadManager.m` | 3266 | `Download/DownloadManager` | 同构移植（断点/完整性/多连接 20 上限/空间预检） |
| `RDQueueWAL.m` / `RDStreamDownloadTask.m` | 476 | `Download/QueueWal` + `StreamTask` | 同构移植（WAL 行格式与 Mac 版兼容） |
| `RDFailureDiagnosis.m`（7 类原因+单一 remedy） | 133 | `Download/FailureDiagnosis` | 逐字移植 |
| `RDImageWrapperStripper.m`（分片图片外壳） | 67 | `Download/ImageWrapperStripper` | 逐字移植（PNG IEND / JPEG FFD9 判据） |
| `RDMetadataService.m` / 翻译 / 封面恢复 | ~1600 | `Metadata/*` | 分批移植 |
| `RDLog.m` | 643 | `Infra/RdLog` | 同构移植 |
| `RDBrowserCookieImporter` / `RDcdpCookieImporter` | 597 | `Infra/CookieImport` | CDP 走 WebView2；浏览器 cookie 解密按 Windows 版 Chrome/Edge 机制重实现 |
| `RDCurlHopper` / `RDCurlFallbackBackend` / `RDAdaptiveTransport` | 721 | `Infra/CurlFallback` | 同构移植（socks5h 语义、Referer 四档） |
| `PreferencesStore.m` | 195 | `Infra/Prefs` | 同构移植（三档分栏、探测模式、下载位置、性能档） |

## 3. 测试策略（对应 Mac 版 55 个 .sh 套件）

- **可纯逻辑移植的**：aes-encryption、media-discovery、segment-filter、queue-wal、
  failure-precision、pagination-styles、proxy-fakeip、curl-privacy、redirect-policy、
  dns-bound、version、rdlog、tls-trust(37 项纯逻辑)…→ C# 测试（xUnit 或自写 runner，
  输出对齐 Mac 版契约：`TEST_RESULT stage=<name> status=PASS|FAIL|SKIP|ENVIRONMENT`，
  退出码 0/1/77/78）。
- **UI/几何类**（settings-probe、ui-probe、download-list-ui）：WPF 自动化
  （UIAutomation 探针 + 截屏比对），覆盖右下角版本控件、最小窗口 760×438 等价约束。
- **真网站类**（real-site、tls-trust-real-site、preview-playback 端到端）：手动/按需，
  selfcheck 离线自检先行。
- **套件跑器**：`tests/run-suites.ps1 --strict <suite>...`，串行执行，语义对齐 Mac 版。

## 4. 里程碑

1. M0 骨架：WPF 工程 + WebView2 探针 PoC（单 URL 探测出视频直链）。
2. M1 探测链：静态腿 + 动态腿合并、HLS/DASH 解析、画质六档、批量探测。
3. M2 下载链：直链+HLS 分片下载、断点、WAL、ffmpeg 合流、失败诊断。
4. M3 边界链：URLPolicy/IP/TLS/隐私/日志 全量移植与专项测试。
5. M4 UI 补齐：设置页、下载列表页、预览、详情面板、版本号链路。
6. M5 验收：全量等价套件跑绿 + 真实站点抽测，出具一致性报告（误差 ≤5%）。

## 5. 纪律

- 不动 Mac 版仓库内容；Windows 版独立目录独立 git（未经允许不 push）。
- ffmpeg Windows 二进制只取 LGPL 构建并保留 COPYING.LGPLv2.1 与 NOTICE。
- 每完成一个组件：先移植 → 再写等价断言 → 变异验证（改坏一处必须让套件变红）。
