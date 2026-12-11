using System.Buffers.Binary;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;

namespace AppFramework.Service.Persistence.Writers
{
    /// <summary>
    /// 数据图片合成 XLSX 写入器。
    /// 曲线数据按条分块 + 测试项表 + 嵌图（面板截图优先，无则图表截图）。
    /// </summary>
    internal static class CompositeExcelWriter
    {
        /// <summary>Excel 默认单列像素宽（8.43 字符，Calibri 11 按 96 DPI 渲染为 64px）</summary>
        private const int XlsxColumnWidthPixels = 64;

        /// <summary>Excel 默认单行像素高（15pt = 20px）</summary>
        private const int XlsxRowHeightPixels = 20;

        /// <summary>EMU/像素（914400 EMU/英寸 ÷ 96 DPI）</summary>
        private const int EmuPerPixel = 9525;

        /// <summary>
        /// 写「数据图片合成」xlsx（新结构落盘路径：{runDirectory}\{数据图片合成文件}\{directoryName}.xlsx）。
        /// 内容见 <see cref="WriteAt"/>。
        /// </summary>
        public static void Write(string runDirectory, string directoryName, PersistencePayload payload, byte[]? chartPng, byte[]? panelPng)
        {
            string folder = Path.Combine(runDirectory, WriterHelpers.XlsxFolderName);
            WriteAt(Path.Combine(folder, $"{directoryName}.xlsx"), directoryName, payload, chartPng, panelPng);
        }

        /// <summary>
        /// 写「数据图片合成」xlsx 到指定路径（老结构批量导出需要自定义目录/文件名时使用；表结构完全相同）。
        /// 曲线数据按条分块（第 i 条占列 3i/3i+1，列头 {条目名}.X / {条目名}.Y，块间空一列）
        /// + 测试项表（序号/测试项/实测值/角度/等级/结果）+ 嵌图（面板截图优先，无则图表截图；
        /// 按原始宽高比适配显示，不拉伸）。三类内容全空时不生成文件。
        /// </summary>
        /// <param name="filePath">目标文件完整路径（目录不存在时自动创建）</param>
        /// <param name="sheetName">工作表名（非法字符会被替换）</param>
        /// <param name="payload">持久化载荷</param>
        /// <param name="chartPng">图表截图 PNG</param>
        /// <param name="panelPng">工位面板截图 PNG</param>
        public static void WriteAt(string filePath, string sheetName, PersistencePayload payload, byte[]? chartPng, byte[]? panelPng)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            ArgumentNullException.ThrowIfNull(payload);

            List<PersistenceEntry> curves = payload.Entries
                .Where(entry => entry.Kind == DataKind.Curve && entry.ExportToXlsx && entry.Curve is { Count: > 0 })
                .ToList();
            byte[]? image = panelPng ?? chartPng;
            if (curves.Count == 0 && payload.ItemResults.Count == 0 && image is null)
            {
                return;
            }

            XSSFWorkbook workbook = new();
            ISheet sheet = workbook.CreateSheet(BuildSheetName(sheetName));
            IRow headerRow = GetOrCreateRow(sheet, 0);

            // 曲线区：数据自第 1 行，数值写数字单元格，长度不足空置；第 i 条曲线占列 3i（.X）与 3i+1（.Y），列 3i+2 留空（块间间隔一列）
            for (int i = 0; i < curves.Count; i++)
            {
                PersistenceEntry entry = curves[i];
                CurveData curve = entry.Curve!;
                int xColumn = 3 * i;
                headerRow.CreateCell(xColumn).SetCellValue($"{entry.SourceName}.X");
                headerRow.CreateCell(xColumn + 1).SetCellValue($"{entry.SourceName}.Y");
                for (int pointIndex = 0; pointIndex < curve.Count; pointIndex++)
                {
                    IRow row = GetOrCreateRow(sheet, pointIndex + 1);
                    row.CreateCell(xColumn).SetCellValue(curve.X[pointIndex]);
                    row.CreateCell(xColumn + 1).SetCellValue(curve.Y[pointIndex]);
                }
            }

