using System.Text;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Correction;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// 曲线 CSV 读取器（<see cref="CurveFileReader"/>）的格式护栏。
///
/// 为什么值得测：测试预览的「导入曲线」、自动校正的目标/实测曲线文件都经这一个入口读盘。
/// 现场大量曲线文件是 Excel 打开后另存的「文本（制表符分隔）」形态（ANSI 编码、制表符分列），
/// 只认逗号会直接报「文件无有效数据行」，用户拿到的现象就是「曲线导不进来」。
/// 这里逐条钉住：
///   · 制表符分隔的 3 列（时间,X,Y）与 2 列（X,Y）都要读得出；
///   · 系统导出的逗号 CSV 行为不变（回归），中间空的时间列不能被当成行尾空列裁掉；
///   · 引号包裹字段、行尾多余制表符、单字节编码表头都不能污染数值列或整行丢失。
///
/// 全部在 <see cref="Path.GetTempPath"/> 下建临时文件，<see cref="Dispose"/> 逐个删除。
/// </summary>
public sealed class CurveFileReaderTests : IDisposable
{
    private readonly List<string> _tempFiles = [];

    [Fact]
    public void TabSeparated_ThreeColumns_ReadsXyAndTimeAxis()
    {
        // 老 Excel 另存的制表符文件：中文表头 + 时间/角度/扭矩三列
        string path = WriteTemp("时间（ms）\t角度（°）\t扭矩（N.mm）\r\n0\t-94.7\t8.35\r\n4\t-93.1\t8.42\r\n");

        Assert.True(CurveFileReader.TryRead(path, out CurveData? curve, out string? error), error);
        Assert.NotNull(curve);
        Assert.Equal(2, curve!.Count);
        Assert.Equal(-94.7, curve.X[0]);
        Assert.Equal(8.35, curve.Y[0]);
        Assert.Equal(-93.1, curve.X[1]);
        Assert.Equal(8.42, curve.Y[1]);
        Assert.NotNull(curve.Time);
        Assert.Equal(0d, curve.Time[0]);
        Assert.Equal(4d, curve.Time[1]);
    }

    [Fact]
    public void TabSeparated_TwoColumns_ReadsXy()
    {
        string path = WriteTemp("0\t1.5\r\n4\t2.5\r\n");

        Assert.True(CurveFileReader.TryRead(path, out CurveData? curve, out string? error), error);
        Assert.Equal(2, curve!.Count);
        Assert.Equal(0d, curve.X[0]);
        Assert.Equal(1.5, curve.Y[0]);
        Assert.Equal(4d, curve.X[1]);
        Assert.Equal(2.5, curve.Y[1]);
        Assert.Null(curve.Time);
    }

    [Fact]
    public void TabSeparated_TrailingTab_DoesNotShiftColumns()
    {
        // 行尾多余的制表符只会产生空列；不裁掉就会被当成三列，取 [1]/[2] 后 Y 为空，整行丢失
        string path = WriteTemp("0\t1.5\t\r\n4\t2.5\t\r\n");

        Assert.True(CurveFileReader.TryRead(path, out CurveData? curve, out string? error), error);
        Assert.Equal(2, curve!.Count);
        Assert.Equal(0d, curve.X[0]);
        Assert.Equal(1.5, curve.Y[0]);
        Assert.Null(curve.Time);
    }

    [Fact]
    public void CommaSeparated_StillReadsXyAndTime()
    {
        // 系统自身导出格式（TestDataFileWriter.WriteCurveCsv）不能被这次改动破坏
        string path = WriteTemp("Time,X,Y\n0,1.5,10.5\n4,2.5,20.5\n");

        Assert.True(CurveFileReader.TryRead(path, out CurveData? curve, out string? error), error);
        Assert.Equal(2, curve!.Count);
        Assert.Equal(1.5, curve.X[0]);
        Assert.Equal(10.5, curve.Y[0]);
        Assert.NotNull(curve.Time);
        Assert.Equal(4d, curve.Time[1]);
    }

    [Fact]
    public void EmptyTimeColumn_KeepsXyAndDropsTimeAxis()
    {
        // 新结构导出的 Time 列是空白：中间空列必须保留，否则 X/Y 会整体左移到时间列上
        string path = WriteTemp(",1.5,10.5\n,2.5,20.5\n");

        Assert.True(CurveFileReader.TryRead(path, out CurveData? curve, out string? error), error);
        Assert.Equal(2, curve!.Count);
        Assert.Equal(1.5, curve.X[0]);
        Assert.Equal(10.5, curve.Y[0]);
        Assert.Null(curve.Time);
    }

