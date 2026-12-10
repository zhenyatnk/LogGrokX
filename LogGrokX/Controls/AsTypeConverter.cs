using System;
using System.Globalization;
using System.Windows.Data;

namespace LogGrokX.Controls;

public sealed class AsTypeConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object parameter, CultureInfo culture) =>
        parameter is Type type && type.IsInstanceOfType(value) ? value : null;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
