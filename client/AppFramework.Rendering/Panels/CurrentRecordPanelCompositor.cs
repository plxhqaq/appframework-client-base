using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;
using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Cases;
using AppFramework.Service.Persistence.Models;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfMedia = System.Windows.Media;
using WpfImaging = System.Windows.Media.Imaging;
using WpfThreading = System.Windows.Threading;

namespace AppFramework.Rendering.Panels
{
    /// <summary>
    /// 新结构「数据面板」合成器：离屏 WPF 面板，固定尺寸，<c>RenderTargetBitmap</c> 出图。
    /// <para>
    /// 语义声明：新结构的 <c>图像存档\工位.png</c> 从「主页截图」改为「离屏数据面板」——
    /// 信息项相同（序列号/工位/时间/档案/图表/测试项/等级结果），版式不同但可复现。
    /// 批量导出跑在后台线程，主页截图（依赖 <c>IsLoaded</c> 与实时布局）不可得，这是必要口径变更。
    /// </para>
    /// <para>
    /// <c>RenderTargetBitmap</c> 需要 <see cref="WpfThreading.Dispatcher"/>：本类自建专用 Dispatcher 线程并复用，
    /// 不依赖宿主 UI 线程（与 <see cref="LegacyWinFormsPanelCompositor"/> 自建 STA 线程同理）。
    /// </para>
    /// </summary>
    public static class CurrentRecordPanelCompositor
    {
        /// <summary>面板宽度（与图表默认画布同口径，固定值以便复现）</summary>
        public const int PanelWidth = 1280;

        /// <summary>面板高度</summary>
        public const int PanelHeight = 720;

        private const string BackgroundHex = "#1F1F1F";
        private const string BorderHex = "#3A3A3A";
        private const string TextHex = "#E8E8E8";
        private const string SecondaryTextHex = "#9A9A9A";
        private const string ChartBackgroundHex = "#FFFFFF";
        private const string SuccessHex = "#52C41A";
        private const string DangerHex = "#FF4D4F";
        private const string DefaultFontFamily = "Microsoft YaHei UI";

        private static readonly Lazy<WpfThreading.Dispatcher> RenderDispatcher =
            new(StartDispatcherThread, LazyThreadSafetyMode.ExecutionAndPublication);

        /// <summary>
        /// 合成一条明细的数据面板图。
        /// </summary>
        /// <param name="request">渲染请求</param>
        /// <param name="chartPng">图表 PNG（贴到面板中段；null → 该区域留空）</param>
        /// <param name="warnings">非致命问题收集器（已本地化文案）</param>
        /// <param name="token">取消令牌</param>
        public static byte[] Render(
            CaseImageRequest request, byte[]? chartPng, IList<string>? warnings, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(request);
            token.ThrowIfCancellationRequested();

            return RenderDispatcher.Value.Invoke(
                () => RenderCore(request, chartPng, warnings, token));
        }

