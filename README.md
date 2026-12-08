# Miliu

**Miliu** is a native macOS app that finds video / audio / image resources on a web page
and downloads them at the quality you pick. It is written in Objective-C + AppKit, merges
static HTML analysis with real WebKit rendering, parses HLS (m3u8) / DASH manifests,
supports resumable downloads, batch probing of multiple URLs in one paste, six quality
tiers up to 2160p, and merges HLS segments with a bundled ffmpeg.
Requires macOS 13+. Build with `bash scripts/build.sh` → `build/Miliu.app` (universal).

*Keywords: macOS media downloader · web page resource discovery · HLS / m3u8 · DASH ·
WebKit · ffmpeg · Objective-C · AppKit.*

## 项目简介

macOS 原生（Objective-C + AppKit）桌面应用：输入一个网址，探测该页面里的视频 / 音频 / 图片资源，
选择画质档位后下载到本地。

## Windows 版（Rip）

同一工具的 Windows 原生移植，位于 [`windows/`](windows/) 子目录，显示名 **Rip**（R 大写、ip 小写），
技术栈 **WPF + WebView2**（动态腿用真实 Edge 渲染，与 Mac 版 WebKit 腿同语义）：

- **探测**：静态扫描 + WebView2 动态渲染双腿并行；同视频多画质聚合为一行（档位下拉选择）；
  页面广告 / 推广杂物自动过滤（第三方无档位行，安全阀防误杀外链正片）。
- **缩略图**：全链并发竞速抽帧（典型 3-4 秒出图）+ 极简进度条（条 + 百分比）+ 磁盘缓存（复探秒出）。
- **下载**：直链多连接 + HLS 分片流式，随包 ffmpeg 合流（含 AES-128）；性能档（标准 = 20 连接 / 省电 = 2 连接）。
- **预览**：直链同样走 ffmpeg 抽前 10 秒本地样本播放（绕开 MediaElement 带不了 Referer/UA 的限制），预览窗关闭即删临时样本。
- **安装**：`Rip-Setup-v*.exe`（Inno Setup；自包含 .NET 运行时与 ffmpeg，**内置 WebView2 引导器**——系统缺失时安装期静默联网补装，一般新机开箱即用）。
- **构建**：`dotnet build Miliu/Miliu.csproj`（Debug 出 `Miliu.exe`、Release 出 `Rip.exe`）；安装包入口 `tools/build-installer.ps1`（版本号自动从 `version.txt` 取）。
- **测试**：全量回归 6 套件 221 断言（`scripts/run-regression.ps1`）+ `qftest` 17 断言（画质判据与杂物过滤）+ `thumbtest -rate` / `prevtest` 真实链路取证。
- **版本号**：与 Mac 版同一规则 `v<代码行数>.<fixRound>`，构建期自动统计并写入 exe 文件属性。
- 与 Mac 版的功能对照矩阵（含已登记差异与测试覆盖）见 [`windows/docs/PARITY-MATRIX.md`](windows/docs/PARITY-MATRIX.md)。

## 界面截图

| 主界面 | 设置页 |
| :---: | :---: |
| ![主界面](docs/screenshots/home.png) | ![设置页](docs/screenshots/settings.png) |

## 功能特性

- **真实网址探测**：静态 HTML 分析与真实 WebKit 动态渲染合并（`RDHybridPageProbe`），
  支持子页面链接提取、HLS / DASH manifest 解析、脚本内直链分析。
- **批量探测**：输入框一次粘贴多个网址（换行或空格分隔，最多 20 个）即自动排队串行探测，
  结果按资源身份跨网址去重、聚合到同一列表；Esc 取消整批并保留已完成结果。
- **结果列表**：多页面探测（`MultiPageResourceProbe` / `ResourceDiscoveryCoordinator`），
  结果按「视频 / 图片」分类，可切换只显示视频或只显示图片；列表行摘要跟随所选画质档位。
