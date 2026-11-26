using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// DataTimePicker.xaml 的交互逻辑
    /// </summary>
    public partial class DataTimePicker : UserControl
    {
        // 存储打开下拉控件前的原始日期时间
        private DateTime? _originalSelectedDateTime;
        // 跟踪控件是否获得焦点
        private bool _isFocused = false;
        private bool _isInitialized = false;

        // 定义临时选中的日期时间依赖属性
        public static readonly DependencyProperty TempSelectedDateTimeProperty =
            DependencyProperty.Register("TempSelectedDateTime", typeof(DateTime?), typeof(DataTimePicker),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        /// <summary>
        /// 临时选中的日期时间（用于XAML绑定）
        /// </summary>
        internal DateTime? TempSelectedDateTime
        {
            get { return (DateTime?)GetValue(TempSelectedDateTimeProperty); }
            set { SetValue(TempSelectedDateTimeProperty, value); }
        }

        // 定义依赖属性
        public static readonly DependencyProperty SelectedDateTimeProperty =
            DependencyProperty.Register("SelectedDateTime", typeof(DateTime?), typeof(DataTimePicker),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedDateTimeChanged));

        private static void OnSelectedDateTimeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is DataTimePicker picker && picker.InputTextBox != null)
            {
                if (e.NewValue is DateTime dateTime)
                {
                    picker.InputTextBox.Text = dateTime.ToString(picker.DateTimeFormat);
                }
                else
                {
                    picker.InputTextBox.Text = string.Empty;
                }
            }
        }

        /// <summary>
        /// 选中的日期时间
        /// </summary>
        public DateTime? SelectedDateTime
        {
            get { return (DateTime?)GetValue(SelectedDateTimeProperty); }
            set { SetValue(SelectedDateTimeProperty, value); }
        }

        // 定义是否显示今天按钮属性
        public static readonly DependencyProperty IsShowTodayButtonProperty =
            DependencyProperty.Register("IsShowTodayButton", typeof(bool), typeof(DataTimePicker),
            new PropertyMetadata(true));

        /// <summary>
        /// 是否显示今天按钮
        /// </summary>
        public bool IsShowTodayButton
        {
            get { return (bool)GetValue(IsShowTodayButtonProperty); }
            set { SetValue(IsShowTodayButtonProperty, value); }
        }

        // 定义日期时间格式属性
        public static readonly DependencyProperty DateTimeFormatProperty =
            DependencyProperty.Register("DateTimeFormat", typeof(string), typeof(DataTimePicker),
            new PropertyMetadata("yyyy-MM-dd HH:mm:ss"));

        /// <summary>
        /// 日期时间格式
        /// </summary>
        public string DateTimeFormat
        {
            get { return (string)GetValue(DateTimeFormatProperty); }
            set { SetValue(DateTimeFormatProperty, value); }
        }

        // 定义是否显示清除按钮属性
        public static readonly DependencyProperty IsShowClearButtonProperty =
            DependencyProperty.Register("IsShowClearButton", typeof(bool), typeof(DataTimePicker),
            new PropertyMetadata(false));

        /// <summary>
        /// 是否显示清除按钮
        /// </summary>
        public bool IsShowClearButton
        {
            get { return (bool)GetValue(IsShowClearButtonProperty); }
            set { SetValue(IsShowClearButtonProperty, value); }
        }

        // 定义内部使用的清除按钮显示状态
        private static readonly DependencyPropertyKey IsClearButtonVisiblePropertyKey =
            DependencyProperty.RegisterReadOnly("IsClearButtonVisible", typeof(bool), typeof(DataTimePicker),
            new PropertyMetadata(false));

        public static readonly DependencyProperty IsClearButtonVisibleProperty = IsClearButtonVisiblePropertyKey.DependencyProperty;

        /// <summary>
        /// 清除按钮是否可见
        /// </summary>
        public bool IsClearButtonVisible
        {
            get { return (bool)GetValue(IsClearButtonVisibleProperty); }
            private set { SetValue(IsClearButtonVisiblePropertyKey, value); }
        }

        // 跟踪鼠标是否在控件内
        private bool _isMouseOver = false;

        // 定义下拉控件是否可见属性
        public static readonly DependencyProperty IsDropDownOpenProperty =
            DependencyProperty.Register("IsDropDownOpen", typeof(bool), typeof(DataTimePicker),
            new PropertyMetadata(false, OnIsDropDownOpenChanged));

        private static void OnIsDropDownOpenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is DataTimePicker picker && e.NewValue is bool isOpen)
            {
                if (isOpen)
                {
                    // 下拉框打开时，保存原始值，并设置临时值为当前时间或原始值
                    picker._originalSelectedDateTime = picker.SelectedDateTime;
                    picker.TempSelectedDateTime = picker.SelectedDateTime ?? DateTime.Now;
                }
                else
                {
                    // 下拉框关闭时，如果没有点击确认，恢复原始值
                    // (确认按钮会在点击时设置SelectedDateTime并关闭下拉框)
                    // 这里需要注意：如果是通过确认按钮关闭的，SelectedDateTime已经被设置为临时值
                    // 我们不需要在这里做任何操作
                }
            }
        }

        /// <summary>
        /// 下拉控件是否可见
        /// </summary>
        public bool IsDropDownOpen
        {
            get { return (bool)GetValue(IsDropDownOpenProperty); }
            set { SetValue(IsDropDownOpenProperty, value); }
        }

        public DataTimePicker()
        {
            InitializeComponent();
            // 初始化完成后添加主题切换监听
            Loaded += DataTimePicker_Loaded;
        }

        private void DataTimePicker_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized)
            {
                // 监听应用程序资源字典变化（主题切换时会触发）
                var mergedDictionaries = Application.Current.Resources.MergedDictionaries;
                if (mergedDictionaries is System.Collections.Specialized.INotifyCollectionChanged notifyCollection)
                {
                    notifyCollection.CollectionChanged += (s, e) =>
                    {
                        // 主题切换时更新边框颜色
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            UpdateBorderColor();
                        }));
                    };
                }
                _isInitialized = true;
            }
            UpdateClearButtonVisibility();
        }

        /// <summary>
        /// 根据当前状态更新边框颜色与聚焦光晕。
        /// 语义与 AntInput / AntNumericUpDown 模板触发器对齐：
        /// focus → PrimaryBrush + AntFocusGlowEffect，hover → PrimaryBorderHoverBrush，默认 → BorderBrush。
        /// （旧写法用 hc 的 DarkPrimaryBrush / SecondaryBorderBrush，后者色值比 BorderBrush 更浅，悬停时“变浅”）
        /// </summary>
        private void UpdateBorderColor()
        {
            if (MainBorder == null)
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
                ApplyBorderBrush(IsMouseOver ? "PrimaryBorderHoverBrush" : "BorderBrush");
            }
        }

        /// <summary>把 MainBorder 边框色切到指定 Tier2 语义画刷；资源缺失时回退到 XAML 声明值。</summary>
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

        /// <summary>
        /// 输入框失去焦点时更新SelectedDateTime
        /// </summary>
        private void InputTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox textBox)
            {
                if (!string.IsNullOrEmpty(textBox.Text))
                {
                    if (DateTime.TryParse(textBox.Text, out DateTime result))
                    {
                        SelectedDateTime = result;
                    }
                    else
                    {
                        // 无法转换时清空输入框并设置SelectedDateTime为null
                        textBox.Text = string.Empty;
                        SelectedDateTime = null;
                    }
                }
                else
                {
                    // 输入框为空时设置SelectedDateTime为null
                    SelectedDateTime = null;
                }
            }
        }



        /// <summary>
        /// CalendarWithClock控件的SelectedDateTimeChanged事件处理
        /// </summary>
        private void CalendarWithClock_SelectedDateTimeChanged(object sender, RoutedPropertyChangedEventArgs<DateTime?> e)
        {
            // 这里不需要额外的处理，因为我们已经通过双向绑定连接了_tempSelectedDateTime
        }

        /// <summary>
        /// CalendarWithClock控件的ConfirmButtonClick事件处理
        /// </summary>
        private void CalendarWithClock_ConfirmButtonClick(object sender, RoutedEventArgs e)
        {
            // 点击确认按钮时，将临时值设置为最终的SelectedDateTime
            SelectedDateTime = TempSelectedDateTime;
            IsDropDownOpen = false;
        }

        /// <summary>
        /// 清除按钮点击事件
        /// </summary>
        private void ClearButton_Click(object sender, RoutedEventArgs e)
        {
            // 设置SelectedDateTime为null（会自动清空文本框）
            SelectedDateTime = null;
            // 同时清空临时值
            TempSelectedDateTime = null;
            // 关闭下拉框
            IsDropDownOpen = false;
        }



        /// <summary>
        /// 鼠标进入边框时，更新状态并刷新边框颜色
        /// </summary>
        private void MainBorder_MouseEnter(object sender, MouseEventArgs e)
        {
            _isMouseOver = true;
            UpdateBorderColor();
            UpdateClearButtonVisibility();
        }

        /// <summary>
        /// 鼠标离开边框时，更新状态并刷新边框颜色
        /// </summary>
        private void MainBorder_MouseLeave(object sender, MouseEventArgs e)
        {
            _isMouseOver = false;
            UpdateBorderColor();
            UpdateClearButtonVisibility();
        }

        /// <summary>
        /// 更新清除按钮可见性
        /// </summary>
        private void UpdateClearButtonVisibility()
        {
            IsClearButtonVisible = IsShowClearButton && _isMouseOver;
        }

        /// <summary>
        /// 边框获得焦点时，设置焦点状态并刷新边框颜色
        /// </summary>
        private void MainBorder_GotFocus(object sender, RoutedEventArgs e)
        {
            if (MainBorder != null)
            {
                _isFocused = true;
                UpdateBorderColor();
            }
        }

        /// <summary>
        /// 边框失去焦点时，清除焦点状态并刷新边框颜色
        /// </summary>
        private void MainBorder_LostFocus(object sender, RoutedEventArgs e)
        {
            if (MainBorder != null)
            {
                _isFocused = false;
                UpdateBorderColor();
            }
        }

        private void DropDownButton_Click(object sender, RoutedEventArgs e)
        {
            //Debug.WriteLine($"{DateTime.Now:ss.fff}--->触发");

            CalendarWithClockControl.SetCalendarDisplayDate(SelectedDateTime ?? DateTime.Now);
        }
    }
}
