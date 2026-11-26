using System.Windows;
using System.Windows.Controls;
using AppFramework.ViewModels.History;

namespace AppFramework.View.History
{
    /// <summary>
    /// 预览页签内容模板选择器：按 <see cref="PreviewTabViewModel.Kind"/>
    /// 返回 RecordQueryView.xaml 中对应的 DataTemplate（总览/数据文本/图像）。
    /// </summary>
    public class PreviewTabTemplateSelector : DataTemplateSelector
    {
        /// <summary>总览页签模板（图表 + 测试项列表）</summary>
        public DataTemplate? OverviewTemplate { get; set; }

        /// <summary>曲线数据页签模板（数据文本）</summary>
        public DataTemplate? CurveTemplate { get; set; }

        /// <summary>点数据页签模板（数据文本）</summary>
        public DataTemplate? PointsTemplate { get; set; }

        /// <summary>数值数据页签模板（数据文本）</summary>
        public DataTemplate? ValuesTemplate { get; set; }

        /// <summary>测试项页签模板（数据文本）</summary>
        public DataTemplate? ItemsTemplate { get; set; }

        /// <summary>图像存档页签模板（两张截图）</summary>
        public DataTemplate? ImagesTemplate { get; set; }

        /// <inheritdoc />
        public override DataTemplate? SelectTemplate(object? item, DependencyObject container)
        {
            if (item is PreviewTabViewModel tab)
            {
                return tab.Kind switch
                {
                    PreviewTabKind.Overview => OverviewTemplate,
                    PreviewTabKind.Curve => CurveTemplate,
                    PreviewTabKind.Points => PointsTemplate,
                    PreviewTabKind.Values => ValuesTemplate,
                    PreviewTabKind.Items => ItemsTemplate,
                    PreviewTabKind.Images => ImagesTemplate,
                    _ => null
                };
            }
            return base.SelectTemplate(item, container);
        }
    }
}
