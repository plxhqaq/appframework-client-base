using System.Windows;
using System.Windows.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 自制搜索框：描边外框 + 输入区 + 清空叉（有内容时出现）+ 右端搜索指示图标。
    ///
    /// 设计要点：
    /// · 只有一个对外值 —— <see cref="Text"/>（默认双向绑定、逐字上屏即更新），
    ///   宿主拿到新值后自行决定何时过滤（侧栏在宿主侧做防抖，中文输入法逐字上屏时不该整表反复重排）。
    /// · 搜索图标纯装饰：本控件是"输入即搜"，没有提交动作，因此不做 Command、不做回车回调，
    ///   避免宿主误以为还要接一个查询命令。
    /// · 不自带过滤逻辑，也不认识任何业务模型：过滤规则由宿主实现（见 SideBarControl.ApplyFilter）。
    /// · <see cref="IsLoading"/> 只把右端的搜索指示图标换成加载圈，不改变可输入、可清空这些既有行为：
    ///   宿主在加载期间自行决定要不要过滤（侧栏的做法是等加载完再搜）。
    /// </summary>
    public partial class SearchBoxControl : UserControl
    {
        public SearchBoxControl()
        {
            InitializeComponent();
        }

        #region 依赖属性

        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
            nameof(Text), typeof(string), typeof(SearchBoxControl),
            new FrameworkPropertyMetadata(string.Empty,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTextChanged));

        public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(
            nameof(Placeholder), typeof(string), typeof(SearchBoxControl), new PropertyMetadata(string.Empty));

        /// <summary>宿主侧长耗时操作（首次构建页面文案索引）进行中；本控件只显示状态，不因此拦输入</summary>
        public static readonly DependencyProperty IsLoadingProperty = DependencyProperty.Register(
            nameof(IsLoading), typeof(bool), typeof(SearchBoxControl), new PropertyMetadata(false));

        #endregion

        #region 属性访问器

        /// <summary>搜索关键词（空串表示无关键词，宿主应据此恢复全量）</summary>
        public string Text
        {
            get { return (string)GetValue(TextProperty); }
            set { SetValue(TextProperty, value); }
        }

        /// <summary>空态提示文案（由宿主取词注入，本控件不做本地化）</summary>
        public string Placeholder
        {
            get { return (string)GetValue(PlaceholderProperty); }
            set { SetValue(PlaceholderProperty, value); }
        }

        /// <summary>是否显示加载圈（true 时右端搜索指示图标换成加载圈）</summary>
        public bool IsLoading
        {
            get { return (bool)GetValue(IsLoadingProperty); }
            set { SetValue(IsLoadingProperty, value); }
        }

        #endregion

        /// <summary>关键词变化事件（供不便使用绑定的宿主订阅；值同一时刻只有一份，事件参数即新关键词）</summary>
        public event EventHandler<string>? SearchTextChanged;

        /// <summary>清空并归还焦点：清空走 <see cref="Text"/> 本体，双向绑定会把内部输入框一并刷成空</summary>
        private void ClearButton_Click(object sender, RoutedEventArgs e)
        {
            Text = string.Empty;
            InputTextBox.Focus();
        }

        private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is SearchBoxControl box)
            {
                box.SearchTextChanged?.Invoke(box, box.Text);
            }
        }
    }
}
