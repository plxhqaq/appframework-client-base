namespace AppFramework.Core.Licensing;

/// <summary>
/// 时间锚点副本（<c>license.state</c> / 机器级 <c>anchor.dat</c>）的明文模型，落盘前整体 DPAPI 加密。
/// <para>
/// 只装“判定需要的历史事实”，不装授权内容本身：即使被解开也伪造不出授权，最多是丢失回拨证据。
/// </para>
/// </summary>
public sealed class LicenseAnchor
{
    /// <summary>本机见过的最大本地时间（回拨判定的高水位）。</summary>
    public DateTimeOffset? MaxSeenLocalUtc { get; set; }

    /// <summary>最近一次在线成功时的服务端时间（离线判定的起点）。</summary>
    public DateTimeOffset? LastServerTimeUtc { get; set; }

    /// <summary>收到上面那个服务端时间时的本地时间（与它成对使用，作增量前推的基准）。</summary>
    public DateTimeOffset? LastLocalUtc { get; set; }

    /// <summary>写入序号（诊断用：现场可据它判断哪份副本更新）。</summary>
    public int WriteCount { get; set; }
}

/// <summary>
/// 多源锚点合并（纯函数）：<c>license.bin</c> 内字段 / <c>license.state</c> / 机器级副本逐项取最大，只增不减。
/// <para>
/// <b>为什么必须取最大</b>：三份副本各自能防一种回滚——bin 内字段跟着授权内容走（可被旧文件覆盖）、
/// <c>license.state</c> 与 bin 同目录（可被整目录还原）、机器级副本跨产品身份与目录（可被管理员清掉）。
/// 任何一份落后时，只要还有一份记得“见过的最晚时间”，回拨就仍然判得出来。
/// </para>
/// <para>
/// 这是提高门槛的纵深防御，不是绝对防护：本地痕迹全部被清掉后，最终以联网判定为准。
/// </para>
/// </summary>
public static class LicenseAnchorMerge
{
    /// <summary>
    /// 把各副本里更“新”的事实合并进 <paramref name="document"/>（原地写入；null 项按“该副本不存在”忽略）。
    /// </summary>
    public static void Apply(LicenseCacheDocument document, params LicenseAnchor?[]? candidates)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (candidates is null)
        {
            return;
        }

        DateTimeOffset? maxSeen = document.MaxSeenLocalUtc;
        DateTimeOffset? anchorServer = document.LastServerTimeUtc;
        DateTimeOffset? anchorLocal = document.LastLocalUtc;

        foreach (LicenseAnchor? candidate in candidates)
        {
            if (candidate is null)
            {
                continue;
            }

            if (candidate.MaxSeenLocalUtc is { } seen
                && (maxSeen is not { } currentSeen || seen > currentSeen))
            {
                maxSeen = seen;
            }

            // 在线时间锚点成对采纳：以“收到时刻”(LastLocalUtc) 判断谁更新，避免服务端时间与本地时刻配错对
            if (candidate.LastServerTimeUtc is { } server
                && candidate.LastLocalUtc is { } local
                && (anchorLocal is not { } currentLocal || local > currentLocal))
            {
                anchorServer = server;
                anchorLocal = local;
            }
        }

        document.MaxSeenLocalUtc = maxSeen;
        document.LastServerTimeUtc = anchorServer;
        document.LastLocalUtc = anchorLocal;
    }

    /// <summary>各副本里最大的写入序号（诊断用；副本全缺时返回 <paramref name="current"/>）。</summary>
    public static int MaxWriteCount(int current, params LicenseAnchor?[]? candidates)
    {
        int max = current;
        if (candidates is null)
        {
            return max;
        }

        foreach (LicenseAnchor? candidate in candidates)
        {
            if (candidate is not null && candidate.WriteCount > max)
            {
                max = candidate.WriteCount;
            }
        }

        return max;
    }
}