    [Fact]
    public void TabSeparated_EmptyFirstColumn_KeepsColumnPositions()
    {
        // 首列（时间）为空的制表符行：行首制表符不能被当成空白裁掉，否则后面各列整体左移、X/Y 取错列
        string path = WriteTemp("\t1.5\t10.5\t20.5\r\n");

        Assert.True(CurveFileReader.TryRead(path, out CurveData? curve, out string? error), error);
        Assert.Equal(1, curve!.Count);
        Assert.Equal(1.5, curve.X[0]);
        Assert.Equal(10.5, curve.Y[0]);
        Assert.Null(curve.Time);
    }

    [Fact]
    public void QuotedFields_AreUnwrapped()
    {
        // Excel 仅在必要时加引号；引号必须剥掉，否则数值解析失败、数据行被跳光
        string path = WriteTemp("\"时间\"\t\"角度\"\t\"扭矩\"\r\n\"0\"\t\"1.5\"\t\"10.5\"\r\n");

        Assert.True(CurveFileReader.TryRead(path, out CurveData? curve, out string? error), error);
        Assert.Equal(1, curve!.Count);
        Assert.Equal(1.5, curve.X[0]);
        Assert.Equal(10.5, curve.Y[0]);
    }

    [Fact]
    public void Separator_IsDetectedPerLine()
    {
        // 手工另存/拼接的文件可能表头用制表符、数据用逗号：分隔符按行探测，不能整文件一口咬死
        string path = WriteTemp("时间\t角度\r\n0,1.5\r\n4,2.5\r\n");

        Assert.True(CurveFileReader.TryRead(path, out CurveData? curve, out string? error), error);
        Assert.Equal(2, curve!.Count);
        Assert.Equal(1.5, curve.Y[0]);
        Assert.Equal(4d, curve.X[1]);
    }

    [Fact]
    public void GbkEncodedHeader_DoesNotBreakNumbers()
    {
        // 现场老 Excel 存的是 ANSI(GBK)：中文表头对 UTF-8 是非法字节序列，严格解码会直接抛 DecoderFallbackException（导入崩掉），
        // 必须按宽松解码读成替换字符；表头行本就按「无法解析」跳过，数值列照常读出。
        byte[] header = [0xCA, 0xB1, 0xBC, 0xE4, (byte)'\t', (byte)'x', (byte)'\t', (byte)'y', (byte)'\r', (byte)'\n']; // 「时间」的 GBK 字节
        byte[] body = Encoding.ASCII.GetBytes("0\t1.5\t10.5\r\n4\t2.5\t20.5\r\n");
        string path = WriteTempBytes([.. header, .. body]);

        Assert.True(CurveFileReader.TryRead(path, out CurveData? curve, out string? error), error);
        Assert.Equal(2, curve!.Count);
        Assert.Equal(1.5, curve.X[0]);
        Assert.Equal(10.5, curve.Y[0]);
        Assert.Equal(2.5, curve.X[1]);
    }

    [Fact]
    public void HeaderOnly_FailsWithNoDataHint()
    {
        string path = WriteTemp("时间\t角度\t扭矩\r\n");

        Assert.False(CurveFileReader.TryRead(path, out _, out string? error));
        Assert.Contains("无有效数据行", error);
    }

    /// <summary>写入系统临时目录下的曲线文件（默认 UTF-8 无 BOM，与系统导出一致）。</summary>
    private string WriteTemp(string content, Encoding? encoding = null)
    {
        string path = NewTempPath();
        File.WriteAllText(path, content, encoding ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    /// <summary>写入原始字节（模拟 ANSI/GBK 等非 UTF-8 文件）。</summary>
    private string WriteTempBytes(byte[] content)
    {
        string path = NewTempPath();
        File.WriteAllBytes(path, content);
        return path;
    }

    private string NewTempPath()
    {
        string path = Path.Combine(Path.GetTempPath(), $"qoder-curve-read-{Guid.NewGuid():N}.csv");
        _tempFiles.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (string path in _tempFiles)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 临时文件删除失败不影响断言结果
            }
        }
    }
}
