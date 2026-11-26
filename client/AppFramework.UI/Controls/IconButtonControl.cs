using System.Windows;
using System.Windows.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 带图标的按钮（图标 + 文字）。
    ///
    /// 设计要点：本类是 <see cref="Button"/> 的子类，只往 ContentTemplate 里放"图标槽 + 文字"的排版，
    /// 高度 / 内距 / 字号 / 圆角 / 配色一律继续由 Button 样式家族（ButtonBaseStyle、ButtonPrimary、
    /// ButtonDanger 及 Setting* 派生键）决定 —— 全程序按钮尺寸只有一个来源，
    /// 不会再出现每个页面各调一套 Margin 导致对不齐。
    ///
    /// 实现手法：构造时把内容模板以"本地值"写进 <see cref="ContentControl.ContentTemplateProperty"/>。
    /// 本地值优先级高于样式 Setter，因此调用点可以直接沿用现成的 Button 样式键而不丢图标排版；
    /// 又因为本控件本身就是 Button，Command / Click / IsEnabled / ToolTip /
    /// hc:BorderElement.CornerRadius（ElementGroup 分组圆角）等原生能力零成本可用。
    ///
    /// 用法约定：<c>Content</c> 放文字，图标二选一 —— <c>IconGlyph</c>（字体图标码位，字号跟随按钮）
    /// 或 <c>Icon</c>（任意控件：Image、Path、加载圈等，用于需要动态图标的场合）。
    ///
    /// 模板内的文字槽直接绑本控件的 <c>Content</c>（<c>RelativeSource=AncestorType</c>，不写 <c>Text="{Binding}"</c>）：
    /// 后者靠 ContentPresenter 恰好把 DataContext 置为 Content 这一隐式行为，Content 是复杂对象时会渲染成 ToString()。
    ///
    /// 【踩过的坑：“图标在、文字空”】不是绑定问题，而是构造器里给 Content 写兜底本地值：
    /// 模板外“先跑构造器、后赋 XAML 属性”，XAML 能覆盖它；模板内（BAML 记录重放）实测相反，
    /// 构造器写的空串反而把调用点的 Content 冲掉。兜底值因此只能走元数据默认值（见静态构造器）。
    /// </summary>
    public class IconButtonControl : Button
    {
        /// <summary>图标 + 文字内容模板的资源键，模板定义在 Themes/Controls/AntButton.xaml</summary>
        internal const string ContentTemplateKey = "AntIconButtonContentTemplate";

        static IconButtonControl()
        {
            // 【必须给非 null 默认值】ContentPresenter 在 Content 为 null 时根本不会实例化 ContentTemplate，
            // 纯图标按钮（只有 IconGlyph、没有文字）会退化成空白按钮。
            // 这个兜底值必须走元数据默认值，不能走构造器里的 SetValue：后者是「本地值」，会把调用点 XAML
            // 写好的 Content 冲掉（实测：DataTemplate 里的 Content="打开节点编辑" 到运行期变成空串，
            // 而模板外的同一个按钮正常），表现成“图标在、文字空”。元数据默认值优先级低于本地值，
            // XAML / 代码赋的 Content 天然覆盖它。
            ContentProperty.OverrideMetadata(typeof(IconButtonControl), new FrameworkPropertyMetadata(string.Empty));
        }

        public IconButtonControl()
        {
            ApplyContentTemplate(ContentTemplateKey);
        }

        /// <summary>
        /// 用应用资源里的内容模板覆盖基类模板（派生类换自己的排版时调用）。
        /// 取不到模板时静默跳过：此时退化为普通按钮，只显示文字，不影响功能。
        /// </summary>
        protected void ApplyContentTemplate(string key)
        {
            if (Application.Current?.Resources is { } resources
                && resources.Contains(key)
                && resources[key] is DataTemplate template)
            {
                SetValue(ContentTemplateProperty, template);
            }
        }

        #region Icon 任意控件图标

        public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
            nameof(Icon), typeof(object), typeof(IconButtonControl), new PropertyMetadata(null));

        /// <summary>
        /// 图标槽的任意内容（Image / Path / 加载圈控件等）。与 <see cref="IconGlyph"/> 二选一。
        /// </summary>
        public object? Icon
        {
            get => GetValue(IconProperty);
            set => SetValue(IconProperty, value);
        }

        #endregion

        #region IconGlyph 字体图标

        public static readonly DependencyProperty IconGlyphProperty = DependencyProperty.Register(
            nameof(IconGlyph), typeof(string), typeof(IconButtonControl), new PropertyMetadata(string.Empty));

        /// <summary>
        /// 字体图标码位（如 <c>&amp;#xe63b;</c>），由模板里的 TextBlock 以 IconFont 渲染，
        /// 字号继承按钮，因此与右侧文字保持同一视觉重量。
        /// </summary>
        public string IconGlyph
        {
            get => (string)GetValue(IconGlyphProperty);
            set => SetValue(IconGlyphProperty, value);
        }

        #endregion

        #region IconMirrorHorizontal 图标水平镜像

        public static readonly DependencyProperty IconMirrorHorizontalProperty = DependencyProperty.Register(
            nameof(IconMirrorHorizontal), typeof(bool), typeof(IconButtonControl), new PropertyMetadata(false));

        /// <summary>
        /// 图标槽水平镜像（左右翻转）。用于“成对且互逆”的图标只画了一个方向的情形：
        /// 重做用撤销图标的 y 轴镜像，无需为反向再占一个码位。
        /// 只镜像字形、不改测量宽度（镜像发生在图标自身的 RenderTransform 上），
        /// 因此按钮尺寸与同组其它按钮仍对齐；文字不受影响。
        /// </summary>
        public bool IconMirrorHorizontal
        {
            get => (bool)GetValue(IconMirrorHorizontalProperty);
            set => SetValue(IconMirrorHorizontalProperty, value);
        }

        #endregion

        #region IconMirrorVertical 图标垂直镜像

        public static readonly DependencyProperty IconMirrorVerticalProperty = DependencyProperty.Register(
            nameof(IconMirrorVertical), typeof(bool), typeof(IconButtonControl), new PropertyMetadata(false));

        /// <summary>
        /// 图标槽垂直镜像（上下翻转）。适用于只画了单一纵方向、需要翻成反向的成对图标：
        /// 左右镜像对竖方向箭头几乎看不出差异，上下镜像才是语义正确的反向。
        /// 「导入/导出」已不再走本属性：导出有独立码位 e66c（见码位表），不靠 e668 上下翻。
        /// 与 <see cref="IconMirrorHorizontal"/> 可同时为真（模板内合成 ScaleX=-1 且 ScaleY=-1）。
        /// 同样只翻字形不改测量宽度，文字不受影响。
        /// </summary>
        public bool IconMirrorVertical
        {
            get => (bool)GetValue(IconMirrorVerticalProperty);
            set => SetValue(IconMirrorVerticalProperty, value);
        }

        #endregion

        #region IconRotation 图标旋转（刷新动画）

        public static readonly DependencyProperty IconRotationProperty = DependencyProperty.Register(
            nameof(IconRotation), typeof(double), typeof(IconButtonControl), new PropertyMetadata(0d));

        /// <summary>
        /// 图标槽旋转角度（度）。把动画目标从"模板内部命名元素"提升到控件属性，
        /// 视图侧即可在 ContentTemplate 封装之后继续做点击旋转动画：
        /// <c>Storyboard.TargetProperty="(ctrl:IconButtonControl.IconRotation)"</c>。
        /// </summary>
        public double IconRotation
        {
            get => (double)GetValue(IconRotationProperty);
            set => SetValue(IconRotationProperty, value);
        }

        #endregion
    }
}
