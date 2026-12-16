using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>A steady color for each speaker number. Unknown speakers are gray.</summary>
public sealed class SpeakerBrush : IValueConverter
{
    public static string Key(int? speaker) =>
        speaker is { } id ? $"Speaker{(Math.Abs(id) - 1 + (id < 0 ? 3 : 0)) % 6 + 1}" : "Muted";

    public static Brush Find(int? speaker) => (Brush)Application.Current.FindResource(Key(speaker));

    public object Convert(object? value, Type type, object? parameter, CultureInfo culture) => Find(value as int?);

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class CallTime : IValueConverter
{
    public static string Format(double seconds)
    {
        var time = TimeSpan.FromSeconds(seconds);
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time:mm\\:ss}" : $"{time.Minutes}:{time:ss}";
    }

    public object Convert(object value, Type type, object? parameter, CultureInfo culture) => Format((double)value);

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
