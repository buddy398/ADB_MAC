using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;

namespace AdbDeck.Infrastructure;

/// <summary>
/// 열거형 값이 ConverterParameter 와 같으면 true.
/// 페이지 전환(IsVisible)과 내비게이션 버튼의 선택 표시에 쓴다.
/// </summary>
public sealed class EnumEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.Ordinal);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true && parameter != null
            ? Enum.Parse(targetType, parameter.ToString()!)
            : BindingOperations.DoNothing;
}
