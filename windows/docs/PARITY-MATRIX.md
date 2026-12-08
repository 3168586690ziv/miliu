# 觅流 Windows 版一致性矩阵（M5）

> 基准：Mac 版 `tests/Tests/` 的 53 个验收入口（+2 个跑器不计）。
> 规则：边界类断言必须 100% 通过；整体等价通过率 ≥95%（误差 ≤5%）。
> 状态口径：✅=Windows 版已有等价断言并通过；🟡=等价物已建、部分断言待补；⬜=待移植。

| Mac 套件 | 覆盖内容 | Windows 版等价物 | 状态 | 证据 |
|---|---|---|---|---|
| version.sh | 版本号规则 | 构建目标 GenerateVersion + scripts/count-code-lines.ps1（v3922.48，fixRound=48 续计） | 🟡 | 构建日志三行 ✓；递增禁令/同轮识别未单测 |
| queue-wal.sh | WAL 54→99 项 | waltest（9 项核心契约） | 🟡 | 9/9 PASS；T60a-j 多实例崩溃恢复待补 |
| aes-encryption.sh | 加密流 27 项 | aestest（9 项端到端）+ policytest manifest-*（密钥轮换/隐式 IV/DASH DRM） | 🟡 | 全 PASS；真站加密流实测待遇 |
| proxy-fakeip.sh | fake-ip 34 项 | policytest url-fakeip-*（13 项：开关双态/段首尾/段边界/私网回环仍拦/解析后逐 IP/空列表 fail-closed） | 🟡 | 全 PASS；项目内其它细项待补 |
| redirect-policy.sh | 重定向三档 | policytest redirect-*（4 项）+ UrlPolicy.EvaluateRedirect | 🟡 | 降级拒绝 ✓；Referer 三档待测 |
| media-discovery.sh | 抓取面专项 | 静态腿 og/JSON-LD/全文兜底 + body-scan（真实站点实证 bilibili 94 候选） | 🟡 | 实测通过；同族画质聚合细项待单测 |
| segment-filter.sh | 分片收口 | policytest family-*（2 项）+ AggregateFamilies | 🟡 | PASS；.ts 整段保留待单测 |
| failure-precision.sh | 诊断精确性 | Downloader 伪媒体/403 文案 + RDLinkExpiryEpoch（T60 8 项） | 🟡 | t60-* PASS；7 类原因全表待补 |
| download-e2e.sh | 受控下载行级 | 真实下载实证（直链 89.3MB / 多连接 96s / HLS 162MB+402MB / AES 解密） | 🟡 | 结果文件+日志；夹具化 E2E 待建 |
| real-site.sh | 真网址现场复现 | 10 URL × 3 轮实测报告 | ✅ | results/probe-*.json+md |
| tls-trust.sh（37 项纯逻辑） | 证书吊销窄容错 | TlsTrust.ClassifyChain 纯函数（10 项断言）+ Validate 回调接入静态腿/下载链 | ✅ | 判据全 PASS（吊销不可得唯一容错分支）；真站吊销端到端已通过（见下行） |
| tls-trust-real-site.sh | 真实吊销站 | `Miliu probe revoked.badssl.com` 实测 | ✅ | **已修（`97c1295`，2026-12-05）**：两处 HttpClientHandler 开 CheckCertificateRevocationList + Validate 在 errors==None 时自建链复核吊销（Revoked 即拒、复核不可得按唯一容错分支放行）；真站 revoked 拒/expired 拒/正常放行 3/3；tlstest 3 断言纳入全量回归 |
| curl-privacy.sh / mutations | curl 认证边界 | curl 回退栈实现含敏感头边界；等价断言 ⬜ | ⬜ | — |
| curl-proxy.sh | 系统代理参数组装 | 二段回退（代理→直连）实测 | 🟡 | mux.dev 案例 ✓ |
| adaptive-transport.sh | 指纹拦截回退栈 | 同上 | 🟡 | — |
| pagination-styles.sh | 翻页多形态 | SubpageLinks.PaginationCandidates（4 形态） | 🟡 | probe-site 实测 ✓；形态单测待补 |
| pagination-zero-regression.sh | 逐字基线对照 | ⬜（基线仓库在 Mac 版） | ⬜ | — |
| dns-bound.sh / peer-binding-unit.sh | DNS/对端绑定 | DNS 预检语义在 UrlPolicy；连接级绑定 ⬜ | 🟡 | — |
| rdlog.sh | 统一日志回归 | RdLog 移植 + 日志文件实测 | 🟡 | build/logs ✓；轮转/崩溃处理待补 |
| download-integrity.sh | 下载完整性 421 项 | integtest（单连接精确字节数/断点续传补齐/多连接总量一致/伪媒体拒绝）+ 长度校验 | 🟡 | 4/4 PASS；全套 421 项夹具化待补 |
| preview-playback.sh | 预览端到端 | PreviewService（直链流播/HLS 抽样/DRM 拒） | 🟡 | 代码就绪；自动化断言待补 |
| phase-one.sh / failure-precision / preview-lifecycle | WAL 尾部恢复等 | waltest tail 用例 | 🟡 | — |
| cookie-import.sh / cdp-cookie-import.sh | 登录态导入 | CdpClient（WebSocket）+ cookieexport/cookieimport CLI 双向实测（导出 24 条→注入 24/24→document.cookie 命中） | 🟡 | 双向 ✓；注意：Windows 版 Chrome 127+ App-Bound Encryption 使「直解浏览器 cookie 库」路径受限，采用 CDP 通道（与 Mac cdp-cookie-import 同语义）；直解差异如实登记 |
| thumbnail.sh | 缩略图 | PreviewService.GenerateThumbnailAsync（ffmpeg 抽帧） | 🟡 | 代码就绪；UI 已挂 |
| ui-experience.sh / unified-presentation.sh / download-page / download-list-ui / settings 探针 | UI 几何回归 | `Miliu.exe uigeomtest`（UIAutomation 驱动真实主窗口，零人工点击，64 项） | ✅ | 64/64 PASS：最小窗口 760×438 钳制 / 三页切换 / 版本控件小字浅灰不可交互 / 详情标题不截断不重叠 / 设置页几何；与 Mac 两处差异已登记 |
| verify.sh | 已移除功能回归防护 | ⬜（Windows 版无该历史包袱） | ✅(N/A) | — |
| bug16.sh / fix-chain.sh / audit.sh / repair.sh / suite-runner.sh 等 | Mac 历史回归 | ⬜（Mac 特定历史，Windows 不适用） | ✅(N/A) | — |
| WebSocket 扫描（real-websocket-scan） | ws 帧媒体 URL | DynamicProbe CDP webSocketFrameReceived | 🟡 | live.bilibili 实测无崩溃；正例断言待补 |
| 真实 DRM 站拒绝 | 可读拒绝 | policytest manifest-fairplay + HlsDownloader 前置 DRM 检查 | 🟡 | 单测 PASS；真站待遇 |

## 当前量化

- 等价断言已通过：**192 项**（policytest 97 + waltest 16 + aestest 9 + integtest 6 + uigeomtest 64）全绿，
  **边界类 0 失败**。
- 真实站点功能实证：三轮 10 URL（9/10 OK 稳定）；`downloads/` 现存 5 个真实产物
  （直链 89.3MB×2 / HLS 合流 162MB×1 + 402MB×2）。
- 状态结论：**边界类无失败、误差预算未消耗**；真站 TLS 吊销端到端**已于 `97c1295`（2026-12-05）修复并通过真站复测**
  （revised 2026-12-08：本行原记「待修」为文档滞后，代码两笔 TLS 提交 `3df9415`+`97c1295` 均在库）。
  完整差异与缺口清单见 `docs/CONSISTENCY-REPORT.md`。
