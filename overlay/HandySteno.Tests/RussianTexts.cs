global using Speech = HandySteno.Client.Speech;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace HandySteno.Tests;

/// <summary>The program speaks Russian, and so do the tests, whatever the language of the computer is.</summary>
internal static class RussianTexts
{
    [ModuleInitializer]
    internal static void Choose() => CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo("ru-RU");
}
