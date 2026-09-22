using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace PowerSideBar.Converters;

/// <summary>
/// Maps temperature to text color — same scale for max and min.
/// Thresholds are in °C: ≤14 blue, 15–17 light blue, 18–22 white, 23–28 yellow, ≥29 orange.
/// Accepts a single temp (assumed °C) or MultiBinding [temp, isFahrenheit].
/// </summary>
public class TempToBrushConverter : IValueConverter, IMultiValueConverter
{
    private static readonly SolidColorBrush Cold = Create("#74bbea");
    private static readonly SolidColorBrush Cool = Create("#a9d4ef");
    private static readonly SolidColorBrush Mild = Create("#FFFFFF");
    private static readonly SolidColorBrush Warm = Create("#f2c66b");
    private static readonly SolidColorBrush Hot  = Create("#ef7e54");

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => BrushForCelsius(ToCelsius(ParseTemp(value), IsFahrenheitParameter(parameter)));

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var temp = values is { Length: > 0 } ? ParseTemp(values[0]) : 0d;
        var fahrenheit = values is { Length: > 1 } && IsTruthy(values[1]);
        return BrushForCelsius(ToCelsius(temp, fahrenheit));
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static Brush BrushForCelsius(double tempC)
    {
        if (tempC <= 14) return Cold;
        if (tempC <= 17) return Cool;
        if (tempC <= 22) return Mild;
        if (tempC <= 28) return Warm;
        return Hot;
    }

    private static double ToCelsius(double temp, bool isFahrenheit) =>
        isFahrenheit ? (temp - 32d) * 5d / 9d : temp;

    private static double ParseTemp(object? value) => value switch
    {
        double d => d,
        float f => f,
        int i => i,
        string s when double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var p) => p,
        string s when double.TryParse(s.TrimEnd('°', 'C', 'F', ' '), NumberStyles.Any, CultureInfo.CurrentCulture, out var p2) => p2,
        _ => 0d,
    };

    private static bool IsFahrenheitParameter(object? parameter) =>
        parameter is string s && (
            s.Equals("F", StringComparison.OrdinalIgnoreCase)
            || s.Equals("fahrenheit", StringComparison.OrdinalIgnoreCase)
            || s.Equals("true", StringComparison.OrdinalIgnoreCase));

    private static bool IsTruthy(object? value) => value switch
    {
        bool b => b,
        string s => IsFahrenheitParameter(s) || s.Equals("1", StringComparison.Ordinal),
        _ => false,
    };

    private static SolidColorBrush Create(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFrom(hex)!;
        brush.Freeze();
        return brush;
    }
}
