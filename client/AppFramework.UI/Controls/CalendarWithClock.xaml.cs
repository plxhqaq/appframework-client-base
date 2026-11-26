using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AppFramework.Core.Internationalization;
using HandyControl.Data;

namespace AppFramework.UI.Controls
{
    public partial class CalendarWithClock : UserControl
    {
        public CalendarWithClock()
        {
            InitializeComponent();

            // 初始化选中日期为当前日期
            Calendar.SelectedDate = DateTime.Now;
            ListClock.SelectedTime = DateTime.Now;

            // 初始化显示控件
            UpdateDisplayControls(DateTime.Now);

            // 设置TodayButton的可见性绑定
            TodayButton.Visibility = IsShowTodayButton ? Visibility.Visible : Visibility.Collapsed;

            LanguageManager.Instance.PropertyChanged += Language_PropertyChanged;
        }

        private void Language_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            UpdateDisplayControls(DateTime.Now);
        }

        /// <summary>
        /// 更新时间显示控件
        /// </summary>
        private void UpdateDisplayControls(DateTime dateTime)
        {
            // 更新显示上午/下午的控件
            AMPMShow.Text = dateTime.Hour < 12 ? LanguageManager.Instance["CWC_AMText"] : LanguageManager.Instance["CWC_PMText"];

            // 更新小时显示（24小时制）
            TimeHoursShow.Text = dateTime.Hour < 12 ? dateTime.Hour.ToString("00") : (dateTime.Hour - 12).ToString("00");

            // 更新分钟显示
            TimeMinutesShow.Text = dateTime.Minute.ToString("00");

            // 更新秒显示
            TimeSecondsShow.Text = dateTime.Second.ToString("00");

        }

        public void SetCalendarDisplayDate(DateTime dateTime)
        {
            Calendar.DisplayDate = dateTime;
        }

        #region SelectedDateTime 依赖属性
        public static readonly DependencyProperty SelectedDateTimeProperty = DependencyProperty.Register(
            "SelectedDateTime",
            typeof(DateTime?),
            typeof(CalendarWithClock),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnSelectedDateTimeChanged
            )
        );

        public DateTime? SelectedDateTime
        {
            get { return (DateTime?)GetValue(SelectedDateTimeProperty); }
            set { SetValue(SelectedDateTimeProperty, value); }
        }

        private static void OnSelectedDateTimeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var control = d as CalendarWithClock;
            if (control != null)
            {
                // 当属性值改变时，更新控件显示
                if (e.NewValue != null)
                {
                    var dateTime = (DateTime)e.NewValue;
                    control.Calendar.SelectedDate = dateTime.Date;
                    control.ListClock.SelectedTime = dateTime;
                    // 同时更新显示控件
                    control.UpdateDisplayControls(dateTime);
                }

                // 触发事件，确保RoutedEventArgs关联正确的RoutedEvent
                control.OnSelectedDateTimeChanged(new RoutedPropertyChangedEventArgs<DateTime?>(
                    (DateTime?)e.OldValue,
                    (DateTime?)e.NewValue,
                    SelectedDateTimeChangedEvent
                ));
            }
        }
        #endregion

        #region IsShowTodayButton 依赖属性
        public static readonly DependencyProperty IsShowTodayButtonProperty = DependencyProperty.Register(
            "IsShowTodayButton",
            typeof(bool),
            typeof(CalendarWithClock),
            new PropertyMetadata(true, OnIsShowTodayButtonChanged)
        );

        public bool IsShowTodayButton
        {
            get { return (bool)GetValue(IsShowTodayButtonProperty); }
            set { SetValue(IsShowTodayButtonProperty, value); }
        }

        private static void OnIsShowTodayButtonChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var control = d as CalendarWithClock;
            if (control != null)
            {
                control.TodayButton.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        #endregion

        #region SelectedDateTimeChanged 事件
        public static readonly RoutedEvent SelectedDateTimeChangedEvent = EventManager.RegisterRoutedEvent(
            "SelectedDateTimeChanged",
            RoutingStrategy.Bubble,
            typeof(RoutedPropertyChangedEventHandler<DateTime?>),
            typeof(CalendarWithClock)
        );

        public event RoutedPropertyChangedEventHandler<DateTime?>
            SelectedDateTimeChanged
        {
            add { AddHandler(SelectedDateTimeChangedEvent, value); }
            remove { RemoveHandler(SelectedDateTimeChangedEvent, value); }
        }

        protected virtual void OnSelectedDateTimeChanged(RoutedPropertyChangedEventArgs<DateTime?> e)
        {
            RaiseEvent(e);
        }
        #endregion

        #region 事件处理
        private void Calendar_SelectedDatesChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateSelectedDateTime();
        }

        /// <summary>
        /// 鼠标离开Calendar时使其失去焦点
        /// </summary>
        private void Calendar_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (sender is Calendar calendar)
            {
                // 移除焦点，使日历控件失去焦点状态
                calendar.Focusable = false;
                calendar.Focusable = true; // 重新设置为可焦点，以便下次正常使用
            }
        }

        private void Calendar_PreviewMouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            //第一种方法
            if (Mouse.Captured is CalendarItem)
            {
                Mouse.Capture(null);
            }
            //第二种方法（点击日历中央空白会导致退出）
            //if (sender != null)
            //{
            //    UIElement el = (UIElement)sender;
            //    el.ReleaseStylusCapture();
            //}
        }

        private void ListClock_DisplayTimeChanged(object sender, FunctionEventArgs<DateTime> e)
        {
            UpdateDisplayControls(e.Info);
            UpdateSelectedDateTime();
        }

        private void TodayButton_Click(object sender, RoutedEventArgs e)
        {
            Calendar.SelectedDate = DateTime.Now.Date;
            ListClock.SelectedTime = DateTime.Now;
            Calendar.DisplayDate = DateTime.Now.Date;
            UpdateSelectedDateTime();
        }

        private void ConfirmButton_Click(object sender, RoutedEventArgs e)
        {
            // 确认按钮点击，触发事件
            var confirmEventArgs = new RoutedEventArgs(ConfirmButtonClickEvent);
            RaiseEvent(confirmEventArgs);
        }

        #region ConfirmButtonClick 事件
        public static readonly RoutedEvent ConfirmButtonClickEvent = EventManager.RegisterRoutedEvent(
            "ConfirmButtonClick",
            RoutingStrategy.Bubble,
            typeof(RoutedEventHandler),
            typeof(CalendarWithClock)
        );

        public event RoutedEventHandler ConfirmButtonClick
        {
            add { AddHandler(ConfirmButtonClickEvent, value); }
            remove { RemoveHandler(ConfirmButtonClickEvent, value); }
        }
        #endregion

        private void UpdateSelectedDateTime()
        {
            if (Calendar.SelectedDate.HasValue)
            {
                var datePart = Calendar.SelectedDate.Value.Date;
                var timePart = ListClock.DisplayTime;
                SelectedDateTime = new DateTime(
                    datePart.Year, datePart.Month, datePart.Day,
                    timePart.Hour, timePart.Minute, timePart.Second
                );
            }
        }
        #endregion


    }
}