using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Shared;
using AppFramework.Service.Persistence.Cases;

namespace AppFramework.Client.Tests.Persistence;

/// <summary>
/// 测试用的最小模块曲线适配器：与真实模块同构（按位移方向切 N 段、按段顺序拼回），
/// 但不含任何业务语义，便于验证「框架侧」行为而不牵动模块工程。
/// <para>
/// 之所以再造一个而不是直接用扭力/虚位适配器：<see cref="AppFramework.Client.Tests"/> 只引用
/// Service 与 Data.Processing（不引用模块工程），保持依赖方向与生产一致。
/// </para>
/// </summary>
internal sealed class FakeCaseCurveAdapter : ICaseCurveAdapter
{
    private readonly int _expectedSegmentCount;
    private readonly string _folderName;
    private readonly string _fileNameFormat;
    private readonly string _rawFileNameFormat;
    private readonly CaseTotalCurveLocator _locator;

    /// <summary>
    /// 构造。
    /// </summary>
    /// <param name="expectedSegmentCount">期望切出的段数（2 = 去程/回程；3 = 去程/回程/二次去程）</param>
    /// <param name="totalFilePattern">总曲线文件名（默认 Total.csv）</param>
    /// <param name="relativeDirectory">总曲线所在子目录（null = 不限目录）</param>
    /// <param name="folderName">老结构明细目录名</param>
    public FakeCaseCurveAdapter(
        int expectedSegmentCount = 2,
        string totalFilePattern = "Total.csv",
        string? relativeDirectory = null,
        string folderName = "详细数据")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(expectedSegmentCount, 2);

        _expectedSegmentCount = expectedSegmentCount;
        _folderName = folderName;
        _fileNameFormat = "运行轮次_{0}.csv";
        _rawFileNameFormat = "运行轮次_{0}_原始数据.csv";
        _locator = new CaseTotalCurveLocator(relativeDirectory, totalFilePattern);

        SegmentSourceKeys = [.. Enumerable.Range(0, expectedSegmentCount).Select(index => index switch
        {
            0 => "Go",
            1 => "Back",
            _ => "Go" + index
        })];
    }

    /// <inheritdoc />
    public string TotalSourceKey => "Total";

    /// <inheritdoc />
    public IReadOnlyList<string> SegmentSourceKeys { get; }

    /// <inheritdoc />
    public IReadOnlyList<CaseTotalCurveLocator> GetTotalCurveLocators(CaseStorageLayout layout) => [_locator];

    /// <inheritdoc />
    public bool TrySplitTotalCurve(
        CurveData totalCurve, out IReadOnlyDictionary<string, CurveData> inputs, out string? error)
    {
        ArgumentNullException.ThrowIfNull(totalCurve);

        inputs = new Dictionary<string, CurveData>(StringComparer.Ordinal);
        error = null;

        IReadOnlyList<CurveSegment> segments = CurveSegmenter.SplitByXDirectionChange(totalCurve);
        if (segments.Count != _expectedSegmentCount)
        {
            error = $"测试适配器：切出的段数为 {segments.Count}，应为 {_expectedSegmentCount}";
            return false;
        }

        Dictionary<string, CurveData> split = new(StringComparer.Ordinal)
        {
            [TotalSourceKey] = totalCurve
        };
        for (int i = 0; i < _expectedSegmentCount; i++)
        {
            split[SegmentSourceKeys[i]] = CurveSegmenter.Slice(totalCurve, segments[i].Start, segments[i].Count);
        }

        inputs = split;
        return true;
    }

    /// <inheritdoc />
    public bool TryMergeInputs(
        IReadOnlyDictionary<string, CurveData> inputs, out CurveData? totalCurve, out string? error)
    {
        totalCurve = null;
        error = null;

        if (inputs is null)
        {
            error = "数据链输入为空";
            return false;
        }

        List<CurveData> parts = new(SegmentSourceKeys.Count);
        foreach (string key in SegmentSourceKeys)
        {
            if (!inputs.TryGetValue(key, out CurveData? part) || part is null || part.IsEmpty)
            {
                error = $"缺少曲线数据：{key}";
                return false;
            }

            parts.Add(part);
        }

        totalCurve = CurveSegmenter.Concat(parts);
        return true;
    }

    /// <inheritdoc />
    public CaseCurveFileSchema GetLegacyCurveFileSchema() => new(
        FolderName: _folderName,
        FileNameFormat: _fileNameFormat,
        TimeColumnHeader: "时间（ms）",
        XColumnHeader: "角度（°）",
        YColumnHeader: "扭矩（N.mm）",
        RawFileNameFormat: _rawFileNameFormat);
}