- **画质选择**：详情区提供画质档位下拉（360p / 480p / 720p / 1080p / 1440p / 2160p 六档，
  按实际存在的档位生成），档位与资源一一对应；videojs / jwplayer 站点的播放器画质表
  会被一并采集。
- **资源详情面板**：完整标题（多行显示、不省略）、时长 / 来源 / 下载直链等字段、
  缩略图及其生成进度（`RDThumbnailGenerator`）。
- **在线预览**：详情区「预览」按钮直接流式播放所选资源（AVPlayer，不落盘）；
  直链（mp4 / mov / m4a 等）与 HLS（含 AES-128 加密流）可播，多档位 HLS 播放所选画质
  （改写 master 只留所选变体）；所有请求带来源页 Referer 并经 URL 安全策略事前校验；
  DRM / DASH / WebM 等不支持的格式给出可读理由。
- **下载管理**：多任务下载（`DownloadManager`）、断点与完整性校验（`DownloadStore`）、
  自适应传输调度（`AdaptiveTransferScheduler`）、HLS 分片流式下载（`RDStreamDownloadTask`），
  分片流由随包的 ffmpeg 合流；入队前按「本批在途总量 + 保底水位」预检目标卷剩余空间。
- **下载列表**：与主界面同窗口的独立页面（非独立面板），含「全部 / 下载中 / 已成功 / 已失败」
  四个筛选态、进度条与指标文字。
- **统一日志**：`RDLog` 统一日志组件（分级写入、轮转、崩溃处理、诊断导出），
  设置页「日志与诊断」可直接打开日志文件。
- **设置页**：左右栏比例三档（左 3:右 7 / 左 2:右 8 / 左 2.5:右 7.5，写入偏好）、
  只显示视频 / 只显示图片、探测模式（当前页 / 总站）、下载位置（常驻显示实际生效路径）、
  下载性能（省电 / 标准）、日志与诊断；右下角显示当前版本号。

## 系统要求

- macOS 13.0 或更高版本（`LSMinimumSystemVersion` = 13.0）
- Xcode Command Line Tools（提供 `clang` / `xcrun` / `codesign`），无需完整 Xcode 工程

## 构建方式

```bash
bash scripts/build.sh
```

- 产物：`build/Miliu.app`（universal：arm64 + x86_64，ad-hoc 或本机开发者身份签名）
- 构建日志会打印且仅打印这三行版本信息：

  ```
  CODE_LINES=<src/ 代码总行数>
  FIX_ROUND=<修复轮数>
  DISPLAY_VERSION=v<CODE_LINES>.<FIX_ROUND>
  ```

- `scripts/build.sh` 是唯一构建入口，普通构建**不会**改变修复轮数（可反复执行）。
- 正式发布入口是 `bash scripts/build-release.sh --release-fix`，仅在用户确认「完成一轮修复并产出
  可安装版本」时使用；细节见 `AGENTS.md`。
- `src/Packaging/Info.plist` 中的 `CFBundleShortVersionString` 与 `CFBundleVersion`
  由构建脚本按上面的版本号写入，版本号不在界面代码里硬编码。

## 运行验收与测试

[tests/Tests](<tests/Tests/>) 下现有 **53 个**可独立调用的 `.sh` 验收入口（包括组合回归与变异验证；[run-suites.sh](<tests/Tests/run-suites.sh>) 是跑器，不计入），全部用 `bash` 执行。入口数量不等于彼此不重叠的测试集合，也不表示每项都适合离线或无窗口执行。
下表按主题归类，不是全部单列——未在此表的入口可直接 `ls tests/Tests/*.sh` 查看：

