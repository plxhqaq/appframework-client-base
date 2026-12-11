using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Cases;
using AppFramework.Service.Persistence.Models;
using AppFramework.Service.Persistence.Writers;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;

namespace AppFramework.Client.Tests.Persistence;

/// <summary>
/// 点类型测试项（拐点/区间查找/区间统计等，带 Marker）在新结构导出中的双轴护栏。
///
/// 为什么值得测：引擎按输出轴只填 XValue / YValue 中的一轴，早先汇总 CSV 与详细数据
/// 都只导出这一轴、另一轴留空 —— 现场拿导出的文件看不到完整标注点坐标。
/// 新结构口径：汇总 CSV 点类型项拆 {名}_X / {名}_Y（缺轴回填 Marker），
/// xlsx 实测=标注点 Y、角度=标注点 X，详细数据 X/Y 两列都填。
///
/// 全部在临时目录里跑，finally 清理。
/// </summary>
public sealed class PointItemAxisExportTests
{
    private static readonly DateTime RecordTime = new(2026, 5, 6, 7, 8, 9, 123, DateTimeKind.Local);

    [Fact]
    public void CurrentLayout_PointItems_ExportBothAxesEverywhere()
    {
        string root = NewTempRoot();
        try
        {
            string runDirectory = WriteCurrent(root);

            // 汇总 CSV：点类型拆 _X/_Y（只输出一轴时另一轴回填标注点），纯值项仍是 _数值
            List<string> summary = [.. File.ReadAllLines(Path.Combine(runDirectory, $"SN1{SummarySuffix}"))];
            Assert.Equal(
                ["完成时间", "产品序列号", "测试总等级", "测试总结果",
                 "Z0_X", "Z0_Y", "Z0_等级", "Z0_结果",
                 "H2_X", "H2_Y", "H2_等级", "H2_结果",
                 "H2-H1.1_数值", "H2-H1.1_等级", "H2-H1.1_结果"],
                WriterHelpers.ParseCsvLine(summary[0]));
            List<string> row = WriterHelpers.ParseCsvLine(summary[1]);
            Assert.Equal("-94.7", row[4]);      // 仅 X 轴输出：X 取 XValue
            Assert.Equal("-155.621", row[5]);   // Y 缺省：回填 Marker.Y
            Assert.Equal("-88.1", row[8]);      // 仅 Y 轴输出：X 缺省回填 Marker.X
            Assert.Equal("59.185", row[9]);
            Assert.Equal("8.35", row[12]);      // 纯值项不受影响

            // 数据图片合成 xlsx：实测=标注点 Y、角度=标注点 X；纯值项两列同填该值
            using (FileStream stream = File.OpenRead(Path.Combine(runDirectory, XlsxFolder, "SN1.xlsx")))
            {
                ISheet sheet = new XSSFWorkbook(stream).GetSheetAt(0);
                IRow z0 = sheet.GetRow(1);
                Assert.Equal(-155.621d, z0.GetCell(2).NumericCellValue, 9);
                Assert.Equal(-94.7d, z0.GetCell(3).NumericCellValue, 9);
                IRow h2 = sheet.GetRow(2);
                Assert.Equal(59.185d, h2.GetCell(2).NumericCellValue, 9);
                Assert.Equal(-88.1d, h2.GetCell(3).NumericCellValue, 9);
                IRow valueItem = sheet.GetRow(3);
                Assert.Equal(8.35d, valueItem.GetCell(2).NumericCellValue, 9);
                Assert.Equal(8.35d, valueItem.GetCell(3).NumericCellValue, 9);
            }

            // 详细数据：X/Y 两列都可见
            List<string> detail = [.. File.ReadAllLines(
                Path.Combine(runDirectory, DetailsFolder, DetailsFolder + ".csv"))];
            List<string> z0Detail = WriterHelpers.ParseCsvLine(detail[1]);
            Assert.Equal("-94.7", z0Detail[2]);
            Assert.Equal("-155.621", z0Detail[3]);
            List<string> h2Detail = WriterHelpers.ParseCsvLine(detail[2]);
            Assert.Equal("-88.1", h2Detail[2]);
            Assert.Equal("59.185", h2Detail[3]);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    private static string WriteCurrent(string root)
    {
        PersistencePayload payload = new()
        {
            SavedAt = RecordTime,
            OverallOk = true,
            OverallLevel = "A",
            ItemResults =
            [
                // 拐点类：只输出 X（老程序 Z0 就是这种），Y 值只存在于标注点
                new TestItemResult
                {
                    ItemName = "Z0",
                    IsSuccess = true,
                    IsJudged = true,
                    IsOk = true,
                    Level = "A",
                    Value = -94.7,
                    Marker = new CurvePoint(-94.7, -155.621),
                    OutputAxis = OutputAxis.X,
                    XValue = -94.7,
                    SortNumber = 1,
                    NodeId = "n1",
                    ShouldPersist = true,
                },
                // 区间查找类：只输出 Y，X 值只存在于标注点
                new TestItemResult
                {
                    ItemName = "H2",
                    IsSuccess = true,
                    IsJudged = true,
                    IsOk = true,
                    Level = "A",
                    Value = 59.185,
                    Marker = new CurvePoint(-88.1, 59.185),
                    OutputAxis = OutputAxis.Y,
                    YValue = 59.185,
                    SortNumber = 2,
                    NodeId = "n2",
                    ShouldPersist = true,
                },
                // 纯值项（表达式计算）：无标注点，不能凭空多出 _X/_Y 列
                new TestItemResult
                {
                    ItemName = "H2-H1.1",
                    IsSuccess = true,
                    IsJudged = true,
                    IsOk = true,
                    Level = "A",
                    Value = 8.35,
                    IsCalculatedItem = true,
                    SortNumber = 3,
                    NodeId = "n3",
                    ShouldPersist = true,
                },
            ],
            Entries = [],
        };

        return CaseLayoutWriter.Write(
            CaseStorageLayout.Current,
            root,
            "档案A",
            1,
            "SN1",
            RecordTime,
            payload,
            new Dictionary<string, CurveData>(StringComparer.Ordinal),
            chartPng: null,
            panelPng: null,
            legacySchema: null,
            adapter: null);
    }

    private static string SummarySuffix => LanguageManager.Instance["TFW_SummarySuffix"];

    private static string XlsxFolder => WriterHelpers.XlsxFolderName;

    private static string DetailsFolder => WriterHelpers.DetailsFolderName;

    private static string NewTempRoot() =>
        Path.Combine(Path.GetTempPath(), "point-axis-" + Guid.NewGuid().ToString("N"));

    private static void DeleteQuietly(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响断言结论
        }
    }
}
