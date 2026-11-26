using System.Windows;
using System.Windows.Controls;
using AppFramework.Data.Processing.Models;
using AppFramework.ViewModels.Archive;

namespace AppFramework.View.Archive
{
    /// <summary>
    /// 节点编辑页模板选择器：按节点类型（<see cref="NodeKind"/>）与工具标识（ToolId）
    /// 返回 NodeEditorTemplates.xaml 中对应的 DataTemplate。
    /// 工具类型切换已从节点编辑移除，故此处只做"哪个工具 → 哪一页"的静态映射；
    /// 未登记工具（IsUnregisteredTool）与取不到专属页时统一回退通用页，不抛异常。
    /// </summary>
    public class NodeEditorTemplateSelector : DataTemplateSelector
    {
        /// <summary>数据源节点页（输入曲线键）</summary>
        public DataTemplate? SourceTemplate { get; set; }

        /// <summary>输出项（测试项）节点页（输出定义 / 判定 / 分级）</summary>
        public DataTemplate? OutputTemplate { get; set; }

        /// <summary>滑动平均滤波页</summary>
        public DataTemplate? MovingAverageTemplate { get; set; }

        /// <summary>一阶低通滤波页</summary>
        public DataTemplate? LowPassTemplate { get; set; }

        /// <summary>巴特沃斯滤波页（含奈奎斯特越界告警）</summary>
        public DataTemplate? ButterworthTemplate { get; set; }

        /// <summary>校正工具页（值/点/曲线共用：公式说明 + 校正状态）</summary>
        public DataTemplate? CorrectionTemplate { get; set; }

        /// <summary>曲线统计/表达式/持久化等目录驱动参数页</summary>
        public DataTemplate? ToolParamsTemplate { get; set; }

        /// <summary>曲线输出工具页（参数体 + StandardCurve 标样生成）</summary>
        public DataTemplate? CurveDisplayTemplate { get; set; }

        /// <summary>未登记工具兜底页（通用键值编辑 + 未登记提示）</summary>
        public DataTemplate? FallbackTemplate { get; set; }

        /// <inheritdoc />
        public override DataTemplate? SelectTemplate(object? item, DependencyObject container)
        {
            if (item is not GraphNodeViewModel node)
            {
                return base.SelectTemplate(item, container);
            }

            if (node.Kind == NodeKind.Source)
            {
                return SourceTemplate ?? FallbackTemplate;
            }

            if (node.Kind == NodeKind.Output)
            {
                return OutputTemplate ?? FallbackTemplate;
            }

            // 未登记工具（参数目录为空）：走通用键值兜底页
            if (node.IsUnregisteredTool)
            {
                return FallbackTemplate ?? ToolParamsTemplate;
            }

            DataTemplate? toolTemplate = node.ToolId switch
            {
                "Filter.MovingAverage" => MovingAverageTemplate,
                "Filter.LowPass" => LowPassTemplate,
                "Filter.Butterworth" => ButterworthTemplate,
                "Correct.Value" or "Correct.Point" or "Correct.Curve" => CorrectionTemplate,
                "Output.CurveDisplay" => CurveDisplayTemplate,
                _ => ToolParamsTemplate
            };

            return toolTemplate ?? FallbackTemplate;
        }
    }
}
