using AppFramework.Core.Licensing;

namespace AppFramework.Client.Tests.Licensing;

/// <summary>
/// 时间锚点多源合并（<see cref="LicenseAnchorMerge"/>）的契约：三源逐项取最大、成对采纳、缺失降级。
/// <para>
/// 三源 = <c>license.bin</c> 内字段（<see cref="LicenseCacheDocument"/> 自身）/ <c>license.state</c>
/// / <c>%ProgramData%\AppFramework\Licensing\anchor.dat</c>。三份各防一种回滚：
/// 拷回旧 bin、整目录还原、换产品身份目录。
/// </para>
/// </summary>
public sealed class LicenseAnchorTests
{
    private static readonly DateTimeOffset Early = new(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Middle = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Late = new(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Apply_TakesMaxSeenFromAllSources()
    {
        // bin 内字段落后（旧文件被拷回），state 与机器级副本各自更晚 → 取最晚的那份
        LicenseCacheDocument document = new()
        {
            MaxSeenLocalUtc = Early,
            LastServerTimeUtc = Early,
            LastLocalUtc = Early,
        };

        LicenseAnchorMerge.Apply(
            document,
            new LicenseAnchor { MaxSeenLocalUtc = Middle, LastServerTimeUtc = Middle, LastLocalUtc = Middle },
            new LicenseAnchor { MaxSeenLocalUtc = Late, LastServerTimeUtc = Late, LastLocalUtc = Late });

        Assert.Equal(Late, document.MaxSeenLocalUtc);
        // 在线锚点成对跟随更“新”的那份（LastLocalUtc 更晚者），不会拼出 (Late 服务端, Early 本地) 这种错对
        Assert.Equal(Late, document.LastServerTimeUtc);
        Assert.Equal(Late, document.LastLocalUtc);
    }

    [Fact]
    public void Apply_KeepsDocumentValues_WhenCopiesAreOlder()
    {
        // 反方向：副本比 bin 旧（把旧的 license.state 拷回来）→ 不能把高水位拉回去
        LicenseCacheDocument document = new()
        {
            MaxSeenLocalUtc = Late,
            LastServerTimeUtc = Late,
            LastLocalUtc = Late,
        };

        LicenseAnchorMerge.Apply(
            document,
            new LicenseAnchor { MaxSeenLocalUtc = Middle, LastServerTimeUtc = Middle, LastLocalUtc = Middle },
            new LicenseAnchor { MaxSeenLocalUtc = Early, LastServerTimeUtc = Early, LastLocalUtc = Early });

        Assert.Equal(Late, document.MaxSeenLocalUtc);
        Assert.Equal(Late, document.LastServerTimeUtc);
        Assert.Equal(Late, document.LastLocalUtc);
    }

    [Fact]
    public void Apply_AdoptsMachineCopy_WhenDocumentHasNoAnchorYet()
    {
        // 新装/换产品身份目录：bin 里没有锚点，但机器级副本记得本机见过的最晚时间 → 必须采纳
        LicenseCacheDocument document = new();

        LicenseAnchorMerge.Apply(
            document,
            null,
            new LicenseAnchor { MaxSeenLocalUtc = Late, LastServerTimeUtc = Middle, LastLocalUtc = Late });

        Assert.Equal(Late, document.MaxSeenLocalUtc);
        Assert.Equal(Middle, document.LastServerTimeUtc);
        Assert.Equal(Late, document.LastLocalUtc);
    }

    [Fact]
    public void Apply_IgnoresMissingCopies_WithoutThrowing()
    {
        // 机器级副本写不进（无 ProgramData 权限 / DPAPI 不可用）或文件缺失 → 读回 null，合并降级不抛
        LicenseCacheDocument document = new() { MaxSeenLocalUtc = Middle };

        LicenseAnchorMerge.Apply(document, null, null);
        LicenseAnchorMerge.Apply(document);

        Assert.Equal(Middle, document.MaxSeenLocalUtc);
        Assert.Null(document.LastServerTimeUtc);
        Assert.Null(document.LastLocalUtc);
    }

    [Fact]
    public void Apply_AdoptsServerAnchorAsPair_NeverMixingSources()
    {
        // 副本只有半对（缺 LastLocalUtc）时不得采纳：否则离线时间推算会用错基准
        LicenseCacheDocument document = new()
        {
            LastServerTimeUtc = Early,
            LastLocalUtc = Early,
        };

        LicenseAnchorMerge.Apply(document, new LicenseAnchor { LastServerTimeUtc = Late, LastLocalUtc = null });

        Assert.Equal(Early, document.LastServerTimeUtc);
        Assert.Equal(Early, document.LastLocalUtc);
    }

    [Fact]
    public void MaxWriteCount_TakesLargestAndFallsBackToCurrent()
    {
        Assert.Equal(7, LicenseAnchorMerge.MaxWriteCount(
            3,
            new LicenseAnchor { WriteCount = 7 },
            new LicenseAnchor { WriteCount = 5 }));
        Assert.Equal(3, LicenseAnchorMerge.MaxWriteCount(3, null, null));
        Assert.Equal(3, LicenseAnchorMerge.MaxWriteCount(3));
    }
}
