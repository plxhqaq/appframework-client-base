// ============================================================================
//  文件：TimeSelector.xaml.cs
//  说明：自研时间选择控件（仿 DataTimePicker 交互骨架：可编辑外观 TextBox +
//        Popup 弹层 + 确认关闭）。弹层内容为 CalendarWithClock 时间列的纯时间版：
//        AM/PM 主色横幅 + HH:mm:ss 只读回显 + hc:ListClock；ShowSeconds=false 时
//        折叠秒列并按 HH:mm 回显。SelectedTime 为 DateTime?（与 hc:TimePicker 对齐）。
// ============================================================================

using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using AppFramework.Core.Internationalization;
using HandyControl.Data;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 时间选择控件（ListClock 弹层 + 确认回写）。
    /// </summary>
    public partial class TimeSelector : UserControl
    {
        private bool _isFocused;
        private bool _isInitialized;

        /// <summary>弹层内的暂选时间（确认后才回写 SelectedTime）</summary>
        private DateTime? _tempSelectedTime;

        /// <summary>确认关闭弹层标记（区分失焦关闭，失焦不提交暂选值）</summary>
        private bool _confirmClosing;

        #region SelectedTime 依赖属性

        public static readonly DependencyProperty SelectedTimeProperty =
            DependencyProperty.Register(nameof(SelectedTime), typeof(DateTime?), typeof(TimeSelector),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedTimeChanged));

        /// <summary>选中的时间（仅时分秒有意义，日期部分固定为今天）</summary>
        public DateTime? SelectedTime
        {
            get => (DateTime?)GetValue(SelectedTimeProperty);
            set => SetValue(SelectedTimeProperty, value);
        }

        private static void OnSelectedTimeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is TimeSelector selector)
            {
                selector.UpdateInputTextBoxText();
            }
        }

        #endregion

        #region TimeFormat 依赖属性

        public static readonly DependencyProperty TimeFormatProperty =
            DependencyProperty.Register(nameof(TimeFormat), typeof(string), typeof(TimeSelector),
                new PropertyMetadata("HH:mm:ss", OnTimeFormatChanged));

        /// <summary>输入框回显格式（HH:mm:ss / HH:mm）</summary>
        public string TimeFormat
        {
            get => (string)GetValue(TimeFormatProperty);
            set => SetValue(TimeFormatProperty, value);
        }

        private static void OnTimeFormatChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is TimeSelector selector)
            {
                selector.UpdateInputTextBoxText();
            }
        }

        #endregion

        #region ShowSeconds 依赖属性

        public static readonly DependencyProperty ShowSecondsProperty =
            DependencyProperty.Register(nameof(ShowSeconds), typeof(bool), typeof(TimeSelector),
                new PropertyMetadata(true, OnShowSecondsChanged));

        /// <summary>是否显示秒（false 时秒列折叠，且未显式指定 TimeFormat 时按 HH:mm 回显）</summary>
        public bool ShowSeconds
        {
            get => (bool)GetValue(ShowSecondsProperty);
            set => SetValue(ShowSecondsProperty, value);
        }

        private static void OnShowSecondsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is TimeSelector selector)
            {
                // 弹层回显始终显示 HH:MM:SS（与 ListClock 时/分/秒三列选择器一致），
                // ShowSeconds 仅影响输入框回显格式（ResolveFormat），不再折叠弹层秒列。
                selector.UpdateInputTextBoxText();
            }
        }

        #endregion

        #region IsDropDownOpen 依赖属性

        public static readonly DependencyProperty IsDropDownOpenProperty =
            DependencyProperty.Register(nameof(IsDropDownOpen), typeof(bool), typeof(TimeSelector),
                new PropertyMetadata(false, OnIsDropDownOpenChanged));

        /// <summary>下拉弹层是否打开</summary>
        public bool IsDropDownOpen
        {
            get => (bool)GetValue(IsDropDownOpenProperty);
            set => SetValue(IsDropDownOpenProperty, value);
        }

        private static void OnIsDropDownOpenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is TimeSelector selector && e.NewValue is bool isOpen && isOpen)
            {
                // 打开时以当前值（或今天 00:00:00）初始化暂选时间与弹层显示
                selector._tempSelectedTime = selector.SelectedTime ?? DateTime.Today;
                selector.ListClock.SelectedTime = selector._tempSelectedTime.Value;
                selector.UpdateDisplayControls(selector._tempSelectedTime.Value);
            }
        }

        #endregion

        public TimeSelector()
        {
            InitializeComponent();

            Loaded += TimeSelector_Loaded;
            LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
            UpdateInputTextBoxText();
        }

        private void TimeSelector_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized)
            {
                _isInitialized = true;
                // 主题切换（MergedDictionaries 变更）时刷新边框色
                if (Application.Current.Resources.MergedDictionaries is INotifyCollectionChanged notifyCollection)
                {
                    notifyCollection.CollectionChanged += (_, _) => Dispatcher.BeginInvoke(UpdateBorderColor);
                }
            }

            OnShowSecondsChanged(this, new DependencyPropertyChangedEventArgs());
            UpdateInputTextBoxText();
        }

        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (SelectedTime is DateTime current)
            {
                Dispatcher.BeginInvoke(() => UpdateDisplayControls(current));
            }
        }

        /// <summary>实际生效的回显格式：显式设置过 TimeFormat 用其值，否则随 ShowSeconds 取 HH:mm(:ss)。</summary>
        private string ResolveFormat()
            => TimeFormat != "HH:mm:ss" || ShowSeconds ? TimeFormat : "HH:mm";

        /// <summary>回写输入框文本（SelectedTime 为空则清空）</summary>
        private void UpdateInputTextBoxText()
        {
            if (InputTextBox is null)
            {
                return;
            }

            InputTextBox.Text = SelectedTime?.ToString(ResolveFormat()) ?? string.Empty;
        }

        #region 弹层交互

        private void ListClock_DisplayTimeChanged(object sender, FunctionEventArgs<DateTime> e)
        {
            _tempSelectedTime = e.Info;
            UpdateDisplayControls(e.Info);
        }

        /// <summary>更新 AM/PM 横幅与时分秒回显（口径与 CalendarWithClock 一致：12 小时制显示 + AM/PM）</summary>
        private void UpdateDisplayControls(DateTime dateTime)
        {
            AMPMShow.Text = dateTime.Hour < 12
                ? LanguageManager.Instance["CWC_AMText"]
                : LanguageManager.Instance["CWC_PMText"];
            TimeHoursShow.Text = (dateTime.Hour < 12 ? dateTime.Hour : dateTime.Hour - 12).ToString("00");
            TimeMinutesShow.Text = dateTime.Minute.ToString("00");
            TimeSecondsShow.Text = dateTime.Second.ToString("00");
        }

        private void ConfirmButton_Click(object sender, RoutedEventArgs e)
        {
            if (_tempSelectedTime is DateTime temp)
            {
                SelectedTime = temp;
            }

            _confirmClosing = true;
            IsDropDownOpen = false;
            _confirmClosing = false;
        }

        /// <summary>“现在”快捷选择：将弹层暂选时间置为当前时刻（不关闭弹层，仍可继续微调后确认）。</summary>
        private void NowButton_Click(object sender, RoutedEventArgs e)
        {
            DateTime now = DateTime.Now;
            _tempSelectedTime = now;
            ListClock.SelectedTime = now;
            UpdateDisplayControls(now);
        }

        private void DropDownButton_Click(object sender, RoutedEventArgs e)
        {
            // 开合由 IsChecked 双向绑定驱动，此处仅保证文本与外部值同步
            UpdateInputTextBoxText();
        }

        #endregion

        #region 输入框手动编辑

        private void InputTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, ListClock) || IsDropDownOpen)
            {
                // 弹层打开期间失焦（点向弹层）不解析输入框，等待确认/关闭
                return;
            }

            string text = InputTextBox.Text;
            if (string.IsNullOrWhiteSpace(text))
            {
                SelectedTime = null;
                return;
            }

            DateTime? parsedTime = null;
            if (DateTime.TryParseExact(text, ResolveFormat(), CultureInfo.CurrentCulture, DateTimeStyles.None, out DateTime exact))
            {
                parsedTime = exact;
            }
            else if (DateTime.TryParse(text, out DateTime parsed))
            {
                parsedTime = parsed;
            }

            if (parsedTime is DateTime value)
            {
                SelectedTime = DateTime.Today.Add(value.TimeOfDay);
            }
            else
            {
                // 无法解析：还原为当前值显示
                UpdateInputTextBoxText();
            }
        }

        #endregion

        #region 边框状态（与 DataTimePicker 同口径：focus 主色+光晕，hover 悬浮色）

        private void MainBorder_MouseEnter(object sender, MouseEventArgs e)
        {
            IsMouseOverInternal = true;
            UpdateBorderColor();
        }

        private void MainBorder_MouseLeave(object sender, MouseEventArgs e)
        {
            IsMouseOverInternal = false;
            UpdateBorderColor();
        }

        private bool IsMouseOverInternal { get; set; }

        private void MainBorder_GotFocus(object sender, RoutedEventArgs e)
        {
            _isFocused = true;
            UpdateBorderColor();
        }

        private void MainBorder_LostFocus(object sender, RoutedEventArgs e)
        {
            _isFocused = false;
            UpdateBorderColor();
        }

        private void UpdateBorderColor()
        {
            if (MainBorder is null)
            {
                return;
            }

            if (_isFocused)
            {
                ApplyBorderBrush("PrimaryBrush");
                MainBorder.Effect = TryFindResource("AntFocusGlowEffect") as Effect;
            }
            else
            {
                MainBorder.ClearValue(Border.EffectProperty);
                ApplyBorderBrush(IsMouseOverInternal ? "PrimaryBorderHoverBrush" : "BorderBrush");
            }
        }

        private void ApplyBorderBrush(string brushKey)
        {
            if (TryFindResource(brushKey) is Brush brush)
            {
                MainBorder.BorderBrush = brush;
            }
            else
            {
                MainBorder.ClearValue(Border.BorderBrushProperty);
            }
        }

        #endregion
    }
}
