# 觅流 Windows 版 · 最终一致性报告

- 生成时间：2026-12-05
- 基准：Mac 版 `tests/Tests/` 53 个验收入口（仓库 `3168586690ziv/miliu` HEAD `bf660848`，v30140.48）
- 口径（沿用 Mac 版 AGENTS.md）：**边界类断言必须 100% 通过；整体等价通过率 ≥95%（误差 ≤5%）**
- Windows 版版本号：`v4709.48`（`v<代码行数>.<fixRound>`，fixRound 从 Mac 的 48 续计，唯一来源 `PROJECT_VERSION.json`）

## 一、断言总量

全部为无窗口或自关闭 CLI，输出契约对齐 Mac 版 `TEST_RESULT stage=... status=...`（退出码 0/1/77/78）。

| 套件 | 命令 | 通过 | 失败 |
|---|---|---|---|
| policytest | `Miliu.exe policytest` | 97 | 0 |
| waltest | `Miliu.exe waltest` | 16 | 0 |
| aestest | `Miliu.exe aestest` | 9 | 0 |
| integtest | `Miliu.exe integtest` | 6 | 0 |
| uigeomtest（本轮新增） | `Miliu.exe uigeomtest` | 64 | 0 |
| **合计** | | **192** | **0** |

**边界类断言 100% 通过，误差预算（5%）未被消耗。**

## 二、本轮新增：UI 几何等价套件（uigeomtest）

机制：UIAutomation 驱动**真实主窗口**（非模拟对象），页签切换走 `SelectionItemPattern.Select()`，
**全程零人工点击**、跑完自行关闭、120 秒看门狗兜底（任何卡死都不在桌面留窗口）。
断言口径取自 Mac 版 `UIExperienceTests.m`（几何 / 不重叠 / 容器内）与 AGENTS.md 第 4 节（版本号小字浅灰不可交互）。

覆盖与实测读数：

| 组 | 断言要点 | 实测 |
|---|---|---|
| 最小窗口 | 请求 400×200 必须钳到 MinWidth/MinHeight | 实际 **760×438** |
| 分栏 | 默认窗口左:右 = 3:7 | 左 319.2 / 比值 **0.300** |
| 分栏 | 最小窗口下列 MinWidth=280 生效、两栏填满页宽 | 左 280.0 + 右 464.0 = 页宽 744.0 |
| 不重叠 | 列表右沿 ≤ 详情左沿 | 270.0 ≤ 295.0 |
| 三页切换 | 每次切换恰好一页可见；UIA 读回已选中；跨页控件 UIA 判定不可见 | 探测/下载/设置各 4 项全 PASS |
| 版本控件 | 文本格式、fixRound 一致、字号、颜色、不可命中、位于右下角、不遮挡内容区、UIA 无交互模式 | `v4709.48` / 11pt / `#9AA3AC` / 无 Invoke·Value·SelectionItem |
| 详情标题 | 完整不截断、无省略号、换行而非尾部裁剪、与 6 个字段均不重叠 | 全部 PASS |
| 设置页 | 5 个控件全在页内、两两不重叠 | 全部 PASS |

### 本套件量出的与 Mac 差异（如实登记，未擅自改 UI）

1. **最小窗口下左右比不是 3:7**：Windows 左栏列有 `MinWidth=280`，在最小窗口顶掉星号比例，
   实际比值 **0.376**（280/744）；Mac 版 `layoutWorkspace` 左栏宽 = `floor(比例 × (窗口宽 − 48))` 且**无最小宽度下限**，
   同条件下为 **213.6**（0.30 × 712）。差异 66px。
2. **760×438 的语义不同**：Windows 的 760×438 是**窗口外框**，对应内容区 **744×332**；
   Mac 版 `SetContentSize(760, 438)` 指的是**内容区**。

## 三、真站实证

- **探测**：三轮 10 URL（bilibili / youtube / hanime2 / douyin / ixigua / v.qq / iqiyi / kuaishou / v.163 / pornhub），
  结果在 `results/probe-*.json`（现存 12 份记录）与 `.md` 摘要。
- **下载**：`downloads/` 现存 **5** 个真实产物 —— 直链 89.3MB ×2、HLS 合流 162MB ×1、402MB ×2。
  （交接词登记为 8 个，其中 AES 解密与缩略图产物当前 `downloads/` 目录未见，特此更正。）
- **TLS 真站对照（本轮新增）**：

| 站点 | 期望 | 实测 |
|---|---|---|
| `revoked.badssl.com`（已吊销） | 拒绝 | ❌ **静态腿 HTTP 200 放行**（`backend=http`，无 tls 拒绝日志） |
| `expired.badssl.com`（已过期） | 拒绝 | ✅ `verdict=RejectUntrusted flags=NotTimeValid` |
| `badssl.com`（正常） | 放行 | ✅ 200（未误伤） |
| 同机 `curl.exe` 8.13（Schannel）访问已吊销站 | 拒绝 | ✅ `CRYPT_E_REVOKED`（直连与走代理均拒绝） |

## 四、已知差异与缺口

| # | 项 | 状态 |
|---|---|---|
| 1 | 最小窗口左右比 0.376 vs Mac 0.30 | 差异已登记（第二节） |
| 2 | 760×438 外框 vs 内容区语义 | 差异已登记 |
| 3 | 设置页**无三档分栏比例控件**（Mac `UIX-1..3`：0.30/0.20/0.25 + 非法值回退 + 重启恢复） | 功能缺口，未补 |
| 4 | 探测状态文案含进度计数（`探测中…（2/3）`），Mac `UIS-2` 禁止出现 `/` 与页数细节 | 差异已登记 |
| 5 | **TLS 吊销真站端到端未通过** | **功能缺陷，待修**（见下） |
| 6 | Windows Chrome 127+ App-Bound Encryption 使直解浏览器 cookie 库受限，走 CDP 通道 | 已登记（与 Mac `cdp-cookie-import` 同语义） |
| 7 | 未建：`curl-privacy` 等价断言、`pagination-zero-regression` 逐字基线（基线仓库在 Mac 版） | ⬜ |

### 缺陷 #5 详情

`TlsTrust.Validate` 在 `errors == SslPolicyErrors.None` 时直接 `return true`（`Miliu/Policy/TlsTrust.cs`），
而 `.NET` 的 `HttpClientHandler.CheckCertificateRevocationList` **默认为 false** —— 平台根本不做吊销检查，
于是「系统信任」这条早退路径把已吊销证书放行。过期能拦，是因为过期属于平台默认链校验范围。
静态腿与下载链的 handler 均未开启该开关。判据纯函数 `ClassifyChain` 本身正确（10 项单测全过），
问题在**它没有被调用到**。

## 五、结论

- 断言口径：**192/192 全绿，边界类 0 失败，误差预算未消耗。**
- 等价性**并非 100%**：上表 7 项差异/缺口如实登记，其中 #3（分栏三档控件）为功能缺口、#5（吊销放行）为功能缺陷。
- 建议下一步：先修 #5（安全相关，影响全部 HTTPS 链路），再由用户决定 #1/#2/#3 是否按 Mac 口径对齐。
