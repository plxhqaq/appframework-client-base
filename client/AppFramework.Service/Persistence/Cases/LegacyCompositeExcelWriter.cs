using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;
using AppFramework.Service.Persistence.Writers;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;

namespace AppFramework.Service.Persistence.Cases
{
    /// <summary>
    /// 老程序「数据图片合成文件」xlsx 的结构复刻（仅批量导出为老程序格式时使用）。
    /// <para>
    /// 老程序现场输出的 <c>数据图片合成文件\运行轮次1.xlsx</c> 实测口径（直接解包 sheet1.xml 核对）：
    /// </para>
    /// <list type="bullet">
    /// <item>单 sheet，名为 <c>运行轮次N</c>（与文件名同）；</item>
    /// <item>A/B/C = <c>时间（ms）/角度（°）/扭矩（N.mm）</c>，<b>一条时间序列一列到底</b>
    ///       （5334 行，不按段/不按条目再分块）；</item>
    /// <item>G:L = 测试项表 <c>序号/分段区间/实测/角度/等级/判断</c>，只占数据前几行；</item>
    /// <item>测试项表下空一行，面板图锚在 G 列起（G9:O76）。</item>
    /// </list>
    /// <para>
    /// 新结构的 <see cref="CompositeExcelWriter"/> 是「每条曲线一组 *.X/*.Y 列块」，那是重构后加的，
    /// 老程序没有 —— 导出老程序格式必须按本类的版式写，否则现场对比会对不上。
    /// </para>
    /// </summary>
    internal static class LegacyCompositeExcelWriter
    {
        /// <summary>测试项区起始列（老程序固定 G 列，0 基索引 6）</summary>
        private const int ItemColumn = 6;

        /// <summary>测试项表头（与老程序 RefreshCalculate / RedrawingPanelUtils 的列名一致）</summary>
        private static readonly string[] ItemHeaders = ["序号", "分段区间", "实测", "角度", "等级", "判断"];

        /// <summary>嵌图纵向跨度（老程序锚点 G9:O76 = 68 行）</summary>
        private const int ImageRowSpan = 68;

        /// <summary>嵌图横向跨度（老程序锚点 G9:O76 = 9 列）</summary>
        private const int ImageColumnSpan = 9;

        /// <summary>
        /// 按老程序版式写「数据图片合成」xlsx。
        /// </summary>
        /// <param name="filePath">目标文件完整路径（目录不存在时自动创建）</param>
        /// <param name="sheetName">工作表名（老程序用文件名去扩展名，如「运行轮次1」）</param>
        /// <param name="payload">持久化载荷（测试项来自这里）</param>
        /// <param name="curve">总曲线（老程序只有这一条时间序列；null → 不写 A:C）</param>
        /// <param name="schema">老结构曲线文件规格（提供三列列头）</param>
        /// <param name="panelPng">整机工位面板图（null → 不嵌图）</param>
        public static void WriteAt(
            string filePath,
            string sheetName,
            PersistencePayload payload,
            CurveData? curve,
            CaseCurveFileSchema schema,
            byte[]? panelPng)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            ArgumentNullException.ThrowIfNull(payload);
            ArgumentNullException.ThrowIfNull(schema);

            bool hasCurve = curve is { Count: > 0 };
            if (!hasCurve && payload.ItemResults.Count == 0 && panelPng is null)
            {
                return;
            }

            XSSFWorkbook workbook = new();
            ISheet sheet = workbook.CreateSheet(CompositeExcelWriter.BuildSheetName(sheetName));
            IRow headerRow = CompositeExcelWriter.GetOrCreateRow(sheet, 0);

            // ── A/B/C：时间/角度/扭矩，一条序列一列到底（老程序不分段、不分条） ──
            headerRow.CreateCell(0).SetCellValue(schema.TimeColumnHeader);
            headerRow.CreateCell(1).SetCellValue(schema.XColumnHeader);
            headerRow.CreateCell(2).SetCellValue(schema.YColumnHeader);
            if (hasCurve)
            {
                for (int i = 0; i < curve.Count; i++)
                {
                    IRow row = CompositeExcelWriter.GetOrCreateRow(sheet, i + 1);
                    // 与「详细数据」CSV 同一口径：优先用曲线自带采集时间轴，无时间轴才按名义步长回退
                    row.CreateCell(0).SetCellValue(Math.Round(LegacyTestDataFileWriter.ResolveTimeMs(curve, i), 3));
                    row.CreateCell(1).SetCellValue(Math.Round(curve.X[i], 3));
                    row.CreateCell(2).SetCellValue(Math.Round(curve.Y[i], 3));
                }
            }

            // ── G:L：测试项表（数据自第 2 行） ──
            for (int i = 0; i < ItemHeaders.Length; i++)
            {
                headerRow.CreateCell(ItemColumn + i).SetCellValue(ItemHeaders[i]);
            }

            for (int itemIndex = 0; itemIndex < payload.ItemResults.Count; itemIndex++)
            {
                TestItemResult item = payload.ItemResults[itemIndex];
                IRow row = CompositeExcelWriter.GetOrCreateRow(sheet, itemIndex + 1);
                row.CreateCell(ItemColumn).SetCellValue(itemIndex + 1);
                row.CreateCell(ItemColumn + 1).SetCellValue(item.ItemName);

                // 老程序口径：「实测」= 标注点 Y（扭矩）、「角度」= 标注点 X（角度）；
                // 纯值项（无标注点）两列同填该值。取值规则与汇总 CSV / 面板表格共用。
                WriteItemValueCell(row.CreateCell(ItemColumn + 2), LegacyAxisValues.Load(item), item);
                WriteItemValueCell(row.CreateCell(ItemColumn + 3), LegacyAxisValues.Angle(item), item);

                row.CreateCell(ItemColumn + 4).SetCellValue(item.Level ?? string.Empty);
                // 老结构无 N/A 语义：未判定项一律 NG（与老结构汇总 CSV / 面板判断列同口径）
                row.CreateCell(ItemColumn + 5).SetCellValue(WriterHelpers.DescribeLegacyJudgeResult(item));
            }

            // ── 嵌图：测试项表下空一行，锚点 G 列起、68 行高（与老程序 G9:O76 同锚点） ──
            if (panelPng is not null)
            {
                int anchorRow = payload.ItemResults.Count + 2;
                int pictureIndex = workbook.AddPicture(panelPng, PictureType.PNG);
                IDrawing drawing = sheet.CreateDrawingPatriarch();
                IClientAnchor anchor = drawing.CreateAnchor(
                    0, 0, 0, 0, ItemColumn, anchorRow, ItemColumn + ImageColumnSpan, anchorRow + ImageRowSpan);
                drawing.CreatePicture(anchor, pictureIndex);
            }

            string? folderPath = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(folderPath))
            {
                Directory.CreateDirectory(folderPath);
            }

            using FileStream stream = new(filePath, FileMode.Create, FileAccess.Write);
            workbook.Write(stream);
        }

        /// <summary>
        /// 测试项表数值格：有数值就写数值，字符串项（无数值）落原文。不取整：老程序这六列是显示值。
        /// </summary>
        private static void WriteItemValueCell(ICell cell, double? value, TestItemResult item)
        {
            if (value.HasValue)
            {
                cell.SetCellValue(value.Value);
                return;
            }

            cell.SetCellValue(item.StringValue ?? string.Empty);
        }
    }
}
