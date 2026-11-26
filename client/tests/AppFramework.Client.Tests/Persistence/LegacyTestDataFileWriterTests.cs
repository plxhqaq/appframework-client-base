using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Cases;
using AppFramework.Service.Persistence.Models;
using AppFramework.Service.Persistence.Writers;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;

namespace AppFramework.Client.Tests.Persistence;

/// <summary>
/// 老程序存盘结构写入（<see cref="LegacyTestDataFileWriter"/>，经公开入口
/// <see cref="CaseLayoutWriter.Write"/> 进入）的产物护栏。
///
/// 为什么值得测：批量导出「导出的数据结构完整」是本需求的硬性验收点，
/// 老结构的完整性等于老程序的 5 类产物 —— 少一类就是现场拿不到图/汇总：
///   1. 详细数据\运行轮次_{n}.csv（三列：时间/X/Y，3 位小数）
///   2. 详细数据\运行轮次_{n}_原始数据.csv（导入源曲线，重算前）
///   3. 图像存档\运行轮次_{n}.png（整机面板复刻图；无图不建目录）
///   4. 数据图片合成文件\运行轮次{n}.xlsx（无下划线，与明细命名不同）
///   5. {SN}_汇总数据.csv（老程序列布局：测试轮次 + 每项 荷重/角度 双列）
/// 同时钉住老结构**没有** yyyy/MM/dd 日期目录（与新结构的关键结构差异）。
///
/// 全部在临时目录里跑，finally 清理。
/// </summary>
public sealed class LegacyTestDataFileWriterTests
{
    private static readonly FakeCaseCurveAdapter Adapter = new();

