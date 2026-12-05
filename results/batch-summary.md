# miliu Windows batch summary

- generated: 2026-12-05 14:41:51
- listed sites (denominator): 3000
- recorded: 3000 (not yet run: 0)

## outcome

| class | sites | pct of listed | pct of recorded |
|---|---|---|---|
| OK | 1700 | 56.67% | 56.67% |
| NO_CANDIDATE | 519 | 17.3% | 17.3% |
| FETCH_FAIL | 781 | 26.03% | 26.03% |

## two failure rates (target <= 5% each)

| metric | measured | target | verdict |
|---|---|---|---|
| fetch failure rate | 26.03% | <=5% | FAIL |
| no-candidate rate | 17.3% | <=5% | FAIL |

## failure reason breakdown

| reason (digits normalized to N) | sites |
|---|---|
| TLS/连接层失败（握手被中断，多为 CDN/DNS/广告基础设施根域名） | 586 |
| 未发现媒体资源 | 519 |
| 超时 | 83 |
| HTTP N（根路径无页面） | 51 |
| HTTP N（网关/代理不可达） | 27 |
| 其他: HTTP N N | http: HTTP N N | 8 |
| HTTP N | 8 |
| HTTP N（反爬拦截） | 4 |
| 其他: HTTP N Unauthorized | http: HTTP N Unauthorized | 4 |
| 其他: HTTP N MethodNotAllowed | http: HTTP N MethodNotAllowed | 2 |
| 其他: HTTP N NotAcceptable | http: HTTP N NotAcceptable | 2 |
| 其他: HTTP N NetworkAuthenticationRequired | http: HTTP N NetworkAuthenticationRequired | 1 |
| 其他: 传输失败: The remote certificate was rejected by the provided RemoteCertificateValidationCallback. | http: HTTP N InternalServerError | 1 |
| 其他: 传输失败: The response ended prematurely. (ResponseEnded) | http: 传输失败: The response ended prematurely. (ResponseEnded) | 1 |
| 其他: 传输失败: The remote certificate was rejected by the provided RemoteCertificateValidationCallback. | http: 传输失败: The remote certificate was rejected by the provided RemoteCertificateValidationCallback. | 1 |
| 其他: 未发现媒体资源 | http: 未发现媒体资源 | 1 |
| 其他: 传输失败: Authentication failed, see inner exception. | http: 传输失败: Authentication failed, see inner exception. | 1 |

## fetch-failure samples (first 12)

| domain | scheme | reason | error | ms |
|---|---|---|---|---|
| allawnos.com | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: HTTP 502 BadGateway | 28792 |
| queniucf.com | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: HTTP 502 BadGateway | 233668 |
| bixbyllm.com | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: HTTP 502 BadGateway | 43590 |
| gtm-a2b2.com | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: HTTP 502 BadGateway | 71178 |
| shopifysvc.com | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: HTTP 502 BadGateway | 14767 |
| nflxso.net | https | https 与 http 均未取得页面 |  / http: HTTP 502 BadGateway | 53244 |
| 9ffyu1g9c.com | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: HTTP 502 BadGateway | 14993 |
| ibytedtos.com | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: HTTP 502 BadGateway | 50697 |
| zscaler.net | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: HTTP 502 BadGateway | 37567 |
| namebrightdns.com | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: HTTP 502 BadGateway | 24170 |
| mps.gov.cn | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: HTTP 502 BadGateway | 6507 |
| dns-parking.com | https | https 与 http 均未取得页面 | 传输失败: Received an unexpected EOF or 0 bytes from the transport stream. / http: HTTP 502 BadGateway | 49988 |
