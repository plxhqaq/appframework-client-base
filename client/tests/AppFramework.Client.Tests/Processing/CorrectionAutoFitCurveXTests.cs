using AppFramework.Data.Processing.Tools.Correction;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// 曲线 X 轴文件拟合（<see cref="CorrectionAutoFit.TryFitCurveX"/>）的语义护栏。
///
/// 语义契约：X 轴与 Y 轴同口径——提供「目标曲线文件 + 实测曲线文件」，从 CSV 读出两条曲线的 X 后拟合。
/// 与 Y 轴唯一的差别：X 轴本身正是待校正量，没有可在对方曲线上插值的独立自变量
/// （Y 轴可以拿目标曲线的 X 去实测曲线上插值，X 轴没有这样的参考），所以要求点数一致后按索引配对，
/// 点数不一致直接报错——宁可不校正，也不给出一个基于错配 K/B。
/// 纯文件读写、确定性；临时 CSV 用后即删，不污染仓库。
/// </summary>
public sealed class CorrectionAutoFitCurveXTests
{
    [Fact]
    public void Files_Linear_RecoversScaleAndOffset()
    {
        using TempCurves curves = new();
        // 实测 X 0/1/2 对应目标 X 1/3/5：只有线性 x*2+1 能零残差通过三点
        string measure = curves.Write(0, 1, 2);
        string target = curves.Write(1, 3, 5);

        bool fitted = CorrectionAutoFit.TryFitCurveX(measure, target, out (string Mode, double K, double B) fit, out string? error);

        Assert.True(fitted, error);
        Assert.Equal("Linear", fit.Mode);
        Assert.Equal(2d, fit.K, 6);
        Assert.Equal(1d, fit.B, 6);
    }

    [Fact]
    public void Files_ConstantShift_PicksOffset()
    {
        using TempCurves curves = new();
        // 只整体平移 4：偏移方式最简且零残差，按「平局取更简单方式」应胜出
        string measure = curves.Write(0, 1, 2);
        string target = curves.Write(4, 5, 6);

        bool fitted = CorrectionAutoFit.TryFitCurveX(measure, target, out (string Mode, double K, double B) fit, out string? error);

        Assert.True(fitted, error);
        Assert.Equal("Offset", fit.Mode);
        Assert.Equal(1d, fit.K, 6);
        Assert.Equal(4d, fit.B, 6);
    }

    [Fact]
    public void MultipleMeasureFiles_AreConcatenated()
    {
        using TempCurves curves = new();
        // 多条实测曲线（分号分隔）与目标曲线各自配对后拼接：参数编辑器存的就是这种分号串
        string measureA = curves.Write(0, 1, 2);
        string measureB = curves.Write(0, 1, 2);
        string target = curves.Write(1, 3, 5);

        bool fitted = CorrectionAutoFit.TryFitCurveX($"{measureA};{measureB}", target,
            out (string Mode, double K, double B) fit, out string? error);

        Assert.True(fitted, error);
        Assert.Equal("Linear", fit.Mode);
        Assert.Equal(2d, fit.K, 6);
        Assert.Equal(1d, fit.B, 6);
    }

    [Fact]
    public void CountMismatch_Fails()
    {
        using TempCurves curves = new();
        // X 轴无法插值配对：点数不一致必须直接报错，不能静默截断成一份错误的 K/B
        string measure = curves.Write(0, 1);
        string target = curves.Write(1, 3, 5);

        bool fitted = CorrectionAutoFit.TryFitCurveX(measure, target, out _, out string? error);

        Assert.False(fitted);
        Assert.Contains("点数一致", error);
    }

    [Fact]
    public void MissingFiles_FailWithFileHint()
    {
        bool fitted = CorrectionAutoFit.TryFitCurveX(null, null, out _, out string? error);

        Assert.False(fitted);
        Assert.Contains("目标曲线文件与实测曲线文件", error);
    }

    [Fact]
    public void FileOnDiskMissing_Fails()
    {
        using TempCurves curves = new();
        string target = curves.Write(1, 3, 5);
        string missing = Path.Combine(Path.GetTempPath(), $"qoder-missing-{Guid.NewGuid():N}.csv");

        bool fitted = CorrectionAutoFit.TryFitCurveX(missing, target, out _, out string? error);

        Assert.False(fitted);
        Assert.Contains("读取失败", error);
    }

    [Fact]
    public void SinglePointFiles_FailAsInsufficient()
    {
        using TempCurves curves = new();
        // 单点无法区分偏移与比例（任取一种都能零残差），必须按「数据不足」拒绝
        string measure = curves.Write(7);
        string target = curves.Write(9);

        bool fitted = CorrectionAutoFit.TryFitCurveX(measure, target, out _, out string? error);

        Assert.False(fitted);
        Assert.Contains("不足以拟合", error);
    }

    /// <summary>
    /// 临时曲线文件工厂：每个用例自建目录外的 CSV（两列 X,Y，Y 只是占位以满足文件格式），
    /// Dispose 时逐个删除，断言失败也不留垃圾文件。
    /// </summary>
    private sealed class TempCurves : IDisposable
    {
        private readonly List<string> _paths = [];

        public string Write(params double[] xs)
        {
            string path = Path.Combine(Path.GetTempPath(), $"qoder-curve-x-{Guid.NewGuid():N}.csv");
            List<string> lines = new(xs.Length);
            foreach (double x in xs)
            {
                lines.Add(FormattableString.Invariant($"{x},{x * 10}"));
            }

            File.WriteAllLines(path, lines);
            _paths.Add(path);
            return path;
        }

        public void Dispose()
        {
            foreach (string path in _paths)
            {
                try
                {
                    File.Delete(path);
                }
                catch (IOException)
                {
                    // 临时文件删除失败不影响断言结果
                }
                catch (UnauthorizedAccessException)
                {
                    // 同上
                }
            }
        }
    }
}
