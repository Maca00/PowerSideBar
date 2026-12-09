using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace PowerSideBar.Converters;

public sealed class AngleToRotateTransformConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is double angle)
            return new RotateTransform(angle);

        return Transform.Identity;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
