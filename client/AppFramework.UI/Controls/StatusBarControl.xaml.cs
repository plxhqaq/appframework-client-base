using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 底部状态栏三段式控件：左 = 当前日期时间 + 软件运行时长，中 = 设备连接状态指示灯，右 = 系统日志按钮。
    /// 只做呈现与分区，不取数、不含定时器：文本与指示灯集合由宿主（MainWindow）注入，
    /// 日志按钮只翻转 <see cref="IsLogPanelOpen"/>，右侧日志面板本体归宿主所有。
    /// </summary>
    /// <remarks>
    /// 为什么需要本控件：WPF 的 StatusBar 用 StatusBarPanel 排布，该项只按顺序从左往右摆、
    /// 每项槽宽恰为自身期望宽度，因此 StatusBarItem 上的 HorizontalAlignment=Center/Right 不起作用，
    /// 中间与右侧内容全部堆在左边。本控件保留 hc 的 StatusBarBaseStyle 皮肤，
    /// 仅把 ItemsPanel 换成 * | Auto | * 三列 Grid —— 左右两列恒等宽，中间列必定落在整条状态栏的水平中心。
    /// 指示灯项按属性名约定绑定（ToolTip / StateColor + 卡片用的 StateBrush/TypeText/StateText/
    /// ConnectedAtText/DurationText/HeartbeatText），宿主传入的集合元素需具备这些属性。
    /// </remarks>
    public partial class StatusBarControl : UserControl
    {
        public StatusBarControl()
        {
            InitializeComponent();
        }

        #region 依赖属性定义

        public static readonly DependencyProperty DateTimeTextProperty = DependencyProperty.Register(
            "DateTimeText", typeof(string), typeof(StatusBarControl), new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty RuntimeTextProperty = DependencyProperty.Register(
            "RuntimeText", typeof(string), typeof(StatusBarControl), new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty IndicatorsProperty = DependencyProperty.Register(
            "Indicators", typeof(IEnumerable), typeof(StatusBarControl), new PropertyMetadata(null));

        // BindsTwoWayByDefault：宿主把本属性接到日志面板分隔条的 IsPanelVisible 时无需再写 Mode，
        // 且面板因其它原因收起后，按钮的按下态能同步回来
        public static readonly DependencyProperty IsLogPanelOpenProperty = DependencyProperty.Register(
            "IsLogPanelOpen", typeof(bool), typeof(StatusBarControl),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        // 最左侧服务器连接指示灯：只收依赖属性（颜色 + 提示），与设备指示灯同一注入约定，不含业务
        public static readonly DependencyProperty ServerStateBrushProperty = DependencyProperty.Register(
            "ServerStateBrush", typeof(Brush), typeof(StatusBarControl), new PropertyMetadata(null));

        public static readonly DependencyProperty ServerStateToolTipProperty = DependencyProperty.Register(
            "ServerStateToolTip", typeof(string), typeof(StatusBarControl), new PropertyMetadata(string.Empty));

        // 当前账户自动退出倒计时（右侧区域）：文本由宿主每秒注入，可见性为假时整块隐去
        public static readonly DependencyProperty LogoutCountdownTextProperty = DependencyProperty.Register(
            "LogoutCountdownText", typeof(string), typeof(StatusBarControl), new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty LogoutCountdownVisibleProperty = DependencyProperty.Register(
            "LogoutCountdownVisible", typeof(bool), typeof(StatusBarControl), new PropertyMetadata(false));

        #endregion

        #region 属性访问器

        /// <summary>左侧：当前日期时间文本（由宿主每秒刷新）</summary>
        public string DateTimeText
        {
            get { return (string)GetValue(DateTimeTextProperty); }
            set { SetValue(DateTimeTextProperty, value); }
        }

        /// <summary>左侧：软件运行时长文本（由宿主每秒刷新，悬停提示为「软件运行时长」）</summary>
        public string RuntimeText
        {
            get { return (string)GetValue(RuntimeTextProperty); }
            set { SetValue(RuntimeTextProperty, value); }
        }

        /// <summary>中间：设备连接状态指示灯集合（元素需提供 StateColor 与 ToolTip）</summary>
        public IEnumerable? Indicators
        {
            get { return (IEnumerable?)GetValue(IndicatorsProperty); }
            set { SetValue(IndicatorsProperty, value); }
        }

        /// <summary>右侧：系统日志面板（抽屉）是否展开，与宿主的抽屉状态双向同步</summary>
        public bool IsLogPanelOpen
        {
            get { return (bool)GetValue(IsLogPanelOpenProperty); }
            set { SetValue(IsLogPanelOpenProperty, value); }
        }

        /// <summary>最左侧：服务器连接指示灯颜色（离线红/连接中黄/在线绿/禁用灰，由宿主注入）</summary>
        public Brush? ServerStateBrush
        {
            get { return (Brush?)GetValue(ServerStateBrushProperty); }
            set { SetValue(ServerStateBrushProperty, value); }
        }

        /// <summary>最左侧：服务器连接指示灯悬停提示（状态文案，由宿主注入）</summary>
        public string ServerStateToolTip
        {
            get { return (string)GetValue(ServerStateToolTipProperty); }
            set { SetValue(ServerStateToolTipProperty, value); }
        }

        /// <summary>运行时长右侧：当前账户自动退出倒计时文本（由宿主每秒刷新）</summary>
        public string LogoutCountdownText
        {
            get { return (string)GetValue(LogoutCountdownTextProperty); }
            set { SetValue(LogoutCountdownTextProperty, value); }
        }

        /// <summary>运行时长右侧：退出倒计时是否可见（无倒计时为 false，整块隐去）</summary>
        public bool LogoutCountdownVisible
        {
            get { return (bool)GetValue(LogoutCountdownVisibleProperty); }
            set { SetValue(LogoutCountdownVisibleProperty, value); }
        }

        #endregion

        #region 设备连接信息卡片

        /// <summary>
        /// 点击状态灯：在本控件唯一共享的 Popup 里展示该设备的只读连接信息。
        /// 只写 PlacementTarget / DataContext / IsOpen，不做任何取数与定时（卡片字段由宿主注入的指示灯 VM 每秒推新）。
        /// 收起交给 StaysOpen=False（点卡片外部或再点状态灯都会由 Popup 自己关掉），
        /// 因此这里不需要自己记住“当前是谁的卡片”，也就不会出现“弹不出来”的残留状态。
        /// </summary>
        private void OnIndicatorClick(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement element)
            {
                return;
            }

            DeviceCardPopup.PlacementTarget = element;
            DeviceCardPopup.DataContext = element.DataContext;
            DeviceCardPopup.IsOpen = true;
        }

        #endregion

        #region 应用信息卡片

        /// <summary>
        /// 点击「时钟 + 运行时长」：弹出应用信息卡片（版本 / 更新时间 / 版本说明 / 运行时长）。
        /// 开法与 <see cref="OnIndicatorClick"/> 完全同构：只写 PlacementTarget / DataContext / IsOpen，
        /// 收起交给 StaysOpen=False，不自记“当前弹的是谁”。
        /// DataContext 指本控件而非某个数据对象：卡片里的版本类字段走 x:Static 的显式 Source，
        /// 只有运行时长行需要读本控件的 RuntimeText，而 Popup 子树不在本控件视觉树内，
        /// RelativeSource / ElementName 都跨不过这道边界。
        /// </summary>
        private void OnAppInfoClick(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement element)
            {
                return;
            }

            AppInfoPopup.PlacementTarget = element;
            AppInfoPopup.DataContext = this;
            AppInfoPopup.IsOpen = true;
        }

        #endregion
    }
}
