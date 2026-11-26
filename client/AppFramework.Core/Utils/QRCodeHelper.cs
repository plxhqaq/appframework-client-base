// ============================================================================
//  文件：QRCodeHelper.cs
//  说明：二维码工具（ZXing.Net）。与旧程序 QRCodeUtils 等价的 WPF 实现：
//        Generate 按指定像素生成黑白位图（编码参数与旧程序一致：UTF-8、DisableECI、
//        边距 1）；ComposeExportImage 在二维码下方合成标题条（500×500 二维码 +
//        100 高标题条，白底黑字居中，超宽自动缩小字号）；Save 按扩展名选择
//        PNG/BMP/JPEG 编码保存。
// ============================================================================

using System.Globalization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZXing;
using ZXing.Common;

namespace AppFramework.Core.Utils
{
    /// <summary>二维码生成与图片导出工具</summary>
    public static class QRCodeHelper
    {
        /// <summary>导出图片二维码边长(px)（与旧程序"另存为图片"一致）</summary>
        public const int ExportSize = 500;

        /// <summary>导出图片标题条高度(px)（与旧程序一致）</summary>
        public const int ExportTitleHeight = 100;

        /// <summary>标题初始字号(px)（与旧程序一致）</summary>
        private const double TitleFontSize = 60;

        /// <summary>
        /// 生成二维码位图（像素级黑/白，BGRA32）。
        /// 编码参数与旧程序一致：UTF-8、DisableECI、边距 1。
        /// </summary>
        public static BitmapSource Generate(string text, int width, int height)
        {
            MultiFormatWriter writer = new();
            Dictionary<EncodeHintType, object> hints = new()
            {
                { EncodeHintType.CHARACTER_SET, "UTF-8" },
                { EncodeHintType.DISABLE_ECI, true },
                { EncodeHintType.MARGIN, 1 },
            };

            BitMatrix matrix = writer.encode(text, BarcodeFormat.QR_CODE, width, height, hints);

            // BGRA32：0xFF000000 黑 / 0xFFFFFFFF 白（小端内存序即 B,G,R,A）
            int[] pixels = new int[matrix.Width * matrix.Height];
            for (int y = 0; y < matrix.Height; y++)
            {
                int offset = y * matrix.Width;
                for (int x = 0; x < matrix.Width; x++)
                {
                    pixels[offset + x] = matrix[x, y] ? unchecked((int)0xFF000000) : unchecked((int)0xFFFFFFFF);
                }
            }

            BitmapSource bitmap = BitmapSource.Create(
                matrix.Width, matrix.Height, 96, 96, PixelFormats.Bgra32, null, pixels, matrix.Width * 4);
            bitmap.Freeze();
            return bitmap;
        }

        /// <summary>
        /// 合成导出图片：500×500 二维码下方附加同宽标题条（白底黑字居中，
        /// 字号超宽时逐步缩小），对应旧程序"另存为图片"的输出布局。
        /// </summary>
        public static BitmapSource ComposeExportImage(BitmapSource qrCode, string title)
        {
            int width = ExportSize;
            int height = ExportSize + ExportTitleHeight;

            DrawingVisual visual = new();
            using (DrawingContext context = visual.RenderOpen())
            {
                context.DrawRectangle(System.Windows.Media.Brushes.White, null, new System.Windows.Rect(0, 0, width, height));
                context.DrawImage(qrCode, new System.Windows.Rect(0, 0, ExportSize, ExportSize));
                FormattedText text = CreateTitleText(title, width);
                context.DrawText(text, new System.Windows.Point((width - text.Width) / 2, ExportSize + 10));
            }

            RenderTargetBitmap bitmap = new(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }

        /// <summary>按文件扩展名编码保存（png/bmp/jpg/jpeg；缺省 png）</summary>
        public static void Save(BitmapSource image, string path)
        {
            BitmapEncoder encoder = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".bmp" => new BmpBitmapEncoder(),
                ".jpg" or ".jpeg" => new JpegBitmapEncoder(),
                _ => new PngBitmapEncoder(),
            };
            encoder.Frames.Add(BitmapFrame.Create(image));
            using FileStream stream = File.Create(path);
            encoder.Save(stream);
        }

        /// <summary>创建标题文本（字号超宽时逐步缩小，对应旧程序处理）</summary>
        private static FormattedText CreateTitleText(string title, double maxWidth)
        {
            double fontSize = TitleFontSize;
            FormattedText text = CreateFormattedText(title, fontSize);
            while (text.Width >= maxWidth && fontSize > 8)
            {
                fontSize -= 0.5;
                text = CreateFormattedText(title, fontSize);
            }
            return text;
        }

        private static FormattedText CreateFormattedText(string title, double fontSize)
            => new(
                title,
                CultureInfo.CurrentUICulture,
                System.Windows.FlowDirection.LeftToRight,
                new Typeface(
                    new System.Windows.Media.FontFamily("Microsoft YaHei"),
                    System.Windows.FontStyles.Normal,
                    System.Windows.FontWeights.Bold,
                    System.Windows.FontStretches.Normal),
                fontSize,
                System.Windows.Media.Brushes.Black,
                1.0);
    }
}
