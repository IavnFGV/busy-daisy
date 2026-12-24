using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>A steady color for each speaker number. Unknown speakers are gray.</summary>
public sealed class SpeakerBrush : IValueConverter
{
    /// <summary>Number 0 is the user, named by hand in a recording from a file.</summary>
    public static string Key(int? speaker) =>
        speaker == 0 ? "Ink" : speaker is { } id ? $"Speaker{(Math.Abs(id) - 1 + (id < 0 ? 3 : 0)) % 6 + 1}" : "Muted";

    public static Brush Find(int? speaker) => (Brush)Application.Current.FindResource(Key(speaker));

    public object Convert(object? value, Type type, object? parameter, CultureInfo culture) => Find(value as int?);

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>How a screen reader names a row: who, when and what. The place of a bubble says nothing to it.</summary>
public sealed class RowName : IValueConverter
{
    public object Convert(object? value, Type type, object? parameter, CultureInfo culture) => value is FeedRow { Part: var part }
        ? Speech.Of($"{part.Label}, {CallTime.Format(part.Start)}. {(part.Text == "" ? "Не распознано" : part.Text)}", $"{part.Label}, {CallTime.Format(part.Start)}. {(part.Text == "" ? "Not recognized" : part.Text)}") +
          (part.Incomplete && part.Text != "" ? Speech.Of(". Часть реплики не распознана", ". Part of the phrase was not recognized") : "") + (part.Overlap ? Speech.Of(". Наложение", ". Overlap") : "")
        : "";

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class CallTime : IValueConverter
{
    public static string Format(double seconds) => MinutesText.Time(seconds);

    public object Convert(object value, Type type, object? parameter, CultureInfo culture) => Format((double)value);

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Visible when false: the plain time stands where the button to listen cannot.</summary>
public sealed class Hidden : IValueConverter
{
    public object Convert(object value, Type type, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
