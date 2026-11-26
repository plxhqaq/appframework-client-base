using System.Windows;
using System.Windows.Controls;
using AppFramework.Data.Processing.Abstractions;
using AppFramework.ViewModels.Archive;

namespace AppFramework.View.Archive
{
    /// <summary>
    /// 工具参数编辑模板选择器：按 <see cref="ToolParameterDescriptor.Kind"/>
    /// 返回 StepParameterTemplates.xaml 中对应的 DataTemplate。
    /// </summary>
    public class ParameterTemplateSelector : DataTemplateSelector
    {
        /// <summary>整数参数模板（NumericUpDown）</summary>
        public DataTemplate? IntegerTemplate { get; set; }

        /// <summary>浮点参数模板（NumericUpDown）</summary>
        public DataTemplate? DoubleTemplate { get; set; }

        /// <summary>布尔参数模板（CheckBox）</summary>
        public DataTemplate? BooleanTemplate { get; set; }

        /// <summary>枚举参数模板（ComboBox）</summary>
        public DataTemplate? EnumTemplate { get; set; }

        /// <summary>区间范围参数模板（TextBox）</summary>
        public DataTemplate? RangeTemplate { get; set; }

        /// <summary>普通字符串参数模板（TextBox）</summary>
        public DataTemplate? StringTemplate { get; set; }

        /// <summary>颜色参数模板（预览色块 + 色板下拉）</summary>
        public DataTemplate? ColorTemplate { get; set; }

        /// <summary>表达式参数模板（TextBox）</summary>
        public DataTemplate? ExpressionTemplate { get; set; }

        /// <summary>前序步骤引用参数模板（ComboBox）</summary>
        public DataTemplate? StepReferenceTemplate { get; set; }

        /// <summary>变量映射参数模板（键值行编辑）</summary>
        public DataTemplate? VariableMapTemplate { get; set; }

        /// <summary>文件路径参数模板（TextBox + 浏览按钮）</summary>
        public DataTemplate? FileTemplate { get; set; }

        /// <summary>数值列表参数模板（条目化：逐条添加测量值）</summary>
        public DataTemplate? DoubleListTemplate { get; set; }

        /// <summary>点列表参数模板（条目化：逐条添加 x,y）</summary>
        public DataTemplate? PointListTemplate { get; set; }

        /// <summary>文件列表参数模板（条目化：逐条添加文件路径）</summary>
        public DataTemplate? FileListTemplate { get; set; }

        /// <inheritdoc />
        public override DataTemplate? SelectTemplate(object? item, DependencyObject container)
        {
            if (item is ToolParameterItemViewModel viewModel)
            {
                return viewModel.Descriptor.Kind switch
                {
                    ToolParameterKind.Integer => IntegerTemplate,
                    ToolParameterKind.Double => DoubleTemplate,
                    ToolParameterKind.Boolean => BooleanTemplate,
                    ToolParameterKind.Enum => EnumTemplate,
                    ToolParameterKind.Range => RangeTemplate,
                    ToolParameterKind.String => StringTemplate,
                    ToolParameterKind.Color => ColorTemplate,
                    ToolParameterKind.Expression => ExpressionTemplate,
                    ToolParameterKind.StepReference => StepReferenceTemplate,
                    ToolParameterKind.VariableMap => VariableMapTemplate,
                    ToolParameterKind.File => FileTemplate,
                    ToolParameterKind.DoubleList => DoubleListTemplate,
                    ToolParameterKind.PointList => PointListTemplate,
                    ToolParameterKind.FileList => FileListTemplate,
                    _ => null
                };
            }
            return base.SelectTemplate(item, container);
        }
    }
}
