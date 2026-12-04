# 觅流 Windows 版 · 3000 站真实抓取实测报告

> 状态：**批次进行中**。本报告的方法与执行环境章节先行定稿；结果章节在全量 3000 站跑完后按最终数据填写，中间读数一律不作结论（汇总文件已带护栏）。

## 一、目标与口径（用户确认，2026-12-05）

1. 站点数 ≥3000：Tranco daily top-1m 榜单中的唯一主域名，自前向后取满；每站探 1 个代表页（先 https://<域名>/，抓取层失败回退 http://<域名>/，记录实际生效协议）。
2. 三类互斥结果：成功 = 拿到页面且媒体候选 ≥1；抓取层失败 = 静态腿与动态腿都没拿到页面（连接/超时/DNS/TLS/最终 HTTP 4xx·5xx/策略 BLOCKED/解析异常）；无候选 = 拿到页面但候选 =0。
3. 候选口径：沿用程序现有 MediaExt 定义（视频/清单/音频/图片扩展名），不新造标准。
4. 两个失败率（分母均为站点总数）：抓取层失败率、无候选率，均要求 ≤5%。
5. 不改口径、不剔除难站、不把失败改判为成功；任一不达标如实报告。

## 二、执行环境

- OS：Windows 10.0.19045 x64；.NET SDK/Runtime 10.0.404（D:\Tools\dotnet）。
- WebView2：1.0.4370.26，离屏动态腿，全程静音；4 个独立 profile 目录（wv2-w1..w4）并发隔离。
- 程序版本：v4902.48（构建期 count-code-lines.ps1 生成，fixRound=48 续计，未重置）。
- **版本号口径修正登记（2026-12-05）**：count-code-lines.ps1 此前存在两个缺陷——① PROJECT_VERSION.json 无 BOM，PS 5.1 按 GBK 误读导致 ConvertFrom-Json 失败、fixRound 为空（版本号曾写成残缺的 "v4446."）；② 计数用 Measure-Object -Line（不数空行）且 GBK 误读会吞行边界，偏离脚本声明的「物理行数（含空行注释）」与 Mac 版 count-code-lines.py 的字节级语义。本轮修复为字节级物理行数 + 显式 UTF-8 读 fixRound + 解析失败即终止构建。历史版本号（v3922.48 / v4709.48）系缺陷状态下生成，跨口径不可比，特此登记。
- 网络：进程级代理 MILIU_PROXY=http://127.0.0.1:7897，经 HttpClient（代理参数）/curl 回退栈（-x）/WebView2（--proxy-server）三层注入；**未修改系统代理设置**。已实测直连 google/facebook/wikipedia 不通、经该代理可达，故采用进程级代理。
- 榜单：Tranco daily top-1m（2026-12-05 下载，build/sitelist/top-1m.csv，100 万行），取前 3000 个唯一主域名分 4 片（各 750）。
- 关键程序支撑：ProbeResult 增加 StaticOk/DynamicOk 分类字段；DynamicProbe profile 可配置；probebatch CLI（读清单/断点续跑/增量 JSONL/https→http 回退）；断点续跑路径已实测验证（预置 2 条记录 + 3 域名清单 → 正确跳过已完成项）。

## 三、方法

- 命令：Miliu.exe probebatch --list <分片> --out <jsonl>。逐站：探测 → 三类结果判定 → 增量 JSONL（域名/协议/结果/候选数/双腿状态/finalUrl/原因/原始错误/耗时/时间戳）→ 启动时按已记录域名跳过。
- 双腿：静态腿（HttpClient 逐跳过安全策略 → curl.exe 回退栈，代理失败再试直连）+ 动态腿（WebView2 离屏渲染：DOM/performance/网络层/响应体扫描/WebSocket 帧；导航失败自动重试一次）。
- 礼貌性：每 worker 串行、全局约 0.2 站/秒、不重复抓同一站、不绕过反爬、只探测不下载。

## 四、结果（待批次完成后填写）

- 数据源：results/batch-w1..w4.jsonl（逐站）+ results/batch-summary.md（汇总，由 scripts/aggregate-batch.ps1 生成；watcher 在全部 worker 退出后自动执行）。
- 将填写：站点总数 / 成功数 / 抓取层失败数 / 无候选数 / 两个失败率与达标判定 / 失败原因分类 / 典型失败样例。

## 五、预先登记的风险（结论可能为不达标）

1. 无候选率很可能超 5%：榜单含大量搜索/新闻/电商/工具站，首页不含视频媒体。
2. 抓取层失败率有压力：榜单含 CDN/DNS/广告基础设施根域名——已实测 cloudfront.net、akamai.net、edgekey.net 等对 https 与 http 均不可取页，且经 curl 独立复核一致（非程序缺陷，是这些域名本身不提供网页）；另有已停服域、仅 IPv6 域。
3. 耗时可能超预估：失败站点含重试与超时（单站最高已见 55 秒）。

## 六、复核方式

- 逐站：results/batch-w*.jsonl，每行一条 JSON，可逐条复核。
- 汇总：results/batch-summary.md；重跑：powershell -File scripts/aggregate-batch.ps1。
- 铁律遵循：全程无头 CLI、未弹 GUI、未动 Mac 版仓库、未 push、产物全部在 D 盘。
