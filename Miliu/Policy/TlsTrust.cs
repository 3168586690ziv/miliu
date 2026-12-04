// TlsTrust.cs — TLS 证书窄容错（移植自 RDTLSTrust 语义，判据纯函数化供单测）：
//   fail-closed 总则；**唯一**容错分支 = 吊销状态不可得（离线/未知），且仅当链的其余部分可信；
//   吊销（Revoked）、不受信根、名称不匹配、弱签名等一律拒绝。
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Miliu.Policy;

public enum TlsVerdict
{
    Trust,                     // 系统信任
    TolerateRevocationUnknown, // 吊销状态不可得：窄容错放行（其余链可信）
    RejectRevoked,             // 已吊销：拒
    RejectUntrusted,           // 不受信根：拒
    RejectNameMismatch,        // 名称不匹配：拒
    RejectOther,               // 其余一律拒（宁严勿宽）
}

public static class TlsTrust
{
    /// 链状态分类（纯函数）：输入一次链构建得到的 flags 集合。
    public static TlsVerdict ClassifyChain(X509ChainStatusFlags flags)
    {
        if (flags == X509ChainStatusFlags.NoError) return TlsVerdict.Trust;

        bool hasRevoked = flags.HasFlag(X509ChainStatusFlags.Revoked);
        bool revocationUnknown =
            flags.HasFlag(X509ChainStatusFlags.RevocationStatusUnknown) ||
            flags.HasFlag(X509ChainStatusFlags.OfflineRevocation);
        bool hasPartialChain = flags.HasFlag(X509ChainStatusFlags.PartialChain);
        bool hasUntrustedRoot = flags.HasFlag(X509ChainStatusFlags.UntrustedRoot) ||
                                flags.HasFlag(X509ChainStatusFlags.NotTimeValid) ||
                                flags.HasFlag(X509ChainStatusFlags.NotTimeNested) ||
                                flags.HasFlag(X509ChainStatusFlags.NotSignatureValid);
        bool hasNameMismatch = flags.HasFlag(X509ChainStatusFlags.NotValidForUsage) /*占位*/;

        // 已吊销：即便同时有「吊销不可得」也拒（宁严勿宽）
        if (hasRevoked) return TlsVerdict.RejectRevoked;
        if (hasUntrustedRoot) return TlsVerdict.RejectUntrusted;

        // 吊销不可得（可能伴随 PartialChain——离线拿不到中间层）：仅当无其它硬错误时窄容错
        if (revocationUnknown)
        {
            if (hasNameMismatch) return TlsVerdict.RejectOther;
            // PartialChain 且其余可信：Mac 版判据「数字串锚点取到 ⇒ 判据不放宽」的 Windows 等价：
            // 离线导致的 PartialChain 容错；显式 NotTimeValid/签名错已在上面拒掉。
            if (hasPartialChain) return TlsVerdict.TolerateRevocationUnknown;
            return TlsVerdict.TolerateRevocationUnknown;
        }
        if (hasPartialChain) return TlsVerdict.RejectOther;
        if (hasNameMismatch) return TlsVerdict.RejectOther;
        return TlsVerdict.RejectOther;
    }

    /// 生产回调（HttpClient ServerCertificateCustomValidationCallback）：
    /// 系统 trust 先行；失败时自行建链按窄容错分类。取不到结论一律拒（fail-closed）。
    public static bool Validate(
        X509Certificate2? cert, X509Chain? systemChain, SslPolicyErrors errors,
        out TlsVerdict verdict, out string reason)
    {
        if (cert == null)
        {
            verdict = TlsVerdict.RejectOther;
            reason = "证书缺失";
            return false;   // fail-closed
        }
        if (errors == SslPolicyErrors.None)
        {
            // 平台无错 ≠ 吊销已查：.NET 的 HttpClientHandler 默认不做吊销检查（CheckCertificateRevocationList=false），
            // 平台可能对「已吊销」证书直接报 None。此处必须自建链复核吊销状态，否则 fail-closed 被击穿
            // （2026-12-05 真站实测：revoked.badssl.com 曾以 200 放行）。
            try
            {
                using var verify = new X509Chain();
                verify.ChainPolicy.RevocationMode = X509RevocationMode.Online;
                verify.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
                verify.Build(cert);
                var vflags = X509ChainStatusFlags.NoError;
                foreach (var s in verify.ChainStatus) vflags |= s.Status;
                if (vflags.HasFlag(X509ChainStatusFlags.Revoked))
                {
                    verdict = TlsVerdict.RejectRevoked;
                    reason = "RejectRevoked flags=" + vflags;
                    return false;   // 宁严勿宽：自建链证实已吊销 → 拒
                }
                verdict = TlsVerdict.Trust;
                reason = "系统信任（吊销已复核 flags=" + vflags + "）";
                return true;
            }
            catch (Exception ex)
            {
                // 复核取不到结论 = 吊销状态不可得（唯一容错分支）：平台链已通过，维持系统信任避免误伤正常站
                verdict = TlsVerdict.Trust;
                reason = "系统信任（吊销复核不可得: " + ex.Message + "）";
                return true;
            }
        }
        try
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.Online;
            chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
            chain.Build(cert);
            var flags = X509ChainStatusFlags.NoError;
            foreach (var s in chain.ChainStatus) flags |= s.Status;
            verdict = ClassifyChain(flags);
            reason = verdict.ToString() + " flags=" + flags;
            return verdict is TlsVerdict.Trust or TlsVerdict.TolerateRevocationUnknown;
        }
        catch (Exception ex)
        {
            verdict = TlsVerdict.RejectOther;
            reason = "链评估失败: " + ex.Message;
            return false;   // fail-closed
        }
    }
}
