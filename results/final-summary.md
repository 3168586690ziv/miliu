# miliu Windows batch summary

- generated: 2026-12-07 22:53:27
- listed sites (denominator): 260
- recorded: 259 (not yet run: 1)

## outcome

| class | sites | pct of listed | pct of recorded |
|---|---|---|---|
| OK | 171 | 65.77% | 66.02% |
| NO_CANDIDATE | 35 | 13.46% | 13.51% |
| FETCH_FAIL | 53 | 20.38% | 20.46% |

## two failure rates (target <= 5% each)

| metric | measured | target | verdict |
|---|---|---|---|
| fetch failure rate | 20.38% | <=5% | FAIL |
| no-candidate rate | 13.46% | <=5% | FAIL |

> 注意：尚有 1 站未跑完，上表比率是**对清单分母**的中间读数，不代表最终结论；判定以全量跑完（recorded = listed）为准。
> 已跑样本内的比率：抓取层失败 20.46% / 无候选 13.51%（分母 = 已记录 259 站）

## failure reason breakdown

| reason (digits normalized to N) | sites |
|---|---|
| TLS/连接层失败（握手被中断，多为 CDN/DNS/广告基础设施根域名） | 37 |
| 未发现媒体资源 | 35 |
| HTTP N（网关/代理不可达） | 8 |
| HTTP N（根路径无页面） | 3 |
| HTTP N（反爬拦截） | 2 |
| 其他: HTTP N N | http: HTTP N N | 1 |
| 其他: 传输失败: Authentication failed, see inner exception. | http: HTTP N Gone | 1 |
| 其他: 传输失败: The remote certificate was rejected by the provided RemoteCertificateValidationCallback. | http: 传输失败: The remote certificate was rejected by the provided RemoteCertificateValidationCallback. | 1 |

## fetch-failure samples (first 12)

| domain | scheme | reason | error | ms |
|---|---|---|---|---|
| samsungcloudplatform.com | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: HTTP 502 BadGateway | 10605 |
| csftr.com | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: 传输失败: The operation was canceled. | 215434 |
| seg-social.es | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: HTTP 502 BadGateway | 8203 |
| findbook.com.tw | https | https 与 http 均未取得页面 | HTTP 403 Forbidden / http: HTTP 502 BadGateway | 35851 |
| samsungdms.net | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: HTTP 502 BadGateway | 16504 |
| olaexbiz.com | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: HTTP 502 BadGateway | 8335 |
| trilon.eu | https | https 与 http 均未取得页面 | HTTP 404 NotFound / http: HTTP 404 NotFound | 12336 |
| myd-cdn.com | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: HTTP 502 BadGateway | 11756 |
| nidw.gov.bd | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: 传输失败: Received an unexpected EOF or 0 byt | 47669 |
| assets-yammer.com | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: HTTP 502 BadGateway | 9781 |
| otc.ru | https | https 与 http 均未取得页面 | 未发现媒体资源 / http: HTTP 502 BadGateway | 82520 |
| slovakianews.sk | https | https 与 http 均未取得页面 | HTTP 403 Forbidden / http: HTTP 403 Forbidden | 13914 |

## not yet run (first 20 of 1)

binancezh.info