| 脚本 | 覆盖内容 |
| --- | --- |
| `version.sh` | 版本号规则专项验收（规则文件、行数/轮数一致性、默认构建不递增等） |
| `repair.sh` | 修复轮综合验收（生产类聚焦断言） |
| `verify.sh` | 已移除功能的回归防护（源码与产物中不得再出现历史控件与逻辑） |
| `ui-experience.sh` | UI 体验专项（分栏比例 / 探测状态文案 / 详情标题 / 设置页稳定） |
| `unified-presentation.sh` | 统一呈现与画质变动刷新 |
| `rdlog.sh` | 统一日志（RDLog）回归 |
| `download-integrity.sh` | 下载完整性（143 字节事故回归） |
| `download-e2e.sh` | 受控本地下载的行级验收 |
| `download-page.sh` / `download-list-ui.sh` | 下载列表页面与筛选态界面回归 |
| `real-site.sh` | 真实网址现场复现/验收（真实网络，手动运行） |
| `real-webkit-redirect.sh` / `redirect-policy.sh` | 重定向策略与真实 WebKit 跳转；Referer 三档策略（仅域名/完整地址/不发送） |
| `body-scan.sh` / `websocket-scan.sh` | 注入脚本发现面：接口响应体 JSON 扫描、WebSocket 帧解析（文本/JSON/ArrayBuffer、长度闸、故障隔离） |
| `pagination-styles.sh` | 总站翻页多形态自适应（`?page=` / `/page/N` / `_pN` / `index_N.html` 等）与零回归 |
| `dns-bound.sh` / `peer-binding-unit.sh` | DNS 绑定与传输对端绑定 |
| `thumbnail.sh` / `display-matrix.sh` / `streaming-group.sh` | 缩略图、显示矩阵、流式页面回归 |
| `fix-chain.sh` / `user-feedback.sh` | 历史修复链与用户反馈项回归 |
| `audit.sh` / `bug16.sh` | 生产源码审计（ASan 下运行 AuditChecks）与 Bug16 聚焦回归 |
| `external-scripts.sh` / `performance-smoke.sh` | 外部脚本调用与性能冒烟 |
| `adaptive-transport.sh` / `curl-proxy.sh` | Cloudflare 指纹拦截的 curl 回退栈、系统代理参数组装 |
| [curl-privacy.sh](<tests/Tests/curl-privacy.sh>) / [curl-privacy-mutations.sh](<tests/Tests/curl-privacy-mutations.sh>) | curl 认证边界（native-only 内存标记、敏感头含空值、接受时快照、同步取消/重入）与匿名逐跳 Referer 四档；纯假 native/DNS/curl，无窗口无外网；三项隔离生产源码变异 |
| `tls-trust.sh` / `tls-trust-real-site.sh` | 证书吊销窄容错（纯逻辑 37 项 + 真实被吊销站点端到端） |
| `proxy-fakeip.sh` | 系统代理 fake-ip（198.18/15）放行与危险网段仍拒 |
| `aes-encryption.sh` | HLS AES-128 加密流（显式/隐式 IV、密钥轮换、METHOD=NONE 不误报） |
| `media-discovery.sh` | 抓取面专项（og:video、JSON-LD、全文兜底、同族画质聚合） |
| `segment-filter.sh` | HLS/DASH 分片收口（一个视频不得被拆成几十个碎片；整段 .ts 直链必须保留） |
| [preview-playback.sh](<tests/Tests/preview-playback.sh>) | 生产预览控制器守卫 + 无窗口、静音真实 AVPlayer 解码；端到端需带编码器完整版 ffmpeg，缺失记 ENVIRONMENT / exit 78，不冒充通过 |
| [phase-one.sh](<tests/Tests/phase-one.sh>) / [failure-precision.sh](<tests/Tests/failure-precision.sh>) / [preview-lifecycle.sh](<tests/Tests/preview-lifecycle.sh>) | WAL 损坏尾部恢复、预览来源策略、精确诊断、异步取消/迟到回调；不创建真实播放器或窗口 |
| [stage12-regression.sh](<tests/Tests/stage12-regression.sh>) / [stage12-mutations.sh](<tests/Tests/stage12-mutations.sh>) | 前两阶段串行集中回归 / 隔离生产源码副本变异验证（不会变异工作源码） |
| [suite-runner.sh](<tests/Tests/suite-runner.sh>) | 跑器四态、严格模式、信号/冲突状态及完整日志的临时仓库回归 |
| [build-signing-fallback.sh](<tests/Tests/build-signing-fallback.sh>) | 无签名身份时的 ad-hoc fallback：直接提取真实构建脚本片段，4 项检查；仅替换签名边界，不访问真实钥匙串 |
| `metadata-recovery.sh` | 标题/封面防退化与恢复接线 |
| `cookie-import.sh` / `cdp-cookie-import.sh` | 浏览器登录态导入（v10 解密纯函数 / CDP 自动化） |
| `pagination-zero-regression.sh` | 翻页改造的零回归对照（旧实现原文 vs 新实现逐字比对，基线钉死在第 43 轮提交） |
| `retry-after.sh` | 429/503 的 Retry-After 退避策略 |
| [run-suites.sh](<tests/Tests/run-suites.sh>) | 串行运行选定套件；`bash tests/Tests/run-suites.sh [--strict] <suite>...` |

