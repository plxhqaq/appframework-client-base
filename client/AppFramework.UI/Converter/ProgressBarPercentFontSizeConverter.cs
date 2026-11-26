using System.Globalization;
using System.Windows.Data;

namespace AppFramework.UI.Converter
{
    /// <summary>
    /// ActualHeight → 百分比文字字号（按条高取 55%，钳在 10~14 之间）。
    /// 条高本身跟随全局字号设置（使用方把 Height 绑到同行按钮的实际高度），所以这里只按几何高度取值，
    /// 不直接绑 FontSizeManager：否则厚条里字太小、细条里字会被裁，两头都不好看。
    /// </summary>
    public class ProgressBarPercentFontSizeConverter : IValueConverter
    {
        private const double MinFontSize = 10;
        private const double MaxFontSize = 14;
        private const double HeightRatio = 0.55;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            double height = value is double h ? h : 0;
            double size = height * HeightRatio;
            if (size < MinFontSize)
            {
                size = MinFontSize;
            }
            else if (size > MaxFontSize)
            {
                size = MaxFontSize;
            }

            return size;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