            // 测试项区：起始列 3n（无曲线则 0），第 0 行表头，数据自第 1 行
            int itemColumn = 3 * curves.Count;
            string[] itemHeaders = ["序号", "测试项", "实测值", "角度", "等级", "结果"];
            for (int i = 0; i < itemHeaders.Length; i++)
            {
                headerRow.CreateCell(itemColumn + i).SetCellValue(itemHeaders[i]);
            }
            for (int itemIndex = 0; itemIndex < payload.ItemResults.Count; itemIndex++)
            {
                TestItemResult item = payload.ItemResults[itemIndex];
                IRow row = GetOrCreateRow(sheet, itemIndex + 1);
                row.CreateCell(itemColumn).SetCellValue(itemIndex + 1);
                row.CreateCell(itemColumn + 1).SetCellValue(item.ItemName);
                // 与老程序口径一致：「实测值」= 标注点 Y、「角度」= 标注点 X（纯值项两列同填该值），
                // 避免点类型只择一轴输出导致另一轴留空。
                WriteItemValueCell(row.CreateCell(itemColumn + 2), LegacyAxisValues.Load(item), item);
                WriteItemValueCell(row.CreateCell(itemColumn + 3), LegacyAxisValues.Angle(item), item);
                row.CreateCell(itemColumn + 4).SetCellValue(item.Level ?? string.Empty);
                row.CreateCell(itemColumn + 5).SetCellValue(WriterHelpers.DescribeJudgeResult(item));
            }

            // 图像：测试项区下方空一行，锚点 (3n, 末行+1)；显示尺寸按原始宽高比适配（≤10 列 × 68 行、不放大），避免拉伸变形
            if (image is not null)
            {
                int anchorRow = payload.ItemResults.Count + 1;
                int pictureIndex = workbook.AddPicture(image, PictureType.PNG);
                IDrawing drawing = sheet.CreateDrawingPatriarch();
                (int columnSpan, int dx2, int rowSpan, int dy2) = ComputeImageAnchorSpan(image);
                IClientAnchor anchor = drawing.CreateAnchor(0, 0, dx2, dy2, itemColumn, anchorRow, itemColumn + columnSpan, anchorRow + rowSpan);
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
        /// 计算嵌图锚点跨度：按图像原始宽高比缩放显示尺寸（不超过 10 列 × 68 行且不放大），
        /// 返回 (整列数, 列内余量 EMU, 整行数, 行内余量 EMU)；非 PNG/尺寸不可读时回退原固定跨度。
        /// </summary>
        private static (int ColumnSpan, int Dx2Emu, int RowSpan, int Dy2Emu) ComputeImageAnchorSpan(byte[] image)
        {
            const int maxColumnSpan = 10;
            const int maxRowSpan = 68;
            (int pixelWidth, int pixelHeight)? size = TryReadPngPixelSize(image);
            if (size is not { } png)
            {
                return (maxColumnSpan, 0, maxRowSpan, 0);
            }

            double scale = Math.Min(1d, Math.Min(
                maxColumnSpan * (double)XlsxColumnWidthPixels / png.pixelWidth,
                maxRowSpan * (double)XlsxRowHeightPixels / png.pixelHeight));
            int width = Math.Max(1, (int)Math.Round(png.pixelWidth * scale));
            int height = Math.Max(1, (int)Math.Round(png.pixelHeight * scale));
            return (width / XlsxColumnWidthPixels, width % XlsxColumnWidthPixels * EmuPerPixel,
                    height / XlsxRowHeightPixels, height % XlsxRowHeightPixels * EmuPerPixel);
        }

        /// <summary>
        /// 读取 PNG 像素尺寸（签名后的 IHDR 宽高，大端）；非 PNG 或尺寸非法时返回 null
        /// </summary>
        private static (int Width, int Height)? TryReadPngPixelSize(byte[] image)
        {
            if (image.Length < 24
                || image[0] != 0x89 || image[1] != 0x50 || image[2] != 0x4E || image[3] != 0x47)
            {
                return null;
            }

            int width = BinaryPrimitives.ReadInt32BigEndian(image.AsSpan(16, 4));
            int height = BinaryPrimitives.ReadInt32BigEndian(image.AsSpan(20, 4));
            return width > 0 && height > 0 ? (width, height) : null;
        }

        /// <summary>
        /// 测试项数值格：有数值就写数值，字符串项（无数值）落原文。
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

        /// <summary>
        /// 生成工作表名：替换 Excel 非法字符（[]:/\?*），空名兜底 Sheet1，超 31 字符截断
        /// <para>internal：老结构 xlsx（LegacyCompositeExcelWriter）复用同一口径。</para>
        /// </summary>
        internal static string BuildSheetName(string name)
        {
            HashSet<char> invalid = ['\\', '/', '?', '*', '[', ']', ':'];
            string cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
            if (cleaned.Length == 0)
            {
                cleaned = "Sheet1";
            }
            return cleaned.Length > 31 ? cleaned[..31] : cleaned;
        }

        /// <summary>
        /// 取指定行（不存在则创建；曲线区与测试项区共用行 0 表头时避免重复创建）
        /// <para>internal：老结构 xlsx（LegacyCompositeExcelWriter）复用同一口径。</para>
        /// </summary>
        internal static IRow GetOrCreateRow(ISheet sheet, int rowIndex)
        {
            return sheet.GetRow(rowIndex) ?? sheet.CreateRow(rowIndex);
        }
    }
}
