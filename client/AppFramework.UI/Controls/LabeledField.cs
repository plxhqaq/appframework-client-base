using System.Windows;
using System.Windows.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 设置页「左标签 + 右输入」统一容器：内部两列 Grid，左列定宽放右对齐 TextBlock 标签，
    /// 右列放输入内容（Content）。标签与内容均纵向居中，跨行按固定 <see cref="LabelWidth"/> 对齐。
    ///
    /// 用于取代 hc:TitleElement 的左标题——其标题单元是无本地垂直值的收缩元素，落在自动行中
    /// 「收缩 + 居中」不确定，易贴底/错位；本容器直接锁定对齐，观感可控。
    ///
    /// 默认模板在 App.xaml 以隐式样式提供；各页可用页内隐式样式（BasedOn 全局隐式样式）覆盖
    /// <see cref="LabelWidth"/>（如档案 200、设备调试 130、记录查询/属性面板 110）。
    /// 本控件下沉至 AppFramework.UI，供宿主与模块自有页面共同引用。
    /// </summary>
    public class LabeledField : ContentControl
    {
        /// <summary>标签摆放位置：顶部左侧（默认，全应用统一）或左侧（兼容旧页面显式指定）。</summary>
        public enum LabelPlacementMode
        {
            /// <summary>标签在输入框左侧（右对齐，与 <see cref="LabelWidth"/> 列宽对齐）。</summary>
            Left,
            /// <summary>标签在输入框正上方（左对齐，默认）。</summary>
            Top,
        }

        public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
            nameof(Label), typeof(object), typeof(LabeledField), new PropertyMetadata(null));

        /// <summary>左侧标签文字（通常绑定语言键或字段显示名）。</summary>
        public object Label
        {
            get => GetValue(LabelProperty);
            set => SetValue(LabelProperty, value);
        }

        public static readonly DependencyProperty LabelMinHeightProperty = DependencyProperty.Register(
            nameof(LabelMinHeight), typeof(double), typeof(LabeledField), new PropertyMetadata(0d));

        /// <summary>Top 版式标签区最小高度（默认 0=按内容）；多列字段需要统一输入框高度时设为两行标签高度。</summary>
        public double LabelMinHeight
        {
            get => (double)GetValue(LabelMinHeightProperty);
            set => SetValue(LabelMinHeightProperty, value);
        }

        public static readonly DependencyProperty LabelWidthProperty = DependencyProperty.Register(
            nameof(LabelWidth), typeof(GridLength), typeof(LabeledField), new PropertyMetadata(new GridLength(160)));

        /// <summary>标签列宽（默认 160，各页按需覆盖）。</summary>
        public GridLength LabelWidth
        {
            get => (GridLength)GetValue(LabelWidthProperty);
            set => SetValue(LabelWidthProperty, value);
        }

        public static readonly DependencyProperty LabelPlacementProperty = DependencyProperty.Register(
            nameof(LabelPlacement), typeof(LabelPlacementMode), typeof(LabeledField), new PropertyMetadata(LabelPlacementMode.Top));

        /// <summary>标签摆放位置（默认 <see cref="LabelPlacementMode.Top"/>；显式设为 Left 时回到输入框左侧）。</summary>
        public LabelPlacementMode LabelPlacement
        {
            get => (LabelPlacementMode)GetValue(LabelPlacementProperty);
            set => SetValue(LabelPlacementProperty, value);
        }

        public static readonly DependencyProperty LabelSharedSizeGroupProperty = DependencyProperty.Register(
            nameof(LabelSharedSizeGroup), typeof(string), typeof(LabeledField), new PropertyMetadata(string.Empty));

        /// <summary>
        /// Left 版式标签列的共享尺寸组名（默认空=不参与）。置为非空（如 "NPLabel"）并把
        /// <see cref="LabelWidth"/> 设为 Auto 时，标签列宽度并入该共享组，复刻原「按页共享最宽标签自动对齐」
        /// 行为；须在某个 <c>Grid.IsSharedSizeScope="True"</c> 作用域根之下。
        /// </summary>
        public string LabelSharedSizeGroup
        {
            get => (string)GetValue(LabelSharedSizeGroupProperty);
            set => SetValue(LabelSharedSizeGroupProperty, value);
        }

        public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(
            nameof(Detail), typeof(object), typeof(LabeledField), new PropertyMetadata(null));

        /// <summary>
        /// Left 版式下控件列的第二行内容（错误/提示/chips），与 <see cref="System.Windows.Controls.ContentControl.Content"/>
        /// 同处控件列但另起一行落在其下方。默认 null 时该行自动塌陷，不影响单行字段。
        /// 标签恒与第一行（Content）互居中对齐，摘要/错误出现只撑高第二行、不使输入贴顶。
        /// </summary>
        public object Detail
        {
            get => GetValue(DetailProperty);
            set => SetValue(DetailProperty, value);
        }
    }
}