**结果契约：** 新套件输出 `TEST_RESULT stage=<name> status=PASS|FAIL|SKIP|ENVIRONMENT reason=...`；完整通过、失败、主动跳过、环境不足分别退出 `0 / 1 / 77 / 78`。旧脚本过渡识别明确的 `SKIP:` / `FAIL:` 行（可带标准 NSLog 时间戳），不把任意夹具文字当结果。状态矛盾、未知退出码、缺失脚本和实际失败一律记 FAIL。

普通跑器模式可在环境不足后继续，但最终输出 `COMPLETED_WITH_SKIPS`，不会输出 `ALL SUITES PASSED`；`--strict` 对任何被请求但未完整通过的套件返回非零，不把环境不足混称产品断言失败。只选择实际获准运行的套件；不要因为严格模式而自动启动 UI/联网套件。完整日志按每次运行独立目录保留在 [suite-logs](<build/suite-logs/>)，同名顶层日志仅作最新别名。

```bash
# 无窗口、无外网的集中回归
bash tests/Tests/run-suites.sh --strict suite-runner stage12-regression
# 真实无窗口/静音解码；缺可编码 ffmpeg 时准确报告环境不足
bash tests/Tests/run-suites.sh --strict preview-playback
```

**这些脚本必须串行执行，不能并行。** 其中 `repair.sh`、`ui-experience.sh`、`version.sh` 以及
`build/settings-probe/probe.sh` 在开始时会各自重跑 `scripts/generate-version.sh`，
覆写同一个生成文件 `build/generated/RDGeneratedVersion.h`；并行运行会互相踩踏，导致
版本头内容与正在编译的源码不一致，出现难以复现的失败。一条跑完再跑下一条。

`build/` 下另有本项目自有的取证工具（`settings-probe/`、`ui-probe/`、`detail-probe/`），
用法见 `build/TOOLS.md`。这些工具脚本用 `REPO="$(cd "$(dirname "$0")/../.." && pwd)"`
反推仓库根，不依赖任何本机绝对路径。

本轮所选回归、完整 ad-hoc 构建及未覆盖范围见[最终补充验收](<docs/AI-Reports/密流构建fallback修复与最终补充验收-20261110.md>)；上述 53 个入口并非本轮全部运行。

## 版本号规则

版本号固定为 `v<src/ 代码总行数>.<修复轮数>`（首字符是小写 `v`），例如 `v24400.11`。

- 代码总行数由 `python3 scripts/count-code-lines.py` 统计，不允许人工填写。
- 修复轮数是项目历史事实，唯一来源是根目录 `PROJECT_VERSION.json` 的 `fixRound`，任何 AI
  或开发者都无权递增；只有 `--release-fix` 在构建成功后才递增一次。
