using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AppFramework.Core.Config.Model;
using AppFramework.Services;
using Cursors = System.Windows.Input.Cursors;
using Drawing = System.Drawing;
using DrawingImaging = System.Drawing.Imaging;
using MediaBrushes = System.Windows.Media.Brushes;
// 别名：宿主工程同时开 WinForms+WPF，Color/Brush/Brushes/Cursors/Point/Size 会二义（CS0104），WPF 侧全部限定；
// 截屏取色所需的 System.Drawing 类型整体冠以 Drawing / DrawingImaging 前缀，避免与 WPF 同名类型冲突。
using MediaColor = System.Windows.Media.Color;
using MediaSolidBrush = System.Windows.Media.SolidColorBrush;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace AppFramework.View.Archive
{
    /// <summary>
    /// 自研颜色选择器窗口：由 <see cref="AppFramework.ViewModels.Archive.ColorPickerLauncher"/> 模态打开，
    /// 返回选中的 <see cref="SelectedHex"/>（HC 十六进制格式：不透明为 "#RRGGBB"，含透明度为 "#AARRGGBB"；
    /// 下游 <see cref="ColorEntry.Normalize"/> 会规范为 "#RRGGBB"）。
    /// 布局逐件复刻 HandyControl ColorPickerBaseStyle.xaml：SV 色域方块 + [吸管 + 圆形预览 + 横向彩虹色相滑块 +
    /// 横向透明度滑块] + HEX / R-G-B-A 切换 + 预设色板 + 确定/取消。
    /// 本窗只保留“选色”；预设色板的增删一律走 ColorPaletteEditorWindow（“管理色板”入口），避免两个窗互相同步失败。
    /// 色值以 HSV 为真源；色相方向与 HC 彩虹条一致：滑块位置 t(0→1) 对应 hue = 360*(1-t)。
    /// alpha 独立维护，用于编辑与预览（圆形预览用棋盘底透出透明度）。
    /// </summary>
    public partial class ColorPickerWindow : AppFramework.UI.Controls.AntWindow
    {
        // SV / 滑块指示点尺寸（与 XAML 样式对应）。SV 方块与两条滑块的实际宽高由布局决定，
        // 拖拽与定位一律用 ActualWidth/ActualHeight，故放大窗口或改窗口大小都不会错位。
        private const double SvThumbSize = 16;
        private const double SliderThumbSize = 18;

        private bool _syncing;
        private bool _dragSv;
        private bool _dragHue;
        private bool _dragOpacity;
        private bool _showRgb = true;

        // HSV 真源：hue 0-360，sat / val 0-1，alpha 0-255
        private double _hue;
        private double _sat;
        private double _val = 1;
        private double _alpha = 255;
        private MediaColor _currentColor = MediaColor.FromRgb(255, 255, 255);

        /// <summary>确定后的颜色（HC 十六进制格式）；取消时无副作用。</summary>
        public string SelectedHex { get; private set; } = string.Empty;

        public ColorPickerWindow()
        {
            InitializeComponent();

            SvBorder.MouseLeftButtonDown += OnSvDown;
            SvBorder.MouseMove += OnSvMove;
            SvBorder.MouseLeftButtonUp += OnSvUp;
            HueBorder.MouseLeftButtonDown += OnHueDown;
            HueBorder.MouseMove += OnHueMove;
            HueBorder.MouseLeftButtonUp += OnHueUp;
            OpacityBorder.MouseLeftButtonDown += OnOpacityDown;
            OpacityBorder.MouseMove += OnOpacityMove;
            OpacityBorder.MouseLeftButtonUp += OnOpacityUp;

            // 滑块在 * 列、SV 方块随窗口缩放：尺寸就绪后重定位指示点
            SvBorder.SizeChanged += (_, _) => RepositionThumbs();
            HueBorder.SizeChanged += (_, _) => RepositionThumbs();
            OpacityBorder.SizeChanged += (_, _) => RepositionThumbs();
            Loaded += (_, _) => RepositionThumbs();

            BuildSwatches();
            ApplyHsv();
        }

        /// <summary>以当前色值预选（启动器在 ShowDialog 之前调用；非法/空则保持默认白色）。支持含 alpha 的十六进制。</summary>
        public void Initialize(string? current)
        {
            if (TryParse(current) is { } c)
            {
                _alpha = c.A;
                RgbToHsv(c.R, c.G, c.B, out _hue, out _sat, out _val);
            }

            ApplyHsv();
            RepositionThumbs();
        }

        #region 色板芯片（预设，同 HC PART_PanelColor；仅取色，增删走“管理色板”窗）

        /// <summary>把统一命名色板平铺成可点选的色块芯片。</summary>
        private void BuildSwatches()
        {
            SwatchPanel.Children.Clear();
            foreach (ColorEntry entry in ColorPaletteManager.Palette)
            {
                string hex = ColorEntry.Normalize(entry.HexValue);
                if (hex.Length == 0 || TryParse(hex) is not { } c)
                {
                    continue;
                }

                MediaSolidBrush fill = Freeze(new MediaSolidBrush(MediaColor.FromRgb(c.R, c.G, c.B)));
                Border chip = new()
                {
                    Width = 24,
                    Height = 24,
                    Margin = new Thickness(6),
                    CornerRadius = new CornerRadius(3),
                    Background = fill,
                    BorderBrush = MediaBrushes.Gray,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    ToolTip = string.IsNullOrEmpty(entry.Name) ? hex : entry.Name + "  " + hex,
                    Tag = hex,
                };
                chip.MouseLeftButtonUp += OnSwatchClick;
                SwatchPanel.Children.Add(chip);
            }
        }

        private void OnSwatchClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is Border { Tag: string hex } && TryParse(hex) is { } c)
            {
                _alpha = 255; // 同 HC：点预设重置为不透明
                RgbToHsv(c.R, c.G, c.B, out _hue, out _sat, out _val);
                ApplyHsv();
            }
        }

        #endregion

        #region 拖拽（SV / 色相 / 透明度）

        private void OnSvDown(object sender, MouseButtonEventArgs e)
        {
            _dragSv = true;
            SvBorder.CaptureMouse();
            UpdateFromSvPoint(e.GetPosition(SvBorder));
        }

        private void OnSvMove(object sender, MouseEventArgs e)
        {
            if (_dragSv)
            {
                UpdateFromSvPoint(e.GetPosition(SvBorder));
            }
        }

        private void OnSvUp(object sender, MouseButtonEventArgs e)
        {
            _dragSv = false;
            SvBorder.ReleaseMouseCapture();
        }

        private void UpdateFromSvPoint(Point p)
        {
            double w = SvBorder.ActualWidth;
            double h = SvBorder.ActualHeight;
            if (w <= 0 || h <= 0)
            {
                return;
            }

            _sat = Clamp(p.X / w, 0, 1);
            _val = Clamp(1 - p.Y / h, 0, 1);
            ApplyHsv();
        }

        private void OnHueDown(object sender, MouseButtonEventArgs e)
        {
            _dragHue = true;
            HueBorder.CaptureMouse();
            UpdateFromHuePoint(e.GetPosition(HueBorder));
        }

        private void OnHueMove(object sender, MouseEventArgs e)
        {
            if (_dragHue)
            {
                UpdateFromHuePoint(e.GetPosition(HueBorder));
            }
        }

        private void OnHueUp(object sender, MouseButtonEventArgs e)
        {
            _dragHue = false;
            HueBorder.ReleaseMouseCapture();
        }

        // HC 彩虹条方向：左端 hue=360(红)，向右递减 → hue = 360*(1 - t)。
        // t 按「指示点内缩区间」[半珠, 宽-半珠] 换算，使圆点边缘恰至轨道两端、不超出边框。
        private void UpdateFromHuePoint(Point p)
        {
            double w = HueBorder.ActualWidth;
            double usable = w - SliderThumbSize;
            if (usable <= 0)
            {
                return;
            }

            double t = Clamp((p.X - SliderThumbSize / 2) / usable, 0, 1);
            _hue = 360.0 * (1 - t);
            ApplyHsv();
        }

        private void OnOpacityDown(object sender, MouseButtonEventArgs e)
        {
            _dragOpacity = true;
            OpacityBorder.CaptureMouse();
            UpdateFromOpacityPoint(e.GetPosition(OpacityBorder));
        }

        private void OnOpacityMove(object sender, MouseEventArgs e)
        {
            if (_dragOpacity)
            {
                UpdateFromOpacityPoint(e.GetPosition(OpacityBorder));
            }
        }

        private void OnOpacityUp(object sender, MouseButtonEventArgs e)
        {
            _dragOpacity = false;
            OpacityBorder.ReleaseMouseCapture();
        }

        private void UpdateFromOpacityPoint(Point p)
        {
            double w = OpacityBorder.ActualWidth;
            double usable = w - SliderThumbSize;
            if (usable <= 0)
            {
                return;
            }

            _alpha = Clamp((p.X - SliderThumbSize / 2) / usable, 0, 1) * 255;
            ApplyHsv();
        }

        #endregion

        #region 文本输入 / 切换

        private void OnHexTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_syncing)
            {
                return;
            }

            if (TryParse(HexTextBox.Text) is { } c)
            {
                _alpha = c.A;
                RgbToHsv(c.R, c.G, c.B, out _hue, out _sat, out _val);
                ApplyHsv();
            }
        }

        private void OnRgbTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_syncing)
            {
                return;
            }

            if (TryByte(RTextBox.Text, out byte r)
                && TryByte(GTextBox.Text, out byte g)
                && TryByte(BTextBox.Text, out byte b))
            {
                RgbToHsv(r, g, b, out _hue, out _sat, out _val);
                if (TryByte(ATextBox.Text, out byte a))
                {
                    _alpha = a;
                }

                ApplyHsv();
            }
        }

        /// <summary>HEX / R-G-B-A 两种读数互切（对应 HC 的 Switch 按钮）。</summary>
        private void OnSwitchClick(object sender, RoutedEventArgs e)
        {
            _showRgb = !_showRgb;
            RgbPanel.Visibility = _showRgb ? Visibility.Visible : Visibility.Collapsed;
            HexPanel.Visibility = _showRgb ? Visibility.Collapsed : Visibility.Visible;
        }

        #endregion

        #region 吸管取色（截屏全屏可见覆盖层 + 十字线/色块，Esc/右键取消）

        private void OnDropperClick(object sender, RoutedEventArgs e)
        {
            // 先最小化本窗让出被遮挡区域，等合成器移除窗口后再截屏，避免把本窗截进快照；
            // 覆盖层显示的是「截屏快照」，取样从快照缓冲读取，故可安全地在顶层绘制十字线/提示而不污染取色。
            WindowState = WindowState.Minimized;
            Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    var overlay = new DropperOverlay();
                    if (overlay.ShowDialog() == true && overlay.PickedColor is { } c)
                    {
                        // 采纳拾取的 RGB，保留当前 alpha
                        RgbToHsv(c.R, c.G, c.B, out _hue, out _sat, out _val);
                        ApplyHsv();
                    }
                }
                finally
                {
                    WindowState = WindowState.Normal;
                    Activate();
                }
            }, DispatcherPriority.ApplicationIdle);
        }

        #endregion

        #region 应用 / 渲染

        /// <summary>依据当前 HSV+alpha 重算颜色并刷新所有可视件（底色、预览、指示点、填充、文本）。全程置 _syncing 抑制文本回环。</summary>
        private void ApplyHsv()
        {
            MediaColor rgb = FromHsv(_hue, _sat, _val);
            _currentColor = MediaColor.FromArgb((byte)Math.Round(_alpha), rgb.R, rgb.G, rgb.B);
            MediaSolidBrush pureHue = Freeze(new MediaSolidBrush(FromHsv(_hue, 1, 1)));
            MediaSolidBrush preview = Freeze(new MediaSolidBrush(_currentColor));

            _syncing = true;
            try
            {
                SvBorder.Background = pureHue;
                PreviewCircleBorder.Background = preview;
                OpacityFill.Background = MakeOpacityGradient(rgb);

                HexTextBox.Text = ToDisplayHex();
                RTextBox.Text = _currentColor.R.ToString();
                GTextBox.Text = _currentColor.G.ToString();
                BTextBox.Text = _currentColor.B.ToString();
                ATextBox.Text = ((byte)Math.Round(_alpha)).ToString();
            }
            finally
            {
                _syncing = false;
            }

            RepositionThumbs();
        }

        /// <summary>按当前 HSV+alpha 定位 SV 环、色相点、透明度点与填充宽度。滑块宽度依赖 ActualWidth，故布局后需再调。</summary>
        private void RepositionThumbs()
        {
            double sw = SvBorder.ActualWidth;
            double sh = SvBorder.ActualHeight;
            if (sw > 0 && sh > 0)
            {
                Canvas.SetLeft(SvThumb, _sat * sw - SvThumbSize / 2);
                Canvas.SetTop(SvThumb, (1 - _val) * sh - SvThumbSize / 2);
            }

            double hw = HueBorder.ActualWidth;
            if (hw > SliderThumbSize)
            {
                // 定位以「圆点左边缘」为基准：左边缘取 [0, 宽−珠]，两端恰贴轨道边框、不超出
                double t = Clamp(1 - _hue / 360.0, 0, 1);
                Canvas.SetLeft(HueThumb, t * (hw - SliderThumbSize));
                Canvas.SetTop(HueThumb, (HueBorder.ActualHeight - SliderThumbSize) / 2);
            }

            double ow = OpacityBorder.ActualWidth;
            if (ow > SliderThumbSize)
            {
                double frac = Clamp(_alpha / 255.0, 0, 1);
                Canvas.SetLeft(OpacityThumb, frac * (ow - SliderThumbSize));
                Canvas.SetTop(OpacityThumb, (OpacityBorder.ActualHeight - SliderThumbSize) / 2);
            }
        }

        private void OnOkClick(object sender, RoutedEventArgs e)
        {
            SelectedHex = ToDisplayHex();
            DialogResult = true;
            Close();
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        #endregion

        #region 颜色换算

        private static MediaColor FromHsv(double h, double s, double v)
        {
            double c = v * s;
            double hp = h / 60.0;
            double x = c * (1 - Math.Abs(hp % 2 - 1));
            double m = v - c;

            double r, g, b;
            if (hp < 1) { r = c; g = x; b = 0; }
            else if (hp < 2) { r = x; g = c; b = 0; }
            else if (hp < 3) { r = 0; g = c; b = x; }
            else if (hp < 4) { r = 0; g = x; b = c; }
            else if (hp < 5) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }

            return MediaColor.FromRgb(
                (byte)Math.Round(Clamp(r + m, 0, 1) * 255),
                (byte)Math.Round(Clamp(g + m, 0, 1) * 255),
                (byte)Math.Round(Clamp(b + m, 0, 1) * 255));
        }

        private static void RgbToHsv(byte rr, byte gg, byte bb, out double h, out double s, out double v)
        {
            double r = rr / 255.0;
            double g = gg / 255.0;
            double b = bb / 255.0;

            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            double d = max - min;

            v = max;
            s = max <= 0 ? 0 : d / max;

            if (d <= 0)
            {
                h = 0;
            }
            else if (max == r)
            {
                h = 60 * (((g - b) / d) % 6);
            }
            else if (max == g)
            {
                h = 60 * (((b - r) / d) + 2);
            }
            else
            {
                h = 60 * (((r - g) / d) + 4);
            }

            if (h < 0)
            {
                h += 360;
            }
        }

        /// <summary>HC 十六进制格式：不透明 "#RRGGBB"，含透明度 "#AARRGGBB"。</summary>
        private string ToDisplayHex()
        {
            byte a = (byte)Math.Round(_alpha);
            return a == 255
                ? string.Format("#{0:X2}{1:X2}{2:X2}", _currentColor.R, _currentColor.G, _currentColor.B)
                : string.Format("#{0:X2}{1:X2}{2:X2}{3:X2}", a, _currentColor.R, _currentColor.G, _currentColor.B);
        }

        private static MediaSolidBrush Freeze(MediaSolidBrush brush)
        {
            brush.Freeze();
            return brush;
        }

        /// <summary>透明度滑块填充用的横向渐变：与 alpha 映射一致（左端透明 alpha=0 → 右端不透明），铺满整条轨道。</summary>
        private static LinearGradientBrush MakeOpacityGradient(MediaColor opaque)
        {
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
            };
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0, opaque.R, opaque.G, opaque.B), 0));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromRgb(opaque.R, opaque.G, opaque.B), 1));
            brush.Freeze();
            return brush;
        }

        private static double Clamp(double value, double min, double max) =>
            value < min ? min : (value > max ? max : value);

        private static bool TryByte(string? text, out byte value)
        {
            value = 0;
            return byte.TryParse(text?.Trim(), out value);
        }

        private static MediaColor? TryParse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            try
            {
                object? result = System.Windows.Media.ColorConverter.ConvertFromString(text.Trim());
                return result is MediaColor c ? c : (MediaColor?)null;
            }
            catch (FormatException)
            {
                return null;
            }
            catch (NotSupportedException)
            {
                return null;
            }
        }

        #endregion

        /// <summary>
        /// 吸管取色的全屏「截屏快照」覆盖层：把整块虚拟屏幕截成一张图铺满，用户在静止画面上移动鼠标，
        /// 从快照缓冲按 DIP→物理像素线性映射取样（因此可在顶层叠加十字线/色块/暗化提示而不污染取色）。
        /// 左键取色、右键取消、Esc 取消。相较之前「完全透明的不可见模态窗」（命中/焦点拿不到导致 ShowDialog 卡死），
        /// 本层有实心可见内容，可稳定获得鼠标与键盘焦点。截屏与取样均基于 System.Drawing，DPI 无关。
        /// </summary>
        private sealed class DropperOverlay : Window
        {
            private static readonly MediaColor CrossColor = MediaColor.FromRgb(255, 64, 96);

            public MediaColor? PickedColor { get; private set; }

            private byte[] _buffer = Array.Empty<byte>();
            private int _stride;
            private int _pixelW;
            private int _pixelH;
            private readonly Canvas _crossCanvas = new() { IsHitTestVisible = false };
            private readonly System.Windows.Shapes.Rectangle _vLine = new() { Width = 1, Fill = new SolidColorBrush(CrossColor) };
            private readonly System.Windows.Shapes.Rectangle _hLine = new() { Height = 1, Fill = new SolidColorBrush(CrossColor) };
            private readonly Border _swatch = new()
            {
                Width = 40,
                Height = 40,
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(2),
                BorderBrush = MediaBrushes.White,
            };
            private readonly TextBlock _label = new()
            {
                FontSize = 13,
                Foreground = MediaBrushes.White,
                Background = new SolidColorBrush(MediaColor.FromArgb(0xCC, 0, 0, 0)),
                Padding = new Thickness(6, 3, 6, 3),
            };

            public DropperOverlay()
            {
                int vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
                int vy = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
                int vw = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
                int vh = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
                if (vw <= 0 || vh <= 0)
                {
                    vw = (int)SystemParameters.PrimaryScreenWidth;
                    vh = (int)SystemParameters.PrimaryScreenHeight;
                    vx = 0;
                    vy = 0;
                }

                CaptureScreen(vx, vy, vw, vh);
                BitmapSource src = BitmapSource.Create(_pixelW, _pixelH, 96, 96, PixelFormats.Bgra32, null, _buffer, _stride);
                src.Freeze();

                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                ShowInTaskbar = false;
                ShowActivated = true;
                Topmost = true;
                Focusable = true;
                // WPF 侧用 DIP 覆盖同一块虚拟屏幕；快照图拉伸填充，使「DIP 坐标 ↔ 物理像素」线性对应
                Left = SystemParameters.VirtualScreenLeft;
                Top = SystemParameters.VirtualScreenTop;
                Width = SystemParameters.VirtualScreenWidth;
                Height = SystemParameters.VirtualScreenHeight;
                Cursor = Cursors.None;

                var root = new Grid();
                root.Children.Add(new System.Windows.Controls.Image { Source = src, Stretch = Stretch.Fill });
                // 轻微暗化以提示进入取色模式（取样走缓冲，不受此层影响）
                root.Children.Add(new System.Windows.Shapes.Rectangle { Fill = new SolidColorBrush(MediaColor.FromArgb(0x22, 0, 0, 0)), IsHitTestVisible = false });

                _crossCanvas.Children.Add(_vLine);
                _crossCanvas.Children.Add(_hLine);
                _crossCanvas.Children.Add(_swatch);
                _crossCanvas.Children.Add(_label);
                root.Children.Add(_crossCanvas);
                Content = root;

                SizeChanged += (_, _) =>
                {
                    _vLine.Height = ActualHeight;
                    _hLine.Width = ActualWidth;
                };
                Loaded += (_, _) =>
                {
                    Activate();
                    Focus();
                    _vLine.Height = ActualHeight;
                    _hLine.Width = ActualWidth;
                    UpdateAt(new Point(ActualWidth / 2, ActualHeight / 2));
                };
                MouseMove += (_, e) => UpdateAt(e.GetPosition(this));
                MouseLeftButtonDown += (_, e) =>
                {
                    Point p = e.GetPosition(this);
                    PickedColor = SampleAt(p);
                    DialogResult = true;
                    Close();
                };
                MouseRightButtonDown += (_, _) => Cancel();
                PreviewKeyDown += (_, e) =>
                {
                    if (e.Key == Key.Escape)
                    {
                        Cancel();
                    }
                };
            }

            private void Cancel()
            {
                DialogResult = false;
                Close();
            }

            private void UpdateAt(Point p)
            {
                if (p.X < 0 || p.Y < 0 || p.X > ActualWidth || p.Y > ActualHeight)
                {
                    return;
                }

                _vLine.Height = ActualHeight;
                _hLine.Width = ActualWidth;
                Canvas.SetLeft(_vLine, p.X);
                Canvas.SetTop(_vLine, 0);
                Canvas.SetTop(_hLine, p.Y);
                Canvas.SetLeft(_hLine, 0);

                (int px, int py) = PixelOf(p);
                MediaColor c = Sample(px, py);
                string hex = string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
                _swatch.Background = new SolidColorBrush(c);
                _label.Text = hex;

                const double gap = 16;
                double boxW = Math.Max(_label.ActualWidth, _swatch.Width);
                double sx = p.X + gap + boxW > ActualWidth ? p.X - gap - boxW : p.X + gap;
                double sy = p.Y + gap + _swatch.Height + 30 > ActualHeight ? p.Y - gap - _swatch.Height - 30 : p.Y + gap;
                Canvas.SetLeft(_swatch, sx);
                Canvas.SetTop(_swatch, sy);
                Canvas.SetLeft(_label, sx);
                Canvas.SetTop(_label, sy + _swatch.Height + 4);
            }

            private MediaColor SampleAt(Point p)
            {
                (int px, int py) = PixelOf(p);
                return Sample(px, py);
            }

            private (int, int) PixelOf(Point p)
            {
                if (ActualWidth <= 0 || ActualHeight <= 0)
                {
                    return (0, 0);
                }

                int px = (int)ClampD(p.X / ActualWidth * _pixelW, 0, _pixelW - 1);
                int py = (int)ClampD(p.Y / ActualHeight * _pixelH, 0, _pixelH - 1);
                return (px, py);
            }

            private MediaColor Sample(int px, int py)
            {
                int i = py * _stride + px * 4; // Bgra32 小端：B,G,R,A
                return MediaColor.FromRgb(_buffer[i + 2], _buffer[i + 1], _buffer[i + 0]);
            }

            private static double ClampD(double v, double min, double max) => v < min ? min : (v > max ? max : v);

            private void CaptureScreen(int x, int y, int w, int h)
            {
                _pixelW = w;
                _pixelH = h;
                using var bmp = new Drawing.Bitmap(w, h, DrawingImaging.PixelFormat.Format32bppArgb);
                using (var g = Drawing.Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(x, y, 0, 0, new Drawing.Size(w, h), Drawing.CopyPixelOperation.SourceCopy);
                }

                var rect = new Drawing.Rectangle(0, 0, w, h);
                DrawingImaging.BitmapData bd = bmp.LockBits(rect, DrawingImaging.ImageLockMode.ReadOnly, DrawingImaging.PixelFormat.Format32bppArgb);
                _stride = bd.Stride;
                _buffer = new byte[Math.Abs(_stride) * h];
                Marshal.Copy(bd.Scan0, _buffer, 0, _buffer.Length);
                bmp.UnlockBits(bd);
            }
        }

        /// <summary>取虚拟屏幕物理像素边界（GetSystemMetrics 返回物理像素，DPI 无关），用于 System.Drawing 截屏。</summary>
        private static class NativeMethods
        {
            public const int SM_XVIRTUALSCREEN = 76;
            public const int SM_YVIRTUALSCREEN = 77;
            public const int SM_CXVIRTUALSCREEN = 78;
            public const int SM_CYVIRTUALSCREEN = 79;

            [DllImport("user32.dll")]
            public static extern int GetSystemMetrics(int nIndex);
        }
    }
}