    [Fact]
    public void Write_LegacyLayout_ProducesFiveArtifactsUnderDateLessPath()
    {
        string root = NewTempRoot();
        try
        {
            (PersistencePayload payload, Dictionary<string, CurveData> inputs, CurveData total) = MakePayload();
            DateTime recordTime = new(2026, 5, 6, 7, 8, 9, 123, DateTimeKind.Local);

            string runDirectory = WriteLegacy(root, payload, inputs, recordTime, panelPng: TinyPng);

            // 目录层级：{root}\{档案}\{N}#工位\测试结果\{SN} —— 没有 yyyy/MM/dd
            string relative = Path.GetRelativePath(root, runDirectory);
            string[] segments = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(["档案A", StationFolder(1), ResultFolder, "SN1"], segments);

            // 产物 1：总曲线明细
            string detail = Path.Combine(runDirectory, "详细数据", "运行轮次_1.csv");
            Assert.True(File.Exists(detail), $"缺少 {detail}");
            List<string> lines = [.. File.ReadAllLines(detail)];
            Assert.Equal(["时间（ms）", "角度（°）", "扭矩（N.mm）"], WriterHelpers.ParseCsvLine(lines[0]));
            Assert.Equal(total.Count + 1, lines.Count);
            List<string> firstRow = WriterHelpers.ParseCsvLine(lines[1]);
            Assert.Equal("0", firstRow[0]);
            Assert.Equal("-0.123", firstRow[1]);   // Math.Round(v, 3)
            Assert.Equal("1.235", firstRow[2]);   // Math.Round(v, 3)
            Assert.Equal("1", WriterHelpers.ParseCsvLine(lines[2])[0]); // 第 1 点起累计 1ms

            // 产物 2：原始数据（段按模块声明顺序拼回）
            string origin = Path.Combine(runDirectory, "详细数据", "运行轮次_1_原始数据.csv");
            Assert.True(File.Exists(origin), $"缺少 {origin}");
            List<string> originLines = [.. File.ReadAllLines(origin)];
            Assert.Equal(total.Count + 1, originLines.Count);
            Assert.Equal(total.Count, originLines.Skip(1)
                .Select(line => double.Parse(WriterHelpers.ParseCsvLine(line)[1], System.Globalization.CultureInfo.InvariantCulture))
                .Count(x => System.Math.Abs(x - System.Math.Round(x, 3)) < 1e-9));

            // 产物 3：图像存档（像素内容就是传入的面板图，绝不复制源目录旧图）
            string png = Path.Combine(runDirectory, ImagesFolder, "运行轮次_1.png");
            Assert.True(File.Exists(png), $"缺少 {png}");
            Assert.Equal(TinyPng, File.ReadAllBytes(png));

            // 产物 4：数据图片合成 xlsx（老程序版式：文件名无下划线）
            string xlsx = Path.Combine(runDirectory, XlsxFolder, "运行轮次1.xlsx");
            Assert.True(File.Exists(xlsx), $"缺少 {xlsx}");
            using (FileStream stream = File.OpenRead(xlsx))
            {
                XSSFWorkbook workbook = new(stream);
                Assert.NotEmpty(workbook.GetAllPictures());

                // Sheet 名 = 文件名去扩展名（老程序 <sheet name="运行轮次1">）
                ISheet sheet = workbook.GetSheetAt(0);
                Assert.Equal("运行轮次1", sheet.SheetName);

                // A/B/C = 时间/角度/扭矩：一条时间序列一列到底，不再按条目分 *.X/*.Y 列块
                IRow header = sheet.GetRow(0);
                Assert.Equal("时间（ms）", header.GetCell(0).StringCellValue);
                Assert.Equal("角度（°）", header.GetCell(1).StringCellValue);
                Assert.Equal("扭矩（N.mm）", header.GetCell(2).StringCellValue);
                Assert.Null(header.GetCell(3));
                Assert.Null(header.GetCell(4));
                Assert.Null(header.GetCell(5));

                Assert.Equal(total.Count + 1, sheet.LastRowNum + 1);
                Assert.Equal(0d, sheet.GetRow(1).GetCell(0).NumericCellValue, 9);
                Assert.Equal(-0.123d, sheet.GetRow(1).GetCell(1).NumericCellValue, 9);
                Assert.Equal(1.235d, sheet.GetRow(1).GetCell(2).NumericCellValue, 9);
                Assert.Equal(1d, sheet.GetRow(2).GetCell(0).NumericCellValue, 9); // 第 1 点起累计 1ms

                // G:L = 测试项表（老程序固定 G 列，表头叫「分段区间/实测/判断」）
                Assert.Equal(
                    ["序号", "分段区间", "实测", "角度", "等级", "判断"],
                    Enumerable.Range(6, 6).Select(column => header.GetCell(column).StringCellValue));
                IRow item = sheet.GetRow(1);
                Assert.Equal(1d, item.GetCell(6).NumericCellValue, 9);
                Assert.Equal("±5N.mm", item.GetCell(7).StringCellValue);
                Assert.Equal(1.5d, item.GetCell(8).NumericCellValue, 9);
                // 纯值项无标注点：实测/角度两列同填该值（老程序计算项也是这么回填的）
                Assert.Equal(1.5d, item.GetCell(9).NumericCellValue, 9);
                Assert.Equal("A", item.GetCell(10).StringCellValue);
                Assert.Equal("OK", item.GetCell(11).StringCellValue);
            }

            using (FileStream exclusive = new(xlsx, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                Assert.True(exclusive.Length > 0);
            }

            // 产物 5：汇总 CSV（序列号/完成时间取自被导入数据；列序对齐老程序：测试轮次 + 每项 荷重/角度 双列）
            string summary = Path.Combine(runDirectory, $"SN1{SummarySuffix}");
            Assert.True(File.Exists(summary), $"缺少 {summary}");
            List<string> summaryLines = [.. File.ReadAllLines(summary)];
            Assert.Equal(
                ["完成时间", "产品序列号", "测试轮次", "测试总等级", "测试总结果",
                 "±5N.mm荷重", "±5N.mm角度", "±5N.mm等级", "±5N.mm结果"],
                WriterHelpers.ParseCsvLine(summaryLines[0]));
            List<string> summaryRow = WriterHelpers.ParseCsvLine(summaryLines[1]);
            Assert.Equal("2026-05-06 07:08:09.123", summaryRow[0]);
            Assert.Equal("SN1", summaryRow[1]);
            Assert.Equal("1", summaryRow[2]);
            Assert.Equal("A", summaryRow[3]);
            Assert.Equal("OK", summaryRow[4]);
            // 纯值项无标注点：荷重/角度两列同填补偿值（老程序计算项也是这么回填的）
            Assert.Equal("1.5", summaryRow[5]);
            Assert.Equal("1.5", summaryRow[6]);
            Assert.Equal("A", summaryRow[7]);
            Assert.Equal("OK", summaryRow[8]);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    /// <summary>
    /// 老结构汇总的双列口径：点类测试项按标注点拆「荷重 = Y / 角度 = X」，
    /// 计算项的数值列名带「计算值」后缀 —— 只有这样才能和老程序 {SN}_汇总数据.csv 逐列对齐。
    /// </summary>
    [Fact]
    public void Write_LegacyLayout_SummarySplitsMarkerAxesAndSuffixesCalculatedItems()
    {
        string root = NewTempRoot();
        try
        {
            (PersistencePayload basePayload, Dictionary<string, CurveData> inputs, _) = MakePayload();
            PersistencePayload payload = new()
            {
                SavedAt = basePayload.SavedAt,
                OverallOk = true,
                OverallLevel = "A",
                ItemResults =
                [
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
                        SortNumber = 1,
                        NodeId = "m1",
                        ShouldPersist = true,
                    },
                    new TestItemResult
                    {
                        ItemName = "H1.2-H1.1",
                        IsSuccess = true,
                        IsJudged = true,
                        IsOk = true,
                        Level = "A",
                        Value = 8.35,
                        IsCalculatedItem = true,
                        SortNumber = 2,
                        NodeId = "c1",
                        ShouldPersist = true,
                    },
                ],
                Entries = basePayload.Entries,
            };
            DateTime recordTime = new(2026, 5, 6, 7, 8, 9, 123, DateTimeKind.Local);

            string runDirectory = WriteLegacy(root, payload, inputs, recordTime, panelPng: null);
            List<string> lines = [.. File.ReadAllLines(Path.Combine(runDirectory, $"SN1{SummarySuffix}"))];

            Assert.Equal(
                ["完成时间", "产品序列号", "测试轮次", "测试总等级", "测试总结果",
                 "Z0荷重", "Z0角度", "Z0等级", "Z0结果",
                 "H1.2-H1.1荷重计算值", "H1.2-H1.1角度计算值", "H1.2-H1.1等级", "H1.2-H1.1结果"],
                WriterHelpers.ParseCsvLine(lines[0]));

            List<string> row = WriterHelpers.ParseCsvLine(lines[1]);
            // 点类：荷重取标注点 Y、角度取标注点 X（与老程序「角度/荷重」同义）
            Assert.Equal("-155.621", row[5]);
            Assert.Equal("-94.7", row[6]);
            // 计算项：无标注点，荷重/角度两列同填补偿值
            Assert.Equal("8.35", row[9]);
            Assert.Equal("8.35", row[10]);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    /// <summary>
    /// 老结构 xlsx 测试项表的双列口径（与汇总 CSV 同一套取值）：点类项「实测 = 标注点 Y、
    /// 角度 = 标注点 X」，纯值项两列同填判定值。
    /// 钉住的是真实缺陷：早先两列都写按输出轴筛选过的 XValue —— 只输出 X 的点类项（如 Z0）
    /// 实测被写成角度值，纯值项的角度列直接留空，导出结果和老程序对不上。
    /// </summary>
    [Fact]
    public void Write_LegacyLayout_XlsxSplitsMarkerAxesAndRepeatsValueItems()
    {
        string root = NewTempRoot();
        try
        {
            (PersistencePayload basePayload, Dictionary<string, CurveData> inputs, _) = MakePayload();
            PersistencePayload payload = new()
            {
                SavedAt = basePayload.SavedAt,
                OverallOk = true,
                OverallLevel = "A",
                ItemResults =
                [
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
                        // 隐藏项（输出列表里取消勾选）照样进 xlsx 测试项表：
                        // 老程序的「界面显示」只影响列表可见性，不影响数据导出
                        IsHidden = true,
                        SortNumber = 1,
                        NodeId = "m1",
                        ShouldPersist = true,
                    },
                    new TestItemResult
                    {
                        ItemName = "H1.2-H1.1",
                        IsSuccess = true,
                        IsJudged = true,
                        IsOk = true,
                        Level = "A",
                        Value = 8.35,
                        IsCalculatedItem = true,
                        SortNumber = 2,
                        NodeId = "c1",
                        ShouldPersist = true,
                    },
                ],
                Entries = basePayload.Entries,
            };

            string runDirectory = WriteLegacy(
                root, payload, inputs, new DateTime(2026, 5, 6, 7, 8, 9, 123, DateTimeKind.Local), panelPng: null);

            string xlsx = Path.Combine(runDirectory, XlsxFolder, "运行轮次1.xlsx");
            Assert.True(File.Exists(xlsx), $"缺少 {xlsx}");
            using FileStream stream = File.OpenRead(xlsx);
            ISheet sheet = new XSSFWorkbook(stream).GetSheetAt(0);

            // 点类项：实测 = 标注点 Y，角度 = 标注点 X
            IRow pointItem = sheet.GetRow(1);
            Assert.Equal("Z0", pointItem.GetCell(7).StringCellValue);
            Assert.Equal(-155.621d, pointItem.GetCell(8).NumericCellValue, 9);
            Assert.Equal(-94.7d, pointItem.GetCell(9).NumericCellValue, 9);

            // 纯值项：实测与角度两列同填该值
            IRow valueItem = sheet.GetRow(2);
            Assert.Equal("H1.2-H1.1", valueItem.GetCell(7).StringCellValue);
            Assert.Equal(8.35d, valueItem.GetCell(8).NumericCellValue, 9);
            Assert.Equal(8.35d, valueItem.GetCell(9).NumericCellValue, 9);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    /// <summary>
    /// 老结构没有 N/A：未判定项在 xlsx「判断」列与汇总 CSV「{项}结果」列都落 NG，
    /// 而新结构同位置仍是 N/A（老结构专用口径不能外溢）。
    ///
    /// 为什么要单独钉：未判定项的 <c>IsOk</c> 恒为 true，直接取 <c>IsOk</c> 会写成 OK；
    /// 老程序只认 OK / NG 二选一，写 N/A 或 OK 与现场产物都对不上。
    /// </summary>
    [Fact]
    public void Write_LegacyLayout_UnjudgedItemRendersNg()
    {
        string root = NewTempRoot();
        try
        {
            (PersistencePayload basePayload, Dictionary<string, CurveData> inputs, _) = MakePayload();
            PersistencePayload payload = new()
            {
                SavedAt = basePayload.SavedAt,
                OverallOk = true,
                OverallLevel = "A",
                ItemResults =
                [
                    new TestItemResult
                    {
                        ItemName = "未判定项",
                        IsSuccess = true,
                        // 未判定（判定未参与）+ IsOk 默认 true：最容易被误写成 OK 的组合
                        IsJudged = false,
                        IsOk = true,
                        Level = "A",
                        Value = 1.5,
                        SortNumber = 1,
                        NodeId = "o1",
                        ShouldPersist = true,
                    },
                ],
                Entries = basePayload.Entries,
            };
            DateTime recordTime = new(2026, 5, 6, 7, 8, 9, 123, DateTimeKind.Local);

            // 老结构 xlsx：G:L 测试项表的「判断」列（第 11 列）
            string legacy = WriteLegacy(root, payload, inputs, recordTime, panelPng: null);
            using (FileStream stream = File.OpenRead(Path.Combine(legacy, XlsxFolder, "运行轮次1.xlsx")))
            {
                ISheet sheet = new XSSFWorkbook(stream).GetSheetAt(0);
                Assert.Equal("NG", sheet.GetRow(1).GetCell(11).StringCellValue);
            }

            // 老结构汇总 CSV：「未判定项结果」
            List<string> legacyRow = WriterHelpers.ParseCsvLine(
                File.ReadAllLines(Path.Combine(legacy, $"SN1{SummarySuffix}"))[1]);
            Assert.Equal("NG", legacyRow[8]);

            // 对照组：新结构同列仍是 N/A
            string current = CaseLayoutWriter.Write(
                CaseStorageLayout.Current,
                root,
                "档案A",
                1,
                "SN1",
                recordTime,
                payload,
                inputs,
                chartPng: null,
                panelPng: null,
                legacySchema: null,
                adapter: Adapter);
            List<string> currentRow = WriterHelpers.ParseCsvLine(
                File.ReadAllLines(Path.Combine(current, $"SN1{SummarySuffix}"))[1]);
            Assert.Equal("N/A", currentRow[6]);
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void Write_LegacyLayout_SecondWriteWithSameSerial_AllocatesNumberedDirectory()
    {
        string root = NewTempRoot();
        try
        {
            (PersistencePayload payload, Dictionary<string, CurveData> inputs, _) = MakePayload();
            DateTime recordTime = new(2026, 5, 6, 7, 8, 9, 123, DateTimeKind.Local);

            string first = WriteLegacy(root, payload, inputs, recordTime, panelPng: null);
            string second = WriteLegacy(root, payload, inputs, recordTime, panelPng: null);

            Assert.Equal("SN1", Path.GetFileName(first));
            Assert.Equal("SN1(1)", Path.GetFileName(second));
            // 每个明细目录各自从轮次 1 开始（去重发生在目录层，不在文件层）
            Assert.True(File.Exists(Path.Combine(second, "详细数据", "运行轮次_1.csv")));
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void Write_LegacyLayout_NullPanelPng_DoesNotCreateImageFolder()
    {
        string root = NewTempRoot();
        try
        {
            (PersistencePayload payload, Dictionary<string, CurveData> inputs, _) = MakePayload();

            string runDirectory = WriteLegacy(
                root, payload, inputs, new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Local), panelPng: null);

            // 无面板图 → 不建 图像存档 目录（与 ScreenshotFileWriter 的「无图不建目录」语义一致）
            Assert.False(Directory.Exists(Path.Combine(runDirectory, ImagesFolder)));
            Assert.True(File.Exists(Path.Combine(runDirectory, "详细数据", "运行轮次_1.csv")));
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void Write_LegacyLayout_WithoutSchema_Throws()
    {
        string root = NewTempRoot();
        try
        {
            (PersistencePayload payload, Dictionary<string, CurveData> inputs, _) = MakePayload();

            Assert.Throws<InvalidOperationException>(() => CaseLayoutWriter.Write(
                CaseStorageLayout.Legacy,
                root,
                "档案A",
                1,
                "SN1",
                new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Local),
                payload,
                inputs,
                chartPng: null,
                panelPng: null,
                legacySchema: null,
                adapter: Adapter));
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    [Fact]
    public void Write_CurrentLayout_KeepsDateFoldersAndCurveFolder()
    {
        // 对照组：同一份载荷走新结构 → 有 yyyy/MM/dd，曲线落在 曲线数据\{SourceName}.csv
        string root = NewTempRoot();
        try
        {
            (PersistencePayload payload, Dictionary<string, CurveData> inputs, _) = MakePayload();
            DateTime recordTime = new(2026, 5, 6, 7, 8, 9, 123, DateTimeKind.Local);

            string runDirectory = CaseLayoutWriter.Write(
                CaseStorageLayout.Current,
                root,
                "档案A",
                1,
                "SN1",
                recordTime,
                payload,
                inputs,
                chartPng: null,
                panelPng: null,
                legacySchema: null,
                adapter: Adapter);

            string relative = Path.GetRelativePath(root, runDirectory);
            Assert.Contains($"{Path.DirectorySeparatorChar}2026{Path.DirectorySeparatorChar}", relative);
            Assert.Contains($"{Path.DirectorySeparatorChar}05{Path.DirectorySeparatorChar}", relative);
            Assert.Contains($"{Path.DirectorySeparatorChar}06{Path.DirectorySeparatorChar}", relative);
            Assert.True(File.Exists(Path.Combine(runDirectory, CurveFolder, "Go.csv")));
            Assert.True(File.Exists(Path.Combine(runDirectory, $"SN1{SummarySuffix}")));
            Assert.False(File.Exists(Path.Combine(runDirectory, "详细数据", "运行轮次_1.csv")));
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    // ── 辅助 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 时间列保真：老程序存盘曲线的「时间（ms）」是不等间隔的真实采集时间
    /// （现场实测 206/210/214/216 …，间隔 2~4ms）。明细 CSV 与合成 xlsx 的 A 列
    /// 必须原样带过去，不能按 1ms 名义步长重编——时间列一编，测试项结果就跟老程序对不上。
    /// </summary>
    [Fact]
    public void Write_CurveWithAcquisitionTime_KeepsOriginalTimeColumn()
    {
        string root = NewTempRoot();
        try
        {
            (PersistencePayload payload, _, _) = MakePayload();
            CurveData total = new([0, 1, 2, 3], [10, 20, 30, 40], [206, 208, 210, 214]);
            Dictionary<string, CurveData> inputs = new(StringComparer.Ordinal) { ["Total"] = total };
            DateTime recordTime = new(2026, 5, 6, 7, 8, 9, 123, DateTimeKind.Local);

            string runDirectory = WriteLegacy(root, payload, inputs, recordTime, panelPng: null);

            string detail = Path.Combine(runDirectory, "详细数据", "运行轮次_1.csv");
            List<string> lines = [.. File.ReadAllLines(detail)];
            Assert.Equal(
                [206d, 208d, 210d, 214d],
                lines.Skip(1).Select(line => double.Parse(
                    WriterHelpers.ParseCsvLine(line)[0], System.Globalization.CultureInfo.InvariantCulture)));

            using FileStream stream = File.OpenRead(Path.Combine(runDirectory, XlsxFolder, "运行轮次1.xlsx"));
            XSSFWorkbook workbook = new(stream);
            ISheet sheet = workbook.GetSheetAt(0);
            Assert.Equal(
                [206d, 208d, 210d, 214d],
                Enumerable.Range(1, 4).Select(row => sheet.GetRow(row).GetCell(0).NumericCellValue));
        }
        finally
        {
            DeleteQuietly(root);
        }
    }

    /// <summary>1×1 PNG（面板图只要求是合法 PNG 头，尺寸用于 xlsx 嵌图锚点计算）</summary>
    private static byte[] TinyPng { get; } = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFAAH/q842iQAAAABJRU5ErkJggg==");

    private static string ImagesFolder => LanguageManager.Instance["TFW_ImagesFolder"];

    private static string XlsxFolder => LanguageManager.Instance["TFW_XlsxFolder"];

    private static string ResultFolder => LanguageManager.Instance["TFW_ResultFolder"];

    private static string SummarySuffix => LanguageManager.Instance["TFW_SummarySuffix"];

    private static string CurveFolder => LanguageManager.Instance["TFW_CurveFolder"];

    private static string StationFolder(int stationNumber) =>
        string.Format(LanguageManager.Instance["TFW_StationSuffix"], stationNumber);

    private static string WriteLegacy(
        string root,
        PersistencePayload payload,
        IReadOnlyDictionary<string, CurveData> inputs,
        DateTime recordTime,
        byte[]? panelPng)
    {
        return CaseLayoutWriter.Write(
            CaseStorageLayout.Legacy,
            root,
            "档案A",
            1,
            "SN1",
            recordTime,
            payload,
            inputs,
            chartPng: null,
            panelPng,
            legacySchema: Adapter.GetLegacyCurveFileSchema(),
            adapter: Adapter);
    }

    /// <summary>
    /// 载荷与输入：Go 段 + Back 段（拼回 = 总曲线），一条曲线持久化条目 + 一条测试项。
    /// 数值刻意带 4 位小数，用来验证老结构「3 位小数」的取整口径。
    /// </summary>
    private static (PersistencePayload Payload, Dictionary<string, CurveData> Inputs, CurveData Total) MakePayload()
    {
        CurveData go = new([-0.12345, 0.45678], [1.23456, 2.34567]);
        CurveData back = new([0, 1], [3.45678, 4.56789]);
        CurveData total = new(
            [.. go.X, .. back.X],
            [.. go.Y, .. back.Y]);

        Dictionary<string, CurveData> inputs = new(StringComparer.Ordinal)
        {
            ["Go"] = go,
            ["Back"] = back,
            ["Total"] = total,
        };

        PersistencePayload payload = new()
        {
            SavedAt = new DateTime(2026, 5, 6, 7, 8, 9, 123, DateTimeKind.Local),
            OverallOk = true,
            OverallLevel = "A",
            ItemResults =
            [
                new TestItemResult
                {
                    ItemName = "±5N.mm",
                    IsSuccess = true,
                    IsJudged = true,
                    IsOk = true,
                    Level = "A",
                    Value = 1.5,
                    SortNumber = 1,
                    NodeId = "o1",
                    ShouldPersist = true,
                },
            ],
            Entries =
            [
                new PersistenceEntry
                {
                    SourceName = "Go",
                    Kind = DataKind.Curve,
                    ExportToXlsx = true,
                    Curve = total,
                },
            ],
        };

        return (payload, inputs, total);
    }

    private static string NewTempRoot() =>
        Path.Combine(Path.GetTempPath(), "case-legacy-" + Guid.NewGuid().ToString("N"));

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
