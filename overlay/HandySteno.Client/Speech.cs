using System.Globalization;

namespace HandySteno.Client;

/// <summary>
/// Both languages of a text side by side, so that none is ever forgotten. The window chooses the language of the process
/// before anything else (BusyGarden.Wpf.Speech), here it is only read: this library and the tests know nothing about windows.
/// </summary>
public static class Speech
{
    public static bool Russian => (CultureInfo.DefaultThreadCurrentUICulture ?? CultureInfo.CurrentUICulture).TwoLetterISOLanguageName == "ru";
    public static string Of(string russian, string english) => Russian ? russian : english;
}