- 版本号需同时出现在：设置页右下角版本控件、bundle `Info.plist`、构建日志。

完整规则与实施细则见 [`AGENTS.md`](AGENTS.md)（项目永久规则）。

## 目录结构

| 目录 | 作用 |
| --- | --- |
| `src/` | 应用源码。`App/` 主控制器与窗口、`Features/ResourceDetector/` 探测、`Features/ResourceDownload/` 下载、`Shared/` 基础设施与自绘 UI、`Packaging/Info.plist` |
| `tests/` | 自动化验收脚本与测试源码（`tests/Tests/`），含夹具服务器与 FFI 无关的纯脚本用例 |
| `scripts/` | 构建与版本辅助脚本：`build.sh`（唯一构建入口）、`build-release.sh`、`generate-version.sh`、`count-code-lines.py` 等 |
| `resources/` | 运行所需资源：应用图标、图形资源，以及 `MediaTools/` 下的预编译 ffmpeg |
| `third_party/` | 第三方组件源码：`ThirdParty/ffmpeg/`（ffmpeg 源码包与构建脚本） |
| `build/` | 构建产物目录（已被 `.gitignore` 忽略）。仅 `build/TOOLS.md` 与 `build/{settings,ui}-probe/` 下的工具源码例外，用 `git add -f` 纳入版本库 |
| `outputs/`、`work/`、`tmp/` | 本地报告、整理过程与临时文件，不纳入版本库 |

界面为纯代码构建（无 xib / storyboard）。布局以手工 frame 计算为主，
列表行 `ResourceResultRowView`、玻璃容器 `GlassSurfaceView`、顶栏 `ZZTopNavigationView`
等少数视图使用 Auto Layout 约束。

## 第三方组件与许可

- **ffmpeg 8.0**：`third_party/ThirdParty/ffmpeg/` 内含官方源码包 `ffmpeg-8.0.tar.xz`
  与构建脚本 `build.sh`；`resources/Resources/MediaTools/ffmpeg` 是由该源码包构建出的
  arm64 + x86_64 通用可执行文件（未修改源码，关闭了网络协议与自动探测）。
- 许可：**LGPL version 2.1 or later**。许可文本见
  `resources/Resources/MediaTools/COPYING.LGPLv2.1`，来源与校验信息见同目录 `NOTICE.txt`。
- 该二进制仅用于把 HLS 分片合流成 MP4 等本地操作，不对外提供 ffmpeg 的公开接口。

## 许可证

本项目使用 **MIT License**：允许使用、复制、修改和分发，但需保留版权声明与许可证文本。
协议全文见 [`LICENSE`](LICENSE)。

注意：MIT 仅覆盖本项目自身代码；`third_party/` 下的 ffmpeg 源码包与
`resources/Resources/MediaTools/ffmpeg` 二进制仍遵循 LGPL v2.1+，见上一节。

## 已知限制

- **历史修复清单中有 14 项仅改动代码、尚未取得运行时验证证据**。这些项的结论来自静态改动与
  编译通过，**不等于**已通过运行时验收；如需采信，请按上一节的脚本自行复跑。
- 测试脚本**必须串行**执行（原因见「运行验收与测试」一节），并行会因共享生成头而互相踩踏。
- 探测与下载依赖真实网络与目标站点结构；站点改版或反爬策略变化可能导致探测结果变化，
  此类失败不代表程序缺陷。
- 构建产物为本机签名（或 ad-hoc 签名），**未做 Apple 公证**，在其他机器首次打开时
  可能需要在「系统设置 → 隐私与安全性」中手动放行。
- 界面布局为手工 frame 与少量 Auto Layout 混用，最小窗口尺寸（内容区 760×438）下的
  几何回归由 `build/settings-probe/` 与 `build/ui-probe/` 的探针脚本保障，未纳入自动化门禁。
