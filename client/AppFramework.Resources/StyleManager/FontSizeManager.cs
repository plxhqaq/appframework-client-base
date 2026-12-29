using System.ComponentModel;

namespace AppFramework.Resources.StyleManager
{
    /// <summary>
    /// 全局字体大小管理类
    /// </summary>
    /// <remarks>
    /// G7-4：本类实现 <see cref="IFontSizeManager"/>，静态 <see cref="Instance"/> 仍是 XAML 绑定源与进程级唯一实例，
    /// DI 容器注册的也是同一个实例，消费方可经构造函数注入抽象而不必直引具体类型（行为中性）。
    /// </remarks>
    public class FontSizeManager : IFontSizeManager
    {
        private const double DefaultBodyFontSize = 20;
        private const double MinPercentage = 50;
        private const double MaxPercentage = 500;

        /// <summary>
        /// 懒加载
        /// </summary>
        private static readonly Lazy<FontSizeManager> _lazy = new(() => new FontSizeManager());
        public static FontSizeManager Instance => _lazy.Value;

        private double _bodyFontSize = DefaultBodyFontSize;

        /// <summary>
        /// 当前字体大小百分比（50%-500%）
        /// </summary>
        public double FontSizePercentage
        {
            get => BodyFontSize / DefaultBodyFontSize * 100;
            set => ChangeFontSize(value);
        }

        /// <summary>
        /// 正文字体大小
        /// </summary>
        public double BodyFontSize
        {
            get => _bodyFontSize;
            private set
            {
                if (_bodyFontSize != value)
                {
                    _bodyFontSize = value;
                    OnPropertyChanged(nameof(BodyFontSize));
                    OnPropertyChanged(nameof(TitleFontSize));
                    OnPropertyChanged(nameof(CommentFontSize));
                    OnPropertyChanged(nameof(FontSize75));
                    OnPropertyChanged(nameof(FontSize70));
                    OnPropertyChanged(nameof(FontSize60));
                    OnPropertyChanged(nameof(FontSize50));
                    // 派生属性必须一并通知：XAML 侧（AntTable 的 DataGrid 行高/列头高）直接绑本属性，
                    // 少这一句则绑定了 RowHeightAuto 的样式在字号变化后不会刷新
                    OnPropertyChanged(nameof(RowHeightAuto));
                    OnPropertyChanged(nameof(RowHeightCompact));
                    OnPropertyChanged(nameof(AlarmHeaderHeight));
                }
            }
        }

        /// <summary>
        /// 标题字体大小（正文字体大小的125%）
        /// </summary>
        public double TitleFontSize => BodyFontSize * 1.25;

        /// <summary>
        /// 注释字体大小（正文字体大小的90%）
        /// </summary>
        public double CommentFontSize => BodyFontSize * 0.9;

        /// <summary>
        /// 75%字体大小
        /// </summary>
        public double FontSize75 => BodyFontSize * 0.75;

        /// <summary>
        /// 以下三档为密集区小字（画布节点、徽章、副标题等）准备的等比台阶：
        /// 默认正文 20 时依次为 14 / 12 / 10，与该类元素原先写死的字号等观，
        /// 但会随字体档位同比伸缩（高分屏/调大字体时不再“整页变大、节点文字依旧小”）。
        /// </summary>
        public double FontSize70 => BodyFontSize * 0.7;

        /// <summary>密集区字号（默认 12）</summary>
        public double FontSize60 => BodyFontSize * 0.6;

        /// <summary>徽章/角标字号（默认 10）</summary>
        public double FontSize50 => BodyFontSize * 0.5;

        /// <summary>
        /// 自适应行高（正文字体的 3 倍）：供表格行高/列头高直接绑定，随字号同步伸缩
        /// </summary>
        public double RowHeightAuto => BodyFontSize * 3;

        /// <summary>
        /// 紧凑行高（正文字体的 1.5 倍，默认 30）：供只读密集表格（如伺服压机主页步序/数据链）
        /// 的 small 样式绑定，行高/列头高同比伸缩，避免视图写死像素。
        /// </summary>
        public double RowHeightCompact => BodyFontSize * 1.5;

        /// <summary>
        /// 报警卡片标题栏高度（正文字体的 2 倍，默认 40）：比通用行高（3 倍=60）更紧凑，
        /// 用于右下角卡片标题栏“减小高度”，同时让单张卡片更矮、一屏能容纳更多条不触发淘汰闪烁。
        /// </summary>
        public double AlarmHeaderHeight => BodyFontSize * 2;

        public double WarkmarkFontSize => 80;

        /// <summary>
        /// 属性变化事件
        /// </summary>
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>
        /// 通过百分比调整正文字体大小
        /// </summary>
        /// <param name="percentage">百分比值（50%-500%）</param>
        public void ChangeFontSize(double percentage)
        {
            // 确保百分比在有效范围内
            double clampedPercentage = Math.Max(MinPercentage, Math.Min(MaxPercentage, percentage));

            // 计算新的正文字体大小
            BodyFontSize = DefaultBodyFontSize * (clampedPercentage / 100);
        }

        /// <summary>
        /// 触发属性变化事件
        /// </summary>
        /// <param name="propertyName">属性名称</param>
        protected virtual void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}