        private static byte[] RenderCore(
            CaseImageRequest request, byte[]? chartPng, IList<string>? warnings, CancellationToken token)
        {
            CaseRecord caseInfo = request.Case;
            PersistencePayload payload = request.Payload;

            WpfControls.Border root = new()
            {
                Width = PanelWidth,
                Height = PanelHeight,
                Background = CreateBrush(BackgroundHex),
                BorderBrush = CreateBrush(BorderHex),
                BorderThickness = new Wpf.Thickness(1),
                Padding = new Wpf.Thickness(24),
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };

            WpfControls.Grid layout = new();
            layout.RowDefinitions.Add(new WpfControls.RowDefinition { Height = Wpf.GridLength.Auto });
            layout.RowDefinitions.Add(new WpfControls.RowDefinition { Height = Wpf.GridLength.Auto });
            layout.RowDefinitions.Add(new WpfControls.RowDefinition { Height = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            layout.RowDefinitions.Add(new WpfControls.RowDefinition { Height = Wpf.GridLength.Auto });
            root.Child = layout;

            // Row0：标题 + 等级结果
            layout.Children.Add(BuildHeader(caseInfo, payload, warnings));

            // Row1：信息行（序列号 / 工位 / 时间 / 档案）
            WpfControls.TextBlock info = BuildInfoLine(caseInfo);
            WpfControls.Grid.SetRow(info, 1);
            layout.Children.Add(info);

            // Row2：图表
            WpfControls.Border chartHost = new()
            {
                Background = CreateBrush(ChartBackgroundHex),
                Margin = new Wpf.Thickness(0, 14, 0, 14),
                Child = BuildChartImage(chartPng, warnings)
            };
            WpfControls.Grid.SetRow(chartHost, 2);
            layout.Children.Add(chartHost);

            // Row3：测试项列表
            WpfControls.Border itemHost = new()
            {
                Background = CreateBrush("#262626"),
                BorderBrush = CreateBrush(BorderHex),
                BorderThickness = new Wpf.Thickness(1),
                Padding = new Wpf.Thickness(12, 8, 12, 8),
                Child = BuildTestItems(payload)
            };
            WpfControls.Grid.SetRow(itemHost, 3);
            layout.Children.Add(itemHost);

            token.ThrowIfCancellationRequested();

            layout.Measure(new Wpf.Size(PanelWidth, PanelHeight));
            layout.Arrange(new Wpf.Rect(0, 0, PanelWidth, PanelHeight));
            layout.UpdateLayout();

            WpfImaging.RenderTargetBitmap bitmap = new(PanelWidth, PanelHeight, 96, 96, WpfMedia.PixelFormats.Pbgra32);
            bitmap.Render(root);

            WpfImaging.PngBitmapEncoder encoder = new();
            encoder.Frames.Add(WpfImaging.BitmapFrame.Create(bitmap));

            using MemoryStream output = new();
            encoder.Save(output);
            return output.ToArray();
        }

        private static WpfControls.Grid BuildHeader(
            CaseRecord caseInfo, PersistencePayload payload, IList<string>? warnings)
        {
            WpfControls.Grid header = new();
            header.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            header.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

            WpfControls.TextBlock title = CreateText(
                string.IsNullOrWhiteSpace(caseInfo.ArchiveName) ? caseInfo.SerialNumber : caseInfo.ArchiveName!,
                28,
                true,
                TextHex);
            header.Children.Add(title);

            string result = payload.OverallOk
                ? LanguageManager.Instance["PRV_BatchResultOk"]
                : LanguageManager.Instance["PRV_BatchResultNg"];
            if (string.IsNullOrWhiteSpace(result) || result.StartsWith('['))
            {
                // resx 缺键时 LanguageManager 会回退成 "[KEY]"：面板上不要出现这种痕迹
                warnings?.Add(string.Format(
                    CultureInfo.CurrentCulture,
                    LanguageManager.Instance["PRV_BatchWarnPanelPlaceholderFormat"],
                    "PRV_BatchResultOk/PRV_BatchResultNg"));
                result = payload.OverallOk ? "OK" : "NG";
            }

            WpfControls.Border badge = new()
            {
                Background = CreateBrush(payload.OverallOk ? SuccessHex : DangerHex),
                Padding = new Wpf.Thickness(18, 4, 18, 4),
                HorizontalAlignment = Wpf.HorizontalAlignment.Right,
                VerticalAlignment = Wpf.VerticalAlignment.Center,
                Child = CreateText(result, 22, true, "#FFFFFF")
            };
            WpfControls.Grid.SetColumn(badge, 1);
            header.Children.Add(badge);

            return header;
        }

        private static WpfControls.TextBlock BuildInfoLine(CaseRecord caseInfo)
        {
            string text = string.Join(
                "    ",
                FormatField(LanguageManager.Instance["RQW_SerialNumberHeader"], caseInfo.SerialNumber),
                FormatField(LanguageManager.Instance["RQW_WorkStationNumberHeader"], caseInfo.StationNumber.ToString(CultureInfo.CurrentCulture)),
                FormatField(LanguageManager.Instance["RQW_TestTimeHeader"], caseInfo.RecordTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
                FormatField(LanguageManager.Instance["BK_KindProfile"], caseInfo.ArchiveName ?? string.Empty));

            WpfControls.TextBlock line = CreateText(text, 16, false, SecondaryTextHex);
            line.Margin = new Wpf.Thickness(0, 6, 0, 0);
            return line;
        }

        private static Wpf.FrameworkElement BuildChartImage(byte[]? chartPng, IList<string>? warnings)
        {
            if (chartPng is not { Length: > 0 })
            {
                return new WpfControls.Border();
            }

            try
            {
                using MemoryStream stream = new(chartPng);
                WpfImaging.BitmapImage image = new();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();

                return new WpfControls.Image
                {
                    Source = image,
                    Stretch = WpfMedia.Stretch.Uniform
                };
            }
            catch (Exception ex) when (ex is NotSupportedException or ArgumentException or IOException)
            {
                warnings?.Add(string.Format(
                    CultureInfo.CurrentCulture,
                    LanguageManager.Instance["PRV_BatchWarnImageFormat"],
                    LanguageManager.Instance["PRV_BatchChartKind"],
                    ex.Message));
                return new WpfControls.Border();
            }
        }

        private static WpfControls.StackPanel BuildTestItems(PersistencePayload payload)
        {
            WpfControls.StackPanel container = new();

            foreach (TestItemResult item in payload.ItemResults)
            {
                container.Children.Add(BuildTestItemRow(item));
            }

            return container;
        }

        private static WpfControls.Grid BuildTestItemRow(TestItemResult item)
        {
            WpfControls.Grid row = new() { Margin = new Wpf.Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(140) });
            row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(140) });
            row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(90) });

