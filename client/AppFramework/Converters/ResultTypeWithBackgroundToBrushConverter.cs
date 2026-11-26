using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using AppFramework.Entity.History.Base;
using Color = System.Windows.Media.Color;

namespace AppFramework.Converters
{
    public class ResultTypeWithBackgroundToBrushConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            Color resultColor = Colors.Gray;
            SolidColorBrush defaultBrush = new SolidColorBrush(resultColor);

            if (values == null || values.Length < 3)
            {
                return defaultBrush;
            }

            if (values[0] is ResultType resultType)
            {
                switch (resultType)
                {
                    case ResultType.OK:
                        resultColor = Colors.Green;
                        break;
                    case ResultType.NG:
                        resultColor = Colors.Red;
                        break;
                    case ResultType.None:
                    default:
                        resultColor = Colors.Gray;
                        break;
                }
            }

            Color backgroundColor = Colors.Transparent;
            if (values[1] is SolidColorBrush solidBrush)
            {
                backgroundColor = solidBrush.Color;
            }
            else if (values[1] is LinearGradientBrush gradientBrush && gradientBrush.GradientStops.Count > 0)
            {
                backgroundColor = gradientBrush.GradientStops[0].Color;
            }

            bool isCellSelected = false;
            if (values[2] is bool cellSelected)
            {
                isCellSelected = cellSelected;
            }

            double bgBrightness = (backgroundColor.R * 0.299 + backgroundColor.G * 0.587 + backgroundColor.B * 0.114) / 255;

            byte adjustedR, adjustedG, adjustedB;

            if (isCellSelected || bgBrightness <= 0.5)
            {
                adjustedR = (byte)Math.Min(255, resultColor.R + (255 - resultColor.R) * 0.6);
                adjustedG = (byte)Math.Min(255, resultColor.G + (255 - resultColor.G) * 0.6);
                adjustedB = (byte)Math.Min(255, resultColor.B + (255 - resultColor.B) * 0.6);
            }
            else
            {
                adjustedR = (byte)(resultColor.R * 0.6);
                adjustedG = (byte)(resultColor.G * 0.6);
                adjustedB = (byte)(resultColor.B * 0.6);
            }

            return new SolidColorBrush(Color.FromRgb(adjustedR, adjustedG, adjustedB));
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