            row.Children.Add(CreateText(item.ItemName, 15, false, TextHex));

            string value = item.Value.HasValue
                ? item.Value.Value.ToString("0.###", CultureInfo.CurrentCulture)
                : item.StringValue ?? string.Empty;
            WpfControls.TextBlock valueText = CreateText(value, 15, false, TextHex);
            valueText.TextAlignment = Wpf.TextAlignment.Right;
            WpfControls.Grid.SetColumn(valueText, 1);
            row.Children.Add(valueText);

            WpfControls.TextBlock levelText = CreateText(item.Level ?? string.Empty, 15, false, SecondaryTextHex);
            levelText.TextAlignment = Wpf.TextAlignment.Right;
            WpfControls.Grid.SetColumn(levelText, 2);
            row.Children.Add(levelText);

            string result = item.IsJudged ? (item.IsOk ? "OK" : "NG") : "N/A";
            WpfControls.TextBlock resultText = CreateText(
                result,
                15,
                item.IsJudged,
                item.IsJudged ? (item.IsOk ? SuccessHex : DangerHex) : SecondaryTextHex);
            resultText.TextAlignment = Wpf.TextAlignment.Right;
            WpfControls.Grid.SetColumn(resultText, 3);
            row.Children.Add(resultText);

            return row;
        }

        private static string FormatField(string label, string value)
        {
            return $"{label}: {value}";
        }

        private static WpfControls.TextBlock CreateText(string text, double fontSize, bool bold, string colorHex)
        {
            return new WpfControls.TextBlock
            {
                Text = text ?? string.Empty,
                FontFamily = new WpfMedia.FontFamily(DefaultFontFamily),
                FontSize = fontSize,
                FontWeight = bold ? Wpf.FontWeights.SemiBold : Wpf.FontWeights.Normal,
                Foreground = CreateBrush(colorHex),
                TextTrimming = Wpf.TextTrimming.CharacterEllipsis,
                VerticalAlignment = Wpf.VerticalAlignment.Center
            };
        }

        /// <summary>解析 "#RRGGBB"（解析失败回退透明）</summary>
        private static WpfMedia.Brush CreateBrush(string? hex)
        {
            WpfMedia.Brush brush = new WpfMedia.SolidColorBrush(WpfMedia.Colors.Transparent);
            if (string.IsNullOrWhiteSpace(hex))
            {
                brush.Freeze();
                return brush;
            }

            try
            {
                brush = (WpfMedia.Brush)new WpfMedia.BrushConverter().ConvertFromInvariantString(hex)!;
            }
            catch (FormatException)
            {
                brush = new WpfMedia.SolidColorBrush(WpfMedia.Colors.Transparent);
            }
            catch (NotSupportedException)
            {
                brush = new WpfMedia.SolidColorBrush(WpfMedia.Colors.Transparent);
            }

            brush.Freeze();
            return brush;
        }

        /// <summary>自建专用 Dispatcher 线程（STA + MessageLoop），进程内复用。</summary>
        private static WpfThreading.Dispatcher StartDispatcherThread()
        {
            WpfThreading.Dispatcher? dispatcher = null;
            using ManualResetEventSlim ready = new(false);

            Thread thread = new(() =>
            {
                dispatcher = WpfThreading.Dispatcher.CurrentDispatcher;
                ready.Set();
                WpfThreading.Dispatcher.Run();
            })
            {
                IsBackground = true,
                Name = "CaseImageWpf"
            };

            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();

            return dispatcher ?? throw new InvalidOperationException("WPF 渲染 Dispatcher 启动失败。");
        }
    }
}
